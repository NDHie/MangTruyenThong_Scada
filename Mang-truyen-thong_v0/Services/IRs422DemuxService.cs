using System;
using System.IO.Ports;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Giao diện dịch vụ bóc tách kênh (Demultiplexer) cho luồng truyền thông RS-422 song công (Full-duplex)
    /// </summary>
    public interface IRs422DemuxService
    {
        /// <summary>
        /// Sự kiện kích hoạt khi bóc tách hoàn chỉnh một gói xung RawPulsePacket từ một kênh (Tx hoặc Rx)
        /// </summary>
        event Action<RawPulsePacket>? OnPacketReceived;

        /// <summary>
        /// Sự kiện chuẩn EventHandler cho RawPulsePacket
        /// </summary>
        event EventHandler<RawPulsePacket>? PacketReceived;

        /// <summary>
        /// Sự kiện kích hoạt khi bóc tách được khung xung của kênh RS-485 (2/3) từ bộ tách kênh chung 0xA5.
        /// Tầng trên (Rs485RmtService) sẽ giải mã thành khung Modbus RTU.
        /// </summary>
        event EventHandler<RawPulsePacket>? Rs485FrameReceived;

        /// <summary>
        /// Sự kiện phát nhật ký hệ thống: trạng thái ESP32 (kênh 0xFF) và cảnh báo mất gói (kênh 0xFE).
        /// </summary>
        event Action<string>? SystemLogEmitted;

        /// <summary>
        /// Sự kiện phát ra mỗi khung trạng thái/heartbeat <c>CHANNEL_STATUS (0xFF)</c>.
        /// Payload mang <c>deviceId</c> (biến thể 5 byte) để tầng trên map cổng COM ↔ board ESP32.
        /// </summary>
        event EventHandler<EspStatusInfo>? EspStatusReceived;

        /// <summary>
        /// Sự kiện phát ra khi firmware báo mất gói trên một kênh <c>CHANNEL_OVERFLOW (0xFE)</c>
        /// (UART TX đầy nên một khung xung đã bị bỏ). Tham số là kênh bị mất gói.
        /// </summary>
        event EventHandler<byte>? OverflowAlertReceived;

        /// <summary>Khung trạng thái gần nhất đã bóc tách (null nếu chưa nhận).</summary>
        EspStatusInfo? LastEspStatus { get; }

        /// <summary>
        /// Nạp dữ liệu byte thô vào bộ đệm và thực hiện bóc tách kênh
        /// </summary>
        void PushData(byte[] incomingBytes);

        /// <summary>
        /// Gắn cổng SerialPort để tự động nhận dữ liệu trong sự kiện DataReceived
        /// </summary>
        void AttachSerialPort(SerialPort serialPort);

        /// <summary>
        /// Chỉ lưu tham chiếu cổng SerialPort để gửi lệnh điều khiển (SET:/STATUS)
        /// mà không đăng ký sự kiện DataReceived (tránh tranh đọc byte với MainViewModel).
        /// </summary>
        void SetCommandPort(SerialPort? serialPort);

        /// <summary>
        /// Gỡ kết nối cổng SerialPort
        /// </summary>
        void DetachSerialPort();

        /// <summary>
        /// Xóa sạch bộ đệm nhận
        /// </summary>
        void ResetBuffer();

        /// <summary>
        /// Gửi chuỗi lệnh ASCII "SET:{baud}\n" qua cổng SerialPort.Write() xuống cho vi điều khiển ESP32 cấu hình lại RMT
        /// </summary>
        bool SetHardwareBaudrate(int baudrate, SerialPort? serialPort = null);

        /// <summary>
        /// Gửi chuỗi lệnh ASCII "MODE:{mode}\n" qua cổng SerialPort.Write() xuống ESP32
        /// để chuyển mạch bus cần sniff giữa RS-422 và RS-485 ("MODE:422\n" / "MODE:485\n").
        /// </summary>
        bool SetHardwareMode(string mode, SerialPort? serialPort = null);
    }
}
