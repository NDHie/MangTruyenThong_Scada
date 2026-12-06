using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Text;
using MangTruyenThong.Models;
using MangTruyenThong.Utils;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Dịch vụ xử lý ngoại vi RMT cho một kênh RS-485 duy nhất (Half-Duplex) với khả năng Auto-Baudrate.
    /// Tích hợp gom khung theo khoảng lặng 4ms, nhận diện tốc độ Baud tự động (3 khung ổn định),
    /// giải mã xung bằng thuật toán Phase-Locked và phân loại lệnh Master (Request) vs Slave (Response) qua ModbusRtuParserService.
    /// </summary>
    public class Rs485RmtService : IRs485RmtService, IDisposable
    {
        /// <summary>
        /// Hệ số quy đổi đơn vị ngoại vi RMT của ESP32: 1 TICK = 0.25 micro-giây (µs).
        /// Phù hợp chuẩn reference DemoAppWPF (TICK_SCALE_US = 0.25f).
        /// </summary>
        public const float TickScaleUs = 0.25f;

        private readonly IModbusRtuParserService _modbusParser;
        private readonly object _lock = new();
        private readonly List<byte> _rxBuffer = new();
        private readonly List<int> _currentFrameDurations = new();
        private readonly List<byte> _currentFrameLevels = new();

        private SerialPort? _serialPort;
        private int _candidateBaudrate = 0;
        private int _consecutiveMatchCount = 0;

        /// <summary>
        /// Tốc độ Baudrate hiện tại đang được cấu hình trên bộ lọc RMT của vi điều khiển ESP32
        /// </summary>
        public int CurrentBaudrate { get; set; } = 115200;

        /// <summary>
        /// Chỉ hiển thị khung tin có lỗi CRC (Filter Error Only)
        /// </summary>
        public bool IsFilterErrorOnly { get; set; } = false;

        private bool _isFilterDataChange = false;

        /// <summary>
        /// Chỉ hiển thị khung tin có dữ liệu thay đổi (Filter Data Change)
        /// </summary>
        public bool IsFilterDataChange
        {
            get => _isFilterDataChange;
            set
            {
                if (_isFilterDataChange != value)
                {
                    _isFilterDataChange = value;
                    _lastMasterBytes = null;
                    _lastSlaveBytes = null;
                }
            }
        }

        // Lưu khung tin trước cho filter Data Change (theo hướng Master/Slave)
        private byte[]? _lastMasterBytes;
        private byte[]? _lastSlaveBytes;

        // Nhận diện Echo 8 byte của hàm ghi đơn Modbus RTU (FC 0x05 / 0x06)
        private byte[]? _lastWriteRequestBytes;
        private long _lastWriteRequestTick64;
        private bool _lastWriteWasMaster;

        // Chống trùng khung: cùng một khung vật lý có thể về qua 2 đường (kênh 2/3 trực tiếp
        // + kênh 0/1 rò rỉ reclassify từ PulseDecoderService). Bản sao đến trong cùng snapshot
        // (vài ms), còn chu kỳ poll Modbus thực tế >= vài trăm ms -> chỉ drop đúng bản sao.
        private byte[]? _lastEmittedBytes;
        private long _lastEmittedTick64;
        private const long DedupWindowMs = 5;

        /// <summary>
        /// Hệ số zoom waveform theo baudrate (giống reference: scale theo baud)
        /// </summary>
        public float WaveformZoomScale { get; set; } = 0.14f;

        /// <summary>
        /// Sự kiện kích hoạt khi giải mã thành công một khung tin Modbus RTU từ luồng xung RMT
        /// </summary>
        public event EventHandler<Rs485RmtFrame>? FrameDecoded;

        /// <summary>
        /// Sự kiện kích hoạt khi tốc độ mạng thay đổi và ổn định sau 3 khung liên tiếp
        /// </summary>
        public event EventHandler<int>? AutoBaudrateChanged;

        /// <summary>
        /// Sự kiện phát thông báo nhật ký hệ thống
        /// </summary>
        public event Action<string>? SystemLogEmitted;

        public Rs485RmtService(IModbusRtuParserService? modbusParser = null)
        {
            _modbusParser = modbusParser ?? new ModbusRtuParserService();
            // Không dùng _idleTimer 4.5ms (luồng 0xA5 tự framing bằng header+CRC)
        }

        #region 1. Nhận Dữ Liệu & Gom Khung (Framing)

        /// <summary>
        /// Gắn cổng SerialPort để tự động nhận luồng byte từ cổng COM (mặc định 921600 bps) hoặc gửi lệnh SET xuống ESP32
        /// </summary>
        public void AttachSerialPort(SerialPort serialPort, bool listenDataReceived = false)
        {
            DetachSerialPort();
            _serialPort = serialPort;
            if (listenDataReceived && _serialPort != null)
            {
                _serialPort.DataReceived += OnSerialPortDataReceived;
            }
        }

        /// <summary>
        /// Gỡ kết nối cổng SerialPort
        /// </summary>
        public void DetachSerialPort()
        {
            if (_serialPort != null)
            {
                try
                {
                    _serialPort.DataReceived -= OnSerialPortDataReceived;
                }
                catch { }
                _serialPort = null;
            }
        }

        private void OnSerialPortDataReceived(object sender, System.IO.Ports.SerialDataReceivedEventArgs e)
        {
            if (_serialPort == null || !_serialPort.IsOpen) return;

            try
            {
                int bytesToRead = _serialPort.BytesToRead;
                if (bytesToRead <= 0) return;

                byte[] chunk = new byte[bytesToRead];
                int read = _serialPort.Read(chunk, 0, bytesToRead);
                if (read > 0)
                {
                    if (read < bytesToRead)
                    {
                        Array.Resize(ref chunk, read);
                    }
                    PushData(chunk);
                }
            }
            catch (Exception ex)
            {
                SystemLogEmitted?.Invoke($"[RS-485 RMT LỖI COM] {ex.Message}");
            }
        }

        /// <summary>
        /// Nạp luồng byte thô trực tiếp vào bộ đệm gom khung (legacy path: delimiter 0xFFFF).
        /// Không dùng trong luồng 0xA5 hiện tại (listenDataReceived=false).
        /// </summary>
        public void PushData(byte[] incomingBytes)
        {
            if (incomingBytes == null || incomingBytes.Length == 0) return;

            lock (_lock)
            {
                _rxBuffer.AddRange(incomingBytes);

                int i = 0;
                while (i <= _rxBuffer.Count - 2)
                {
                    ushort val = (ushort)(_rxBuffer[i] | (_rxBuffer[i + 1] << 8));
                    i += 2;

                    if (val == 0xFFFF)
                    {
                        FinalizeCurrentFrame();
                        continue;
                    }

                    int durTicks = val & 0x7FFF;
                    byte lvl = (byte)((val >> 15) & 0x01);

                    int dur = (int)Math.Round(durTicks * TickScaleUs);

                    if (dur >= 4000)
                    {
                        FinalizeCurrentFrame();
                        continue;
                    }

                    if (dur > 0)
                    {
                        _currentFrameDurations.Add(dur);
                        _currentFrameLevels.Add(lvl);
                    }
                }

                if (i > 0)
                {
                    _rxBuffer.RemoveRange(0, i);
                }
            }
        }

        /// <summary>
        /// Cắt và hoàn thiện khung tin (legacy path)
        /// </summary>
        private void FinalizeCurrentFrame()
        {
            if (_currentFrameDurations.Count == 0) return;

            var durationsCopy = new List<int>(_currentFrameDurations);
            var levelsCopy = new List<byte>(_currentFrameLevels);

            _currentFrameDurations.Clear();
            _currentFrameLevels.Clear();

            ProcessPulseFrame(durationsCopy, levelsCopy);
        }

        #endregion

        /// <summary>
        /// Nạp trực tiếp một khung xung RMT đã được gom hoàn chỉnh (từ bộ tách kênh 0xA5, kênh RS-485 2/3).
        /// Dùng khi ESP32 đóng gói khung theo chuẩn [0xA5][kênh][len][payload][CRC] thay vì luồng 0xFF delimiter.
        /// Mảng durations ở đơn vị TICK (1 tick = 0.25µs) — xem IRs485RmtService.PushPulseFrame.
        /// </summary>
        public void PushPulseFrame(List<int> durations, List<byte> levels)
        {
            if (durations == null || levels == null || durations.Count == 0 || levels.Count == 0) return;

            ProcessPulseFrame(new List<int>(durations), new List<byte>(levels));
        }

        #region 2. Auto-Baudrate Detection (Tự Động Nhận Diện Tốc Độ)

        /// <summary>
        /// Nhận diện Baudrate từ danh sách Durations (TICK).
        /// Gom cụm xung 1-bit theo các dải tốc độ chuẩn công nghiệp (giống reference DemoAppWPF,
        /// thresholds chuyển từ µs sang tick: 1 µs = 4 tick).
        /// 115200: tick 26-46 (µs 6.5-11.5) | 57600: tick 56-84 | 38400: tick 88-128 |
        /// 19200: tick 176-248 | 9600: tick 352-480.
        /// BitTime trả về bằng TICK (giống reference: bitTimeTicks = 4000000 / baud).
        /// </summary>
        public int DetectBaudrate(List<int> durations, out float bitTime)
        {
            bitTime = 416.6667f; // 9600 baud = 104.17µs = 416.67 tick
            if (durations == null || durations.Count == 0)
            {
                return CurrentBaudrate;
            }

            // Lọc các xung có độ dài hợp lệ (>= 16 tick tương đương 4µs và < 16000 tick tương đương 4000µs)
            var validDurations = durations.Where(d => d >= 16 && d < 16000).ToList();
            if (validDurations.Count == 0)
            {
                bitTime = 1_000_000.0f / (CurrentBaudrate * TickScaleUs);
                return CurrentBaudrate;
            }

            // Gom cụm xung 1-bit theo các dải tốc độ chuẩn công nghiệp (giống reference, đơn vị tick)
            var cluster115200 = validDurations.Where(d => d >= 26 && d <= 46).ToList();    // T_bit chuẩn: 34.72 tick
            var cluster57600  = validDurations.Where(d => d >= 56 && d <= 84).ToList();    // T_bit chuẩn: 69.44 tick
            var cluster38400  = validDurations.Where(d => d >= 88 && d <= 128).ToList();   // T_bit chuẩn: 104.17 tick
            var cluster19200  = validDurations.Where(d => d >= 176 && d <= 248).ToList();  // T_bit chuẩn: 208.33 tick
            var cluster9600   = validDurations.Where(d => d >= 352 && d <= 480).ToList();  // T_bit chuẩn: 416.67 tick

            int detectedBaud = CurrentBaudrate;

            // Ngưỡng đếm giống reference: >= 4 xung (115k/57k/38k), >= 3 xung (19k/9600)
            if (cluster115200.Count >= 4)
            {
                detectedBaud = 115200;
                bitTime = 4_000_000.0f / 115200.0f;
            }
            else if (cluster57600.Count >= 4)
            {
                detectedBaud = 57600;
                bitTime = 4_000_000.0f / 57600.0f;
            }
            else if (cluster38400.Count >= 4)
            {
                detectedBaud = 38400;
                bitTime = 4_000_000.0f / 38400.0f;
            }
            else if (cluster19200.Count >= 3)
            {
                detectedBaud = 19200;
                bitTime = 4_000_000.0f / 19200.0f;
            }
            else if (cluster9600.Count >= 3)
            {
                detectedBaud = 9600;
                bitTime = 4_000_000.0f / 9600.0f;
            }
            else
            {
                // Dự phòng: Lấy tỷ lệ gần nhất theo xung hẹp nhất (minDur)
                float minDur = validDurations.Min();
                if (minDur <= 48) { detectedBaud = 115200; bitTime = 4_000_000.0f / 115200.0f; }      // <= 12µs = 48 tick
                else if (minDur <= 84) { detectedBaud = 57600; bitTime = 4_000_000.0f / 57600.0f; }   // <= 21µs = 84 tick
                else if (minDur <= 140) { detectedBaud = 38400; bitTime = 4_000_000.0f / 38400.0f; }  // <= 35µs = 140 tick
                else if (minDur <= 260) { detectedBaud = 19200; bitTime = 4_000_000.0f / 19200.0f; }  // <= 65µs = 260 tick
                else { detectedBaud = 9600; bitTime = 4_000_000.0f / 9600.0f; }
            }

            return detectedBaud;
        }

        /// <summary>
        /// Kiểm tra và phản hồi thay đổi Baudrate:
        /// So sánh với biến CurrentBaudrate. Nếu phát hiện Baudrate mạng thay đổi và ổn định sau 3 khung liên tiếp,
        /// gọi lệnh SerialPort.Write("SET:{baud}\n") xuống ESP32 để tự động cập nhật bộ lọc RMT.
        /// </summary>
        private void CheckAndUpdateHardwareBaudrate(int detectedBaud)
        {
            if (detectedBaud != CurrentBaudrate && detectedBaud > 0)
            {
                if (detectedBaud == _candidateBaudrate)
                {
                    _consecutiveMatchCount++;
                    if (_consecutiveMatchCount >= 3)
                    {
                        int oldBaud = CurrentBaudrate;
                        CurrentBaudrate = detectedBaud;
                        _candidateBaudrate = 0;
                        _consecutiveMatchCount = 0;

                        // Gọi lệnh gửi xuống ESP32
                        bool sent = SendBaudrateCommand(CurrentBaudrate);

                        AutoBaudrateChanged?.Invoke(this, CurrentBaudrate);
                        SystemLogEmitted?.Invoke($"[AUTO-BAUDRATE] Tốc độ mạng RS-485 thay đổi từ {oldBaud} -> {CurrentBaudrate} bps (ổn định 3 khung liên tiếp). {(sent ? "Đã gửi lệnh SET:" + CurrentBaudrate + "\\n xuống ESP32." : "Chưa kết nối COM vật lý.")}");
                    }
                }
                else
                {
                    _candidateBaudrate = detectedBaud;
                    _consecutiveMatchCount = 1;
                }
            }
            else
            {
                // Tốc độ trùng khớp với CurrentBaudrate -> Reset bộ đếm candidate
                _candidateBaudrate = 0;
                _consecutiveMatchCount = 0;
            }
        }

        /// <summary>
        /// Gửi chuỗi lệnh ASCII "SET:{baud}\n" qua SerialPort.Write() xuống vi điều khiển ESP32
        /// </summary>
        public bool SendBaudrateCommand(int baud)
        {
            if (_serialPort != null && _serialPort.IsOpen)
            {
                try
                {
                    string command = $"SET:{baud}\n";
                    byte[] bytes = Encoding.ASCII.GetBytes(command);
                    _serialPort.Write(bytes, 0, bytes.Length);
                    return true;
                }
                catch (Exception ex)
                {
                    SystemLogEmitted?.Invoke($"[AUTO-BAUDRATE LỖI WRITE] {ex.Message}");
                    return false;
                }
            }
            return false;
        }

        #endregion

        #region 3. Giải Mã Phase-Locked & Phân Loại Request / Response

        /// <summary>
        /// Xử lý gói xung hoàn chỉnh:
        /// 1. Tự động nhận diện Baudrate & BitTime
        /// 2. Hysteresis kiểm tra 3 khung để gửi lệnh SET:{baud}\n
        /// 3. Giải mã kép (8N1 vs 8E1/8O1) bằng DecodeUartPure chuẩn reference (majority-vote 3 điểm),
        ///    ưu tiên mảng có CRC-16 Modbus linh hoạt (chuẩn &amp; đảo byte)
        /// 4. Phân loại Request/Response, áp dụng Filter Error/DataChange (giống reference)
        /// </summary>
        private void ProcessPulseFrame(List<int> durations, List<byte> levels)
        {
            if (durations.Count == 0 || levels.Count == 0) return;

            // 1. Nhận diện Baudrate
            int detectedBaud = DetectBaudrate(durations, out float bitTime);

            // 2. Kiểm tra cập nhật phần cứng ESP32 nếu thay đổi ổn định 3 khung liên tiếp
            CheckAndUpdateHardwareBaudrate(detectedBaud);

            // 3. Giải mã kép (8N1 vs 8E1/8O1) bằng DecodeUartPure chuẩn reference (majority-vote 3 điểm),
            // ưu tiên mảng có CRC-16 Modbus linh hoạt (chuẩn & đảo byte)
            List<byte> bytes8N1 = DecodeUartPure(durations, levels, bitTime, 10);
            List<byte> bytes8P1 = DecodeUartPure(durations, levels, bitTime, 11);

            bool is8N1Valid = bytes8N1.Count >= 4 && Crc16Utility.VerifyCrc16Flexible(bytes8N1.ToArray());
            bool is8P1Valid = bytes8P1.Count >= 4 && Crc16Utility.VerifyCrc16Flexible(bytes8P1.ToArray());

            byte[] decodedBytes;
            string detectedParity;
            if (is8N1Valid)
            {
                decodedBytes = bytes8N1.ToArray();
                detectedParity = "8N1";
            }
            else if (is8P1Valid)
            {
                decodedBytes = bytes8P1.ToArray();
                detectedParity = "8E1/8O1";
            }
            else
            {
                decodedBytes = (bytes8N1.Count >= bytes8P1.Count ? bytes8N1 : bytes8P1).ToArray();
                detectedParity = "8N1";
            }
            if (decodedBytes.Length == 0) return;

            // Chống trùng lặp: bỏ qua bản sao của khung vừa emit trong cửa sổ ~5ms
            // (ESP32 gửi cùng khung trên nhiều kênh / reclassify kênh 0/1).
            long nowTick64 = Environment.TickCount64;
            if (_lastEmittedBytes != null &&
                _lastEmittedBytes.Length == decodedBytes.Length &&
                nowTick64 - _lastEmittedTick64 < DedupWindowMs &&
                decodedBytes.AsSpan().SequenceEqual(_lastEmittedBytes))
            {
                return;
            }
            _lastEmittedBytes = decodedBytes;
            _lastEmittedTick64 = nowTick64;

            // 4. Chuyển mảng qua ModbusRtuParserService để phân tích cấu trúc và hướng truyền thông
            var modbusFrame = _modbusParser.ParseModbusFrame(decodedBytes);
            var (sourceDest, summary) = _modbusParser.ParseFrameDirectionAndSummary(decodedBytes);

            // Xác định lệnh Request (Master) hay Response (Slave) dựa trên cấu trúc Modbus
            // Request: Master → Trạm #[ID] (thường frameLength == 8 với FC 0x03/0x04)
            // Response: Trạm #[ID] → Master (trả về byteCount dữ liệu hoặc báo lỗi Exception)
            bool isMaster = sourceDest.StartsWith("Master") || sourceDest.Contains("Master →");

            // Modbus RTU FC 0x05/0x06: lệnh ghi của Master và bản Echo của Slave đều dài 8 byte giống hệt nhau.
            // Nếu nhận lại đúng 8 byte đó trong vòng 150 ms ngay sau lệnh Master → đổi chiều khung thứ 2 thành Slave Echo (Rx).
            if (modbusFrame.IsCrcValid && decodedBytes.Length == 8 && (decodedBytes[1] == 0x05 || decodedBytes[1] == 0x06))
            {
                if (_lastWriteWasMaster &&
                    BytesEqual(decodedBytes, _lastWriteRequestBytes) &&
                    (nowTick64 - _lastWriteRequestTick64) <= 150)
                {
                    isMaster = false;
                    sourceDest = $"Trạm #{decodedBytes[0]} → Master";
                    summary = summary
                        .Replace("Ghi thanh ghi đơn (0x06):", "Xác nhận ghi (0x06) Echo:")
                        .Replace("Ghi Coil đơn (0x05):", "Xác nhận ghi (0x05) Echo:");
                    _lastWriteWasMaster = false;
                }
                else
                {
                    _lastWriteRequestBytes = decodedBytes;
                    _lastWriteRequestTick64 = nowTick64;
                    _lastWriteWasMaster = true;
                }
            }
            else
            {
                _lastWriteWasMaster = false;
            }

            // 5. Filter: Chỉ hiện lỗi (Error Only) - chỉ emit khi CRC fail
            if (IsFilterErrorOnly && modbusFrame.IsCrcValid)
            {
                return;
            }

            // 6. Filter: Chỉ hiện data thay đổi (Data Change) - so sánh với khung trước cùng hướng
            if (IsFilterDataChange && modbusFrame.IsCrcValid)
            {
                if (isMaster)
                {
                    if (BytesEqual(decodedBytes, _lastMasterBytes)) return;
                    _lastMasterBytes = decodedBytes;
                }
                else
                {
                    if (BytesEqual(decodedBytes, _lastSlaveBytes)) return;
                    _lastSlaveBytes = decodedBytes;
                }
            }

            // 7. Tính zoom waveform theo baudrate (giống reference DemoAppWPF)
            float zoomScale = WaveformZoomScale;
            if (detectedBaud >= 115200) zoomScale = 0.25f;
            else if (detectedBaud >= 57600) zoomScale = 0.14f;
            else if (detectedBaud >= 38400) zoomScale = 0.10f;
            else if (detectedBaud >= 19200) zoomScale = 0.06f;
            else zoomScale = 0.04f;
            WaveformZoomScale = zoomScale;

            var rmtFrame = new Rs485RmtFrame
            {
                Timestamp = DateTime.Now,
                RawBytes = decodedBytes,
                Durations = durations,
                Levels = levels,
                BaudRate = detectedBaud,
                BitTimeUs = bitTime * TickScaleUs,
                DetectedParity = detectedParity,
                IsMasterRequest = isMaster,
                SourceDestination = sourceDest,
                ParsedSummary = summary,
                FrameType = !string.IsNullOrEmpty(modbusFrame.FunctionName) ? modbusFrame.FunctionName : (isMaster ? "Master Query" : "Slave Response"),
                IsCrcValid = modbusFrame.IsCrcValid,
                ChecksumCrc = modbusFrame.ChecksumCrc,
                CalculatedCrc = modbusFrame.CalculatedCrc,
                ModbusFrame = modbusFrame
            };

            // Kích hoạt sự kiện hoàn tất giải mã khung
            FrameDecoded?.Invoke(this, rmtFrame);
        }

        private static bool BytesEqual(byte[]? a, byte[]? b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        /// <summary>
        /// Thuật toán Khóa pha (Phase-Locked Decoding):
        /// - Tái tạo lại trục thời gian vật lý (Timeline) bằng mảng byte[] dài bằng tổng thời gian của các xung (µs)
        /// - Dò tìm sườn âm (Falling edge 1 -> 0) để xác định Start Bit
        /// - Lấy mẫu tại tâm các bit: StartEdge + (1.5 + bit_index) * bitTime để trích xuất 8 bit dữ liệu (LSB-first)
        /// - Kiểm tra Stop bit tại StartEdge + 9.5 * bitTime (phải ở mức 1 / High)
        /// </summary>
        public byte[] DecodePhaseLocked(List<int> durations, List<byte> levels, float bitTime)
        {
            if (durations == null || durations.Count == 0 || levels == null || levels.Count == 0 || bitTime <= 0)
            {
                return Array.Empty<byte>();
            }

            long totalUsLong = 0;
            int count = Math.Min(durations.Count, levels.Count);
            for (int i = 0; i < count; i++)
            {
                totalUsLong += durations[i];
            }

            if (totalUsLong <= 0 || totalUsLong > 10_000_000)
            {
                return Array.Empty<byte>();
            }

            int totalUs = (int)totalUsLong;
            byte[] timeline = new byte[totalUs];

            // 1. Tái tạo trục thời gian logic
            int curr = 0;
            for (int i = 0; i < count; i++)
            {
                int d = durations[i];
                byte lvl = levels[i];
                int end = Math.Min(curr + d, totalUs);
                for (int k = curr; k < end; k++)
                {
                    timeline[k] = lvl;
                }
                curr += d;
            }

            // 2. Dò sườn âm và lấy mẫu Phase-Locked
            var decodedList = new List<byte>();
            int t = 1;
            int maxSearchT = totalUs - (int)Math.Ceiling(9.5 * bitTime);

            while (t <= maxSearchT)
            {
                // Sườn âm từ 1 xuống 0 đánh dấu Start Bit UART
                if (timeline[t - 1] == 1 && timeline[t] == 0)
                {
                    int startEdge = t;

                    // Kiểm tra tâm Start Bit (startEdge + 0.5 * bitTime) phải là mức 0
                    int startCenter = (int)Math.Round(startEdge + 0.5 * bitTime);
                    if (startCenter < totalUs && timeline[startCenter] == 0)
                    {
                        byte dataByte = 0;
                        bool validSampling = true;

                        // Lấy mẫu 8 bit dữ liệu (LSB-first)
                        for (int bitIdx = 0; bitIdx < 8; bitIdx++)
                        {
                            int samplePos = (int)Math.Round(startEdge + (1.5 + bitIdx) * bitTime);
                            if (samplePos >= totalUs)
                            {
                                validSampling = false;
                                break;
                            }
                            if (timeline[samplePos] == 1)
                            {
                                dataByte |= (byte)(1 << bitIdx);
                            }
                        }

                        if (validSampling)
                        {
                            // Lấy mẫu Stop Bit tại startEdge + 9.5 * bitTime (8N1) hoặc startEdge + 10.5 * bitTime (8E1/8O1)
                            int stopPos8N1 = (int)Math.Round(startEdge + 9.5 * bitTime);
                            int stopPosParity = (int)Math.Round(startEdge + 10.5 * bitTime);

                            if (stopPos8N1 < totalUs && timeline[stopPos8N1] == 1)
                            {
                                decodedList.Add(dataByte);
                                t = stopPos8N1;
                                continue;
                            }
                            else if (stopPosParity < totalUs && timeline[stopPosParity] == 1)
                            {
                                decodedList.Add(dataByte);
                                t = stopPosParity;
                                continue;
                            }
                        }
                    }
                }
                t++;
            }

            return decodedList.ToArray();
        }

        /// <summary>
        /// Bộ giải mã UART chuẩn công nghiệp (giống reference DemoAppWPF, dùng chung với RS-422):
        /// Bám sườn xuống Start Bit, lấy mẫu 3 điểm Majority Voting (35%, 45%, 55%) và bám sườn Stop Bit.
        /// frameSize = 10 cho 8N1 (1 Start + 8 Data + 1 Stop), frameSize = 11 cho 8E1/8O1.
        /// Làm việc trong TICK domain (giống reference) để tránh sai số cộng dồn khi làm tròn tick → µs.
        /// </summary>
        public List<byte> DecodeUartPure(List<int> durs, List<byte> lvls, float bitTime, int frameSize)
        {
            var result = new List<byte>();
            if (durs == null || lvls == null || durs.Count == 0 || bitTime <= 0)
            {
                return result;
            }

            int totalTicks = 0;
            int count = Math.Min(durs.Count, lvls.Count);
            for (int i = 0; i < count; i++)
            {
                totalTicks += durs[i];
            }

            if (totalTicks <= 0 || totalTicks > 40_000_000) return result;

            int padLen = (int)(bitTime * 4.0f);
            byte[] timeline = new byte[totalTicks + padLen];
            int writeIdx = 0;

            for (int i = 0; i < count; i++)
            {
                int len = durs[i];
                byte lvl = lvls[i];
                for (int k = 0; k < len && writeIdx < totalTicks; k++)
                {
                    timeline[writeIdx++] = lvl;
                }
            }
            for (int k = writeIdx; k < timeline.Length; k++)
            {
                timeline[k] = 1;
            }

            int t = 0;
            int maxLimit = totalTicks;
            bool waitingForStart = true;

            while (t < maxLimit)
            {
                if (!waitingForStart)
                {
                    if (timeline[t] == 1) waitingForStart = true;
                    t++;
                    continue;
                }

                // Bắt cạnh xuống (1 -> 0)
                bool isStartEdge = (t == 0 && timeline[0] == 0) ||
                                   (t > 0 && timeline[t - 1] == 1 && timeline[t] == 0);

                if (isStartEdge)
                {
                    int startEdge = t;
                    // Xác thực tâm Start bit ở mốc 40% (bù trừ sườn xuống bị dãn rộng)
                    int sampleStart = startEdge + (int)(0.40f * bitTime);

                    if (sampleStart < timeline.Length && timeline[sampleStart] == 0)
                    {
                        byte b = 0;

                        // Lấy mẫu 3 điểm quanh mốc 45% (35%, 45%, 55%) để tránh sườn lên bị lài trễ
                        for (int bit = 0; bit < 8; bit++)
                        {
                            int p1 = startEdge + (int)((1.35f + bit) * bitTime);
                            int p2 = startEdge + (int)((1.45f + bit) * bitTime);
                            int p3 = startEdge + (int)((1.55f + bit) * bitTime);

                            int votes = 0;
                            if (p1 < timeline.Length && timeline[p1] == 1) votes++;
                            if (p2 < timeline.Length && timeline[p2] == 1) votes++;
                            if (p3 < timeline.Length && timeline[p3] == 1) votes++;

                            if (votes >= 2) b |= (byte)(1 << bit);
                        }

                        // Kiểm tra Stop bit ở cuối khung (ở 10.3 bit với 8O1, 9.3 bit với 8N1)
                        int sampleStop = startEdge + (int)((frameSize - 0.7f) * bitTime);
                        if (sampleStop >= timeline.Length || timeline[sampleStop] == 1)
                        {
                            result.Add(b);

                            // Đưa con trỏ t tới đầu Stop bit (vừa qua bit Parity)
                            t = startEdge + (int)((frameSize - 0.9f) * bitTime);

                            // Chờ tín hiệu đạt mức HIGH thực sự của Stop bit
                            while (t < timeline.Length && timeline[t] == 0 && (t - startEdge) < (int)((frameSize + 0.5f) * bitTime))
                            {
                                t++;
                            }

                            waitingForStart = true;
                            continue;
                        }
                        else
                        {
                            waitingForStart = false;
                        }
                    }
                }
                t++;
            }

            return result;
        }

        #endregion

        /// <summary>
        /// Xóa sạch bộ đệm
        /// </summary>
        public void ResetBuffer()
        {
            lock (_lock)
            {
                _rxBuffer.Clear();
                _currentFrameDurations.Clear();
                _currentFrameLevels.Clear();
                _candidateBaudrate = 0;
                _consecutiveMatchCount = 0;
                _lastEmittedBytes = null;
                _lastEmittedTick64 = 0;
                _lastWriteRequestBytes = null;
                _lastWriteRequestTick64 = 0;
                _lastWriteWasMaster = false;
            }
        }

        public void Dispose()
        {
            DetachSerialPort();
            GC.SuppressFinalize(this);
        }
    }
}
