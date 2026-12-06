using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Bản ghi khung tin chuẩn hóa cho DataGrid kiểu Wireshark (Network Frame Monitor)
    /// </summary>
    public class NetworkFrameItem
    {
        public int SequenceNumber { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public string TimeString => Timestamp.ToString("HH:mm:ss.fff");

        public NetworkProtocolType Protocol { get; set; }
        public string ProtocolName => Protocol switch
        {
            NetworkProtocolType.Ethernet => "Ethernet",
            NetworkProtocolType.RS232 => "RS-232",
            NetworkProtocolType.RS485 => "RS-485",
            NetworkProtocolType.RS422 => "RS-422",
            _ => Protocol.ToString()
        };

        /// <summary>
        /// Chiều truyền: "Rx" (Nhận) hoặc "Tx" (Gửi)
        /// </summary>
        public string Direction { get; set; } = "Rx";

        /// <summary>
        /// Kênh RS-422 song công (0 = Master Tx, 1 = Slave Rx)
        /// </summary>
        public byte Channel { get; set; } = 0;

        public string ChannelName => Channel == 0 ? "Kênh 0 (Master Tx)" : "Kênh 1 (Slave Rx)";

        /// <summary>
        /// Nguồn/Đích hoặc Node ID/Địa chỉ (VD: 192.168.1.10:502, Slave 0x01, CAN ID 0x120)
        /// </summary>
        public string SourceDestination { get; set; } = string.Empty;

        /// <summary>
        /// Địa chỉ trạm Slave ID (VD: 0x01 (#1))
        /// </summary>
        public string SlaveId => RawBytes.Length > 0 ? $"0x{RawBytes[0]:X2} (#{RawBytes[0]})" : (!string.IsNullOrEmpty(SourceDestination) ? SourceDestination : "---");

        /// <summary>
        /// Raw Slave ID byte (for filtering by device).
        /// </summary>
        public byte SlaveIdByte => RawBytes.Length > 0 ? RawBytes[0] : (byte)0;

        /// <summary>
        /// Loại khung tin / Mã hàm (VD: Modbus TCP, Modbus RTU 0x03, CAN 2.0B, ASCII)
        /// </summary>
        public string FrameType { get; set; } = string.Empty;

        /// <summary>
        /// Mã hàm Modbus ngắn gọn (VD: 0x03 (Read))
        /// </summary>
        public string FunctionCode => RawBytes.Length > 1 ? $"0x{RawBytes[1]:X2}" : (!string.IsNullOrEmpty(FrameType) ? FrameType : "---");

        public string SlaveAddressHex => RawBytes.Length > 0 ? $"{RawBytes[0]:X2}" : "--";
        public string FunctionCodeHex => RawBytes.Length > 1 ? $"{RawBytes[1]:X2}" : "--";

        public string FunctionDescription
        {
            get
            {
                if (RawBytes.Length < 2) return !string.IsNullOrEmpty(FrameType) ? FrameType : "--";
                byte fn = RawBytes[1];
                return fn switch
                {
                    0x01 => "0x01 (Read Coils - Đọc cuộn hút)",
                    0x02 => "0x02 (Read Discrete Inputs - Đọc ngõ vào số)",
                    0x03 => "0x03 (Read Holding Registers - Đọc thanh ghi lưu giữ)",
                    0x04 => "0x04 (Read Input Registers - Đọc thanh ghi đầu vào)",
                    0x05 => "0x05 (Write Single Coil - Ghi 1 cuộn hút)",
                    0x06 => "0x06 (Write Single Register - Ghi 1 thanh ghi)",
                    0x0F => "0x0F (Write Multiple Coils - Ghi nhiều cuộn hút)",
                    0x10 => "0x10 (Write Multiple Registers - Ghi nhiều thanh ghi)",
                    _ when (fn & 0x80) != 0 => $"0x{fn:X2} (Exception Response - Báo lỗi ngoại lệ)",
                    _ => $"0x{fn:X2} (Chức năng tùy biến)"
                };
            }
        }

        public string PayloadBytesString
        {
            get
            {
                if (RawBytes.Length <= 4) return "--";
                int payloadLen = RawBytes.Length - 4;
                return BitConverter.ToString(RawBytes, 2, payloadLen).Replace("-", " ");
            }
        }

        public string CrcBytesString
        {
            get
            {
                if (RawBytes.Length < 4) return "--";
                return $"{RawBytes[RawBytes.Length - 2]:X2} {RawBytes[RawBytes.Length - 1]:X2}";
            }
        }

        /// <summary>
        /// Chiều dài dữ liệu (Bytes)
        /// </summary>
        public int Length { get; set; }

        /// <summary>
        /// Chuỗi Hex biểu diễn dữ liệu (VD: 01 03 00 00 00 02 C4 0B)
        /// </summary>
        public string RawHexString { get; set; } = string.Empty;

        /// <summary>
        /// Dữ liệu bóc tách cơ bản (VD: SetSpeed = 50.0 Hz, Temp = 28.5 C, DLC=8)
        /// </summary>
        public string ParsedSummary { get; set; } = string.Empty;

        /// <summary>
        /// Trạng thái tính toàn vẹn (CRC hợp lệ, Checksum OK, ACK)
        /// </summary>
        public bool IsValid { get; set; } = true;

        /// <summary>
        /// Chuỗi trạng thái hiển thị trên DataGrid
        /// </summary>
        public string StatusText { get; set; } = "OK";

        /// <summary>
        /// Độ trễ đo đạc thực tế (ms) cho gói tin (đặc biệt cho Ethernet Matrix 220 hoặc Modbus turnaround)
        /// </summary>
        public double LatencyMs { get; set; }

        public string LatencyText => LatencyMs > 0 ? $"{LatencyMs:F1} ms" : "---";

        /// <summary>
        /// Ảnh snapshot tương ứng với frame (dành cho Camera / Scanner Ethernet)
        /// </summary>
        public System.Windows.Media.Imaging.WriteableBitmap? ImageSnapshot { get; set; }

        /// <summary>
        /// 4 điểm góc tọa độ mã vạch tương ứng với frame
        /// </summary>
        public System.Collections.Generic.IReadOnlyList<System.Windows.Point>? Corners { get; set; }

        /// <summary>
        /// Tóm tắt chỉ số không gian (Tâm, Góc xoay, Kích thước)
        /// </summary>
        public string SpatialSummary { get; set; } = string.Empty;

        public byte[] RawBytes { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Mảng nhị phân các mức logic (0.0 và 1.0) đã được chèn Start/Stop bit/Parity theo chuẩn UART
        /// Dùng cho ScottPlot ánh xạ trực tiếp tọa độ Y vẽ giản đồ xung
        /// </summary>
        public double[] BitStream { get; set; } = Array.Empty<double>();

        /// <summary>
        /// Danh sách các mức logic thực tế đo được từ ngoại vi RMT của ESP32 (0 hoặc 1)
        /// </summary>
        public List<int> RmtLevels { get; set; } = new();

        /// <summary>
        /// Danh sách thời lượng xung thực tế đo được tính bằng micro-giây (µs)
        /// </summary>
        public List<int> RmtDurations { get; set; } = new();

        /// <summary>
        /// Chuỗi cấu hình UART tự động nhận diện từ bộ đọc xung RMT (VD: "9600 bps, Parity: Even (8E1)")
        /// </summary>
        public string UartConfigAutoDetected { get; set; } = string.Empty;

        /// <summary>
        /// Danh sách các dòng phân tích tường minh cho Packet Inspector
        /// </summary>
        public List<string> InspectorLines { get; set; } = new();

        /// <summary>
        /// Danh sách mảng các byte đã bóc tách chi tiết phục vụ tính năng Hovering trên giao diện
        /// </summary>
        public ObservableCollection<ParsedByteItem> ParsedBytes { get; set; } = new();

        /// <summary>
        /// Bảng phân rã trường (Tầng 1 - Deep Packet Parser) phục vụ panel "PHÂN RÃ GÓI TIN"
        /// dùng chung cho cả RS-485 (1 dòng chảy) và RS-422 (2 bảng song song).
        /// </summary>
        public ObservableCollection<ModbusParsedField> DecodedFields { get; set; } = new();

        /// <summary>
        /// Chẩn đoán CRC-16: nhận vs tính toán (VD: "Nhận 0x0BC4 | Tính toán 0x0BC4 (đảo byte TK4S)")
        /// </summary>
        public string CrcDiagnostic { get; set; } = string.Empty;

        /// <summary>
        /// Chẩn đoán lỗi tổng hợp (Exception / CRC fail / Byte Count lệch). Rỗng nếu không có lỗi.
        /// </summary>
        public string ErrorDiagnostic { get; set; } = string.Empty;

        /// <summary>
        /// Danh sách số đo vật lý hiển thị ở cửa sổ giải mã gói tin (chỉ gồm số ĐO THẬT
        /// từ ngoại vi RMT và giá trị TIÊU CHUẨN để đối chiếu — không có số bịa).
        /// Được thiết lập bởi TelemetryPopupWindow khi mở cửa sổ.
        /// </summary>
        public ObservableCollection<PhysicalMeasure> PhysicalItems { get; set; } = new();

        /// <summary>
        /// Văn bản tổng hợp phân tích tường minh hiển thị trên Packet Inspector
        /// </summary>
        public string FormattedInspectorText
        {
            get
            {
                var sb = new System.Text.StringBuilder();

                if (InspectorLines.Count > 0)
                {
                    // Tương thích ngược: ưu tiên các dòng InspectorLines có sẵn
                    foreach (var line in InspectorLines)
                        sb.AppendLine(line);
                }
                else
                {
                    sb.AppendLine($"[Giao Thức] {ProtocolName} | Chiều: {Direction} | {FrameType}");
                    sb.AppendLine($"[Ý Nghĩa] {ParsedSummary}");
                    sb.AppendLine($"[Trạng Thái] {StatusText}");
                }

                if (!string.IsNullOrEmpty(CrcDiagnostic))
                    sb.AppendLine($"[CRC-16] {CrcDiagnostic}");

                if (!string.IsNullOrEmpty(ErrorDiagnostic))
                    sb.AppendLine($"[CHẨN ĐOÁN] {ErrorDiagnostic}");

                return sb.ToString().TrimEnd();
            }
        }
    }
}
