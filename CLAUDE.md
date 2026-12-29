# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

`ValidationStage` (renamed from `MotionProbeStation` on 2026-10-01; the outer folder was renamed from `MotionProbe_Station` too) is a from-scratch sibling project to `18.CSH030EX_4Line_Calibration` (referred to below as
"A"; this project is "B"). A is a full 4-line camera-module calibration station (vision + motion + driver-IC +
probes). B strips that down to **motion + probe only** — no vision, no recipe/spec/Pass-Fail logic. It exists to
jog a 6-axis stack and read contact-probe values while a new fixture/process is being worked out.

Requirements as given by the user (2026-09-28/29), verbatim intent preserved:
1. Motion only (Motorized Stage + Hexapod), built by referencing A's motion code.
2. Same probe-measurement concept as A, but the probe hardware changed to **Solartron DP10/DP20**, so that layer
   needed to be rewritten (A's probe code doesn't apply).
3. No vision — motion-control only.
4. UI should be as easy to understand as possible for an operator.
5. Control concept: **X, Y, Z are driven by the Motorized Stage; TX, TY, TZ are driven by the Hexapod** — the same
   split A's `F_Motion_SK_PI` uses (`_skAxes = {X,Y,Z}`, `_piAxes = {TX,TY,TZ}`). The hexapod's own X/Y/Z are never
   subscribed and stay at 0 (in A only the temporary `ScanAxisHexapodonly` moves them, and it returns them to 0).
   User asked (2026-09-29) not to display hexapod X/Y/Z in B.

Scope decisions made in conversation (not to be silently re-litigated in a future session):
- UI = manual jog + live probe readout only. No automated measurement sequence, no recipe, no Pass/Fail. (User
  explicitly chose this over "A와 유사한 자동 측정 시퀀스" and "수동+자동 병행".)
- Solution lives in its own folder/repo, not as a project added to A's `.sln`.
- Probe channel count/layout is **not** hardcoded (unlike A's fixed 7-port `GageCounter`) — see below.
- **Device control lives in a DLL, `ValidationStage.Devices.dll` (2026-10-06)**, to be handed to an outside company
  (업체) who calls the API from their own program; the `ValidationStage` exe is the **sample UI given as source**.
  Decided with the user: C#; one DLL for all three devices (minimal deployment); **current hardware only — no
  interfaces/abstractions for other stages/probes**; **A is out of scope** (A won't use this DLL — so no A
  compatibility constraints: namespace/class names/behaviour were changed freely); **polling only, no events**
  (status `GetAxisStatuses()`, logs `GetLogs()`, connection `IsConnected`); failures return false/null + per-device
  `LastError` (`DeviceError`: PI GCS code, e.g. 5 = unreferenced, + message); messages Korean/English via
  `Messages.Language` (in-code string pairs `T(ko, en)`, no .resx/satellite DLLs); XML docs in Korean; no
  obfuscation; settings txt files still auto-saved (in `C:\ValidationStage\DoNotTouch` since 2026-11-20). "Low speed after connect" is the caller's job
  (sample does it), not the DLL's. Probe: **the DLL keeps no read state** — `ReadAll` returns
  `ProbeReadResult` (`Ok/NotConnected/Busy/CommError`) and stopping the read loop on `CommError` is the
  caller's job (user chose this over a DLL-internal read loop; the sample shows it).

## Build

The user works on two PCs with different VS editions, so the MSBuild path differs — Community on one,
`C:/Program Files/Microsoft Visual Studio/18/Professional/MSBuild/Current/Bin/amd64/MSBuild.exe` on the other. Use
whichever exists (or find it with `vswhere -find MSBuild\**\Bin\amd64\MSBuild.exe`).

```bash
MSBUILD="C:/Program Files/Microsoft Visual Studio/18/Community/MSBuild/Current/Bin/amd64/MSBuild.exe"
"$MSBUILD" ValidationStage.sln -t:Build -p:Configuration=Debug -p:Platform=x64 -v:minimal -m
```

Two projects: `ValidationStage.Devices` (class library → `ValidationStage.Devices/bin/x64/Debug/`, which holds the
full **deliverable set**: `ValidationStage.Devices.dll` + `.xml` docs + `PI_GCS2_DLL_x64.dll` + `OrbitLibrary.dll` +
`InTheHand.Net.Personal.dll`) and `ValidationStage` (sample WinForms exe, `ProjectReference` to the DLL →
`ValidationStage/bin/x64/Debug/ValidationStage.exe`). net48, x64-only (`PI_GCS2_DLL_x64.dll` is a 64-bit native DLL,
so the caller's program must be x64 too). Both projects have a `CopyDlls` post-build target copying
`PIDll/PI_GCS2_DLL_x64.dll` into their output dir (a native DLL isn't carried by the project reference).

No tests, no CI, no lint — same as A.

### Vendor package (`Package/`, added 2026-10-08)

Double-click `Package\Build-Package.bat` (ASCII-only, CRLF; pauses, opens `dist\` on success) or run
`powershell -ExecutionPolicy Bypass -File Package\Build-Package.ps1` → Release x64 rebuild →
`dist\ValidationStage_SDK_v<w.x.y.z>\` (`Bin\` = the 5 deliverable files, `Sample\` = sample exe **source** + a generated
sample-only `ValidationStage.sln`, `README.txt` from `Package\README.txt` with `{VERSION}`) → copies it to %TEMP% and
builds the sample there alone (same conditions as the vendor: no DLL source) → zip. `dist/` is git-ignored. Version =
`ValidationStage.Devices` `AssemblyVersion` (all 4 parts, e.g. `v1.0.0.0`) — bump it before each release. The DLL ships as binary only. Shipping the PI/Solartron DLLs to the vendor is
OK (user confirmed 2026-10-08). No `.pdb` in the package (user decision).
- The sample csproj builds both ways: if `..\ValidationStage.Devices\*.csproj` exists → `ProjectReference` + PI DLL from
  `..\PIDll\`; otherwise → file reference `..\..\Bin\ValidationStage.Devices.dll` + PI DLL from `Bin\` (Orbit DLLs come
  along as dependencies). Paths use `$(MSBuildProjectDirectory)`, not `$(SolutionDir)`.
- The script drops `bin/obj/Motion/*.user` and the `Remote|x64` config (internal share path) from the packaged sample.
- **Tilt measurement is not in the vendor sample (2026-11-24, user decision):** all its UI code is in `F_Main.ProbeTilt.cs` (button created in code, hooks via
  `OnLoad`/`OnFormClosing`/`ProcessCmdKey` overrides and event subscriptions) + `F_ProbeTiltResult*`. The script skips `*ProbeTilt*` files and their csproj
  entries and throws if `ProbeTilt`/`기울기 보정 측정`/`Keys.F12` is left in the sample - so never mention it in other sample files. The DLL still has the API.
- When the API changes, update `Package\README.txt` (quick-start code, usage rules) too.

### Orbit SDK DLLs live in the repo (`OrbitDll/`)

`OrbitLibrary.dll` (the Solartron Orbit3 .NET SDK) is kept in the repo, like `PIDll/` (changed 2026-10-06 so the
probe DLLs ship with the program the same way the PI DLL does; it used to be referenced by absolute path from the
installed Orbit3 Support Pack). `OrbitDll/` holds `OrbitLibrary.dll` 1.4.9.1, its dependency
`InTheHand.Net.Personal.dll`, and `OrbitLibrary.xml` (IntelliSense), copied from
`C:\Program Files (x86)\Solartron Metrology\Orbit3 Support Pack for Windows\Drivers\Library\`.
`ValidationStage.Devices.csproj` references it with `HintPath ..\OrbitDll\OrbitLibrary.dll`; Copy Local puts both DLLs in the output dir (no extra copy target
needed, unlike the native PI DLL). Neither is in the GAC on this PC. Building no longer needs the Support Pack, but a
PC with a USB Orbit controller (USBIM) still needs its FTDI driver (from the Support Pack). The DLL is AnyCPU/MSIL (confirmed via
`[System.Reflection.AssemblyName]::GetAssemblyName(...).ProcessorArchitecture` = `MSIL`, not `X86`), so it loads
fine in this project's x64 process — no bitness conflict with `PI_GCS2_DLL_x64.dll`.

## Architecture

### DLL layout: `ValidationStage.Devices/` (namespace `ValidationStage.Devices`, split out 2026-10-06)

| File / class | Was (before the DLL split) | Role |
|---|---|---|
| `ValidationSystem` | `Motion/MotionController.cs` + F_Main's probe field | Facade: owns `Stage`, `Hexapod`, `Probe`; axis routing (X/Y/Z→stage, TX/TY/TZ→hexapod), both-device speed/stop, home, settings txt files, merged `GetLogs()`/`GetAxisStatuses()`, own `LastError` (copied from the failing device) |
| `Hexapod` | `Motion/PI_Motion.cs` + MotionController's hexapod parts (continuous jog, FRF, coord systems, scan, 3D queries) | PI C-887/H-811, TX/TY/TZ only (`Connect(host)`, axes fixed) |
| `MotorizedStage` | `Motion/MMT_Motion.cs` | MMT X/Y/Z (`Connect(host)`, axes fixed); added `GetAxisStatuses`, `SetSpeedLevel` |
| `Probe` (+ `ProbeChannel`, `ProbeReadResult`) | `Probe/SolartronProbe.cs` | Orbit3; `Connected` → `IsConnected`; `Zero`/`ZeroAll` now return bool |
| `Common.cs` | `Motion/AxisStatus.cs` | `Axis` (dropped unused `ALL`), `AxisStatus`, `SpeedLevel`, `DeviceError`, `LogEntry`, `Messages`/`Language`, internal `LogBuffer`/`DeviceErrors`/`DeviceException` |
| `View3D/Hexapod3DForm` (+ internal `HexapodGeometry`, `HexapodScene`, `StlReader`) + `PIHexapodData/` | exe's `F_Hexapod3D` + `View3D/` (moved 2026-10-07) | Public 3D view window; H-811.I2 model data embedded as resources |
| `Vision` (+ `VisionResult`) | sample's `Vision/VisionClient.cs` (moved 2026-12-23, deleted from the sample) | CSH vision TCP client: `MeasureAsync(n)` = `R_C@n` → all n frames (X..TZ + PrismTX/TY/TZ) |
| `ValidationSystem.Measure.cs` + `MeasureMath` | new 2026-12-23 | Pivot 찾기 / Scan (see "Pivot finding / Scan" below) |
| `PI_GCS2.cs` | `Motion/PI_GCS2.cs` (git mv) | PI P/Invoke, now `internal`. File is **CP949-encoded** — edit with ASCII only (sed), never add Korean text |

Every device: public methods catch everything → `false`/`null`, record `LastError` and a log line (`DeviceErrors.Fail`).
Logs are a per-device `ConcurrentQueue` (cap 1000), drained by `GetLogs()` — use either `ValidationSystem.GetLogs()`
or the per-device ones, not both. `GetAxisStatuses()` returns clones (null when not connected). The 3D-view queries
(`GetModelName`, `GetRawPose`, `GetActiveUserCoordSystem`, `GetTransformToZero`) are polled and stay silent (no
log/LastError). Removed in the move (dead code in A's `PI_Motion`): `UpdateAlarms`, commented-out `UpdateLimits`,
the `stopCmd` parameter of `StopAsync`, and the events. `Hexapod.MoveAsync` no longer overwrites the caller's array.

### Linear stage: `MotorizedStage` (MMT MMDC-ST466, Ethernet) — replaced `SK_Motion` on 2026-09-30

The stage vendor changed. The X/Y/Z stage is now **MMT** (Micro Motion Technology): controller MMDC-ST466
(4-axis 2-phase stepper driver), stages X,Y = **AM1-0602-3DY**, Z = **AZ-0803-3DY**, controller axes 1,2,3 = X,Y,Z.
`SK_Motion.cs` (the old stage, A's class) is kept on disk in `ValidationStage/Motion/` but is in no .csproj (in case
the old stage comes back — it would need porting to the DLL's style).

- **Transport = Ethernet TCP** (`192.168.0.123:5001` default; host box accepts `ip` or `ip:port`, saved to
  `StageHost.txt`). The user wanted the controller's USB-B port (shows up as FTDI COM5), but it never answered
  anything — any baud/RTS/DTR/terminator/`&n` station — even with MMT's own sample GUI, while Ethernet worked. The
  rear LED blinks 2x = "HOST0, 통신선택 됨" per the manual; HOST0/HOST1 mapping and how to switch is undocumented —
  ask MMT (mmt@micromt.com) if serial/USB is ever needed. PC needs a 192.168.0.x address on the adapter wired to it.
- **Protocol** (manual `17.Calibration System/Doc/[단축 Stage조합] MMT 4axis driver controller manual_Kor
  (2023.07.04).pdf`; Korean text doesn't extract with pdftotext — render pages, e.g. `Windows.Data.Pdf`): request
  `"[axis]cmd[data]\r"`, reply `"*..."`. **Replies have no consistent terminator** (measured: only `#` ends in CR), so
  `ReadReply` ends a reply after a 10 ms quiet gap — except `ips`, whose reply arrives split (`*IN000000`, then
  `*#nPOS..*#nSTATUS..` >10 ms later; measured 2026-10-06: only ~10% of polls parsed, so stage position/status
  updated very slowly), so `Query(cmd, IpsReplyComplete)` reads until all 16 STATUS bits are in. ≥2 ms between reply and next request. Key commands: `ma0/ma1`
  relative/absolute, `d`/`g` move, `j+`/`j-`/`s` jog/stop, `@s` all-stop, `ips` (IN+POS+STATUS in one reply,
  e.g. `*IN000000*#1POS0*#1STATUS0001_0100_0000_0011_1101`, rightmost char = bit0: bit1 driver err, bit3 0=moving,
  bit9 overheat, bit12 CW limit, bit13 CCW limit), `st0` motor power on (**controller powers up with ST1 = off**, so
  `Connect` sends `st0`; `Disconnect` leaves motors energized). `V/A/AD` are **stored in controller flash**, so
  `SetSpeed` reads first and only writes when different. The sample's `PZ` isn't in the manual; `p0` sets position 0.
- **Units:** 51200 µstep/rev. X,Y lead 1 mm (catalog `MMT_카다로그(국문).pdf` p.45; model code "-3DY" = cross-roller,
  other motor, motor-only, standard lead — decoded with the vendor's model-code table the user supplied) →
  0.01953 µm/µstep. Z is a wedge stage: rise/rev = lead 1 mm × tan(slope). **AZ-0803 isn't in the catalog; slope
  taken as 20° like AZ-0808** (`ZSlopeDegree`) → 0.00711 µm/µstep — **verified with a DP probe by the user
  (2026-09-30)**. Because of the wedge, Z moves ~2.7× less per motor rev than X/Y. Z speed levels were
  first half X/Y's rev/s (~5.5× slower in mm/s); the user chose (2026-09-30) to give Z the **same rev/s as X/Y**, so
  Z is now ~2.7× slower in mm/s (0.18/0.73/1.8 mm/s) — intentional, don't "fix" it to equal mm/s.
- **Controller quirk (measured 2026-09-30): after a jog is stopped with `s`, the axis stays Busy** (`r` → `B`,
  STATUS bit3 = 0) with the position frozen; another `s` doesn't clear it, but a completed positioning move does.
  This made the UI show MOVING forever and reject the next jog. Fix: `JogStop` (and `StopEmergencyAsync`) run
  `ClearBusyAfterStop` in the background — wait until the position stops changing, then a zero-distance relative move
  (`ma0`, `d0`, `g`), verified on hardware to return Ready with no position change. `WaitForStopAsync` also treats
  "busy but position unchanged for 3 s" as stuck and clears it the same way.
- **Stage home = the controller's own coordinates** (user request 2026-09-30, replacing the file-saved `StageHome.txt`
  approach). Buttons: [기계 원점 찾기] → `HomeAsync` = `hm0` on X,Y,Z
  (toward the − limit by default; confirm dialog first; **per-axis direction** added 2026-10-27: `HomeDirection`
  Negative/Positive → `hm0`/`hm1` (manual p.28: HM0 = −Limit, HM1 = +Limit), `HomeStageAsync(x, y, z)`, UI combos
  "찾는 방향" X/Y/Z, saved in `StageHost.txt` (added 2026-11-11, user chose this over a separate file): `ValidationSystem.GetStageHomeDirection`/`SetStageHomeDirection` (save only, not applied to `HomeStageAsync` automatically), file is now `Host=...` + `HomeDirX/Y/Z=Negative|Positive` lines, the old one-line host format is still read; the sample writes on every combo change, default (−). On hardware, `hm1` alone still searched toward − (user,
  2026-10-27), so `HomeAsync` now also writes `HME` (stored in flash, write-if-different) to match: (−) = `hme1` (CW,
  the stored default; CW limit = −), (+) = `hme0` (CCW), and logs "HMEx, HMx" per axis — **hypothesis, being tested
  per axis by the user**. Per-axis homing: a [원점] column (9th) in the stage axis table → `HomeStageAxisAsync(axis,
  dir)`, direction from that axis's "찾는 방향" combo), [원점으로 이동] → absolute
  move to 0. ([현재 위치를 원점으로] = `p0` was **removed 2026-11-20** — see "Origin sequence" below; `SetZero` is now internal. [기계 원점 찾기] itself is unchanged.) Controller-stored homing speeds were 10 mm/s (HMV 512000), so `HomeAsync` first sets HMV to the 중속
  value (HMA/HMAD ×10, HMVF ÷10; write-if-different). Position counters restart at 0 on controller power-up, so run
  [기계 원점 찾기] after powering the controller on. Not yet run on the stage: homing direction (HME=1 stored) and
  whether the position reads 0 after homing (HMO=0) are unverified.
- **Per-axis busy check (2026-10-06, user request):** `CheckReady` rejects a command only if one of *its own* axes is
  moving, so e.g. Y can jog/move while X is moving. (Before, any moving axis blocked all stage commands.)
- Limit mapping verified on the stage (2026-09-30): **CCW limit (bit13) = +, CW limit (bit12) = −** (REV=1).
- **Motor direction (REV), added 2026-10-28 (user chose the controller's REV over a DLL sign flip):** manual 9.1.5 —
  `REV` per axis, 0 = CCW, 1 = CW (default), stored in flash. `MotorizedStage.GetMotorDirection(axis)` /
  `SetMotorDirection(axis, MotorDirection)` (write-if-different, refused while that axis moves). Sample: [모터 방향] in
  the stage connection row → `F_StageDirection` (own designer file; X/Y/Z current value + combo, [적용] with confirm).
  The user asked for all three axes in the UI for now and will prune it later.
- **Direction combos locked (2026-11-20, user: collision risk):** the REV combos in `F_StageDirection` and the main
  screen's "찾는 방향" X/Y/Z combos are `Enabled = false` in the designer files (display only). Home direction is
  changed by editing `HomeDirX/Y/Z=` in `C:\ValidationStage\DoNotTouch\StageHost.txt` (read at startup); REV is
  set through the same file, see next item.
- **Motor direction from the settings file (2026-11-23, user: a new station's controller comes with REV1, but this
  station is X=REV0, Y=Z=REV1):** optional `MotorDirX/Y/Z=Ccw|Cw` lines in `StageHost.txt` (hand-edited only, no setter in
  the API; axes without a line aren't checked; an invalid value is ignored with a log warning, and the line is dropped at
  the next save). `ValidationSystem.GetStageMotorDirection` (setting or null), `GetStageMotorDirectionMismatches()` (live REV read;
  empty = ok, null = not connected/unreadable). Never written automatically: `F_StageDirection` (takes `ValidationSystem`
  now) shows the file value in the disabled combos and [적용] writes REV+HLS. On mismatch (or unreadable REV)
  `HomeStageAsync`/`HomeStageAxisAsync`/`HomeAndZeroProbesAsync` refuse before anything moves; jog/move stay allowed, and
  direct `Stage.HomeAsync` isn't checked. Only REV blocks; an HLS mismatch is still just a warning. New-station procedure:
  copy `StageHost.txt` (incl. `MeasureOrigin` — similar enough, user), connect, [적용], check jog/limits at low speed, home.
  Verified against a fake TCP controller only, not on hardware. Older builds drop the `MotorDir` lines when they save.
- **REV follow-up (2026-10-28, user-reported on hardware):** (1) a REV write only takes effect after disconnect +
  reconnect; (2) REV does **not** swap the limit sensors (the axis drives past the limit). Fix: `SetMotorDirections(axes,
  dirs)` (single-axis `SetMotorDirection` wraps it) writes REV **and `HLS`** (manual 9.1.9: 0 = LR limits as wired,
  1 = LR limits swapped; stored) with HLS = 0 for REV1 (`LimitVerifiedDirection`, the config the limit mapping was
  verified with, HLS assumed at its default 0) and 1 for REV0, then — only if something was written — `Disconnect` →
  300 ms → `Connect(_host)` automatically; requires all of X/Y/Z stopped. `IsLimitDirectionMatched(axis)` reads REV+HLS;
  `Connect` logs a warning per mismatched axis (no blocking). Model behind it: the controller handles +/−, limits and
  HME in logical direction and REV only flips the motor output, so with HLS matched **jog (`j+`/`j-`), `HomeAsync`'s
  HME mapping and `IsPosLimit`=bit13 / `IsNegLimit`=bit12 are left unchanged**. `F_StageDirection` shows
  "리밋 OK/불일치", re-applies mismatched axes too, runs the apply via `Task.Run` (can't close meanwhile).
  **Unverified on hardware:** that HLS swaps both the stop and the STATUS limit bits (if the bits stay raw, the UI limit
  lamps will be swapped at REV0); that reconnect also applies HLS; HME direction at REV0; the sample's commented-out
  `HLSWAP` (not in the manual) was not used. STATUS bit15 = REV, bit16 = HLS per manual — not used (the doc example
  reply has bit16 = 1, so the bit numbering is doubtful).

### Origin of the hexapod code (A)

`Hexapod`, `PI_GCS2` and `Axis`/`AxisStatus` started as byte-for-byte copies of A's
`18.CSH030EX_4Line_Calibration/Code/Source/Motion/*.cs` (`PI_Motion`, namespace `MotorizedStage_SK_PI`). Until
2026-10-06 they were kept identical to A (re-copy instead of patching, reflection to reach `_deviceId`). **That rule
is gone**: with the DLL split and A ruled out of scope, they were merged/renamed into `ValidationStage.Devices` and
are now edited freely. A-only hexapod features were kept at the user's request (`SetPivot`/`GetPivot`,
`SetCoordinateSystem`/`GetCoordinateSystem` = A's TILTEDCS KSD helper, `GetAllPositions`, `DefaultSpeedLevelValues`).

Requirement 5 (split axes across two controllers) is fixed in the classes: `MotorizedStage.Axes = {X,Y,Z}`,
`Hexapod.Axes = {TX,TY,TZ}`; each rejects other axes. The hexapod's own X/Y/Z can't be moved through the DLL (user
choice 2026-10-06) — only read (`GetAllPositions`, `GetRawPose`).

**Pivot (2026-11-23, user):** PI's `SPI` can't be used - measured on hardware: `SPI?` -> GCS error 544 "With this coordinate system type SPI usage
is not supported" (TILTEDCS is KSD; only ZERO has an SPI item in KLS?). So `Hexapod.SetPivot(x,y,z)` (mm, axes of TILTEDCS's parent CSHCS) moves the
**origin of TILTEDCS** (= rotation centre of a KSD): `KEN ZERO` -> `KSD TILTEDCS` (new XYZ, old UVW) -> `KLN` to its old parent if the KSD dropped it ->
`KEN TILTEDCS`, verify with KLS?; on failure the old pose is restored. Refused unless not moving, referenced, TILTEDCS (KSD) active and |TX,TY,TZ| <=
0.05 arcmin (a tilted change would leave the hidden X/Y/Z non-zero, and "move to zero" only moves TX/TY/TZ). `_motionLock` keeps
MoveAsync/JogRun/FRF out while ZERO is briefly active (ZERO has TY/TZ reversed). Bumps `ReferenceVersion`. `GetPivot()` = TILTEDCS POS X/Y/Z read from the
controller (null if TILTEDCS isn't active). Stays in the controller across reconnects (power cycle unknown). Verified against a fake GCS server on
127.0.0.1:50000 (real PI DLL) and **on hardware (2026-11-23 16:38)**: pivot Z +10 mm, TX 10 arcmin -> TZ1/TZ2 probes changed by +28.88/+28.75 um
(29.09 expected; the TX probe angle is also 99 % of the commanded one), SetPivot itself moved the probes <= 0.1 um, parent/pose/restore OK. The Y probe doesn't
see it (X/Y probes follow the stage, TZ1/TZ2 the hexapod along Y). TILTEDCS +Z moves the centre away from the TZ probes: lever 13.7 mm at pivot 0,
23.6 at +10. Pivot X/Y and TY/TZ rotation not checked. Don't offer `SetCoordinateSystem` as the pivot method: it re-`KSD`s TILTEDCS without `KLN` to CSHCS.

**Unit convention (confirmed by reading the conversion code, not assumed):** the public API on both devices uses
**µm for X/Y/Z** and **arcmin (arc-minutes) for TX/TY/TZ**. Internally `Hexapod` converts arcmin→deg (÷ −60) before
calling into GCS2. Don't relabel these without re-checking `MoveAsync`'s conversion lines.

**Jog = press-and-hold continuous motion on both devices:**
- Stage: `MotorizedStage.JogRun` (`j+`/`j-`, native continuous jog) until `JogStop` (`s`).
- Hexapod: `Hexapod.JogRun`/`JogStop` (continuous since 2026-10-01; before that it was A's `PI_Motion.JogRun`, a
  single 0.1° `MVR` per press, so holding the button stopped after 6 arcmin — the user reported this as "jog cuts off
  midway"). PI hexapods have no native continuous jog, so `JogRun` reads `qTMN`/`qTMX`, `MOV`s toward the travel
  limit (checked with `qVMO`, since the workspace is coupled to the other axes' tilt), and `JogStop` = `HLT`.
  Direction: + button = displayed arcmin increases = deg decreases (arcmin = deg × −60). Not yet
  verified on hardware. First hardware try (2026-10-01) failed with "Failed to read position/limits" (one of
  qPOS/qTMN/qTMX, which one unknown), so now: each failing call logs its GCS error code/text; if qTMN/qTMX fail it
  falls back to a ±30° span (`FallbackJogSpanDeg`); if qVMO fails it tries MOV directly and halves on rejection.
  Result on hardware: qPOS fine, **qTMN/qTMX → GCS error 551 "This query is not supported for this coordinate
  system type"** — so the fallback is the normal path on this hexapod; the first 551 sets
  `_limitQueryUnsupported` (no log at all — user asked to remove even the one-time log, since it's the normal path).
  Reachability search is a **binary search with qVMO** for the farthest reachable target (0.001° resolution). The
  earlier "halve until reachable" stopped far short of the workspace edge, so near the limit the jog moved a bit,
  stopped, moved a bit… (user-reported 2026-10-01). Halving survives only as the fallback when qVMO itself fails.

**Hexapod IP scan, added 2026-10-01:** [스캔] button between the hexapod IP box and [연결]
(`HexapodScanButton_Click` → `Hexapod.ScanControllersAsync` (null on failure) = `PI_EnumerateTCPIPDevices`, the same
broadcast search PIMikroMove's TCP/IP "Search" does — the "localhost" the user saw there is just that dialog's default
host text). One result fills the IP box; several show a `ContextMenuStrip` to pick from. It never connects by itself.
IP/port are regex-parsed from the description (static `Hexapod.ParseHostFromDescription`); a non-50000 port only logs a warning
because `Hexapod` always connects on `Hexapod.Port` = 50000. Only finds controllers on the PC's own subnet. Not yet run on hardware —
the exact description format is assumed.

**Hexapod coordinate systems, added 2026-10-02:** [좌표계] button in the hexapod connection row (after [해제]; the
home row has no room — the home label would wrap out of sight) opens `F_CoordSystem` (own designer file), a
**look-alike of PIMikroMove's "Manage Coordinate Systems"** (user asked for it to match `Image1.png` as closely as
possible after the first plain version, `Image2.png`): tree on the left (`Name (Type)   ---active---`, bold), "CS
Properties" group (Name / Type / Position X..W / [Set Coord. Sys.]), a `>` button that expands a read-only extra
panel (NLM/PLM soft limits, SSL, SST, SPI pivot as an axis table), bottom toolbar [+] [trash] [Activate CS] [refresh]
[Save and Reset Coordinate System][☰] (Segoe MDL2 Assets glyphs), status line with a clear button. That dialog is
PIMikroMove's, **not** in the GCS2 DLL (the DLL's only dialogs are `InterfaceSetupDlg` and PiStages/UserStages edit).
Scope: **list + create + activate + delete** — Save/Reset is present but disabled (tooltip: use PIMikroMove).
- **Parent (added 2026-10-02, user-reported):** a `KSD` alone always lands under ZERO (seen on hardware, `Image3.png`).
  [+] now remembers the tree selection as `_newParent` (selection stays visible); after the define, if the parent
  isn't ZERO, `Hexapod.LinkCoordSystem` = `KLN child parent`. Link failure is reported separately (CS exists, unlinked).
- **Delete (added 2026-10-02):** trash = `Hexapod.DeleteCoordSystem` (`KRM`) after a confirm; only non-ZERO, non-`(PI)`,
  inactive CSs; warns that the controller may refuse when the CS has children. KLN/KRM not yet run on hardware.
- **`KLS?` returns XML** (measured 2026-10-02): `<SingleCoordinateSystem><ZERO Name= Parent= Used= Type=><POS X=.. U=../>
  <NLM/><PLM/><SSL/><SPI R S T/><SST/></ZERO><PI_BASE Type="KSB(PI)" Parent="PI_LEVELLING">…<PI_LEVELLING
  Type="KLD(PI)" Parent="HEXAPOD">…`. Parsed with `XElement` in `Hexapod.GetCoordSystems`. On this
  hexapod: ZERO limits X ±17.02, Y ±16.02, Z ±6.52 mm, U/V ±10.005, W ±21.005 deg.
- `KEN?` returns only `PI_LEVELLING=KLD(PI)`, `PI_BASE=KSB(PI)` — not ZERO. Like PIMikroMove, `(PI)` types are hidden and
  "no visible CS active ⇒ ZERO is active". `KLN?`: `ZERO=PI_BASE PI_LEVELLING HEXAPOD`.
- [+] → editable Name/Type(KSD/KST/KSW)/Position → [Set Coord. Sys.] (`Hexapod.DefineCoordSystem`). Selecting an existing
  inactive KSD/KST/KSW lets you edit and re-Set it; ZERO, `(PI)` and active ones are read-only. Name `[A-Za-z0-9_]+`.
  [Activate CS] = `KEN` with a confirm (platform doesn't move, but positions and the 0 that [원점으로 이동] goes to
  change). Values are **controller-native mm/deg with no sign flip** — unlike the main screen's arcmin (= deg × −60).
  Refused while moving. Rendered against the real hexapod (read-only) and screenshot-checked; create/activate not
  yet run on hardware. Defined CSs may not survive a controller power cycle unless saved (Save/Reset not implemented).

**Coordinate-system chain on connect (2026-11-23, user request, ported from A's newer `PI_Motion`):** at the end of
`Hexapod.Connect`, private `EnsureTiltedCoordSystem()`: `KLS?` → if `CSHCS` is missing, `KSD CSHCS 0 0 0 180 0 0`
(under ZERO); if `TILTEDCS` is missing, `KSD TILTEDCS` all 0 + `KLN TILTEDCS CSHCS`; then `KEN TILTEDCS` unless it's
already the active user CS. **Existing CSs are left untouched** (user: "있으면 그대로") — unlike A, which redefines
CSHCS if its values differ and re-`KSD`s TILTEDCS from a file every connect; an existing TILTEDCS with another parent
only gets a log warning. Failure only logs a warning (connect still succeeds, `LastError` untouched). The public
`SetCoordinateSystem` (A's old TILTEDCS-only version) is unchanged and not called anywhere. Not yet run on hardware.

**Hexapod 3D view, added 2026-10-02, moved into the DLL 2026-10-07:** [3D 보기] in the hexapod connection row (after
[좌표계]) opens the non-modal **`ValidationStage.Devices.Hexapod3DForm`** (public, `new Hexapod3DForm(hexapod).Show()`;
F_Main keeps a single instance in `_hexapod3DForm`), a look-alike of PIMikroMove's 3D hexapod view (user's
screenshot). **Not provided by the GCS2 DLL** — built here with WPF 3D (`Viewport3D` in an `ElementHost`; the DLL
references PresentationCore/PresentationFramework/WindowsBase/WindowsFormsIntegration/System.Xaml — all part of .NET
Framework, nothing extra to deploy; no NuGet). Code in `ValidationStage.Devices/View3D/` (`HexapodGeometry`,
`HexapodScene`, `StlReader` are `internal`; status texts go through `Messages.T`). The coordinate-system window
(`F_CoordSystem`) deliberately stays in the sample exe (user decision 2026-10-07).
- **Model data is embedded in the DLL** (user decision 2026-10-07: the files come with PI's installer, OK to ship):
  `ValidationStage.Devices/PIHexapodData/` holds the 6 files H-811.I2 needs (~1.4 MB: `hexdata_H-811.I2.dat`,
  `M811_CAD.ini`, 4 STLs), same relative layout as the PI folder, as `EmbeddedResource` with `LogicalName`
  `PIHexapodData/<relative path>`. `HexapodDataFiles` reads `Embedded` first, then `Installed` (`C:\ProgramData\PI\
  PIHexapodDataFiles`) for other models; `HexapodGeometry.DataSource` says which was used. STLs are now passed as
  `byte[]` (`StlReader.Load(byte[])`). Verified 2026-10-07: offscreen render from the embedded data only looked right.
- Model data originally comes from PI's own install, `C:\ProgramData\PI\PIHexapodDataFiles\` (the same files PIMikroMove uses):
  `HexdataCollisionData\hexdata_<model>.dat` (h0, base joints `b[1..3,1..6]` at z=−h0, platform joints
  `a0[1..3,1..6]` at z=0 — the "Base set"/"Platform set"; the file also has a second set `b[*,7..12]` that is not
  used) and `3D\*\*_CAD.ini` section `[<model>]` (STL file names + offsets). Model name = `CST?` (`H-811.I2_AXIS_X` →
  `H-811.I2`). This station: **C-887 (SN 126041474, FW 2.10.1.3) + H-811.I2** (`3D\M811\`). `H-811.I2.zip` (OBJ +
  json) didn't extract with .NET ZipFile ("invalid data") and isn't needed.
- Placement rules (derived from STL bounds + ini, screenshot-checked): plates are XY-centred on their bbox; baseplate
  z = −h0 + raw z + offset Z (−8.5), platform z-centred + offset Z (+4.5). Strut STLs have **+Y along the strut**
  (base→platform); lower part origin at `B + dir·LowerOffset.Z` (27) with local X offset (−3.8), upper part origin
  at `A − dir·UpperOffset.Z` (29) — they overlap like a telescope. Strut roll (twist about its axis) is chosen so local
  +X points radially outward — **not verified** against PIMikroMove.
- Pose: `qPOS X..W` is in the active CS, so `Hexapod3DForm` converts with `KLT? <active> ZERO`:
  `P_zero = K·P_active·K⁻¹` (row-vector `Matrix3D`: `K⁻¹·P·K`). Measured: active CS was **TILTEDCS (KSD) = ZERO
  rotated U=180°** (that's why PIMikroMove's KSD axis labels look mirrored). Rotation order assumed fixed-axis U→V→W
  (`Rotate X, Y, Z` appended). Correct at the home pose; not yet compared against PIMikroMove with a real tilt. The
  triad (red X / green Y / blue Z) shows the active CS on the platform (`csFrame·platformPose`).
- `Hexapod`: `GetModelName`, `GetRawPose`, `GetActiveUserCoordSystem` (KEN? minus
  `(PI)`), `GetTransformToZero` (KLT?) — polled (pose 100 ms, CS 1 s), so they return null without logging.
- **Axis labels (added 2026-10-02, user request):** each arrow tip is projected to screen (`HexapodScene.Project`,
  FieldOfView = horizontal) and a 2D `TextBlock` on a `Canvas` overlay is placed there — `X TILTEDCS` etc. on the
  platform triad (`SetCoordSystemName` when the active CS changes) and `X (ZERO)` etc. on the floor axes. Deliberately
  not 3D text, which reads mirrored from some angles (as PIMikroMove's `X KSD` does). Re-placed on pose update, camera
  move and resize.
- Mouse: drag = orbit, wheel = zoom, double-click = reset view. Rendered against the real hexapod (read-only) and with a
  synthetic tilt; screenshots looked right.

**Hexapod software limit, added 2026-11-12 (user decisions):** checked **in the DLL**, not the controller's
`NLM`/`PLM`/`SSL` (user chose this over controller limits: the controller's are per CS too, but persistence across power
cycles, whether user CSs accept NLM, and the error code were all unknown, and deg/sign conversion is error-prone).
- `HexapodSoftLimit` (Common.cs): `Enabled`, `Min[3]`/`Max[3]` in **arcmin as displayed** (TX,TY,TZ order).
  **Per coordinate system** (same arcmin = a different pose in another CS — the reason the file-saved hexapod home was
  removed); a CS with nothing saved uses the default **enabled, ±300 arcmin** (`DefaultLimit`).
- `Hexapod.GetSoftLimit(cs)` (public, clone), `SetSoftLimit` is **internal** — set via
  `ValidationSystem.SetHexapodSoftLimit(cs, limit)` so it is always saved. Saved in `HexapodHost.txt`, which became
  key=value like StageHost.txt: `Host=...`, `SoftLimit.<CS>.Enabled=1`, `SoftLimit.<CS>.TX=min,max` (invariant culture);
  old one-line host files still load (`ReadSettings` maps a line without `=` to `Host`).
- Every `MoveAsync`/`JogRun` reads the active CS (`GetActiveUserCoordSystem` = KEN?); if that fails the move is
  refused (fail closed). `MoveAsync`: target (relative = qPOS + delta) outside → **whole command refused**, nothing sent.
  `JogRun`: jog end clamped to the limit (stops exactly there); refused if already at/over the limit in that direction;
  jogging/moving back inward from outside is allowed. FRF, PIMikroMove etc. are not checked.
- Sample: [소프트 리밋] in the hexapod connection row (after [3D 보기]) → `F_HexapodSoftLimit` (own designer file): CS
  combo (non-PI CSs, active preselected), 사용 checkbox, min/max per axis, current position (active CS only),
  [기본값 (±300)], [적용] (warns if the current position is outside). Not yet run on hardware.

**Hexapod reference (FRF), added 2026-10-01:** after the hexapod controller is power-cycled, every move fails with
GCS error 5 "Unallowable move attempted on unreferenced axis, or move attempted with servo off" (seen on hardware).
`Hexapod.IsReferenced` (`qFRF` on all 6 axes `X Y Z U V W` — FRF is whole-platform) and
`Hexapod.ReferenceAsync` (servo ON via `SVO` if `qSVO` shows any off → `FRF` all 6 → wait until not moving and
`qFRF` all true, 120 s timeout). UI: [레퍼런스] button first in the hexapod home row (confirm dialog — the platform
moves to the reference position, all axes 0); right after a successful hexapod connect, if unreferenced, it logs and
offers the same dialog. While referencing, the hexapod per-axis [정지] buttons and [전체 정지] are disabled (user
request); [전체 정지 (비상)] deliberately stays enabled for safety. `Hexapod.JogRun` refuses with a "레퍼런스를 먼저" message when unreferenced. A's original
`PI_Motion.ReferenceAsync` (its `WaitForReadyAsync` could return before motion starts) was replaced by this one. Not yet verified on hardware.

F_Main's `BindAxis` calls jogRun on `MouseDown` and jogStop on `MouseUp`, plus on `MouseCaptureChanged` (once per
press) so losing the mouse while holding (Alt+Tab etc.) still stops the hexapod instead of letting it run to the limit.

**Stop buttons (added 2026-09-30):** a [정지] button per axis row (`BindStop` → `ValidationSystem.StopAxisAsync`) and
[전체 정지] next to [전체 정지 (비상)] (`StopAllAsync` vs `EmergencyStopAllAsync`). Normal = decelerating stop: MMT
`S` (+ busy clearing) and PI `HLT`. Emergency = MMT `@s` and PI `STP`. MMT only has the one `S` stop command, so
normal vs emergency differs only on the hexapod.

**Speed levels:** `ValidationSystem.SetSpeedLevel(SpeedLevel)` → `MotorizedStage.SetSpeedLevel` + `Hexapod.SetSpeedLevel`. Stage: `MotorizedStage.SpeedLevelValues`
(µsteps/s; user asked for conservative values: all axes 0.5/2/5 rev/s = X,Y 0.5/2/5 mm/s, Z ≈0.18/0.73/1.8 mm/s), accel/decel = 10× velocity.
Hexapod: A's formula `SetSpeed(DefaultSpeedLevelValues[level] * 1.5)` (from A's `Source/Motion/F_Motion_SK_PI.cs`). One shared combo drives both devices (hexapod speed
is PI `VLS`, a single system velocity, not per-axis); `ValidationSystem.SetSpeedLevel` skips a device that isn't connected. **After
every successful connect (either device) the speed is forced back to 저속** (`F_Main.ResetSpeedToLow`, user request
2026-09-29) so a device never moves at whatever speed its controller retained; because the combo is shared, this
also resets the other already-connected device to 저속 so the combo always matches reality.

### Probe: `ValidationStage.Devices/Probe.cs` (was `Probe/SolartronProbe.cs`)

This replaces A's `GageCounter` (`Source/MySingleton.cs`), which drove 7 fixed COM ports 1:1 with 7 gauges via a
plain-text `"GA01\r\n"` protocol. Solartron's Orbit3 system is architecturally different: **one Orbit network
(RS232IM/USBIM/ETHIM controller) carries multiple DP modules daisy-chained on a shared bus**, discovered/identified
in software rather than wired 1:1 to COM ports. `Probe` therefore:

- Connects once via `OrbitServer.Connect()` (auto-detects whatever controller type is attached — no need to know
  in advance whether it's RS232IM/USBIM/ETHIM).
- Discovers modules via `Modules.Ping()` (~12s, run off the UI thread — see `ScanAsync`) or `Modules.NotifyAddModule()`
  for a never-before-seen module (blocks until the operator moves that probe).
- Treats "connected module" as "channel" — **channel count is not hardcoded anywhere**, unlike A's 7-port
  `GageCounter`. This was a deliberate design choice, not a placeholder for "figure out the real count later":
  however many DP modules are wired to the bus is however many rows show up.
- Persists a `ModuleID -> operator label` mapping to `ProbeLabels.txt` next to the exe (e.g. map a module ID to
  "TZ1"), so the grid shows meaningful names instead of raw module IDs across restarts. Edited in the grid's "라벨"
  column, saved on `CellEndEdit`.
- **All settings files live in `C:\ValidationStage\DoNotTouch`** (`ValidationSystem.SettingsDirectory`, public const;
  changed 2026-11-20 so Debug/Release builds share the same settings — before that they were in the exe folder, and
  originally relative to the working directory): `ProbeLabels.txt`, `StageHost.txt`, `HexapodHost.txt`,
  `ProbeTiltCorrection.xml`, and the sample's `VisionHost.txt`. The folder is created on save. Old files in the exe
  folder are not migrated.
- DP10/DP20/DP2 are **probe stroke-range variants** (2/10/20 mm), not different protocols — confirmed by reading
  `503094 - DP_LE_AGM Manual.pdf` in the Support Pack. The SDK's `OrbitModuleDP`/`OrbitModule` classes handle all of
  them identically; there is no DP10-specific vs DP20-specific code anywhere in this project, and there shouldn't
  need to be.
- **Probe reconnect after a physical disconnect = stop reading on error, resume manually** (2026-09-30).
  Symptom: a probe unplugged mid-read only came back after a power cycle. The user tested Solartron's
  `Software/OrbitLibraryTest.exe`: its "Start Continuous" (source: `ProgramData\...\Examples\Orbit Library Test
  Project\OrbitLibraryTest\ModuleReadingUC.cs`) is just a loop on `ReadingInUnits` that **stops on the first
  exception** ("Receive Timeout"); re-plug + Start again reads fine, no power cycle. B used to keep polling every
  300 ms (including the dead module). So F_Main now mirrors it: `_probeReading` flag + [읽기 시작/중지] toggle; any
  `IsError` channel in a refresh → `StopProbeReading(...)` + log; operator re-plugs and presses [읽기 시작]. Connect
  auto-starts reading. Not yet re-verified on hardware with B itself.
  The periodic read runs **off the UI thread**: `ProbeTimer_Tick` → `RefreshProbeGridAsync` → `Task.Run(ReadAll)`,
  with `_probeReadInFlight` preventing overlapping reads (a dead module blocks until Receive Timeout); results are
  discarded if reading was stopped/disconnected meanwhile. `Zero`/`ZeroAll` wait up to 1 s for `_busLock`; `_labels`
  has its own `lock` since `SetLabel` (UI) and `ReadAll` (background) touch it concurrently.
  While reading is stopped, [스캔]/[새 모듈 추가] still update the grid via `UpdateProbeListWhileStopped` →
  `Probe.GetModuleList()` (module IDs/labels only, no `ReadingInUnits`, so the bus stays quiet); new rows
  show "-" / "읽기 중지", existing rows keep their last values.
  Tried and **removed** (user: didn't work): a `FindHotswapped()`-based recovery (auto on connect + [모듈 복구]
  button doing `ClearModules`→`FindHotswapped`→`Ping`). Don't re-add it. (A NetSpeed/187.5k-mismatch theory from
  the manuals was also floated; the test above made it unnecessary.)
- All SDK access is serialized on `_busLock`: Ping/Notify `lock`; `ReadAll` uses `Monitor.TryEnter` and returns
  `Status = Busy` = "skip this tick"; `Zero`/`ZeroAll`/`Disconnect` wait briefly then give up with `LastError` + log.
  Per-module read errors are **not** written to `LastError`/log by the DLL (they're in the result); the sample logs them. `Disconnect` calls `StopNotify()` first if a [새 모듈 추가] wait is pending.
  F_Main clears the grid on 해제 and removes rows whose module is no longer in the list.
- **Probe values are in µm** (user request 2026-09-30): `ReadMicrometers` converts `ReadingInUnits` using the
  module's `UnitsOfMeasure` (DP reports "mm" → ×1000); unknown units throw so the row shows an error instead of a
  silently wrong number. Zero offsets are stored in µm too. Grid shows `0.000` µm, header "측정값 (µm)".
- **Corrected value only (2026-11-23, user request):** `ProbeChannel.Reading`/`RawReading` were removed from the API
  (internal `ZeroedReading` remains as correction input); the only value is `CorrectedReading`. Single-module read
  (`Probe.Read`, `ModuleNotFound`, per-row [읽기] button, added 2026-10-01) was **removed** too — correction needs all 7.
  Grid: one "측정값 (µm)" column = `CorrectedReading`; when null without an error → "-" + state "보정 불가 (7개 프로브 필요)".
  (Uncorrected data is only written to the tilt-measurement csv, see below.)
- **Resolution → 18 bit on connect (2026-11-19, user request):** `ConnectAsync` → `SetResolution18Bit()`: every
  `OrbitModuleDP` with `isResolutionAvailable(res18Bit)` and `Resolution != res18Bit` is set to 18 bit (logged per
  module; a failure only logs, connect still succeeds). **Also applied after `ScanAsync` (Ping) and a successful
  `NotifyAddModuleAsync`** (2026-11-19, user-reported: at connect the module list is usually empty — modules only
  appear after [스캔]/[새 모듈 추가]), so modules already at 18 bit are skipped. User then reported `Resolution`
  falls back to 14 bit after a disconnect, so it also sets `OrbitModuleDP.DefaultResolution` ("resolution to use on
  module startup", presumably stored in the module — write-if-different) before `Resolution`. Whether
  `DefaultResolution` really survives a disconnect/power cycle is unverified.
- **Tilt correction (2026-11-20, user request):** A's `GageCounter.ReadPortAllCore` correction (A's
  `18.CSH030EX_4Line_Calibration/Code/Source/MySingleton.cs`; latest version: XtoY/YtoX use the *original* X/Y, plus the
  glass-thickness `ldComp`) ported 1:1 into internal `ProbeTiltCorrection` (verified identical to A's code on 1000 random
  inputs, with A's signs). Input = `ZeroedReading` of labels `X, Y, TZ1, TZ2, TX, TY1, TY2`, **no sign flip** — all +
  (user decision 2026-11-20: callers flip it themselves if needed; A multiplies X +1, rest −1) → `ProbeChannel.CorrectedReading` (double?, only in `ReadAll` when all 7 exist once and read OK; null
  otherwise). Coefficients **not exposed in the API** (user): `C:\ValidationStage\DoNotTouch\ProbeTiltCorrection.xml`
  in A's XmlSerializer format (parsed with XElement since the class is internal; A's files load and vice versa), created
  with all 0 (= no correction, user choice) if missing; NaN/Inf or unreadable → 0 + log. Loaded once in the `Probe`
  constructor (restart to reload). The 45000/83000/60000/120000/−670 constants are A's geometry — B's probe layout is
  the same (user, 2026-11-20).
- **Tilt-correction sign fix (2026-11-23, user approved):** coefficients come from A's signed data (X +1, rest −1), so using
  them with all-+ readings corrected the wrong way (XtoTX/TY1/TY2, XtoY, YtoX) and the TZ-rotation/glass terms were off.
  `ProbeTiltCorrection.Apply` now multiplies by `Signs` internally and un-multiplies the output, so API values stay all + and
  coefficient files stay interchangeable with A. Verified on A's 2026-11-20 csv files (C:\CSHTest\Result\Glass\261120): equals A's
  compensated csv within 0.00015 µm (A's csv is before `ldComp`).
- **Probe angles (2026-12-22, user request, vendor included):** `ProbeReadResult.Angles` (`ProbeAngles`: TX, TY, TZ, P45, PTX in arcmin; null under
  the same condition as `CorrectedReading`). Same formulas as A (`F_Vision.cs` + `ConvertTXTYTZofCSHtoPrism` with `bProbe`), computed from
  `Signs` x corrected values, so callers must not flip them. P45 = (-TY+TZ)/√2 (prism TZ), PTX = (TY+TZ)/√2 (prism TX); prism TY (= TX) not
  included. Sample: "프로브 환산 각도" group, right side of the probe group; "-" when null, stopped or disconnected. Sign vs the hexapod's displayed
  TX/TY/TZ not checked on hardware. Not in the manual (docx) yet.
- **Automatic tilt measurement (2026-11-23, user request; API stays public but is deliberately not
  described in `Package/README.txt`, the manual or the API xml - user decision, don't re-add; its code uses `//` instead of `///` and
  `[EditorBrowsable(Never)]`, incl. the internal `ProbeTiltCorrection`):** `ValidationSystem.MeasureProbeTiltAsync`
  (`ValidationSystem.ProbeTilt.cs`) → `ProbeTiltMeasurement` (scan order + math; hardware via delegates, so it can be
  simulated). Only when `IsSystemInitialized` (init reached probe zero and no device's `ReferenceVersion` changed since:
  connect/disconnect, stage home/p0, hexapod FRF/coord-system commands, probe zero/scan/notify; jog/move OK). Low speed, hexapod
  + stage → 0, then all X scans, then all Y scans, −1600→+1600 step 100 (backlash start −1750), 0.5 s settle, 5-sample mean: per axis 1 warm-up
  + 3 measure (mean of LSQ slopes vs the moving axis's *probe*, signed) + 1 verify. Aborts on
  limit bit, target miss > 1 µm, read failure, moved probe not following the stage within 10 %, stop commands (stays where it
  stopped). Verdict from the verify scan's residual slope: ≤0.0001 Good, ≤0.0002 Caution, else Bad (from A's data). Files:
  `DoNotTouch\ProbeTilt\ProbeTiltCorrection_yyMMdd_HHmmss.xml` + `_Raw.csv` + `_Result.csv`; never applied automatically —
  `ApplyProbeTilt` backs up and replaces `ProbeTiltCorrection.xml`, live without restart. Sample: [기울기 보정 측정] (probe row, **hidden;
  Ctrl+Shift+F12 toggles it** - `F_Main.ProbeTilt.cs`, internal build only, user 2026-11-23: developer only) →
  confirm, reuses the init banner/UI lock → `F_ProbeTiltResult` (own designer file) with [적용]. A scan can't separate stage
  straightness from glass tilt, and doesn't check the TZ-rotation terms. Checked by simulation, A's data and on hardware (below).
  **First hardware run (2026-11-23, not applied)** alternated X/Y scans: XtoY came out −0.0020 (warm-up before Y ever moved: −0.0008),
  YtoX −0.0014. Cause: returning to 0 from + leaves X ≈ +18, Y ≈ −30 µm (probe) off = backlash, and a just-moved resting axis creeps
  during the other axis's scan (Y ≈ 7 µm); verify scans had the same order so didn't catch it (A's csv shows the same: first X run
  after Y runs −0.0012, then −0.00075). Fix: X and Y grouped, `ParkAsync` = approach 0 from −150 at start/after X/at the end,
  `Warnings` if the resting axis's probe is > 10 µm off zero (verdict ≥ Caution), Time(s) column in the raw csv.
  **Second run (2026-11-23 15:12, not applied):** all Good, no warning, XtoY -0.00079, YtoX -0.00100 (as in A's data). Old coefficients also
  stay within 0.32 um/3200 on it, so replacing isn't needed. Slow drift over the ~4 min of each axis (XtoY -0.00072 -> -0.00085, 0.3-0.4 um/3200;
  cause unknown). Sign proven: A's current formula (`CSH030 4Line_Calibration`) + new xml reduces all 8, negated coefficients double them.
  [원점으로 이동] and system init still approach 0 from whatever side (15–30 µm difference) — raised with the user, not changed.
- Zero/tare is a **software offset** (`Zero`/`ZeroAll`, stored per module ID), not a hardware preset. `OrbitModule`
  does expose `PresetInUnits` for a hardware zero if that's ever needed instead.

Reference material, if the SDK needs re-checking:
- `OrbitLibrary.xml` (next to the DLL) — full XML-doc API reference, grep-able.
- `C:\ProgramData\Solartron Metrology\Solartron Support Files\Examples\Orbit3 CSharp Example\` — Solartron's own
  working C# sample (`Form1.cs`); `Probe.cs`'s Connect/Scan/Read/Zero pattern follows this example.
- Manuals under `...\Orbit3 Support Pack for Windows\Manuals\` (PDF; use `pdftotext -layout` to search them quickly).

### `ValidationStage.Devices/ValidationSystem.cs` (was `Motion/MotionController.cs`)

Thin facade, not a big abstraction: owns one `MotorizedStage`, one `Hexapod` and one `Probe`, plus the axis routing
(`MoveAbsAsync`/`JogRun`/`JogStop`/`StopAxisAsync`) and the shared speed-level and stop-both-devices logic described above.
Also owns per-axis absolute move (`MoveAbsAsync`, machine coordinates) and **home (원점), split per device**.
Stage: controller-native — `HomeStageAsync` (`hm0`), `MoveStageToZeroAsync` (see the MMT
section above).

**Origin sequence = "전체 시스템 초기화" (2026-11-20, user design — replaces A's "vision moves the mark to ~0, then zero
the probes", since B has no vision head):** [▶ 전체 시스템 초기화] in the shared speed/stop row (`_speedPanel` — it acts
on all devices, so not in the stage group; user). It's the basic first operation, so the user asked for it to stand out:
**first/leftmost in the row, 220×44, SteelBlue, white bold 11pt**; the row grew to 62 px and the other controls got top
margins (buttons/boxes 14, labels 11) to stay vertically centred → `ValidationSystem.HomeAndZeroProbesAsync(x,
y, z)` (directions from the stage "찾는 방향" combos): prechecks (all 3 devices connected, hexapod referenced; nothing
moves if one fails) → hexapod TX/TY/TZ → 0 → stage homing → absolute move to the saved **measurement origin** → internal
`Stage.SetZero` (`p0`) → 500 ms → `Probe.ZeroAll()`. With no origin saved it only homes and logs a hint. The stage's own
[기계 원점 찾기] stays as before (plain `HomeStageAsync`; user: a basic function that must exist). Origin = **stage
X/Y/Z only** in machine coordinates (= controller coordinates right after homing); the hexapod part is always
TX/TY/TZ = 0, nothing saved for it (user; an earlier version also saved/checked the active CS — removed). Saved by
`SaveStageMeasureOriginFromCurrent()` ([측정 원점 저장] in the stage home row, in the old [현재 위치를 원점으로] slot,
Yes/No confirm with No as default) in `StageHost.txt` (`MeasureOrigin=x,y,z`). Per-axis [원점] buttons kept (user):
homing one axis makes that axis's 0 the machine home again. `MotorizedStage` tracks a
per-axis machine offset (machine = displayed + offset; NaN after `Connect`/failed homing, 0 after homing, += pos on
`p0`; `GetMachinePositions()` internal, null if any axis unknown) so saving works both right after homing and after a
sequence. Rationale (worked out with the user): A's correction is linear except tiny sin/cos terms, so the exact zero
location barely matters (≈0.003 µm for a 10 arcmin TZ offset) — what matters is a repeatable pose. User decisions:
homing is part of the sequence (warning dialog mentions probe contact). `ValidationSystem` has its own
`LogBuffer("System")` merged into `GetLogs()`. Not yet run on hardware.
**Stop during the sequence (2026-11-23, user-reported: e-stop during init didn't stop it — the next step ran):** cause was
that `MotorizedStage.MoveAsync`/`HomeAsync` and `Hexapod.MoveAsync` waited until stopped and then returned true
regardless. Now each device keeps a per-axis stop counter (`CountStop`, bumped *before* sending `s`/`@s`/HLT/STP,
incl. `JogStop`); a move/home whose axes got a stop while waiting returns false ("정지 명령으로 중단"; homing then leaves
the machine offset NaN). `StopAllAsync`/`EmergencyStopAllAsync` also set `_systemInitStopRequested`, checked after
every step and inside the settle delays (`SystemInitDelayAsync`) → `SystemInitAborted = true`, false. Public polling
state: `IsSystemInitRunning`, `CurrentSystemInitStep` (`SystemInitStep` enum in Common.cs); re-entry is refused.
Sample: while running, `LockUiForSystemInit` disables every control except [전체 정지 (비상)], [전체 정지] (added 2026-12-24, user:
the decelerating stop should work during a Scan too; the DLL already aborted on `StopAllAsync`) and the log box (restores
the saved Enabled states after); `_systemInitBanner` (Dock Top label under `_speedPanel`, hidden by default) shows
orange "초기화 중 + step + elapsed", then green done / red aborted/failed (click to close) + a MessageBox; closing the
form is refused while running. Hexapod: only `MoveHexapodToZeroAsync` (TX,TY,TZ → 0 in the active CS). **The hexapod "save current
as home" feature (`SetHexapodHomeFromCurrent`/`MoveHexapodHomeAsync`/`HexapodHome.txt`, ported from A's
`SetHome6DFormCurPos`/`MoveHome6D`) was removed 2026-10-07 (user decision):** it only remembered a pose, the display
never became 0 (confusing next to the stage's `p0` button of the same name), absolute move covers it, and the saved
value silently changed meaning when the active CS changed. A hexapod's origins are the controller's: mechanical =
reference (`FRF`), coordinate = the active coordinate system (move it with KSD + KEN via [좌표계]). Don't re-add a
file-saved home.
Connect/save of `StageHost.txt`/`HexapodHost.txt` is here too (`ConnectStageAsync`, `ConnectHexapod`); the device
classes themselves never touch settings files (except `Probe`'s `ProbeLabels.txt`). `F_Main` talks to
`_system.Hexapod` / `_system.Probe` directly for device-only features (reference, scan, coord systems, probe).

### `F_Main.cs`

Single form. Layout lives in `F_Main.Designer.cs` (`InitializeComponent`, editable in the VS designer — the user
asked for this on 2026-09-29; it was originally built in code). Simple button/grid/timer events are wired in the
designer to named handlers in `F_Main.cs`; jog buttons and the axis→label dictionaries are wired in code via
`BindAxis()` because they need per-axis parameters. Keep `InitializeComponent` designer-parsable (no lambdas/loops).
Layout: stage panel (left) + hexapod panel (right) on top, speed/e-stop row,
probe `DataGridView` (auto-discovered rows, editable label column, per-row zero button) filling the middle, log
textbox docked at the bottom. `_probeTimer` (300 ms) drives probe-grid refresh; `_statusTimer` (100 ms, added
2026-10-06 when events were dropped) polls `IsConnected` (connection labels, updated only on change so "연결 중..."/
"연결 실패" aren't overwritten), `_system.GetAxisStatuses()` and `_system.GetLogs()`. Everything runs on the UI
thread now, so the old `RunOnUi` marshalling is gone. F_Main doubles as the **sample code for the 업체** — keep it
readable and showing the intended usage (low speed after connect, stop probe loop on `CommError`, etc.).
Log language (2026-10-08): every `AppendLog` text goes through `F_Main.L(ko, en)`, which follows `Messages.Language`
like the DLL's `T()` — so the whole log switches language. UI texts (buttons, labels, grid state, MessageBoxes) stay
Korean on purpose. Wrap new log lines in `L()` too. .NET/Windows exception texts embedded in messages
(`ex.Message`, e.g. socket errors) follow the OS language, not `Messages.Language`.
Not-connected guard (2026-11-13, user request): every stage/hexapod/probe action handler starts with
`RequireStageConnected()`/`RequireHexapodConnected()`/`RequireProbeConnected()` (or `RequireAxisConnected(axis)` for
jog/move/stop rows) → log line **and** a "연결 필요" MessageBox. Add it to new action buttons too. [전체 정지]/[전체 정지
(비상)] only warn when neither motion device is connected (the e-stop is sent before the popup). Probe action buttons
are therefore no longer disabled while disconnected (only [연결]/[해제] follow the connection state). Not guarded:
connect/disconnect/scan-IP, the speed combo and home-direction combos (settings), vision correction (it skips an
unconnected device with a log line by design).

### Pivot finding / Scan (DLL, added 2026-12-23, user request; not yet run on hardware)

Ported from A's `F_Vision.cs` (FindCSHorg, FindPivot, FindFidorg, FindPrismCSPivot(axis, 0), ScanAxis/ScanTXTYTZ, Prism45Test,
SaveMeasuredData, SavePivots) into `ValidationSystem.Measure.cs`; formulas in `MeasureMath` (verified against A's MathNet
`PseudoCircle`, FindPivot's rotation solve and `CalcPrismTYCorrection` on 2000 random inputs: equal to 1e-7 µm). API:
`FindPivotAsync(PivotTarget TX/TY/TZ/P45/PTX/All)`, `ScanAsync(ScanAxis X..TZ/P45/PTX, probeReset)`, polling `IsMeasureRunning`,
`CurrentMeasureProgress`, `LastMeasureResult` (Success/Aborted/Message/Files), `GetSavedPivot`, `GetSavedFidOrg`, `ConnectVisionAsync`.
Sample: row `_measurePanel` under the speed row ([Pivot 찾기] + combo, Scan axis combo, [Probe Reset], [Scan], saved-pivot label),
reuses the system-init banner/UI lock. User decisions (don't re-litigate):
- Vision is a separate program (project 16) over TCP; **R_C@100 = A's Repeat 100** (checked in 16's `StartContinuousTest`: n consecutive
  grabs, one row per frame); pivot/CSHorg/FidOrg use **R_C@4** (A's 4-frame average); probe read once per position, before the grab.
  The A_R "COMP" arrays are the prism values (CompensateP45 already applied by the vision). Parser falls back to the header frame count.
- Stroke/step fixed to A's defaults (X 1550, Y 1700, Z 1400 µm / 50; TX 150, TY 170, TZ 180 arcmin / 10; P45/PTX 180 / 10), repeat 100,
  unwind (+23 µm then back) + backlash pre-moves + return to CSHorg/pivot 0 all internal; only Probe Reset selectable. No obfuscation.
- CSV (`ResultDirectory` = `C:\ValidationStage\Result\Scan`, `SD_<name>_<yyMMdd_HHmmss>.csv`): A's columns **without the mark
  coordinates** (`#,X,Y,Z,TX,TY,TZ,pX..pTZ,eX..eTZ`, prism variant), pX..pTZ from B's corrected probes × A's signs (X +, rest −).
  TX scan also writes `TY_Prsm` (user said "PY_Prsm", taken as TY_Prsm). No ProbeRawData/GlassCompensation csvs. A's
  `mbRunScanTest` step in SaveMeasuredData (subtracts the mean vision−probe error and adds random noise) was **not** ported.
- Vision TX/TY/TZ zero: B can't write the vision's zero, so it remembers the CSHorg values and subtracts them (prism: the linear part).
- Fid Org is computed, applied to pZ (A's ProbeZcompensationForTXTY) and saved (`MeasureCondition.txt`: CSHorgStage/Tilt/Probe, FidOrg).
- Prerequisite: system init + all four devices. Scan = A's RunScanTest: always FindCSHorg(true) (probe zero) first; Probe Reset → FidOrg
  (+ that axis's pivot) → CSHorg again. P45/PTX follow Prism45Test: FindCSHorg(probeReset), prism pivot re-found **only with Probe Reset**;
  without a saved pivot, rotation-axis scans are refused unless Probe Reset is checked (Probe Reset itself needs TX, TY pivots for FidOrg).
- `CalcPrismTYCorrection(angle, probeTX, probeTX)` ported as-is (correct for pure P45/PTX rotations). FindPivot's TZ branch is ported as-is
  too (A uses angle [3]−[1] for all three pairs). An unconverged pivot is **not saved** (fail) — A just keeps going.
- Pivot µm (A format `PivotXYZ.txt`, NaN for not-yet-found), prism pivots in `PrismPivot.txt` (`P45=`/`PTX=`). TILTEDCS pose via internal
  `Hexapod.SetTiltedPose` (KEN ZERO/KSD/KLN/KEN like SetPivot; U = −45° for the prism CS = A's MotorSetHCS(45·60)); after each change it
  checks TX/TY/TZ still read ≈ 0 (A relies on it; unverified on B's hexapod). The pose from before the run is restored at the end (A resets to 0);
  if an abort leaves the hexapod tilted it is restored at the next run's start. `IsSystemInitialized` is kept across a run (its probe zero/pivot
  changes are part of the sequence) once the pose is restored,
  or when the run was stopped by a stop command (2026-12-29: a stop leaves the hexapod tilted, and the sample then asked for a system init again). A's Fid Org defect (mNumRepeatInSweep left at 100 → phi 0) can't happen here.
- The vendor manual (docx) is updated only after hardware verification (user).
- **Temporary options for hardware comparison (2026-12-24, user: two combos in the Scan row, to be removed before shipping; not in README):**
  why: B's TY scan differed from A because 16's offset-dependent terms (`0.96·TY·psi` etc.) use the vision's stored zero; pressing 16's
  [Set Master Tilt] fixed it, but B may not add a zero-set protocol to 16. `ScanTiltZeroMode`: `Subtract` (default, old) / `Direct` (1:1,
  hexapod −= vision angle) / `ResponseMatrix` (measure vision response to +5' per hexapod axis, use its inverse). Non-Subtract: after
  CSHorg, `FindTiltZeroAsync` switches to the **scan's own pivot** (and the 45° CS for P45/PTX) at hexapod 0, then iterates hexapod
  (vision TX~TZ < 0.05') + stage (vision X~Z < 0.1 µm) together (once the angles are in, the hexapod is held and only the stage is
  corrected; re-corrected if the angles drift past 0.2'; 15 iterations - first hardware runs needed all 10), zeroes the probes there (always, also P45/PTX without Probe Reset) and
  scans at base + angle (`_hexBase`). The pivot matters: reaching ~37' with pivot 0 instead of the mark's pivot moves the mark ~150 µm.
  pZ compensation keeps the saved `CSHorgProbe` and subtracts the probe-zero shift (`_csOrgProbeShift`). Pivot finding stays at hexapod 0.
  `PrismPivotCalculation`: `CircleFit` (A's `PseudoCircle`) / `KnownAngle` (`MeasureMath.RotationCenter3D`, rotation from the vision
  TX~TZ change, sign `VisionRotationSign` = −1 derived from FindPivot's plane mapping and checked against `RotationCenter2D`). Simulation
  (±2.8°, 0.1 µm XY noise): CircleFit's centre error ≈ the radius itself (the 5.6° arc is nearly straight) - the likely cause of the
  frequent PTX pivot divergence; KnownAngle 1.5-3.6 µm median. Not run on hardware.
- **Temporary pivot-method comparison (2026-12-26, user: data to show a senior developer which prism pivot method is more accurate; delete after the
  decision):** [피벗 방식 비교] in the Scan row (axis from the pivot combo: P45/PTX/전체) → `ComparePrismPivotMethodsAsync`. Test 1: 5 searches per method,
  alternating, same start pivot, then a ±3° sweep measuring how far the mark really moves (uses neither method). Test 2: pivot X deliberately off by
  0/50/100/200/300 µm, both methods on the same 5 points. Saved pivots untouched. Output `C:\ValidationStage\Result\PivotCompare\PivotCompare_*_Summary.csv` /
  `_Raw.csv` (also on abort). To delete: `ValidationSystem.PivotCompare.cs`, `F_Main.PivotCompare.cs`, both csproj entries, the `_pivotCompareObserver` line in
  `FindPrismPivotAsync`, `InitPivotCompare()` in F_Main (grep `PivotCompare`). The package script doesn't exclude it. Calculation/csv checked with simulated data only.
- **P45 comparison result (hardware, 2026-12-28; PTX not run yet):** KnownAngle 5/5 found, really 10-11 µm off the rotation axis (from commanded angle and mark movement);
  CircleFit "passed" 4/5 but was really 155-409 µm off, and passed all deliberate 50/100 µm offsets. The csv's "찾은 피벗끼리 가장 먼 거리" includes the harmless along-axis part.
- **OQC measurement (2026-12-28, user request, internal only - not in README/manual/API xml):** `ValidationSystem.Oqc.cs` (`RunOqcAsync(params Axis[])`) +
  `F_Main.Oqc.cs` (combo + [OQC 측정] created in `OnShown`; no reference in other sample files; `Build-Package.ps1` drops `*Oqc*` files and throws on leftovers).
  Spec = the user's OQC table: X, Y ±1700, Z ±1400 µm / 10; TX, TY, TZ ±180 arcmin / 1; 10 probe readings per point (50 ms apart), then R_C@10. Same moves as Scan
  (shared `SweepAxisAsync`), CSHorg + probe zero before each axis, always hexapod 0 (`ScanTiltZeroMode` ignored), with any rotation axis the TX, TY, TZ
  pivots + Fid Org are re-found and saved at the start (`RefreshOqcPivotsAsync`, 2026-12-29).
  User decisions: 산포 = max over points of the 10-reading stdev (n-1; mean also saved), crosstalk = max - min of the per-point means, vision frames without a mark are left
  blank and the run continues (a vision comm error still fails). Output `C:\ValidationStage\Result\OQC`: per axis `_Vision.csv` (Scan columns + Target, Reading) and
  `_Probe.csv` (no vision/error columns, for submission), plus `_Summary.csv` in the table's layout (angles in arcsec); aborted axes are saved as `_INCOMPLETE`.
  **First hardware run (2026-12-28 16:48, all axes, before the pivot refresh):** used the saved pivots, which no longer matched the mark (off by ~78 µm for TX, ~175 for TY and
  TZ, from the vision data; TY's looked like the 12-24 value) -> mark Z moved 8 µm on TX, 18 µm on TY. Not explained by the pivot: angle crosstalk TX->TZ 49", TY->TX 52",
  TZ->TY 31", and the pZ curvature (~2 µm). The pivot refresh itself is not run on hardware yet.
- **PTX comparison result (hardware, 2026-12-28):** both 5/5 found; mark movement KnownAngle 1.06 µm, CircleFit 2.33 µm (it just accepted the start pivot);
  CircleFit passed all deliberate 50 µm offsets, KnownAngle none.
- **Probe recording at rest (2026-12-29, user request, test only, internal only):** `ValidationSystem.OqcProbeRecord.cs` (`RecordProbesAtRestAsync`) + `F_Main.OqcProbeRecord.cs`
  ([정지 프로브 기록], added by `F_Main.Oqc.cs`; the "Oqc" in the names keeps it out of the vendor package). Moves nothing, needs only the probe connected: 3 min, every 100 ms, 7 probes
  (zeroed, before tilt correction) + pTX/pTY/pTZ (arcsec) -> `ProbeRecord_*_Raw.csv` / `_Summary.csv` (stdev, max - min, strongest period) in the OQC folder. Why: the 12-28 OQC data shows pTZ
  oscillating with a ~14 s period (~1.2" wide) whatever axis moves, cause unknown. Calculation checked with synthetic data; not run on hardware.
- Removing PivotCompare also removes its `_measurePanel.Height += 24`, which the OQC row still needs.

### Vision correction (sample, added 2026-10-12; the TCP client moved into the DLL as `Vision` on 2026-12-23)

`_system.Vision` (was `ValidationStage/Vision/VisionClient.cs`) + the vision row in the speed panel (IP:port box, [연결]/[해제], [비전 보정]).
Talks to the CSH vision program with the protocol of `C:\Users\PC5\Documents\CSHEmulator\CSHProtocolSample`
(`CSHClient`/`CSHServer`; the server there is a usable emulator on port 5000): send `R_C@1\r\n` (continuous inspection =
grab without waiting for a trigger; changed from `R_S@1` 2026-11-30, user: R_S needs a hardware trigger — the vision replies
`A_S@` then the same `A_R`, see A's `F_Manage.StartContinuousTest`), receive
`A_R@<n>@` + 44-byte header + 9 (or 17 = Pseudo OMM) `double[n]` arrays + `@\r\n`. User decisions: the correction itself is **sample only** (the client moved into the DLL 2026-12-23, user-approved, for Pivot/Scan);
correction frame count fixed at 1; use **TX/TY/TZ** (not COMP_TX..); array order follows the vision's OIS option
(`Vision.OisOption`: true = X,Y,Z, COMP_TX..TZ, TX..TZ; false = X,Y,Z, TX..TZ, COMP_TX..TZ). **The real vision
program uses `false`** (set by the user 2026-10-12 after TX/TY/TZ came out wrong with `true`, the emulator's default;
the emulator's frame 0 is all zeros, so it can't show this). [비전 보정] logs the offset and immediately moves
**relative** (stage X,Y,Z + hexapod TX,TY,TZ in parallel, via the device `MoveAsync(..., false)`); units µm/arcmin.
Move = offset × `F_Main.VisionCorrectionSign` (default −1 for all axes; sign checked by the user on hardware).
Error values (2026-11-30, from `16.CSH030EX_4Line\Code\Source\F_Main.cs`'s A_R writer, sent unscaled): **99999** = mark
not found (axis value 0), **88888** = trigger not received (missing frame) — if any of X..TZ equals one, [비전 보정] logs +
MessageBox and doesn't move. Timeout (10 s)/comm errors disconnect (to keep request/reply in step). Host saved to `VisionHost.txt`. Works with the
real vision program (user, 2026-10-12).

### UI manuals (`Doc/`, 2026-10-12)

`Doc/ValidationStage_메뉴얼.docx` (the user later merged/edited the two original manuals into this one): vendor-facing UI manual, with
screenshots of the real connected UI and numbered red callouts per area (A stage, B hexapod, C speed/stop/vision,
D probe, E log, plus the coordinate-system and 3D windows). The user decided the vision correction and the
coordinate-system window **are** part of what the vendor gets. Generated without Word (none on this PC): a C# raw
WordprocessingML writer compiled with VS's Roslyn `csc`; screenshots taken by driving the app through UI Automation
(connect buttons only). The generator was not kept in the repo — if the UI changes, the docs must be redone.
**The company logo in the page header (added by the user 2026-11-23) must stay in every future version** (user): first-page
`header2.xml` (`titlePg`) and default `header1.xml`, both `media/image1.png`, 991235x367665 EMU, right-aligned. So the screenshots are now
`image2`-`image11` (older notes below count from image1 = main screen); resolve images through `document.xml.rels`, don't assume names.
The file is now saved by WPS.
Since the user edits the manual by hand, later UI changes are patched in place (2026-10-27, stage home-direction
combos): only the affected images (`word/media/image1.png` main screen, `image2.png` stage callouts) and table rows in
`word/document.xml` were replaced inside the zip — new pixels pasted from a fresh unconnected screenshot (area A tint
in image1 = 0.8417·in + (34, 6, 10)), callouts redrawn in the same style. Don't regenerate the whole document.
2026-11-13 patch (모터 방향, 스테이지 [원점] column, 소프트 리밋, 연결 필요 popup): image1–3 were re-shot from a harness
that loads `ValidationStage.exe` by reflection, fakes the "connected" texts/grid/log, and grabs the screen (image1 = DWM
window rect on a 1400×820 black canvas at x+7, area boxes A–E: 3px border + 40/255 tint of the border colour, letter badges;
image2/3/9/10 = capture + 15px white margin, 2px red (220,30,30) boxes with numbered badges on the top-left corner). Stage
and hexapod tables were renumbered ①–⑮; sections 6 (모터 방향 창, image9) and 7 (소프트 리밋 창, image10) were added with
TOC lines, and `settings.xml` got `updateFields` so Word refreshes the TOC page numbers on open. The harness was not kept.
2026-11-23 patch (전체 시스템 초기화, 측정 원점 저장, 보정값 column, 18 bit, locked direction combos): image1/2/4/5/9 re-shot
the same way (same styles); 3.1/3.3/3.4/6 tables rebuilt (3.3 now ①–⑧, 3.4 ①–⑭); new notes: red "방향 설정 변경 금지
(프로브 및 하드웨어 손상 위험)" in section 2 (user asked that the docs state changing motor/home direction can damage the
probe and hardware), red note after the 3.1 table, blue "[전체 시스템 초기화] 동작"/"측정 원점 저장" + red 주의 in 3.3, blue
"해상도" in 3.4; section 6 주의 rewritten. Section 3 heading now uses `pageBreakBefore` instead of a page-break paragraph
(section 2 grew, which left a blank page). Rendered via Word COM → PDF to check. The tilt-correction XML is deliberately
not mentioned (coefficients aren't exposed to the vendor).
2026-11-23 patch 2 (user approved the draft first): new last chapter **"8. 주요 메서드"** (8.1-8.8: method / function / arguments / return tables + example code,
compiled against the DLL; no tilt measurement, no probe label setter, no direction setters - user decisions), 3.4 probe table ①–⑫ (single corrected value, no
[읽기]), chapter 6 (file value vs controller value, "설정 불일치" callout, image shrunk to 3100000 EMU wide), chapter 7 starts with `pageBreakBefore`. Images
re-shot/patched: image2, image3 (home direction combos now - / + / +), image6, image10. Word/WPS COM isn't usable on this PC (80040154), so it was checked
with a throwaway WPF layout program only. The user then edited chapter 8 (wording "반환", page breaks) and refreshed the TOC in WPS (23 pages);
build on the current file, don't regenerate chapter 8.

## Status / what's not yet verified

**2026-10-12: the user reports that all hardware functions have been verified on the real equipment** (incl. the
DLL-split device classes, hexapod reference and IP scan, stage homing, probe read/scan). The notes below and the
"not yet verified" remarks elsewhere in this file predate that and are kept for history.

Build and UI smoke-tested (compiles clean, launches, screenshot-verified layout) **without real hardware attached**.
The DLL split (2026-10-06) was checked the same way plus a PowerShell `Add-Type` smoke test of the DLL with nothing
connected (failed hexapod connect → `LastError` + logs, probe `NotConnected`, language switch); **the refactored
device classes have not run against hardware yet** — re-check connect/jog/move/stop/reference/probe read after it.
Not yet verified against physical equipment:
- MMT stage over Ethernet (connect/`st0`/`ips` polling only checked read-only so far), PI hexapod over a real host/IP — jog direction, step size, speed levels, absolute
  move and home save/move. (A's hexapod IP is `169.254.3.106`.) Connection settings persist the same way: after a
  **successful** `ConnectStage`/`ConnectHexapod`, the port/host is saved to `StageHost.txt`/`HexapodHost.txt` and
  pre-filled on the next launch (defaults `192.168.0.123` / `127.0.0.1`).
- Solartron Orbit3 controller + actual DP10/DP20 modules — Connect/Scan/NotifyAddModule/Zero end-to-end.

When testing against real hardware turns up a wrong assumption (e.g. jog direction sign, a unit label), fix it in
the DLL class it actually belongs to (`MotorizedStage`/`Hexapod` for motion, `Probe` for probe), not by papering
over it in `F_Main`.
