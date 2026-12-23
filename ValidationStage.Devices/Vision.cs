using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using static ValidationStage.Devices.Messages;

namespace ValidationStage.Devices
{
    /// <summary>
    /// 비전(CSH) 프로그램과의 TCP 통신. "R_C@프레임수" 를 보내고 A_R 응답에서 프레임별 검출값을 꺼낸다.
    /// 프로토콜: 요청 "R_C@&lt;frameCount&gt;\r\n" (트리거 없이 바로 연속 그랩) /
    /// 응답 "A_R@&lt;frameCount&gt;@" + Binary + "@\r\n", Binary = 44 byte Header + double[frameCount] 배열 9개 (Pseudo OMM 이면 17개, Little Endian).
    /// 배열 순서: X, Y, Z, TX, TY, TZ, Prism TX, Prism TY, Prism TZ (비전 OIS 옵션 꺼짐 기준).
    /// 실패하면 null/false 를 돌려주고 원인은 <see cref="LastError"/> 에 남긴다. 통신 오류/시간 초과면 연결을 끊는다 (요청/응답 순서가 어긋나지 않게).
    /// 보통 <see cref="ValidationSystem.ConnectVisionAsync"/> 로 연결한다 (주소 저장).
    /// </summary>
    public class Vision
    {
        /// <summary>포트를 생략했을 때 쓰는 포트</summary>
        public const int DefaultPort = 5000;

        /// <summary>비전이 축 값 대신 보내는 오류값: 마크 검출 실패</summary>
        public const double MarkNotFoundValue = 99999.0;

        /// <summary>비전이 축 값 대신 보내는 오류값: 트리거 미수신 (프레임 누락)</summary>
        public const double MissingFrameValue = 88888.0;

        // 비전 쪽 OIS 옵션과 같아야 한다 (배열 순서가 바뀐다).
        //   true : X,Y,Z, COMP(Prism)_TX,TY,TZ, TX,TY,TZ
        //   false: X,Y,Z, TX,TY,TZ, COMP(Prism)_TX,TY,TZ   <- 실제 비전 프로그램 설정 (2026-10-12 확인)
        private const bool OisOption = false;

        // 응답 대기 시간 = 기본 + 프레임당 (100 프레임이면 15초)
        private const int ReplyTimeoutBaseMs = 10000;
        private const int ReplyTimeoutPerFrameMs = 50;
        private const int HeaderSize = 44;

        private readonly LogBuffer _log = new LogBuffer("Vision");
        private readonly DeviceErrors _errors;
        private readonly object _requestLock = new object();

        private TcpClient _tcp;
        private NetworkStream _stream;

        /// <summary>비전 통신 객체를 만든다 (연결은 하지 않는다).</summary>
        public Vision()
        {
            _errors = new DeviceErrors(_log);
        }

        /// <summary>연결 여부</summary>
        public bool IsConnected => _tcp != null && _tcp.Connected;

        /// <summary>마지막으로 실패한 명령의 원인 (없으면 null)</summary>
        public DeviceError LastError => _errors.Last;

        /// <summary>쌓인 로그를 꺼낸다 (꺼낸 로그는 지워진다). <see cref="ValidationSystem.GetLogs"/> 를 쓰면 부르지 않는다.</summary>
        public List<LogEntry> GetLogs()
        {
            return _log.Drain();
        }

        /// <summary>비전 프로그램에 접속한다.</summary>
        /// <param name="host">"ip" 또는 "ip:port" (포트 생략 시 <see cref="DefaultPort"/>)</param>
        public async Task<bool> ConnectAsync(string host)
        {
            Disconnect();
            try
            {
                host = (host ?? "").Trim();
                string ip = host;
                int port = DefaultPort;
                int colon = host.LastIndexOf(':');
                if (colon > 0)
                {
                    ip = host.Substring(0, colon);
                    if (!int.TryParse(host.Substring(colon + 1), out port))
                    {
                        throw new DeviceException(T($"포트 번호가 잘못되었습니다: {host}", $"Invalid port: {host}"));
                    }
                }
                var tcp = new TcpClient { NoDelay = true };
                await tcp.ConnectAsync(ip, port);
                _tcp = tcp;
                _stream = tcp.GetStream();
                _log.Add(T($"연결됨 ({ip}:{port})", $"Connected ({ip}:{port})"));
                return true;
            }
            catch (Exception ex)
            {
                Disconnect();
                _errors.Fail(T("연결 실패: ", "Connect failed: ") + ex.Message);
                return false;
            }
        }

        /// <summary>연결 해제</summary>
        public void Disconnect()
        {
            try { _stream?.Close(); } catch { }
            try { _tcp?.Close(); } catch { }
            _stream = null;
            _tcp = null;
        }

        /// <summary>
        /// "R_C@frameCount" 를 보내고 A_R 응답을 받아 프레임별 값을 돌려준다 (백그라운드 실행). 실패하면 null.
        /// 비전이 보낸 오류값(<see cref="MarkNotFoundValue"/>, <see cref="MissingFrameValue"/>)은 그대로 들어 있다.
        /// </summary>
        /// <param name="frameCount">연속 그랩할 프레임 수 (1 이상)</param>
        public Task<VisionResult> MeasureAsync(int frameCount = 1)
        {
            return Task.Run(() =>
            {
                lock (_requestLock)
                {
                    try
                    {
                        if (frameCount < 1)
                        {
                            throw new DeviceException(T("프레임 수는 1 이상이어야 합니다", "Frame count must be at least 1"));
                        }
                        if (!IsConnected)
                        {
                            throw new DeviceException(T("비전이 연결되어 있지 않습니다", "Vision not connected"));
                        }
                        int timeoutMs = ReplyTimeoutBaseMs + ReplyTimeoutPerFrameMs * frameCount;
                        _stream.ReadTimeout = timeoutMs;

                        // 이전에 늦게 도착한 응답이 남아 있으면 버린다.
                        var buffer = new byte[65536];
                        while (_stream.DataAvailable)
                        {
                            _stream.Read(buffer, 0, buffer.Length);
                        }

                        byte[] request = Encoding.ASCII.GetBytes($"R_C@{frameCount}\r\n");
                        _stream.Write(request, 0, request.Length);

                        var received = new List<byte>();
                        while (true)
                        {
                            int read;
                            try
                            {
                                read = _stream.Read(buffer, 0, buffer.Length);   // ReadTimeout 이 지나면 IOException
                            }
                            catch (IOException ex) when (ex.InnerException is SocketException se && se.SocketErrorCode == SocketError.TimedOut)
                            {
                                throw new DeviceException(T($"A_R 응답 없음 ({timeoutMs / 1000}초)", $"No A_R reply ({timeoutMs / 1000} s)"));
                            }
                            if (read == 0)
                            {
                                throw new DeviceException(T("비전 프로그램이 연결을 끊었습니다", "The vision program closed the connection"));
                            }
                            received.AddRange(buffer.Take(read));
                            VisionResult result = TryParseAR(received.ToArray());
                            if (result != null)
                            {
                                return result;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Disconnect();
                        _errors.Fail(ex);
                        return null;
                    }
                }
            });
        }

        /// <summary>
        /// 받은 데이터에서 완성된 A_R 한 개를 찾는다. 아직 덜 받았으면 null.
        /// A_R 앞에 다른 응답(A_S 등)이 섞여 있으면 무시한다. Binary 안에 0D 0A 가 있을 수 있어서 CRLF 가 아니라 길이로 끝을 찾는다.
        /// 프레임 수는 "A_R@n@" 의 n 으로 먼저 보고, 맞지 않으면 Header 의 FrameCount 로 본다 (비전은 실제 그랩 수를 n 에 넣고 배열은 요청 수만큼 보낼 수 있음).
        /// </summary>
        private static VisionResult TryParseAR(byte[] data)
        {
            int start = IndexOf(data, Encoding.ASCII.GetBytes("A_R@"), 0);
            if (start < 0)
            {
                return null;
            }
            int at2 = Array.IndexOf(data, (byte)'@', start + 4);
            if (at2 < 0)
            {
                return null;
            }
            string countText = Encoding.ASCII.GetString(data, start + 4, at2 - (start + 4));
            if (!int.TryParse(countText, out int textCount) || textCount < 0)
            {
                throw new DeviceException(T("A_R 프레임 수 해석 실패: ", "A_R frame count parse failed: ") + countText);
            }
            int dataStart = at2 + 1;
            if (data.Length < dataStart + HeaderSize)
            {
                return null;
            }
            int headerCount = BitConverter.ToInt32(data, dataStart + 8);

            int longest = 0;
            foreach (int frameCount in new[] { textCount, headerCount }.Where(n => n > 0).Distinct())
            {
                foreach (int arrayCount in new[] { 9, 17 })   // 일반 9개 / Pseudo OMM 17개
                {
                    int tail = dataStart + HeaderSize + frameCount * sizeof(double) * arrayCount;
                    longest = Math.Max(longest, tail + 3);
                    if (data.Length >= tail + 3 && data[tail] == '@' && data[tail + 1] == '\r' && data[tail + 2] == '\n')
                    {
                        double[] Column(int k)
                        {
                            var values = new double[frameCount];
                            int offset = dataStart + HeaderSize + k * frameCount * sizeof(double);
                            for (int i = 0; i < frameCount; i++)
                            {
                                values[i] = BitConverter.ToDouble(data, offset + i * sizeof(double));
                            }
                            return values;
                        }
                        int tilt = OisOption ? 6 : 3;
                        int prism = OisOption ? 3 : 6;
                        return new VisionResult(frameCount, Column(0), Column(1), Column(2), Column(tilt), Column(tilt + 1), Column(tilt + 2),
                            Column(prism), Column(prism + 1), Column(prism + 2));
                    }
                }
            }
            if (longest > 0 && data.Length >= longest)
            {
                throw new DeviceException(T("A_R 형식 오류 (끝 표시 @\\r\\n 없음)", "Invalid A_R format (no @\\r\\n tail)"));
            }
            return null;
        }

        private static int IndexOf(byte[] data, byte[] pattern, int start)
        {
            for (int i = start; i <= data.Length - pattern.Length; i++)
            {
                int j = 0;
                while (j < pattern.Length && data[i + j] == pattern[j])
                {
                    j++;
                }
                if (j == pattern.Length)
                {
                    return i;
                }
            }
            return -1;
        }
    }

    /// <summary>
    /// 비전 측정 결과 (A_R 한 번). 배열은 프레임 순서, 길이 = <see cref="FrameCount"/>.
    /// 단위: X, Y, Z = µm / TX, TY, TZ, Prism* = arcmin (비전이 보낸 값 그대로).
    /// </summary>
    public class VisionResult
    {
        /// <summary>프레임 수</summary>
        public int FrameCount { get; }
        /// <summary>X (µm)</summary>
        public double[] X { get; }
        /// <summary>Y (µm)</summary>
        public double[] Y { get; }
        /// <summary>Z (µm)</summary>
        public double[] Z { get; }
        /// <summary>TX (arcmin)</summary>
        public double[] TX { get; }
        /// <summary>TY (arcmin)</summary>
        public double[] TY { get; }
        /// <summary>TZ (arcmin)</summary>
        public double[] TZ { get; }
        /// <summary>45° 프리즘 좌표계 TX (arcmin, 비전이 보정까지 해서 보낸 값)</summary>
        public double[] PrismTX { get; }
        /// <summary>45° 프리즘 좌표계 TY (arcmin)</summary>
        public double[] PrismTY { get; }
        /// <summary>45° 프리즘 좌표계 TZ (arcmin)</summary>
        public double[] PrismTZ { get; }

        internal VisionResult(int frameCount, double[] x, double[] y, double[] z, double[] tx, double[] ty, double[] tz,
            double[] prismTX, double[] prismTY, double[] prismTZ)
        {
            FrameCount = frameCount;
            X = x; Y = y; Z = z; TX = tx; TY = ty; TZ = tz;
            PrismTX = prismTX; PrismTY = prismTY; PrismTZ = prismTZ;
        }

        /// <summary>프레임 i 의 X, Y, Z, TX, TY, TZ 중 오류값(<see cref="Vision.MarkNotFoundValue"/>/<see cref="Vision.MissingFrameValue"/>)이 있으면 그 값, 없으면 null.</summary>
        public double? ErrorValueAt(int i)
        {
            foreach (double v in new[] { X[i], Y[i], Z[i], TX[i], TY[i], TZ[i] })
            {
                if (v == Vision.MarkNotFoundValue || v == Vision.MissingFrameValue)
                {
                    return v;
                }
            }
            return null;
        }
    }
}
