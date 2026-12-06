using System;
using System.Collections.Generic;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Gói dữ liệu xung nhịp thô bóc tách từ luồng truyền thông song công RS-422 (Full-duplex).
    /// Đại diện cho một khung xung của một kênh cụ thể (0 = Tx, 1 = Rx).
    /// </summary>
    public class RawPulsePacket
    {
        /// <summary>
        /// Kênh truyền thông: 0 = Kênh Tx (Host/Master phát), 1 = Kênh Rx (Slave/Thiết bị phản hồi)
        /// </summary>
        public byte Channel { get; set; }

        /// <summary>
        /// Tên hiển thị định danh kênh:
        /// 0 = RS-422 Tx (HMI→PLC), 1 = RS-422 Rx (PLC→HMI),
        /// 2 = RS-485 Master Poll, 3 = RS-485 Slave Resp
        /// </summary>
        public string ChannelName => Channel switch
        {
            0 => "Kênh Tx (Ch0 - HMI→PLC)",
            1 => "Kênh Rx (Ch1 - PLC→HMI)",
            2 => "RS-485 Poll (Ch2 - Master)",
            3 => "RS-485 Resp (Ch3 - Slave)",
            _ => $"Kênh {Channel}"
        };

        /// <summary>
        /// Danh sách thời lượng xung tính bằng micro-giây (µs)
        /// </summary>
        public List<int> Durations { get; set; } = new();

        /// <summary>
        /// Danh sách mức logic đo được (1 hoặc 0)
        /// </summary>
        public List<byte> Levels { get; set; } = new();

        /// <summary>
        /// Mốc thời gian bóc tách gói tin
        /// </summary>
        public DateTime Timestamp { get; set; } = DateTime.Now;

        /// <summary>
        /// Tổng thời lượng xung của gói tin tính bằng micro-giây (µs)
        /// </summary>
        public long TotalDurationUs
        {
            get
            {
                long sum = 0;
                for (int i = 0; i < Durations.Count; i++)
                {
                    sum += Durations[i];
                }
                return sum;
            }
        }
    }
}
