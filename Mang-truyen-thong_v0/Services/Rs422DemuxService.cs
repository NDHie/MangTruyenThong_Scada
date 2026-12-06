using System;
using System.Collections.Generic;
using System.IO.Ports;
using MangTruyenThong.Models;
using MangTruyenThong.Utils;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Dịch vụ tách kênh (Demultiplexer) xử lý luồng xung đóng gói của ESP32 theo chuẩn reference DemoAppWPF.
    /// Định dạng khung trên đường truyền UART (921600 bps):
    ///     [0xA5][Kênh 0..3][Len Low][Len High][Payload (Len bytes)][CRC16 Low][CRC16 High]
    /// Trong đó CRC-16/CCITT (Poly 0x1021, Init 0xFFFF) được tính trên toàn bộ Header + Payload.
    /// Kênh 0/1: RS-422 Full-Duplex (HMI <-> PLC, giao thức MELSEC FX).
    /// Kênh 2/3: RS-485 Half-Duplex (Master Poll / Slave Resp, giao thức Modbus RTU).
    /// Payload là dãy các phần tử 16-bit RMT: (val & 0x7FFF) = độ rộng xung theo TICK,
    /// (val >> 15) = mức logic. 1 TICK = 0.25 µs (TICK_SCALE_US).
    /// </summary>
    public class Rs422DemuxService : IRs422DemuxService
    {
        /// <summary>
        /// Hệ số quy đổi đơn vị ngoại vi RMT của ESP32: 1 TICK = 0.25 micro-giây (µs).
        /// Phù hợp chuẩn reference DemoAppWPF (TICK_SCALE_US = 0.25f).
        /// </summary>
        public const float TickScaleUs = 0.25f;

        /// <summary>Kênh đặc biệt của firmware ESP32: khung trạng thái/heartbeat (mode, baud, overflow).</summary>
        public const byte ChannelStatus = 0xFF;

        /// <summary>Kênh đặc biệt: cảnh báo mất gói (UART TX đầy) — payload là kênh bị mất gói.</summary>
        public const byte ChannelOverflow = 0xFE;

        /// <summary>Giới hạn hợp lý của payload RMT (ring buffer ESP32 = 8192 byte) — chặn header giả làm phình bộ đệm.</summary>
        public const int MaxPayloadLength = 8192;

        private readonly List<byte> _rxBuffer = new();
        private readonly object _bufferLock = new();
        private SerialPort? _serialPort;

        private int _lastEspMode = -1;
        private int _lastEspBaud;
        private uint _lastEspOverflow;
        private byte? _lastEspDeviceId;
        private long _lastOverflowLogTick;
        private int _suppressedOverflowLogs;

        /// <summary>
        /// Kích hoạt Event OnPacketReceived(RawPulsePacket packet) cho kênh RS-422 (0/1) để truyền dữ liệu lên tầng trên
        /// </summary>
        public event Action<RawPulsePacket>? OnPacketReceived;

        /// <summary>
        /// Sự kiện chuẩn EventHandler cho RawPulsePacket (kênh RS-422 0/1)
        /// </summary>
        public event EventHandler<RawPulsePacket>? PacketReceived;

        /// <summary>
        /// Sự kiện kích hoạt khi bóc tách được khung xung của kênh RS-485 (2/3) từ bộ tách kênh chung 0xA5.
        /// Tầng trên (Rs485RmtService) sẽ giải mã thành khung Modbus RTU.
        /// </summary>
        public event EventHandler<RawPulsePacket>? Rs485FrameReceived;

        /// <summary>
        /// Sự kiện phát nhật ký hệ thống: trạng thái ESP32 (kênh 0xFF) và cảnh báo mất gói (kênh 0xFE).
        /// </summary>
        public event Action<string>? SystemLogEmitted;

        /// <summary>
        /// Sự kiện phát ra mỗi khung trạng thái/heartbeat (kênh 0xFF) kèm <c>deviceId</c> để
        /// tầng trên map cổng COM ↔ board ESP32 (phát hiện cắm nhầm cổng / nạp nhầm firmware).
        /// </summary>
        public event EventHandler<EspStatusInfo>? EspStatusReceived;

        /// <summary>
        /// Sự kiện phát ra khi firmware báo mất gói (kênh 0xFE). Tham số là kênh bị mất gói.
        /// Không bị giới hạn tần suất (khác với log) để tầng trên còn đếm được số lần.
        /// </summary>
        public event EventHandler<byte>? OverflowAlertReceived;

        /// <summary>Khung trạng thái gần nhất đã bóc tách (null nếu chưa nhận).</summary>
        public EspStatusInfo? LastEspStatus { get; private set; }

        /// <summary>
        /// Gắn cổng SerialPort để tự động nạp toàn bộ byte nhận được vào _rxBuffer
        /// </summary>
        public void SetCommandPort(SerialPort? serialPort)
        {
            _serialPort = serialPort;
        }

        public void AttachSerialPort(SerialPort serialPort)
        {
            DetachSerialPort();
            _serialPort = serialPort;
            _serialPort.DataReceived += OnSerialPortDataReceived;
        }

        /// <summary>
        /// Gỡ kết nối cổng SerialPort
        /// </summary>
        public void DetachSerialPort()
        {
            if (_serialPort != null)
            {
                try { _serialPort.DataReceived -= OnSerialPortDataReceived; } catch { }
                _serialPort = null;
            }
        }

        /// <summary>
        /// Sự kiện DataReceived của cổng COM: Đọc toàn bộ byte và nạp vào _rxBuffer chung
        /// </summary>
        private void OnSerialPortDataReceived(object sender, System.IO.Ports.SerialDataReceivedEventArgs e)
        {
            if (_serialPort == null || !_serialPort.IsOpen) return;

            try
            {
                int bytesToRead = _serialPort.BytesToRead;
                if (bytesToRead <= 0) return;

                byte[] chunk = new byte[bytesToRead];
                int bytesRead = _serialPort.Read(chunk, 0, bytesToRead);

                if (bytesRead > 0)
                {
                    if (bytesRead < bytesToRead)
                    {
                        Array.Resize(ref chunk, bytesRead);
                    }
                    PushData(chunk);
                }
            }
            catch
            {
                // Bắt ngoại lệ an toàn khi cổng COM bị đóng hoặc ngắt kết nối đột ngột
            }
        }

        /// <summary>
        /// Nạp dữ liệu byte thô trực tiếp vào _rxBuffer và kích hoạt thuật toán tách kênh
        /// </summary>
        public void PushData(byte[] incomingBytes)
        {
            if (incomingBytes == null || incomingBytes.Length == 0) return;

            lock (_bufferLock)
            {
                _rxBuffer.AddRange(incomingBytes);
                DemultiplexBuffer();
            }
        }

        /// <summary>
        /// Thuật toán quét và bóc tách (Demultiplexing) theo chuẩn reference DemoAppWPF:
        /// - Tìm Header 4 byte: Byte 0 == 0xA5, Byte 1 == Channel (0, 1, 2 hoặc 3), Byte 2 == Length Low, Byte 3 == Length High
        /// - Tính payloadLen = buffer[2] | (buffer[3] << 8)
        /// - Yêu cầu đủ 4 + payloadLen + 2 byte (Header + Payload + CRC)
        /// - Tính CRC-16/CCITT trên toàn bộ Header + Payload và đối chiếu 2 byte CRC ở cuối.
        ///   Nếu sai lệch -> dịch 1 byte và quét lại (resync). Nếu đúng -> cắt Payload và xóa Header+Payload+CRC.
        /// </summary>
        private void DemultiplexBuffer()
        {
            while (_rxBuffer.Count >= 4)
            {
                // 1. Quét tìm vị trí Header 0xA5 hợp lệ (kênh 0..3)
                int headerIndex = -1;
                for (int i = 0; i <= _rxBuffer.Count - 4; i++)
                {
                    if (_rxBuffer[i] == 0xA5)
                    {
                        byte ch = _rxBuffer[i + 1];
                        if (ch <= 3 || ch == ChannelStatus || ch == ChannelOverflow) // 0..3: xung RMT; 0xFF/0xFE: khung trạng thái
                        {
                            headerIndex = i;
                            break;
                        }
                    }
                }

                // Nếu không tìm thấy Header nào trong toàn bộ buffer
                if (headerIndex == -1)
                {
                    // Giữ lại 5 byte cuối cùng phòng trường hợp 0xA5 nằm sát mép cuối mảng
                    if (_rxBuffer.Count > 5)
                    {
                        _rxBuffer.RemoveRange(0, _rxBuffer.Count - 5);
                    }
                    break;
                }

                // Loại bỏ các byte rác nằm trước Header (nếu có)
                if (headerIndex > 0)
                {
                    _rxBuffer.RemoveRange(0, headerIndex);
                }

                // Sau khi dịch, Byte 0 chắc chắn là 0xA5 và Byte 1 là Channel (0..3)
                if (_rxBuffer.Count < 4)
                {
                    break; // Chưa đủ 4 byte Header
                }

                byte channel = _rxBuffer[1];
                int payloadLen = _rxBuffer[2] | (_rxBuffer[3] << 8);

                // Chặn header giả (byte 0xA5 ngẫu nhiên trong dữ liệu) có chiều dài vô lý
                if (payloadLen > MaxPayloadLength)
                {
                    _rxBuffer.RemoveAt(0);
                    continue;
                }

                // Nếu buffer không đủ 4 (Header) + payloadLen (Payload) + 2 (CRC) byte, thoát và chờ thêm dữ liệu
                if (_rxBuffer.Count < 4 + payloadLen + 2)
                {
                    break;
                }

                // 2. Kiểm tra tính toàn vẹn CRC-16/CCITT trên toàn bộ Header + Payload
                byte[] fullFrame = _rxBuffer.GetRange(0, 4 + payloadLen).ToArray();
                ushort calcCrc = Crc16Utility.CalculateCrc16Ccitt(fullFrame, 0, fullFrame.Length);
                ushort recvCrc = (ushort)(_rxBuffer[4 + payloadLen] | (_rxBuffer[4 + payloadLen + 1] << 8));

                if (calcCrc != recvCrc)
                {
                    // CRC sai -> dịch 1 byte và quét lại từ đầu (resync)
                    _rxBuffer.RemoveAt(0);
                    continue;
                }

                // 3. Nếu CRC đúng, cắt lấy mảng Payload và xóa phần đã đọc (Header + Payload + CRC)
                byte[] payload = new byte[payloadLen];
                _rxBuffer.CopyTo(4, payload, 0, payloadLen);
                _rxBuffer.RemoveRange(0, 4 + payloadLen + 2);

                // 4. Khung đặc biệt của firmware ESP32 (không phải xung RMT)
                if (channel == ChannelStatus)
                {
                    HandleStatusFrame(payload);
                    continue;
                }
                if (channel == ChannelOverflow)
                {
                    HandleOverflowFrame(payload);
                    continue;
                }

                // 5. Xử lý Payload RMT 16-bit theo kênh
                ProcessPayload(channel, payload);
            }
        }

        /// <summary>
        /// Khung trạng thái/heartbeat (kênh 0xFF). Hỗ trợ 2 biến thể payload, phân biệt bằng độ dài:
        /// <list type="bullet">
        ///   <item><b>5 byte</b> (ESP_RS422_v2 / ESP_RS485_v2): <c>[deviceId][mode][baudL][baudH][overflow]</c></item>
        ///   <item><b>4 byte</b> (ESP_RS422_485_v4): <c>[mode][baudL][baudH][overflow]</c> — deviceId = null</item>
        /// </list>
        /// <c>deviceId</c> nằm ở <b>payload[0]</b>: đây là chìa khoá để GUI map cổng COM ↔ board,
        /// nên nó phải được đọc trước cả mode/baud.
        /// Firmware gửi lặp mỗi 1 giây với cùng giá trị nên chỉ ghi log khi có thay đổi.
        /// </summary>
        private void HandleStatusFrame(byte[] payload)
        {
            if (payload == null) return;

            EspStatusInfo info;
            if (payload.Length >= 5)
            {
                // Biến thể mới: payload[0] = deviceId (1 = board RS-485, 2 = board RS-422).
                info = new EspStatusInfo
                {
                    DeviceId = payload[0],
                    Mode = payload[1],
                    ConfiguredBaud = payload[2] | (payload[3] << 8),
                    OverflowCount = payload[4],
                    PayloadLength = payload.Length
                };
            }
            else if (payload.Length >= 4)
            {
                // Biến thể v4: không có deviceId, chỉ còn byte mode để đối chiếu.
                info = new EspStatusInfo
                {
                    DeviceId = null,
                    Mode = payload[0],
                    ConfiguredBaud = payload[1] | (payload[2] << 8),
                    OverflowCount = payload[3],
                    PayloadLength = payload.Length
                };
            }
            else
            {
                // Payload quá ngắn để là khung trạng thái hợp lệ — bỏ qua.
                return;
            }

            LastEspStatus = info;

            // Luôn phát sự kiện (tầng trên cần heartbeat để chạy watchdog), chỉ log khi có thay đổi.
            EspStatusReceived?.Invoke(this, info);

            if (info.DeviceId == _lastEspDeviceId &&
                info.Mode == _lastEspMode &&
                info.ConfiguredBaud == _lastEspBaud &&
                info.OverflowCount == _lastEspOverflow)
            {
                return;
            }

            _lastEspDeviceId = info.DeviceId;
            _lastEspMode = info.Mode;
            _lastEspBaud = info.ConfiguredBaud;
            _lastEspOverflow = info.OverflowCount;

            SystemLogEmitted?.Invoke($"[ESP32] Trạng thái: {info.Describe()}");
        }

        /// <summary>
        /// Cảnh báo mất gói (kênh 0xFE): payload = kênh bị mất gói.
        /// Sự kiện phát ra mọi lần để tầng trên đếm; log giới hạn 1 lần/giây để không ngập nhật ký.
        /// </summary>
        private void HandleOverflowFrame(byte[] payload)
        {
            if (payload == null || payload.Length < 1) return;

            OverflowAlertReceived?.Invoke(this, payload[0]);

            long now = Environment.TickCount64;
            if (now - _lastOverflowLogTick < 1000)
            {
                _suppressedOverflowLogs++;
                return;
            }

            string extra = _suppressedOverflowLogs > 0 ? $" (+{_suppressedOverflowLogs} cảnh báo trước đó)" : "";
            _suppressedOverflowLogs = 0;
            _lastOverflowLogTick = now;

            SystemLogEmitted?.Invoke($"[ESP32 CẢNH BÁO] Mất gói trên kênh {payload[0]}{extra} — UART TX đầy, dữ liệu có thể bị hụt.");
        }

        /// <summary>
        /// Xử lý Payload (RMT 16-bit) theo chuẩn reference DemoAppWPF:
        /// - Payload là mảng byte, cứ 2 byte ghép lại thành 1 phần tử 16-bit (Little Endian)
        /// - Thời lượng xung (Duration): d_ticks = val & 0x7FFF
        /// - Mức logic (Level): l = (byte)((val >> 15) & 0x01)
        /// - Lọc bỏ các xung có d == 0
        /// - Kênh 0/1 (RS-422) -> quy đổi sang µs (PulseDecoderService làm việc trong µs)
        /// - Kênh 2/3 (RS-485) -> GIỮ NGUYÊN TICK (Rs485RmtService giải mã trong tick domain
        ///   giống reference DemoAppWPF). KHÔNG làm tròn tick → µs vì làm tăng phân tán xung
        ///   và gây sai số cộng dồn khi lấy mẫu UART ở khung dài (Slave Response).
        /// </summary>
        private void ProcessPayload(byte channel, byte[] payload)
        {
            if (payload == null || payload.Length < 2) return;

            var packet = new RawPulsePacket
            {
                Channel = channel,
                Timestamp = DateTime.Now
            };

            for (int k = 0; k <= payload.Length - 2; k += 2)
            {
                ushort val = (ushort)(payload[k] | (payload[k + 1] << 8));

                int dTicks = val & 0x7FFF;
                byte l = (byte)((val >> 15) & 0x01);

                // Lọc bỏ các xung có d == 0
                if (dTicks != 0)
                {
                    if (channel == 0 || channel == 1)
                    {
                        // RS-422: quy đổi sang micro-giây (µs) cho PulseDecoderService
                        packet.Durations.Add((int)Math.Round(dTicks * TickScaleUs));
                    }
                    else
                    {
                        // RS-485: giữ nguyên TICK để Rs485RmtService giải mã chính xác
                        // trong tick domain (giống reference DemoAppWPF).
                        packet.Durations.Add(dTicks);
                    }
                    packet.Levels.Add(l);
                }
            }

            if (packet.Durations.Count == 0) return;

            if (channel == 0 || channel == 1)
            {
                // Kênh 0/1: RS-422 Full-Duplex (HMI <-> PLC) -> giải mã giao thức MELSEC FX
                OnPacketReceived?.Invoke(packet);
                PacketReceived?.Invoke(this, packet);
            }
            else
            {
                // Kênh 2/3: RS-485 Half-Duplex (Master Poll / Slave Resp) -> giải mã Modbus RTU
                Rs485FrameReceived?.Invoke(this, packet);
            }
        }

        /// <summary>
        /// Xóa sạch bộ đệm
        /// </summary>
        public void ResetBuffer()
        {
            lock (_bufferLock)
            {
                _rxBuffer.Clear();
            }
        }

        /// <summary>
        /// Gửi chuỗi lệnh ASCII "SET:{baud}\n" qua cổng SerialPort.Write() xuống cho vi điều khiển ESP32 cấu hình lại RMT
        /// </summary>
        public bool SetHardwareBaudrate(int baudrate, SerialPort? serialPort = null)
        {
            var targetPort = serialPort ?? _serialPort;
            if (targetPort == null || !targetPort.IsOpen)
            {
                return false;
            }

            try
            {
                string command = $"SET:{baudrate}\n";
                byte[] cmdBytes = System.Text.Encoding.ASCII.GetBytes(command);
                targetPort.Write(cmdBytes, 0, cmdBytes.Length);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Gửi chuỗi lệnh ASCII "MODE:{mode}\n" qua cổng SerialPort.Write() xuống ESP32 để chuyển mạch
        /// bus cần sniff giữa RS-422 và RS-485 (theo chuẩn reference DemoAppWPF: "MODE:422\n" / "MODE:485\n").
        /// </summary>
        public bool SetHardwareMode(string mode, SerialPort? serialPort = null)
        {
            var targetPort = serialPort ?? _serialPort;
            if (targetPort == null || !targetPort.IsOpen)
            {
                return false;
            }

            try
            {
                string command = $"MODE:{mode}\n";
                byte[] cmdBytes = System.Text.Encoding.ASCII.GetBytes(command);
                targetPort.Write(cmdBytes, 0, cmdBytes.Length);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
