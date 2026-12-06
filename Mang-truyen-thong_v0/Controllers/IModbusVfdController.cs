using System;
using System.Threading.Tasks;

namespace MangTruyenThong.Controllers
{
    /// <summary>
    /// Interface điều khiển kết nối/bật tắt giao tiếp Biến tần Delta VFD trên PLC FX5U qua SLMP
    /// (Seamless Message Protocol) over Ethernet TCP/IP (port 5007).
    /// Ghi M2014 = 1 (START giao tiếp) + M1000 (SLMP Batch Write 0x1401 bit-unit),
    /// đọc M1000 (SLMP Batch Read 0x0401 bit-unit) mỗi 100 ms.
    /// </summary>
    public interface IModbusVfdController : IDisposable
    {
        /// <summary>
        /// Trạng thái M1000 hiện tại của PLC (đọc trực tiếp M1000 mỗi 100 ms):
        ///   true  → M1000 ON  → VFD (Slave ID 2) được kích hoạt
        ///   false → M1000 OFF → Tắt chọn VFD
        /// </summary>
        bool M1000State { get; }

        /// <summary>True nếu đang đồng bộ thành công (PLC phản hồi M1000).</summary>
        bool CanSwitch { get; }

        /// <summary>True nếu socket TCP đang kết nối tới PLC.</summary>
        bool IsConnected { get; }

        /// <summary>IP PLC đang kết nối ("—" nếu chưa kết nối).</summary>
        string ConnectedIp { get; }

        /// <summary>Mô tả lỗi SLMP cuối (null nếu OK) — để UI/log hiện lý do khi PLC từ chối.</summary>
        string? LastError { get; }

        /// <summary>Phát ra khi M1000 thay đổi (do user thao tác hoặc HMI đổi từ bên ngoài).</summary>
        event EventHandler<bool>? OnM1000Changed;

        /// <summary>Phát ra khi khả năng điều khiển thay đổi (read timeout / hồi phục).</summary>
        event EventHandler? CanSwitchChanged;

        /// <summary>Phát ra khi trạng thái kết nối TCP thay đổi.</summary>
        event EventHandler? ConnectionChanged;

        /// <summary>Ghi M2014 = 1 (START) + M1000 = true/false (kích hoạt/ngắt VFD). Trả false nếu ghi thất bại.</summary>
        Task<bool> SwitchToVfdAsync(bool vfd);

        /// <summary>Chỉ ghi M2014 = 1 (START giao tiếp) — dùng cho chế độ quan sát toàn bus RS-485.</summary>
        Task<bool> StartCommunicationAsync();

        /// <summary>Ghi M2014 = 0 (STOP giao tiếp) — PLC dừng poll bus. Gọi khi ngắt kết nối RS-485.</summary>
        Task<bool> StopCommunicationAsync();

        /// <summary>Ngắt socket TCP + dừng vòng đọc M1000 (có thể StartAsync lại sau đó).</summary>
        void Disconnect();

        /// <summary>Mở kết nối TCP (không block UI) + bắt đầu vòng đọc M1000. Trả true nếu thành công.</summary>
        Task<bool> StartAsync();

        /// <summary>Bắt đầu vòng đọc đồng bộ M1000 (100 ms). Gọi sau khi khởi tạo.</summary>
        void Start();

        /// <summary>Dừng vòng đọc đồng bộ.</summary>
        void Stop();
    }
}
