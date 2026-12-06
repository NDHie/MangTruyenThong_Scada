using System;
using System.Text;
using MangTruyenThong.Models;
using MangTruyenThong.Utils;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Triển khai dịch vụ bóc tách và phân tích khung tin mạng công nghiệp cho 4 giao thức cốt lõi
    /// </summary>
    public class ProtocolParserService : IProtocolParserService
    {
        private static int _globalSequenceCounter = 0;
        private readonly IEthernetParserService _ethernetParser;
        private readonly IModbusRtuParserService _modbusRtuParser;

        public ProtocolParserService(IEthernetParserService? ethernetParser = null, IModbusRtuParserService? modbusRtuParser = null)
        {
            _ethernetParser = ethernetParser ?? new ModbusTcpParserService();
            _modbusRtuParser = modbusRtuParser ?? new ModbusRtuParserService();
        }

        public NetworkFrameItem ParseFrame(byte[] data, NetworkProtocolType protocol, string direction = "Rx", string sourceDest = "")
        {
            return protocol switch
            {
                NetworkProtocolType.Ethernet => ParseEthernetFrame(data, string.IsNullOrEmpty(sourceDest) ? "PLC:502" : sourceDest, "PC:5000", direction),
                NetworkProtocolType.RS232 => ParseRs232Frame(data, direction),
                NetworkProtocolType.RS485 => ParseRs485ModbusFrame(data, direction),
                NetworkProtocolType.RS422 => ParseRs422Frame(data, direction),
                _ => ParseRs232Frame(data, direction)
            };
        }

        public NetworkFrameItem ParseEthernetFrame(byte[] data, string sourceEndpoint, string destEndpoint, string direction = "Rx")
        {
            if (data == null || data.Length == 0)
            {
                int seq = System.Threading.Interlocked.Increment(ref _globalSequenceCounter);
                return new NetworkFrameItem
                {
                    SequenceNumber = seq,
                    Timestamp = DateTime.Now,
                    Protocol = NetworkProtocolType.Ethernet,
                    Direction = direction,
                    SourceDestination = $"{sourceEndpoint} → {destEndpoint}",
                    Length = 0,
                    RawBytes = Array.Empty<byte>(),
                    RawHexString = string.Empty,
                    FrameType = "Empty",
                    ParsedSummary = "Gói tin rỗng",
                    IsValid = false,
                    StatusText = "RỖNG"
                };
            }

            // Sử dụng ModbusTcpParserService bóc tách 4 khối cấu trúc chuẩn và đối soát Checksum
            var parsed = _ethernetParser.ParseFrame(data);
            parsed.SequenceNumber = System.Threading.Interlocked.Increment(ref _globalSequenceCounter);
            parsed.Direction = direction;
            if (!string.IsNullOrEmpty(sourceEndpoint) && !string.IsNullOrEmpty(destEndpoint))
            {
                parsed.SourceDestination = $"{sourceEndpoint} → {destEndpoint}";
            }
            return parsed;
        }

        public NetworkFrameItem ParseRs232Frame(byte[] data, string direction = "Rx")
        {
            int seq = System.Threading.Interlocked.Increment(ref _globalSequenceCounter);
            var item = new NetworkFrameItem
            {
                SequenceNumber = seq,
                Timestamp = DateTime.Now,
                Protocol = NetworkProtocolType.RS232,
                Direction = direction,
                SourceDestination = direction == "Tx" ? "PC (DTE) → Thiết Bị (DCE)" : "Thiết Bị (DCE) → PC (DTE)",
                Length = data?.Length ?? 0,
                RawBytes = data ?? Array.Empty<byte>(),
                RawHexString = ToHexString(data)
            };

            if (data == null || data.Length == 0)
            {
                item.FrameType = "Idle / Empty";
                item.ParsedSummary = "Đường truyền rảnh hoặc không có byte";
                item.IsValid = false;
                item.StatusText = "RỖNG";
                return item;
            }

            string text = GetAsciiString(data);
            if (text.StartsWith("AT", StringComparison.OrdinalIgnoreCase))
            {
                item.FrameType = "AT Command";
                item.ParsedSummary = $"Lệnh điều khiển modem/module: \"{text.Trim()}\"";
            }
            else if (text.StartsWith("$G", StringComparison.OrdinalIgnoreCase))
            {
                item.FrameType = "NMEA Telemetry";
                item.ParsedSummary = $"Khung tin NMEA: \"{text.Trim()}\"";
            }
            else
            {
                item.FrameType = "ASCII / Binary";
                item.ParsedSummary = $"Ký tự: \"{text.Trim()}\" ({data.Length} bytes)";
            }

            item.IsValid = true;
            item.StatusText = "OK";
            return item;
        }

        public NetworkFrameItem ParseRs485ModbusFrame(byte[] data, string direction = "Rx")
        {
            int seq = System.Threading.Interlocked.Increment(ref _globalSequenceCounter);
            var item = _modbusRtuParser.ParseNetworkFrame(data, direction, seq);

            // TẦNG 1 + 2: Áp dụng bộ giải mã sâu dùng chung để bổ sung
            // DecodedFields / CrcDiagnostic / ErrorDiagnostic và giá trị kỹ thuật theo thiết bị.
            ModbusDeepAnalyzer.Shared.ApplyTo(item, direction, NetworkProtocolType.RS485);

            return item;
        }

        public NetworkFrameItem ParseRs422Frame(byte[] data, string direction = "Rx")
        {
            byte channel = direction == "Tx" ? (byte)0 : (byte)1;
            return ParseMelsecFrame(data, channel, direction);
        }

        public NetworkFrameItem ParseMelsecFrame(byte[] data, byte channel = 0, string direction = "Rx", string detectedParity = "None (8N1)")
        {
            int seq = System.Threading.Interlocked.Increment(ref _globalSequenceCounter);
            bool isMaster = channel == 0;
            string sourceDest = isMaster ? "HMI (Chủ) → PLC Mitsubishi FX" : "PLC Mitsubishi FX → HMI";
            string rawHex = ToHexString(data);

            var item = new NetworkFrameItem
            {
                SequenceNumber = seq,
                Timestamp = DateTime.Now,
                Protocol = NetworkProtocolType.RS422,
                Channel = channel,
                Direction = direction,
                SourceDestination = sourceDest,
                Length = data?.Length ?? 0,
                RawBytes = data ?? Array.Empty<byte>(),
                RawHexString = rawHex,
                UartConfigAutoDetected = detectedParity
            };

            if (data == null || data.Length == 0)
            {
                item.FrameType = "Idle";
                item.ParsedSummary = "Đường truyền vi sai 4 dây rảnh";
                item.IsValid = false;
                item.StatusText = "RỖNG";
                return item;
            }

            var decoded = MelsoftSerialFrameDecoder.Decode(data, direction);
            bool isCheckOk = decoded.SumOk;
            string typeDescription = string.IsNullOrEmpty(decoded.CompactFrameType)
                ? "MELSOFT / GOT"
                : decoded.CompactFrameType;

            item.FrameType = typeDescription;
            item.IsValid = isCheckOk;
            item.StatusText = isCheckOk ? "OK" : (decoded.HasEtx ? "LỖI SUM" : "THIẾU ETX");
            item.ParsedSummary = $"{decoded.Summary} | {detectedParity}";

            item.InspectorLines.Add($"[RS-422] Kênh {channel}: {sourceDest} | {decoded.ProtocolDisplayName}");
            item.InspectorLines.Add($"[PHÂN LOẠI] {typeDescription} | Parity: {detectedParity}");
            item.InspectorLines.Add($"[CHECKSUM] Trạng thái: {(isCheckOk ? "HỢP LỆ (OK)" : "LỖI CHECKSUM")}");
            item.InspectorLines.Add($"[DỮ LIỆU HEX] {rawHex} ({data.Length} bytes)");

            // =====================================================================
            // TẦNG 1 + 2: Giải mã sâu DÙNG CHUNG với RS-485.
            // Bộ giải mã tự nhận diện: MELSOFT / GOT Serial (10 02…10 03), MC 4C (F8) hoặc Modbus RTU.
            // =====================================================================
            ModbusDeepAnalyzer.Shared.ApplyTo(item, direction, NetworkProtocolType.RS422);

            return item;
        }

        public bool CheckMelsecSum(byte[]? raw) => MelsoftSerialFrameDecoder.CheckSum(raw);

        public ushort CalculateModbusCrc16(byte[] data, int length)
        {
            return Crc16Utility.CalculateCRC16(data, 0, length);
        }

        public bool ValidateModbusCrc(byte[] frameBytes)
        {
            return Crc16Utility.VerifyCrc16Flexible(frameBytes);
        }

        public string ToHexString(byte[]? data)
        {
            if (data == null || data.Length == 0) return string.Empty;
            return BitConverter.ToString(data).Replace("-", " ");
        }

        private static string GetModbusFunctionName(byte fc) => ModbusDictionary.GetFunctionDescription(fc);

        private static string GetExceptionMeaning(byte code) => ModbusDictionary.GetExceptionDescription(code);

        private static string GetAsciiString(byte[] data)
        {
            var sb = new StringBuilder();
            foreach (byte b in data)
            {
                if (b >= 32 && b <= 126)
                    sb.Append((char)b);
                else
                    sb.Append('.');
            }
            return sb.ToString();
        }
    }
}
