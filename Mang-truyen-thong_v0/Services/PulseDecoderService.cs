using System;
using System.Collections.Generic;
using System.Linq;
using MangTruyenThong.Models;
using MangTruyenThong.Utils;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Dịch vụ giải mã xung sang chuỗi Byte sử dụng kỹ thuật Khóa pha (Phase-Locked Decoding)
    /// và lấy mẫu đa điểm (Multi-point Majority Voting: 35%, 45%, 55%).
    /// Hỗ trợ tự động nhận diện tốc độ Baud (9600, 19200, 38400, 57600, 115200 bps),
    /// giải mã kép 8-O-1 (11-bit) vs 8-N-1 (10-bit) và tự phát hiện Parity chuẩn công nghiệp.
    /// </summary>
    public class PulseDecoderService : IPulseDecoderService, IDisposable
    {
        private readonly IRs422DemuxService? _demuxService;
        private readonly IModbusRtuParserService? _modbusRtuParser;
        private readonly IProtocolParserService _protocolParser;
        private readonly IRs485RmtService? _rs485RmtService;

        // Auto-adapt baud feedback loop xuống ESP32 (ESP_RS422_v2 mặc định 57600 bps)
        private int? _preferredBaudrate;
        private int _activeEspBaud = 57600;
        private int _candidateBaud = 57600;
        private int _baudStableCounter = 0;
        private const int BAUD_SWITCH_CONFIRM_COUNT = 3;

        public static readonly int[] AvailableBaudrates = PulseBitTimeEstimator.SupportedBaudrates;

        /// <summary>
        /// Sự kiện kích hoạt khi bóc tách hoàn chỉnh một mảng byte từ gói xung
        /// </summary>
        public event EventHandler<PulseDecodedEventArgs>? FrameDecoded;

        /// <summary>
        /// Sự kiện callback nhanh: (byte Channel, byte[] DecodedBytes, int BaudRate)
        /// </summary>
        public event Action<byte, byte[], int>? OnBytesDecoded;

        /// <summary>
        /// Kích hoạt khi bộ giải mã xác nhận đổi baudrate sau 3 khung hợp lệ liên tiếp.
        /// </summary>
        public event EventHandler<int>? AutoBaudrateChanged;

        public PulseDecoderService(
            IRs422DemuxService? demuxService = null,
            IModbusRtuParserService? modbusRtuParser = null,
            IProtocolParserService? protocolParser = null,
            IRs485RmtService? rs485RmtService = null)
        {
            _demuxService = demuxService;
            _modbusRtuParser = modbusRtuParser;
            _protocolParser = protocolParser ?? new ProtocolParserService();
            _rs485RmtService = rs485RmtService;

            if (_demuxService != null)
            {
                _demuxService.OnPacketReceived += HandlePacketReceived;
            }
        }

        /// <summary>
        /// Đồng bộ Baudrate ưu tiên từ cấu hình toolbar RS-422 và đặt lại trạng thái auto-adapt.
        /// </summary>
        public void SetPreferredBaudrate(int baudrate)
        {
            if (!PulseBitTimeEstimator.IsSupportedBaudrate(baudrate)) return;
            _preferredBaudrate = baudrate;
            _activeEspBaud = baudrate;
            _candidateBaud = baudrate;
            _baudStableCounter = 0;
        }

        /// <summary>
        /// 1. Tính toán T_Bit (Độ rộng 1 bit):
        /// Từ danh sách Durations của packet, lọc các xung có độ dài >= 4µs.
        /// Sử dụng luật gom cụm theo 5 tốc độ công nghiệp chuẩn; ưu tiên PreferredBaudrate khi xung thưa.
        /// </summary>
        public float CalculateBitTime(List<int> durations, out int baudRate)
        {
            return PulseBitTimeEstimator.CalculateBitTime(durations, _preferredBaudrate, out baudRate);
        }

        private void CheckAndAutoAdaptEspBaud(int detectedBaud)
        {
            if (detectedBaud != _activeEspBaud && detectedBaud > 0)
            {
                if (detectedBaud == _candidateBaud)
                {
                    _baudStableCounter++;
                    if (_baudStableCounter >= BAUD_SWITCH_CONFIRM_COUNT)
                    {
                        _activeEspBaud = detectedBaud;
                        _preferredBaudrate = detectedBaud;
                        _baudStableCounter = 0;
                        _demuxService?.SetHardwareBaudrate(detectedBaud);
                        AutoBaudrateChanged?.Invoke(this, detectedBaud);
                    }
                }
                else
                {
                    _candidateBaud = detectedBaud;
                    _baudStableCounter = 1;
                }
            }
            else
            {
                _baudStableCounter = 0;
            }
        }

        public byte[] DecodePacketToBytes(RawPulsePacket packet, out int baudRate, out float bitTime)
        {
            return DecodePacketToBytes(packet, out baudRate, out bitTime, out _, out _, out _, out _);
        }

        /// <summary>
        /// Giải mã kép (8-O-1 vs 8-N-1) với tự động nhận diện Parity và kiểm tra Checksum
        /// </summary>
        public byte[] DecodePacketToBytes(RawPulsePacket packet, out int baudRate, out float bitTime, out string detectedParity, out bool isCheckOk)
        {
            return DecodePacketToBytes(packet, out baudRate, out bitTime, out detectedParity, out isCheckOk, out _, out _);
        }

        /// <summary>
        /// Giải mã kép (8-O-1 vs 8-N-1) với tự động nhận diện Parity và kiểm tra Checksum (bổ sung MELSEC/Modbus riêng)
        /// </summary>
        public byte[] DecodePacketToBytes(RawPulsePacket packet, out int baudRate, out float bitTime, out string detectedParity, out bool isCheckOk, out bool isMelsecOk, out bool isModbusCrcOk)
        {
            bitTime = CalculateBitTime(packet.Durations, out baudRate);
            detectedParity = "None (8N1)";
            isCheckOk = false;
            isMelsecOk = false;
            isModbusCrcOk = false;

            if (packet.Durations.Count == 0 || packet.Levels.Count == 0 || bitTime <= 0)
            {
                return Array.Empty<byte>();
            }

            // 1. Tái tạo trục thời gian vật lý (Timeline)
            long totalTimeLong = 0;
            for (int i = 0; i < packet.Durations.Count; i++)
            {
                totalTimeLong += packet.Durations[i];
            }

            if (totalTimeLong <= 0 || totalTimeLong > 10_000_000)
            {
                return Array.Empty<byte>();
            }

            // 2. Giải mã kép 8-O-1 vs 8-N-1 + kiểm tra tính toàn vẹn
            List<byte> finalBytes = TryDecodeDualFraming(
                packet.Durations, packet.Levels, bitTime,
                out detectedParity, out isCheckOk, out isMelsecOk, out isModbusCrcOk);

            // Nếu giải mã theo auto-baud chưa qua checksum (vd khung 57600 bị lẫn xung nhiễu hẹp kéo sang 115200),
            // thử giải mã lại ở tốc độ ưu tiên hoặc tốc độ ESP32 đã xác nhận trước đó.
            if (!isCheckOk)
            {
                int? fallbackCandidate = (_preferredBaudrate is int prefBaud && prefBaud != baudRate && PulseBitTimeEstimator.IsSupportedBaudrate(prefBaud))
                    ? prefBaud
                    : (_activeEspBaud != baudRate && PulseBitTimeEstimator.IsSupportedBaudrate(_activeEspBaud) ? _activeEspBaud : null);

                if (fallbackCandidate is int retryBaud)
                {
                    float retryBitTime = PulseBitTimeEstimator.GetNominalBitTimeUs(retryBaud);
                    var retryBytes = TryDecodeDualFraming(
                        packet.Durations, packet.Levels, retryBitTime,
                        out string retryParity, out bool retryCheckOk, out bool retryMelsecOk, out bool retryModbusCrcOk);

                    if (retryCheckOk)
                    {
                        baudRate = retryBaud;
                        bitTime = retryBitTime;
                        finalBytes = retryBytes;
                        detectedParity = retryParity;
                        isCheckOk = true;
                        isMelsecOk = retryMelsecOk;
                        isModbusCrcOk = retryModbusCrcOk;
                    }
                }
            }

            // Chỉ thích ứng baudrate phần cứng ESP32 khi khung đã xác thực qua checksum hợp lệ,
            // tránh khung nhiễu / mất xung đẩy lệnh SET sai tốc độ xuống ESP32.
            if (isCheckOk)
            {
                CheckAndAutoAdaptEspBaud(baudRate);
            }

            return finalBytes.ToArray();
        }

        private List<byte> TryDecodeDualFraming(
            List<int> durations,
            List<byte> levels,
            float bitTime,
            out string detectedParity,
            out bool isCheckOk,
            out bool isMelsecOk,
            out bool isModbusCrcOk)
        {
            // 8-O-1 (11 bits: 1 Start + 8 Data + 1 Parity + 1 Stop)
            // 8-N-1 (10 bits: 1 Start + 8 Data + 1 Stop)
            List<byte> bytes8O1 = DecodeUartPure(durations, levels, bitTime, 11);
            List<byte> bytes8N1 = DecodeUartPure(durations, levels, bitTime, 10);

            bool is8O1Melsec = _protocolParser.CheckMelsecSum(bytes8O1.ToArray());
            bool is8N1Melsec = _protocolParser.CheckMelsecSum(bytes8N1.ToArray());

            bool is8O1Modbus = bytes8O1.Count >= 4 && Crc16Utility.VerifyCrc16Flexible(bytes8O1.ToArray());
            bool is8N1Modbus = bytes8N1.Count >= 4 && Crc16Utility.VerifyCrc16Flexible(bytes8N1.ToArray());

            isMelsecOk = is8O1Melsec || is8N1Melsec;
            isModbusCrcOk = is8O1Modbus || is8N1Modbus;

            bool is8O1Ok = is8O1Melsec || is8O1Modbus;
            bool is8N1Ok = is8N1Melsec || is8N1Modbus;

            isCheckOk = is8O1Ok || is8N1Ok;

            if (is8O1Ok)
            {
                detectedParity = "Odd (8O1)";
                return bytes8O1;
            }
            if (is8N1Ok)
            {
                detectedParity = "None (8N1)";
                return bytes8N1;
            }

            // Nếu cả 2 đều chưa qua checksum, ưu tiên chuỗi có cấu trúc dài hơn
            if (bytes8O1.Count >= bytes8N1.Count)
            {
                detectedParity = "Odd (8O1)";
                return bytes8O1;
            }

            detectedParity = "None (8N1)";
            return bytes8N1;
        }

        /// <summary>
        /// Bộ giải mã UART chuẩn công nghiệp: Bám sườn xuống Start Bit,
        /// lấy mẫu 3 điểm Majority Voting (35%, 45%, 55%) và bám sườn Stop Bit.
        /// </summary>
        public List<byte> DecodeUartPure(List<int> durs, List<byte> lvls, float bitTime, int frameSize)
        {
            var result = new List<byte>();
            int totalUs = durs.Sum();
            if (totalUs <= 0) return result;

            int padLen = (int)(bitTime * 4.0f);
            byte[] timeline = new byte[totalUs + padLen];
            int writeIdx = 0;

            int count = Math.Min(durs.Count, lvls.Count);
            for (int i = 0; i < count; i++)
            {
                int len = durs[i];
                byte lvl = lvls[i];
                for (int k = 0; k < len && writeIdx < totalUs; k++)
                {
                    timeline[writeIdx++] = lvl;
                }
            }
            for (int k = writeIdx; k < timeline.Length; k++)
            {
                timeline[k] = 1;
            }

            int t = 0;
            int maxLimit = totalUs;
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

        /// <summary>
        /// Xử lý gói xung nhận được từ Rs422DemuxService:
        /// Giải mã mảng byte qua thuật toán kép và đẩy sự kiện lên ViewModel.
        /// Reference DemoAppWPF: nếu kênh 0/1 không khớp MELSEC nhưng CRC Modbus hợp lệ → reclassify sang kênh 2 (RS-485).
        /// </summary>
        private void HandlePacketReceived(RawPulsePacket packet)
        {
            if (packet == null || packet.Durations.Count == 0) return;

            byte[] decodedBytes = DecodePacketToBytes(packet, out int baudRate, out float bitTime, out string detectedParity, out bool isCheckOk, out bool isMelsecOk, out bool isModbusCrcOk);
            if (decodedBytes == null || decodedBytes.Length == 0) return;

            ModbusFrame? modbusFrame = null;
            if (_modbusRtuParser != null && isModbusCrcOk)
            {
                modbusFrame = _modbusRtuParser.ParseModbusFrame(decodedBytes);
                if (packet.Channel == 0)
                {
                    modbusFrame.SourceDestination = $"Master → Trạm #{modbusFrame.SlaveAddress}";
                }
                else
                {
                    modbusFrame.SourceDestination = $"Trạm #{modbusFrame.SlaveAddress} → Master";
                }
            }

            // ========== RECLASSIFY CHANNEL 0/1 → RS-485 (Reference logic) ==========
            if ((packet.Channel == 0 || packet.Channel == 1) && !isMelsecOk && isModbusCrcOk)
            {
                // CHUYỂN ĐỔI ĐƠN VỊ: packet.Durations của kênh 0/1 đang ở µs (Rs422DemuxService quy đổi
                // tick -> µs cho PulseDecoderService), nhưng Rs485RmtService nay giải mã trong TICK domain
                // (chuẩn reference DemoAppWPF_485: bitTimeTicks = bitTimeUs / TICK_SCALE_US, decode tick thô).
                // Nếu push trực tiếp, DetectBaudrate đọc sai đơn vị (vd bus 9600: bit 104µs rơi vào cụm
                // 88-128 tick -> đoán 38400) và CheckAndUpdateHardwareBaudrate sẽ gửi SET:38400 xuống
                // ESP32, phá luôn capture. Phải đổi µs -> tick (x4) trước khi push.
                var tickDurations = packet.Durations
                    .Select(d => (int)Math.Round(d / Rs422DemuxService.TickScaleUs))
                    .ToList();

                // Gửi xuống Rs485RmtService để giải mã chuẩn Modbus RTU (majority-vote, auto-baud, CRC flexible)
                _rs485RmtService?.PushPulseFrame(tickDurations, packet.Levels);
                // KHÔNG emit FrameDecoded cho RS-422 vì đây không phải khung MELSEC
                return;
            }
            // =======================================================================

            var eventArgs = new PulseDecodedEventArgs
            {
                Channel = packet.Channel,
                DecodedBytes = decodedBytes,
                BaudRate = baudRate,
                BitTimeUs = bitTime,
                DetectedParity = detectedParity,
                IsCheckOk = isCheckOk,
                OriginalPacket = packet,
                ModbusFrame = modbusFrame,
                Timestamp = DateTime.Now
            };

            OnBytesDecoded?.Invoke(packet.Channel, decodedBytes, baudRate);
            FrameDecoded?.Invoke(this, eventArgs);
        }

        public void Dispose()
        {
            if (_demuxService != null)
            {
                _demuxService.OnPacketReceived -= HandlePacketReceived;
            }
            GC.SuppressFinalize(this);
        }
    }
}
