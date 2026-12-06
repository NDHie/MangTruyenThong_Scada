using System;
using System.Collections.Generic;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Chứa mảng dữ liệu tín hiệu vật lý đa kênh (TTL, RS-232, RS-485 vi sai) phục vụ vẽ đồ thị và phân tích
    /// </summary>
    public class PhysicalSignalData
    {
        /// <summary>
        /// Mảng trục thời gian t (tính bằng giây)
        /// </summary>
        public double[] TimeArray { get; set; } = Array.Empty<double>();

        /// <summary>
        /// Tín hiệu Logic TTL: Mức 0 -> 0.0V, Mức 1 -> +3.3V
        /// </summary>
        public double[] VoltageTTL { get; set; } = Array.Empty<double>();

        /// <summary>
        /// Tín hiệu RS-232: Mức 0 -> +12.0V (SPACE), Mức 1 -> -12.0V (MARK/IDLE)
        /// </summary>
        public double[] VoltageRS232 { get; set; } = Array.Empty<double>();

        /// <summary>
        /// Tín hiệu dây RS-485 Kênh A: Mức 1 -> 2.0V, Mức 0 -> 3.5V
        /// </summary>
        public double[] VoltageRS485_A { get; set; } = Array.Empty<double>();

        /// <summary>
        /// Tín hiệu dây RS-485 Kênh B: Mức 1 -> 3.0V, Mức 0 -> 1.5V
        /// </summary>
        public double[] VoltageRS485_B { get; set; } = Array.Empty<double>();

        /// <summary>
        /// Tín hiệu Vi sai RS-485 V_AB = V_A - V_B: Mức 1 -> -1.0V (MARK/IDLE), Mức 0 -> +2.0V (SPACE)
        /// </summary>
        public double[] VoltageRS485_Diff { get; set; } = Array.Empty<double>();

        /// <summary>
        /// Chu kỳ của 1 bit: T_bit = 1.0 / BaudRate (giây)
        /// </summary>
        public double BitPeriod { get; set; }

        /// <summary>
        /// Thời gian khoảng lặng t3.5 tiêu chuẩn giữa 2 khung Modbus: >= 3.5 * 11 * T_bit
        /// </summary>
        public double T35DurationSeconds { get; set; }

        /// <summary>
        /// Mốc thời gian chuyển tiếp giữa các bit phục vụ vẽ đường phân cách gióng đứng
        /// </summary>
        public List<double> BitTransitionTimes { get; set; } = new();

        /// <summary>
        /// Nhãn định danh từng bit (START, D0-D7, PARITY, STOP, ByteIndex)
        /// </summary>
        public List<(double TimeCenter, string Label, UartBitType BitType, int ByteIndex)> BitLabels { get; set; } = new();
    }
}
