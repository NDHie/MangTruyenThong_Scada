using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MangTruyenThong.ViewModels
{
    /// <summary>
    /// ViewModel quản lý Bảng điều khiển tổng quan mạng truyền thông toàn nhà máy.
    /// Tính toán và hiển thị trực tiếp dữ liệu đo đạc thực tế từ các kênh phần cứng (FX5U, Matrix 220, RS-485, RS-422).
    /// </summary>
    public partial class SystemDashboardViewModel : ObservableObject
    {
        private readonly MainViewModel? _mainVm;
        private readonly Stopwatch _uptimeStopwatch;
        private readonly DispatcherTimer _refreshTimer;

        [ObservableProperty]
        private string _title = "Tổng quan hệ thống truyền thông toàn nhà máy";

        [ObservableProperty]
        private int _totalActiveStations = 0;

        [ObservableProperty]
        private string _stationsDetailText = "0 / 4 kênh đang hoạt động";

        [ObservableProperty]
        private int _totalPacketsCaptured = 0;

        [ObservableProperty]
        private string _packetsDetailText = "Đang chờ thu thập gói tin";

        [ObservableProperty]
        private double _networkHealthPercentage = 100.0;

        [ObservableProperty]
        private string _healthDetailText = "0 lỗi CRC / Timeout (100.0% toàn vẹn)";

        [ObservableProperty]
        private string _systemUptime = "00:00:00";

        // Trạng thái RS-485
        [ObservableProperty]
        private string _rs485Status = "Chưa kết nối cổng COM";

        [ObservableProperty]
        private bool _isRs485Active = false;

        // Trạng thái RS-422
        [ObservableProperty]
        private string _rs422Status = "Chưa kết nối cổng COM";

        [ObservableProperty]
        private bool _isRs422Active = false;

        // Trạng thái Ethernet
        [ObservableProperty]
        private string _ethernetStatus = "Mất kết nối tới PLC FX5U";

        [ObservableProperty]
        private bool _isEthernetActive = false;

        // Trạng thái Matrix 220
        [ObservableProperty]
        private string _datamanStatus = "Chưa kết nối đầu đọc";

        [ObservableProperty]
        private bool _isDatamanActive = false;

        [ObservableProperty]
        private ObservableCollection<string> _recentAlerts = new();

        public SystemDashboardViewModel(MainViewModel? mainVm = null)
        {
            _mainVm = mainVm;
            _uptimeStopwatch = Stopwatch.StartNew();

            // Lắng nghe sự kiện log thực tế nếu MainVm có sẵn
            if (_mainVm != null)
            {
                _mainVm.SystemLogs.CollectionChanged += OnSystemLogsChanged;
            }

            // Đồng hồ cập nhật định kỳ mỗi 1 giây
            _refreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _refreshTimer.Tick += (s, e) => UpdateLiveMetrics();
            _refreshTimer.Start();

            UpdateLiveMetrics();
        }

        private void OnSystemLogsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && e.NewItems != null)
            {
                foreach (var item in e.NewItems)
                {
                    if (item is string logStr)
                    {
                        RecentAlerts.Insert(0, logStr);
                        if (RecentAlerts.Count > 50)
                        {
                            RecentAlerts.RemoveAt(RecentAlerts.Count - 1);
                        }
                    }
                }
            }
            else if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                RecentAlerts.Clear();
            }
        }

        [RelayCommand]
        public void RefreshDashboard()
        {
            UpdateLiveMetrics();
        }

        public void UpdateLiveMetrics()
        {
            // 1. Cập nhật Uptime thực tế
            var elapsed = _uptimeStopwatch.Elapsed;
            if (elapsed.TotalDays >= 1)
            {
                SystemUptime = $"{(int)elapsed.TotalDays} ngày {elapsed.Hours:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
            }
            else
            {
                SystemUptime = $"{elapsed.Hours:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
            }

            if (_mainVm == null)
            {
                return;
            }

            // 2. Trạng thái các kênh truyền thông thực tế
            bool rs485Online = _mainVm.Rs485WorkspaceVM?.IsCapturing == true;
            bool rs422Online = _mainVm.Rs422WorkspaceVM?.IsCapturing == true;
            bool plcOnline = _mainVm.PlcSlmpVM?.IsConnected == true;
            bool barcodeOnline = _mainVm.EthernetWorkspaceVM?.IsConnected == true;

            IsRs485Active = rs485Online;
            IsRs422Active = rs422Online;
            IsEthernetActive = plcOnline;
            IsDatamanActive = barcodeOnline;

            // RS-485
            string port485 = _mainVm.Rs485Config != null && !string.IsNullOrEmpty(_mainVm.Rs485Config.PortName)
                ? _mainVm.Rs485Config.PortName
                : "Chưa chọn COM";
            int baud485 = _mainVm.Rs485Config?.BaudRate ?? 19200;
            Rs485Status = rs485Online
                ? $"Đang thu thập Modbus RTU trên {port485} @ {baud485} bps"
                : $"Sẵn sàng kết nối ({port485} @ {baud485} bps) - Đang ngắt";

            // RS-422
            string port422 = _mainVm.Rs422Config != null && !string.IsNullOrEmpty(_mainVm.Rs422Config.PortName)
                ? _mainVm.Rs422Config.PortName
                : "Chưa chọn COM";
            int baud422 = _mainVm.Rs422Config?.BaudRate ?? 115200;
            Rs422Status = rs422Online
                ? $"Đang giải mã MELSOFT / GOT trên {port422} @ {baud422} bps"
                : $"Sẵn sàng kết nối ({port422} @ {baud422} bps) - Đang ngắt";

            // Ethernet SLMP FX5U
            string plcIp = _mainVm.PlcSlmpVM?.PlcIp ?? "192.168.3.250";
            int plcPort = _mainVm.PlcSlmpVM?.PlcPort ?? 5007;
            EthernetStatus = plcOnline
                ? $"Đã kết nối PLC FX5U ({plcIp}:{plcPort} SLMP 3E Binary)"
                : $"Chưa kết nối tới PLC FX5U ({plcIp}:{plcPort})";

            // Matrix 220
            string barIp = _mainVm.EthernetWorkspaceVM?.SelectedIp ?? "192.168.3.70";
            int barPort = _mainVm.EthernetWorkspaceVM?.ControlPort ?? 51236;
            DatamanStatus = barcodeOnline
                ? $"Đã kết nối Đầu đọc Matrix 220 ({barIp}:{barPort})"
                : $"Chưa kết nối Đầu đọc Matrix 220 ({barIp}:{barPort})";

            // 3. Tính toán KPI
            int activeCount = (rs485Online ? 1 : 0) + (rs422Online ? 1 : 0) + (plcOnline ? 1 : 0) + (barcodeOnline ? 1 : 0);
            TotalActiveStations = activeCount;
            StationsDetailText = $"{activeCount} / 4 kênh đang hoạt động";

            int totalPackets = _mainVm.TotalTxCount + _mainVm.TotalRxCount + (_mainVm.EthernetWorkspaceVM?.TotalScanCount ?? 0);
            TotalPacketsCaptured = totalPackets;
            PacketsDetailText = totalPackets > 0
                ? $"Tx: {_mainVm.TotalTxCount:N0} | Rx: {_mainVm.TotalRxCount:N0} | Scan: {(_mainVm.EthernetWorkspaceVM?.TotalScanCount ?? 0):N0}"
                : "Đang chờ thu thập gói tin";

            int totalErrors = _mainVm.TotalErrorCount;
            if (totalPackets == 0)
            {
                NetworkHealthPercentage = 100.0;
                HealthDetailText = "Không có gói tin lỗi (100.0% toàn vẹn)";
            }
            else
            {
                double health = (double)(totalPackets - totalErrors) / totalPackets * 100.0;
                if (health < 0) health = 0;
                if (health > 100) health = 100;
                NetworkHealthPercentage = health;
                HealthDetailText = $"{totalErrors} gói lỗi / {totalPackets:N0} gói tin ({health:F2}% toàn vẹn)";
            }
        }
    }
}
