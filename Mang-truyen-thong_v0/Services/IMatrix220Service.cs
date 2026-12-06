using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Interface cho dịch vụ giao tiếp với đầu đọc mã vạch Matrix 220 qua 2 kênh TCP song song.
    /// Kênh 1 (Control): Port 51236 - Gửi trigger 'T', nhận barcode + corners (STX + payload + CR LF).
    /// Kênh 2 (Image): Port 1000 - TCP Server lắng nghe, nhận JPEG frames kết thúc bằng "IMG_END_220".
    /// </summary>
    public interface IMatrix220Service : IDisposable
    {
        /// <summary>Đang kết nối với reader hay không.</summary>
        bool IsConnected { get; }

        /// <summary>IP hiện tại của reader.</summary>
        string CurrentIp { get; }

        /// <summary>Port kênh điều khiển (mặc định 51236).</summary>
        int ControlPort { get; }

        /// <summary>Port kênh ảnh TCP Server (mặc định 1000).</summary>
        int ImagePort { get; }

        /// <summary>Camera đã kết nối vào kênh ảnh (:1000) hay chưa.</summary>
        bool IsImageClientConnected { get; }

        /// <summary>Mã barcode mới nhất.</summary>
        string LastBarcode { get; }

        /// <summary>Loại mã (Symbology) mới nhất.</summary>
        string LastSymbology { get; }

        /// <summary>4 góc tọa độ của barcode trên ảnh (pixel).</summary>
        IReadOnlyList<System.Windows.Point> LastCorners { get; }

        /// <summary>Độ trễ khứ hồi TX→RX (ms) của giao dịch gần nhất do lệnh 'T' kích hoạt.</summary>
        double LastLatencyMs { get; }

        /// <summary>Ảnh JPEG mới nhất đã decode (WriteableBitmap để bind WPF).</summary>
        WriteableBitmap? LatestImage { get; }

        /// <summary>Thư mục tự động lưu ảnh JPEG.</summary>
        string SaveFolder { get; set; }

        /// <summary>Khởi động (hoặc giữ nguyên nếu đang chạy) TCP Server lắng nghe kênh ảnh.</summary>
        bool StartImageServer(int imagePort = 1000);

        /// <summary>Kết nối đến Matrix 220.</summary>
        /// <param name="ip">IP reader (ví dụ: 192.168.3.70).</param>
        /// <param name="controlPort">Port kênh điều khiển (default 51236).</param>
        /// <param name="imagePort">Port TCP Server ảnh (default 1000).</param>
        Task<bool> ConnectAsync(string ip, int controlPort = 51236, int imagePort = 1000);

        /// <summary>Ngắt kết nối.</summary>
        void Disconnect();

        /// <summary>Gửi lệnh trigger đọc mã (ASCII 'T' = 0x54).</summary>
        Task<bool> TriggerAsync();

        /// <summary>Xóa ảnh/barcode hiện tại.</summary>
        void Clear();

        /// <summary>Sự kiện: trạng thái kết nối thay đổi.</summary>
        event Action<bool> ConnectionStatusChanged;

        /// <summary>Sự kiện: trạng thái camera kết nối vào kênh ảnh (:1000) thay đổi.</summary>
        event Action<bool>? ImageClientConnectionChanged;

        /// <summary>Sự kiện: phát khung tin Tx qua socket điều khiển (ví dụ: lệnh 'T').</summary>
        event Action<byte[]>? TxFrameEmitted;

        /// <summary>Sự kiện: nhận khung tin thô (raw bytes) từ socket điều khiển kèm barcode và corners.</summary>
        event Action<byte[], string, string, IReadOnlyList<System.Windows.Point>>? RawControlReceived;

        /// <summary>Sự kiện: nhận được kết quả barcode + corners.</summary>
        event Action<string, string, IReadOnlyList<System.Windows.Point>> BarcodeReceived;

        /// <summary>Sự kiện: nhận được mã vạch ngay khi vừa nhận xong trên socket :51236 (trước PostToUi).</summary>
        event Action<DateTimeOffset, string, string, byte[]>? RawBarcodeCaptured;

        /// <summary>Sự kiện: nhận được frame ảnh JPEG thô ngay khi vừa nhận xong trên socket (trước decode UI/lưu đĩa).</summary>
        event Action<DateTimeOffset, byte[]>? RawImageCaptured;

        /// <summary>Sự kiện: nhận được frame ảnh JPEG + barcode + corners.</summary>
        event Action<byte[], string, IReadOnlyList<System.Windows.Point>> ImageReceived;

        /// <summary>Sự kiện: lỗi/nhật ký.</summary>
        event Action<string> LogEmitted;

        /// <summary>Sự kiện: lỗi giao thức.</summary>
        event Action<string> ErrorOccurred;
    }
}