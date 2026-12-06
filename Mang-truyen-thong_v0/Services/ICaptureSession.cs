using System.Threading.Tasks;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Workspace có thể đang thu dữ liệu trực tiếp từ phần cứng (COM / TCP).
    /// Dùng cho cơ chế cô lập phiên: trước khi chuyển tab, MainViewModel sẽ hỏi
    /// và gọi <see cref="StopCaptureAsync"/> để ngắt giao thức thật sự — không chỉ ẩn dòng.
    /// </summary>
    public interface ICaptureSession
    {
        /// <summary>True khi workspace này đang thực sự mở cổng/socket và thu dữ liệu.</summary>
        bool IsCapturing { get; }

        /// <summary>Mô tả phiên đang thu (hiển thị trong hộp thoại xác nhận chuyển tab).</summary>
        string CaptureDescription { get; }

        /// <summary>Ngắt hoàn toàn phiên thu: đóng COM/socket, dừng PLC poll, xoá queue chờ.</summary>
        Task StopCaptureAsync();
    }
}
