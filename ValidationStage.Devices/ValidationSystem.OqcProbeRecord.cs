using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static ValidationStage.Devices.Messages;

#pragma warning disable 1591   // 사내 전용 API 는 XML 주석을 달지 않는다

namespace ValidationStage.Devices
{
    // 정지 상태 프로브 기록 (사내 시험용 - README, 메뉴얼, API xml 에 적지 않는다).
    // 아무 축도 움직이지 않고 프로브 7 개를 계속 읽어, OQC 데이터에서 보인 약 14 초 주기의 흔들림이 어디서 오는지 찾는다.
    // 프로브만 연결되어 있으면 된다 (헥사포드/스테이지를 끄고도 비교할 수 있게).
    public partial class ValidationSystem
    {
        private const int ProbeRecordSeconds = 180;       // 14 초 주기가 12 번 넘게 들어가는 길이
        private const int ProbeRecordIntervalMs = 100;
        private const double ProbeRecordMinPeriod = 1;    // s: 요약에서 찾는 주기 범위
        private const double ProbeRecordMaxPeriod = 60;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public Task<bool> RecordProbesAtRestAsync()
        {
            return RunMeasureAsync(T("정지 상태 프로브 기록", "Probe recording at rest"), CheckProbeRecordPrerequisites, RunProbeRecordAsync);
        }

        private string CheckProbeRecordPrerequisites()
        {
            if (!Track(Probe.CheckTiltModules(), Probe.LastError))
            {
                return LastError.Message;
            }
            // 남아 있으면 끝 처리(FinishMeasureAsync)가 헥사포드를 0 으로 움직인다 - 이 기록은 아무것도 움직이지 않아야 한다
            return _savedTiltedPose != null && Hexapod.IsConnected
                ? T("지난 측정이 중단되어 헥사포드 좌표계를 되돌려야 합니다. Pivot 찾기나 Scan 을 먼저 한 번 실행하세요",
                    "The hexapod coordinate system must be restored after an interrupted run. Run pivot finding or a scan first")
                : null;
        }

        private async Task<bool> RunProbeRecordAsync()
        {
            DateTime start = DateTime.Now;
            var times = new List<double>();
            var rows = new List<double[]>();   // 프로브 7 개 (µm, 기울기 보정 전), pTX, pTY, pTZ (arcsec)
            var watch = Stopwatch.StartNew();
            try
            {
                for (int n = 0; n <= ProbeRecordSeconds * 1000 / ProbeRecordIntervalMs; n++)
                {
                    // 읽는 시간이 간격보다 길면 기다리지 않고 바로 읽는다 (실제 시각을 저장)
                    if (!await DelayAsync((int)Math.Max(0, (long)n * ProbeRecordIntervalMs - watch.ElapsedMilliseconds)))
                    {
                        return false;
                    }
                    double time = watch.Elapsed.TotalSeconds;
                    if (time > ProbeRecordSeconds)
                    {
                        break;
                    }
                    double[] zeroed = Probe.ReadZeroed();
                    if (!Ok(Track(zeroed != null, Probe.LastError)))
                    {
                        return false;
                    }
                    double[] g = Probe.TiltCorrection.Apply(zeroed).Select((v, i) => v * ProbeTiltCorrection.Signs[i]).ToArray();
                    MeasureMath.ProbeAngles(g, out double txRad, out double tyRad, out double tzMin);
                    times.Add(time);
                    rows.Add(zeroed.Concat(new[] { txRad * MeasureMath.RadToMin * 60, tyRad * MeasureMath.RadToMin * 60, tzMin * 60 }).ToArray());
                    ReportMeasure(MeasureStep.Scanning, T("정지 상태 프로브", "Probes at rest"), (int)time, ProbeRecordSeconds);
                }
                return true;
            }
            finally
            {
                if (rows.Count > 1)
                {
                    SaveProbeRecord(start, times, rows);   // 중단/실패해도 그때까지 읽은 것은 남긴다
                }
            }
        }

        private void SaveProbeRecord(DateTime start, List<double> times, List<double[]> rows)
        {
            string F(double v) => v.ToString("F4", CultureInfo.InvariantCulture);
            string[] names = ProbeTiltCorrection.Labels.Select(label => label + " (um)").Concat(new[] { "pTX (arcsec)", "pTY (arcsec)", "pTZ (arcsec)" }).ToArray();
            string file = $"ProbeRecord_{start:yyMMdd_HHmmss}";

            var raw = new StringBuilder();
            raw.AppendLine("Time (s)," + string.Join(",", names));
            for (int i = 0; i < rows.Count; i++)
            {
                raw.AppendLine(F(times[i]) + "," + string.Join(",", rows[i].Select(F)));
            }
            SaveOqcFile(file + "_Raw.csv", raw.ToString());

            var summary = new StringBuilder();
            summary.AppendLine($"정지 상태 프로브 기록,{start:yyyy-MM-dd HH:mm:ss},{F(times.Last())} 초,{rows.Count} 회");
            summary.AppendLine($"가장 큰 주기,느린 직선 변화를 뺀 뒤 {ProbeRecordMinPeriod} ~ {ProbeRecordMaxPeriod} 초(기록 길이의 1/3 까지)에서 가장 크게 흔들리는 주기와 그 폭 (최대 - 최소). 흔들림이 없어도 작은 값이 나온다");
            summary.AppendLine();
            summary.AppendLine("채널,표준편차,최대 - 최소,직선 변화 (전체 시간),가장 큰 주기 (초),그 주기의 흔들림 폭");
            for (int k = 0; k < names.Length; k++)
            {
                double[] values = rows.Select(r => r[k]).ToArray();
                double[] flat = RemoveLine(times, values, out double slope);
                FindStrongestPeriod(times, flat, out double period, out double amplitude);
                summary.AppendLine(string.Join(",", names[k], F(OqcStdev(values)), F(values.Max() - values.Min()), F(slope * (times.Last() - times[0])),
                    F(period), F(amplitude * 2)));
            }
            SaveOqcFile(file + "_Summary.csv", summary.ToString());
        }

        private static double[] RemoveLine(List<double> times, double[] values, out double slope)
        {
            double meanT = times.Average(), meanV = values.Average();
            double line = times.Zip(values, (t, v) => (t - meanT) * (v - meanV)).Sum() / times.Sum(t => (t - meanT) * (t - meanT));
            slope = line;
            return times.Zip(values, (t, v) => v - meanV - line * (t - meanT)).ToArray();
        }

        // 주기를 1 % 씩 바꿔 가며 사인파를 맞춰 진폭이 가장 큰 것을 고른다 (읽은 간격이 일정하지 않아도 된다).
        private static void FindStrongestPeriod(List<double> times, double[] values, out double period, out double amplitude)
        {
            period = double.NaN;
            amplitude = 0;
            double max = Math.Min(ProbeRecordMaxPeriod, times.Last() / 3);
            for (double p = ProbeRecordMinPeriod; p <= max; p *= 1.01)
            {
                double sin = 0, cos = 0;
                for (int i = 0; i < values.Length; i++)
                {
                    double phase = 2 * Math.PI * times[i] / p;
                    sin += values[i] * Math.Sin(phase);
                    cos += values[i] * Math.Cos(phase);
                }
                double a = 2 * Math.Sqrt(sin * sin + cos * cos) / values.Length;
                if (a > amplitude)
                {
                    amplitude = a;
                    period = p;
                }
            }
        }
    }
}
