using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static ValidationStage.Devices.Messages;

#pragma warning disable 1591   // 사내 전용 API 는 XML 주석을 달지 않는다

namespace ValidationStage.Devices
{
    // Validation Stage OQC 측정 (사내 전용 - README, 메뉴얼, API xml 에 적지 않는다).
    // Scan 과 같은 이동(SweepAxisAsync)으로 OQC 표의 범위/간격을 움직이며, 위치마다 프로브 10 회 → 비전 10 프레임(R_C@10)을 잰다.
    // 축마다 CSHorg 를 다시 찾고 프로브 영점을 잡는다. 헥사포드 0 에서 시작한다 (ScanTiltZeroMode 는 쓰지 않음).
    // 산포 = 위치별 10 회 읽은 값의 표준편차 중 최댓값, 크로스톡 = 위치별 10 회 평균의 최대 − 최소.
    public partial class ValidationSystem
    {
        [EditorBrowsable(EditorBrowsableState.Never)]
        public const string OqcDirectory = @"C:\ValidationStage\Result\OQC";

        private const int OqcReadings = 10;
        private const int OqcReadIntervalMs = ProbeTiltMeasurement.SampleIntervalMs;
        // OQC 표의 범위 (±) / 간격. X, Y, Z µm / TX, TY, TZ arcmin
        private static readonly double[] OqcStroke = { 1700, 1700, 1400, 180, 180, 180 };
        private static readonly double[] OqcStep = { 10, 10, 10, 1, 1, 1 };

        // 한 위치. Probe[n] = n 번째 읽은 pX..pTZ, Vision[n] = n 번째 프레임의 X..TZ (마크를 못 찾은 프레임은 null)
        private class OqcPoint
        {
            public double Target;
            public double[][] Probe;
            public double[][] Vision;
        }

        private class OqcAxisResult
        {
            public Axis Axis;
            public int Total;
            public List<OqcPoint> Points = new List<OqcPoint>();
            public bool Complete => Points.Count == Total;
        }

        // axes: X ~ TZ. 회전축은 저장된 피벗과 Fid Org 가 있어야 한다. 시작 조건/정지/진행/결과 조회는 ScanAsync 와 같다.
        [EditorBrowsable(EditorBrowsableState.Never)]
        public Task<bool> RunOqcAsync(params Axis[] axes)
        {
            return RunMeasureAsync($"OQC ({string.Join(", ", axes)})", () => CheckOqcPrerequisites(axes), () => RunOqcSequenceAsync(axes));
        }

        private string CheckOqcPrerequisites(Axis[] axes)
        {
            string problem = CheckCommonPrerequisites();
            if (problem != null)
            {
                return problem;
            }
            var rotations = axes.Where(a => a >= Axis.TX).ToList();
            var missing = rotations.Where(a => _pivots[(int)a - 3] == null).ToList();
            if (missing.Count > 0)
            {
                return NeedPivot(string.Join(", ", missing));
            }
            // Fid Org 가 없으면 회전에 따른 pZ 변화가 보정되지 않아 Z 크로스톡이 틀린다
            return rotations.Count > 0 && (_fidOrg == null || _csOrgProbe == null)
                ? T("저장된 Fid Org 가 없습니다. Pivot 찾기(TX, TY)를 먼저 하세요", "No saved Fid Org. Run pivot finding (TX, TY) first")
                : null;
        }

        private async Task<bool> RunOqcSequenceAsync(Axis[] axes)
        {
            DateTime start = DateTime.Now;
            var results = new List<OqcAxisResult>();
            try
            {
                if (!await PrepareAsync())
                {
                    return false;
                }
                foreach (Axis axis in axes)
                {
                    if (!await FindCSHorgAsync(true))
                    {
                        return false;
                    }
                    double stroke = OqcStroke[(int)axis], step = OqcStep[(int)axis];
                    var result = new OqcAxisResult { Axis = axis, Total = Positions(stroke, step).Count };
                    results.Add(result);
                    bool ok = await SweepAxisAsync(axis, stroke, step, "OQC " + axis, target => MeasureOqcPointAsync(result, target));
                    if (result.Points.Count > 0)
                    {
                        SaveOqcAxis(start, result);   // 중단/실패해도 그때까지 잰 것은 남긴다
                    }
                    if (!ok)
                    {
                        return false;
                    }
                }
                return true;
            }
            finally
            {
                if (results.Any(r => r.Points.Count > 0))
                {
                    SaveOqcFile($"OQC_{start:yyMMdd_HHmmss}_Summary.csv", OqcSummary(start, results));
                }
            }
        }

        private async Task<bool> MeasureOqcPointAsync(OqcAxisResult axis, double target)
        {
            var probe = new double[OqcReadings][];
            for (int n = 0; n < OqcReadings; n++)
            {
                if (n > 0 && !await DelayAsync(OqcReadIntervalMs))
                {
                    return false;
                }
                double[] corrected = Probe.ReadCorrected();
                if (!Ok(Track(corrected != null, Probe.LastError)))
                {
                    return false;
                }
                probe[n] = ProbeColumns(corrected.Select((v, i) => v * ProbeTiltCorrection.Signs[i]).ToArray());
            }
            // 마크를 못 찾으면 그 프레임의 비전 칸만 비운다. 통신 오류는 실패 (다음 축의 CSHorg 를 찾을 수 없다).
            VisionResult result = await GrabAsync(OqcReadings);
            if (result == null)
            {
                return false;
            }
            var vision = Enumerable.Range(0, OqcReadings).Select(i => i >= result.FrameCount || result.ErrorValueAt(i) != null ? null : new[]
            {
                result.X[i], result.Y[i], result.Z[i],
                result.TX[i] - _csOrgTilt[0], result.TY[i] - _csOrgTilt[1], result.TZ[i] - _csOrgTilt[2]
            }).ToArray();
            int blank = vision.Count(v => v == null);
            if (blank > 0)
            {
                _log.Add(T($"OQC {axis.Axis} {target:0}: 비전 {blank}/{OqcReadings} 프레임을 못 찾아 비전 칸을 비웁니다",
                    $"OQC {axis.Axis} {target:0}: {blank}/{OqcReadings} vision frames not found, left blank"));
            }
            axis.Points.Add(new OqcPoint { Target = target, Probe = probe, Vision = vision });
            return true;
        }

        #region OQC 계산 / 저장

        // 표준편차 (n − 1)
        private static double OqcStdev(IReadOnlyCollection<double> values)
        {
            double mean = values.Average();
            return Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1));
        }

        // 위치별 산포 (움직인 축의 프로브 값, µm 또는 arcsec)
        private static List<double> OqcStdevs(OqcAxisResult axis)
        {
            int k = (int)axis.Axis;
            return axis.Points.Select(p => OqcStdev(p.Probe.Select(r => r[k]).ToList()) * OqcSummaryScale(k)).ToList();
        }

        // 축 k 의 크로스톡 (µm 또는 arcsec)
        private static double OqcCrosstalk(OqcAxisResult axis, int k)
        {
            var means = axis.Points.Select(p => p.Probe.Average(r => r[k])).ToList();
            return (means.Max() - means.Min()) * OqcSummaryScale(k);
        }

        // 요약의 각도는 OQC 기준과 같은 arcsec 로 쓴다
        private static double OqcSummaryScale(int k) => k < 3 ? 1 : 60;

        // 축마다 두 파일: _Vision = Scan csv 와 같은 열 + Target, Reading (사내용) / _Probe = 비전과 오차 열을 뺀 것 (제출용)
        private void SaveOqcAxis(DateTime start, OqcAxisResult axis)
        {
            string name = $"OQC_{start:yyMMdd_HHmmss}_{axis.Axis}{(axis.Complete ? "" : "_INCOMPLETE")}";
            SaveOqcFile(name + "_Vision.csv", OqcCsv(axis, true));
            SaveOqcFile(name + "_Probe.csv", OqcCsv(axis, false));
        }

        private static string OqcCsv(OqcAxisResult axis, bool withVision)
        {
            string F(double v) => v.ToString("F5", CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            sb.AppendLine(withVision
                ? "#,X,Y,Z,TX,TY,TZ,pX,pY,pZ,pTX,pTY,pTZ,eX,eY,eZ,eTX,eTY,eTZ,Target,Reading"
                : "#,pX,pY,pZ,pTX,pTY,pTZ,Target,Reading");
            int row = 0;
            foreach (OqcPoint point in axis.Points)
            {
                for (int n = 0; n < point.Probe.Length; n++)
                {
                    double[] probe = point.Probe[n];
                    double[] vision = point.Vision[n];
                    var cells = new List<string> { row++.ToString(CultureInfo.InvariantCulture) };
                    if (withVision)
                    {
                        cells.AddRange(vision == null ? Enumerable.Repeat("", 6) : vision.Select(F));
                    }
                    cells.AddRange(probe.Select(F));
                    if (withVision)
                    {
                        cells.AddRange(vision == null ? Enumerable.Repeat("", 6) : vision.Zip(probe, (v, p) => F(v - p)));
                    }
                    cells.Add(point.Target.ToString("0.###", CultureInfo.InvariantCulture));
                    cells.Add((n + 1).ToString(CultureInfo.InvariantCulture));
                    sb.AppendLine(string.Join(",", cells));
                }
            }
            return sb.ToString();
        }

        // OQC 표와 같은 순서의 요약 (프로브 값만 쓴다)
        private static string OqcSummary(DateTime start, List<OqcAxisResult> results)
        {
            string F(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);
            string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            sb.AppendLine($"Validation Stage OQC,{start:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"산포,위치마다 프로브를 {OqcReadings}회 읽은 값의 표준편차 중 최댓값 (X Y Z: um / TX TY TZ: arcsec)");
            sb.AppendLine($"crosstalk,위치별 {OqcReadings}회 평균의 최대 - 최소 (X Y Z: um / TX TY TZ: arcsec)");
            sb.AppendLine();
            sb.AppendLine("축,Step,Min,Max,unit,point 당 External Probe Reading 값,OQC기준 산포,OQC기준 Cross talk,산포," +
                "crosstalk X,crosstalk Y,crosstalk Z,crosstalk TX,crosstalk TY,crosstalk TZ,산포 평균,측정 위치 수");
            foreach (OqcAxisResult axis in results.Where(r => r.Points.Count > 0))
            {
                int k = (int)axis.Axis;
                bool linear = k < 3;
                List<double> stdevs = OqcStdevs(axis);
                var cells = new List<string>
                {
                    axis.Axis.ToString(), N(OqcStep[k]), N(-OqcStroke[k]), N(OqcStroke[k]), linear ? "um" : "arcmin", OqcReadings.ToString(CultureInfo.InvariantCulture),
                    linear ? "Stdev 0.1um 이내" : "Stdev 0.1arcsec 이내", "X Y Z 변동 1um 이내 / TX TY TZ 변동 1arcsec 이내", F(stdevs.Max())
                };
                cells.AddRange(Enumerable.Range(0, 6).Select(i => i == k ? "-" : F(OqcCrosstalk(axis, i))));
                cells.Add(F(stdevs.Average()));
                cells.Add($"{axis.Points.Count} / {axis.Total}" + (axis.Complete ? "" : " (중단됨)"));
                sb.AppendLine(string.Join(",", cells));
            }
            return sb.ToString();
        }

        private void SaveOqcFile(string fileName, string text)
        {
            Directory.CreateDirectory(OqcDirectory);
            string path = Path.Combine(OqcDirectory, fileName);
            File.WriteAllText(path, text, new UTF8Encoding(true));   // BOM: 엑셀에서 한글이 깨지지 않게
            _measureFiles?.Add(path);
            _log.Add(T("OQC 결과 저장: ", "OQC result saved: ") + path);
        }

        #endregion
    }
}
