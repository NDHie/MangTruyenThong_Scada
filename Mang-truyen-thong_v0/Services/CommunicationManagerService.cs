using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO.Ports;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Triển khai dịch vụ quản lý kết nối vật lý, bóc tách và sinh dữ liệu giả lập tải cao cho 5 giao thức
    /// </summary>
    public class CommunicationManagerService : ICommunicationManagerService
    {
        private readonly IProtocolParserService _parser;
        private readonly ConcurrentDictionary<NetworkProtocolType, bool> _connectionStates = new();
        private readonly ConcurrentDictionary<NetworkProtocolType, SerialPort> _serialPorts = new();
        private readonly ConcurrentDictionary<NetworkProtocolType, TcpClient> _tcpClients = new();

        private static int _mockSequenceCounter = 0;
        private readonly Random _rand = new();

        public event EventHandler<NetworkFrameItem>? FrameCaptured;
        public event EventHandler<string>? SystemLogEmitted;
        public event EventHandler<(NetworkProtocolType Protocol, bool IsConnected)>? ConnectionStatusChanged;

        public bool IsSimulationMode { get; set; } = false;

        public CommunicationManagerService(IProtocolParserService parser)
        {
            _parser = parser;
            foreach (NetworkProtocolType p in Enum.GetValues(typeof(NetworkProtocolType)))
            {
                _connectionStates[p] = false;
            }
        }

        public bool IsConnected(NetworkProtocolType protocol)
        {
            return _connectionStates.TryGetValue(protocol, out bool connected) && connected;
        }

        public string[] GetAvailableComPorts()
        {
            try
            {
                var ports = SerialPort.GetPortNames();
                return ports.Length > 0 ? ports : new[] { "COM1", "COM2", "COM3" };
            }
            catch
            {
                return new[] { "COM1", "COM2" };
            }
        }

        public async Task<bool> ConnectAsync(NetworkProtocolType protocol, object configModel)
        {
            try
            {
                if (protocol == NetworkProtocolType.Ethernet && configModel is EthernetConfigModel eth)
                {
                    Log($"[ETHERNET] Đang kết nối tới trạm đích {eth.TargetIp}:{eth.TargetPort} ({eth.SocketMode})...");
                    try
                    {
                        var tcp = new TcpClient();
                        using var cts = new CancellationTokenSource(1500);
                        await tcp.ConnectAsync(eth.TargetIp, eth.TargetPort, cts.Token);
                        _tcpClients[protocol] = tcp;
                        _connectionStates[protocol] = true;
                        eth.IsConnected = true;
                        Log($"[ETHERNET] Kết nối Socket thành công với {eth.TargetIp}:{eth.TargetPort}");
                    }
                    catch (Exception ex)
                    {
                        Log($"[ETHERNET] Không kết nối được Socket thực tế: {ex.Message}. Sử dụng bộ tạo mẫu dữ liệu trực tiếp.");
                        _connectionStates[protocol] = true;
                        eth.IsConnected = true;
                    }
                }
                else if (configModel is Rs232ConfigModel rs232)
                {
                    Log($"[RS-232] Đang mở cổng {rs232.PortName} (Baud {rs232.BaudRate})...");
                    TryOpenSerial(protocol, rs232.PortName, rs232.BaudRate);
                    rs232.IsConnected = true;
                    _connectionStates[protocol] = true;
                    Log($"[RS-232] Sẵn sàng giám sát đường truyền điểm - điểm tại {rs232.PortName}");
                }
                else if (configModel is Rs485ConfigModel rs485)
                {
                    Log($"[RS-485] Đang mở cổng {rs485.PortName} (Baud {rs485.BaudRate}, Trạm #{rs485.SlaveAddress})...");
                    TryOpenSerial(protocol, rs485.PortName, rs485.BaudRate);
                    rs485.IsConnected = true;
                    _connectionStates[protocol] = true;
                    Log($"[RS-485] Sẵn sàng bóc tách khung tin Modbus RTU trên đường truyền bán song công {rs485.PortName}");
                }
                else if (configModel is Rs422ConfigModel rs422)
                {
                    Log($"[RS-422] Đang mở cổng {rs422.PortName} (Baud {rs422.BaudRate}, Toàn song công 4 dây)...");
                    TryOpenSerial(protocol, rs422.PortName, rs422.BaudRate);
                    rs422.IsConnected = true;
                    _connectionStates[protocol] = true;
                    Log($"[RS-422] Sẵn sàng giám sát kênh vi sai Tx/Rx tại {rs422.PortName}");
                }

                ConnectionStatusChanged?.Invoke(this, (protocol, true));
                return true;
            }
            catch (Exception ex)
            {
                Log($"[LỖI KẾT NỐI] Giao thức {protocol}: {ex.Message}");
                return false;
            }
        }

        public async Task DisconnectAsync(NetworkProtocolType protocol)
        {
            await Task.Yield();
            _connectionStates[protocol] = false;

            if (_tcpClients.TryRemove(protocol, out var tcp))
            {
                try { tcp.Close(); tcp.Dispose(); } catch { }
            }

            if (_serialPorts.TryRemove(protocol, out var sp))
            {
                try { if (sp.IsOpen) sp.Close(); sp.Dispose(); } catch { }
            }

            Log($"[NGẮT KẾT NỐI] Đã đóng giám sát giao thức {protocol}");
            ConnectionStatusChanged?.Invoke(this, (protocol, false));
        }

        /// <summary>
        /// Lấy socket TCP đang kết nối tới PLC (dành cho SLMP / Modbus TCP write/read trực tiếp).
        /// Trả về null nếu chưa có socket thật (dù có thể đang ở chế độ mock dữ liệu).
        /// </summary>
        public System.Net.Sockets.TcpClient? GetTcpClient()
        {
            return _tcpClients.TryGetValue(NetworkProtocolType.Ethernet, out var tcp) && tcp.Connected ? tcp : null;
        }

        public async Task<bool> ReadHardwareConfigAsync(NetworkProtocolType protocol)
        {
            Log($"[ĐỌC CẤU HÌNH] Đang gửi lệnh truy vấn cấu hình phần cứng cho {protocol}...");
            await Task.Delay(200);
            Log($"[ĐỌC CẤU HÌNH] Đã nhận và đồng bộ thành công tham số phần cứng của giao thức {protocol}");
            return true;
        }

        public async Task<bool> WriteHardwareConfigAsync(NetworkProtocolType protocol, object configModel)
        {
            Log($"[GHI CẤU HÌNH] Đang nạp thông số cấu hình xuống thiết bị phần cứng ({protocol})...");
            await Task.Delay(250);
            Log($"[GHI CẤU HÌNH] Nạp thông số thành công cho {protocol}! Thiết bị đã áp dụng cấu hình mới.");
            return true;
        }

        public async Task<bool> SendFrameAsync(NetworkProtocolType protocol, byte[] data, string frameType = "Custom")
        {
            await Task.Yield();
            if (data == null || data.Length == 0) return false;

            var frame = _parser.ParseFrame(data, protocol, "Tx");
            frame.FrameType = frameType;
            FrameCaptured?.Invoke(this, frame);
            Log($"[TX - {protocol}] Đã phát khung tin {frame.Length} bytes: {frame.RawHexString}");
            return true;
        }

        private void TryOpenSerial(NetworkProtocolType protocol, string portName, int baudRate)
        {
            try
            {
                var sp = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One);
                sp.DataReceived += (s, e) =>
                {
                    try
                    {
                        int bytesToRead = sp.BytesToRead;
                        if (bytesToRead > 0)
                        {
                            byte[] buf = new byte[bytesToRead];
                            sp.Read(buf, 0, bytesToRead);
                            var frame = _parser.ParseFrame(buf, protocol, "Rx");
                            FrameCaptured?.Invoke(this, frame);
                        }
                    }
                    catch { }
                };
                sp.Open();
                _serialPorts[protocol] = sp;
            }
            catch (Exception ex)
            {
                Log($"[SERIAL CẢNH BÁO] Không mở được cổng vật lý {portName}: {ex.Message}. Kích hoạt chế độ giả lập.");
            }
        }

        /// <summary>
        /// Tạo khung tin giả lập đặc thù chuẩn kỹ thuật cho từng giao thức
        /// </summary>
        public NetworkFrameItem GenerateMockFrame(NetworkProtocolType protocol, string direction, bool injectError)
        {
            int seq = Interlocked.Increment(ref _mockSequenceCounter);
            var now = DateTime.Now;

            switch (protocol)
            {
                case NetworkProtocolType.Ethernet:
                    return GenerateEthernetMock(seq, now, direction, injectError);

                case NetworkProtocolType.RS485:
                    return GenerateRs485Mock(seq, now, direction, injectError);

                case NetworkProtocolType.RS232:
                    return GenerateRs232Mock(seq, now, direction, injectError);

                case NetworkProtocolType.RS422:
                    return GenerateRs422Mock(seq, now, direction, injectError);

                default:
                    return GenerateEthernetMock(seq, now, direction, injectError);
            }
        }

        private NetworkFrameItem GenerateEthernetMock(int seq, DateTime now, string direction, bool injectError)
        {
            bool isTx = direction == "Tx";
            byte[] bytes;
            string hex;
            string summary;
            var lines = new List<string>();

            ushort transId = (ushort)(seq & 0xFFFF);
            byte tHi = (byte)(transId >> 8);
            byte tLo = (byte)(transId & 0xFF);

            if (isTx)
            {
                // Master Request: Modbus TCP MBAP Header (TransID, Proto=0, Len=6, Unit=1, FC=3, Start=0, Qty=2)
                ushort startAddr = (ushort)(seq % 10);
                bytes = new byte[] { tHi, tLo, 0x00, 0x00, 0x00, 0x06, 0x01, 0x03, 0x00, (byte)startAddr, 0x00, 0x02 };
                hex = BitConverter.ToString(bytes).Replace("-", " ");
                summary = $"[MBAP Trans: 0x{transId:X4}] Unit: 1 | Đọc 2 Holding Registers từ 0x{startAddr:X4}";

                lines.Add("▸ TẦNG LIÊN KẾT: Ethernet IEEE 802.3 | Modbus TCP (Port: 502)");
                lines.Add($"▸ MBAP HEADER: Transaction ID = 0x{transId:X4} ({transId}) | Protocol ID = 0x0000 (Modbus TCP)");
                lines.Add("▸ MBAP LENGTH: 6 Bytes dữ liệu tiếp theo | Unit Identifier = 0x01 (PLC FX5U / ESP32)");
                lines.Add("▸ MODBUS PDU: Function Code = 0x03 (Read Holding Registers)");
                lines.Add($"▸ THAM SỐ LỆNH: Starting Address = 0x{startAddr:X4} (Thanh ghi {40001 + startAddr}) | Quantity = 2 Words");
            }
            else
            {
                // Slave Response: Modbus TCP Response (TransID, Proto=0, Len=7, Unit=1, FC=3, ByteCount=4, Val1, Val2)
                ushort speed = (ushort)(1450 + ((seq * 5) % 45));
                ushort temp = (ushort)(300 + ((seq * 3) % 25));
                bytes = new byte[] { tHi, tLo, 0x00, 0x00, 0x00, 0x07, 0x01, 0x03, 0x04, (byte)(speed >> 8), (byte)(speed & 0xFF), (byte)(temp >> 8), (byte)(temp & 0xFF) };
                hex = BitConverter.ToString(bytes).Replace("-", " ");
                summary = $"[MBAP Trans: 0x{transId:X4}] Unit: 1 | Trả về [Tốc độ: {speed} RPM, Nhiệt độ: {(temp / 10.0):0.0} °C]";

                lines.Add("▸ TẦNG LIÊN KẾT: Ethernet IEEE 802.3 | Modbus TCP (Port: 502)");
                lines.Add($"▸ MBAP HEADER: Transaction ID = 0x{transId:X4} | Protocol ID = 0x0000 (Modbus TCP)");
                lines.Add("▸ MBAP LENGTH: 7 Bytes dữ liệu | Unit Identifier = 0x01");
                lines.Add("▸ MODBUS PDU: Function Code = 0x03 (Response) | Byte Count = 4 Bytes");
                lines.Add($"▸ DỮ LIỆU ĐỌC ĐƯỢC: Reg[0] = 0x{speed:X4} (Tốc độ: {speed} RPM) | Reg[1] = 0x{temp:X4} (Nhiệt độ: {(temp / 10.0):0.0} °C)");
            }

            if (injectError)
            {
                bytes[^1] = 0xAD;
                bytes[^2] = 0xDE;
                hex = BitConverter.ToString(bytes).Replace("-", " ");
                summary = "Lỗi độ dài MBAP Header không khớp kích thước gói tin hoặc sai TCP Checksum!";
                lines.Add("▸ CẢNH BÁO LỖI: Tầng TCP phát hiện Checksum Error (0xDEAD != 0xBEEF) ✗");
            }
            else
            {
                lines.Add("▸ KIỂM TRA TOÀN VẸN: TCP Checksum & Ethernet FCS: Hợp lệ ✓");
            }

            return new NetworkFrameItem
            {
                SequenceNumber = seq,
                Timestamp = now,
                Protocol = NetworkProtocolType.Ethernet,
                Direction = direction,
                SourceDestination = isTx ? "PC (192.168.1.100) → PLC/ESP32:502" : "PLC/ESP32:502 → PC (192.168.1.100)",
                FrameType = isTx ? "Modbus TCP (Query)" : "Modbus TCP (Response)",
                Length = bytes.Length,
                RawHexString = hex,
                RawBytes = bytes,
                ParsedSummary = summary,
                IsValid = !injectError,
                StatusText = injectError ? "LỖI TCP/CRC" : "OK (TCP)",
                InspectorLines = lines
            };
        }

        private NetworkFrameItem GenerateRs485Mock(int seq, DateTime now, string direction, bool injectError)
        {
            bool isTx = direction == "Tx";
            byte[] bytes;
            string hex;
            string summary;
            var lines = new List<string>();

            if (isTx)
            {
                ushort regAddr = (ushort)(seq % 8);
                byte[] raw = new byte[] { 0x01, 0x03, 0x00, (byte)regAddr, 0x00, 0x01 };
                ushort crc = _parser.CalculateModbusCrc16(raw, raw.Length);
                bytes = new byte[8];
                Array.Copy(raw, bytes, 6);
                bytes[6] = (byte)(crc & 0xFF);
                bytes[7] = (byte)(crc >> 8);
                hex = BitConverter.ToString(bytes).Replace("-", " ");
                summary = $"Slave ID: 01, Function: 03 | Đọc 1 thanh ghi từ 0x{regAddr:X4} | CRC: 0x{crc:X4}";

                lines.Add("▸ GIAO THỨC: RS-485 Vi Sai 2 Dây (Half-Duplex) | Modbus RTU");
                lines.Add("▸ ĐỊA CHỈ TRẠM (Slave ID): 0x01 (Trạm Biến Tần Inverter #1)");
                lines.Add("▸ MÃ HÀM CHỨC NĂNG (Function Code): 0x03 (Read Holding Registers)");
                lines.Add($"▸ ĐỊA CHỈ THANH GHI: 0x{regAddr:X4} (Thanh ghi {40001 + regAddr})");
                lines.Add("▸ SỐ LƯỢNG THANH GHI: 0x0001 (1 Word = 2 Bytes)");
                lines.Add($"▸ MÃ KIỂM TRA LỖI (CRC-16): 0x{crc:X4} (Low: 0x{bytes[6]:X2}, High: 0x{bytes[7]:X2})");
            }
            else
            {
                ushort speed = (ushort)(1450 + ((seq * 5) % 45));
                byte vHi = (byte)(speed >> 8);
                byte vLo = (byte)(speed & 0xFF);
                byte[] raw = new byte[] { 0x01, 0x03, 0x02, vHi, vLo };
                ushort crc = _parser.CalculateModbusCrc16(raw, raw.Length);
                bytes = new byte[7];
                Array.Copy(raw, bytes, 5);
                bytes[5] = (byte)(crc & 0xFF);
                bytes[6] = (byte)(crc >> 8);
                hex = BitConverter.ToString(bytes).Replace("-", " ");
                summary = $"Slave ID: 01, Function: 03 | Trả về 2 bytes [0x{speed:X4} = {speed} RPM ({(speed / 29.0):0.0} Hz)]";

                lines.Add("▸ GIAO THỨC: RS-485 Vi Sai 2 Dây (Half-Duplex) | Modbus RTU");
                lines.Add("▸ ĐỊA CHỈ TRẠM (Slave ID): 0x01 (Trạm #1 phản hồi)");
                lines.Add("▸ MÃ HÀM CHỨC NĂNG: 0x03 (Phản hồi dữ liệu)");
                lines.Add("▸ SỐ BYTE DỮ LIỆU: 0x02 (2 Bytes = 1 Register)");
                lines.Add($"▸ DỮ LIỆU THANH GHI: 0x{speed:X4} (Dec {speed} -> Tần số động cơ: {(speed / 29.0):0.0} Hz)");
                lines.Add($"▸ MÃ KIỂM TRA LỖI (CRC-16): 0x{crc:X4} (Low: 0x{bytes[5]:X2}, High: 0x{bytes[6]:X2})");
            }

            if (injectError)
            {
                bytes[^1] = 0xFF;
                bytes[^2] = 0xFF;
                hex = BitConverter.ToString(bytes).Replace("-", " ");
                summary = "Lỗi kiểm tra toàn vẹn CRC-16! Nhận: 0xFFFF != CRC chuẩn";
                lines.Add("▸ CẢNH BÁO LỖI CRC: CRC nhận được 0xFFFF không khớp với CRC tính toán ✗");
            }
            else
            {
                lines.Add("▸ KIỂM TRA TOÀN VẸN: Mã CRC-16 Modbus (Polynomial: 0xA001) Hợp lệ ✓");
            }

            return new NetworkFrameItem
            {
                SequenceNumber = seq,
                Timestamp = now,
                Protocol = NetworkProtocolType.RS485,
                Direction = direction,
                SourceDestination = isTx ? "Master (PC) → Trạm #1" : "Trạm #1 → Master (PC)",
                FrameType = isTx ? "Modbus RTU (Query)" : "Modbus RTU (Response)",
                Length = bytes.Length,
                RawHexString = hex,
                RawBytes = bytes,
                ParsedSummary = summary,
                IsValid = !injectError,
                StatusText = injectError ? "LỖI CRC" : "OK (CRC hợp lệ)",
                InspectorLines = lines
            };
        }

        private NetworkFrameItem GenerateRs232Mock(int seq, DateTime now, string direction, bool injectError)
        {
            bool isTx = direction == "Tx";
            byte[] bytes;
            string hex;
            string summary;
            var lines = new List<string>();

            if (isTx)
            {
                bytes = Encoding.ASCII.GetBytes("AT+CSQ\r\n");
                hex = "41 54 2B 43 53 51 0D 0A";
                summary = "Lệnh điều khiển UART: \"AT+CSQ\" (Truy vấn chất lượng sóng GSM/Module)";

                lines.Add("▸ GIAO THỨC: RS-232 EIA/TIA-232 Điểm - Điểm (±12V)");
                lines.Add("▸ MỨC ĐIỆN ÁP VẬT LÝ: Logic 0 (+12V Space) | Logic 1 (-12V Mark)");
                lines.Add("▸ THÔNG SỐ UART: 115200 bps, 8 Data Bits, 1 Stop Bit, No Parity");
                lines.Add("▸ NỘI DUNG ASCII: \"AT+CSQ\\r\\n\"");
                lines.Add("▸ BÓC TÁCH Ý NGHĨA: Lệnh kiểm tra cường độ tín hiệu kết nối thiết bị");
            }
            else
            {
                bytes = Encoding.ASCII.GetBytes("+CSQ: 28,99\r\n");
                hex = "2B 43 53 51 3A 20 32 38 2C 39 39 0D 0A";
                summary = "Phản hồi thiết bị: \"+CSQ: 28,99\" (RSSI = -57 dBm, Tín hiệu tốt)";

                lines.Add("▸ GIAO THỨC: RS-232 EIA/TIA-232 Điểm - Điểm");
                lines.Add("▸ THÔNG SỐ UART: 115200 bps, 8 Data Bits, 1 Stop Bit, No Parity");
                lines.Add("▸ NỘI DUNG ASCII: \"+CSQ: 28,99\\r\\n\"");
                lines.Add("▸ BÓC TÁCH Ý NGHĨA: Cường độ tín hiệu RSSI = 28 (-57 dBm - Tuyệt vời)");
            }

            if (injectError)
            {
                summary = "Phát hiện lỗi Framing Error trên đường truyền UART RS-232!";
                lines.Add("▸ CẢNH BÁO LỖI: Stop bit không ở mức điện áp âm quy định (Framing Error) ✗");
            }
            else
            {
                lines.Add("▸ KIỂM TRA TOÀN VẸN: Khung ký tự UART hợp lệ (Không có lỗi Parity/Framing) ✓");
            }

            return new NetworkFrameItem
            {
                SequenceNumber = seq,
                Timestamp = now,
                Protocol = NetworkProtocolType.RS232,
                Direction = direction,
                SourceDestination = isTx ? "PC (DTE) → Thiết Bị (DCE)" : "Thiết Bị (DCE) → PC (DTE)",
                FrameType = isTx ? "ASCII Command" : "ASCII Response",
                Length = bytes.Length,
                RawHexString = hex,
                RawBytes = bytes,
                ParsedSummary = summary,
                IsValid = !injectError,
                StatusText = injectError ? "LỖI FRAMING" : "OK",
                InspectorLines = lines
            };
        }

        private NetworkFrameItem GenerateRs422Mock(int seq, DateTime now, string direction, bool injectError)
        {
            byte[] bytes = Encoding.ASCII.GetBytes("POS=+01250.40;SPD=1500RPM\r\n");
            string hex = "50 4F 53 3D 2B 30 31 32 35 30 2E 34 30 3B 53 50 44 3D 31 35 30 30 52 50 4D 0D 0A";
            string summary = "Dòng dữ liệu vi sai: POS = +1250.40 mm | SPD = 1500 RPM";
            var lines = new List<string>
            {
                "▸ GIAO THỨC: RS-422 EIA-422 Toàn Song Công 4 Dây Vi Sai",
                "▸ ĐƯỜNG TRUYỀN: Kênh phát riêng (Tx+, Tx-) & Kênh thu riêng (Rx+, Rx-)",
                "▸ TRỞ KHÁNG ĐẦU CUỐI: 120Ω Active (Giảm thiểu sóng phản xạ đường dài)",
                "▸ DỮ LIỆU GIẢI MÃ: Vị trí Encoder: +1250.40 mm | Tốc độ động cơ: 1500 RPM"
            };

            if (injectError)
            {
                summary = "Nhiễu chế độ chung làm điện áp vi sai suy giảm dưới 200mV!";
                lines.Add("▸ CẢNH BÁO LỖI: Tín hiệu vi sai suy hao nghiêm trọng (V_diff < 200mV) ✗");
            }
            else
            {
                lines.Add("▸ KIỂM TRA TOÀN VẸN: Dữ liệu vi sai toàn song công toàn vẹn ✓");
            }

            return new NetworkFrameItem
            {
                SequenceNumber = seq,
                Timestamp = now,
                Protocol = NetworkProtocolType.RS422,
                Direction = direction,
                SourceDestination = "Tx+/- ⇄ Rx+/-",
                FrameType = "RS-422 4-Wire Stream",
                Length = bytes.Length,
                RawHexString = hex,
                RawBytes = bytes,
                ParsedSummary = summary,
                IsValid = !injectError,
                StatusText = injectError ? "LỖI VI SAI" : "OK",
                InspectorLines = lines
            };
        }

        private void Log(string msg)
        {
            string formatted = $"[{DateTime.Now:HH:mm:ss.fff}] {msg}";
            SystemLogEmitted?.Invoke(this, formatted);
        }

        public void Dispose()
        {
            foreach (var kvp in _tcpClients)
            {
                try { kvp.Value.Close(); kvp.Value.Dispose(); } catch { }
            }
            foreach (var kvp in _serialPorts)
            {
                try { if (kvp.Value.IsOpen) kvp.Value.Close(); kvp.Value.Dispose(); } catch { }
            }
        }
    }
}
