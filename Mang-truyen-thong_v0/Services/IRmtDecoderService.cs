using System;
using System.Collections.Generic;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Giao diện dịch vụ giải mã xung thực tế từ ngoại vi RMT (Remote Control Peripheral) của ESP32.
    /// Tự động dò tìm Baudrate, quét giải mã đồng thời 8E1/8O1/8N1, và đối soát toàn vẹn CRC-16.
    /// </summary>
    public interface IRmtDecoderService
    {
        /// <summary>
        /// Sự kiện kích hoạt khi bóc tách thành công một khung tin Modbus hoàn chỉnh từ luồng xung RMT
        /// </summary>
        event EventHandler<RmtDecodedFrame>? FrameDecoded;

        /// <summary>
        /// Xử lý mảng byte thô từ cổng Serial, quét delimiter 0xFF 0xFF 0xFF 0xFF để cắt và giải mã khung
        /// </summary>
        List<RmtDecodedFrame> ProcessRawBytes(byte[] buffer);

        /// <summary>
        /// Thực hiện thuật toán FinalizeFrame: tính T_bit, Baudrate, quét 8E1/8O1/8N1 và kiểm tra CRC-16
        /// </summary>
        RmtDecodedFrame? FinalizeFrame(List<int> levels, List<int> durations);

        /// <summary>
        /// Xóa sạch bộ đệm tích lũy xung đang dở dang
        /// </summary>
        void Reset();
    }
}
