namespace MangTruyenThong.Models
{
    /// <summary>
    /// Đại diện cho một mẫu dữ liệu dạng sóng thu thập từ ESP32 Sniffer (thời gian thực)
    /// </summary>
    public class WaveformSample
    {
        /// <summary>
        /// Mốc thời gian (timestamp tính bằng giây hoặc milliseconds từ lúc bắt đầu)
        /// </summary>
        public double Timestamp { get; set; }

        /// <summary>
        /// Giá trị logic hoặc điện áp tín hiệu thu thập được (Kênh RX/TX hoặc Differential Bus A/B)
        /// </summary>
        public double VoltageOrLogicLevel { get; set; }

        /// <summary>
        /// Kênh tín hiệu (0: Channel A/TX, 1: Channel B/RX, ...)
        /// </summary>
        public int ChannelId { get; set; }

        public WaveformSample() { }

        public WaveformSample(double timestamp, double voltageOrLogicLevel, int channelId = 0)
        {
            Timestamp = timestamp;
            VoltageOrLogicLevel = voltageOrLogicLevel;
            ChannelId = channelId;
        }
    }
}
