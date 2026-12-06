using System;
using System.Collections.Generic;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Đại diện cho một khung tin Modbus RTU đã phân tích, kèm danh sách chi tiết các bit UART vật lý và thông tin Packet Inspector
    /// </summary>
    public class ModbusFrame
    {
        /// <summary>
        /// Mốc thời gian nhận/phân tích khung tin
        /// </summary>
        public DateTime Timestamp { get; set; } = DateTime.Now;

        /// <summary>
        /// Mảng byte thô nhận được của toàn bộ khung tin (bao gồm cả Slave ID, Function, Payload và 2 byte CRC)
        /// </summary>
        public byte[] RawBytes { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Chuỗi định dạng HEX thể hiện các byte (ví dụ: "01 03 00 00 00 02 C4 0B")
        /// </summary>
        public string RawHexString => RawBytes.Length > 0 ? BitConverter.ToString(RawBytes).Replace("-", " ") : string.Empty;

        /// <summary>
        /// Tên giao thức truyền thông
        /// </summary>
        public string ProtocolName => "Modbus RTU over RS-485";

        /// <summary>
        /// Địa chỉ trạm Slave (1 byte: 1 - 247, 0: Broadcast)
        /// </summary>
        public byte SlaveAddress { get; set; }

        /// <summary>
        /// Chiều truyền thông: Master → Trạm #[ID] (Request) hoặc Trạm #[ID] → Master (Response)
        /// </summary>
        public string SourceDestination { get; set; } = string.Empty;

        /// <summary>
        /// Tên thiết bị tương ứng với Slave ID cho Packet Inspector
        /// </summary>
        public string DeviceName => SlaveAddress switch
        {
            1 => $"0x01 (Biến tần Inverter)",
            2 => $"0x02 (Trạm I/O Mở rộng / Delta VFD)",
            3 => $"0x03 (Cảm biến nhiệt độ/áp suất)",
            0 => "0x00 (Broadcast toàn mạng)",
            _ => $"0x{SlaveAddress:X2} (Thiết bị Modbus Slave #{SlaveAddress})"
        };

        /// <summary>
        /// Mã hàm chức năng Modbus (0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x10,...)
        /// </summary>
        public byte FunctionCode { get; set; }

        /// <summary>
        /// Tên định danh của hàm chức năng (ví dụ: "0x03 (Read Holding Registers)")
        /// </summary>
        public string FunctionName { get; set; } = string.Empty;

        /// <summary>
        /// Phần dữ liệu tải (Data Payload) giữa Function Code và 2 byte CRC
        /// </summary>
        public byte[] DataPayload { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Chuỗi HEX của Data Payload
        /// </summary>
        public string PayloadHexString => DataPayload.Length > 0 ? BitConverter.ToString(DataPayload).Replace("-", " ") : string.Empty;

        /// <summary>
        /// Địa chỉ thanh ghi bóc tách được từ payload (Register Address)
        /// </summary>
        public string RegisterAddressText
        {
            get
            {
                if (DataPayload.Length >= 2)
                {
                    ushort addr = (ushort)((DataPayload[0] << 8) | DataPayload[1]);
                    return $"0x{addr:X4} (Thanh ghi {addr})";
                }
                return "N/A";
            }
        }

        /// <summary>
        /// Giá trị thực tế của Payload / Value (ví dụ: 5000 -> 50.0 Hz)
        /// </summary>
        public string FormattedPayloadValue
        {
            get
            {
                if (FunctionCode == 0x06 && DataPayload.Length >= 4) // Write Single Register
                {
                    ushort regVal = (ushort)((DataPayload[2] << 8) | DataPayload[3]);
                    double freq = regVal / 100.0;
                    return $"{regVal} -> {freq:F1} Hz";
                }
                if (FunctionCode == 0x03 || FunctionCode == 0x04)
                {
                    if (DataPayload.Length >= 4)
                    {
                        ushort qty = (ushort)((DataPayload[2] << 8) | DataPayload[3]);
                        return $"{qty} Thanh ghi (Words)";
                    }
                    if (DataPayload.Length > 0 && DataPayload.Length % 2 == 1) // Response: Byte count + Values
                    {
                        byte byteCount = DataPayload[0];
                        return $"{byteCount} Bytes dữ liệu trả về";
                    }
                }
                return !string.IsNullOrEmpty(ParsedSummary) ? ParsedSummary : (DataPayload.Length > 0 ? PayloadHexString : "Không có dữ liệu");
            }
        }

        /// <summary>
        /// Giá trị 2 byte CRC-16 nhận được từ khung tin (Low byte + High byte ghép thành ushort)
        /// </summary>
        public ushort ChecksumCrc { get; set; }

        /// <summary>
        /// Giá trị CRC-16 tính toán được từ dữ liệu thực tế
        /// </summary>
        public ushort CalculatedCrc { get; set; }

        /// <summary>
        /// Kết quả kiểm tra tính toàn vẹn của khung tin dựa trên mã CRC
        /// </summary>
        public bool IsCrcValid { get; set; }

        /// <summary>
        /// Chuỗi trạng thái CRC hiển thị badge: 0x4B12 (Hợp lệ ✓) hoặc (Lỗi CRC ✗)
        /// </summary>
        public string CrcStatusText => IsCrcValid
            ? $"0x{ChecksumCrc:X4} (Hợp lệ ✓)"
            : $"0x{ChecksumCrc:X4} (Lỗi CRC ✗ - Tính được: 0x{CalculatedCrc:X4})";

        /// <summary>
        /// Cho biết đây là bản tin lỗi ngoại lệ (Exception Response, MSB của FunctionCode = 1)
        /// </summary>
        public bool IsException => (FunctionCode & 0x80) != 0;

        /// <summary>
        /// Chuỗi giải thích nội dung dữ liệu bóc tách được (ví dụ: Start Address = 0, Quantity = 2)
        /// </summary>
        public string ParsedSummary { get; set; } = string.Empty;

        /// <summary>
        /// Khoảng lặng t3.5 tối thiểu yêu cầu giữa 2 khung tin (t3.5 = 3.5 * 10 * Tbit)
        /// </summary>
        public double T35Seconds { get; set; } = 0.0;

        /// <summary>
        /// Danh sách chi tiết các bit UART vật lý phân rã từ khung tin
        /// </summary>
        public List<UartBitItem> Bits { get; set; } = new();

        /// <summary>
        /// Danh sách các byte đã bóc tách phục vụ UI Hovering và giải nghĩa sư phạm
        /// </summary>
        public System.Collections.ObjectModel.ObservableCollection<ParsedByteItem> ParsedBytes { get; set; } = new();
    }
}
