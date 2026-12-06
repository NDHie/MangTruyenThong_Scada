using System;
using System.Collections.Generic;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Chứa thông tin kết quả giải mã từ xung sang mảng byte dữ liệu qua thuật toán Khóa pha (Phase-Locked Decoding)
    /// </summary>
    public class PulseDecodedEventArgs : EventArgs
    {
        /// <summary>
        /// Kênh truyền: 0 = Master phát (Tx), 1 = Slave phát (Rx)
        /// </summary>
        public byte Channel { get; set; }

        /// <summary>
        /// Chiều truyền thông: "Tx" hoặc "Rx"
        /// </summary>
        public string Direction => Channel == 0 ? "Tx" : "Rx";

        /// <summary>
        /// Hướng truyền mặc định tương ứng với kênh
        /// </summary>
        public string SourceDestination => Channel == 0 ? "Master → Slave" : "Slave → Master";

        /// <summary>
        /// Mảng byte dữ liệu đã giải mã được từ xung
        /// </summary>
        public byte[] DecodedBytes { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Chuỗi Hex của mảng byte dữ liệu đã giải mã
        /// </summary>
        public string HexString => DecodedBytes.Length > 0 ? BitConverter.ToString(DecodedBytes).Replace("-", " ") : string.Empty;

        /// <summary>
        /// Tốc độ Baudrate tự động nhận diện từ xung (115200, 57600, 9600 bps)
        /// </summary>
        public int BaudRate { get; set; }

        /// <summary>
        /// Độ rộng 1 bit (T_bit) tính bằng micro-giây (µs)
        /// </summary>
        public float BitTimeUs { get; set; }

        /// <summary>
        /// Cấu hình Parity tự động nhận diện từ xung: "None (8N1)" hoặc "Odd (8O1)"
        /// </summary>
        public string DetectedParity { get; set; } = "None (8N1)";

        /// <summary>
        /// Kết quả kiểm tra tính toàn vẹn (Checksum / CRC)
        /// </summary>
        public bool IsCheckOk { get; set; } = true;

        /// <summary>
        /// Gói xung gốc truyền vào giải mã
        /// </summary>
        public RawPulsePacket? OriginalPacket { get; set; }

        /// <summary>
        /// Khung tin Modbus đã phân tích (nếu có)
        /// </summary>
        public ModbusFrame? ModbusFrame { get; set; }

        /// <summary>
        /// Mốc thời gian giải mã hoàn tất
        /// </summary>
        public DateTime Timestamp { get; set; } = DateTime.Now;
    }
}
