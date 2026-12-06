using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Cấu trúc dữ liệu 32-bit từ ngoại vi RMT của ESP32 (khớp 100% với RmtItem32 trong Form1.cs)
    /// Mỗi phần tử 32-bit chứa 2 xung (mỗi xung gồm 1 bit mức logicban Level và 15 bit thời lượng Duration tính bằng micro-giây).
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct RmtItem32
    {
        public ushort val0;
        public ushort val1;

        public int Duration0 => val0 & 0x7FFF;
        public int Level0 => (val0 >> 15) & 0x01;

        public int Duration1 => val1 & 0x7FFF;
        public int Level1 => (val1 >> 15) & 0x01;
    }

    /// <summary>
    /// Đối tượng chứa kết quả giải mã hoàn chỉnh từ ngoại vi RMT
    /// </summary>
    public class RmtDecodedFrame
    {
        /// <summary>
        /// Mảng byte Hex Modbus bóc tách được
        /// </summary>
        public byte[] ModbusBytes { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Chuỗi Hex biểu diễn mảng byte Modbus (VD: "01 04 02 00 19 79 32")
        /// </summary>
        public string RawHexString => ModbusBytes.Length > 0 ? BitConverter.ToString(ModbusBytes).Replace("-", " ") : string.Empty;

        /// <summary>
        /// Chuỗi cấu hình UART tự nhận diện (VD: "9600 bps, Parity: Even (8E1)")
        /// </summary>
        public string UartConfig { get; set; } = string.Empty;

        /// <summary>
        /// Thời gian 1 bit (T_bit) tính bằng micro-giây (µs)
        /// </summary>
        public float BitTimeUs { get; set; } = 104.1667f;

        /// <summary>
        /// Tốc độ Baudrate tính toán được (VD: 9600)
        /// </summary>
        public int BaudRate { get; set; } = 9600;

        /// <summary>
        /// Danh sách mức logic đo được (1 hoặc 0)
        /// </summary>
        public List<int> Levels { get; set; } = new();

        /// <summary>
        /// Danh sách thời lượng xung đo được tính bằng micro-giây (µs)
        /// </summary>
        public List<int> Durations { get; set; } = new();

        /// <summary>
        /// Kết quả đối chiếu mã CRC-16
        /// </summary>
        public bool IsCrcValid { get; set; }

        public ushort CalculatedCrc { get; set; }
        public ushort ReceivedCrc { get; set; }

        /// <summary>
        /// Phân loại gói tin: "PLC Request", "TK4S Response" / "Slave Response", "Data Frame"
        /// </summary>
        public string FrameType { get; set; } = "Data Frame";

        /// <summary>
        /// Chuỗi giá trị bóc tách (VD: "PV = 25 °C")
        /// </summary>
        public string ValueStr { get; set; } = "---";
    }
}
