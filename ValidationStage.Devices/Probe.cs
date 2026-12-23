using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Solartron.Orbit3;
using static ValidationStage.Devices.Messages;

namespace ValidationStage.Devices
{
    /// <summary>
    /// Solartron Orbit3 프로브 (RS232IM / USBIM / ETHIM 컨트롤러 한 대에 DP10, DP20 등 Digital Probe 모듈이
    /// 데이지체인으로 여러 개 연결된 구성). 연결된 모듈 하나 = 채널 하나이며 개수는 고정하지 않는다.
    /// 값 단위: µm. 모듈ID → 라벨(예: "TZ1") 매핑은 <see cref="ValidationSystem.SettingsDirectory"/> 의 ProbeLabels.txt 에 저장된다.
    /// 라벨이 X, Y, TZ1, TZ2, TX, TY1, TY2 인 7개 모듈이 있으면 <see cref="ReadAll"/> 이 기울기 보정값(<see cref="ProbeChannel.CorrectedReading"/>)을 채운다 (보정 전 값은 공개하지 않는다).
    /// </summary>
    /// <remarks>
    /// 읽기(<see cref="ReadAll"/>)는 호출할 때마다 실제로 읽는다. 상태를 기억하지 않는다.
    /// 케이블이 빠진 모듈은 Receive Timeout 까지 기다린 뒤 오류를 돌려주므로 백그라운드 스레드에서 호출한다.
    /// 통신 오류(<see cref="ProbeReadStatus.CommError"/>)가 나면 반복 호출을 멈추고, 케이블을 확인한 뒤 다시 호출한다.
    /// 끊긴 모듈을 계속 읽으면 케이블을 다시 꽂아도 컨트롤러 전원을 다시 켜기 전까지 복구되지 않을 수 있다.
    /// </remarks>
    public class Probe
    {
        private readonly OrbitServer _server = new OrbitServer();
        private readonly Dictionary<string, double> _zeroOffsets = new Dictionary<string, double>();
        private readonly Dictionary<string, string> _labels = new Dictionary<string, string>();
        private readonly string _labelFilePath;

        // SDK(모듈 목록/읽기) 접근을 직렬화한다. ReadAll 은 다른 작업 중이면 기다리지 않고 Busy 를 돌려주고,
        // 영점/해제는 잠깐 기다린 뒤 포기한다.
        private readonly object _busLock = new object();

        private readonly LogBuffer _log = new LogBuffer("Probe");
        private readonly DeviceErrors _errors;

        // 기울기 보정 계수. 새로 측정해 적용하면 읽는 중에도 통째로 바뀐다.
        private volatile ProbeTiltCorrection _tiltCorrection;
        internal ProbeTiltCorrection TiltCorrection
        {
            get { return _tiltCorrection; }
            set { _tiltCorrection = value; }
        }

        // 0(원점/영점)의 기준이 바뀔 때마다 1 씩 늘어난다. ValidationSystem.IsSystemInitialized 가 초기화 뒤 바뀌었는지 본다.
        private int _referenceVersion;
        internal int ReferenceVersion => Volatile.Read(ref _referenceVersion);

        /// <param name="labelFilePath">라벨 파일. 상대 경로면 <see cref="ValidationSystem.SettingsDirectory"/> 기준.</param>
        public Probe(string labelFilePath = "ProbeLabels.txt")
        {
            _errors = new DeviceErrors(_log);
            _labelFilePath = Path.IsPathRooted(labelFilePath)
                ? labelFilePath
                : Path.Combine(ValidationSystem.SettingsDirectory, labelFilePath);
            LoadLabels();
            _tiltCorrection = ProbeTiltCorrection.Load(
                Path.Combine(ValidationSystem.SettingsDirectory, "ProbeTiltCorrection.xml"), _log);
        }

        /// <summary>Orbit 컨트롤러 연결 여부.</summary>
        public bool IsConnected => _server.Connected;

        /// <summary>마지막으로 실패한 명령의 원인 (없으면 null). 성공해도 지워지지 않는다. 읽기 결과의 오류는 여기 남지 않는다 (결과에 담김).</summary>
        public DeviceError LastError => _errors.Last;

        /// <summary>마지막 조회 이후 쌓인 로그를 꺼낸다 (꺼낸 로그는 버퍼에서 지워진다).</summary>
        public List<LogEntry> GetLogs()
        {
            return _log.Drain();
        }

        #region 연결 / 모듈 찾기

        /// <summary>Orbit 컨트롤러에 연결한다 (컨트롤러 종류는 자동 인식). 연결된 모듈은 이전에 등록된 것만 보이며, 새 모듈은 <see cref="ScanAsync"/>.
        /// 연결 직후, 그리고 <see cref="ScanAsync"/>/<see cref="NotifyAddModuleAsync"/> 로 모듈이 인식된 뒤
        /// 18비트를 지원하는 DP 모듈의 해상도가 18비트가 아니면 18비트로 바꾼다.</summary>
        public Task<bool> ConnectAsync()
        {
            return Task.Run(() =>
            {
                lock (_busLock)
                {
                    try
                    {
                        Interlocked.Increment(ref _referenceVersion);
                        _server.Connect();
                        if (!_server.Connected)
                        {
                            _errors.Fail(T("Orbit 연결 실패 (컨트롤러가 연결되어 있는지 확인하세요)", "Orbit connection failed (check the controller)"));
                            return false;
                        }
                        _log.Add(T($"Orbit 연결됨 - 네트워크 {_server.Networks.Count}개 발견", $"Orbit connected - {_server.Networks.Count} network(s) found"));
                        SetResolution18Bit();
                        return true;
                    }
                    catch (Exception ex)
                    {
                        _errors.Fail(T("오류: ", "ERROR: ") + ex.Message);
                        return _server.Connected;
                    }
                }
            });
        }

        // 인식된 DP 모듈 중 18비트를 지원하는데 18비트가 아닌 것(14/16비트)을 18비트로 바꾼다. _busLock 안에서 호출.
        // 연결 / 스캔 / 새 모듈 추가 직후에 호출 (모듈은 보통 스캔 후에야 목록에 생기므로). 이미 18비트인 모듈은 건드리지 않는다.
        // 한 모듈이 실패해도 연결/스캔은 성공으로 두고 로그만 남긴다.
        // Resolution 은 현재값뿐이라 모듈 전원이 꺼지거나 연결이 끊기면 시작 기본값(공장 출하 14비트)으로 돌아간다.
        // 그래서 시작 기본값 DefaultResolution 도 18비트로 바꿔 둔다 (모듈에 저장되는 값으로 보여서, 다를 때만 쓴다).
        private void SetResolution18Bit()
        {
            if (!HasNetwork())
            {
                return;
            }
            OrbitModules modules = _server.Networks[0].Modules;
            for (int i = 0; i < modules.Count; i++)
            {
                string id = modules[i].ModuleID;
                try
                {
                    if (!(modules[i] is OrbitModuleDP dp) || !dp.isResolutionAvailable(eResolution.res18Bit))
                    {
                        continue;
                    }
                    if (dp.DefaultResolution != eResolution.res18Bit)
                    {
                        eResolution beforeDefault = dp.DefaultResolution;
                        dp.DefaultResolution = eResolution.res18Bit;
                        _log.Add(T($"모듈 {id} 시작 기본 해상도 변경: {beforeDefault} → 18Bit", $"Module {id} startup default resolution changed: {beforeDefault} -> 18Bit"));
                    }
                    if (dp.Resolution != eResolution.res18Bit)
                    {
                        eResolution before = dp.Resolution;
                        dp.Resolution = eResolution.res18Bit;
                        _log.Add(T($"모듈 {id} 해상도 변경: {before} → 18Bit", $"Module {id} resolution changed: {before} -> 18Bit"));
                    }
                }
                catch (Exception ex)
                {
                    _log.Add(T($"모듈 {id} 해상도 변경 실패: ", $"Module {id} resolution change failed: ") + ex.Message);
                }
            }
        }

        /// <summary>
        /// 연결을 해제한다. <see cref="NotifyAddModuleAsync"/> 대기 중이면 대기를 취소한다.
        /// 스캔 등 다른 작업이 3초 안에 끝나지 않으면 false 를 돌려주고 아무것도 하지 않는다.
        /// </summary>
        public bool Disconnect()
        {
            if (!Monitor.TryEnter(_busLock))
            {
                // NotifyAddModule 은 프로브를 움직일 때까지 끝나지 않으므로 StopNotify 로 끊어준다.
                if (HasNetwork() && _server.Networks[0].Modules.Notifying)
                {
                    _server.Networks[0].Modules.StopNotify();
                }
                if (!Monitor.TryEnter(_busLock, 3000))
                {
                    _errors.Fail(T("스캔 등 작업 중에는 해제할 수 없습니다. 끝난 뒤 다시 시도하세요.", "Cannot disconnect while scanning etc. Try again when it finishes."));
                    return false;
                }
            }
            try
            {
                Interlocked.Increment(ref _referenceVersion);
                if (_server.Connected)
                {
                    _server.Disconnect();
                }
                _log.Add(T("Orbit 연결 해제", "Orbit disconnected"));
                return true;
            }
            catch (Exception ex)
            {
                _errors.Fail(T("오류: ", "ERROR: ") + ex.Message);
                return false;
            }
            finally
            {
                Monitor.Exit(_busLock);
            }
        }

        /// <summary>네트워크의 모듈을 핑으로 찾는다 (약 12초). 반환: 전체 모듈 수 (실패하면 0).</summary>
        public Task<int> ScanAsync()
        {
            if (!HasNetwork())
            {
                _errors.Fail(T("연결되어 있지 않습니다", "Not connected"));
                return Task.FromResult(0);
            }

            _log.Add(T("프로브 스캔 중... (약 12초 소요)", "Scanning probes... (about 12 s)"));
            return Task.Run(() =>
            {
                lock (_busLock)
                {
                    try
                    {
                        OrbitModules modules = _server.Networks[0].Modules;
                        Interlocked.Increment(ref _referenceVersion);
                        int added = modules.Ping();
                        _log.Add(T($"스캔 완료 - 이번에 {added}개 추가, 전체 {modules.Count}개", $"Scan done - {added} added, {modules.Count} total"));
                        SetResolution18Bit();
                        return modules.Count;
                    }
                    catch (Exception ex)
                    {
                        _errors.Fail(T("오류: ", "ERROR: ") + ex.Message);
                        return 0;
                    }
                }
            });
        }

        /// <summary>
        /// 한 번도 등록되지 않은 새 모듈을 추가한다. 호출 후 대상 프로브를 움직이면 인식되어 true 로 끝난다.
        /// 움직일 때까지 끝나지 않으며, <see cref="Disconnect"/> 하면 false 로 취소된다.
        /// </summary>
        public Task<bool> NotifyAddModuleAsync()
        {
            if (!HasNetwork())
            {
                _errors.Fail(T("연결되어 있지 않습니다", "Not connected"));
                return Task.FromResult(false);
            }

            _log.Add(T("새 모듈 대기 중 - 등록할 프로브를 움직여 주세요...", "Waiting for a new module - move the probe to register..."));
            return Task.Run(() =>
            {
                lock (_busLock)
                {
                    try
                    {
                        Interlocked.Increment(ref _referenceVersion);
                        bool added = _server.Networks[0].Modules.NotifyAddModule();
                        _log.Add(added ? T("모듈 추가됨", "Module added") : T("모듈 추가 취소됨", "Module add cancelled"));
                        if (added)
                        {
                            SetResolution18Bit();
                        }
                        return added;
                    }
                    catch (Exception ex)
                    {
                        _errors.Fail(T("오류: ", "ERROR: ") + ex.Message);
                        return false;
                    }
                }
            });
        }

        #endregion

        #region 읽기

        /// <summary>
        /// 모든 모듈의 현재값을 한 번 읽는다 (영점 + 기울기 보정 적용, µm, <see cref="ProbeChannel.CorrectedReading"/>).
        /// 7개 프로브 값으로 환산한 각도는 <see cref="ProbeReadResult.Angles"/> (arcmin). 스캔 등 다른 작업 중이면 기다리지 않고 Busy 를 돌려준다.
        /// 한 모듈이라도 통신 오류면 Status = CommError (각 채널의 IsError/ErrorMessage 로 어느 모듈인지 확인).
        /// CommError 를 받으면 반복 호출을 멈추고 케이블 확인 후 다시 호출한다 (클래스 설명 참고).
        /// </summary>
        public ProbeReadResult ReadAll()
        {
            if (!Monitor.TryEnter(_busLock))
            {
                return new ProbeReadResult(ProbeReadStatus.Busy);
            }
            try
            {
                if (!HasNetwork())
                {
                    return new ProbeReadResult(ProbeReadStatus.NotConnected);
                }
                OrbitModules modules = _server.Networks[0].Modules;
                var channels = new List<ProbeChannel>();
                for (int i = 0; i < modules.Count; i++)
                {
                    channels.Add(ReadChannel(modules[i], i));
                }
                ProbeAngles angles = ApplyTiltCorrection(channels);
                return new ProbeReadResult(channels.Any(ch => ch.IsError) ? ProbeReadStatus.CommError : ProbeReadStatus.Ok, channels, angles);
            }
            finally
            {
                Monitor.Exit(_busLock);
            }
        }

        /// <summary>
        /// 값은 읽지 않고 등록된 모듈 목록(ModuleId, Label)만 가져온다 (버스 통신 없음). 다른 작업 중이면 최대 1초 기다린 뒤 Busy.
        /// </summary>
        public ProbeReadResult GetModuleList()
        {
            if (!Monitor.TryEnter(_busLock, 1000))
            {
                return new ProbeReadResult(ProbeReadStatus.Busy);
            }
            try
            {
                if (!HasNetwork())
                {
                    return new ProbeReadResult(ProbeReadStatus.NotConnected);
                }
                OrbitModules modules = _server.Networks[0].Modules;
                var channels = new List<ProbeChannel>();
                for (int i = 0; i < modules.Count; i++)
                {
                    string moduleId = modules[i].ModuleID;
                    channels.Add(new ProbeChannel { Index = i, ModuleId = moduleId, Label = LabelOf(moduleId) });
                }
                return new ProbeReadResult(ProbeReadStatus.Ok, channels);
            }
            finally
            {
                Monitor.Exit(_busLock);
            }
        }

        #endregion

        #region 영점 / 라벨

        /// <summary>모듈 하나의 현재값을 영점(소프트웨어 오프셋)으로 잡는다. 이후 읽기 값은 이 값을 뺀 값이다.</summary>
        public bool Zero(string moduleId)
        {
            // 주기 읽기가 잠깐 잡고 있을 수 있으므로 조금 기다린다.
            if (!Monitor.TryEnter(_busLock, 1000))
            {
                _errors.Fail(T("프로브가 사용 중(스캔 등)이라 영점을 잡지 못했습니다. 잠시 후 다시 시도하세요.", "Probe is busy (scanning etc.) - zero not set. Try again later."));
                return false;
            }
            try
            {
                if (!HasNetwork())
                {
                    throw new DeviceException(T("연결되어 있지 않습니다", "Not connected"));
                }
                OrbitModule m = _server.Networks[0].Modules.GetModuleByID(moduleId);
                if (m == null)
                {
                    throw new DeviceException(T($"모듈 {moduleId} 이(가) 없습니다", $"Module {moduleId} not found"));
                }
                Interlocked.Increment(ref _referenceVersion);
                _zeroOffsets[moduleId] = ReadMicrometers(m);
                return true;
            }
            catch (Exception ex)
            {
                _errors.Fail(T($"오류: {moduleId} 영점 실패 - {ex.Message}", $"ERROR: {moduleId} zero failed - {ex.Message}"));
                return false;
            }
            finally
            {
                Monitor.Exit(_busLock);
            }
        }

        /// <summary>모든 모듈의 현재값을 영점으로 잡는다. 하나라도 실패하면 false (나머지는 적용됨).</summary>
        public bool ZeroAll()
        {
            // 주기 읽기가 잠깐 잡고 있을 수 있으므로 조금 기다린다.
            if (!Monitor.TryEnter(_busLock, 1000))
            {
                _errors.Fail(T("프로브가 사용 중(스캔 등)이라 영점을 잡지 못했습니다. 잠시 후 다시 시도하세요.", "Probe is busy (scanning etc.) - zero not set. Try again later."));
                return false;
            }
            try
            {
                if (!HasNetwork())
                {
                    _errors.Fail(T("연결되어 있지 않습니다", "Not connected"));
                    return false;
                }
                Interlocked.Increment(ref _referenceVersion);
                bool ok = true;
                OrbitModules modules = _server.Networks[0].Modules;
                for (int i = 0; i < modules.Count; i++)
                {
                    try
                    {
                        _zeroOffsets[modules[i].ModuleID] = ReadMicrometers(modules[i]);
                    }
                    catch (Exception ex)
                    {
                        ok = false;
                        _errors.Fail(T($"오류: {modules[i].ModuleID} 영점 실패 - {ex.Message}", $"ERROR: {modules[i].ModuleID} zero failed - {ex.Message}"));
                    }
                }
                return ok;
            }
            finally
            {
                Monitor.Exit(_busLock);
            }
        }

        /// <summary>모듈의 라벨을 정하고 ProbeLabels.txt 에 저장한다.</summary>
        public void SetLabel(string moduleId, string label)
        {
            // ReadAll(백그라운드)이 동시에 읽으므로 잠근다.
            lock (_labels)
            {
                _labels[moduleId] = label;
                SaveLabels();
            }
        }

        #endregion

        #region private

        private ProbeChannel ReadChannel(OrbitModule m, int index)
        {
            var channel = new ProbeChannel { Index = index, ModuleId = m.ModuleID, Label = LabelOf(m.ModuleID) };
            try
            {
                double value = ReadMicrometers(m);
                _zeroOffsets.TryGetValue(m.ModuleID, out double offset);
                channel.ZeroedReading = value - offset;
            }
            catch (Exception ex)
            {
                channel.IsError = true;
                channel.ErrorMessage = ex.Message;
            }
            return channel;
        }

        // 기울기 측정에 쓰는 7개 라벨의 모듈이 하나씩 있는지 확인한다 (값은 읽지 않음).
        internal bool CheckTiltModules()
        {
            return WithTiltModules(modules => modules) != null;
        }

        // 7개 라벨 모듈의 영점 적용, 보정 전 값 (µm, ProbeTiltCorrection.Labels 순서). 하나라도 실패하면 null (LastError + 로그).
        internal double[] ReadZeroed()
        {
            return WithTiltModules(modules => modules.Select(module =>
            {
                try
                {
                    _zeroOffsets.TryGetValue(module.ModuleID, out double offset);
                    return ReadMicrometers(module) - offset;
                }
                catch (Exception ex)
                {
                    throw new DeviceException(T($"{LabelOf(module.ModuleID)} 프로브 읽기 실패: {ex.Message}", $"Probe {LabelOf(module.ModuleID)} read failed: {ex.Message}"));
                }
            }).ToArray());
        }

        // 7개 라벨 모듈의 보정값 (µm, ProbeTiltCorrection.Labels 순서, ProbeChannel.CorrectedReading 과 같은 값). 하나라도 실패하면 null (LastError + 로그).
        internal double[] ReadCorrected()
        {
            double[] zeroed = ReadZeroed();
            return zeroed == null ? null : _tiltCorrection.Apply(zeroed);
        }

        private TResult WithTiltModules<TResult>(Func<OrbitModule[], TResult> action) where TResult : class
        {
            // 주기 읽기가 잡고 있을 수 있으므로 기다린다.
            if (!Monitor.TryEnter(_busLock, 3000))
            {
                _errors.Fail(T("프로브가 사용 중(스캔 등)입니다", "Probe is busy (scanning etc.)"));
                return null;
            }
            try
            {
                if (!HasNetwork())
                {
                    throw new DeviceException(T("연결되어 있지 않습니다", "Not connected"));
                }
                OrbitModules modules = _server.Networks[0].Modules;
                var all = new List<OrbitModule>();
                for (int i = 0; i < modules.Count; i++)
                {
                    all.Add(modules[i]);
                }
                return action(ProbeTiltCorrection.Labels.Select(label =>
                {
                    OrbitModule[] matches = all
                        .Where(module => string.Equals(LabelOf(module.ModuleID).Trim(), label, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    if (matches.Length != 1)
                    {
                        throw new DeviceException(T($"라벨 {label} 프로브가 {matches.Length}개입니다 (X, Y, TZ1, TZ2, TX, TY1, TY2 가 하나씩 있어야 합니다)",
                            $"{matches.Length} probe(s) labelled {label} (X, Y, TZ1, TZ2, TX, TY1, TY2 must each exist once)"));
                    }
                    return matches[0];
                }).ToArray());
            }
            catch (Exception ex)
            {
                _errors.Fail(ex);
                return null;
            }
            finally
            {
                Monitor.Exit(_busLock);
            }
        }

        // 라벨 X, Y, TZ1, TZ2, TX, TY1, TY2 모듈이 하나씩 모두 정상으로 읽혔을 때만 보정값을 채우고 각도를 돌려준다 (아니면 모두 null).
        private ProbeAngles ApplyTiltCorrection(List<ProbeChannel> channels)
        {
            string[] labels = ProbeTiltCorrection.Labels;
            var targets = new ProbeChannel[labels.Length];
            for (int i = 0; i < labels.Length; i++)
            {
                List<ProbeChannel> matches = channels
                    .Where(ch => string.Equals(ch.Label?.Trim(), labels[i], StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (matches.Count != 1 || matches[0].IsError)
                {
                    return null;
                }
                targets[i] = matches[0];
            }
            double[] corrected = _tiltCorrection.Apply(targets.Select(ch => ch.ZeroedReading).ToArray());
            for (int i = 0; i < labels.Length; i++)
            {
                targets[i].CorrectedReading = corrected[i];
            }
            return ProbeAngles.FromCorrected(corrected);
        }

        private string LabelOf(string moduleId)
        {
            string label;
            lock (_labels)
            {
                _labels.TryGetValue(moduleId, out label);
            }
            return string.IsNullOrEmpty(label) ? moduleId : label;
        }

        /// <summary>
        /// 모듈 값을 µm 로 읽는다. SDK 의 ReadingInUnits 는 모듈의 UnitsOfMeasure(DP 는 "mm") 단위라서 환산한다.
        /// 모르는 단위면 예외를 던져 오류로 보이게 한다 (잘못 환산된 값을 조용히 돌려주지 않기 위함).
        /// </summary>
        private static double ReadMicrometers(OrbitModule module)
        {
            double value = module.ReadingInUnits;
            string unit = (module.UnitsOfMeasure ?? "").Trim().ToLowerInvariant();
            switch (unit)
            {
                case "mm":
                    return value * 1000.0;
                case "um":
                case "µm":
                case "micron":
                case "microns":
                    return value;
                case "in":
                case "inch":
                case "inches":
                    return value * 25400.0;
                default:
                    throw new DeviceException(T($"지원하지 않는 단위: '{module.UnitsOfMeasure}'", $"Unsupported unit: '{module.UnitsOfMeasure}'"));
            }
        }

        private bool HasNetwork()
        {
            return _server.Connected && _server.Networks.Count > 0;
        }

        private void LoadLabels()
        {
            try
            {
                if (!File.Exists(_labelFilePath))
                {
                    return;
                }
                foreach (var line in File.ReadAllLines(_labelFilePath))
                {
                    var parts = line.Split(new[] { '=' }, 2);
                    if (parts.Length == 2)
                    {
                        _labels[parts[0]] = parts[1];
                    }
                }
            }
            catch
            {
                // 라벨 로드 실패는 무시한다 - 모듈ID 그대로 표시된다.
            }
        }

        private void SaveLabels()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_labelFilePath));
                File.WriteAllLines(_labelFilePath, _labels.Select(kv => $"{kv.Key}={kv.Value}"));
            }
            catch
            {
                // 라벨 저장 실패는 무시한다.
            }
        }

        #endregion
    }

    /// <summary>프로브 모듈 하나의 값.</summary>
    public class ProbeChannel
    {
        /// <summary>네트워크 안의 모듈 순서</summary>
        public int Index;
        /// <summary>모듈 ID (Orbit 고유값)</summary>
        public string ModuleId;
        /// <summary>라벨 (지정하지 않았으면 모듈 ID)</summary>
        public string Label;
        // 영점 적용, 보정 전 값 (µm). 보정 계산에만 쓰고 공개하지 않는다.
        internal double ZeroedReading;
        /// <summary>
        /// 측정값 (µm). 영점 적용 값에 기울기/글라스 두께 보정을 한 값 (부호는 뒤집지 않음 - 모두 +).
        /// 라벨이 X, Y, TZ1, TZ2, TX, TY1, TY2 인 모듈이 하나씩 모두 정상으로 읽혔을 때만 값이 있고,
        /// 그 외(다른 라벨, 7개 중 누락/중복/오류)는 null.
        /// </summary>
        public double? CorrectedReading;
        /// <summary>이 모듈 읽기 실패 여부</summary>
        public bool IsError;
        /// <summary>실패 원인 (SDK 메시지, 예: "Receive Timeout")</summary>
        public string ErrorMessage;
    }

    /// <summary>
    /// 7개 프로브의 보정값(<see cref="ProbeChannel.CorrectedReading"/>)으로 환산한 각도 (arcmin).
    /// 부호는 계산에 이미 반영되어 있으므로 <see cref="ProbeChannel.CorrectedReading"/> 과 달리 따로 뒤집지 않는다.
    /// </summary>
    public class ProbeAngles
    {
        /// <summary>X축 회전 (프로브 TX, TY1, TY2)</summary>
        public double TX { get; private set; }
        /// <summary>Y축 회전 (프로브 TY1, TY2)</summary>
        public double TY { get; private set; }
        /// <summary>Z축 회전 (프로브 TZ1, TZ2)</summary>
        public double TZ { get; private set; }
        /// <summary>45° 프리즘 좌표계의 TZ = (-TY + TZ) / √2</summary>
        public double P45 { get; private set; }
        /// <summary>45° 프리즘 좌표계의 TX = (TY + TZ) / √2</summary>
        public double PTX { get; private set; }

        private ProbeAngles()
        {
        }

        // 18.CSH030EX_4Line_Calibration (F_Vision.cs, ConvertTXTYTZofCSHtoPrism) 과 같은 식.
        // 식이 참고 프로젝트의 프로브 부호 기준이라 ProbeTiltCorrection.Signs 를 곱해서 계산한다.
        // corrected: 보정값 (µm, ProbeTiltCorrection.Labels 순서)
        internal static ProbeAngles FromCorrected(double[] corrected)
        {
            double[] p = corrected.Select((value, i) => ProbeTiltCorrection.Signs[i] * value).ToArray();
            const double radToMin = 180 * 60 / Math.PI;
            double tx = Math.Atan((p[4] - (p[5] + p[6]) / 2) / 83000) * radToMin;
            double ty = Math.Atan((p[5] - p[6]) / 120000) * radToMin;
            double tz = Math.Atan((p[3] - p[2]) / 45000) * radToMin;
            return new ProbeAngles
            {
                TX = tx,
                TY = ty,
                TZ = tz,
                P45 = (-ty + tz) / Math.Sqrt(2),
                PTX = (ty + tz) / Math.Sqrt(2)
            };
        }
    }

    /// <summary>프로브 읽기 결과 상태.</summary>
    public enum ProbeReadStatus
    {
        /// <summary>정상</summary>
        Ok,
        /// <summary>Orbit 컨트롤러 미연결 (버스 통신 안 함)</summary>
        NotConnected,
        /// <summary>스캔 등 다른 작업 중이라 읽지 않음 - 잠시 후 다시 호출</summary>
        Busy,
        /// <summary>하나 이상의 모듈 통신 오류 - 반복 호출을 멈추고 케이블 확인 후 다시 호출</summary>
        CommError
    }

    /// <summary>프로브 읽기 결과.</summary>
    public class ProbeReadResult
    {
        /// <summary>상태</summary>
        public ProbeReadStatus Status { get; }
        /// <summary>모듈별 값. NotConnected / Busy 면 빈 목록.</summary>
        public List<ProbeChannel> Channels { get; }
        /// <summary>프로브로 환산한 각도 (arcmin). <see cref="ProbeChannel.CorrectedReading"/> 과 같은 조건(7개 모두 정상)일 때만 값이 있고 그 외는 null.</summary>
        public ProbeAngles Angles { get; }

        internal ProbeReadResult(ProbeReadStatus status, List<ProbeChannel> channels = null, ProbeAngles angles = null)
        {
            Angles = angles;
            Status = status;
            Channels = channels ?? new List<ProbeChannel>();
        }
    }
}
