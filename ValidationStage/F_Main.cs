using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ValidationStage.Devices;

namespace ValidationStage
{
    /// <summary>
    /// 모션(리니어 스테이지 X,Y,Z + 헥사포드 TX,TY,TZ)과 Solartron 프로브만 다루는 단순 조작 화면.
    /// 레시피/자동 측정/Pass-Fail 판정은 없음 - 수동 Jog + 실시간 값 표시가 전부다.
    /// 컨트롤 배치는 F_Main.Designer.cs (디자이너)에 있다.
    /// ValidationStage.Devices.dll 사용 예제를 겸한다: 장비 상태/로그는 _statusTimer 에서 조회 방식으로 받는다.
    /// </summary>
    public partial class F_Main : Form
    {
        private readonly ValidationSystem _system = new ValidationSystem();

        // 프로브 연속 읽기 중인지. Solartron OrbitLibraryTest 의 Start/Stop Continuous 와 같은 개념:
        // 통신 오류(Receive Timeout 등)가 나면 즉시 읽기를 멈춰 버스를 조용히 두고, 케이블 재연결 후 [읽기 시작]으로 재개한다.
        // (오류 난 모듈을 계속 읽고 있으면 재연결해도 전원 재투입 전까지 복구되지 않았음)
        private bool _probeReading;
        private bool _probeReadInFlight;
        private Hexapod3DForm _hexapod3DForm;

        // 연결 상태 표시를 바뀔 때만 갱신하려고 마지막 상태를 기억한다 ("연결 중..."/"연결 실패" 표시를 덮어쓰지 않게).
        private bool _stageConnected;
        private bool _hexapodConnected;
        private bool _visionConnected;

        // 비전(CSH) 프로그램 (_system.Vision): [비전 보정] = R_C@1 전송 -> A_R 의 오프셋만큼 현재 위치에서 상대 이동

        // 비전 오프셋 -> 보정 이동량 부호 (X, Y, Z, TX, TY, TZ 순). 이동량 = 오프셋 × 부호.
        // -1 = 검출된 어긋남을 되돌리는 방향으로 가정 - 장비에서 축별로 확인 후 맞게 바꿀 것.
        private static readonly double[] VisionCorrectionSign = { -1, -1, -1, -1, -1, -1 };

        private readonly Dictionary<Axis, Label> _posLabels = new Dictionary<Axis, Label>();
        private readonly Dictionary<Axis, Label> _statusLabels = new Dictionary<Axis, Label>();

        public F_Main()
        {
            InitializeComponent();

            // DLL 이 내보내는 로그/오류 메시지 언어 (영어: Language.English)
            Messages.Language = Language.Korean;

            // SelectedIndexChanged 연결 전에 초기값을 넣어 시작 시 ApplySpeed 가 호출되지 않게 한다.
            _speedCombo.SelectedIndex = 0;
            _speedCombo.SelectedIndexChanged += (s, e) => ApplySpeed(_speedCombo.SelectedIndex);

            // 기계 원점 찾는 방향: StageHost.txt 에 저장된 값으로 시작하고 (없으면 (-)리밋 방향, 콤보 순서 = HomeDirection 값),
            // 바꿀 때마다 저장한다.
            BindStageHomeDirection(Axis.X, _stageHomeDirXCombo);
            BindStageHomeDirection(Axis.Y, _stageHomeDirYCombo);
            BindStageHomeDirection(Axis.Z, _stageHomeDirZCombo);

            BindAxis(Axis.X, _xMinusButton, _xPlusButton, _xPosLabel, _xStatusLabel);
            BindAxis(Axis.Y, _yMinusButton, _yPlusButton, _yPosLabel, _yStatusLabel);
            BindAxis(Axis.Z, _zMinusButton, _zPlusButton, _zPosLabel, _zStatusLabel);
            BindAxis(Axis.TX, _txMinusButton, _txPlusButton, _txPosLabel, _txStatusLabel);
            BindAxis(Axis.TY, _tyMinusButton, _tyPlusButton, _tyPosLabel, _tyStatusLabel);
            BindAxis(Axis.TZ, _tzMinusButton, _tzPlusButton, _tzPosLabel, _tzStatusLabel);

            BindAbsMove(Axis.X, _xTargetInput, _xMoveButton);
            BindAbsMove(Axis.Y, _yTargetInput, _yMoveButton);
            BindAbsMove(Axis.Z, _zTargetInput, _zMoveButton);
            BindAbsMove(Axis.TX, _txTargetInput, _txMoveButton);
            BindAbsMove(Axis.TY, _tyTargetInput, _tyMoveButton);
            BindAbsMove(Axis.TZ, _tzTargetInput, _tzMoveButton);

            BindStop(Axis.X, _xStopButton);
            BindStop(Axis.Y, _yStopButton);
            BindStop(Axis.Z, _zStopButton);
            BindStop(Axis.TX, _txStopButton);
            BindStop(Axis.TY, _tyStopButton);
            BindStop(Axis.TZ, _tzStopButton);

            BindStageHome(Axis.X, _xHomeButton, _stageHomeDirXCombo);
            BindStageHome(Axis.Y, _yHomeButton, _stageHomeDirYCombo);
            BindStageHome(Axis.Z, _zHomeButton, _stageHomeDirZCombo);

            _stageHostBox.Text = _system.StageHost;
            _hexapodHostBox.Text = _system.HexapodHost;
            _visionHostBox.Text = _system.VisionHost;
            _pivotCombo.SelectedIndex = 0;
            _scanAxisCombo.SelectedIndex = 0;
            _tiltZeroCombo.SelectedIndex = (int)_system.ScanTiltZeroMode;
            _prismPivotCombo.SelectedIndex = (int)_system.PrismPivotCalculation;
            InitPivotCompare();   // [임시] 피벗 방식 비교 버튼 (F_Main.PivotCompare.cs)
            UpdateMeasureInfo();
            UpdateProbeButtons();

            _statusTimer.Start();
            _probeTimer.Start();
        }

        /// <summary>
        /// 축 한 줄의 Jog 버튼/표시 라벨을 연결한다. ValidationSystem.JogRun/JogStop 이 축에 따라 스테이지/헥사포드로 나눠 보낸다.
        /// </summary>
        private void BindAxis(Axis axis, Button minusBtn, Button plusBtn, Label posLabel, Label statusLabel)
        {
            // 헥사포드 Jog 는 이동 한계까지 MOV 를 보내 두는 방식이라 정지가 빠지면 한계까지 간다.
            // MouseUp 없이 마우스 캡처를 잃는 경우(누른 채 Alt+Tab 등)에도 MouseCaptureChanged 로 정지한다 (한 번만).
            bool jogging = false;
            void Start(bool dir) { jogging = RequireAxisConnected(axis) && _system.JogRun(axis, dir); }
            void Stop() { if (jogging) { jogging = false; _system.JogStop(axis); } }

            minusBtn.MouseDown += (s, e) => Start(false);
            minusBtn.MouseUp += (s, e) => Stop();
            minusBtn.MouseCaptureChanged += (s, e) => Stop();
            plusBtn.MouseDown += (s, e) => Start(true);
            plusBtn.MouseUp += (s, e) => Stop();
            plusBtn.MouseCaptureChanged += (s, e) => Stop();
            _posLabels[axis] = posLabel;
            _statusLabels[axis] = statusLabel;
        }

        /// <summary>
        /// 축 한 줄의 [정지] 버튼을 연결한다 (감속 정지). 이동/원점찾기 중에도 눌러야 하므로 버튼은 막지 않는다.
        /// </summary>
        private void BindStop(Axis axis, Button stopBtn)
        {
            stopBtn.Click += async (s, e) =>
            {
                if (!RequireAxisConnected(axis))
                {
                    return;
                }
                await _system.StopAxisAsync(axis);
            };
        }

        /// <summary>
        /// 스테이지 축 한 줄의 [원점] 버튼을 연결한다 (그 축만 기계 원점 찾기, 방향은 아래 "찾는 방향" 콤보의 해당 축 값).
        /// </summary>
        private void BindStageHome(Axis axis, Button homeBtn, ComboBox dirCombo)
        {
            homeBtn.Click += async (s, e) =>
            {
                if (!RequireStageConnected())
                {
                    return;
                }
                if (!RequireMotorDirections(axis))
                {
                    return;
                }
                DialogResult answer = MessageBox.Show(
                    $"{axis} 축만 리밋 방향으로 이동해 기계 원점을 찾습니다. ({dirCombo.Text})\n주변에 부딪힐 것이 없는지 확인하셨습니까?",
                    "기계 원점 찾기", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
                if (answer != DialogResult.OK)
                {
                    return;
                }
                homeBtn.Enabled = false;
                if (await _system.HomeStageAxisAsync(axis, (HomeDirection)dirCombo.SelectedIndex))
                {
                    AppendLog(L($"[Stage] {axis} 기계 원점 찾기 완료", $"[Stage] {axis} homing done"));
                }
                homeBtn.Enabled = true;
            };
        }

        /// <summary>
        /// "찾는 방향" 콤보 하나를 연결한다: 저장된 방향으로 시작하고, 바꾸면 ValidationSystem 이 StageHost.txt 에 저장한다.
        /// </summary>
        private void BindStageHomeDirection(Axis axis, ComboBox dirCombo)
        {
            // SelectedIndexChanged 연결 전에 초기값을 넣어 시작할 때 저장되지 않게 한다.
            dirCombo.SelectedIndex = (int)_system.GetStageHomeDirection(axis);
            dirCombo.SelectedIndexChanged += (s, e) => _system.SetStageHomeDirection(axis, (HomeDirection)dirCombo.SelectedIndex);
        }

        /// <summary>
        /// 축 한 줄의 절대 이동 입력칸/[이동] 버튼을 연결한다. 목표값은 기계 좌표 (X,Y,Z: µm / TX,TY,TZ: arcmin).
        /// </summary>
        private void BindAbsMove(Axis axis, NumericUpDown targetInput, Button moveBtn)
        {
            moveBtn.Click += async (s, e) =>
            {
                if (!RequireAxisConnected(axis))
                {
                    return;
                }
                moveBtn.Enabled = false;
                await _system.MoveAbsAsync(axis, (double)targetInput.Value);
                moveBtn.Enabled = true;
            };
        }

        #region 연결 확인

        // 연결 안 된 장비로 동작하려 하면 로그와 팝업으로 알린다 (true = 연결됨, 계속 진행).
        private bool RequireStageConnected()
        {
            return RequireConnected(_system.Stage.IsConnected, "Stage", "스테이지(Motorized Stage)");
        }

        private bool RequireHexapodConnected()
        {
            return RequireConnected(_system.Hexapod.IsConnected, "Hexapod", "헥사포드(Hexapod)");
        }

        private bool RequireProbeConnected()
        {
            return RequireConnected(_system.Probe.IsConnected, "Probe", "프로브(Probe)");
        }

        /// <summary>축이 속한 장비(X,Y,Z = 스테이지, TX,TY,TZ = 헥사포드)의 연결을 확인한다.</summary>
        private bool RequireAxisConnected(Axis axis)
        {
            return MotorizedStage.Axes.Contains(axis) ? RequireStageConnected() : RequireHexapodConnected();
        }

        private bool RequireConnected(bool connected, string tag, string deviceName)
        {
            if (connected)
            {
                return true;
            }
            AppendLog(L($"[{tag}] 연결되어 있지 않습니다 - 먼저 [연결]하세요", $"[{tag}] Not connected - connect first"));
            MessageBox.Show(this, $"{deviceName}가 연결되어 있지 않습니다.\n먼저 [연결]을 눌러 연결하세요.",
                "연결 필요", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        #endregion

        #region UI 이벤트

        private void F_Main_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (_system.IsSystemInitRunning && e.CloseReason == CloseReason.UserClosing)
            {
                // 이동 중에 연결을 끊지 않도록 막는다. 멈추려면 [전체 정지 (비상)].
                MessageBox.Show("전체 시스템 초기화 중에는 종료할 수 없습니다.\n멈추려면 [전체 정지 (비상)]을 누르세요.",
                    "전체 시스템 초기화", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
                return;
            }
            if (_system.IsMeasureRunning && e.CloseReason == CloseReason.UserClosing)
            {
                MessageBox.Show("Pivot 찾기/Scan 중에는 종료할 수 없습니다.\n멈추려면 [전체 정지 (비상)]을 누르세요.",
                    "Pivot 찾기 / Scan", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
                return;
            }
            _statusTimer.Stop();
            _probeTimer.Stop();
            _system.DisconnectAll();   // 비전 포함
        }

        private async void StageConnectButton_Click(object sender, EventArgs e)
        {
            if (_system.Stage.IsConnected)
            {
                AppendLog(L("[Stage] 이미 연결되어 있습니다", "[Stage] Already connected"));
                return;
            }

            _stageConnectButton.Enabled = false;
            _stageHostBox.Enabled = false;
            _stageConnLabel.Text = "연결 중...";
            _stageConnLabel.ForeColor = Color.DarkOrange;

            bool connected = await _system.ConnectStageAsync(_stageHostBox.Text);

            _stageConnectButton.Enabled = true;
            _stageHostBox.Enabled = true;
            if (!connected)
            {
                _stageConnLabel.Text = "연결 실패";
                _stageConnLabel.ForeColor = Color.Red;
                return;
            }
            ResetSpeedToLow();

            // 새 컨트롤러 등으로 모터 방향이 설정(StageHost.txt)과 다르면 바로 알린다.
            RequireMotorDirections(MotorizedStage.Axes);
        }

        /// <summary>
        /// 컨트롤러의 모터 방향이 설정(StageHost.txt)과 같은지 확인하고, 다르거나 읽지 못하면 팝업을 띄우고 false.
        /// (DLL 도 원점 찾기/전체 시스템 초기화를 거부하지만, 실행 확인 창을 띄우기 전에 먼저 알린다)
        /// </summary>
        private bool RequireMotorDirections(params Axis[] axes)
        {
            Axis[] mismatches = _system.GetStageMotorDirectionMismatches();
            string text;
            if (mismatches == null)
            {
                text = "스테이지 모터 방향을 확인하지 못했습니다.\n\n" + _system.Stage.LastError;
                AppendLog(L("[Stage] 모터 방향을 확인하지 못했습니다", "[Stage] Could not check motor direction"));
            }
            else
            {
                string list = string.Join(", ", mismatches.Where(axis => axes.Contains(axis)));
                if (list.Length == 0)
                {
                    return true;
                }
                text = $"{list} 축의 모터 방향이 설정(StageHost.txt)과 다릅니다.\n이 상태로 움직이면 반대 방향으로 가서 충돌할 수 있습니다.\n\n" +
                    "[모터 방향] 창에서 [적용]을 누른 뒤 저속 조그로 이동 방향과 양쪽 리밋을 확인하고 기계 원점 찾기를 하세요.\n" +
                    "적용 전에는 기계 원점 찾기와 전체 시스템 초기화를 할 수 없습니다.";
                AppendLog(L($"[Stage] 모터 방향이 설정과 다릅니다 ({list}) - [모터 방향]에서 적용하세요",
                    $"[Stage] Motor direction differs from the settings ({list}) - apply it in [모터 방향] (Motor direction)"));
            }
            MessageBox.Show(this, text, "모터 방향 확인", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        private void StageDisconnectButton_Click(object sender, EventArgs e)
        {
            _system.DisconnectStage();
        }

        private async void HexapodConnectButton_Click(object sender, EventArgs e)
        {
            if (!_system.ConnectHexapod(_hexapodHostBox.Text))
            {
                return;
            }
            ResetSpeedToLow();

            // 컨트롤러 전원을 켤 때마다 레퍼런스가 풀린다. 안 잡혀 있으면 이동(조그/절대이동/원점이동)이 모두 거부된다.
            if (_system.Hexapod.IsReferenced() == false)
            {
                AppendLog(L("[Hexapod] 레퍼런스가 잡혀 있지 않습니다 - [레퍼런스]를 눌러야 이동할 수 있습니다", "[Hexapod] Not referenced - press [레퍼런스] (Reference) before moving"));
                await RunHexapodReferenceAsync();
            }
        }

        /// <summary>
        /// [스캔]: 네트워크의 PI 컨트롤러를 찾아 IP 를 입력칸에 채운다. 하나면 바로 채우고, 여러 개면 목록에서 고르게 한다.
        /// 연결은 하지 않는다 - 확인 후 [연결]을 누른다.
        /// </summary>
        private async void HexapodScanButton_Click(object sender, EventArgs e)
        {
            _hexapodScanButton.Enabled = false;
            AppendLog(L("[Hexapod] 컨트롤러 검색 중...", "[Hexapod] Searching for controllers..."));
            string[] found = await _system.Hexapod.ScanControllersAsync();
            _hexapodScanButton.Enabled = true;
            if (found == null)
            {
                return;   // 실패 원인은 DLL 로그로 표시된다
            }

            if (found.Length == 0)
            {
                AppendLog(L("[Hexapod] 컨트롤러를 찾지 못했습니다 (PC 네트워크 대역/케이블/방화벽 확인)", "[Hexapod] No controller found (check the PC subnet, cable and firewall)"));
                return;
            }
            foreach (string description in found)
            {
                AppendLog(L("[Hexapod] 발견: ", "[Hexapod] Found: ") + description);
            }
            if (found.Length == 1)
            {
                SelectScannedHexapod(found[0]);
                return;
            }

            var menu = new ContextMenuStrip();
            foreach (string description in found)
            {
                menu.Items.Add(description, null, (s, args) => SelectScannedHexapod(description));
            }
            menu.Show(_hexapodScanButton, new Point(0, _hexapodScanButton.Height));
        }

        private void SelectScannedHexapod(string description)
        {
            string host = Hexapod.ParseHostFromDescription(description, out int port);
            if (host == null)
            {
                AppendLog(L("[Hexapod] 검색 결과에서 IP 를 찾지 못했습니다: ", "[Hexapod] No IP found in the search result: ") + description);
                return;
            }
            // 헥사포드는 포트 50000 고정으로 접속한다.
            if (port != Hexapod.Port)
            {
                AppendLog(L($"[Hexapod] 주의: 포트가 {port} 입니다 - 이 프로그램은 {Hexapod.Port} 으로만 접속합니다", $"[Hexapod] Warning: port is {port} - this program connects on {Hexapod.Port} only"));
            }
            _hexapodHostBox.Text = host;
            AppendLog(L($"[Hexapod] IP {host} 선택 - [연결]을 누르세요", $"[Hexapod] IP {host} selected - press [연결] (Connect)"));
        }

        private void HexapodCoordSystemButton_Click(object sender, EventArgs e)
        {
            if (!RequireHexapodConnected())
            {
                return;
            }
            using (var form = new F_CoordSystem(_system, AppendLog))
            {
                form.ShowDialog(this);
            }
        }

        /// <summary>[소프트 리밋]: 헥사포드 TX, TY, TZ 소프트웨어 리밋 설정 창 (좌표계별, 활성 좌표계 값으로 이동/조그를 검사).</summary>
        private void HexapodSoftLimitButton_Click(object sender, EventArgs e)
        {
            if (!RequireHexapodConnected())
            {
                return;
            }
            using (var form = new F_HexapodSoftLimit(_system, AppendLog))
            {
                form.ShowDialog(this);
            }
        }

        /// <summary>[3D 보기]: 헥사포드 3D 창을 띄운다 (비모달 - 띄운 채로 조그하면 자세가 따라 움직인다). 이미 열려 있으면 앞으로.</summary>
        private void Hexapod3DButton_Click(object sender, EventArgs e)
        {
            if (!RequireHexapodConnected())
            {
                return;
            }
            if (_hexapod3DForm == null || _hexapod3DForm.IsDisposed)
            {
                _hexapod3DForm = new Hexapod3DForm(_system.Hexapod);   // DLL 제공 3D 창
                _hexapod3DForm.Show(this);
            }
            else
            {
                _hexapod3DForm.Activate();
            }
        }

        private async void HexapodReferenceButton_Click(object sender, EventArgs e)
        {
            await RunHexapodReferenceAsync();
        }

        /// <summary>확인 창을 띄운 뒤 헥사포드 레퍼런스(FRF)를 잡는다. 헥사포드가 레퍼런스 위치(6축 0)로 실제 이동한다.</summary>
        private async Task RunHexapodReferenceAsync()
        {
            if (!RequireHexapodConnected())
            {
                return;
            }
            DialogResult answer = MessageBox.Show(
                "헥사포드가 레퍼런스 위치(모든 축 0)로 이동하며 레퍼런스를 잡습니다.\n주변에 부딪힐 것이 없는지 확인하셨습니까?",
                "헥사포드 레퍼런스", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
            if (answer != DialogResult.OK)
            {
                return;
            }

            // 레퍼런스 중에는 일반 정지(헥사포드 축별 [정지], [전체 정지])를 막는다 (사용자 요청).
            // [전체 정지 (비상)]은 안전을 위해 그대로 둔다.
            Button[] stopButtons = { _txStopButton, _tyStopButton, _tzStopButton, _stopAllNormalButton };
            _hexapodReferenceButton.Enabled = false;
            foreach (var button in stopButtons)
            {
                button.Enabled = false;
            }
            try
            {
                AppendLog(L("[Hexapod] 레퍼런스 잡는 중...", "[Hexapod] Referencing..."));
                if (await _system.Hexapod.ReferenceAsync())
                {
                    AppendLog(L("[Hexapod] 레퍼런스 완료", "[Hexapod] Referencing done"));
                }
            }
            finally
            {
                _hexapodReferenceButton.Enabled = true;
                foreach (var button in stopButtons)
                {
                    button.Enabled = true;
                }
            }
        }

        private async void VisionConnectButton_Click(object sender, EventArgs e)
        {
            _visionConnectButton.Enabled = false;
            _visionHostBox.Enabled = false;
            _visionConnLabel.Text = "연결 중...";
            _visionConnLabel.ForeColor = Color.DarkOrange;

            // 성공하면 DLL 이 주소를 VisionHost.txt 에 저장한다. 실패 원인은 DLL 로그로 표시된다.
            bool connected = await _system.ConnectVisionAsync(_visionHostBox.Text);

            _visionConnectButton.Enabled = true;
            _visionHostBox.Enabled = true;
            if (!connected)
            {
                _visionConnLabel.Text = "연결 실패";
                _visionConnLabel.ForeColor = Color.Red;
            }
        }

        private void VisionDisconnectButton_Click(object sender, EventArgs e)
        {
            _system.DisconnectVision();
            AppendLog(L("[Vision] 연결 해제", "[Vision] Disconnected"));
        }

        /// <summary>
        /// [비전 보정]: 비전에 R_C@1 을 보내 A_R 의 검출 오프셋을 받고, 현재 위치에서 오프셋 × <see cref="VisionCorrectionSign"/> 만큼 상대 이동한다.
        /// X,Y,Z 는 스테이지, TX,TY,TZ 는 헥사포드 (동시에 이동). 연결 안 된 장비는 건너뛴다.
        /// </summary>
        private async void VisionCorrectButton_Click(object sender, EventArgs e)
        {
            if (!RequireConnected(_system.Vision.IsConnected, "Vision", "비전(Vision)"))
            {
                return;
            }

            _visionCorrectButton.Enabled = false;
            try
            {
                AppendLog(L("[Vision] R_C@1 전송 - 오프셋 요청", "[Vision] Sent R_C@1 - requesting offset"));
                VisionResult result = await _system.Vision.MeasureAsync(1);
                if (result == null)
                {
                    return;   // 원인은 DLL 로그로 표시된다
                }
                double[] received = { result.X[0], result.Y[0], result.Z[0], result.TX[0], result.TY[0], result.TZ[0] };
                AppendLog(L("[Vision] A_R 수신 - ", "[Vision] A_R received - ")
                    + $"X={received[0]:0.000}, Y={received[1]:0.000}, Z={received[2]:0.000} µm, "
                    + $"TX={received[3]:0.000}, TY={received[4]:0.000}, TZ={received[5]:0.000} arcmin");

                // 비전 오류값: 99999 = 마크 검출 실패, 88888 = 트리거 미수신 (프레임 누락). 하나라도 있으면 이동하지 않는다.
                if (received.Any(v => v == Vision.MarkNotFoundValue))
                {
                    AppendLog(L("[Vision] 마크 검출 실패 (99999) - 보정 이동하지 않습니다", "[Vision] Mark not found (99999) - correction move skipped"));
                    MessageBox.Show(this, "비전 마크 검출에 실패했습니다 (99999).\r\n보정 이동을 하지 않습니다.", "비전 보정", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (received.Any(v => v == Vision.MissingFrameValue))
                {
                    AppendLog(L("[Vision] 트리거 미수신 (88888) - 보정 이동하지 않습니다", "[Vision] Trigger not received (88888) - correction move skipped"));
                    MessageBox.Show(this, "비전 트리거가 들어오지 않았습니다 (88888).\r\n보정 이동을 하지 않습니다.", "비전 보정", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                double[] move = received.Select((v, i) => v * VisionCorrectionSign[i]).ToArray();
                AppendLog(L("[Vision] 보정 이동 (상대) - ", "[Vision] Correction move (relative) - ")
                    + $"X={move[0]:0.000}, Y={move[1]:0.000}, Z={move[2]:0.000} µm, "
                    + $"TX={move[3]:0.000}, TY={move[4]:0.000}, TZ={move[5]:0.000} arcmin");

                // 이동 실패 원인은 DLL 로그로 표시된다 (헥사포드 레퍼런스 안 잡힘 등)
                var moves = new List<Task<bool>>();
                if (_system.Stage.IsConnected)
                {
                    moves.Add(_system.Stage.MoveAsync(new[] { Axis.X, Axis.Y, Axis.Z }, new[] { move[0], move[1], move[2] }, false));
                }
                else
                {
                    AppendLog(L("[Vision] 스테이지가 연결되어 있지 않아 X,Y,Z 보정은 건너뜁니다", "[Vision] Stage not connected - skipping X,Y,Z"));
                }
                if (_system.Hexapod.IsConnected)
                {
                    moves.Add(_system.Hexapod.MoveAsync(new[] { Axis.TX, Axis.TY, Axis.TZ }, new[] { move[3], move[4], move[5] }, false));
                }
                else
                {
                    AppendLog(L("[Vision] 헥사포드가 연결되어 있지 않아 TX,TY,TZ 보정은 건너뜁니다", "[Vision] Hexapod not connected - skipping TX,TY,TZ"));
                }

                bool[] results = await Task.WhenAll(moves);
                if (results.Length > 0 && results.All(ok => ok))
                {
                    AppendLog(L("[Vision] 보정 이동 완료", "[Vision] Correction move done"));
                }
            }
            finally
            {
                _visionCorrectButton.Enabled = true;
            }
        }

        /// <summary>
        /// 연결 직후 컨트롤러에 남아 있던 속도로 움직이지 않도록 항상 저속으로 맞춘다.
        /// 속도 콤보가 두 장비 공용이므로, 이미 연결된 다른 장비도 함께 저속이 된다 (콤보 표시와 실제 속도를 일치시키기 위함).
        /// </summary>
        private void ResetSpeedToLow()
        {
            if (_speedCombo.SelectedIndex != 0)
            {
                // SelectedIndexChanged 핸들러가 ApplySpeed(0) 을 호출한다.
                _speedCombo.SelectedIndex = 0;
            }
            else
            {
                ApplySpeed(0);
            }
        }

        /// <summary>
        /// 속도 단계를 적용하고 결과를 로그로 남긴다. 콤보 변경과 연결 시 저속 설정이 모두 이 함수를 거친다.
        /// 콤보 순서(저속/중속/고속)가 SpeedLevel 값(Low=0, Medium=1, High=2)과 같다.
        /// </summary>
        private void ApplySpeed(int level)
        {
            string result = _system.SetSpeedLevel((SpeedLevel)level);
            AppendLog(L($"속도: {_speedCombo.Items[level]} ({result})", $"Speed: {(SpeedLevel)level} ({result})"));
        }

        private void HexapodDisconnectButton_Click(object sender, EventArgs e)
        {
            _system.DisconnectHexapod();
        }

        /// <summary>[모터 방향]: 스테이지 X, Y, Z 모터 회전 방향(REV) 설정 창.</summary>
        private void StageDirectionButton_Click(object sender, EventArgs e)
        {
            if (!RequireStageConnected())
            {
                return;
            }
            using (var form = new F_StageDirection(_system, AppendLog))
            {
                form.ShowDialog(this);
            }
        }

        private async void StageFindHomeButton_Click(object sender, EventArgs e)
        {
            if (!RequireStageConnected() || !RequireMotorDirections(MotorizedStage.Axes))
            {
                return;
            }
            HomeDirection x = (HomeDirection)_stageHomeDirXCombo.SelectedIndex;
            HomeDirection y = (HomeDirection)_stageHomeDirYCombo.SelectedIndex;
            HomeDirection z = (HomeDirection)_stageHomeDirZCombo.SelectedIndex;
            DialogResult answer = MessageBox.Show(
                $"X, Y, Z 축이 리밋 방향으로 이동해 기계 원점을 찾습니다. ({_stageHomeDirXCombo.Text}, {_stageHomeDirYCombo.Text}, {_stageHomeDirZCombo.Text})\n주변에 부딪힐 것이 없는지 확인하셨습니까?",
                "기계 원점 찾기", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
            if (answer != DialogResult.OK)
            {
                return;
            }
            _stageFindHomeButton.Enabled = false;
            if (await _system.HomeStageAsync(x, y, z))
            {
                AppendLog(L("[Stage] 기계 원점 찾기 완료", "[Stage] Homing done"));
            }
            _stageFindHomeButton.Enabled = true;
        }

        /// <summary>
        /// 전체 시스템 초기화 (세 장비 모두): 헥사포드 0 → 스테이지 기계 원점 찾기 → 측정 원점으로 이동 후 스테이지 0 → 프로브 전체 영점.
        /// 측정 원점이 저장된 적 없으면 DLL 이 스테이지 기계 원점 찾기까지만 한다.
        /// </summary>
        private async void SystemInitButton_Click(object sender, EventArgs e)
        {
            bool hasOrigin = _system.GetStageMeasureOrigin() != null;
            if (!RequireStageConnected() || (hasOrigin && (!RequireHexapodConnected() || !RequireProbeConnected()))
                || !RequireMotorDirections(MotorizedStage.Axes))
            {
                return;
            }
            HomeDirection x = (HomeDirection)_stageHomeDirXCombo.SelectedIndex;
            HomeDirection y = (HomeDirection)_stageHomeDirYCombo.SelectedIndex;
            HomeDirection z = (HomeDirection)_stageHomeDirZCombo.SelectedIndex;
            string directions = $"({_stageHomeDirXCombo.Text}, {_stageHomeDirYCombo.Text}, {_stageHomeDirZCombo.Text})";
            string message = hasOrigin
                ? "전체 시스템 초기화를 실행합니다.\n" +
                  "1. 헥사포드 TX, TY, TZ → 0\n" +
                  $"2. 스테이지 X, Y, Z 기계 원점 찾기 {directions}\n" +
                  "3. 저장된 측정 원점으로 이동 후 스테이지 0 설정\n" +
                  "4. 프로브 전체 영점\n\n" +
                  "축이 리밋까지 크게 움직입니다. 프로브 등 주변에 부딪힐 것이 없는지 확인하셨습니까?"
                : $"저장된 측정 원점이 없어 스테이지 기계 원점 찾기만 합니다. {directions}\n" +
                  "끝나면 측정 원점으로 쓸 위치로 옮긴 뒤 [측정 원점 저장]을 누르세요.\n\n" +
                  "축이 리밋까지 크게 움직입니다. 프로브 등 주변에 부딪힐 것이 없는지 확인하셨습니까?";
            DialogResult answer = MessageBox.Show(message, "전체 시스템 초기화", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
            if (answer != DialogResult.OK)
            {
                return;
            }
            // 실행 중에는 [전체 정지 (비상)]만 누를 수 있게 나머지 화면을 막고, 진행 상태를 배너로 보여 준다 (StatusTimer_Tick 이 갱신).
            _systemInitHasOrigin = hasOrigin;
            _systemInitLastStep = SystemInitStep.None;
            _systemInitWatch.Restart();
            LockUiForSystemInit();
            ShowSystemInitBanner(SystemInitBannerRunning, "전체 시스템 초기화 시작 중...");
            _systemInitButton.Text = "초기화 진행 중...";

            bool ok = await _system.HomeAndZeroProbesAsync(x, y, z);
            _systemInitWatch.Stop();
            SystemInitStep failedStep = _systemInitLastStep;
            string elapsed = $"소요 {_systemInitWatch.Elapsed.TotalSeconds:0}초, {DateTime.Now:HH:mm:ss}";

            _systemInitButton.Text = "▶ 전체 시스템 초기화";
            UnlockUiAfterSystemInit();

            if (ok)
            {
                string done = hasOrigin
                    ? "✔ 전체 시스템 초기화 완료"
                    : "✔ 기계 원점 찾기 완료 - 측정 원점으로 쓸 위치로 옮긴 뒤 [측정 원점 저장]";
                ShowSystemInitBanner(SystemInitBannerDone, $"{done}   ({elapsed})");
                MessageBox.Show(hasOrigin
                        ? "전체 시스템 초기화가 완료되었습니다.\n스테이지/헥사포드 0 위치에서 프로브 영점이 잡혔습니다."
                        : "기계 원점 찾기가 완료되었습니다.\n측정 원점으로 쓸 위치로 옮긴 뒤 [측정 원점 저장]을 누르세요.",
                    "전체 시스템 초기화", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else if (_system.SystemInitAborted)
            {
                ShowSystemInitBanner(SystemInitBannerFailed,
                    $"■ 전체 시스템 초기화 중단됨 (정지 명령) - {SystemInitStepText(failedStep)} 단계에서 멈춤   ({elapsed})");
                MessageBox.Show($"정지 명령으로 전체 시스템 초기화를 중단했습니다.\n중단 단계: {SystemInitStepText(failedStep)}\n\n" +
                    "원점/영점이 잡히지 않은 상태입니다. 주변을 확인한 뒤 다시 실행하세요.",
                    "전체 시스템 초기화", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                // 실패 원인은 DLL 로그에 이미 남는다 (LastError 와 같은 내용).
                string where = failedStep == SystemInitStep.None ? "시작 전 확인" : SystemInitStepText(failedStep);
                ShowSystemInitBanner(SystemInitBannerFailed, $"✖ 전체 시스템 초기화 실패 - {where}   ({elapsed})");
                MessageBox.Show($"전체 시스템 초기화 실패 ({where}):\n" + _system.LastError, "전체 시스템 초기화",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        #region 전체 시스템 초기화 표시 / 화면 잠금

        private static readonly Color SystemInitBannerRunning = Color.DarkOrange;
        private static readonly Color SystemInitBannerDone = Color.ForestGreen;
        private static readonly Color SystemInitBannerFailed = Color.Firebrick;

        private readonly System.Diagnostics.Stopwatch _systemInitWatch = new System.Diagnostics.Stopwatch();
        private bool _systemInitHasOrigin;
        private SystemInitStep _systemInitLastStep;   // 끝났을 때 어느 단계였는지 (DLL 은 끝나면 None 으로 돌아간다)
        private bool _systemInitStopPressed;

        // 초기화 중 막아 둔 컨트롤과 원래 Enabled 상태
        private readonly Dictionary<Control, bool> _systemInitLocked = new Dictionary<Control, bool>();

        private string SystemInitStepText(SystemInitStep step)
        {
            if (!_systemInitHasOrigin)
            {
                return "스테이지 기계 원점 찾기 (측정 원점 없음)";
            }
            switch (step)
            {
                case SystemInitStep.HexapodToZero: return "1/4 헥사포드 TX, TY, TZ → 0";
                case SystemInitStep.StageHoming: return "2/4 스테이지 기계 원점 찾기";
                case SystemInitStep.StageToOrigin: return "3/4 측정 원점으로 이동 후 스테이지 0 설정";
                case SystemInitStep.ProbeZero: return "4/4 프로브 전체 영점";
                default: return "시작 전 확인";
            }
        }

        private void ShowSystemInitBanner(Color color, string text)
        {
            _systemInitBanner.BackColor = color;
            _systemInitBanner.Text = text;
            _systemInitBanner.Visible = true;
        }

        /// <summary>StatusTimer_Tick 에서 호출: 실행 중이면 단계/경과 시간을 배너에 표시한다.</summary>
        private void UpdateSystemInitBanner()
        {
            if (!_system.IsSystemInitRunning)
            {
                return;
            }
            SystemInitStep step = _system.CurrentSystemInitStep;
            if (step != SystemInitStep.None)
            {
                _systemInitLastStep = step;
            }
            string dots = new string('.', 1 + (int)(_systemInitWatch.ElapsedMilliseconds / 500 % 3));
            SetRunningBanner(_systemInitStopPressed
                ? $"■ 정지 명령 - 초기화 중단 중{dots}   ({SystemInitStepText(_systemInitLastStep)})"
                : $"⏳ 전체 시스템 초기화 중{dots}   {SystemInitStepText(_systemInitLastStep)}   " +
                  $"(경과 {_systemInitWatch.Elapsed.TotalSeconds:0}초)   ※ [전체 정지 (비상)]만 누를 수 있습니다");
        }

        private void SetRunningBanner(string text)
        {
            if (_systemInitBanner.Text != text)
            {
                _systemInitBanner.Text = text;
            }
            _systemInitBanner.BackColor = _systemInitStopPressed ? SystemInitBannerFailed : SystemInitBannerRunning;
        }

        // 결과 배너는 클릭하면 닫는다 (실행 중에는 닫지 않음).
        private void SystemInitBanner_Click(object sender, EventArgs e)
        {
            if (!_system.IsSystemInitRunning && !_system.IsMeasureRunning)
            {
                _systemInitBanner.Visible = false;
            }
        }

        /// <summary>[전체 정지], [전체 정지 (비상)] 와 로그창(스크롤용)만 남기고 화면의 모든 입력을 막는다.</summary>
        private void LockUiForSystemInit()
        {
            _systemInitStopPressed = false;
            _systemInitLocked.Clear();
            LockChildren(this);
        }

        private void LockChildren(Control parent)
        {
            foreach (Control control in parent.Controls)
            {
                if (control == _stopAllButton || control == _stopAllNormalButton || control == _logBox || control == _systemInitBanner)
                {
                    continue;
                }
                if (control.Contains(_stopAllButton) || control.Contains(_stopAllNormalButton))
                {
                    LockChildren(control);   // 정지 버튼이 든 패널은 패널 자체는 두고 안쪽만 막는다
                    continue;
                }
                _systemInitLocked[control] = control.Enabled;
                control.Enabled = false;
            }
        }

        private void UnlockUiAfterSystemInit()
        {
            foreach (KeyValuePair<Control, bool> pair in _systemInitLocked)
            {
                pair.Key.Enabled = pair.Value;
            }
            _systemInitLocked.Clear();
            UpdateProbeButtons();   // 그 사이 프로브 연결 상태가 바뀌었을 수 있다
        }

        #endregion

        #region Pivot 찾기 / Scan

        // 콤보 순서 = PivotTarget / ScanAxis 값 순서
        private static readonly PivotTarget[] PivotTargets = { PivotTarget.TX, PivotTarget.TY, PivotTarget.TZ, PivotTarget.P45, PivotTarget.PTX, PivotTarget.All };
        private static readonly ScanAxis[] ScanAxes = { ScanAxis.X, ScanAxis.Y, ScanAxis.Z, ScanAxis.TX, ScanAxis.TY, ScanAxis.TZ, ScanAxis.P45, ScanAxis.PTX };

        private string _measureName = "";

        /// <summary>
        /// [Pivot 찾기]: 콤보에서 고른 피벗을 비전으로 찾아 저장한다 (DLL: <see cref="ValidationSystem.FindPivotAsync"/>).
        /// 전체 시스템 초기화와 비전 연결이 되어 있어야 한다. 실행 중에는 [전체 정지 (비상)]만 누를 수 있다.
        /// </summary>
        private async void PivotFindButton_Click(object sender, EventArgs e)
        {
            PivotTarget target = PivotTargets[_pivotCombo.SelectedIndex];
            if (!RequireMeasureReady())
            {
                return;
            }
            DialogResult answer = MessageBox.Show(
                $"{_pivotCombo.Text} 피벗을 찾습니다.\n\n" +
                "CSH 원점(비전 X, Y, Z = 0)으로 스테이지를 맞춘 뒤 헥사포드를 약 ±3° 돌리며 비전으로 회전 중심을 찾습니다.\n" +
                "TX/TY/TZ 피벗을 찾으면 그 위치에서 프로브 영점을 잡고 Fid Org 도 다시 찾습니다.\n" +
                "속도는 중속으로 바뀌고, 끝나면 저속으로 돌아옵니다.\n\n" +
                "이 범위에서 프로브와 주변에 부딪힐 것이 없는지 확인하셨습니까?",
                "Pivot 찾기", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.OK)
            {
                return;
            }
            await RunMeasureAsync($"Pivot 찾기 ({_pivotCombo.Text})", () => _system.FindPivotAsync(target));
        }

        /// <summary>
        /// [Scan]: 콤보에서 고른 축을 스캔하고 결과를 csv 로 저장한다 (DLL: <see cref="ValidationSystem.ScanAsync"/>).
        /// 행정/간격/반복(100 프레임)은 DLL 에 고정되어 있고, [Probe Reset] 만 고를 수 있다.
        /// </summary>
        private async void ScanButton_Click(object sender, EventArgs e)
        {
            ScanAxis axis = ScanAxes[_scanAxisCombo.SelectedIndex];
            bool probeReset = _probeResetCheck.Checked;
            if (!RequireMeasureReady())
            {
                return;
            }
            DialogResult answer = MessageBox.Show(
                $"{_scanAxisCombo.Text} 축을 스캔합니다{(probeReset ? " (Probe Reset)" : "")}.\n\n" +
                "CSH 원점을 다시 찾은 뒤 축을 끝에서 끝까지 움직이며 위치마다 비전 100 프레임과 프로브 값을 저장합니다 (수십 분 걸릴 수 있음).\n" +
                (probeReset ? "Probe Reset: 프로브 영점을 다시 잡고 Fid Org / 피벗을 다시 찾습니다.\n" : "") +
                $"결과: {ValidationSystem.ResultDirectory}\n" +
                "속도는 중속으로 바뀌고, 끝나면 저속으로 돌아옵니다.\n\n" +
                "이 범위에서 프로브와 주변에 부딪힐 것이 없는지 확인하셨습니까?",
                "Scan", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.OK)
            {
                return;
            }
            string mode = _tiltZeroCombo.SelectedIndex > 0 ? ", 각도 영점 " + _tiltZeroCombo.Text : "";
            await RunMeasureAsync($"Scan ({_scanAxisCombo.Text}{(probeReset ? ", Probe Reset" : "")}{mode})", () => _system.ScanAsync(axis, probeReset));
        }

        /// <summary>
        /// [각도 영점] (장비 확인용 임시 옵션): Scan 의 비전 TX, TY, TZ 영점 방식 (DLL: <see cref="ValidationSystem.ScanTiltZeroMode"/>).
        /// 기존 (빼기) = 헥사포드 0 에서 잰 값을 뺀다, 1:1 보정 / 응답 행렬 = 비전 TX~TZ = 0 자세를 찾아 그 자세 기준으로 스캔한다.
        /// </summary>
        private void TiltZeroCombo_SelectedIndexChanged(object sender, EventArgs e)
        {
            _system.ScanTiltZeroMode = (TiltZeroMode)_tiltZeroCombo.SelectedIndex;
        }

        /// <summary>[프리즘 피벗] (장비 확인용 임시 옵션): P45/PTX 피벗 회전 중심 계산 방식 (DLL: <see cref="ValidationSystem.PrismPivotCalculation"/>).</summary>
        private void PrismPivotCombo_SelectedIndexChanged(object sender, EventArgs e)
        {
            _system.PrismPivotCalculation = (PrismPivotMethod)_prismPivotCombo.SelectedIndex;
        }

        // 네 장비가 모두 연결되어 있고 전체 시스템 초기화가 되어 있어야 한다 (DLL 도 확인하지만, 확인 창 전에 먼저 알린다).
        private bool RequireMeasureReady()
        {
            if (!RequireStageConnected() || !RequireHexapodConnected() || !RequireProbeConnected()
                || !RequireConnected(_system.Vision.IsConnected, "Vision", "비전(Vision)"))
            {
                return false;
            }
            if (!_system.IsSystemInitialized)
            {
                AppendLog(L("[System] Pivot 찾기/Scan 은 전체 시스템 초기화를 한 뒤에 할 수 있습니다", "[System] Run system init before pivot finding/scan"));
                MessageBox.Show("전체 시스템 초기화를 먼저 하세요.\n\n" +
                    "초기화한 뒤에 연결 해제, 원점 찾기, 헥사포드 레퍼런스/좌표계 변경, 프로브 영점/스캔/새 모듈 추가를 했다면 다시 초기화해야 합니다.",
                    "Pivot 찾기 / Scan", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        // 실행 중에는 화면을 막고 배너로 진행을 보여 준다 (StatusTimer_Tick → UpdateMeasureBanner). 끝나면 결과를 배너와 팝업으로 알린다.
        private async Task RunMeasureAsync(string name, Func<Task<bool>> run)
        {
            _measureName = name;
            ResetSpeedToLow();   // DLL 이 실행 중 중속, 끝나면 저속으로 바꾼다 - 화면의 속도 콤보는 저속으로 둔다
            _systemInitWatch.Restart();
            LockUiForSystemInit();
            ShowSystemInitBanner(SystemInitBannerRunning, $"{name} 시작 중...");

            await run();
            _systemInitWatch.Stop();
            UnlockUiAfterSystemInit();
            UpdateMeasureInfo();

            MeasureResult result = _system.LastMeasureResult;
            string elapsed = $"소요 {_systemInitWatch.Elapsed.TotalMinutes:0.0}분, {DateTime.Now:HH:mm:ss}";
            string files = result == null || result.Files.Count == 0 ? "" : "\n\n저장한 파일:\n" + string.Join("\n", result.Files.Distinct());
            if (result != null && result.Success)
            {
                ShowSystemInitBanner(SystemInitBannerDone, $"✔ {name} 완료   ({elapsed})");
                MessageBox.Show($"{name} 이(가) 완료되었습니다.{files}", name, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else if (result != null && result.Aborted)
            {
                ShowSystemInitBanner(SystemInitBannerFailed, $"■ {name} 중단됨 (정지 명령)   ({elapsed})");
                MessageBox.Show($"정지 명령으로 {name} 을(를) 중단했습니다.\n축은 멈춘 위치에 있습니다. 주변을 확인한 뒤 [원점으로 이동]으로 되돌리세요.{files}",
                    name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                string reason = result?.Message ?? _system.LastError?.ToString();
                ShowSystemInitBanner(SystemInitBannerFailed, $"✖ {name} 실패   ({elapsed})");
                MessageBox.Show($"{name} 실패:\n{reason}{files}", name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static string MeasureStepText(MeasureProgress progress)
        {
            string count = progress.Total > 0 ? $" ({progress.Current}/{progress.Total})" : "";
            string target = progress.Target.Length > 0 ? " " + progress.Target : "";
            switch (progress.Step)
            {
                case MeasureStep.Preparing: return "시작 준비";
                case MeasureStep.FindCSHorg: return "CSH 원점 찾기" + count;
                case MeasureStep.FindPivot: return $"{target.Trim()} 피벗 찾기" + count;
                case MeasureStep.FindFidOrg: return "Fid Org 찾기" + target + count;
                case MeasureStep.FindPrismPivot: return $"{target.Trim()} 프리즘 피벗 찾기" + count;
                case MeasureStep.Scanning: return $"{target.Trim()} 스캔" + count;
                case MeasureStep.FindTiltZero: return $"{target.Trim()} 비전 각도 영점 찾기" + count;
                case MeasureStep.Returning: return "원위치 복귀";
                default: return "시작/종료 중";
            }
        }

        /// <summary>StatusTimer_Tick 에서 호출: 실행 중이면 단계/진행/경과 시간을 배너에 표시한다.</summary>
        private void UpdateMeasureBanner()
        {
            if (!_system.IsMeasureRunning)
            {
                return;
            }
            string dots = new string('.', 1 + (int)(_systemInitWatch.ElapsedMilliseconds / 500 % 3));
            string step = MeasureStepText(_system.CurrentMeasureProgress);
            SetRunningBanner(_systemInitStopPressed
                ? $"■ 정지 명령 - {_measureName} 중단 중{dots}   ({step})"
                : $"⏳ {_measureName} 실행 중{dots}   {step}   " +
                  $"(경과 {_systemInitWatch.Elapsed.TotalMinutes:0.0}분)   ※ [전체 정지 (비상)]만 누를 수 있습니다");
        }

        // 저장된 피벗 / Fid Org 표시 (Scan 은 회전축이면 그 피벗이 있어야 한다 - Probe Reset 이면 다시 찾음)
        private void UpdateMeasureInfo()
        {
            string Mark(double[] value) => value != null ? "✔" : "✖";
            _measureInfoLabel.Text = "저장된 피벗: " + string.Join("  ", PivotTargets.Take(5).Select(t => $"{t} {Mark(_system.GetSavedPivot(t))}"))
                + $"   /   Fid Org {Mark(_system.GetSavedFidOrg())}";
        }

        #endregion

        private void StageSaveOriginButton_Click(object sender, EventArgs e)
        {
            if (!RequireStageConnected())
            {
                return;
            }
            DialogResult answer = MessageBox.Show(
                "현재 스테이지 X, Y, Z 위치를 측정 원점으로 저장합니다. (헥사포드는 항상 TX, TY, TZ = 0)\n" +
                "이후 [전체 시스템 초기화]는 이 위치에서 프로브 영점을 잡습니다. 이전에 저장한 측정 원점은 사라집니다.\n\n" +
                "정말 현재 위치를 측정 원점으로 저장하시겠습니까?",
                "측정 원점 저장", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes)
            {
                return;
            }
            if (!_system.SaveStageMeasureOriginFromCurrent())
            {
                MessageBox.Show("측정 원점 저장 실패:\n" + _system.LastError, "측정 원점 저장", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async void StageMoveHomeButton_Click(object sender, EventArgs e)
        {
            if (!RequireStageConnected())
            {
                return;
            }
            _stageMoveHomeButton.Enabled = false;
            await _system.MoveStageToZeroAsync();
            _stageMoveHomeButton.Enabled = true;
        }

        private async void HexapodMoveHomeButton_Click(object sender, EventArgs e)
        {
            if (!RequireHexapodConnected())
            {
                return;
            }
            _hexapodMoveHomeButton.Enabled = false;
            await _system.MoveHexapodToZeroAsync();
            _hexapodMoveHomeButton.Enabled = true;
        }

        // 전체 정지는 연결된 장비만 멈추면 되므로, 둘 다 연결 안 됐을 때만 알린다 (비상 정지는 확인 전에 먼저 보낸다).
        private async void StopAllNormalButton_Click(object sender, EventArgs e)
        {
            if (_system.IsSystemInitRunning || _system.IsMeasureRunning)
            {
                _systemInitStopPressed = true;   // 감속 정지로도 DLL 이 초기화 / Pivot 찾기 / Scan 을 중단한다
                UpdateSystemInitBanner();
                UpdateMeasureBanner();
            }
            if (!RequireAnyMotionConnected())
            {
                return;
            }
            await _system.StopAllAsync();
        }

        private async void StopAllButton_Click(object sender, EventArgs e)
        {
            Task stop = _system.EmergencyStopAllAsync();   // 전체 시스템 초기화 중이면 DLL 이 초기화도 중단한다
            if (_system.IsSystemInitRunning || _system.IsMeasureRunning)
            {
                _systemInitStopPressed = true;
                UpdateSystemInitBanner();
                UpdateMeasureBanner();
            }
            RequireAnyMotionConnected();
            await stop;
        }

        private bool RequireAnyMotionConnected()
        {
            return _system.Stage.IsConnected || _system.Hexapod.IsConnected
                || RequireConnected(false, "Stop", "스테이지/헥사포드");
        }

        private async void ProbeConnectButton_Click(object sender, EventArgs e)
        {
            if (_system.Probe.IsConnected)
            {
                AppendLog(L("[Probe] 이미 연결되어 있습니다", "[Probe] Already connected"));
                return;
            }

            _probeConnectButton.Enabled = false;
            _probeConnLabel.Text = "연결 중...";
            _probeConnLabel.ForeColor = Color.DarkOrange;

            bool connected = await _system.Probe.ConnectAsync();

            UpdateProbeButtons();
            if (!connected)
            {
                _probeConnLabel.Text = "연결 실패";
                _probeConnLabel.ForeColor = Color.Red;
                return;
            }
            StartProbeReading();
        }

        private void ProbeDisconnectButton_Click(object sender, EventArgs e)
        {
            if (!_system.Probe.Disconnect())
            {
                return;
            }
            _probeReading = false;
            _probeReadButton.Text = "읽기 시작";
            // 끊긴 뒤 마지막 값이 그대로 남아 살아있는 값처럼 보이지 않게 비운다.
            _probeGrid.Rows.Clear();
            ShowProbeAngles(null);
            _probeConnLabel.Text = "연결 안됨";
            _probeConnLabel.ForeColor = Color.Red;
            UpdateProbeButtons();
        }

        /// <summary>
        /// [연결]/[해제]만 연결 상태에 따라 막는다. 읽기/스캔/영점 등 동작 버튼은 스테이지/헥사포드처럼 항상 눌리고,
        /// 연결 전에 누르면 팝업으로 알린다 (RequireProbeConnected).
        /// </summary>
        private void UpdateProbeButtons()
        {
            bool connected = _system.Probe.IsConnected;
            _probeConnectButton.Enabled = !connected;
            _probeDisconnectButton.Enabled = connected;
        }

        private void ProbeReadButton_Click(object sender, EventArgs e)
        {
            if (_probeReading)
            {
                StopProbeReading("읽기 중지");
                AppendLog(L("[Probe] 읽기 중지", "[Probe] Reading stopped"));
                return;
            }
            if (!RequireProbeConnected())
            {
                return;
            }
            StartProbeReading();
            AppendLog(L("[Probe] 읽기 시작", "[Probe] Reading started"));
        }

        private void StartProbeReading()
        {
            _probeReading = true;
            _probeReadButton.Text = "읽기 중지";
            _probeConnLabel.Text = "연결됨 - 읽는 중";
            _probeConnLabel.ForeColor = Color.Green;
        }

        private void StopProbeReading(string reason)
        {
            _probeReading = false;
            _probeReadButton.Text = "읽기 시작";
            _probeConnLabel.Text = "연결됨 - " + reason;
            _probeConnLabel.ForeColor = Color.DarkOrange;

            ShowProbeAngles(null);

            // 값이 더 이상 갱신되지 않음을 행마다 표시한다. 통신 오류가 난 행은 원인이 보이도록 오류 표시를 남긴다.
            foreach (DataGridViewRow row in _probeGrid.Rows)
            {
                string state = Convert.ToString(row.Cells[_colState.Index].Value);
                if (state.StartsWith("오류"))
                {
                    continue;
                }
                row.Cells[_colState.Index].Value = "읽기 중지";
                row.Cells[_colState.Index].Style.ForeColor = Color.Gray;
            }
        }

        private async void ProbeScanButton_Click(object sender, EventArgs e)
        {
            if (!RequireProbeConnected())
            {
                return;
            }
            _probeScanButton.Enabled = false;
            await _system.Probe.ScanAsync();
            _probeScanButton.Enabled = true;
            UpdateProbeListWhileStopped();
        }

        private async void ProbeNotifyButton_Click(object sender, EventArgs e)
        {
            if (!RequireProbeConnected())
            {
                return;
            }
            _probeNotifyButton.Enabled = false;
            await _system.Probe.NotifyAddModuleAsync();
            _probeNotifyButton.Enabled = true;
            UpdateProbeListWhileStopped();
        }

        private void ProbeZeroAllButton_Click(object sender, EventArgs e)
        {
            if (!RequireProbeConnected())
            {
                return;
            }
            _system.Probe.ZeroAll();
        }

        private void ProbeGrid_CellEndEdit(object sender, DataGridViewCellEventArgs e)
        {
            if (e.ColumnIndex != _colLabel.Index)
            {
                return;
            }
            string moduleId = Convert.ToString(_probeGrid.Rows[e.RowIndex].Cells[_colModuleId.Index].Value);
            string label = Convert.ToString(_probeGrid.Rows[e.RowIndex].Cells[_colLabel.Index].Value);
            if (!string.IsNullOrEmpty(moduleId))
            {
                _system.Probe.SetLabel(moduleId, label);
            }
        }

        private void ProbeGrid_CellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0)
            {
                return;
            }
            string moduleId = Convert.ToString(_probeGrid.Rows[e.RowIndex].Cells[_colModuleId.Index].Value);
            if (string.IsNullOrEmpty(moduleId))
            {
                return;
            }

            if (e.ColumnIndex == _colZero.Index && RequireProbeConnected())
            {
                _system.Probe.Zero(moduleId);
            }
        }

        private async void ProbeTimer_Tick(object sender, EventArgs e)
        {
            await RefreshProbeGridAsync();
        }

        /// <summary>장비 상태/로그 조회 (100 ms). DLL 은 이벤트 대신 조회 방식으로만 상태를 알려 준다.</summary>
        private void StatusTimer_Tick(object sender, EventArgs e)
        {
            UpdateConnectionLabel(_system.Stage.IsConnected, ref _stageConnected, _stageConnLabel);
            UpdateConnectionLabel(_system.Hexapod.IsConnected, ref _hexapodConnected, _hexapodConnLabel);
            UpdateConnectionLabel(_system.Vision.IsConnected, ref _visionConnected, _visionConnLabel);
            UpdateAxisStatuses(_system.GetAxisStatuses());
            UpdateSystemInitBanner();
            UpdateMeasureBanner();
            foreach (LogEntry entry in _system.GetLogs())
            {
                AppendLog(entry.ToString(), entry.Time);
            }
        }

        #endregion

        #region 상태 갱신

        private static void UpdateConnectionLabel(bool connected, ref bool lastConnected, Label label)
        {
            if (connected == lastConnected)
            {
                return;
            }
            lastConnected = connected;
            label.Text = connected ? "연결됨" : "연결 안됨";
            label.ForeColor = connected ? Color.Green : Color.Red;
        }

        private void UpdateAxisStatuses(AxisStatus[] statuses)
        {
            foreach (var status in statuses)
            {
                if (_posLabels.TryGetValue(status.Axis, out var posLabel))
                {
                    string unit = MotorizedStage.Axes.Contains(status.Axis) ? "µm" : "arcmin";
                    posLabel.Text = $"{status.Position:0.000} {unit}";
                }
                if (_statusLabels.TryGetValue(status.Axis, out var statusLabel))
                {
                    if (status.Alarm != 0)
                    {
                        statusLabel.Text = "ALARM";
                        statusLabel.ForeColor = Color.Red;
                    }
                    else if (status.IsPosLimit && status.IsNegLimit)
                    {
                        // 양쪽이 동시에 걸리는 건 보통 센서 배선/전원 이상이다.
                        statusLabel.Text = "±LIMIT";
                        statusLabel.ForeColor = Color.OrangeRed;
                    }
                    else if (status.IsPosLimit)
                    {
                        statusLabel.Text = "+LIMIT";
                        statusLabel.ForeColor = Color.OrangeRed;
                    }
                    else if (status.IsNegLimit)
                    {
                        statusLabel.Text = "-LIMIT";
                        statusLabel.ForeColor = Color.OrangeRed;
                    }
                    else if (status.IsMoving)
                    {
                        statusLabel.Text = "MOVING";
                        statusLabel.ForeColor = Color.DodgerBlue;
                    }
                    else
                    {
                        statusLabel.Text = "IDLE";
                        statusLabel.ForeColor = Color.Gray;
                    }
                }
            }
        }

        private async Task RefreshProbeGridAsync()
        {
            // 이전 주기 읽기가 아직 안 끝났으면(끊긴 모듈이 Receive Timeout 대기 중 등) 겹쳐서 읽지 않는다.
            if (!_system.Probe.IsConnected || !_probeReading || _probeReadInFlight)
            {
                return;
            }

            // 읽기는 백그라운드에서 - 끊긴 모듈 읽기가 타임아웃까지 블록돼도 화면이 멈추지 않게 한다.
            ProbeReadResult result;
            _probeReadInFlight = true;
            try
            {
                result = await Task.Run(() => _system.Probe.ReadAll());
            }
            finally
            {
                _probeReadInFlight = false;
            }

            // 스캔 등 다른 작업 중이면 이번 주기는 건너뛴다. 읽는 동안 [읽기 중지]/[해제]/창 닫기가 된 경우 결과를 버린다.
            if (result.Status == ProbeReadStatus.Busy || !_probeReading || IsDisposed)
            {
                return;
            }

            List<ProbeChannel> channels = result.Channels;
            RemoveStaleProbeRows(channels);
            foreach (var ch in channels)
            {
                DataGridViewRow row = SyncProbeRow(ch);
                // 보정값은 7개 프로브(라벨 X, Y, TZ1, TZ2, TX, TY1, TY2)가 모두 정상이어야 나온다.
                row.Cells[_colReading.Index].Value = ch.CorrectedReading?.ToString("0.000") ?? "-";
                DataGridViewCell state = row.Cells[_colState.Index];
                if (ch.IsError)
                {
                    state.Value = "오류: " + ch.ErrorMessage;
                    state.Style.ForeColor = Color.Red;
                }
                else if (ch.CorrectedReading == null)
                {
                    state.Value = "보정 불가 (7개 프로브 필요)";
                    state.Style.ForeColor = Color.DarkOrange;
                }
                else
                {
                    state.Value = "정상";
                    state.Style.ForeColor = Color.Black;
                }
            }

            ShowProbeAngles(result.Angles);

            // 통신 오류면 반복 읽기를 멈춘다 (DLL 은 읽기 상태를 기억하지 않으므로 반복을 멈추는 것은 호출하는 쪽의 몫).
            if (result.Status == ProbeReadStatus.CommError)
            {
                StopProbeReading("통신 오류로 읽기 중지");
                foreach (var ch in channels.Where(ch => ch.IsError))
                {
                    AppendLog(L($"[Probe] {ch.Label} 통신 오류: {ch.ErrorMessage}", $"[Probe] {ch.Label} communication error: {ch.ErrorMessage}"));
                }
                AppendLog(L("[Probe] 읽기를 중지했습니다. 케이블 연결을 확인한 뒤 [읽기 시작]을 누르세요.", "[Probe] Reading stopped. Check the cable, then press [읽기 시작] (Start reading)."));
            }
        }

        /// <summary>프로브 환산 각도(arcmin)를 표시한다. null (읽기 중지, 7개 프로브 중 누락/오류)이면 "-".</summary>
        private void ShowProbeAngles(ProbeAngles angles)
        {
            _angleTxValue.Text = angles?.TX.ToString("0.000") ?? "-";
            _angleTyValue.Text = angles?.TY.ToString("0.000") ?? "-";
            _angleTzValue.Text = angles?.TZ.ToString("0.000") ?? "-";
            _angleP45Value.Text = angles?.P45.ToString("0.000") ?? "-";
            _anglePtxValue.Text = angles?.PTX.ToString("0.000") ?? "-";
        }

        /// <summary>
        /// 읽기 중지 상태에서 스캔/새 모듈 추가 결과(모듈 목록)만 그리드에 반영한다. 값은 읽지 않는다.
        /// (읽는 중이면 다음 주기 읽기에서 자동으로 반영되므로 아무것도 하지 않는다.)
        /// </summary>
        private void UpdateProbeListWhileStopped()
        {
            if (_probeReading || !_system.Probe.IsConnected)
            {
                return;
            }
            ProbeReadResult result = _system.Probe.GetModuleList();
            if (result.Status == ProbeReadStatus.Busy)
            {
                return;
            }

            RemoveStaleProbeRows(result.Channels);
            foreach (var ch in result.Channels)
            {
                DataGridViewRow row = SyncProbeRow(ch);
                // 새로 추가된 행만 채운다. 기존 행은 마지막으로 읽은 값/상태를 그대로 둔다.
                if (row.Cells[_colReading.Index].Value == null)
                {
                    row.Cells[_colReading.Index].Value = "-";
                    row.Cells[_colState.Index].Value = "읽기 중지";
                    row.Cells[_colState.Index].Style.ForeColor = Color.Gray;
                }
            }
        }

        /// <summary>더 이상 모듈 목록에 없는 행은 지운다.</summary>
        private void RemoveStaleProbeRows(List<ProbeChannel> channels)
        {
            var liveIds = new HashSet<string>(channels.Select(ch => ch.ModuleId));
            for (int i = _probeGrid.Rows.Count - 1; i >= 0; i--)
            {
                if (!liveIds.Contains(Convert.ToString(_probeGrid.Rows[i].Cells[_colModuleId.Index].Value)))
                {
                    _probeGrid.Rows.RemoveAt(i);
                }
            }
        }

        /// <summary>모듈에 해당하는 행을 찾거나 새로 만들고, 라벨을 갱신한다.</summary>
        private DataGridViewRow SyncProbeRow(ProbeChannel ch)
        {
            DataGridViewRow row = _probeGrid.Rows
                .Cast<DataGridViewRow>()
                .FirstOrDefault(r => Convert.ToString(r.Cells[_colModuleId.Index].Value) == ch.ModuleId);

            if (row == null)
            {
                int idx = _probeGrid.Rows.Add();
                row = _probeGrid.Rows[idx];
                row.Cells[_colModuleId.Index].Value = ch.ModuleId;
            }

            // 사용자가 지금 편집 중인 셀은 덮어쓰지 않는다.
            if (!_probeGrid.IsCurrentCellInEditMode || _probeGrid.CurrentCell?.OwningRow != row)
            {
                row.Cells[_colLabel.Index].Value = ch.Label;
            }
            return row;
        }

        /// <summary>
        /// 샘플이 남기는 로그 문구도 DLL 메시지와 같은 언어(Messages.Language)로 쓴다.
        /// 화면 문구(버튼, 라벨, 확인 창)는 한글 UI 그대로 둔다.
        /// </summary>
        internal static string L(string korean, string english)
        {
            return Messages.Language == Language.English ? english : korean;
        }

        private void AppendLog(string message)
        {
            AppendLog(message, DateTime.Now);
        }

        private void AppendLog(string message, DateTime time)
        {
            // 비동기 작업이 창을 닫은 뒤에 끝나 로그를 남기려 할 수 있다.
            if (IsDisposed)
            {
                return;
            }
            _logBox.AppendText($"[{time:HH:mm:ss}] {message}\r\n");
        }

        #endregion
    }
}
