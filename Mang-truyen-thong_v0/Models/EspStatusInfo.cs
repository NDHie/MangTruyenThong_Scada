using System;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Nội dung khung trạng thái / heartbeat <c>CHANNEL_STATUS (0xFF)</c> do firmware ESP32 gửi lặp mỗi 1 giây.
    /// Trong thực tế tồn tại 2 biến thể payload (phân biệt bằng độ dài đọc từ trường Len của khung 0xA5):
    /// <list type="bullet">
    ///   <item><b>5 byte</b> — firmware tách board (<c>ESP_RS422_v2.ino</c> / <c>ESP_RS485_v2.ino</c>):
    ///   <c>[deviceId][mode][baudLow][baudHigh][overflow]</c></item>
    ///   <item><b>4 byte</b> — firmware gộp (<c>ESP_RS422_485_v4.ino</c>):
    ///   <c>[mode][baudLow][baudHigh][overflow]</c></item>
    /// </list>
    /// Nhờ <see cref="DeviceId"/> GUI map được <i>cổng COM nào đang chạy firmware nào</i>,
    /// kể cả khi người dùng cắm nhầm cổng / nạp nhầm firmware.
    /// </summary>
    public sealed class EspStatusInfo
    {
        /// <summary>Mã board do firmware khai báo (payload[0], chỉ có ở biến thể 5 byte). null = firmware cũ không khai báo.</summary>
        public byte? DeviceId { get; init; }

        /// <summary>Chế độ bus đang sniff: 0 = RS-422, 1 = RS-485 (đồng bộ với MODE_RS422/MODE_RS485 của firmware).</summary>
        public byte Mode { get; init; }

        /// <summary>Baudrate mà GUI đã nạp xuống RMT (giá trị ESP đang thực thi, không phải baud đo được trên bus).</summary>
        public int ConfiguredBaud { get; init; }

        /// <summary>Bộ đếm mất gói 8-bit (quay vòng 256) — GUI phải lấy hiệu theo modulo 256.</summary>
        public byte OverflowCount { get; init; }

        /// <summary>Độ dài payload thực nhận (4 hoặc 5) — dùng để nhận diện phiên bản firmware.</summary>
        public int PayloadLength { get; init; }

        /// <summary>Thời điểm GUI nhận khung.</summary>
        public DateTime Timestamp { get; init; } = DateTime.Now;

        /// <summary>True nếu firmware có khai báo mã board (biến thể 5 byte).</summary>
        public bool HasDeviceId => DeviceId.HasValue;

        /// <summary>Tên chế độ bus dạng người đọc.</summary>
        public string ModeText => Mode switch
        {
            0 => "RS-422",
            1 => "RS-485",
            _ => $"mode {Mode}"
        };

        /// <summary>Tên firmware suy ra từ <see cref="DeviceId"/>.</summary>
        public string FirmwareName => DeviceId switch
        {
            EspDeviceIds.Rs485Board => EspDeviceIds.Rs485FirmwareName,
            EspDeviceIds.Rs422Board => EspDeviceIds.Rs422FirmwareName,
            null => "không rõ (fw cũ)",
            _ => $"không rõ (deviceId 0x{DeviceId:X2})"
        };

        /// <summary>Mô tả ngắn gọn dùng cho nhật ký hệ thống.</summary>
        /// <param name="resolvedBaud">
        /// Baudrate đã khôi phục (nếu tầng trên biết lệnh <c>SET:</c> đã gửi) — dùng để in 921600
        /// thay vì giá trị bị cắt 16-bit. Bỏ trống thì in giá trị thô từ payload.
        /// </param>
        public string Describe(int? resolvedBaud = null)
        {
            string fw = HasDeviceId ? $"fw={FirmwareName} (id {DeviceId})" : "fw=không khai báo deviceId (v4 cũ)";
            return $"{ModeText}, {resolvedBaud ?? ConfiguredBaud} bps, overflow={OverflowCount}, {fw}, payload={PayloadLength}B";
        }
    }

    /// <summary>
    /// Bảng mã <c>deviceId</c> dùng chung giữa firmware ESP32 và GUI.
    /// Firmware phải gửi đúng các hằng số này ở payload[0] của khung 0xFF.
    /// </summary>
    public static class EspDeviceIds
    {
        /// <summary>Board #1 — 1 × MAX485, firmware <c>ESP_RS485_v2.ino</c>.</summary>
        public const byte Rs485Board = 0x01;

        /// <summary>Board #2 — 2 × MAX485, firmware <c>ESP_RS422_v2.ino</c>.</summary>
        public const byte Rs422Board = 0x02;

        /// <summary>Tên firmware tương ứng board #1.</summary>
        public const string Rs485FirmwareName = "ESP_RS485_v2 (1×MAX485)";

        /// <summary>Tên firmware tương ứng board #2.</summary>
        public const string Rs422FirmwareName = "ESP_RS422_v2 (2×MAX485)";

        /// <summary>Mã board mong đợi cho một giao thức (RS-422 → board #2, còn lại → board #1).</summary>
        public static byte ForProtocol(NetworkProtocolType protocol) =>
            protocol == NetworkProtocolType.RS422 ? Rs422Board : Rs485Board;
    }
}
