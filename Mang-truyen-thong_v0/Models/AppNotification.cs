using System;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Một thông báo nổi (banner) hiển thị ở góc phải App.
    /// Dùng cho các sự kiện quan trọng như mất kết nối PLC / tự kết nối lại / kết nối lại thất bại.
    /// </summary>
    public sealed class AppNotification
    {
        public Guid Id { get; } = Guid.NewGuid();

        /// <summary>Info / Success / Warning / Error — dùng để chọn màu hiển thị.</summary>
        public string Severity { get; init; } = "Info";

        public string Title { get; init; } = string.Empty;

        public string Message { get; init; } = string.Empty;

        public DateTime CreatedAt { get; } = DateTime.Now;

        /// <summary>Thời điểm tạo dạng HH:mm:ss để hiển thị trên banner.</summary>
        public string TimeText => CreatedAt.ToString("HH:mm:ss");
    }
}
