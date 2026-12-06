using System;
using System.IO.Ports;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Event args chứa dữ liệu byte thô nhận được từ cổng Serial của ESP32 Sniffer
    /// </summary>
    public class SerialDataReceivedEventArgs : EventArgs
    {
        public byte[] Data { get; }
        public DateTime Timestamp { get; }

        public SerialDataReceivedEventArgs(byte[] data)
        {
            Data = data;
            Timestamp = DateTime.Now;
        }
    }

    /// <summary>
    /// Interface quản lý giao tiếp Serial Port nhận luồng dữ liệu từ ESP32 Sniffer
    /// </summary>
    public interface ISerialSnifferService : IDisposable
    {
        /// <summary>
        /// Sự kiện kích hoạt khi có mảng byte thô mới nhận được từ cổng COM
        /// </summary>
        event EventHandler<SerialDataReceivedEventArgs>? DataReceived;

        /// <summary>
        /// Sự kiện kích hoạt khi bóc tách được một khung tin Modbus hoàn chỉnh từ luồng xung RMT
        /// </summary>
        event EventHandler<RmtDecodedFrame>? RmtFrameDecoded;

        /// <summary>
        /// Sự kiện thay đổi trạng thái kết nối
        /// </summary>
        event EventHandler<bool>? ConnectionStateChanged;

        /// <summary>
        /// Sự kiện thông báo lỗi kết nối hoặc truyền nhận
        /// </summary>
        event EventHandler<string>? ErrorOccurred;

        /// <summary>
        /// Trạng thái kết nối hiện tại của cổng COM
        /// </summary>
        bool IsConnected { get; }

        /// <summary>
        /// Tên cổng COM đang kết nối
        /// </summary>
        string? CurrentPortName { get; }

        /// <summary>
        /// Tốc độ Baudrate hiện tại
        /// </summary>
        int CurrentBaudRate { get; }

        /// <summary>
        /// Lấy danh sách tất cả các cổng Serial (COM) khả dụng trên hệ thống
        /// </summary>
        string[] GetAvailablePorts();

        /// <summary>
        /// Mở kết nối tới cổng COM của ESP32 Sniffer
        /// </summary>
        /// <param name="portName">Tên cổng (ví dụ: COM3)</param>
        /// <param name="baudRate">Tốc độ baud (mặc định: 921600 cho ngoại vi RMT ESP32)</param>
        /// <param name="dataBits">Số bit dữ liệu (mặc định: 8)</param>
        /// <param name="parity">Bit kiểm tra chẵn lẻ (mặc định: None)</param>
        /// <param name="stopBits">Số bit dừng (mặc định: One)</param>
        /// <returns>True nếu kết nối thành công</returns>
        bool Connect(string portName, int baudRate = 921600, int dataBits = 8, Parity parity = Parity.None, StopBits stopBits = StopBits.One);

        /// <summary>
        /// Đóng kết nối cổng Serial
        /// </summary>
        void Disconnect();

        /// <summary>
        /// Gửi lệnh điều khiển cấu hình xuống ESP32 Sniffer (ví dụ đổi chế độ bắt mẫu, đổi baudrate giám sát)
        /// </summary>
        /// <param name="commandBytes">Mảng byte lệnh</param>
        void SendCommand(byte[] commandBytes);
    }
}
