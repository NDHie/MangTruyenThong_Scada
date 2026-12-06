using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MangTruyenThong.Views
{
    /// <summary>
    /// Thanh điều khiển 2 tầng cố định dùng chung cho cả 3 tab Chẩn đoán Giao thức
    /// (Kênh RS-485, Kênh RS-422, Kênh Ethernet).
    /// </summary>
    public partial class ProtocolHeaderBar : UserControl
    {
        public static readonly DependencyProperty ChannelTitleProperty = DependencyProperty.Register(
            nameof(ChannelTitle), typeof(string), typeof(ProtocolHeaderBar), new PropertyMetadata("Kênh giám sát"));

        public static readonly DependencyProperty ChannelSubtitleProperty = DependencyProperty.Register(
            nameof(ChannelSubtitle), typeof(string), typeof(ProtocolHeaderBar), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty ChannelToolTipProperty = DependencyProperty.Register(
            nameof(ChannelToolTip), typeof(string), typeof(ProtocolHeaderBar), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty ConfigContentProperty = DependencyProperty.Register(
            nameof(ConfigContent), typeof(object), typeof(ProtocolHeaderBar), new PropertyMetadata(null));

        public static readonly DependencyProperty ExtraStatsContentProperty = DependencyProperty.Register(
            nameof(ExtraStatsContent), typeof(object), typeof(ProtocolHeaderBar), new PropertyMetadata(null));

        public static readonly DependencyProperty ConnectCommandProperty = DependencyProperty.Register(
            nameof(ConnectCommand), typeof(ICommand), typeof(ProtocolHeaderBar), new PropertyMetadata(null));

        public static readonly DependencyProperty ConnectButtonTextProperty = DependencyProperty.Register(
            nameof(ConnectButtonText), typeof(string), typeof(ProtocolHeaderBar), new PropertyMetadata("Kết nối"));

        public static readonly DependencyProperty IsChannelConnectedProperty = DependencyProperty.Register(
            nameof(IsChannelConnected), typeof(bool), typeof(ProtocolHeaderBar), new PropertyMetadata(false));

        public static readonly DependencyProperty CanConnectChannelProperty = DependencyProperty.Register(
            nameof(CanConnectChannel), typeof(bool), typeof(ProtocolHeaderBar), new PropertyMetadata(true));

        public static readonly DependencyProperty ScanCommandProperty = DependencyProperty.Register(
            nameof(ScanCommand), typeof(ICommand), typeof(ProtocolHeaderBar), new PropertyMetadata(null));

        public static readonly DependencyProperty ScanButtonTextProperty = DependencyProperty.Register(
            nameof(ScanButtonText), typeof(string), typeof(ProtocolHeaderBar), new PropertyMetadata("Quét"));

        public static readonly DependencyProperty ScanToolTipProperty = DependencyProperty.Register(
            nameof(ScanToolTip), typeof(string), typeof(ProtocolHeaderBar), new PropertyMetadata(string.Empty));

        public string ChannelTitle
        {
            get => (string)GetValue(ChannelTitleProperty);
            set => SetValue(ChannelTitleProperty, value);
        }

        public string ChannelSubtitle
        {
            get => (string)GetValue(ChannelSubtitleProperty);
            set => SetValue(ChannelSubtitleProperty, value);
        }

        public string ChannelToolTip
        {
            get => (string)GetValue(ChannelToolTipProperty);
            set => SetValue(ChannelToolTipProperty, value);
        }

        public object? ConfigContent
        {
            get => GetValue(ConfigContentProperty);
            set => SetValue(ConfigContentProperty, value);
        }

        public object? ExtraStatsContent
        {
            get => GetValue(ExtraStatsContentProperty);
            set => SetValue(ExtraStatsContentProperty, value);
        }

        public ICommand? ConnectCommand
        {
            get => (ICommand?)GetValue(ConnectCommandProperty);
            set => SetValue(ConnectCommandProperty, value);
        }

        public string ConnectButtonText
        {
            get => (string)GetValue(ConnectButtonTextProperty);
            set => SetValue(ConnectButtonTextProperty, value);
        }

        public bool IsChannelConnected
        {
            get => (bool)GetValue(IsChannelConnectedProperty);
            set => SetValue(IsChannelConnectedProperty, value);
        }

        public bool CanConnectChannel
        {
            get => (bool)GetValue(CanConnectChannelProperty);
            set => SetValue(CanConnectChannelProperty, value);
        }

        public ICommand? ScanCommand
        {
            get => (ICommand?)GetValue(ScanCommandProperty);
            set => SetValue(ScanCommandProperty, value);
        }

        public string ScanButtonText
        {
            get => (string)GetValue(ScanButtonTextProperty);
            set => SetValue(ScanButtonTextProperty, value);
        }

        public string ScanToolTip
        {
            get => (string)GetValue(ScanToolTipProperty);
            set => SetValue(ScanToolTipProperty, value);
        }

        public ProtocolHeaderBar()
        {
            InitializeComponent();
        }
    }
}
