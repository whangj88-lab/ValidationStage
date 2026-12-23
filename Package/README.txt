ValidationStage.Devices SDK  v{VERSION}
==========================================

Validation Stage 장비(Motorized Stage + Hexapod + Solartron 프로브)를 제어하는 .NET DLL 과 사용 예제입니다.

- X, Y, Z   : MMT Motorized Stage (MMDC-ST466, Ethernet)
- TX, TY, TZ: PI Hexapod (C-887 + H-811.I2, TCP/IP)
- 프로브     : Solartron Orbit3 + DP10/DP20 모듈


1. 폴더 구성
------------
Bin\                         프로그램에 넣을 파일 (5개 모두 필요)
  ValidationStage.Devices.dll    장비 제어 DLL
  ValidationStage.Devices.xml    API 설명 (DLL 과 같은 폴더에 두면 Visual Studio 툴팁/IntelliSense 에 표시됨)
  PI_GCS2_DLL_x64.dll            PI Hexapod 드라이버 (64비트 네이티브 DLL)
  OrbitLibrary.dll               Solartron Orbit3 라이브러리
  InTheHand.Net.Personal.dll     OrbitLibrary 가 사용하는 라이브러리
Sample\                      사용 예제 프로그램 소스 (WinForms)
  ValidationStage.sln            Visual Studio 로 열어 바로 빌드/실행할 수 있습니다


2. 사용 조건
------------
- 압축 풀기 전에 zip 파일 오른쪽 클릭 > 속성 > "차단 해제" 체크 > 확인
  (메일/인터넷으로 받은 zip 을 그대로 풀면 Windows 가 파일마다 차단 표시를 붙여,
   예제 빌드 시 F_Main.resx 오류(MSB3821)가 납니다)
- .NET Framework 4.8
- 프로그램 플랫폼은 반드시 x64 (PI_GCS2_DLL_x64.dll 이 64비트 전용입니다)
- Motorized Stage: PC 랜 카드를 192.168.0.x 대역으로 설정 (컨트롤러 기본 주소 192.168.0.123:5001)
- Hexapod: 컨트롤러와 같은 네트워크 대역 (주소를 모르면 Hexapod.ScanControllersAsync 로 검색)


3. 프로젝트에 추가하는 방법
---------------------------
1) Bin 폴더의 파일 5개를 프로그램 폴더(예: 솔루션 아래 Lib\)에 복사합니다.
2) 프로젝트 > 참조 추가 > 찾아보기 로 ValidationStage.Devices.dll 을 추가합니다.
   (OrbitLibrary.dll, InTheHand.Net.Personal.dll 은 빌드 시 자동으로 출력 폴더에 복사됩니다)
3) PI_GCS2_DLL_x64.dll 은 참조할 수 없는 네이티브 DLL 이므로 출력 폴더(exe 옆)에 직접 복사되게 합니다.
   예) 프로젝트에 파일을 추가하고 속성에서 "출력 디렉터리로 복사 = 새 버전이면 복사"
4) 프로젝트 속성 > 빌드 > 플랫폼 대상 = x64


4. 기본 사용법
--------------
using ValidationStage.Devices;

var system = new ValidationSystem();

// 연결 - 성공한 주소는 C:\ValidationStage\DoNotTouch 의 StageHost.txt / HexapodHost.txt 에 저장되어 다음에 system.StageHost 등으로 읽힘
if (!await system.ConnectStageAsync("192.168.0.123"))
    Console.WriteLine(system.LastError);          // 실패 원인 (DeviceError: Code + Message)
system.ConnectHexapod(system.HexapodHost);

// 연결 직후에는 반드시 저속으로 - 컨트롤러에 남아 있던 속도로 움직이지 않게 (DLL 이 자동으로 하지 않음)
system.SetSpeedLevel(SpeedLevel.Low);

// 이동 (X,Y,Z = µm / TX,TY,TZ = arcmin, 컨트롤러 좌표 기준 절대 위치)
await system.MoveAbsAsync(Axis.X, 1000);
await system.MoveAbsAsync(Axis.TX, 5);

// 조그 - 버튼 누름에 JogRun, 뗌에 JogStop
system.JogRun(Axis.Y, true);
system.JogStop(Axis.Y);

// 상태/로그는 이벤트가 없고 조회(폴링) 방식 - 예제는 100 ms 타이머에서 호출
AxisStatus[] statuses = system.GetAxisStatuses();   // 위치, 이동 중, 리밋, 알람
List<LogEntry> logs = system.GetLogs();             // 꺼낸 로그는 지워짐

// 프로브
await system.Probe.ConnectAsync();
await system.Probe.ScanAsync();                      // 모듈 검색 (약 12초)
ProbeReadResult result = system.Probe.ReadAll();     // 값 단위 µm
if (result.Angles != null)                           // 프로브로 환산한 각도 (arcmin): TX, TY, TZ, P45, PTX
    Console.WriteLine($"TX={result.Angles.TX:0.000}, P45={result.Angles.P45:0.000}");

system.DisconnectAll();


5. 사용 원칙
------------
- 모든 함수는 예외를 던지지 않습니다. 실패하면 false 또는 null 을 돌려주고, 원인은 각 장비의 LastError 에 남습니다.
  (ValidationSystem 을 통해 호출한 경우 system.LastError 에도 남습니다)
- 상태(GetAxisStatuses), 로그(GetLogs), 연결 상태(IsConnected) 는 주기적으로 조회해서 씁니다.
  GetLogs 는 ValidationSystem 것과 장비별(Stage/Hexapod/Probe) 것 중 한쪽만 쓰십시오 (서로 로그를 나눠 가져갑니다).
- 프로브 연속 읽기는 호출하는 쪽에서 반복합니다. ReadAll 결과가 CommError 이거나 채널 중 IsError 가 있으면
  반복을 멈추고, 프로브를 다시 연결(꽂기)한 뒤 다시 시작하십시오 (예제의 [읽기 시작/중지] 참고).
  ReadAll 이 Busy 를 돌려주면 다른 작업이 버스를 쓰는 중이므로 그 주기만 건너뜁니다.
- Hexapod 컨트롤러 전원을 켠 뒤에는 레퍼런스(Hexapod.ReferenceAsync)를 먼저 해야 움직입니다.
  (안 하면 LastError.Code = 5 "unreferenced")
- Hexapod 를 연결(ConnectHexapod)하면 TILTEDCS 좌표계가 자동으로 활성화됩니다 (플랫폼은 움직이지 않음).
- Hexapod TX, TY, TZ 에는 DLL 소프트웨어 리밋이 있습니다 (단위 arcmin, 좌표계별, 저장한 적 없는 좌표계는 사용 + ±300 arcmin).
  이동(MoveAsync/MoveAbsAsync)은 목표가 활성 좌표계의 리밋을 벗어나면 명령 전체를 보내지 않고 false 를 돌려주며,
  조그(JogRun)는 리밋에서 멈춥니다. 읽기 Hexapod.GetSoftLimit("TILTEDCS"), 설정+저장(HexapodHost.txt)
  system.SetHexapodSoftLimit("TILTEDCS", new HexapodSoftLimit { Min = new[] { -100.0, -100, -100 }, Max = new[] { 100.0, 100, 100 } }).
  레퍼런스(ReferenceAsync)와 이 DLL 을 거치지 않는 이동(다른 프로그램)은 검사하지 않습니다.
- Hexapod 회전 중심(피벗)은 Hexapod.SetPivot(x, y, z) 로 설정하고 Hexapod.GetPivot() 으로 읽습니다 (mm, TILTEDCS 축 기준, 플랫폼은 움직이지 않음).
  레퍼런스 완료, 정지, TX = TY = TZ = 0, TILTEDCS 활성일 때만 되며 아니면 false 입니다. 다시 바꿀 때까지 컨트롤러에 남습니다.
  바꾼 뒤에는 전체 시스템 초기화를 다시 하십시오.
- Motorized Stage 는 컨트롤러 전원을 켜면 위치가 0 부터 시작하므로 기계 원점 찾기를 먼저 하십시오.
  찾는 방향은 반드시 GetStageHomeDirection(axis) 으로 읽은 값을 넘기십시오.
  (생략하면 모두 (-) 방향으로 움직입니다. 방향이 다르면 프로브나 하드웨어가 손상될 수 있습니다)
    HomeDirection x = system.GetStageHomeDirection(Axis.X);
    HomeDirection y = system.GetStageHomeDirection(Axis.Y);
    HomeDirection z = system.GetStageHomeDirection(Axis.Z);
    await system.HomeStageAsync(x, y, z);              // X, Y, Z 모두
    await system.HomeStageAxisAsync(Axis.Z, z);        // 한 축만
- 스테이지 모터 방향이 설정과 다르면 HomeStageAsync / HomeStageAxisAsync / HomeAndZeroProbesAsync 는 움직이지 않고
  false 를 돌려줍니다 (조그/이동은 막지 않으므로 이 상태에서는 호출하지 마십시오).
  다른 축은 system.GetStageMotorDirectionMismatches() 로 확인합니다 (예제의 [모터 방향] 창 참고).
- 모터 방향, 원점 찾는 방향, C:\ValidationStage\DoNotTouch 폴더의 파일은 임의로 바꾸거나 지우지 마십시오.
  축이 반대 방향으로 움직이거나 리밋을 지나쳐 프로브나 하드웨어가 손상될 수 있습니다
  (StageHost.txt 가 없으면 찾는 방향은 모두 (-) 로 읽히고, 모터 방향은 검사하지 않습니다).
- 전체 시스템 초기화 (측정 전 프로브 영점): system.HomeAndZeroProbesAsync(x, y, z) - 찾는 방향은 위와 같이 읽은 값
  = 헥사포드 TX, TY, TZ -> 0 (활성 좌표계) -> 스테이지 기계 원점 찾기 -> 저장된 측정 원점으로 이동 -> 그 위치를 스테이지 0 으로
  -> 프로브 전체 영점. 끝나면 스테이지 0 / 헥사포드 0 위치에서 프로브가 0 입니다.
  시작 전에 세 장비 연결, 스테이지 모터 방향, 헥사포드 레퍼런스를 확인하고, 아니면 아무것도 움직이지 않습니다.
  측정 원점(스테이지 X, Y, Z 만 - 헥사포드는 항상 TX, TY, TZ = 0)은 처음 한 번 정합니다:
  기계 원점 찾기(HomeStageAsync) -> 조그로 측정 위치에 맞춤 -> system.SaveStageMeasureOriginFromCurrent()
  (기계 원점 기준 좌표를 StageHost.txt 에 저장).
  실행 중 상태: system.IsSystemInitRunning, system.CurrentSystemInitStep (SystemInitStep 1~4 단계).
  실행 중 system.EmergencyStopAllAsync() 또는 StopAllAsync() 를 부르면 그 자리에서 중단하고 다음 단계로 넘어가지 않습니다
  (false 반환, system.SystemInitAborted = true). 실행 중에는 다른 이동 명령을 보내지 마십시오 (샘플은 비상 정지 외 화면을 막음).
- 이동/원점 찾기(MoveAsync, MoveAbsAsync, HomeStageAsync 등)는 기다리는 사이 그 축에 정지/비상 정지 명령이 들어오면
  멈춘 뒤 false 를 돌려줍니다 (LastError = "정지 명령으로 중단"). 원점 찾기가 중단되면 그 축은 다시 원점 찾기를 해야 합니다.
- 프로브 측정값은 ReadAll 결과의 ProbeChannel.CorrectedReading (µm, 영점 + 기울기 보정 적용) 입니다.
  라벨이 X, Y, TZ1, TZ2, TX, TY1, TY2 인 모듈 7개가 모두 있어야 하며, 하나라도 없거나 중복/오류면 모두 null 입니다.
  보정 전 값과 모듈 하나만 읽는 기능은 제공하지 않습니다.
  측정값의 부호는 뒤집지 않습니다 (모두 +). 반대 방향이 필요하면 부호를 반전 시켜 사용하시면 됩니다.
- 프로브로 환산한 각도는 ReadAll 결과의 Angles (TX, TY, TZ, P45, PTX, 단위 arcmin) 입니다.
  P45 = (-TY + TZ) / √2, PTX = (TY + TZ) / √2 (45° 프리즘 좌표계의 TZ, TX).
  CorrectedReading 과 같은 조건(모듈 7개 모두 정상)이 아니면 null 입니다. 부호는 계산에 이미 반영되어 있습니다.
- 비전(CSH 비전 프로그램, TCP): await system.ConnectVisionAsync("192.168.0.10:5000") (성공하면 VisionHost.txt 에 저장)
  VisionResult v = await system.Vision.MeasureAsync(n) = "R_C@n" 전송 후 n 프레임의 X, Y, Z (µm), TX, TY, TZ, PrismTX/TY/TZ (arcmin).
  값이 Vision.MarkNotFoundValue (99999, 마크 검출 실패) / Vision.MissingFrameValue (88888, 트리거 미수신) 이면 오류입니다
  (v.ErrorValueAt(i) 로 확인). 실패/시간 초과면 null 이고 연결이 끊어집니다 (다시 연결하십시오).
- Pivot 찾기 / Scan (전체 시스템 초기화 + 네 장비(스테이지, 헥사포드, 프로브, 비전) 연결 후):
    await system.FindPivotAsync(PivotTarget.All);           // TX, TY, TZ, P45, PTX 중 하나 또는 All
    await system.ScanAsync(ScanAxis.TX, probeReset: false);  // X, Y, Z, TX, TY, TZ, P45, PTX
  행정/간격은 고정 (X ±1550, Y ±1700, Z ±1400 µm / 50 µm, TX ±150, TY ±170, TZ ±180, P45/PTX ±180 arcmin / 10 arcmin),
  위치마다 비전 100 프레임 + 프로브 1회. 결과 csv: C:\ValidationStage\Result\Scan (ValidationSystem.ResultDirectory)
  SD_<축>_Scan_<시각>.csv, TX 는 SD_TY_Prsm_..., P45 는 SD_TZ_Prsm_..., PTX 는 SD_TX_Prsm_... 도 저장합니다.
  피벗은 차례대로 찾아야 합니다 (TY 는 TX, TZ 는 TX·TY, P45 는 TY, PTX 는 TZ 피벗이 저장되어 있어야 함).
  회전축(TX~PTX) Scan 은 그 피벗이 저장되어 있어야 합니다. probeReset = true 면 Fid Org / 피벗을 다시 찾습니다 (TX, TY 피벗 필요).
  저장된 값: system.GetSavedPivot(PivotTarget.TX), system.GetSavedFidOrg() (µm, 없으면 null).
  실행 중 상태: system.IsMeasureRunning, system.CurrentMeasureProgress (Step, Target, Current/Total).
  끝난 뒤 결과: system.LastMeasureResult (Success, Aborted, Message, Files). 속도는 실행 중 중속, 끝나면 저속입니다.
  실행 중 EmergencyStopAllAsync / StopAllAsync / StopAxisAsync 를 부르면 그 자리에서 중단합니다 (축은 멈춘 위치).
  실행 중에는 다른 이동 명령을 보내지 마십시오. 헥사포드 TILTEDCS 좌표계는 끝나면 시작 전 값으로 되돌립니다
  (중단으로 되돌리지 못하면 다음 Pivot 찾기/Scan 시작 때 되돌립니다).


6. 예제 프로그램
----------------
Sample\ValidationStage.sln 을 Visual Studio 2019 이상에서 열고 x64 로 빌드합니다.
(Visual Studio 설치 시 ".NET 데스크톱 개발" 워크로드와 .NET Framework 4.8 대상 팩이 필요합니다)
F_Main.cs 가 위 사용법을 모두 보여 줍니다 (연결, 저속 설정, 조그/이동/정지, 원점, 상태 표시, 프로브 읽기, 비전 보정, Pivot 찾기/Scan).
예제가 쓰는 설정 파일(StageHost.txt, HexapodHost.txt, ProbeLabels.txt, VisionHost.txt, PivotXYZ.txt, PrismPivot.txt,
MeasureCondition.txt)은 C:\ValidationStage\DoNotTouch
(ValidationSystem.SettingsDirectory) 에 자동으로 만들어집니다. 이 폴더의 파일은 임의로 수정하지 마십시오.
