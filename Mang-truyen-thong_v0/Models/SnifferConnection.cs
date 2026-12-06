using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Bản ghi "một cổng COM = một board ESP32 sniffer".
    /// Được tạo khi mở cổng COM và cập nhật mỗi khi nhận khung <c>CHANNEL_STATUS (0xFF)</c>,
    /// nhờ vậy GUI biết <b>cổng COM nào đang chạy firmware nào</b> — kể cả khi người dùng
    /// cắm nhầm cổng USB hoặc nạp nhầm firmware lên board.
    /// </summary>
    public partial class SnifferConnection : ObservableObject
    {
        /// <summary>Tên cổng COM vật lý (vd "COM7") — khoá định danh bản ghi.</summary>
        public string PortName { get; }

        /// <summary>Giao thức mà GUI <i>kỳ vọng</i> khi mở cổng này (theo tab đang active).</summary>
        public NetworkProtocolType ExpectedProtocol { get; }

        /// <summary>Mã board mong đợi theo giao thức (RS-422 → 2, RS-485 → 1).</summary>
        public byte ExpectedDeviceId => EspDeviceIds.ForProtocol(ExpectedProtocol);

        public SnifferConnection(string portName, NetworkProtocolType expectedProtocol)
        {
            PortName = portName ?? string.Empty;
            ExpectedProtocol = expectedProtocol;
        }

        /// <summary>Mã board firmware tự khai báo (null = firmware cũ không khai báo).</summary>
        [ObservableProperty]
        private byte? _deviceId;

        /// <summary>Firmware có khai báo <c>deviceId</c> hay không (payload 5 byte).</summary>
        [ObservableProperty]
        private bool _hasDeviceId;

        /// <summary>Tên firmware suy ra từ <see cref="DeviceId"/>.</summary>
        [ObservableProperty]
        private string _firmwareName = "chưa xác định";

        /// <summary>Chế độ bus firmware báo cáo (0 = RS-422, 1 = RS-485).</summary>
        [ObservableProperty]
        private byte _mode;

        /// <summary>Chế độ bus dạng người đọc.</summary>
        [ObservableProperty]
        private string _modeText = "—";

        /// <summary>Baudrate RMT mà firmware đang thực thi (giá trị GUI đã nạp xuống).</summary>
        [ObservableProperty]
        private int _configuredBaud;

        /// <summary>Bộ đếm mất gói 8-bit do firmware báo (quay vòng 256).</summary>
        [ObservableProperty]
        private byte _overflowCount;

        /// <summary>Tổng số gói đã mất ước tính (cộng dồn hiệu modulo 256 giữa các heartbeat).</summary>
        [ObservableProperty]
        private long _lostPacketEstimate;

        /// <summary>Số cảnh báo 0xFE đã nhận trên cổng này.</summary>
        [ObservableProperty]
        private long _overflowAlerts;

        /// <summary>Thời điểm nhận heartbeat gần nhất (giờ máy).</summary>
        [ObservableProperty]
        private DateTime? _lastHeartbeat;

        /// <summary>Số heartbeat đã nhận trong phiên hiện tại.</summary>
        [ObservableProperty]
        private int _heartbeatCount;

        /// <summary>True khi heartbeat còn trong ngưỡng watchdog (3 giây).</summary>
        [ObservableProperty]
        private bool _isOnline;

        /// <summary>True khi firmware/board không khớp với tab đang mở.</summary>
        [ObservableProperty]
        private bool _isFirmwareMismatch;

        /// <summary>Lý do lệch (rỗng nếu khớp).</summary>
        [ObservableProperty]
        private string _mismatchReason = string.Empty;

        /// <summary>Chuỗi trạng thái ngắn để hiển thị trên status bar.</summary>
        [ObservableProperty]
        private string _statusText = "chưa nhận heartbeat";

        private byte _previousOverflow;
        private bool _hasPreviousOverflow;

        /// <summary>
        /// Nạp một khung trạng thái vừa nhận và tính lại toàn bộ trạng thái dẫn xuất
        /// (online, lệch firmware, số gói mất, chuỗi hiển thị).
        /// <paramref name="requestedBaud"/> là baudrate GUI đã gửi bằng lệnh <c>SET:</c> (nếu biết):
        /// firmware chỉ gửi 2 byte thấp của baud nên dùng nó để khôi phục giá trị thật (vd 921600).
        /// </summary>
        public void Apply(EspStatusInfo info, DateTime now, int? requestedBaud = null)
        {
            if (info == null) return;

            DeviceId = info.DeviceId;
            HasDeviceId = info.HasDeviceId;
            FirmwareName = info.FirmwareName;
            Mode = info.Mode;
            ModeText = info.ModeText;
            ConfiguredBaud = ResolveBaud(info.ConfiguredBaud, requestedBaud);
            OverflowCount = info.OverflowCount;

            // Bộ đếm 8-bit quay vòng: hiệu đúng phải tính theo modulo 256.
            if (_hasPreviousOverflow)
            {
                if (info.OverflowCount < _previousOverflow)
                {
                    // Board reboot / reset giữa phiên → bộ đếm về 0; không cộng dồn sai.
                    _previousOverflow = 0;
                }
                int delta = (byte)(info.OverflowCount - _previousOverflow);
                if (delta > 0) LostPacketEstimate += delta;
            }
            _previousOverflow = info.OverflowCount;
            _hasPreviousOverflow = true;

            LastHeartbeat = now;
            HeartbeatCount++;
            IsOnline = true;

            UpdateMismatchState();
            UpdateStatusText();
        }

        /// <summary>Đánh dấu board không còn gửi heartbeat (watchdog hết hạn hoặc đã đóng cổng).</summary>
        public void MarkOffline()
        {
            IsOnline = false;
            UpdateStatusText();
        }

        /// <summary>Ghi nhận một cảnh báo mất gói 0xFE và làm mới chuỗi trạng thái.</summary>
        public void RegisterOverflowAlert()
        {
            OverflowAlerts++;
            UpdateStatusText();
        }

        /// <summary>
        /// Chuỗi nhiều dòng dùng làm tooltip: giải thích đầy đủ vì sao lệch firmware
        /// và thống kê mất gói của phiên hiện tại.
        /// </summary>
        public string BuildTooltip()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(PortName).Append(" — tab hiện tại cần ")
              .Append(ExpectedProtocol == NetworkProtocolType.RS422 ? "RS-422 (board #2)" : "RS-485 (board #1)")
              .AppendLine();

            if (HeartbeatCount == 0)
            {
                sb.AppendLine("Chưa nhận khung trạng thái (0xFF) nào.");
            }
            else if (!HasDeviceId)
            {
                sb.AppendLine("Firmware cũ (payload 4 byte) — không khai báo deviceId.");
            }
            else
            {
                sb.Append("Firmware: ").Append(FirmwareName)
                  .Append(" (deviceId 0x").Append(DeviceId!.Value.ToString("X2")).AppendLine(")");
            }

            if (IsOnline)
            {
                sb.Append("Bus: ").Append(ModeText)
                  .Append(" · RMT ").Append(ConfiguredBaud).AppendLine(" bps");
                sb.Append("Heartbeat: ").Append(HeartbeatCount).Append(" khung")
                  .Append(LastHeartbeat.HasValue ? $" · gần nhất {LastHeartbeat.Value:HH:mm:ss}" : string.Empty)
                  .AppendLine();
            }
            else if (HeartbeatCount > 0 && LastHeartbeat.HasValue)
            {
                sb.AppendLine($"Mất tín hiệu từ {LastHeartbeat.Value:HH:mm:ss}.");
            }

            sb.Append("Mất gói: ").Append(LostPacketEstimate).Append(" (theo bộ đếm overflow)")
              .Append(" · ").Append(OverflowAlerts).AppendLine(" cảnh báo 0xFE");

            if (IsFirmwareMismatch)
            {
                sb.AppendLine().Append("⚠ ").Append(MismatchReason);
            }

            return sb.ToString().TrimEnd();
        }

        /// <summary>Xoá trạng thái nhận của phiên trước khi mở lại cổng.</summary>
        public void ResetSession()
        {
            DeviceId = null;
            HasDeviceId = false;
            FirmwareName = "chưa xác định";
            Mode = 0;
            ModeText = "—";
            ConfiguredBaud = 0;
            OverflowCount = 0;
            LostPacketEstimate = 0;
            OverflowAlerts = 0;
            LastHeartbeat = null;
            HeartbeatCount = 0;
            IsOnline = false;
            IsFirmwareMismatch = false;
            MismatchReason = string.Empty;
            _previousOverflow = 0;
            _hasPreviousOverflow = false;
            StatusText = "chưa nhận heartbeat";
        }

        private void UpdateMismatchState()
        {
            // Bản v4 (payload 4 byte) chỉ còn để tham chiếu thuật toán, không dùng để nạp lên board.
            // Vì vậy khung 4 byte xuất hiện nghĩa là board đang chạy firmware cũ/sai ⇒ coi là lệch
            // và chặn giải mã, thay vì tin vào byte mode (board cũ vẫn lọt qua kiểm tra).
            if (!HasDeviceId)
            {
                IsFirmwareMismatch = true;
                MismatchReason =
                    $"Cổng {PortName} gửi khung trạng thái 4 byte — firmware cũ (v4) không khai báo deviceId. " +
                    "Nạp ESP_RS422_v2 cho board #2 (RS-422) hoặc ESP_RS485_v2 cho board #1 (RS-485).";
                return;
            }

            // Firmware mới: danh tính board là nguồn sự thật.
            bool mismatch = DeviceId != ExpectedDeviceId;
            IsFirmwareMismatch = mismatch;
            MismatchReason = mismatch
                ? $"Cổng {PortName} đang chạy {FirmwareName} nhưng tab hiện tại cần board {(ExpectedProtocol == NetworkProtocolType.RS422 ? "RS-422 (#2)" : "RS-485 (#1)")}."
                : string.Empty;
        }

        /// <summary>
        /// Khôi phục baudrate thật từ 2 byte thấp mà firmware gửi.
        /// Firmware lưu baud trong biến <c>long</c> nhưng chỉ gửi <c>baud &amp; 0xFF</c> và <c>(baud &gt;&gt; 8) &amp; 0xFF</c>,
        /// nên 921600 (0xE1000) bị đọc thành 6144. Khi biết baud GUI đã yêu cầu, so khớp 16 bit thấp
        /// để hiển thị đúng giá trị thật; ngược lại giữ nguyên giá trị thô.
        /// </summary>
        private static int ResolveBaud(int reportedBaud, int? requestedBaud)
        {
            if (requestedBaud.HasValue && (requestedBaud.Value & 0xFFFF) == reportedBaud)
            {
                return requestedBaud.Value;
            }
            return reportedBaud;
        }

        private void UpdateStatusText()
        {
            if (!IsOnline)
            {
                StatusText = LastHeartbeat.HasValue
                    ? $"{PortName}: ESP mất tín hiệu"
                    : $"{PortName}: chưa nhận heartbeat";
                return;
            }

            if (IsFirmwareMismatch)
            {
                StatusText = HasDeviceId
                    ? $"{PortName}: SAI FIRMWARE — {FirmwareName}"
                    : $"{PortName}: FIRMWARE CŨ (không có deviceId)";
                return;
            }

            string lost = LostPacketEstimate > 0 ? $" · mất {LostPacketEstimate} gói" : string.Empty;
            StatusText = $"{PortName}: {ModeText} · {ConfiguredBaud} bps · {FirmwareName}{lost}";
        }
    }
}
