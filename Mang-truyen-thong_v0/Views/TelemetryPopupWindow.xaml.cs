using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MangTruyenThong.Models;

namespace MangTruyenThong.Views
{
    /// <summary>
    /// Cửa sổ "Bộ Giải Mã Gói Tin &amp; Đối Chiếu Vật Lý" — thay thế nút [i] cũ.
    ///
    /// MỞ bằng cách NHẤP ĐÚP vào một dòng trên bảng dòng chảy gói tin
    /// (dùng chung cho cả tab RS-485 và RS-422).
    ///
    /// Nguyên tắc: cửa sổ này KHÔNG tự diễn giải lại gói tin mà chỉ ĐỌC kết quả
    /// mà bộ giải mã dùng chung (ModbusDeepAnalyzer) đã phân tích sẵn vào
    /// DecodedFields / ParsedBytes / CrcDiagnostic / ErrorDiagnostic / InspectorLines.
    /// Nhờ vậy nội dung hiển thị LUÔN KHỚP với bảng dữ liệu bên dưới.
    /// </summary>
    public partial class TelemetryPopupWindow : Window
    {
        /// <summary>Hệ số quy đổi 1 tick của ngoại vi RMT ESP32 (tick = 0.25 µs).</summary>
        private const float TickScaleUs = 0.25f;

        /// <summary>Đơn vị của RmtDurations theo từng giao thức vật lý.</summary>
        /// RS-485: Rs485RmtService giải mã trong TICK domain → nhân 0.25 để ra µs.
        /// RS-422: Rs422DemuxService đã quy đổi tick → µs trước khi đưa sang PulseDecoderService.
        private const float Rs422DurationIsUs = 1.0f;
        private const float Rs485DurationIsUs = TickScaleUs;

        public TelemetryPopupWindow()
        {
            InitializeComponent();
        }

        public TelemetryPopupWindow(NetworkFrameItem frame, Point? spawnPosition = null) : this()
        {
            LoadFrame(frame);

            if (spawnPosition.HasValue)
            {
                // Căn cửa sổ gần vị trí nhấp chuột, có giới hạn trong vùng làm việc
                double screenWidth = SystemParameters.WorkArea.Width;
                double screenHeight = SystemParameters.WorkArea.Height;

                double targetLeft = spawnPosition.Value.X - Width / 2;
                double targetTop = spawnPosition.Value.Y + 18;

                if (targetLeft < 20) targetLeft = 20;
                if (targetLeft + Width > screenWidth - 20) targetLeft = screenWidth - Width - 20;
                if (targetLeft < 20) targetLeft = 20;

                if (targetTop + Height > screenHeight - 20) targetTop = spawnPosition.Value.Y - Height - 18;
                if (targetTop < 20) targetTop = 20;

                Left = targetLeft;
                Top = targetTop;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
        }

        // =====================================================================
        // NẠP DỮ LIỆU
        // =====================================================================

        private void LoadFrame(NetworkFrameItem? frame)
        {
            if (frame == null) return;

            // DataContext của cửa sổ chính là khung tin đang xem,
            // nên toàn bộ Binding trong XAML dùng đường dẫn trực tiếp.
            DataContext = frame;

            ApplyStatusBadge(frame);
            frame.PhysicalItems = BuildPhysicalMeasures(frame);
        }

        private void ApplyStatusBadge(NetworkFrameItem frame)
        {
            // Phân biệt 3 trạng thái: hợp lệ / lỗi kiểm tra / thiết bị báo lỗi
            bool isDeviceError = frame.StatusText.Contains("EXCEPTION")
                              || frame.StatusText.Contains("NAK")
                              || frame.StatusText.Contains("RỖNG")
                              || frame.StatusText.Contains("KHÔNG ĐỌC");

            if (isDeviceError)
            {
                StatusBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(230, 120, 53, 15));
                TxtStatusBadge.Text = frame.StatusText.ToUpperInvariant();
                TxtStatusBadge.Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 165));
            }
            else if (frame.IsValid)
            {
                StatusBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(220, 6, 78, 59));
                TxtStatusBadge.Text = "HỢP LỆ ✓";
                TxtStatusBadge.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
            }
            else
            {
                StatusBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(230, 127, 29, 29));
                TxtStatusBadge.Text = "LỖI ✗";
                TxtStatusBadge.Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113));
            }
        }

        // =====================================================================
        // ⑤ ĐỐI CHIẾU VẬT LÝ — CHỈ SỐ ĐO THẬT + TIÊU CHUẨN ĐỂ ĐỐI CHIẾU
        // =====================================================================

        /// <summary>
        /// Dựng danh sách số đo vật lý từ dữ liệu RMT thật của ESP32.
        /// KHÔNG có giá trị nào được bịa; mọi con số đều truy ngược được về nguồn.
        /// </summary>
        private static System.Collections.ObjectModel.ObservableCollection<PhysicalMeasure> BuildPhysicalMeasures(NetworkFrameItem frame)
        {
            var list = new System.Collections.ObjectModel.ObservableCollection<PhysicalMeasure>();

            // ---- Đơn vị đo phụ thuộc giao thức vật lý ----
            float usPerUnit = frame.Protocol == NetworkProtocolType.RS485
                ? Rs485DurationIsUs
                : Rs422DurationIsUs;

            string unitNote = frame.Protocol == NetworkProtocolType.RS485
                ? "RS-485: RmtDurations tính bằng TICK (1 tick = 0,25 µs)"
                : "RS-422: RmtDurations tính bằng µs";

            // ---- 1. Số xung RMT đo được ----
            var durations = frame.RmtDurations;
            int pulseCount = durations?.Count ?? 0;
            if (pulseCount > 0 && durations != null)
            {
                list.Add(new PhysicalMeasure(
                    "Số xung RMT ghi nhận được",
                    $"{pulseCount} xung", isMeasured: true));

                // ---- 2. Thời lượng khung tính từ tổng độ rộng xung ----
                double totalUs = durations.Sum(d => (double)d * usPerUnit);
                list.Add(new PhysicalMeasure(
                    "Thời lượng khung trên bus",
                    FormatDuration(totalUs), isMeasured: true));

                // ---- 3. Thời gian lý thuyết theo cấu trúc khung UART ----
                double bitTimeUs = ExtractBitTime(frame.UartConfigAutoDetected);
                if (bitTimeUs > 0 && frame.Length > 0)
                {
                    int bitsPerChar = GuessBitsPerChar(frame.UartConfigAutoDetected);
                    double theoreticalUs = frame.Length * bitsPerChar * bitTimeUs;
                    list.Add(new PhysicalMeasure(
                        $"Thời gian lý thuyết ({frame.Length} byte × {bitsPerChar} bit)",
                        FormatDuration(theoreticalUs) + "  — tính từ cấu trúc khung",
                        isMeasured: false, isStandard: true));

                    // ---- 4. Khoảng lặng t3.5 chuẩn Modbus RTU ----
                    int baud = GuessBaud(frame.UartConfigAutoDetected);
                    if (baud > 0)
                    {
                        double t35 = baud > 19200
                            ? 1750.0
                            : 3.5 * bitsPerChar * (1_000_000.0 / baud);
                        list.Add(new PhysicalMeasure(
                            "Khoảng lặng t3.5 (chuẩn Modbus RTU)",
                            FormatDuration(t35) + $"  — quy định chuẩn tại {baud} bps",
                            isMeasured: false, isStandard: true));
                    }
                }
            }
            else
            {
                list.Add(new PhysicalMeasure(
                    "Dữ liệu RMT",
                    "Khung tin này không đi qua kênh đo xung RMT (ví dụ khung sinh từ Serial)",
                    isMeasured: true));
            }

            // ---- 5. Cấu hình UART do bộ giải mã tự nhận diện ----
            if (!string.IsNullOrWhiteSpace(frame.UartConfigAutoDetected))
            {
                list.Add(new PhysicalMeasure(
                    "Cấu hình UART tự nhận diện",
                    frame.UartConfigAutoDetected, isMeasured: true));
            }

            // ---- 6. Ghi chú nguồn dữ liệu (minh bạch phương pháp đo) ----
            list.Add(new PhysicalMeasure(
                "Nguồn dữ liệu vật lý",
                unitNote, isMeasured: true));

            return list;
        }

        /// <summary>Định dạng thời lượng: đổi sang ms nếu >= 1000 µs để dễ đọc.</summary>
        private static string FormatDuration(double microseconds)
        {
            if (microseconds >= 1000.0)
                return $"{microseconds / 1000.0:F3} ms ({microseconds:F0} µs)";
            return $"{microseconds:F1} µs";
        }

        /// <summary>Bóc T_bit (µs) từ chuỗi "9600 bps, Parity, T_bit=104.2µs".</summary>
        private static double ExtractBitTime(string? uartConfig)
        {
            if (string.IsNullOrWhiteSpace(uartConfig)) return 0;

            var m = Regex.Match(uartConfig, @"T_bit\s*=\s*([0-9]+(?:[.,][0-9]+)?)", RegexOptions.IgnoreCase);
            if (m.Success && double.TryParse(m.Groups[1].Value.Replace(',', '.'),
                                             NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                return v;

            // Dự phòng: suy ra từ baudrate nếu chuỗi không có T_bit
            int baud = GuessBaud(uartConfig);
            return baud > 0 ? 1_000_000.0 / baud : 0;
        }

        /// <summary>Bóc baudrate từ chuỗi cấu hình UART.</summary>
        private static int GuessBaud(string? uartConfig)
        {
            if (string.IsNullOrWhiteSpace(uartConfig)) return 0;
            var m = Regex.Match(uartConfig, @"\b(9600|19200|38400|57600|115200)\b");
            return m.Success && int.TryParse(m.Value, out int b) ? b : 0;
        }

        /// <summary>
        /// Suy ra số bit/ký tự UART từ mô tả parity.
        /// 8N1 = 10 · 8E1/8O1 = 11 · 2 stop bit = 11
        /// </summary>
        private static int GuessBitsPerChar(string? uartConfig)
        {
            if (string.IsNullOrWhiteSpace(uartConfig)) return 10;

            if (uartConfig.Contains("8E1", StringComparison.OrdinalIgnoreCase)
             || uartConfig.Contains("8O1", StringComparison.OrdinalIgnoreCase))
                return 11;

            if (uartConfig.Contains("8N2", StringComparison.OrdinalIgnoreCase))
                return 11;

            return 10;
        }

        // =====================================================================
        // TƯƠNG TÁC
        // =====================================================================

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) Close();
        }
    }
}
