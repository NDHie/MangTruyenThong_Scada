using System;
using System.Threading.Tasks;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Giao diện quản lý kết nối truyền thông và bóc tách dữ liệu cho 5 giao thức mạng:
    /// Ethernet (PLC / ESP32 W5500 SPI), RS-232, RS-485, RS-422, CAN Bus.
    /// </summary>
    public interface ICommunicationManagerService : IDisposable
    {
        /// <summary>
        /// Kích hoạt khi có khung tin mới được thu thập và bóc tách
        /// </summary>
        event EventHandler<NetworkFrameItem>? FrameCaptured;

        /// <summary>
        /// Kích hoạt khi có thông điệp nhật ký hệ thống
        /// </summary>
        event EventHandler<string>? SystemLogEmitted;

        /// <summary>
        /// Kích hoạt khi trạng thái kết nối của một giao thức thay đổi
        /// </summary>
        event EventHandler<(NetworkProtocolType Protocol, bool IsConnected)>? ConnectionStatusChanged;

        /// <summary>
        /// Kiểm tra trạng thái kết nối của một giao thức cụ thể
        /// </summary>
        bool IsConnected(NetworkProtocolType protocol);

        /// <summary>
        /// Bật/tắt kết nối cho giao thức được chọn
        /// </summary>
        Task<bool> ConnectAsync(NetworkProtocolType protocol, object configModel);

        /// <summary>
        /// Đóng kết nối của giao thức được chọn
        /// </summary>
        Task DisconnectAsync(NetworkProtocolType protocol);

        /// <summary>
        /// Đọc tham số cấu hình trực tiếp từ thiết bị phần cứng (interrogation)
        /// </summary>
        Task<bool> ReadHardwareConfigAsync(NetworkProtocolType protocol);

        /// <summary>
        /// Ghi tham số cấu hình xuống thiết bị phần cứng
        /// </summary>
        Task<bool> WriteHardwareConfigAsync(NetworkProtocolType protocol, object configModel);

        /// <summary>
        /// Gửi dữ liệu thô hoặc khung tin kiểm tra xuống mạng
        /// </summary>
        Task<bool> SendFrameAsync(NetworkProtocolType protocol, byte[] data, string frameType = "Custom");

        /// <summary>
        /// Bật/Tắt chế độ sinh dữ liệu mô phỏng công nghiệp khi không gắn dây phần cứng thực tế
        /// </summary>
        bool IsSimulationMode { get; set; }

        /// <summary>
        /// Sinh một khung tin giả lập đặc thù tương ứng với giao thức chỉ định
        /// </summary>
        NetworkFrameItem GenerateMockFrame(NetworkProtocolType protocol, string direction, bool injectError);

        /// <summary>
        /// Lấy danh sách các cổng COM khả dụng trên máy tính
        /// </summary>
        string[] GetAvailableComPorts();

        /// <summary>
        /// Lấy socket TCP đang kết nối tới PLC (chỉ dùng cho Modbus TCP write/read trực tiếp).
        /// </summary>
        System.Net.Sockets.TcpClient? GetTcpClient();
    }
}
