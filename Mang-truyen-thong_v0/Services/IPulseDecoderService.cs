using System;
using System.Collections.Generic;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Giao diện dịch vụ giải mã xung sang chuỗi byte sử dụng thuật toán Khóa pha (Phase-Locked Decoding)
    /// </summary>
    public interface IPulseDecoderService
    {
        /// <summary>
        /// Sự kiện kích hoạt khi giải mã thành công một chuỗi byte từ xung của một kênh (Tx hoặc Rx)
        /// </summary>
        event EventHandler<PulseDecodedEventArgs>? FrameDecoded;

        /// <summary>
        /// Sự kiện callback nhanh truyền Channel, mảng Byte kết quả và BaudRate
        /// </summary>
        event Action<byte, byte[], int>? OnBytesDecoded;

        /// <summary>
        /// Kích hoạt khi bộ giải mã xác nhận đổi tốc độ Baud thực tế (ổn định 3 khung hợp lệ liên tiếp)
        /// và đã gửi lệnh SET:{baud} xuống ESP32.
        /// </summary>
        event EventHandler<int>? AutoBaudrateChanged;

        /// <summary>
        /// Giải mã trực tiếp một RawPulsePacket thành mảng byte
        /// </summary>
        byte[] DecodePacketToBytes(RawPulsePacket packet, out int baudRate, out float bitTime);

        /// <summary>
        /// Giải mã kép (8-O-1 vs 8-N-1) với tự động nhận diện Parity và kiểm tra Checksum
        /// </summary>
        byte[] DecodePacketToBytes(RawPulsePacket packet, out int baudRate, out float bitTime, out string detectedParity, out bool isCheckOk);

        /// <summary>
        /// Tính toán độ rộng 1 bit (T_bit) và Baudrate dựa trên luật gom cụm
        /// </summary>
        float CalculateBitTime(List<int> durations, out int baudRate);

        /// <summary>
        /// Đồng bộ Baudrate ưu tiên từ cấu hình giao diện (toolbar RS-422) để dự phòng khi gói xung thưa
        /// hoặc có xung nhiễu hẹp, đồng thời tránh cơ chế auto-adapt ghi đè lại cấu hình người dùng.
        /// </summary>
        void SetPreferredBaudrate(int baudrate);
    }
}
