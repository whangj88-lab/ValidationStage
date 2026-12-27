using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ValidationStage.Devices
{
    // [임시] 프리즘 피벗 계산 방식(원 맞춤 / 각도 사용) 비교 측정. 방식을 정한 뒤 삭제한다.
    // 삭제할 것: 이 파일, F_Main.PivotCompare.cs, 두 csproj 의 Compile 항목, "PivotCompare" 로 검색되는 연결 줄
    //           (ValidationSystem.Measure.cs 의 _pivotCompareObserver 1 줄, F_Main.cs 의 InitPivotCompare 1 줄).
    //
    // 시험 1 (실제 피벗 찾기): 두 방식을 같은 시작 피벗에서 번갈아 PivotCompareTrials 회씩 실행한다. 찾은 피벗마다 헥사포드를 ±3° 돌려
    //   마크가 실제로 움직인 거리를 잰다. 이 값은 어느 방식의 계산도 쓰지 않으므로 공정한 채점이 된다 (피벗이 맞으면 0 에 가깝다).
    // 시험 2 (정답을 아는 시험): 시험 1 에서 마크가 가장 덜 움직인 피벗을 기준으로, 피벗을 X 로 정해진 만큼 일부러 어긋나게 넣는다.
    //   같은 5 점을 두 방식으로 계산해, 넣은 값을 맞히는지 본다 (X 는 P45, PTX 회전축에 모두 수직이라 넣은 값 = 회전 중심까지의 거리).
    public partial class ValidationSystem
    {
        /// <summary>[임시] 피벗 계산 방식 비교 결과 폴더</summary>
        public const string PivotCompareDirectory = @"C:\ValidationStage\Result\PivotCompare";

        private const int PivotCompareTrials = 5;
        private static readonly double[] PivotCompareOffsets = { 0, 50, 100, 200, 300 };              // µm
        private static readonly double[] PivotCompareFitAngles = { -2.8, -1.4, 0, 1.4, 2.8 };         // deg, FindPrismPivotAsync 와 같음
        private static readonly double[] PivotCompareVerifyAngles = { -3, -2, -1, 0, 1, 2, 3 };       // deg

        // FindPrismPivotAsync 가 반복마다 부른다: 반복 번호, 그때의 피벗, 5 점(비전 X~TZ), 에러
        private Action<int, double[], double[][], double> _pivotCompareObserver;

        // 한 번 돌리며 잰 점들
        private class PivotCompareSweep
        {
            public string Test, Axis, Method = "";
            public int Trial, Iteration;
            public double Offset;
            public double[] Pivot, Angles;
            public double[][] Marks;
            public double[] Circle, Known;   // 회전 중심 X, Y, Z (검증 측정이면 null)

            // 0° 에서 찍은 위치로부터 가장 멀리 움직인 거리
            public double Movement
            {
                get
                {
                    double[] zero = Marks[Marks.Length / 2];
                    return Marks.Max(m => PivotCompareLength(m[0] - zero[0], m[1] - zero[1], m[2] - zero[2]));
                }
            }
            public double CircleError => PivotCompareLength(Circle[0], Circle[1], Circle[2]);
            public double KnownError => PivotCompareLength(Known[0], Known[1], Known[2]);
        }

        // 피벗 찾기 1 회 (시험 1)
        private class PivotCompareTrial
        {
            public string Axis, Method;
            public int Trial, Iterations;
            public bool Found;
            public double LastError;
            public double[] Pivot;
            public double Movement = double.NaN;
        }

        /// <summary>
        /// [임시] 프리즘 피벗 계산 방식 두 가지를 비교 측정해 <see cref="PivotCompareDirectory"/> 에 csv 두 개(요약, 원본)를 저장한다.
        /// 저장된 피벗은 바꾸지 않는다. target 은 P45, PTX, All(둘 다). 시작 조건/정지/진행/결과 조회는 <see cref="FindPivotAsync"/> 와 같다.
        /// </summary>
        public Task<bool> ComparePrismPivotMethodsAsync(PivotTarget target)
        {
            return RunMeasureAsync($"피벗 방식 비교 ({target})", () =>
            {
                switch (target)
                {
                    case PivotTarget.P45:
                    case PivotTarget.PTX: return CheckPivotPrerequisites(target);
                    case PivotTarget.All: return CheckPivotPrerequisites(PivotTarget.P45) ?? CheckPivotPrerequisites(PivotTarget.PTX);
                    default: return "P45, PTX, 전체 중에서 고르세요";
                }
            }, () => RunPivotCompareAsync(target));
        }

        private async Task<bool> RunPivotCompareAsync(PivotTarget target)
        {
            var sweeps = new List<PivotCompareSweep>();
            var trials = new List<PivotCompareTrial>();
            DateTime start = DateTime.Now;
            try
            {
                if (!await PrepareAsync())
                {
                    return false;
                }
                int[] axes = target == PivotTarget.All ? new[] { 0, 1 } : new[] { target == PivotTarget.P45 ? 0 : 1 };
                foreach (int which in axes)
                {
                    if (!await PivotCompareSearchAsync(which, sweeps, trials) || !await PivotCompareKnownOffsetAsync(which, sweeps, trials))
                    {
                        return false;
                    }
                }
                return await ReturnToOriginAsync();
            }
            finally
            {
                _pivotCompareObserver = null;
                if (sweeps.Count > 0)
                {
                    // 중단/실패해도 그때까지 잰 것은 남긴다
                    SavePivotCompare(start, sweeps, trials);
                }
            }
        }

        // 시험 1: 원 맞춤 → 각도 사용, 다음 회차는 반대 순서 (시간에 따른 변화가 한쪽에 몰리지 않게)
        private async Task<bool> PivotCompareSearchAsync(int which, List<PivotCompareSweep> sweeps, List<PivotCompareTrial> trials)
        {
            string name = which == 0 ? "P45" : "PTX";
            for (int n = 1; n <= PivotCompareTrials; n++)
            {
                var order = new[] { PrismPivotMethod.CircleFit, PrismPivotMethod.KnownAngle };
                foreach (PrismPivotMethod method in n % 2 == 1 ? order : order.Reverse())
                {
                    string methodName = method == PrismPivotMethod.CircleFit ? "원 맞춤" : "각도 사용";
                    _log.Add($"[방식 비교] 시험 1 {name} {n}/{PivotCompareTrials} 회, {methodName}");
                    if (!await FindCSHorgAsync(false))
                    {
                        return false;
                    }
                    var trial = new PivotCompareTrial { Axis = name, Method = methodName, Trial = n };
                    _pivotCompareObserver = (itr, pivot, marks, err) =>
                    {
                        trial.Iterations = itr;
                        trial.LastError = err;
                        trial.Pivot = (double[])pivot.Clone();
                        sweeps.Add(NewPivotCompareFit("1 피벗 찾기", name, methodName, n, itr, 0, pivot, marks));
                    };
                    _prismPivotMethod = method;
                    double[] found = await FindPrismPivotAsync(which);
                    _pivotCompareObserver = null;
                    if (found == null)
                    {
                        // 수렴 실패는 비교 결과의 하나이므로 계속하고, 정지/장비 오류면 끝낸다
                        bool notConverged = double.IsNaN(trial.LastError)
                            || (trial.Iterations == PrismPivotMaxIterations && trial.LastError >= PrismPivotTolerance);
                        if (CheckMeasureAborted() || !notConverged)
                        {
                            return false;
                        }
                        trials.Add(trial);
                        continue;
                    }
                    trial.Found = true;
                    ReportMeasure(MeasureStep.Scanning, $"{name} 검증", 0, 0);
                    double[][] verify = await PivotCompareMeasureAsync(which, found, PivotCompareVerifyAngles);
                    if (verify == null)
                    {
                        return false;
                    }
                    var sweep = new PivotCompareSweep
                    {
                        Test = "1 검증", Axis = name, Method = methodName, Trial = n, Pivot = found, Angles = PivotCompareVerifyAngles, Marks = verify
                    };
                    sweeps.Add(sweep);
                    trial.Movement = sweep.Movement;
                    trials.Add(trial);
                    _log.Add(string.Format(CultureInfo.InvariantCulture, "[방식 비교] {0} {1}: 계산한 에러 {2:0.00} µm, 실제로 ±3° 돌렸을 때 마크 움직임 {3:0.00} µm",
                        name, methodName, trial.LastError, trial.Movement));
                }
            }
            return true;
        }

        // 시험 2
        private async Task<bool> PivotCompareKnownOffsetAsync(int which, List<PivotCompareSweep> sweeps, List<PivotCompareTrial> trials)
        {
            string name = which == 0 ? "P45" : "PTX";
            PivotCompareTrial best = trials.Where(t => t.Axis == name && t.Found).OrderBy(t => t.Movement).FirstOrDefault();
            if (best == null)
            {
                _log.Add($"[방식 비교] {name}: 찾은 피벗이 없어 시험 2 를 건너뜁니다");
                return true;
            }
            if (!await FindCSHorgAsync(false))
            {
                return false;
            }
            for (int n = 1; n <= PivotCompareTrials; n++)
            {
                _log.Add($"[방식 비교] 시험 2 {name} {n}/{PivotCompareTrials} 회");
                foreach (double offset in PivotCompareOffsets)
                {
                    ReportMeasure(MeasureStep.Scanning, $"{name} 어긋남 {offset:0} µm", n, PivotCompareTrials);
                    double[] pivot = { best.Pivot[0] + offset, best.Pivot[1], best.Pivot[2] };
                    double[][] marks = await PivotCompareMeasureAsync(which, pivot, PivotCompareFitAngles);
                    if (marks == null)
                    {
                        return false;
                    }
                    sweeps.Add(NewPivotCompareFit("2 정답 시험", name, "", n, 0, offset, pivot, marks));
                }
            }
            return true;
        }

        // 피벗을 넣고 각도마다 마크를 잰다 (이동 순서와 대기 시간은 FindPrismPivotAsync 와 같음). 끝나면 헥사포드 0.
        private async Task<double[][]> PivotCompareMeasureAsync(int which, double[] pivot, double[] anglesDeg)
        {
            Axis axis = which == 0 ? Axis.TY : Axis.TZ;
            if (!await HexMoveAsync(new double[3]) || !SetPivotPose(pivot, PrismCSAngleDeg) || !await HexMoveAxisAsync(axis, -190) || !await DelayAsync(300))
            {
                return null;
            }
            var marks = new double[anglesDeg.Length][];
            for (int i = 0; i < anglesDeg.Length; i++)
            {
                if (!await HexMoveAxisAsync(axis, anglesDeg[i] * 60) || !await DelayAsync(400) || (marks[i] = await MarkAsync()) == null)
                {
                    return null;
                }
            }
            return await HexMoveAxisAsync(axis, 0) ? marks : null;
        }

        // 같은 5 점을 두 방식으로 계산한다 (식은 FindPrismPivotAsync 와 같음)
        private static PivotCompareSweep NewPivotCompareFit(string test, string axis, string method, int trial, int iteration, double offset,
            double[] pivot, double[][] marks)
        {
            var points = new double[marks.Length, 3];
            for (int i = 0; i < marks.Length; i++)
            {
                for (int k = 0; k < 3; k++)
                {
                    points[i, k] = marks[i][k];
                }
            }
            int mid = marks.Length / 2;
            double[][] xyz = marks.Select(m => m.Take(3).ToArray()).ToArray();
            double[][] rotations = marks.Select(m => Enumerable.Range(3, 3).Select(k => (m[k] - marks[mid][k]) * MeasureMath.MinToRad).ToArray()).ToArray();
            return new PivotCompareSweep
            {
                Test = test, Axis = axis, Method = method, Trial = trial, Iteration = iteration, Offset = offset,
                Pivot = (double[])pivot.Clone(), Angles = PivotCompareFitAngles, Marks = marks,
                Circle = MeasureMath.PseudoCircle(points, out _),
                Known = MeasureMath.RotationCenter3D(xyz, rotations, mid, MeasureMath.VisionRotationSign, out _)
            };
        }

        #region 저장

        private static double PivotCompareLength(double x, double y, double z) => Math.Sqrt(x * x + y * y + z * z);

        private static string PivotCompareF(double value) => double.IsNaN(value) ? "-" : value.ToString("0.00", CultureInfo.InvariantCulture);

        private void SavePivotCompare(DateTime start, List<PivotCompareSweep> sweeps, List<PivotCompareTrial> trials)
        {
            try
            {
                Directory.CreateDirectory(PivotCompareDirectory);
                string prefix = Path.Combine(PivotCompareDirectory, $"PivotCompare_{start:yyMMdd_HHmmss}");
                foreach (var file in new[] { (prefix + "_Summary.csv", PivotCompareSummary(start, sweeps, trials)), (prefix + "_Raw.csv", PivotCompareRaw(sweeps)) })
                {
                    File.WriteAllText(file.Item1, file.Item2, new UTF8Encoding(true));   // BOM: 엑셀에서 한글이 깨지지 않게
                    _measureFiles?.Add(file.Item1);
                }
            }
            catch (Exception ex)
            {
                _log.Add("[방식 비교] 결과 저장 실패: " + ex.Message);
            }
        }

        private static string PivotCompareSummary(DateTime start, List<PivotCompareSweep> sweeps, List<PivotCompareTrial> trials)
        {
            string F(double v) => PivotCompareF(v);
            string Range(IEnumerable<double> v) => $"{F(v.Min())} ~ {F(v.Max())}";
            string Judge(double err) => err < PrismPivotTolerance ? "통과" : "불통과";
            var sb = new StringBuilder();
            sb.AppendLine($"프리즘 피벗 계산 방식 비교,{start:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"합격 기준,계산한 에러 < {PrismPivotTolerance:0} µm (두 방식 같음)");
            sb.AppendLine("원 맞춤,5점의 위치만으로 원을 그려 회전 중심을 구함");
            sb.AppendLine("각도 사용,5점의 위치와 비전이 잰 회전 각도로 회전 중심을 구함");

            sb.AppendLine();
            sb.AppendLine("[시험 1 요약] 같은 시작 피벗에서 피벗 찾기를 반복한 뒤 실제로 ±3° 돌려 마크 움직임을 잰 결과 (움직임이 작을수록 정확)");
            sb.AppendLine("축,방식,찾기 성공,평균 반복 수,계산한 에러 평균(µm),실제 마크 움직임 평균(µm),실제 마크 움직임 최대(µm),찾은 피벗끼리 가장 먼 거리(µm)");
            foreach (var g in trials.GroupBy(t => (t.Axis, t.Method)))
            {
                var found = g.Where(t => t.Found).ToList();
                double spread = found.Count < 2 ? double.NaN : found.SelectMany(a => found, (a, b) =>
                    PivotCompareLength(a.Pivot[0] - b.Pivot[0], a.Pivot[1] - b.Pivot[1], a.Pivot[2] - b.Pivot[2])).Max();
                sb.AppendLine(string.Join(",", g.Key.Axis, g.Key.Method, $"{found.Count} / {g.Count()} 회", F(g.Average(t => t.Iterations)),
                    F(found.Count == 0 ? double.NaN : found.Average(t => t.LastError)),
                    F(found.Count == 0 ? double.NaN : found.Average(t => t.Movement)),
                    F(found.Count == 0 ? double.NaN : found.Max(t => t.Movement)), F(spread)));
            }

            var known = sweeps.Where(s => s.Test.StartsWith("2")).ToList();
            sb.AppendLine();
            sb.AppendLine("[시험 2 요약] 피벗을 일부러 어긋나게 넣고 같은 5점을 두 방식으로 계산한 결과 (넣은 값과 가까울수록 정확)");
            sb.AppendLine($"50 µm 이상은 모두 불통과가 맞음. 기준(0)은 시험 1 에서 마크가 가장 덜 움직인 피벗이라 {PrismPivotTolerance:0} µm 안팎의 어긋남이 남아 있을 수 있음 (모든 줄에 같은 영향)");
            sb.AppendLine("축,넣은 어긋남(µm),원 맞춤 평균(µm),원 맞춤 범위(µm),원 맞춤 통과,각도 사용 평균(µm),각도 사용 범위(µm),각도 사용 통과");
            foreach (var g in known.GroupBy(s => (s.Axis, s.Offset)))
            {
                string Passed(Func<PivotCompareSweep, double> error) => $"{g.Count(s => error(s) < PrismPivotTolerance)} / {g.Count()} 회";
                sb.AppendLine(string.Join(",", g.Key.Axis, g.Key.Offset.ToString("0", CultureInfo.InvariantCulture),
                    F(g.Average(s => s.CircleError)), Range(g.Select(s => s.CircleError)), Passed(s => s.CircleError),
                    F(g.Average(s => s.KnownError)), Range(g.Select(s => s.KnownError)), Passed(s => s.KnownError)));
            }

            sb.AppendLine();
            sb.AppendLine("[시험 1 상세]");
            sb.AppendLine("축,회차,방식,결과,반복 수,마지막에 계산한 에러(µm),실제 마크 움직임(µm),피벗 X(µm),피벗 Y(µm),피벗 Z(µm)");
            foreach (PivotCompareTrial t in trials)
            {
                sb.AppendLine(string.Join(",", t.Axis, t.Trial, t.Method, t.Found ? "찾음" : "수렴 실패", t.Iterations, F(t.LastError), F(t.Movement),
                    F(t.Pivot[0]), F(t.Pivot[1]), F(t.Pivot[2])));
            }

            sb.AppendLine();
            sb.AppendLine("[시험 2 상세]");
            sb.AppendLine("축,회차,넣은 어긋남(µm),±2.8° 마크 움직임(µm),원 맞춤 에러(µm),원 맞춤 판정,각도 사용 에러(µm),각도 사용 판정");
            foreach (PivotCompareSweep s in known)
            {
                sb.AppendLine(string.Join(",", s.Axis, s.Trial, s.Offset.ToString("0", CultureInfo.InvariantCulture), F(s.Movement),
                    F(s.CircleError), Judge(s.CircleError), F(s.KnownError), Judge(s.KnownError)));
            }
            return sb.ToString();
        }

        // 각도 하나에 한 줄. 중심/에러는 그 5 점으로 계산한 값이라 5 줄이 같다.
        private static string PivotCompareRaw(List<PivotCompareSweep> sweeps)
        {
            string N(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            sb.AppendLine("시험,축,피벗 찾기 방식,회차,반복,넣은 어긋남(µm),피벗 X(µm),피벗 Y(µm),피벗 Z(µm),명령 각도(deg)," +
                "비전 X(µm),비전 Y(µm),비전 Z(µm),비전 TX(arcmin),비전 TY(arcmin),비전 TZ(arcmin)," +
                "원 맞춤 중심 X(µm),원 맞춤 중심 Y(µm),원 맞춤 중심 Z(µm),원 맞춤 에러(µm)," +
                "각도 사용 중심 X(µm),각도 사용 중심 Y(µm),각도 사용 중심 Z(µm),각도 사용 에러(µm)");
            foreach (PivotCompareSweep s in sweeps)
            {
                string fit = s.Circle == null ? ",,,,,,," : string.Join(",",
                    s.Circle.Take(3).Concat(new[] { s.CircleError }).Concat(s.Known.Take(3)).Concat(new[] { s.KnownError }).Select(N));
                for (int i = 0; i < s.Marks.Length; i++)
                {
                    sb.AppendLine(string.Join(",", s.Test, s.Axis, s.Method, s.Trial, s.Iteration, N(s.Offset),
                        string.Join(",", s.Pivot.Select(N)), N(s.Angles[i]), string.Join(",", s.Marks[i].Take(6).Select(N)), fit));
                }
            }
            return sb.ToString();
        }

        #endregion
    }
}
