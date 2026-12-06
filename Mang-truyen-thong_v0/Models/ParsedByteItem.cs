using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaColor = System.Windows.Media.Color;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Model cấu trúc dữ liệu cho từng byte được bóc tách phục vụ tính năng Hovering (Rê chuột giải nghĩa).
    /// </summary>
    public partial class ParsedByteItem : ObservableObject
    {
        #region Predefined Frozen Brushes

        public static readonly SolidColorBrush BlueBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(0x3B, 0x82, 0xF6)));    // #3B82F6 (Blue)
        public static readonly SolidColorBrush GreenBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(0x10, 0xB9, 0x81)));   // #10B981 (Green)
        public static readonly SolidColorBrush PurpleBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(0x8B, 0x5C, 0xF6)));  // #8B5CF6 (Purple)
        public static readonly SolidColorBrush OrangeBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(0xF5, 0x9E, 0x0B)));  // #F59E0B (Orange)

        public static readonly SolidColorBrush SlaveIdBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(2, 132, 199)));   // #0284C7 Sky Blue
        public static readonly SolidColorBrush FunctionBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(124, 58, 237))); // #7C3AED Purple
        public static readonly SolidColorBrush AddressBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(13, 148, 136)));  // #0D9488 Teal
        public static readonly SolidColorBrush QuantityBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(8, 145, 178))); // #0891B2 Cyan
        public static readonly SolidColorBrush ByteCountBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(217, 119, 6))); // #D97706 Amber
        public static readonly SolidColorBrush PayloadBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(16, 185, 129)));  // #10B981 Emerald
        public static readonly SolidColorBrush CrcLowBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(234, 88, 12)));   // #EA580C Orange
        public static readonly SolidColorBrush CrcHighBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(220, 38, 38)));  // #DC2626 Red
        public static readonly SolidColorBrush DefaultBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(100, 116, 139)));// #64748B Slate

        /// <summary>
        /// Màu cảnh báo lỗi (Exception Response / CRC sai / NAK) — dùng chung cho RS-485 và RS-422.
        /// </summary>
        public static readonly SolidColorBrush ExceptionBrush = FreezeBrush(new SolidColorBrush(MediaColor.FromRgb(220, 38, 38))); // #DC2626 Red

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SolidColorBrush> _brushCache = new();

        public static SolidColorBrush GetBrush(string hexColor)
        {
            if (string.IsNullOrWhiteSpace(hexColor)) return DefaultBrush;
            hexColor = hexColor.Trim();
            if (!hexColor.StartsWith("#")) hexColor = "#" + hexColor;
            if (_brushCache.TryGetValue(hexColor, out var cached)) return cached;

            try
            {
                var mediaColor = (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hexColor);
                var brush = new SolidColorBrush(mediaColor);
                brush.Freeze();
                _brushCache[hexColor] = brush;
                return brush;
            }
            catch
            {
                return DefaultBrush;
            }
        }

        private static SolidColorBrush FreezeBrush(SolidColorBrush brush)
        {
            brush.Freeze();
            return brush;
        }

        #endregion

        /// <summary>
        /// Giá trị Hex của byte (VD: "01", "03", "04", "C4")
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HexCode))]
        private string _hexValue = string.Empty;

        /// <summary>
        /// Mã Hex biểu diễn byte (Bí danh tương thích cho HexValue: "01", "04", v.v.)
        /// </summary>
        public string HexCode
        {
            get => HexValue;
            set => HexValue = value;
        }

        /// <summary>
        /// Giá trị biểu diễn ký tự ASCII hoặc nội dung ngữ nghĩa ngắn gọn (VD: "8936140075160", "]E0", "\r\n")
        /// </summary>
        [ObservableProperty]
        private string _asciiValue = string.Empty;

        /// <summary>
        /// Ý nghĩa sư phạm của byte (VD: "Lệnh Đọc Thanh Ghi", "Địa chỉ của đồng hồ nhiệt TK4S")
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Description))]
        private string _meaning = string.Empty;

        /// <summary>
        /// Nhãn phân loại trường byte (VD: "Slave Address", "Function Code", "Data Payload", "CRC-16")
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Label))]
        private string _category = string.Empty;

        /// <summary>
        /// Nhãn hiển thị in đậm trong Tooltip (Bí danh tương thích cho Category: "Slave Address", "Function Code", v.v.)
        /// </summary>
        public string Label
        {
            get => Category;
            set => Category = value;
        }

        /// <summary>
        /// Màu sắc phân biệt loại byte trên UI (SolidColorBrush)
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Color))]
        private SolidColorBrush _backgroundColor = DefaultBrush;

        partial void OnBackgroundColorChanged(SolidColorBrush value)
        {
            if (value != null)
            {
                string hex = value.Color.ToString();
                if (ColorHex != hex)
                {
                    ColorHex = hex;
                }
            }
        }

        /// <summary>
        /// Màu sắc phân biệt loại byte trên UI (Bí danh tương thích cho BackgroundColor)
        /// </summary>
        public SolidColorBrush Color
        {
            get => BackgroundColor;
            set => BackgroundColor = value;
        }

        /// <summary>
        /// Chuỗi mã màu HEX (VD: "#3B82F6", "#10B981", "#8B5CF6", "#F59E0B")
        /// </summary>
        [ObservableProperty]
        private string _colorHex = "#3B82F6";

        partial void OnColorHexChanged(string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                var brush = GetBrush(value);
                if (brush != null && BackgroundColor != brush && BackgroundColor?.Color != brush.Color)
                {
                    BackgroundColor = brush;
                }
            }
        }

        /// <summary>
        /// Vị trí index của byte trong khung tin (0-based)
        /// </summary>
        [ObservableProperty]
        private int _byteIndex = 0;

        /// <summary>
        /// Giá trị số thập phân của byte (0..255)
        /// </summary>
        [ObservableProperty]
        private int _decimalValue = 0;

        /// <summary>
        /// Giải thích chi tiết hiển thị khi hover
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Description))]
        private string _tooltipDescription = string.Empty;

        /// <summary>
        /// Diễn giải chi tiết hiển thị bên dưới Label trong ToolTip (VD: "Địa chỉ của đồng hồ nhiệt TK4S")
        /// </summary>
        public string Description
        {
            get => !string.IsNullOrEmpty(TooltipDescription) ? TooltipDescription : Meaning;
            set => TooltipDescription = value;
        }

        public ParsedByteItem()
        {
        }

        /// <summary>
        /// Khởi tạo ParsedByteItem theo định dạng chuẩn giáo trình: HexCode, Label, Description, SolidColorBrush
        /// </summary>
        public ParsedByteItem(string hexCode, string label, string description, SolidColorBrush color)
        {
            HexValue = hexCode;
            Category = label;
            Meaning = description;
            TooltipDescription = description;
            BackgroundColor = color;

            if (byte.TryParse(hexCode, System.Globalization.NumberStyles.HexNumber, null, out byte dec))
            {
                DecimalValue = dec;
            }
        }

        /// <summary>
        /// Constructor tương thích nhận Brush
        /// </summary>
        public ParsedByteItem(string hexCode, string label, string description, Brush color)
            : this(hexCode, label, description, color as SolidColorBrush ?? DefaultBrush)
        {
        }

        /// <summary>
        /// Khởi tạo ParsedByteItem đầy đủ tham số chi tiết
        /// </summary>
        public ParsedByteItem(string hexValue, string meaning, string category, SolidColorBrush backgroundColor, int byteIndex = 0, string? tooltipDescription = null)
        {
            HexValue = hexValue;
            Meaning = meaning;
            Category = category;
            BackgroundColor = backgroundColor;
            ByteIndex = byteIndex;

            if (byte.TryParse(hexValue, System.Globalization.NumberStyles.HexNumber, null, out byte dec))
            {
                DecimalValue = dec;
            }

            TooltipDescription = tooltipDescription ?? $"{category}: {meaning}";
        }

        /// <summary>
        /// Constructor tương thích nhận Brush
        /// </summary>
        public ParsedByteItem(string hexValue, string meaning, string category, Brush backgroundColor, int byteIndex = 0, string? tooltipDescription = null)
            : this(hexValue, meaning, category, backgroundColor as SolidColorBrush ?? DefaultBrush, byteIndex, tooltipDescription)
        {
        }

        /// <summary>
        /// Khởi tạo ParsedByteItem nhận mã màu chuỗi HEX (VD: "#3B82F6", "#10B981")
        /// </summary>
        public ParsedByteItem(string hexValue, string category, string meaning, string colorHex, int byteIndex = 0, string? tooltipDescription = null)
            : this(hexValue, meaning, category, GetBrush(colorHex), byteIndex, tooltipDescription)
        {
            ColorHex = colorHex;
        }
    }
}
