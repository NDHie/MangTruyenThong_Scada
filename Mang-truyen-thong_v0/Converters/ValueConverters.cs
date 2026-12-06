using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace MangTruyenThong.Converters
{
    public class BoolToBrushConverter : IValueConverter
    {
        public Brush TrueBrush { get; set; } = new SolidColorBrush(Color.FromRgb(16, 185, 129)); // #10B981 Emerald
        public Brush FalseBrush { get; set; } = new SolidColorBrush(Color.FromRgb(156, 163, 175)); // #9CA3AF Gray

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b && b) return TrueBrush;
            return FalseBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class DirectionToBrushConverter : IValueConverter
    {
        private static readonly Brush TxBrush = new SolidColorBrush(Color.FromRgb(22, 163, 74));  // #16A34A Emerald Green
        private static readonly Brush RxBrush = new SolidColorBrush(Color.FromRgb(2, 132, 199));  // #0284C7 Sky Blue

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string dir && dir.Equals("Tx", StringComparison.OrdinalIgnoreCase))
                return TxBrush;
            return RxBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class ValidityToBrushConverter : IValueConverter
    {
        private static readonly Brush ValidBrush = new SolidColorBrush(Color.FromRgb(22, 163, 74));   // #16A34A Green
        private static readonly Brush InvalidBrush = new SolidColorBrush(Color.FromRgb(220, 38, 38)); // #DC2626 Red

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b && b) return ValidBrush;
            return InvalidBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class EqualityToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || parameter == null) return Visibility.Collapsed;
            return value.ToString() == parameter.ToString() ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    /// <summary>
    /// Chuyển chuỗi (rỗng / null) thành Visibility — dùng để ẩn/hiện khối chẩn đoán
    /// (CRC-16, chẩn đoán lỗi) trong panel "PHÂN RÃ GÓI TIN".
    /// Đặt Inverted="True" để đảo ngược (hiện khi chuỗi rỗng).
    /// </summary>
    public class StringToVisibilityConverter : IValueConverter
    {
        /// <summary>True nếu đảo ngược kết quả (ẩn khi chuỗi CÓ nội dung).</summary>
        public bool Inverted { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool hasContent = value is string s && !string.IsNullOrWhiteSpace(s);
            if (Inverted) hasContent = !hasContent;
            return hasContent ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b && b) return Visibility.Visible;
            return Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class InverseBoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b && b) return Visibility.Collapsed;
            return Visibility.Visible;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class InverseBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b) return !b;
            return false;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b) return !b;
            return false;
        }
    }

    public class BoolToErrorDotBrushConverter : IValueConverter
    {
        private static readonly Brush NormalBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248)); // #38BDF8 Sky Blue
        private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));   // #EF4444 Red

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return (value is bool isError && isError) ? ErrorBrush : NormalBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class BoolToErrorTextBrushConverter : IValueConverter
    {
        private static readonly Brush NormalBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)); // #E2E8F0
        private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(248, 113, 113));  // #F87171 Bright Red

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return (value is bool isError && isError) ? ErrorBrush : NormalBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class BoolToErrorValueBrushConverter : IValueConverter
    {
        private static readonly Brush NormalBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248));  // #38BDF8 Sky Blue
        private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));   // #EF4444 Solid Red

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return (value is bool isError && isError) ? ErrorBrush : NormalBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class BoolToErrorRowBgConverter : IValueConverter
    {
        private static readonly Brush TransparentBrush = Brushes.Transparent;
        private static readonly Brush ErrorBgBrush = new SolidColorBrush(Color.FromArgb(50, 239, 68, 68)); // Red with Alpha

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return (value is bool isError && isError) ? ErrorBgBrush : TransparentBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class BoolToBoldConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return (value is bool isError && isError) ? FontWeights.Bold : FontWeights.Normal;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class NullToBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value != null;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class NullToVisibilityConverter : IValueConverter
    {
        public bool Inverted { get; set; } = false;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool isNotNull = value != null;
            if (Inverted) isNotNull = !isNotNull;
            return isNotNull ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    /// <summary>
    /// Chuyển đổi mã chuỗi HEX (VD: "#3B82F6") hoặc SolidColorBrush thành Brush để WPF UI render màu nền.
    /// </summary>
    public class ColorHexToBrushConverter : IValueConverter
    {
        private static readonly BrushConverter _brushConverter = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is Brush brush) return brush;
            if (value is string hex && !string.IsNullOrWhiteSpace(hex))
            {
                try
                {
                    return (Brush)_brushConverter.ConvertFromString(hex)!;
                }
                catch
                {
                    return Brushes.SlateGray;
                }
            }
            return Brushes.SlateGray;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    /// <summary>
    /// LED indicator cho trạng thái kích hoạt VFD (M1000):
    ///   • true  (VFD ON)  → xanh lá #16A34A
    ///   • false (VFD OFF) → đỏ #DC2626
    /// </summary>
    public class VfdModeLedConverter : IValueConverter
    {
        private static readonly Brush VfdBrush = new SolidColorBrush(Color.FromRgb(22, 163, 74));   // #16A34A Green
        private static readonly Brush InactiveBrush = new SolidColorBrush(Color.FromRgb(220, 38, 38));  // #DC2626 Red

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b && b) return VfdBrush;
            return InactiveBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    /// <summary>
    /// Chuyển VfdMode (bool) sang text mô tả trạng thái VFD.
    /// </summary>
    public class VfdModeToTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b)
                return b ? "VFD (Đang bật)" : "Tắt";
            return "—";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    /// <summary>
    /// Chuyển đổi IReadOnlyList<Point> thành chuỗi Points cho Polygon.Points (X,Y X,Y ...).
    /// Dùng cho overlay corners trên ảnh Matrix 220.
    /// </summary>
    public class PointCollectionToPointsConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is System.Collections.Generic.IReadOnlyList<System.Windows.Point> points && points.Count > 0)
            {
                var pc = new System.Windows.Media.PointCollection(points.Count);
                foreach (var p in points)
                {
                    pc.Add(p);
                }
                return pc;
            }
            return new System.Windows.Media.PointCollection();
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    /// <summary>
    /// Chuyển đổi Count (int) thành Visibility — hiển thị khi count > 0.
    /// </summary>
    public class CountToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is int count) return count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (value is System.Collections.ICollection col) return col.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            return Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    /// <summary>
    /// Chuyển đổi string (null/empty) thành Visibility — ngược với NullToVisibilityConverter.
    /// Dùng cho Symbology label.
    /// </summary>
    public class NullToVisInverseConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool hasContent = value is string s && !string.IsNullOrWhiteSpace(s);
            return hasContent ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    /// <summary>
    /// Offset X cho label symbology — đặt label ngay bên cạnh corner đầu tiên.
    /// </summary>
    public class LabelOffsetXConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is double x) return x + 10; // offset 10px từ corner
            return 10.0;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    /// <summary>
    /// Offset Y cho label symbology — đặt label ngay bên cạnh corner đầu tiên (flip Y).
    /// </summary>
    public class LabelOffsetYConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is double y) return -y - 30; // flip Y + offset lên trên
            return -30.0;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    /// <summary>
    /// Chuyển DeviceIcon (emoji) sang Brush màu nền cho header badge.
    /// </summary>
    public class DeviceIconToBrushConverter : IValueConverter
    {
        private static readonly Brush VfdBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129));   // #10B981 Emerald
        private static readonly Brush DefaultBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139)); // #64748B Slate

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string icon)
            {
                return icon switch
                {
                    "⚡" => VfdBrush,
                    _ => DefaultBrush
                };
            }
            return DefaultBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    /// <summary>
    /// Chuyển đổi dòng log của Matrix 220 thành Brush màu cú pháp trực quan (Good Read: xanh lá, NG/Lỗi: đỏ, TCP/Trigger: cyan, Clear: xám).
    /// </summary>
    public class LogTextToBrushConverter : IValueConverter
    {
        private static readonly Brush OkBrush = new SolidColorBrush(Color.FromRgb(74, 222, 128));       // #4ADE80 Bright Green
        private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(248, 113, 113));   // #F87171 Bright Red
        private static readonly Brush InfoBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248));     // #38BDF8 Sky Cyan
        private static readonly Brush WarnBrush = new SolidColorBrush(Color.FromRgb(251, 191, 36));     // #FBBF24 Amber
        private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));   // #94A3B8 Slate Gray
        private static readonly Brush DefaultBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)); // #E2E8F0 Light Slate

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string s)
            {
                if (s.Contains("GOOD READ", StringComparison.OrdinalIgnoreCase) || s.Contains("✓") || s.Contains("thành công", StringComparison.OrdinalIgnoreCase))
                    return OkBrush;
                if (s.Contains("READ_NG", StringComparison.OrdinalIgnoreCase) || s.Contains("[ERROR]", StringComparison.OrdinalIgnoreCase) || s.Contains("✗") || s.Contains("thất bại", StringComparison.OrdinalIgnoreCase))
                    return ErrorBrush;
                if (s.Contains("[WARN]", StringComparison.OrdinalIgnoreCase))
                    return WarnBrush;
                if (s.Contains("[TCP]", StringComparison.OrdinalIgnoreCase) || s.Contains("[IMAGE TCP]", StringComparison.OrdinalIgnoreCase) || s.Contains("trigger", StringComparison.OrdinalIgnoreCase))
                    return InfoBrush;
                if (s.Contains("[CLEAR]", StringComparison.OrdinalIgnoreCase))
                    return MutedBrush;
            }
            return DefaultBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }
}