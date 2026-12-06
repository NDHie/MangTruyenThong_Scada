using System;
using System.Collections.Generic;
using System.IO.Ports;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Giao diện dịch vụ xử lý ngoại vi RMT cho mạng RS-485 bán song công (Half-Duplex) với khả năng Auto-Baudrate.
    /// </summary>
    public interface IRs485RmtService
    {
        /// <summary>
        /// Tốc độ Baudrate hiện tại đang được cấu hình trên bộ lọc RMT của vi điều khiển ESP32
        /// </summary>
        int CurrentBaudrate { get; set; }

        /// <summary>
        /// Chỉ hiển thị khung tin có lỗi CRC
        /// </summary>
        bool IsFilterErrorOnly { get; set; }

        /// <summary>
        /// Chỉ hiển thị khung tin có dữ liệu thay đổi (so với khung trước cùng hướng)
        /// </summary>
        bool IsFilterDataChange { get; set; }

        /// <summary>
        /// Sự kiện kích hoạt khi giải mã thành công một khung tin Modbus RTU từ luồng xung RMT
        /// </summary>
        event EventHandler<Rs485RmtFrame>? FrameDecoded;

        /// <summary>
        /// Sự kiện kích hoạt khi tốc độ mạng thay đổi và ổn định sau 3 khung liên tiếp
        /// </summary>
        event EventHandler<int>? AutoBaudrateChanged;

        /// <summary>
        /// Sự kiện phát thông báo nhật ký hệ thống
        /// </summary>
        event Action<string>? SystemLogEmitted;

        /// <summary>
        /// Gắn cổng SerialPort để tự động nhận luồng byte từ cổng COM (921600 bps) hoặc gửi lệnh SET xuống ESP32
        /// </summary>
        void AttachSerialPort(SerialPort serialPort, bool listenDataReceived = false);

        /// <summary>
        /// Gỡ kết nối cổng SerialPort
        /// </summary>
        void DetachSerialPort();

        /// <summary>
        /// Nạp dữ liệu byte thô trực tiếp vào bộ đệm gom khung (Framing)
        /// </summary>
        void PushData(byte[] incomingBytes);

        /// <summary>
        /// Nạp trực tiếp một khung xung RMT đã được gom hoàn chỉnh (từ bộ tách kênh 0xA5, kênh RS-485 2/3).
        /// Mảng durations ở đơn vị TICK (1 tick = 0.25µs). Nếu gọi từ PulseDecoderService (reclassify
        /// kênh 0/1, durations đang ở µs) thì PHẢI đổi µs -> tick trước khi gọi.
        /// </summary>
        void PushPulseFrame(List<int> durations, List<byte> levels);

        /// <summary>
        /// Tự động nhận diện tốc độ Baudrate từ danh sách thời lượng xung Durations (9600, 19200, 38400, 57600, 115200)
        /// </summary>
        int DetectBaudrate(List<int> durations, out float bitTime);

        /// <summary>
        /// Giải mã xung thành chuỗi byte bằng thuật toán Khóa pha (Phase-Locked Decoding)
        /// </summary>
        byte[] DecodePhaseLocked(List<int> durations, List<byte> levels, float bitTime);

        /// <summary>
        /// Bộ giải mã UART chuẩn công nghiệp (giống reference DemoAppWPF, dùng chung với RS-422):
        /// Bám sườn xuống Start Bit, lấy mẫu 3 điểm Majority Voting (35%, 45%, 55%) và bám sườn Stop Bit.
        /// frameSize = 10 cho 8N1, frameSize = 11 cho 8E1/8O1.
        /// </summary>
        List<byte> DecodeUartPure(List<int> durations, List<byte> levels, float bitTime, int frameSize);

        /// <summary>
        /// Gửi chuỗi lệnh ASCII "SET:{baud}\n" xuống vi điều khiển ESP32 qua cổng COM
        /// </summary>
        bool SendBaudrateCommand(int baud);

        /// <summary>
        /// Xóa sạch các bộ đệm đang chờ
        /// </summary>
        void ResetBuffer();
    }
}
