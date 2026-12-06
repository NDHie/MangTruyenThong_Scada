using System;
using System.Collections.Generic;
using System.Linq;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Đối tượng chứa kết quả giải mã hoàn chỉnh từ ngoại vi RMT cho mạng RS-485 bán song công (Half-Duplex),
    /// kèm thông số Auto-Baudrate và phân loại hướng truyền thông Master Request vs Slave Response.
    /// </summary>
    public class Rs485RmtFrame
    {
        public DateTime Timestamp { get; set; } = DateTime.Now;

        /// <summary>
        /// Mảng byte nhị phân đã giải mã từ xung RMT qua thuật toán Phase-Locked
        /// </summary>
        public byte[] RawBytes { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Chuỗi HEX biểu diễn các byte Modbus RTU
        /// </summary>
        public string RawHexString => RawBytes.Length > 0 ? BitConverter.ToString(RawBytes).Replace("-", " ") : string.Empty;

        /// <summary>
        /// Danh sách thời lượng xung đo được từ RMT (µs)
        /// </summary>
        public List<int> Durations { get; set; } = new();

        /// <summary>
        /// Danh sách mức logic đo được từ RMT (1 hoặc 0)
        /// </summary>
        public List<byte> Levels { get; set; } = new();

        /// <summary>
        /// Tốc độ Baudrate tự nhận diện (9600, 19200, 38400, 57600, 115200)
        /// </summary>
        public int BaudRate { get; set; } = 9600;

        /// <summary>
        /// Thời lượng 1 bit trung bình tính bằng micro-giây (µs)
        /// </summary>
        public float BitTimeUs { get; set; } = 104.1667f;

        /// <summary>
        /// Cấu hình khung UART tự nhận diện từ giải mã kép (VD: "8N1" hoặc "8E1/8O1")
        /// </summary>
        public string DetectedParity { get; set; } = "8N1";

        /// <summary>
        /// Cờ xác định khung tin là Lệnh yêu cầu từ Master (Request) hay Phản hồi từ Slave (Response)
        /// </summary>
        public bool IsMasterRequest { get; set; } = true;

        /// <summary>
        /// Hướng truyền dữ liệu: "Tx" (Master gửi) hoặc "Rx" (Slave phản hồi)
        /// </summary>
        public string Direction => IsMasterRequest ? "Tx" : "Rx";

        /// <summary>
        /// Hướng nguồn → đích (VD: "Master → Trạm #1" hoặc "Trạm #1 → Master")
        /// </summary>
        public string SourceDestination { get; set; } = string.Empty;

        /// <summary>
        /// Chuỗi ý nghĩa bóc tách khung tin Modbus RTU
        /// </summary>
        public string ParsedSummary { get; set; } = string.Empty;

        /// <summary>
        /// Tên định danh mã hàm chức năng Modbus
        /// </summary>
        public string FrameType { get; set; } = "Modbus RTU";

        /// <summary>
        /// Trạng thái kiểm tra mã CRC-16
        /// </summary>
        public bool IsCrcValid { get; set; }

        public ushort ChecksumCrc { get; set; }
        public ushort CalculatedCrc { get; set; }

        /// <summary>
        /// Tham chiếu đối tượng ModbusFrame chi tiết (nếu có)
        /// </summary>
        public ModbusFrame? ModbusFrame { get; set; }

        /// <summary>
        /// Chuyển đổi thành NetworkFrameItem để hiển thị trên DataGrid WPF.
        /// Dùng chung bộ giải mã sâu ModbusDeepAnalyzer với RS-422 để hai tab
        /// hiển thị nội dung gói tin theo đúng một chuẩn.
        /// </summary>
        public NetworkFrameItem ToNetworkFrameItem(int sequenceNumber)
        {
            var item = new NetworkFrameItem
            {
                SequenceNumber = sequenceNumber,
                Timestamp = Timestamp,
                Protocol = NetworkProtocolType.RS485,
                Direction = Direction,
                Length = RawBytes.Length,
                RawBytes = RawBytes,
                RawHexString = RawHexString,
                RmtLevels = Levels.ConvertAll(l => (int)l),
                RmtDurations = new List<int>(Durations),
                UartConfigAutoDetected = $"{BaudRate} bps, {DetectedParity}, T_bit={BitTimeUs:F1}µs"
            };

            // ---- TẦNG 1 + 2: Giải mã sâu dùng chung (RS-485 và RS-422) ----
            Services.ModbusDeepAnalyzer.Shared.ApplyTo(item, Direction, NetworkProtocolType.RS485);

            // Giữ nguyên thông tin vật lý đo được từ RMT để hiển thị trên Inspector
            item.InspectorLines.Insert(0, $"[RS-485 BÁN SÔNG CÔNG] {(IsMasterRequest ? "Master Yêu Cầu (Tx)" : "Slave Phản Hồi (Rx)")}");
            item.InspectorLines.Insert(1, $"[AUTO-BAUDRATE] {BaudRate} bps | T_bit = {BitTimeUs:F1} µs | Parity: {DetectedParity} ({Durations.Count} xung)");

            return item;
        }
    }
}
