using System.Collections.Generic;
using System.Linq;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Bộ ước lượng độ rộng 1 bit (T_bit) và tốc độ Baud chuẩn công nghiệp cho luồng xung RS-422.
    /// Tách thuần C# (không phụ thuộc SerialPort/WPF) để kiểm thử đơn vị độc lập.
    /// </summary>
    public static class PulseBitTimeEstimator
    {
        public static readonly int[] SupportedBaudrates = { 9600, 19200, 38400, 57600, 115200 };

        /// <summary>
        /// Kiểm tra baudrate có nằm trong danh sách tốc độ UART chuẩn hỗ trợ hay không.
        /// </summary>
        public static bool IsSupportedBaudrate(int? baudrate)
            => baudrate.HasValue && SupportedBaudrates.Contains(baudrate.Value);

        /// <summary>
        /// Trả về độ rộng 1 bit danh định (µs) ứng với tốc độ baud chuẩn.
        /// </summary>
        public static float GetNominalBitTimeUs(int baudrate) => baudrate switch
        {
            115200 => 8.6806f,
            57600  => 17.3611f,
            38400  => 26.0417f,
            19200  => 52.0833f,
            _      => 104.1667f
        };

        /// <summary>
        /// Tính toán T_Bit (µs) và Baudrate từ danh sách Durations của một gói xung.
        /// Khi các cụm xung thưa (không đủ ngưỡng gom cụm) hoặc có nhiễu hẹp lọt vào,
        /// ưu tiên <paramref name="preferredBaudrate"/> nếu đã cấu hình thay vì ép 115200 từ 1 xung nhiễu.
        /// </summary>
        public static float CalculateBitTime(List<int>? durations, int? preferredBaudrate, out int baudRate)
        {
            bool hasPref = IsSupportedBaudrate(preferredBaudrate);
            int fallbackBaud = hasPref ? preferredBaudrate!.Value : 9600;

            if (durations == null || durations.Count == 0)
            {
                baudRate = fallbackBaud;
                return GetNominalBitTimeUs(baudRate);
            }

            // Lọc bỏ xung nhiễu quá hẹp (< 4 µs)
            var validDurations = durations.Where(d => d >= 4).ToList();
            if (validDurations.Count == 0)
            {
                baudRate = fallbackBaud;
                return GetNominalBitTimeUs(baudRate);
            }

            // Gom cụm xung 1-bit theo các dải tốc độ chuẩn công nghiệp
            var cands115k = validDurations.Where(d => d >= 6.5f && d <= 11.5f).ToList();
            var cands57k  = validDurations.Where(d => d >= 14.0f && d <= 21.0f).ToList();
            var cands38k  = validDurations.Where(d => d >= 22.0f && d <= 32.0f).ToList();
            var cands19k  = validDurations.Where(d => d >= 44.0f && d <= 62.0f).ToList();
            var cands9600 = validDurations.Where(d => d >= 88.0f && d <= 120.0f).ToList();

            if (cands115k.Count >= 4) { baudRate = 115200; return (float)cands115k.Average(); }
            if (cands57k.Count >= 4)  { baudRate = 57600;  return (float)cands57k.Average(); }
            if (cands38k.Count >= 4)  { baudRate = 38400;  return (float)cands38k.Average(); }
            if (cands19k.Count >= 3)  { baudRate = 19200;  return (float)cands19k.Average(); }
            if (cands9600.Count >= 3) { baudRate = 9600;   return (float)cands9600.Average(); }

            // Khung thưa xung (VD: gói bị rớt xung/nhiễu trên đường truyền):
            // Nếu người dùng đã chọn Baudrate trên toolbar, giữ nguyên baudrate cấu hình
            // thay vì để 1 xung nhiễu <= 12µs kéo minDur sang 115200 bps.
            if (hasPref)
            {
                baudRate = preferredBaudrate!.Value;
                return GetNominalBitTimeUs(baudRate);
            }

            // Dự phòng khi chưa cấu hình preferredBaudrate: lấy tỷ lệ gần nhất theo minDur
            float minDur = validDurations.Min();
            if (minDur <= 12) baudRate = 115200;
            else if (minDur <= 21) baudRate = 57600;
            else if (minDur <= 35) baudRate = 38400;
            else if (minDur <= 65) baudRate = 19200;
            else baudRate = 9600;

            return GetNominalBitTimeUs(baudRate);
        }
    }
}
