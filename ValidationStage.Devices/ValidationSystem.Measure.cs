using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static ValidationStage.Devices.Messages;

namespace ValidationStage.Devices
{
    /// <summary>찾을 피벗 (<see cref="ValidationSystem.FindPivotAsync"/>)</summary>
    public enum PivotTarget
    {
        /// <summary>TX 회전 피벗</summary>
        TX,
        /// <summary>TY 회전 피벗 (TX 피벗이 저장되어 있어야 함)</summary>
        TY,
        /// <summary>TZ 회전 피벗 (TX, TY 피벗이 저장되어 있어야 함)</summary>
        TZ,
        /// <summary>45° 프리즘 좌표계 P45 피벗 (TY 피벗이 저장되어 있어야 함)</summary>
        P45,
        /// <summary>45° 프리즘 좌표계 PTX 피벗 (TZ 피벗이 저장되어 있어야 함)</summary>
        PTX,
        /// <summary>TX → TY → TZ → Fid Org → P45 → PTX 전부</summary>
        All
    }

    /// <summary>Scan 축 (<see cref="ValidationSystem.ScanAsync"/>)</summary>
    public enum ScanAxis
    {
        /// <summary>스테이지 X ±1550 µm, 50 µm 간격</summary>
        X,
        /// <summary>스테이지 Y ±1700 µm, 50 µm 간격</summary>
        Y,
        /// <summary>스테이지 Z ±1400 µm, 50 µm 간격</summary>
        Z,
        /// <summary>헥사포드 TX ±150 arcmin, 10 arcmin 간격 (TY_Prsm 파일도 저장)</summary>
        TX,
        /// <summary>헥사포드 TY ±170 arcmin, 10 arcmin 간격</summary>
        TY,
        /// <summary>헥사포드 TZ ±180 arcmin, 10 arcmin 간격</summary>
        TZ,
        /// <summary>45° 프리즘 좌표계 P45 (TY 회전) ±180 arcmin, 10 arcmin 간격 → TZ_Prsm 파일</summary>
        P45,
        /// <summary>45° 프리즘 좌표계 PTX (TZ 회전) ±180 arcmin, 10 arcmin 간격 → TX_Prsm 파일</summary>
        PTX
    }

    /// <summary>
    /// Scan 시 비전 TX, TY, TZ 영점을 잡는 방식 (<see cref="ValidationSystem.ScanTiltZeroMode"/>). 장비 확인용 임시 옵션 - 확인 후 하나로 정한다.
    /// </summary>
    public enum TiltZeroMode
    {
        /// <summary>기존 방식: 헥사포드 0 에서 잰 비전 TX, TY, TZ 를 측정값에서 뺀다</summary>
        Subtract,
        /// <summary>1:1 보정: 비전 TX, TY, TZ 가 0 이 되도록 헥사포드를 (−비전값) 만큼 반복 이동한 자세를 기준으로 스캔</summary>
        Direct,
        /// <summary>응답 행렬: 헥사포드 TX, TY, TZ 를 하나씩 움직여 잰 비전 응답의 역행렬로 반복 이동한 자세를 기준으로 스캔</summary>
        ResponseMatrix
    }

    /// <summary>P45/PTX 프리즘 피벗의 회전 중심 계산 방식 (<see cref="ValidationSystem.PrismPivotCalculation"/>). 장비 확인용 임시 옵션.</summary>
    public enum PrismPivotMethod
    {
        /// <summary>기존 방식 (참고 프로젝트와 같음): 5 점에 3차원 원을 맞춘다</summary>
        CircleFit,
        /// <summary>비전 TX, TY, TZ 변화로 회전량을 알고 회전 중심을 푼다 (TX/TY/TZ 피벗과 같은 원리)</summary>
        KnownAngle
    }

    /// <summary>Pivot 찾기 / Scan 진행 단계. 실행 중이 아니면 <see cref="None"/>.</summary>
    public enum MeasureStep
    {
        /// <summary>실행 중 아님</summary>
        None,
        /// <summary>시작 준비 (속도, 좌표계 확인)</summary>
        Preparing,
        /// <summary>CSH 원점(CSHorg) 찾기: 비전 X, Y, Z 가 0 이 되도록 스테이지 이동</summary>
        FindCSHorg,
        /// <summary>회전 피벗 찾기 (TX / TY / TZ)</summary>
        FindPivot,
        /// <summary>Fid Org 찾기</summary>
        FindFidOrg,
        /// <summary>45° 프리즘 좌표계 피벗 찾기 (P45 / PTX)</summary>
        FindPrismPivot,
        /// <summary>스캔 측정</summary>
        Scanning,
        /// <summary>비전 TX, TY, TZ 영점 자세 찾기 (<see cref="ValidationSystem.ScanTiltZeroMode"/> 가 Subtract 가 아닐 때)</summary>
        FindTiltZero,
        /// <summary>원위치 복귀 / 좌표계 복원</summary>
        Returning
    }

    /// <summary>Pivot 찾기 / Scan 진행 상태 (<see cref="ValidationSystem.CurrentMeasureProgress"/>).</summary>
    public class MeasureProgress
    {
        /// <summary>진행 단계</summary>
        public MeasureStep Step { get; }
        /// <summary>단계의 대상 (예: "TX", "P45"). 없으면 빈 문자열.</summary>
        public string Target { get; }
        /// <summary>단계 안에서 끝낸 개수 (반복 횟수 또는 측정 위치 수)</summary>
        public int Current { get; }
        /// <summary>단계 안의 전체 개수 (최대 반복 횟수 또는 측정 위치 수, 모르면 0)</summary>
        public int Total { get; }

        internal MeasureProgress(MeasureStep step, string target, int current, int total)
        {
            Step = step;
            Target = target ?? "";
            Current = current;
            Total = total;
        }
    }

    /// <summary>Pivot 찾기 / Scan 결과 (<see cref="ValidationSystem.LastMeasureResult"/>).</summary>
    public class MeasureResult
    {
        /// <summary>끝까지 성공했으면 true</summary>
        public bool Success { get; }
        /// <summary>정지 명령으로 중단됐으면 true</summary>
        public bool Aborted { get; }
        /// <summary>결과 설명 (실패/중단이면 원인)</summary>
        public string Message { get; }
        /// <summary>저장한 파일 경로 (csv, 피벗/조건 파일)</summary>
        public IReadOnlyList<string> Files { get; }
        /// <summary>걸린 시간</summary>
        public TimeSpan Elapsed { get; }

        internal MeasureResult(bool success, bool aborted, string message, IEnumerable<string> files, TimeSpan elapsed)
        {
            Success = success;
            Aborted = aborted;
            Message = message ?? "";
            Files = (files ?? Enumerable.Empty<string>()).ToList().AsReadOnly();
            Elapsed = elapsed;
        }
    }

    // Pivot 찾기 / Scan (18.CSH030EX_4Line_Calibration F_Vision.cs 의 FindCSHorg, FindPivot, FindFidorg, FindPrismCSPivot, ScanAxis,
    // ScanTXTYTZ, Prism45Test, SaveMeasuredData 를 옮긴 것). 비전은 별도 프로그램 - R_C@n 으로 n 프레임을 받는다.
    // 참고 프로젝트와 다른 점:
    // - 비전 TX, TY, TZ 영점을 비전에 쓰지 않고, CSHorg 에서 잰 값을 기억했다가 뺀다 (프리즘 값은 그 선형 몫을 뺀다).
    // - 피벗/CSHorg/Fid Org 측정은 R_C@4 (4 프레임 평균), Scan 측정은 R_C@100 (위치마다 100 줄, 프로브는 위치마다 한 번).
    // - 피벗을 못 찾으면(수렴 안 함) 저장하지 않고 실패로 끝낸다.
    // - 헥사포드 좌표계(TILTEDCS)는 시작 전 값으로 되돌린다 (참고 프로젝트는 0 으로).
    public partial class ValidationSystem
    {
        /// <summary>Scan 결과 csv 를 저장하는 폴더</summary>
        public const string ResultDirectory = @"C:\ValidationStage\Result\Scan";

        private static readonly string PivotFile = SettingPath("PivotXYZ.txt");
        private static readonly string PrismPivotFile = SettingPath("PrismPivot.txt");
        private static readonly string MeasureConditionFile = SettingPath("MeasureCondition.txt");
        private static readonly string VisionHostFile = SettingPath("VisionHost.txt");

        // 비전 프레임 수
        private const int MarkFrames = 4;
        private const int ScanFrames = 100;

        // 스캔 기본값 (참고 프로젝트 기본값, X, Y, Z: µm / TX, TY, TZ: arcmin)
        private static readonly double[] ScanStroke = { 1550, 1700, 1400, 150, 170, 180 };
        private static readonly double[] ScanStep = { 50, 50, 50, 10, 10, 10 };
        private const double PrismStroke = 180;
        private const double PrismStep = 10;
        private const double ScanUnwindUm = 23;

        private const double CSHorgTolerance = 0.1;       // µm
        private const int CSHorgMaxIterations = 10;
        private const double PivotTolerance = 0.2;        // µm
        private const int PivotMaxIterations = 10;
        private const double PivotClamp = 4000;           // µm
        private const double DefaultPivotZ = -14000;      // µm
        private const double PrismPivotTolerance = 12;    // µm
        private const int PrismPivotMaxIterations = 15;
        private const double PrismCSAngleDeg = 45;
        private const int FidOrgIterations = 4;
        private const double TiltZeroTolerance = 0.05;    // arcmin
        private const double TiltZeroAcceptable = 1.0;    // arcmin: 반복 안에 수렴하지 못해도 이 안이면 경고 후 진행 (X, Y, Z 는 1 µm)
        private const int TiltZeroMaxIterations = 15;
        private const double TiltZeroHoldLimit = 0.2;     // arcmin: 헥사포드 고정 후 비전 각도가 이보다 벗어나면 다시 보정
        private const double TiltResponseStep = 5;        // arcmin
        private const double TiltResponseMinDet = 0.05;   // 응답 행렬식 (정상이면 약 ±1)

        // 피벗 (µm, TILTEDCS 원점 기준). 없으면 null.
        private readonly double[][] _pivots = new double[3][];        // TX, TY, TZ
        private readonly double[][] _prismPivots = new double[2][];   // P45, PTX
        private double[] _csOrgProbe;   // CSHorg 에서의 프로브 X, Y, Z (µm, 참고 프로젝트 부호)
        private double[] _fidOrg;       // Fid Org X, Y, Z (µm)

        // 실행 중에만 쓰는 값
        private double[] _csOrgStage;              // CSHorg 스테이지 위치 (µm)
        private double[] _csOrgTilt = new double[3];  // CSHorg 에서 잰 비전 TX, TY, TZ (arcmin) - 측정값에서 뺀다
        private double[] _hexBase = new double[3];    // Scan 기준 헥사포드 TX, TY, TZ (arcmin). Subtract 방식이면 0, 아니면 비전 TX~TZ = 0 자세.
        private double[] _csOrgProbeShift = new double[3]; // 영점 자세에서 다시 잡은 프로브 영점이 _csOrgProbe 의 영점에서 옮겨 간 양 (pZ 보정용)
        private TiltZeroMode _tiltZeroMode;           // 실행 시작 때의 ScanTiltZeroMode
        private PrismPivotMethod _prismPivotMethod;   // 실행 시작 때의 PrismPivotCalculation
        private double[] _savedTiltedPose;         // 시작 전 TILTEDCS (mm, deg). 되돌려야 할 값이 남아 있으면 null 이 아님.
        private bool _initializedBeforePendingPose; // 좌표계를 못 되돌리고 끝난 실행이 시작할 때 초기화 상태였는지

        private volatile bool _measureRunning;
        private volatile bool _measureStopRequested;
        private volatile MeasureProgress _measureProgress = new MeasureProgress(MeasureStep.None, "", 0, 0);
        private List<string> _measureFiles;

        /// <summary>비전 (CSH 비전 프로그램, TCP)</summary>
        public Vision Vision { get; } = new Vision();

        /// <summary>마지막으로 연결에 성공한 비전 주소 ("ip:port"). VisionHost.txt 에 저장된다.</summary>
        public string VisionHost { get; private set; } = "127.0.0.1:5000";

        /// <summary>비전 프로그램에 연결하고, 성공하면 주소를 VisionHost.txt 에 저장한다.</summary>
        /// <param name="host">"ip" 또는 "ip:port" (포트 생략 시 <see cref="Vision.DefaultPort"/>)</param>
        public async Task<bool> ConnectVisionAsync(string host)
        {
            if (!Track(await Vision.ConnectAsync(host), Vision.LastError))
            {
                return false;
            }
            VisionHost = host.Trim();
            WriteSettings(VisionHostFile, new[] { "Host=" + VisionHost });
            return true;
        }

        /// <summary>비전 연결 해제</summary>
        public void DisconnectVision()
        {
            Vision.Disconnect();
        }

        /// <summary>Pivot 찾기 / Scan 실행 중 여부</summary>
        public bool IsMeasureRunning => _measureRunning;

        /// <summary>Pivot 찾기 / Scan 진행 상태 (실행 중이 아니면 Step = None)</summary>
        public MeasureProgress CurrentMeasureProgress => _measureProgress;

        /// <summary>마지막 Pivot 찾기 / Scan 결과 (아직 실행한 적 없으면 null)</summary>
        public MeasureResult LastMeasureResult { get; private set; }

        /// <summary>
        /// Scan(X~TZ, P45, PTX) 의 비전 TX, TY, TZ 영점 방식. 기본 <see cref="TiltZeroMode.Subtract"/> (기존 방식). 실행 시작 때의 값을 쓴다.
        /// Direct/ResponseMatrix: CSHorg 후 스캔에 쓸 피벗(과 프리즘 좌표계)으로 바꾸고, 비전 X~TZ 가 모두 0 이 되도록 스테이지와 헥사포드를 함께 반복 보정한다.
        /// 그 자리에서 프로브 영점을 잡고, 헥사포드 축은 그 자세 + 스캔 각도로 움직인다. Pivot 찾기는 어느 방식이든 헥사포드 0 에서 한다. 장비 확인용 임시 옵션.
        /// </summary>
        public TiltZeroMode ScanTiltZeroMode { get; set; } = TiltZeroMode.Subtract;

        /// <summary>P45/PTX 프리즘 피벗 회전 중심 계산 방식. 기본 <see cref="PrismPivotMethod.CircleFit"/> (기존 방식). 실행 시작 때의 값을 쓴다. 장비 확인용 임시 옵션.</summary>
        public PrismPivotMethod PrismPivotCalculation { get; set; } = PrismPivotMethod.CircleFit;

        /// <summary>저장된 피벗 (µm, 헥사포드 좌표계 TILTEDCS 기준 X, Y, Z). 찾은 적 없으면 null. <see cref="PivotTarget.All"/> 은 null.</summary>
        public double[] GetSavedPivot(PivotTarget target)
        {
            double[] pivot = null;
            switch (target)
            {
                case PivotTarget.TX: pivot = _pivots[0]; break;
                case PivotTarget.TY: pivot = _pivots[1]; break;
                case PivotTarget.TZ: pivot = _pivots[2]; break;
                case PivotTarget.P45: pivot = _prismPivots[0]; break;
                case PivotTarget.PTX: pivot = _prismPivots[1]; break;
            }
            return (double[])pivot?.Clone();
        }

        /// <summary>저장된 Fid Org (µm, X, Y, Z). 찾은 적 없으면 null. Scan 의 pZ 보정에 쓴다.</summary>
        public double[] GetSavedFidOrg()
        {
            return (double[])_fidOrg?.Clone();
        }

        /// <summary>
        /// 피벗을 찾아 저장한다 (PivotXYZ.txt / PrismPivot.txt). 비전 마크가 헥사포드 회전 중심에 오도록 TILTEDCS 원점을 반복해서 맞춘다.
        /// 순서: CSHorg 찾기 → 선택한 피벗 → (TX/TY/TZ 를 찾았으면) 프로브 영점과 함께 CSHorg 다시 찾기 → (TX, TY 피벗이 있으면) Fid Org 찾기 → P45/PTX.
        /// 시작 조건: 네 장비(스테이지, 헥사포드, 프로브, 비전) 연결, 전체 시스템 초기화 완료(<see cref="IsSystemInitialized"/>), 필요한 피벗 저장
        /// (TY ← TX, TZ ← TX·TY, P45 ← TY, PTX ← TZ). 속도는 중속으로 바꾸고 끝나면 저속으로 돌린다.
        /// 실행 중 진행은 <see cref="CurrentMeasureProgress"/>, 끝난 뒤 결과는 <see cref="LastMeasureResult"/> 로 본다.
        /// <see cref="StopAllAsync"/>/<see cref="EmergencyStopAllAsync"/>/<see cref="StopAxisAsync"/> 를 부르면 그 자리에서 중단한다.
        /// </summary>
        /// <returns>성공하면 true. 실패/중단이면 false (원인은 <see cref="LastError"/>, <see cref="LastMeasureResult"/>).</returns>
        public Task<bool> FindPivotAsync(PivotTarget target)
        {
            return RunMeasureAsync(T($"Pivot 찾기 ({target})", $"Pivot finding ({target})"),
                () => CheckPivotPrerequisites(target), () => RunFindPivotAsync(target));
        }

        /// <summary>
        /// 한 축을 스캔하며 비전과 프로브 값을 ResultDirectory 에 csv 로 저장한다 (SD_축_Scan_시각.csv, 프리즘은 SD_축_Prsm_시각.csv).
        /// 행정/간격은 고정 (<see cref="ScanAxis"/> 설명), 위치마다 비전 100 프레임(R_C@100) + 프로브 1 회. 스테이지 축은 감김 풀기(+23 µm 후 복귀)와
        /// 백래시 예비 이동을 하고, 끝나면 CSHorg 와 피벗 0 으로 돌아온다.
        /// probeReset = true: X~TZ 는 Fid Org 를 다시 찾고(회전축은 그 축 피벗도 다시 찾음), P45/PTX 는 프로브 영점 후 프리즘 피벗을 다시 찾는다 (찾은 값은 저장).
        /// false: 저장된 피벗/Fid Org 를 쓴다 - 회전축(TX~PTX)은 그 피벗이 저장되어 있어야 한다.
        /// 시작 조건과 정지/진행/결과 조회는 <see cref="FindPivotAsync"/> 와 같다.
        /// </summary>
        public Task<bool> ScanAsync(ScanAxis axis, bool probeReset)
        {
            return RunMeasureAsync(T($"Scan ({axis}{(probeReset ? ", Probe Reset" : "")})", $"Scan ({axis}{(probeReset ? ", probe reset" : "")})"),
                () => CheckScanPrerequisites(axis, probeReset), () => RunScanAsync(axis, probeReset));
        }

        #region 실행 틀

        private async Task<bool> RunMeasureAsync(string name, Func<string> prerequisites, Func<Task<bool>> body)
        {
            lock (_sequenceLock)
            {
                if (_measureRunning || _systemInitRunning || _tiltRunning)
                {
                    return Fail(T("다른 시퀀스(초기화/측정)가 이미 실행 중입니다", "Another sequence (init/measurement) is already running"));
                }
                _measureStopRequested = false;
                _measureRunning = true;
            }
            _tiltZeroMode = ScanTiltZeroMode;
            _prismPivotMethod = PrismPivotCalculation;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            _measureFiles = new List<string>();
            bool ok = false;
            bool aborted = false;
            string message = "";
            try
            {
                ReportMeasure(MeasureStep.Preparing, "", 0, 0);
                string problem = prerequisites();
                if (problem != null)
                {
                    Fail(problem);
                }
                else
                {
                    _log.Add(T($"{name} 시작", $"{name} started"));
                    bool wasInitialized = IsSystemInitialized || (_savedTiltedPose != null && _initializedBeforePendingPose);
                    try
                    {
                        ok = await Task.Run(body);
                    }
                    catch (Exception ex)
                    {
                        ok = false;
                        Fail(T($"{name} 실패: ", $"{name} failed: ") + ex.Message);
                    }
                    aborted = _measureStopRequested;
                    ok = ok && !aborted;
                    if (!ok && !aborted)
                    {
                        message = LastError?.Message ?? "";
                    }
                    bool restored = await Task.Run(() => FinishMeasureAsync(ok, aborted));
                    if (ok && !restored)
                    {
                        ok = false;
                        message = LastError?.Message ?? "";
                    }
                    // 시퀀스 안에서 바꾼 피벗/프로브 영점은 시퀀스의 일부이므로, 좌표계를 되돌렸으면 초기화 상태를 유지한다.
                    if (wasInitialized && restored && Stage.IsConnected && Hexapod.IsConnected && Probe.IsConnected)
                    {
                        _systemInitVersions = CurrentReferenceVersions();
                    }
                    _initializedBeforePendingPose = wasInitialized && !restored;
                }
                if (problem != null)
                {
                    message = problem;
                }
            }
            catch (Exception ex)
            {
                ok = false;
                Fail(T($"{name} 실패: ", $"{name} failed: ") + ex.Message);
                message = LastError.Message;
            }
            finally
            {
                if (aborted)
                {
                    message = T($"{name} 이(가) 정지 명령으로 중단되었습니다", $"{name} was interrupted by a stop command");
                    Fail(message);
                }
                else if (ok)
                {
                    message = T($"{name} 완료", $"{name} done");
                    _log.Add(message);
                }
                LastMeasureResult = new MeasureResult(ok, aborted, message, _measureFiles, watch.Elapsed);
                _measureProgress = new MeasureProgress(MeasureStep.None, "", 0, 0);
                _measureRunning = false;
            }
            return ok;
        }

        // 끝 처리: 헥사포드 좌표계를 시작 전 값으로, 속도를 저속으로. 중단이면 움직이지 않는다 (헥사포드가 0 이 아니면 좌표계는 다음 실행 때 되돌림).
        private async Task<bool> FinishMeasureAsync(bool ok, bool aborted)
        {
            ReportMeasure(MeasureStep.Returning, "", 0, 0);
            bool restored = true;
            if (_savedTiltedPose != null && Hexapod.IsConnected)
            {
                if (!aborted)
                {
                    restored = Track(await Hexapod.MoveAsync(Hexapod.Axes, new double[3], true), Hexapod.LastError);
                }
                restored = restored && RestoreTiltedPose();
                if (!restored)
                {
                    _log.Add(T("헥사포드 좌표계(TILTEDCS)를 시작 전 값으로 되돌리지 못했습니다. 다음 Pivot 찾기/Scan 시작 때 되돌립니다",
                        "Could not restore the hexapod coordinate system (TILTEDCS). It will be restored when the next pivot finding/scan starts"));
                }
            }
            if (Stage.IsConnected)
            {
                Track(Stage.SetSpeedLevel(SpeedLevel.Low), Stage.LastError);
            }
            if (Hexapod.IsConnected)
            {
                Track(Hexapod.SetSpeedLevel(SpeedLevel.Low), Hexapod.LastError);
            }
            return restored;
        }

        private bool RestoreTiltedPose()
        {
            double[] pose = _savedTiltedPose;
            if (pose == null)
            {
                return true;
            }
            double[] current = Hexapod.GetTiltedPose();
            if (current != null && current.Zip(pose, (a, b) => Math.Abs(a - b)).All(d => d < 1e-9))
            {
                _savedTiltedPose = null;
                return true;
            }
            if (!Track(Hexapod.SetTiltedPose(pose), Hexapod.LastError))
            {
                return false;
            }
            _savedTiltedPose = null;
            return true;
        }

        private string CheckCommonPrerequisites()
        {
            if (!Stage.IsConnected || !Hexapod.IsConnected || !Probe.IsConnected || !Vision.IsConnected)
            {
                return T("스테이지, 헥사포드, 프로브, 비전이 모두 연결되어 있어야 합니다", "Stage, hexapod, probe and vision must all be connected");
            }
            if (!Track(Probe.CheckTiltModules(), Probe.LastError))
            {
                return LastError.Message;
            }
            if (_savedTiltedPose == null && !IsSystemInitialized)
            {
                return T("전체 시스템 초기화를 먼저 하세요 (초기화 후 영점/원점/연결이 바뀌면 다시 해야 합니다)",
                    "Run system init first (again if zero/home/connection changed after it)");
            }
            return null;
        }

        private string CheckPivotPrerequisites(PivotTarget target)
        {
            string problem = CheckCommonPrerequisites();
            if (problem != null)
            {
                return problem;
            }
            switch (target)
            {
                case PivotTarget.TY:
                    return _pivots[0] == null ? NeedPivot("TX") : null;
                case PivotTarget.TZ:
                    return _pivots[0] == null || _pivots[1] == null ? NeedPivot("TX, TY") : null;
                case PivotTarget.P45:
                    return _pivots[1] == null ? NeedPivot("TY") : null;
                case PivotTarget.PTX:
                    return _pivots[2] == null ? NeedPivot("TZ") : null;
            }
            return null;
        }

        private string CheckScanPrerequisites(ScanAxis axis, bool probeReset)
        {
            string problem = CheckCommonPrerequisites();
            if (problem != null)
            {
                return problem;
            }
            switch (axis)
            {
                case ScanAxis.P45:
                    return (probeReset ? _pivots[1] : _prismPivots[0]) == null ? NeedPivot(probeReset ? "TY" : "P45") : null;
                case ScanAxis.PTX:
                    return (probeReset ? _pivots[2] : _prismPivots[1]) == null ? NeedPivot(probeReset ? "TZ" : "PTX") : null;
            }
            if (probeReset)
            {
                // Fid Org 를 TX, TY 피벗으로 찾는다. 회전축 피벗은 이어서 다시 찾는다 (TY ← TX, TZ ← TX·TY 는 이것으로 충족).
                return _pivots[0] == null || _pivots[1] == null ? NeedPivot("TX, TY") : null;
            }
            if (axis >= ScanAxis.TX && _pivots[(int)axis - 3] == null)
            {
                return NeedPivot(axis.ToString()) + T(" (또는 Probe Reset 을 체크하세요)", " (or check Probe Reset)");
            }
            return null;
        }

        private static string NeedPivot(string names)
        {
            return T($"{names} 피벗이 저장되어 있지 않습니다. Pivot 찾기를 먼저 하세요", $"{names} pivot not saved. Run pivot finding first");
        }

        // 시작: 중속, 헥사포드 0, 지난번에 못 되돌린 좌표계 복원, 시작 전 좌표계 기억.
        private async Task<bool> PrepareAsync()
        {
            if (!Track(Stage.SetSpeedLevel(SpeedLevel.Medium), Stage.LastError) || !Track(Hexapod.SetSpeedLevel(SpeedLevel.Medium), Hexapod.LastError))
            {
                return false;
            }
            if (!await HexMoveAsync(new double[3]))
            {
                return false;
            }
            if (!Ok(RestoreTiltedPose()))
            {
                return false;
            }
            double[] pose = Hexapod.GetTiltedPose();
            if (!Ok(Track(pose != null, Hexapod.LastError)))
            {
                return false;
            }
            _savedTiltedPose = pose;
            _csOrgTilt = new double[3];
            _hexBase = new double[3];
            _csOrgProbeShift = new double[3];
            return true;
        }

        #endregion

        #region 시퀀스

        private async Task<bool> RunFindPivotAsync(PivotTarget target)
        {
            if (!await PrepareAsync() || !await FindCSHorgAsync(false))
            {
                return false;
            }
            var axes = new List<int>();
            switch (target)
            {
                case PivotTarget.TX: axes.Add(0); break;
                case PivotTarget.TY: axes.Add(1); break;
                case PivotTarget.TZ: axes.Add(2); break;
                case PivotTarget.All: axes.AddRange(new[] { 0, 1, 2 }); break;
            }
            if (!await FindAxisPivotsAsync(axes))
            {
                return false;
            }
            if (axes.Count > 0)
            {
                // 참고 프로젝트 Auto Cal: 피벗 → 프로브 영점과 함께 CSHorg → Fid Org → 조건 저장
                if (!await FindCSHorgAsync(true))
                {
                    return false;
                }
                if (_pivots[0] != null && _pivots[1] != null)
                {
                    if (!await FindFidOrgAsync())
                    {
                        return false;
                    }
                    SaveMeasureCondition();
                }
                else
                {
                    _log.Add(T("TX, TY 피벗이 모두 있어야 Fid Org 를 찾습니다 - 이번에는 건너뜁니다", "Fid Org needs both TX and TY pivots - skipped"));
                }
            }

            var prism = new List<int>();
            switch (target)
            {
                case PivotTarget.P45: prism.Add(0); break;
                case PivotTarget.PTX: prism.Add(1); break;
                case PivotTarget.All: prism.AddRange(new[] { 0, 1 }); break;
            }
            foreach (int which in prism)
            {
                double[] pivot = await FindPrismPivotAsync(which);
                if (pivot == null)
                {
                    return false;
                }
                _prismPivots[which] = pivot;
                SavePrismPivots();
            }
            return await ReturnToOriginAsync();
        }

        // 0 = TX, 1 = TY, 2 = TZ 피벗을 차례로 찾아 저장한다 (CSHorg 를 찾은 뒤에 부른다).
        private async Task<bool> FindAxisPivotsAsync(IEnumerable<int> axes)
        {
            foreach (int axis in axes)
            {
                double[] pivot = await FindPivotAxisAsync(axis);
                if (pivot == null)
                {
                    return false;
                }
                _pivots[axis] = pivot;
                SavePivots();
            }
            return true;
        }

        private async Task<bool> RunScanAsync(ScanAxis axis, bool probeReset)
        {
            if (!await PrepareAsync())
            {
                return false;
            }
            if (axis == ScanAxis.P45 || axis == ScanAxis.PTX)
            {
                return await RunPrismScanAsync(axis == ScanAxis.P45 ? 0 : 1, probeReset);
            }

            // 참고 프로젝트 RunScanTest (한 축): 항상 프로브 영점과 함께 CSHorg. Probe Reset 이면 Fid Org (+ 회전축 피벗) 후 다시 CSHorg.
            if (!await FindCSHorgAsync(true))
            {
                return false;
            }
            if (probeReset)
            {
                if (!await FindFidOrgAsync())
                {
                    return false;
                }
                SaveMeasureCondition();
                if (axis >= ScanAxis.TX)
                {
                    double[] pivot = await FindPivotAxisAsync((int)axis - 3);
                    if (pivot == null)
                    {
                        return false;
                    }
                    _pivots[(int)axis - 3] = pivot;
                    SavePivots();
                }
                if (!await FindCSHorgAsync(true))
                {
                    return false;
                }
            }
            else if (_fidOrg == null)
            {
                _log.Add(T("저장된 Fid Org 가 없어 pZ 를 보정하지 않습니다", "No saved Fid Org - pZ is not compensated"));
            }
            if (_tiltZeroMode != TiltZeroMode.Subtract
                && !await FindTiltZeroAsync(axis >= ScanAxis.TX ? _pivots[(int)axis - 3] : new double[3], 0, axis.ToString()))
            {
                return false;
            }

            List<ScanRow> rows = await ScanAxisAsync((Axis)(int)axis);
            if (rows == null)
            {
                return false;
            }
            SaveScanCsv($"{axis}_Scan", rows, false);
            if (axis == ScanAxis.TX)
            {
                SaveScanCsv("TY_Prsm", rows, true);
            }
            return true;
        }

        // 참고 프로젝트 Prism45Test (P45: TY 회전 → TZ_Prsm, PTX: TZ 회전 → TX_Prsm)
        private async Task<bool> RunPrismScanAsync(int which, bool probeReset)
        {
            Axis axis = which == 0 ? Axis.TY : Axis.TZ;
            string fileAxis = which == 0 ? "TZ" : "TX";
            if (!await FindCSHorgAsync(probeReset))
            {
                return false;
            }
            if (probeReset)
            {
                double[] found = await FindPrismPivotAsync(which);
                if (found == null)
                {
                    return false;
                }
                _prismPivots[which] = found;
                SavePrismPivots();
            }
            double[] pivot = _prismPivots[which];
            _log.Add(string.Format(CultureInfo.InvariantCulture, T("프리즘 피벗 {0}: {1:0.0000}, {2:0.0000}, {3:0.0000} µm", "Prism pivot {0}: {1:0.0000}, {2:0.0000}, {3:0.0000} um"),
                which == 0 ? "P45" : "PTX", pivot[0], pivot[1], pivot[2]));
            if (!await StageMoveAsync(_csOrgStage) || !await HexMoveAsync(new double[3]) || !SetPivotPose(pivot, PrismCSAngleDeg) || !await DelayAsync(400))
            {
                return false;
            }
            // 영점 자세 방식이면 프리즘 좌표계에서 비전 TX~TZ = 0 자세를 찾는다 (그 자리에서 프로브 영점 - Probe Reset 과 상관없이).
            if (_tiltZeroMode != TiltZeroMode.Subtract
                && (!await FindTiltZeroAsync(pivot, PrismCSAngleDeg, which == 0 ? "P45" : "PTX") || !await HexMoveAsync(_hexBase) || !await DelayAsync(400)))
            {
                return false;
            }
            double baseAngle = _hexBase[(int)axis - 3];

            var positions = Positions(PrismStroke, PrismStep);
            var rows = new List<ScanRow>();
            ReportMeasure(MeasureStep.Scanning, which == 0 ? "P45" : "PTX", 0, positions.Count);
            if (!await HexMoveAxisAsync(axis, baseAngle - PrismStroke - 10) || !await DelayAsync(400))
            {
                return false;
            }
            for (int i = 0; i < positions.Count; i++)
            {
                if (!await HexMoveAxisAsync(axis, baseAngle + positions[i]) || !await DelayAsync(400) || !await MeasureRowsAsync(rows, ScanFrames))
                {
                    return false;
                }
                ReportMeasure(MeasureStep.Scanning, which == 0 ? "P45" : "PTX", i + 1, positions.Count);
            }
            if (!await HexMoveAxisAsync(axis, baseAngle))
            {
                return false;
            }
            SaveScanCsv($"{fileAxis}_Prsm", rows, true);
            return await HexMoveAsync(new double[3]) && SetPivotPose(new double[3], 0);
        }

        // CSHorg 찾기: 비전 X, Y, Z 가 0.1 µm 안에 들 때까지 스테이지를 (−비전값) 만큼 옮긴다 (최대 10 회).
        // resetProbe 면 그 위치에서 프로브 영점 + 비전 TX, TY, TZ 를 기억한다 (아니면 비전 TX, TY, TZ 보정 0 - 참고 프로젝트와 같음).
        private async Task<bool> FindCSHorgAsync(bool resetProbe)
        {
            ReportMeasure(MeasureStep.FindCSHorg, "", 0, CSHorgMaxIterations);
            _csOrgTilt = new double[3];
            _hexBase = new double[3];
            if (!await HexMoveAsync(new double[3]) || !SetPivotPose(new double[3], 0))
            {
                return false;
            }
            double[] org = Stage.GetPositions();
            if (!Ok(Track(org != null, Stage.LastError)))
            {
                return false;
            }
            var next = new double[3];
            double[] mark = null;
            bool converged = false;
            for (int itr = 0; itr < CSHorgMaxIterations; itr++)
            {
                if (!await StageMoveAsync(org.Zip(next, (a, b) => a + b).ToArray()) || !await DelayAsync(600))
                {
                    return false;
                }
                mark = await MarkAsync();
                if (mark == null)
                {
                    return false;
                }
                ReportMeasure(MeasureStep.FindCSHorg, "", itr + 1, CSHorgMaxIterations);
                _log.Add(string.Format(CultureInfo.InvariantCulture, "CSHorg itr {0}: X {1:0.000}, Y {2:0.000}, Z {3:0.000} um", itr + 1, mark[0], mark[1], mark[2]));
                if (Math.Abs(mark[0]) < CSHorgTolerance && Math.Abs(mark[1]) < CSHorgTolerance && Math.Abs(mark[2]) < CSHorgTolerance)
                {
                    converged = true;
                    break;
                }
                for (int k = 0; k < 3; k++)
                {
                    next[k] -= mark[k];
                }
            }
            if (!converged)
            {
                _log.Add(T($"CSHorg 가 {CSHorgMaxIterations} 회 안에 {CSHorgTolerance} µm 안으로 들어오지 않았습니다 (마지막 위치로 진행)",
                    $"CSHorg did not converge within {CSHorgTolerance} um in {CSHorgMaxIterations} iterations (continuing with the last position)"));
            }
            _csOrgStage = org.Zip(next, (a, b) => a + b).ToArray();
            if (resetProbe)
            {
                if (!Ok(Track(Probe.ZeroAll(), Probe.LastError)))
                {
                    return false;
                }
                _csOrgTilt = new[] { mark[3], mark[4], mark[5] };
                _csOrgProbeShift = new double[3];
            }
            _log.Add(string.Format(CultureInfo.InvariantCulture,
                T("CSHorg: 스테이지 X {0:0.000}, Y {1:0.000}, Z {2:0.000} µm / 비전 TX {3:0.0000}, TY {4:0.0000}, TZ {5:0.0000} arcmin{6}",
                  "CSHorg: stage X {0:0.000}, Y {1:0.000}, Z {2:0.000} um / vision TX {3:0.0000}, TY {4:0.0000}, TZ {5:0.0000} arcmin{6}"),
                _csOrgStage[0], _csOrgStage[1], _csOrgStage[2], mark[3], mark[4], mark[5], resetProbe ? T(" (프로브 영점)", " (probes zeroed)") : ""));
            return true;
        }

        // 비전 TX, TY, TZ = 0 자세 찾기 (ScanTiltZeroMode = Direct / ResponseMatrix, 참고 프로젝트에는 없음).
        // 헥사포드 0 에서 스캔에 쓸 피벗(과 좌표계 각도)으로 바꾼 뒤, 헥사포드는 비전 TX~TZ 로, 스테이지는 비전 X~Z 로 함께 반복 보정한다.
        // 피벗에 따라 같은 각도로 가도 마크 위치가 달라지므로 (피벗 0 이면 37' 에 약 150 µm), 스캔 피벗으로 찾아야 스캔 시작점이 비전 0 이 된다.
        // 찾은 자세 = Scan 기준 (_hexBase, _csOrgStage). 그 자리에서 프로브 영점을 잡고, 남은 비전 TX~TZ 는 측정값에서 뺀다.
        private async Task<bool> FindTiltZeroAsync(double[] pivotUm, double angleDeg, string target)
        {
            ReportMeasure(MeasureStep.FindTiltZero, target, 0, TiltZeroMaxIterations);
            _csOrgTilt = new double[3];
            _hexBase = new double[3];
            if (!await StageMoveAsync(_csOrgStage) || !await HexMoveAsync(new double[3]) || !SetPivotPose(pivotUm, angleDeg) || !await DelayAsync(400))
            {
                return false;
            }
            double[,] inverse = null;
            if (_tiltZeroMode == TiltZeroMode.ResponseMatrix)
            {
                inverse = await MeasureTiltResponseAsync(target);
                if (inverse == null)
                {
                    return false;
                }
            }

            var hex = new double[3];
            var stage = (double[])_csOrgStage.Clone();
            double[] mark = null;
            double firstTilt = 0;
            bool converged = false;
            bool hexHeld = false;   // 각도가 한 번 들어오면 헥사포드는 고정하고 스테이지만 맞춘다 (비전 각도 흔들림을 따라가지 않게)
            for (int itr = 0; itr < TiltZeroMaxIterations; itr++)
            {
                if (!await HexMoveAsync(hex) || !await StageMoveAsync(stage) || !await DelayAsync(600))
                {
                    return false;
                }
                mark = await MarkAsync();
                if (mark == null)
                {
                    return false;
                }
                double tilt = Math.Max(Math.Abs(mark[3]), Math.Max(Math.Abs(mark[4]), Math.Abs(mark[5])));
                ReportMeasure(MeasureStep.FindTiltZero, target, itr + 1, TiltZeroMaxIterations);
                _log.Add(string.Format(CultureInfo.InvariantCulture,
                    "Tilt zero ({0}, {1}) itr {2}: hexapod TX {3:0.0000}, TY {4:0.0000}, TZ {5:0.0000} / vision X {6:0.000}, Y {7:0.000}, Z {8:0.000} um, TX {9:0.0000}, TY {10:0.0000}, TZ {11:0.0000} arcmin",
                    target, _tiltZeroMode, itr + 1, hex[0], hex[1], hex[2], mark[0], mark[1], mark[2], mark[3], mark[4], mark[5]));
                if (!hexHeld && tilt < TiltZeroTolerance)
                {
                    hexHeld = true;
                    _log.Add(T($"Tilt zero ({target}): 각도가 들어와 헥사포드를 고정하고 스테이지만 맞춥니다",
                        $"Tilt zero ({target}): angles in tolerance, holding the hexapod and correcting the stage only"));
                }
                else if (hexHeld && tilt > TiltZeroHoldLimit)
                {
                    hexHeld = false;
                    _log.Add(T($"Tilt zero ({target}): 각도가 {TiltZeroHoldLimit}' 를 넘어 헥사포드 보정을 다시 합니다",
                        $"Tilt zero ({target}): angles exceeded {TiltZeroHoldLimit}', correcting the hexapod again"));
                }
                if (hexHeld && Math.Abs(mark[0]) < CSHorgTolerance && Math.Abs(mark[1]) < CSHorgTolerance && Math.Abs(mark[2]) < CSHorgTolerance)
                {
                    converged = true;
                    break;
                }
                if (itr == 0)
                {
                    firstTilt = tilt;
                }
                else if (tilt > 2 * firstTilt + 1)
                {
                    return Fail(T($"비전 TX, TY, TZ 영점 찾기가 발산합니다 ({_tiltZeroMode}, 처음 {firstTilt:0.000}' → {tilt:0.000}')",
                        $"Vision TX, TY, TZ zero search is diverging ({_tiltZeroMode}, first {firstTilt:0.000}' -> {tilt:0.000}')"));
                }
                if (itr == TiltZeroMaxIterations - 1)
                {
                    break;   // 마지막으로 잰 자리에 머문다
                }
                double[] v = { mark[3], mark[4], mark[5] };
                double[] d = inverse == null ? v : MeasureMath.MatVec(inverse, v);
                for (int k = 0; k < 3; k++)
                {
                    if (!hexHeld)
                    {
                        hex[k] -= d[k];
                    }
                    stage[k] -= mark[k];
                }
            }
            if (!converged)
            {
                double tilt = Math.Max(Math.Abs(mark[3]), Math.Max(Math.Abs(mark[4]), Math.Abs(mark[5])));
                double pos = Math.Max(Math.Abs(mark[0]), Math.Max(Math.Abs(mark[1]), Math.Abs(mark[2])));
                if (tilt > TiltZeroAcceptable || pos > 1)
                {
                    return Fail(T($"비전 TX, TY, TZ 영점이 {TiltZeroMaxIterations} 회 안에 들어오지 않았습니다 (남은 각도 {tilt:0.000}', 위치 {pos:0.000} µm)",
                        $"Vision TX, TY, TZ zero not reached in {TiltZeroMaxIterations} iterations (remaining {tilt:0.000}', {pos:0.000} um)"));
                }
                _log.Add(T($"비전 TX, TY, TZ 영점이 {TiltZeroTolerance}' 안으로 들어오지 않았습니다 (남은 값은 측정값에서 빼고 진행)",
                    $"Vision TX, TY, TZ zero did not converge within {TiltZeroTolerance}' (continuing; the remainder is subtracted)"));
            }

            // 프로브 영점을 이 자리로 옮긴다. pZ 보정의 CSHorgProbe 는 이전 영점 기준이므로 옮긴 양을 기억한다.
            double[] before = Probe.ReadCorrected();
            if (!Ok(Track(before != null, Probe.LastError)))
            {
                return false;
            }
            double[] g = before.Select((value, i) => value * ProbeTiltCorrection.Signs[i]).ToArray();
            double[] shift = { g[0], g[1], (g[5] + g[6]) / 2 };
            if (!Ok(Track(Probe.ZeroAll(), Probe.LastError)))
            {
                return false;
            }
            for (int k = 0; k < 3; k++)
            {
                _csOrgProbeShift[k] += shift[k];
            }
            _hexBase = hex;
            _csOrgStage = stage;
            _csOrgTilt = new[] { mark[3], mark[4], mark[5] };
            _log.Add(string.Format(CultureInfo.InvariantCulture,
                T("비전 영점 자세 ({0}): 헥사포드 TX {1:0.0000}, TY {2:0.0000}, TZ {3:0.0000} arcmin / 스테이지 X {4:0.000}, Y {5:0.000}, Z {6:0.000} µm / 남은 비전 TX {7:0.0000}, TY {8:0.0000}, TZ {9:0.0000} arcmin (프로브 영점)",
                  "Vision zero pose ({0}): hexapod TX {1:0.0000}, TY {2:0.0000}, TZ {3:0.0000} arcmin / stage X {4:0.000}, Y {5:0.000}, Z {6:0.000} um / remaining vision TX {7:0.0000}, TY {8:0.0000}, TZ {9:0.0000} arcmin (probes zeroed)"),
                target, hex[0], hex[1], hex[2], stage[0], stage[1], stage[2], mark[3], mark[4], mark[5]));
            SaveMeasureCondition();
            return true;
        }

        // 응답 행렬: 지금 자세(헥사포드 0, 스캔 좌표계)에서 헥사포드 TX, TY, TZ 를 하나씩 +5 arcmin 움직였을 때의 비전 TX, TY, TZ 변화.
        // 반환 = 역행렬 (비전 각도 → 헥사포드 이동량). 끝나면 헥사포드 0.
        private async Task<double[,]> MeasureTiltResponseAsync(string target)
        {
            double[] m0 = await MarkAsync();
            if (m0 == null)
            {
                return null;
            }
            var response = new double[3, 3];
            for (int k = 0; k < 3; k++)
            {
                var move = new double[3];
                move[k] = TiltResponseStep;
                if (!await HexMoveAsync(move) || !await DelayAsync(600))
                {
                    return null;
                }
                double[] m = await MarkAsync();
                if (m == null)
                {
                    return null;
                }
                for (int r = 0; r < 3; r++)
                {
                    response[r, k] = (m[3 + r] - m0[3 + r]) / TiltResponseStep;
                }
            }
            if (!await HexMoveAsync(new double[3]))
            {
                return null;
            }
            string F(int r) => string.Format(CultureInfo.InvariantCulture, "[{0:0.0000} {1:0.0000} {2:0.0000}]", response[r, 0], response[r, 1], response[r, 2]);
            _log.Add($"Tilt response ({target}, vision TX/TY/TZ per hexapod TX/TY/TZ): {F(0)} {F(1)} {F(2)}");
            double[,] inverse = MeasureMath.Inverse3(response, TiltResponseMinDet);
            if (inverse == null)
            {
                Fail(T("응답 행렬의 역행렬을 구할 수 없습니다 (비전 각도가 헥사포드 이동에 반응하지 않음)",
                    "Cannot invert the response matrix (vision angles do not respond to hexapod moves)"));
            }
            return inverse;
        }

        // 참고 프로젝트 FindFidorg: TX 회전(TX 피벗)으로 Y, TY 회전(TY 피벗)으로 X 를 4 회 평균. Z = 0.
        private async Task<bool> FindFidOrgAsync()
        {
            ReportMeasure(MeasureStep.FindFidOrg, "", 0, FidOrgIterations * 2);
            if (!await StageMoveAsync(_csOrgStage) || !await HexMoveAsync(new double[3]) || !SetPivotPose(new double[3], 0) || !await DelayAsync(200))
            {
                return false;
            }
            var first = new List<ScanRow>();
            if (!await MeasureRowsAsync(first, MarkFrames, average: true))
            {
                return false;
            }
            double[] g0 = first[0].G;
            _csOrgProbe = new[] { g0[0], g0[1], (g0[5] + g0[6]) / 2 };

            var fid = new double[3];
            for (int part = 0; part < 2; part++)
            {
                Axis axis = part == 0 ? Axis.TX : Axis.TY;
                double[] targets = part == 0 ? new double[] { -160, -150, 0, 150, 0 } : new double[] { -175, -170, 0, 170, 0 };
                int angleColumn = part == 0 ? 3 : 4;
                if (!SetPivotPose(_pivots[part], 0) || !await DelayAsync(200))
                {
                    return false;
                }
                double sum = 0;
                double phiUp = 0, phiDown = 0;
                for (int itr = 0; itr < FidOrgIterations; itr++)
                {
                    var rows = new List<ScanRow>();
                    for (int i = 0; i < targets.Length; i++)
                    {
                        if (!await HexMoveAxisAsync(axis, targets[i]) || (i > 0 && i < 4 && !await DelayAsync(400)) || !await MeasureRowsAsync(rows, MarkFrames, average: true))
                        {
                            return false;
                        }
                    }
                    ReportMeasure(MeasureStep.FindFidOrg, axis.ToString(), part * FidOrgIterations + itr + 1, FidOrgIterations * 2);
                    phiUp = rows[3].P[angleColumn] - rows[2].P[angleColumn];
                    phiDown = rows[2].P[angleColumn] - rows[1].P[angleColumn];
                    if (phiUp == 0 || phiDown == 0)
                    {
                        continue;
                    }
                    double dZup = (rows[3].G[5] + rows[3].G[6] - rows[2].G[5] - rows[2].G[6]) / 2;
                    double dZdown = (rows[2].G[5] + rows[2].G[6] - rows[1].G[5] - rows[1].G[6]) / 2;
                    double lUp = dZup / Math.Tan(phiUp * MeasureMath.MinToRad);
                    double lDown = dZdown / Math.Tan(phiDown * MeasureMath.MinToRad);
                    sum += (lUp + lDown) / 2;
                }
                if (phiUp == 0 || phiDown == 0)
                {
                    return Fail(T($"Fid Org 를 찾지 못했습니다 ({axis} 회전에서 프로브 각도 변화 없음)", $"Fid Org not found (no probe angle change on {axis} rotation)"));
                }
                fid[part == 0 ? 1 : 0] = sum / FidOrgIterations;
            }
            _fidOrg = fid;
            _log.Add(string.Format(CultureInfo.InvariantCulture, T("Fid Org: X {0:0.000}, Y {1:0.000} µm", "Fid Org: X {0:0.000}, Y {1:0.000} um"), fid[0], fid[1]));
            return await HexMoveAsync(new double[3]) && SetPivotPose(new double[3], 0);
        }

        // 참고 프로젝트 FindPivot (axis 0 = TX, 1 = TY, 2 = TZ). 회전 전후 비전 위치 차이가 0.2 µm 안이면 수렴.
        private async Task<double[]> FindPivotAxisAsync(int axis)
        {
            string name = ((Axis)(axis + 3)).ToString();
            double[] pivot;
            switch (axis)
            {
                case 0: pivot = new[] { 0, 0, DefaultPivotZ }; break;
                case 1: pivot = new[] { 0, 0, _pivots[0][2] }; break;
                default: pivot = new[] { _pivots[1][0], _pivots[0][1], DefaultPivotZ }; break;
            }
            ReportMeasure(MeasureStep.FindPivot, name, 0, PivotMaxIterations);
            if (!await StageMoveAsync(_csOrgStage) || !await HexMoveAsync(new double[3]) || !SetPivotPose(new double[3], 0) || !await DelayAsync(400))
            {
                return null;
            }
            Axis hexAxis = (Axis)(axis + 3);
            for (int itr = 1; itr <= PivotMaxIterations; itr++)
            {
                double[] targets;
                if (axis == 0)
                {
                    targets = itr < 2 ? new double[] { -155, -150, 0, 150, 0 } : new double[] { -165, -160, 0, 160, 0 };
                }
                else if (axis == 1)
                {
                    targets = new double[] { -175, -170, 0, 170, 0 };
                }
                else
                {
                    targets = new double[] { -185, -180, 0, 180, 0 };
                }
                if (!SetPivotPose(pivot, 0))
                {
                    return null;
                }
                var rows = new List<double[]>();
                for (int i = 0; i < targets.Length; i++)
                {
                    if (!await HexMoveAxisAsync(hexAxis, targets[i]) || (i > 0 && i < 4 && !await DelayAsync(400)))
                    {
                        return null;
                    }
                    double[] mark = await MarkAsync();
                    if (mark == null)
                    {
                        return null;
                    }
                    rows.Add(mark);
                }
                ReportMeasure(MeasureStep.FindPivot, name, itr, PivotMaxIterations);
                // 수렴 판정에 쓰는 두 성분: TX → Y, Z / TY → X, Z / TZ → X, Y
                int c1 = axis == 0 ? 1 : 0;
                int c2 = axis == 2 ? 1 : 2;
                double d1 = rows[3][c1] - rows[1][c1];
                double d2 = rows[3][c2] - rows[1][c2];
                string[] names = { "dx", "dy", "dz" };
                _log.Add(string.Format(CultureInfo.InvariantCulture, "{0} pivot itr {1}: {2} {3:0.000}, {4} {5:0.000} um (pivot {6:0.0}, {7:0.0}, {8:0.0})",
                    name, itr, names[c1], d1, names[c2], d2, pivot[0], pivot[1], pivot[2]));
                if (Math.Abs(d1) < PivotTolerance && Math.Abs(d2) < PivotTolerance)
                {
                    _log.Add(string.Format(CultureInfo.InvariantCulture, T("{0} 피벗: {1:0.000}, {2:0.000}, {3:0.000} µm", "{0} pivot: {1:0.000}, {2:0.000}, {3:0.000} um"),
                        name, pivot[0], pivot[1], pivot[2]));
                    return await HexMoveAsync(new double[3]) && SetPivotPose(new double[3], 0) ? pivot : null;
                }
                if (itr == PivotMaxIterations)
                {
                    break;
                }
                double[] updated = UpdatePivot(axis, pivot, rows);
                if (updated == null)
                {
                    Fail(T($"{name} 피벗 계산 실패 (회전 각도 변화 없음)", $"{name} pivot calculation failed (no rotation angle change)"));
                    return null;
                }
                pivot = updated;
            }
            Fail(T($"{name} 피벗이 {PivotMaxIterations} 회 안에 수렴하지 않았습니다 (저장하지 않음)", $"{name} pivot did not converge in {PivotMaxIterations} iterations (not saved)"));
            return null;
        }

        // 참고 프로젝트 FindPivot 의 피벗 갱신식 (세 쌍 1-3, 1-2, 2-3 의 2차원 회전 중심 평균, X, Y 는 ±4000 µm 로 제한).
        // TZ 는 참고 프로젝트대로 세 쌍 모두 각도로 [3] − [1] 을 쓴다.
        private static double[] UpdatePivot(int axis, double[] pivot, List<double[]> rows)
        {
            double[] Plane(double[] r)
            {
                switch (axis)
                {
                    case 0: return new[] { r[1], -r[2] };   // TX: (Y, −Z)
                    case 1: return new[] { -r[0], -r[2] };  // TY: (−X, −Z)
                    default: return new[] { -r[0], r[1] };  // TZ: (−X, Y)
                }
            }
            int angleColumn = axis + 3;
            int[][] pairs = { new[] { 1, 3 }, new[] { 1, 2 }, new[] { 2, 3 } };
            double[] xref = Plane(rows[2]);
            double s0 = 0, s1 = 0;
            foreach (int[] pair in pairs)
            {
                double angle = axis == 2
                    ? rows[3][angleColumn] - rows[1][angleColumn]
                    : rows[pair[1]][angleColumn] - rows[pair[0]][angleColumn];
                if (Math.Abs(angle) < 1e-9)
                {
                    return null;
                }
                double[] c = MeasureMath.RotationCenter2D(angle, Plane(rows[pair[0]]), Plane(rows[pair[1]]));
                double e0 = c[0] - xref[0];
                double e1 = c[1] - xref[1];
                switch (axis)
                {
                    case 0: s0 += pivot[1] - e0; s1 += pivot[2] + e1; break;   // Y, Z
                    case 1: s0 += pivot[0] + e0; s1 += pivot[2] + e1; break;   // X, Z
                    default: s0 += pivot[0] + e0; s1 += pivot[1] - e1; break;  // X, Y
                }
            }
            double[] result;
            switch (axis)
            {
                case 0: result = new[] { 0, s0 / 3, s1 / 3 }; break;
                case 1: result = new[] { s0 / 3, 0, s1 / 3 }; break;
                default: result = new[] { s0 / 3, s1 / 3, DefaultPivotZ }; break;
            }
            result[0] = Math.Max(-PivotClamp, Math.Min(PivotClamp, result[0]));
            result[1] = Math.Max(-PivotClamp, Math.Min(PivotClamp, result[1]));
            return result;
        }

        // 참고 프로젝트 FindPrismCSPivot(axis, 0): 45° 좌표계에서 TY(P45) / TZ(PTX) 를 ±2.8° 돌린 5 점으로 원을 맞추고,
        // 원 중심이 마크(0,0,0)에 오도록 피벗을 옮긴다. 오차 12 µm 미만이면 그 반복에 쓴 피벗을 저장.
        private async Task<double[]> FindPrismPivotAsync(int which)
        {
            string name = which == 0 ? "P45" : "PTX";
            Axis axis = which == 0 ? Axis.TY : Axis.TZ;
            double[] pivot = (double[])_pivots[which == 0 ? 1 : 2].Clone();
            double[] targetsDeg = { -2.8, -1.4, 0, 1.4, 2.8 };
            ReportMeasure(MeasureStep.FindPrismPivot, name, 0, PrismPivotMaxIterations);
            if (!await StageMoveAsync(_csOrgStage) || !await HexMoveAsync(new double[3]))
            {
                return null;
            }
            for (int itr = 1; itr <= PrismPivotMaxIterations; itr++)
            {
                if (!SetPivotPose(pivot, PrismCSAngleDeg) || !await HexMoveAxisAsync(axis, -190) || !await DelayAsync(300))
                {
                    return null;
                }
                var points = new double[targetsDeg.Length, 3];
                var marks = new double[targetsDeg.Length][];
                for (int i = 0; i < targetsDeg.Length; i++)
                {
                    if (!await HexMoveAxisAsync(axis, targetsDeg[i] * 60) || !await DelayAsync(400))
                    {
                        return null;
                    }
                    double[] mark = await MarkAsync();
                    if (mark == null)
                    {
                        return null;
                    }
                    marks[i] = mark;
                    points[i, 0] = mark[0];
                    points[i, 1] = mark[1];
                    points[i, 2] = mark[2];
                }
                if (!await HexMoveAxisAsync(axis, 0))
                {
                    return null;
                }
                double[] circle;
                if (_prismPivotMethod == PrismPivotMethod.KnownAngle)
                {
                    // 가운데 점(0°) 기준 회전량 = 비전 TX, TY, TZ 변화
                    int mid = targetsDeg.Length / 2;
                    double[][] xyz = marks.Select(m => new[] { m[0], m[1], m[2] }).ToArray();
                    double[][] rotations = marks.Select(m => new[] { m[3] - marks[mid][3], m[4] - marks[mid][4], m[5] - marks[mid][5] }
                        .Select(v => v * MeasureMath.MinToRad).ToArray()).ToArray();
                    circle = MeasureMath.RotationCenter3D(xyz, rotations, mid, MeasureMath.VisionRotationSign, out double residual);
                    // 확인용: 반대 부호의 잔차. 반경이 클 때 이쪽이 훨씬 작으면 VisionRotationSign 이 틀린 것이다.
                    MeasureMath.RotationCenter3D(xyz, rotations, mid, -MeasureMath.VisionRotationSign, out double otherResidual);
                    _log.Add(string.Format(CultureInfo.InvariantCulture, "{0} pivot itr {1}: known-angle residual {2:0.000} um (opposite sign {3:0.000} um)",
                        name, itr, residual, otherResidual));
                }
                else
                {
                    circle = MeasureMath.PseudoCircle(points, out _);
                }
                double h = -circle[0], k = -circle[1], l = -circle[2];
                double err = Math.Sqrt(h * h + k * k + l * l);
                ReportMeasure(MeasureStep.FindPrismPivot, name, itr, PrismPivotMaxIterations);
                _log.Add(string.Format(CultureInfo.InvariantCulture, "{0} pivot itr {1}: center {2:0.0}, {3:0.0}, {4:0.0} um, r {5:0.0} um, error {6:0.00} um (pivot {7:0.0}, {8:0.0}, {9:0.0})",
                    name, itr, circle[0], circle[1], circle[2], circle[3], err, pivot[0], pivot[1], pivot[2]));
                _pivotCompareObserver?.Invoke(itr, pivot, marks, err);   // [임시] 방식 비교 측정 (ValidationSystem.PivotCompare.cs)
                if (double.IsNaN(err))
                {
                    Fail(T($"{name} 피벗 계산 실패 (원 맞춤 실패)", $"{name} pivot calculation failed (circle fit)"));
                    return null;
                }
                if (err < (_prismPivotMethod == PrismPivotMethod.KnownAngle ? 5 : PrismPivotTolerance))
                {
                    _log.Add(string.Format(CultureInfo.InvariantCulture, T("{0} 피벗: {1:0.000}, {2:0.000}, {3:0.000} µm", "{0} pivot: {1:0.000}, {2:0.000}, {3:0.000} um"),
                        name, pivot[0], pivot[1], pivot[2]));
                    return SetPivotPose(new double[3], 0) ? pivot : null;
                }
                double speed = itr > 4 ? 0.5 : 0.7;
                pivot = new[] { pivot[0] + h * speed, pivot[1] + k * speed, pivot[2] + l * speed };
            }
            SetPivotPose(new double[3], 0);
            Fail(T($"{name} 피벗이 {PrismPivotMaxIterations} 회 안에 수렴하지 않았습니다 (저장하지 않음)", $"{name} pivot did not converge in {PrismPivotMaxIterations} iterations (not saved)"));
            return null;
        }

        // 참고 프로젝트 ScanAxis (+ 회전축은 ScanTXTYTZ). 끝나면 CSHorg, 헥사포드 0, 피벗 0.
        private async Task<List<ScanRow>> ScanAxisAsync(Axis axis)
        {
            var rows = new List<ScanRow>();
            return await SweepAxisAsync(axis, ScanStroke[(int)axis], ScanStep[(int)axis], axis.ToString(), _ => MeasureRowsAsync(rows, ScanFrames)) ? rows : null;
        }

        // 한 축을 −stroke 부터 +stroke 까지 움직이며 위치마다 measure(기준에서의 위치)를 부른다. name 은 진행 표시용.
        private async Task<bool> SweepAxisAsync(Axis axis, double stroke, double step, string name, Func<double, Task<bool>> measure)
        {
            int index = (int)axis;
            bool linear = index < 3;
            // 피벗은 헥사포드 0 에서 바꾸고, 그 다음 기준 자세(_hexBase, Subtract 방식이면 0)로 간다
            if (!await StageMoveAsync(_csOrgStage) || !await HexMoveAsync(new double[3])
                || !SetPivotPose(linear ? new double[3] : _pivots[index - 3], 0) || !await HexMoveAsync(_hexBase) || !await DelayAsync(400))
            {
                return false;
            }
            double baseAngle = linear ? 0 : _hexBase[index - 3];
            var positions = Positions(stroke, step);
            ReportMeasure(MeasureStep.Scanning, name, 0, positions.Count);
            if (linear)
            {
                double org = _csOrgStage[index];
                if (!await StageMoveAxisAsync(axis, org - stroke))
                {
                    return false;
                }
                foreach (double backlash in new double[] { 300, 200, 100 })
                {
                    if (!await StageMoveAxisAsync(axis, org - (stroke + backlash)) || !await DelayAsync(100))
                    {
                        return false;
                    }
                }
                for (int i = 0; i < positions.Count; i++)
                {
                    double pos = org + positions[i];
                    if (!await StageMoveAxisAsync(axis, pos + ScanUnwindUm) || !await StageMoveAxisAsync(axis, pos)
                        || !await DelayAsync((axis == Axis.Z ? 300 : 200) + 100) || !await measure(positions[i]))
                    {
                        return false;
                    }
                    ReportMeasure(MeasureStep.Scanning, name, i + 1, positions.Count);
                }
            }
            else
            {
                foreach (double backlash in new double[] { 15, 10, 5 })
                {
                    if (!await HexMoveAxisAsync(axis, baseAngle - (stroke + backlash)))
                    {
                        return false;
                    }
                }
                for (int i = 0; i < positions.Count; i++)
                {
                    if (!await HexMoveAxisAsync(axis, baseAngle + positions[i]) || !await DelayAsync(400) || !await measure(positions[i]))
                    {
                        return false;
                    }
                    ReportMeasure(MeasureStep.Scanning, name, i + 1, positions.Count);
                }
            }
            return await ReturnToOriginAsync();
        }

        private async Task<bool> ReturnToOriginAsync()
        {
            ReportMeasure(MeasureStep.Returning, "", 0, 0);
            return await HexMoveAsync(new double[3]) && SetPivotPose(new double[3], 0) && await StageMoveAsync(_csOrgStage);
        }

        // −stroke 부터 step 간격으로 +stroke 에 닿을 때까지 (참고 프로젝트와 같은 개수)
        private static List<double> Positions(double stroke, double step)
        {
            var positions = new List<double>();
            for (int i = 0; ; i++)
            {
                double pos = -stroke + i * step;
                positions.Add(pos);
                if (pos >= stroke - 1e-9)
                {
                    break;
                }
            }
            return positions;
        }

        #endregion

        #region 측정

        // 한 행: 비전 X, Y, Z, TX, TY, TZ (TX~TZ 는 CSHorg 값을 뺀 값), 비전 프리즘 TX, TY, TZ, 프로브 pX..pTZ, 참고 프로젝트 부호의 프로브 7 값.
        private class ScanRow
        {
            public double[] V;
            public double[] Prism;
            public double[] P;
            public double[] G;
        }

        // 비전 4 프레임 평균 X, Y, Z, TX, TY, TZ (TX~TZ 는 CSHorg 값을 뺀 값). 프레임에 오류값이 있으면 실패.
        private async Task<double[]> MarkAsync()
        {
            VisionResult result = await GrabAsync(MarkFrames);
            if (result == null)
            {
                return null;
            }
            for (int i = 0; i < result.FrameCount; i++)
            {
                if (result.ErrorValueAt(i) != null)
                {
                    Fail(VisionErrorText(result.ErrorValueAt(i).Value));
                    return null;
                }
            }
            double[][] columns = { result.X, result.Y, result.Z, result.TX, result.TY, result.TZ };
            var mark = columns.Select(c => c.Average()).ToArray();
            for (int k = 0; k < 3; k++)
            {
                mark[3 + k] -= _csOrgTilt[k];
            }
            return mark;
        }

        // 프로브 1 회 + 비전 frames 프레임. average 면 프레임 평균 한 행, 아니면 프레임마다 한 행 (오류값 프레임은 건너뜀).
        private async Task<bool> MeasureRowsAsync(List<ScanRow> rows, int frames, bool average = false)
        {
            if (CheckMeasureAborted())
            {
                return false;
            }
            double[] corrected = Probe.ReadCorrected();
            if (!Ok(Track(corrected != null, Probe.LastError)))
            {
                return false;
            }
            double[] g = corrected.Select((v, i) => v * ProbeTiltCorrection.Signs[i]).ToArray();
            double[] p = ProbeColumns(g);

            VisionResult result = await GrabAsync(frames);
            if (result == null)
            {
                return false;
            }
            double[] prismOffset = MeasureMath.PrismOfOffset(_csOrgTilt[0], _csOrgTilt[1], _csOrgTilt[2]);
            var valid = Enumerable.Range(0, result.FrameCount).Where(i => result.ErrorValueAt(i) == null).ToList();
            if (valid.Count == 0 || (average && valid.Count != result.FrameCount))
            {
                double error = Enumerable.Range(0, result.FrameCount).Select(i => result.ErrorValueAt(i)).First(v => v != null).Value;
                return Fail(VisionErrorText(error));
            }
            if (valid.Count < result.FrameCount)
            {
                _log.Add(T($"비전 오류 프레임 {result.FrameCount - valid.Count}/{result.FrameCount} 개는 저장하지 않습니다",
                    $"{result.FrameCount - valid.Count}/{result.FrameCount} vision frames with error values are not saved"));
            }
            ScanRow Row(IEnumerable<int> frameIndexes)
            {
                var idx = frameIndexes.ToList();
                double Avg(double[] values) => idx.Average(i => values[i]);
                return new ScanRow
                {
                    V = new[] { Avg(result.X), Avg(result.Y), Avg(result.Z),
                        Avg(result.TX) - _csOrgTilt[0], Avg(result.TY) - _csOrgTilt[1], Avg(result.TZ) - _csOrgTilt[2] },
                    Prism = new[] { Avg(result.PrismTX) - prismOffset[0], Avg(result.PrismTY) - prismOffset[1], Avg(result.PrismTZ) - prismOffset[2] },
                    P = p,
                    G = g
                };
            }
            if (average)
            {
                rows.Add(Row(valid));
            }
            else
            {
                rows.AddRange(valid.Select(i => Row(new[] { i })));
            }
            return !CheckMeasureAborted();
        }

        // 참고 프로젝트 MotorizedFindMarks 의 프로브 열 (lCalibrationData[16..21])
        private double[] ProbeColumns(double[] g)
        {
            MeasureMath.ProbeAngles(g, out double txRad, out double tyRad, out double tzMin);
            double pz = (g[5] + g[6]) / 2;
            double[] csOrgProbe = _csOrgProbe?.Select((v, i) => v - _csOrgProbeShift[i]).ToArray();
            double compZ = MeasureMath.ProbeZCompensation(g[0], g[1], pz, txRad, tyRad, csOrgProbe, _fidOrg);
            return new[] { g[0], g[1], compZ, txRad * MeasureMath.RadToMin, tyRad * MeasureMath.RadToMin, tzMin };
        }

        private async Task<VisionResult> GrabAsync(int frames)
        {
            if (CheckMeasureAborted())
            {
                return null;
            }
            VisionResult result = await Vision.MeasureAsync(frames);
            if (!Ok(Track(result != null, Vision.LastError)))
            {
                return null;
            }
            return result;
        }

        private static string VisionErrorText(double value)
        {
            return value == Vision.MarkNotFoundValue
                ? T("비전이 마크를 찾지 못했습니다 (99999)", "Vision did not find the mark (99999)")
                : T("비전이 트리거를 받지 못했습니다 (88888, 프레임 누락)", "Vision did not receive a trigger (88888, missing frame)");
        }

        #endregion

        #region 이동 / 정지

        private async Task<bool> StageMoveAsync(double[] positions)
        {
            return !CheckMeasureAborted()
                && Ok(Track(await Stage.MoveAsync(MotorizedStage.Axes, positions, true), Stage.LastError))
                && CheckStageLimits();
        }

        private async Task<bool> StageMoveAxisAsync(Axis axis, double position)
        {
            return !CheckMeasureAborted()
                && Ok(Track(await Stage.MoveAsync(new[] { axis }, new[] { position }, true), Stage.LastError))
                && CheckStageLimits();
        }

        private bool CheckStageLimits()
        {
            AxisStatus limited = Stage.GetAxisStatuses()?.FirstOrDefault(s => s.IsPosLimit || s.IsNegLimit);
            return limited == null || Fail(T($"스테이지 {limited.Axis} 축 리밋이 감지되어 중단합니다", $"Stopped - stage {limited.Axis} limit detected"));
        }

        private async Task<bool> HexMoveAsync(double[] arcmin)
        {
            return !CheckMeasureAborted() && Ok(Track(await Hexapod.MoveAsync(Hexapod.Axes, arcmin, true), Hexapod.LastError));
        }

        private async Task<bool> HexMoveAxisAsync(Axis axis, double arcmin)
        {
            return !CheckMeasureAborted() && Ok(Track(await Hexapod.MoveAsync(new[] { axis }, new[] { arcmin }, true), Hexapod.LastError));
        }

        // TILTEDCS 원점 = pivotUm (µm), U = −angleDeg (참고 프로젝트 MotorSetPivot / MotorSetHCS(45·60, 0, 0) 과 같음). 헥사포드가 TX, TY, TZ = 0 에 있어야 한다.
        private bool SetPivotPose(double[] pivotUm, double angleDeg)
        {
            if (CheckMeasureAborted())
            {
                return false;
            }
            var pose = new[] { pivotUm[0] / 1000, pivotUm[1] / 1000, pivotUm[2] / 1000, -angleDeg, 0, 0 };
            double[] current = Hexapod.GetTiltedPose();
            if (current != null && current.Zip(pose, (a, b) => Math.Abs(a - b)).All(d => d < 1e-9))
            {
                return true;
            }
            if (!Ok(Track(Hexapod.SetTiltedPose(pose), Hexapod.LastError)))
            {
                return false;
            }
            // 좌표계를 바꾼 뒤에도 TX, TY, TZ 가 0 근처로 읽혀야 이어지는 절대 이동이 의도한 각도가 된다 (참고 프로젝트가 전제하는 동작).
            double[] all = Hexapod.GetAllPositions();
            if (all == null || all.Skip(3).Any(v => Math.Abs(v) > PoseChangeTolerance))
            {
                return Fail(T("헥사포드 좌표계를 바꾼 뒤 TX, TY, TZ 가 0 이 아니어서 중단합니다", "Stopped - hexapod TX, TY, TZ are not 0 after the coordinate system change"));
            }
            return true;
        }

        private const double PoseChangeTolerance = 1.0;   // arcmin

        private async Task<bool> DelayAsync(int milliseconds)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < milliseconds)
            {
                if (CheckMeasureAborted())
                {
                    return false;
                }
                await Task.Delay(Math.Min(50, Math.Max(1, milliseconds - (int)watch.ElapsedMilliseconds)));
            }
            return !CheckMeasureAborted();
        }

        private bool Ok(bool ok)
        {
            return !CheckMeasureAborted() && ok;
        }

        private bool CheckMeasureAborted()
        {
            return _measureStopRequested;
        }

        private void RequestMeasureStop()
        {
            if (_measureRunning)
            {
                _measureStopRequested = true;
            }
        }

        private void ReportMeasure(MeasureStep step, string target, int current, int total)
        {
            MeasureProgress last = _measureProgress;
            if (step != last.Step || target != last.Target)
            {
                if (step == MeasureStep.Scanning && total > 0)
                {
                    _log.Add(T($"{target} 스캔: {total} 위치", $"{target} scan: {total} positions"));
                }
            }
            _measureProgress = new MeasureProgress(step, target, current, total);
        }

        #endregion

        #region 파일

        // 참고 프로젝트 SaveMeasuredData 형식 (마크 좌표 열 제외). 오차 = 비전 − 프로브.
        private void SaveScanCsv(string name, List<ScanRow> rows, bool prism)
        {
            Directory.CreateDirectory(ResultDirectory);
            string path = Path.Combine(ResultDirectory, $"SD_{name}_{DateTime.Now:yyMMdd_HHmmss}.csv");
            var sb = new StringBuilder();
            sb.AppendLine(prism
                ? "#,X,Y,Z,prismTX,prismTY,prismTZ,pX,pY,pZ,pprismTX,pprismTY,pprismTZ,eX,eY,eZ,epTX,epTY,epTZ"
                : "#,X,Y,Z,TX,TY,TZ,pX,pY,pZ,pTX,pTY,pTZ,eX,eY,eZ,eTX,eTY,eTZ");
            for (int j = 0; j < rows.Count; j++)
            {
                ScanRow row = rows[j];
                double[] vision = row.V.Take(3).Concat(prism ? row.Prism : row.V.Skip(3)).ToArray();
                double[] probe = row.P.Take(3).Concat(prism ? MeasureMath.ProbePrism(row.P[3], row.P[4], row.P[5]) : row.P.Skip(3)).ToArray();
                IEnumerable<double> values = vision.Concat(probe).Concat(vision.Zip(probe, (v, p) => v - p));
                sb.Append(j.ToString(CultureInfo.InvariantCulture)).Append(',');
                sb.AppendLine(string.Join(",", values.Select(v => v.ToString("F5", CultureInfo.InvariantCulture))) + ",");
            }
            File.WriteAllText(path, sb.ToString());
            _measureFiles?.Add(path);
            _log.Add(T("Scan 결과 저장: ", "Scan result saved: ") + path);
        }

        // PivotXYZ.txt (참고 프로젝트 SavePivots 형식, µm). 아직 찾지 않은 피벗은 NaN.
        private void SavePivots()
        {
            var lines = _pivots.Select(p => p == null ? "NaN\tNaN\tNaN" : string.Join("\t", p.Select(v => v.ToString("F7", CultureInfo.InvariantCulture)))).ToList();
            if (_pivots.All(p => p != null))
            {
                double[][] axes = { new double[] { 1, 0, 0 }, new double[] { 0, 1, 0 }, new double[] { 0, 0, 1 } };
                string F(double v) => v.ToString("F4", CultureInfo.InvariantCulture);
                lines.Add("CrossAxis\tDistance\tNearest Point\t\t\tNearest Point\t\t\t");
                foreach (var pair in new[] { (0, 1, "X-Y"), (1, 2, "Y-Z"), (2, 0, "Z-X") })
                {
                    MeasureMath.ClosestPointsBetweenLines(_pivots[pair.Item1], axes[pair.Item1], _pivots[pair.Item2], axes[pair.Item2],
                        out double distance, out double[] p0, out double[] p1);
                    lines.Add($"{pair.Item3}\t{F(distance)}\t{F(p0[0])}\t{F(p0[1])}\t{F(p0[2])}\t{F(p1[0])}\t{F(p1[1])}\t{F(p1[2])}\t");
                }
            }
            WriteSettings(PivotFile, lines);
            _measureFiles?.Add(PivotFile);
        }

        private void SavePrismPivots()
        {
            WriteSettings(PrismPivotFile, new[] { "P45", "PTX" }
                .Select((name, i) => _prismPivots[i] == null ? null : name + "=" + JoinValues(_prismPivots[i]))
                .Where(line => line != null));
            _measureFiles?.Add(PrismPivotFile);
        }

        // MeasureCondition.txt: CSHorg (스테이지 위치, 비전 TX~TZ), CSHorgProbe, FidOrg (참고 프로젝트 OQCcondition 의 해당 줄)
        private void SaveMeasureCondition()
        {
            var lines = new List<string> { "Time=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) };
            if (_csOrgStage != null)
            {
                lines.Add("CSHorgStage=" + JoinValues(_csOrgStage));
            }
            lines.Add("CSHorgTilt=" + JoinValues(_csOrgTilt));
            if (_csOrgProbe != null)
            {
                lines.Add("CSHorgProbe=" + JoinValues(_csOrgProbe));
            }
            if (_fidOrg != null)
            {
                lines.Add("FidOrg=" + JoinValues(_fidOrg));
            }
            if (_tiltZeroMode != TiltZeroMode.Subtract)
            {
                // 참고용 (읽지 않음): 비전 TX~TZ = 0 자세와 그때 옮긴 프로브 영점
                lines.Add("TiltZeroMode=" + _tiltZeroMode);
                lines.Add("HexBase=" + JoinValues(_hexBase));
                lines.Add("ProbeZeroShift=" + JoinValues(_csOrgProbeShift));
            }
            WriteSettings(MeasureConditionFile, lines);
            _measureFiles?.Add(MeasureConditionFile);
        }

        private void LoadMeasureSettings()
        {
            foreach (var kv in ReadSettings(VisionHostFile))
            {
                if (kv.Key == "Host" && kv.Value.Length > 0)
                {
                    VisionHost = kv.Value;
                }
            }
            try
            {
                if (File.Exists(PivotFile))
                {
                    string[] lines = File.ReadAllLines(PivotFile);
                    for (int i = 0; i < 3 && i < lines.Length; i++)
                    {
                        _pivots[i] = ParseValues(lines[i].Split('\t'));
                    }
                }
            }
            catch { }
            foreach (var kv in ReadSettings(PrismPivotFile))
            {
                if (kv.Key == "P45") _prismPivots[0] = ParseValues(kv.Value.Split(','));
                if (kv.Key == "PTX") _prismPivots[1] = ParseValues(kv.Value.Split(','));
            }
            foreach (var kv in ReadSettings(MeasureConditionFile))
            {
                if (kv.Key == "CSHorgProbe") _csOrgProbe = ParseValues(kv.Value.Split(','));
                if (kv.Key == "FidOrg") _fidOrg = ParseValues(kv.Value.Split(','));
            }
        }

        private static string JoinValues(double[] values)
        {
            return string.Join(",", values.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
        }

        // 숫자 3 개 (NaN/Inf 나 형식 오류면 null)
        private static double[] ParseValues(string[] parts)
        {
            if (parts.Length < 3)
            {
                return null;
            }
            var values = new double[3];
            for (int i = 0; i < 3; i++)
            {
                if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out values[i])
                    || double.IsNaN(values[i]) || double.IsInfinity(values[i]))
                {
                    return null;
                }
            }
            return values;
        }

        #endregion
    }
}
