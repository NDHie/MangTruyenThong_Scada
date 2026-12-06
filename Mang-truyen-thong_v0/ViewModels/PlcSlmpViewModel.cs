using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MangTruyenThong.Controllers;
using MangTruyenThong.Models;
using MangTruyenThong.Services;

namespace MangTruyenThong.ViewModels
{
    /// <summary>
    /// ViewModel trung tâm điều khiển và giám sát PLC FX5U qua giao thức Ethernet SLMP (3E Binary - TCP 5007).
    /// Hỗ trợ:
    ///   - Đọc khối 40 Word D750..D789 mỗi 100ms
    ///   - Lệnh hệ thống (Start/Stop/Reset/Home) với xác nhận Acknowledge (D758.0..3)
    ///   - Tự động bắt tay Barcode Handshake (D751 <-> M4555/M4556, D800..D820)
    ///   - Giám sát & cài đặt Biến tần Delta VFD (D781/782, D821..D826)
    ///   - Thao tác tay Manual IO (Băng tải, Motor Jog, Xylanh NG & Phân loại 1)
    ///   - Điều khiển M1000/M2014 qua IModbusVfdController
    /// </summary>
    public partial class PlcSlmpViewModel : ObservableObject, IDisposable, ICaptureSession
    {
        private readonly IModbusVfdController _controller;
        private readonly PlcEthernetSyncService _syncService;
        private readonly IMatrix220Service? _matrix220Service;
        private bool _disposed = false;

        #region ICaptureSession
        // Luôn trả về false: Trạm điều khiển PLC là SCADA trung tâm vận hành sa bàn,
        // duy trì kết nối liên tục kể cả khi chuyển sang các tab bóc tách gói tin (RS-485, RS-422, Ethernet, Dashboard)
        public bool IsCapturing => false;
        public string CaptureDescription => $"PLC FX5U — SLMP {PlcIp}:{PlcPort}";
        public Task StopCaptureAsync() => DisconnectAsync();
        #endregion

        public MangTruyenThong.Services.Tracing.CameraTransactionCoordinator? Coordinator { get; set; }

        [ObservableProperty]
        private bool _isReplayLocked;

        partial void OnIsReplayLockedChanged(bool value) => RefreshCommandStates();

        // ---- Observable Properties: Kết nối & Header ----
        [ObservableProperty]
        private string _title = "Bảng Điều Khiển PLC FX5U & Hệ Thống (Ethernet SLMP)";

        [ObservableProperty]
        private string _deviceIcon = "🎛️";

        [ObservableProperty]
        private string _connectionStatus = "Đang chờ kết nối...";

        [ObservableProperty]
        private bool _isConnected;

        partial void OnIsConnectedChanged(bool value)
        {
            OnPropertyChanged(nameof(PlcStatusText));
            RefreshCommandStates();
        }

        [ObservableProperty]
        private bool _isReconnecting;

        partial void OnIsReconnectingChanged(bool value)
        {
            OnPropertyChanged(nameof(PlcStatusText));
        }

        /// <summary>Nhãn trạng thái liên kết PLC hiển thị nổi bật (ONLINE / OFFLINE / ĐANG KẾT NỐI LẠI).</summary>
        public string PlcStatusText => IsReconnecting
            ? "ĐANG KẾT NỐI LẠI"
            : (IsConnected ? "PLC ONLINE" : "PLC OFFLINE");

        /// <summary>Nhãn trạng thái kết nối đầu đọc mã vạch hiển thị nổi bật.</summary>
        public string BarcodeStatusText => IsMatrix220Connected ? "BARCODE ONLINE" : "BARCODE OFFLINE";

        [ObservableProperty]
        private string _plcIp = "192.168.3.250";

        [ObservableProperty]
        private int _plcPort = 5007;

        [ObservableProperty]
        private bool _heartbeatActive;

        [ObservableProperty]
        private int _cycleTimeMs = 100;

        // ---- Observable Properties: Trạng thái hệ thống ----
        [ObservableProperty]
        private PlcEthernetSnapshot _snapshot = new();

        [ObservableProperty]
        private string _systemStateText = "CHƯA KẾT NỐI";

        [ObservableProperty]
        private SolidColorBrush _systemStateBrush = new(Color.FromRgb(148, 163, 184)); // Slate-400

        [ObservableProperty]
        private int _currentModel = 0;

        [ObservableProperty]
        private bool _hasPlcError;

        [ObservableProperty]
        private string _mainErrorDescription = "Hệ thống hoạt động bình thường";

        // ---- Acknowledge LEDs ----
        [ObservableProperty] private bool _startAckLed;
        [ObservableProperty] private bool _stopAckLed;
        [ObservableProperty] private bool _resetAckLed;
        [ObservableProperty] private bool _returnAckLed;

        // ---- Barcode Handshake ----
        [ObservableProperty] private bool _isBarcodeRequested;
        [ObservableProperty] private string _barcodeStateText = "IDLE (Sẵn sàng)";
        [ObservableProperty] private string _lastBarcodeData = "---";
        [ObservableProperty] private string _lastBarcodeTypeText = "---";
        [ObservableProperty] private bool _isAutoBarcodeEnabled = true;
        [ObservableProperty] private string _simulatedBarcodeText = "";
        [ObservableProperty] private int _simulatedBarcodeType = 1; // 1 = NG

        // ---- Thống kê sản lượng & Phân loại 4 nhóm chuẩn HMI (Bùi Nhật Huy sa bàn) ----
        [ObservableProperty] private int _totalProcessedCount = 0;
        [ObservableProperty] private int _totalOkCount = 0;
        [ObservableProperty] private int _totalNgCount = 0;
        [ObservableProperty] private int _countCode128 = 0;
        [ObservableProperty] private int _countEan13 = 0;
        [ObservableProperty] private int _countQr = 0;
        [ObservableProperty] private int _countNg = 0;
        [ObservableProperty] private double _goodReadRatePercent = 100.0;

        // ---- Giám sát I/O Sa bàn Thực tế (Cảm biến quang & Tháp đèn Y20..Y23) ----
        [ObservableProperty] private bool _towerLampRed;
        [ObservableProperty] private bool _towerLampYellow;
        [ObservableProperty] private bool _towerLampGreen;
        [ObservableProperty] private bool _towerLampBuzzer;
        [ObservableProperty] private bool _sensorX10DetectProd;
        [ObservableProperty] private bool _sensorX14SortNg;
        [ObservableProperty] private bool _sensorX15SortL1;
        [ObservableProperty] private bool _sensorX16PassOk;

        // ---- VFD Telemetry & Controls ----
        [ObservableProperty] private double _vfdCurrentFreqHz = 0.0;
        [ObservableProperty] private double _vfdCurSetFreqHz = 0.0;
        [ObservableProperty] private double _vfdOutputCurrentA = 0.0;
        [ObservableProperty] private ushort _vfdStatus = 0;
        [ObservableProperty] private ushort _vfdErrorCode = 0;
        [ObservableProperty] private double _targetVfdFreq = 45.0; // 45.00 Hz
        [ObservableProperty] private double _targetVfdAccl = 1.0;  // Đơn vị giây (0.1..60.0s), D822 = Target * 10
        [ObservableProperty] private double _targetVfdDeAccl = 1.0; // Đơn vị giây (0.1..60.0s), D823 = Target * 10
        [ObservableProperty] private double _vfdCurAcclSec = 1.0;   // Đọc từ D777 / 10.0
        [ObservableProperty] private double _vfdCurDeAcclSec = 1.0; // Đọc từ D778 / 10.0

        // ---- VFD JOG Telemetry & Controls (M4562, M4563, M4573 / D824, D825, D826) ----
        [ObservableProperty] private double _targetVfdJogFreq = 5.0; // 5.00 Hz, D824 = Target * 100
        [ObservableProperty] private double _targetVfdJogAccl = 0.5; // Đơn vị giây, D825 = Target * 10
        [ObservableProperty] private double _targetVfdJogDeAccl = 0.5; // Đơn vị giây, D826 = Target * 10
        [ObservableProperty] private double _vfdCurJogFreqHz = 0.0;  // Đọc từ D786 / 100.0
        [ObservableProperty] private double _vfdCurJogAcclSec = 0.5;  // Đọc từ D784 / 10.0
        [ObservableProperty] private double _vfdCurJogDeAcclSec = 0.5; // Đọc từ D785 / 10.0

        // ---- Matrix 220 Settings & Status ----
        /// <summary>
        /// Endpoint đầu đọc lấy từ tab Matrix 220 (cấu hình duy nhất tại đó), chỉ để hiển thị.
        /// </summary>
        [ObservableProperty] private string _barcodeEndpointText = "192.168.3.70:51236";

        public bool IsMatrix220Connected => _matrix220Service?.IsConnected ?? false;
        public string Matrix220StatusText => IsMatrix220Connected ? "ONLINE" : "OFFLINE";
        public SolidColorBrush Matrix220StatusBrush => IsMatrix220Connected
            ? new SolidColorBrush(Color.FromRgb(16, 185, 129))
            : new SolidColorBrush(Color.FromRgb(148, 163, 184));

        // ---- Trạng thái link serial RS-485 / RS-422 (chạy song song ở nền) ----
        private MainViewModel? _mainVm;

        /// <summary>Gắn MainViewModel để đọc trạng thái các link serial đang chạy song song.</summary>
        public void AttachMainViewModel(MainViewModel mainVm)
        {
            _mainVm = mainVm;
            NotifySerialLinkStatesChanged();
        }

        public bool IsRs485Connected => _mainVm?.IsProtocolConnected(NetworkProtocolType.RS485) ?? false;
        public bool IsRs422Connected => _mainVm?.IsProtocolConnected(NetworkProtocolType.RS422) ?? false;
        public string Rs485LinkStatusText => IsRs485Connected ? "RS-485 ONLINE — đang thu dữ liệu" : "RS-485 OFFLINE — chưa mở cổng COM";
        public string Rs422LinkStatusText => IsRs422Connected ? "RS-422 ONLINE — đang thu dữ liệu" : "RS-422 OFFLINE — chưa mở cổng COM";

        /// <summary>Phát thay đổi khi một link serial mở/đóng để đèn báo trên header cập nhật.</summary>
        public void NotifySerialLinkStatesChanged()
        {
            OnPropertyChanged(nameof(IsRs485Connected));
            OnPropertyChanged(nameof(IsRs422Connected));
            OnPropertyChanged(nameof(Rs485LinkStatusText));
            OnPropertyChanged(nameof(Rs422LinkStatusText));
        }

        public bool IsAutoHandshakeEnabled
        {
            get => _syncService.AutoBarcodeHandshakeEnabled;
            set
            {
                if (_syncService.AutoBarcodeHandshakeEnabled != value)
                {
                    _syncService.AutoBarcodeHandshakeEnabled = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>
        /// Cập nhật endpoint hiển thị (IP:Port) từ cấu hình duy nhất tại tab Matrix 220.
        /// </summary>
        public void RefreshBarcodeEndpoint(string endpoint)
        {
            BarcodeEndpointText = string.IsNullOrWhiteSpace(endpoint) ? "—" : endpoint;
        }

        // ---- Điều khiển M1000/M2014 ----
        [ObservableProperty] private bool _vfdMode;
        [ObservableProperty] private string _m1000State = "---";
        [ObservableProperty] private string _m2014State = "---";
        public IModbusVfdController Controller => _controller;
        public PlcEthernetSyncService SyncService => _syncService;

        [ObservableProperty]
        private ObservableCollection<string> _plcLogs = new();

        // ---- GÓI TIN SLMP (FRAMES) phát ra từ vòng lặp PLC Ethernet Sync ----
        [ObservableProperty]
        private ObservableCollection<NetworkFrameItem> _plcFrames = new();

        // ================================================================== //
        //  COMMANDS                                                          //
        // ================================================================== //
        public IAsyncRelayCommand ConnectCommand { get; }
        public IAsyncRelayCommand DisconnectCommand { get; }
        public IAsyncRelayCommand SwitchToVfdCommand { get; }
        public IAsyncRelayCommand StartCommand { get; }
        public IRelayCommand ClearLogsCommand { get; }

        // System Master Commands
        public IAsyncRelayCommand StartSystemCommand { get; }
        public IAsyncRelayCommand StopSystemCommand { get; }
        public IAsyncRelayCommand ResetSystemCommand { get; }
        public IAsyncRelayCommand ReturnHomeCommand { get; }

        // Command Aliases matching PlcSlmpView.xaml bindings
        public IAsyncRelayCommand SendStartCommand => StartSystemCommand;
        public IAsyncRelayCommand SendStopCommand => StopSystemCommand;
        public IAsyncRelayCommand SendResetCommand => ResetSystemCommand;
        public IAsyncRelayCommand SendHomeCommand => ReturnHomeCommand;
        public IAsyncRelayCommand SetVfdFreqCommand => ApplyVfdFreqCommand;
        public IAsyncRelayCommand SetVfdAcclCommand => ApplyVfdAcclCommand;
        public IAsyncRelayCommand SetVfdDeAcclCommand => ApplyVfdDeAcclCommand;
        public IAsyncRelayCommand SetVfdJogFreqCommand => ApplyVfdJogFreqCommand;
        public IAsyncRelayCommand SetVfdJogAcclCommand => ApplyVfdJogAcclCommand;
        public IAsyncRelayCommand SetVfdJogDeAcclCommand => ApplyVfdJogDeAcclCommand;
        public IAsyncRelayCommand StartVfdForwardCommand => RunConvFwdCommand;
        public IAsyncRelayCommand StartVfdReverseCommand => RunConvBkCommand;
        public IAsyncRelayCommand StopVfdCommand => StopConvCommand;
        public IAsyncRelayCommand JogPlusCommand => JogPlusPulseCommand;
        public IAsyncRelayCommand JogMinusCommand => JogMinusPulseCommand;
        public IAsyncRelayCommand TriggerBarcodeCommand => TriggerBarcodeScanCommand;
        public IAsyncRelayCommand PushNgCylCommand => PushSngCylCommand;
        public IAsyncRelayCommand RetNgCylCommand => RetSngCylCommand;

        // VFD Commands
        public IAsyncRelayCommand ApplyVfdFreqCommand { get; }
        public IAsyncRelayCommand ApplyVfdAcclCommand { get; }
        public IAsyncRelayCommand ApplyVfdDeAcclCommand { get; }
        public IAsyncRelayCommand ApplyVfdJogFreqCommand { get; }
        public IAsyncRelayCommand ApplyVfdJogAcclCommand { get; }
        public IAsyncRelayCommand ApplyVfdJogDeAcclCommand { get; }
        public IAsyncRelayCommand JogPlusPulseCommand { get; }
        public IAsyncRelayCommand JogMinusPulseCommand { get; }

        // Barcode Commands
        public IAsyncRelayCommand TriggerBarcodeScanCommand { get; }
        public IAsyncRelayCommand SendSimulatedBarcodeCommand { get; }
        public IRelayCommand ResetProductionStatsCommand { get; }

        // Manual IO Commands
        public IAsyncRelayCommand RunConvFwdCommand { get; }
        public IAsyncRelayCommand RunConvBkCommand { get; }
        public IAsyncRelayCommand StopConvCommand { get; }
        public IAsyncRelayCommand<bool> JogMotorPlusCommand { get; }
        public IAsyncRelayCommand<bool> JogMotorMinusCommand { get; }
        public IAsyncRelayCommand PushSngCylCommand { get; }
        public IAsyncRelayCommand RetSngCylCommand { get; }
        public IAsyncRelayCommand PushSt1CylCommand { get; }
        public IAsyncRelayCommand RetSt1CylCommand { get; }

        // Navigation shortcuts to analyzer & peripheral workspaces
        public Action<string>? NavigateToWorkspaceRequested { get; set; }

        /// <summary>
        /// Callback đẩy thông báo lên App (banner góc phải): (severity, title, message).
        /// Severity: Info / Success / Warning / Error.
        /// </summary>
        public Action<string, string, string>? AppNotificationRequested { get; set; }
        public IRelayCommand OpenRs485AnalyzerCommand { get; }
        public IRelayCommand OpenRs422AnalyzerCommand { get; }
        public IRelayCommand OpenMatrix220CameraCommand { get; }
        public IRelayCommand OpenEthernetAnalyzerCommand { get; }

        public PlcSlmpViewModel(
            IModbusVfdController controller,
            PlcEthernetSyncService? syncService = null,
            IMatrix220Service? matrix220Service = null)
        {
            _controller = controller ?? throw new ArgumentNullException(nameof(controller));
            _matrix220Service = matrix220Service;

            // Khởi tạo SyncService (nếu chưa truyền vào thì tạo mới)
            _syncService = syncService ?? new PlcEthernetSyncService();
            _syncService.IsBarcodeReaderOnline = _matrix220Service?.IsConnected ?? false;

            // Khởi tạo các RelayCommands
            ConnectCommand = new AsyncRelayCommand(ConnectAsync, () => !IsReplayLocked);
            DisconnectCommand = new AsyncRelayCommand(DisconnectAsync, () => IsConnected);
            SwitchToVfdCommand = new AsyncRelayCommand(SwitchToVfdAsync, () => IsConnected && !IsReplayLocked);
            StartCommand = new AsyncRelayCommand(StartAsync, () => IsConnected && !IsReplayLocked);
            ClearLogsCommand = new RelayCommand(ClearLogs);

            StartSystemCommand = new AsyncRelayCommand(() => _syncService.SendStartCommandAsync(), () => IsConnected);
            StopSystemCommand = new AsyncRelayCommand(() => _syncService.SendStopCommandAsync(), () => IsConnected);
            ResetSystemCommand = new AsyncRelayCommand(() => _syncService.SendResetCommandAsync(), () => IsConnected);
            ReturnHomeCommand = new AsyncRelayCommand(() => _syncService.SendReturnHomeCommandAsync(), () => IsConnected);

            ApplyVfdFreqCommand = new AsyncRelayCommand(() => _syncService.SetVfdFrequencyAsync(TargetVfdFreq), () => IsConnected);
            ApplyVfdAcclCommand = new AsyncRelayCommand(ApplyVfdAcclAsync, () => IsConnected);
            ApplyVfdDeAcclCommand = new AsyncRelayCommand(ApplyVfdDeAcclAsync, () => IsConnected);
            ApplyVfdJogFreqCommand = new AsyncRelayCommand(() => _syncService.SetVfdJogFreqAsync(TargetVfdJogFreq), () => IsConnected);
            ApplyVfdJogAcclCommand = new AsyncRelayCommand(ApplyVfdJogAcclAsync, () => IsConnected);
            ApplyVfdJogDeAcclCommand = new AsyncRelayCommand(ApplyVfdJogDeAcclAsync, () => IsConnected);

            JogPlusPulseCommand = new AsyncRelayCommand(async () =>
            {
                PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] [JOG+] Nhấp Jog+ motor (M4567=1 trong 350ms)...");
                await _syncService.SetManualMotorJogAsync(true, true);
                await Task.Delay(350);
                await _syncService.SetManualMotorJogAsync(true, false);
            }, () => IsConnected);

            JogMinusPulseCommand = new AsyncRelayCommand(async () =>
            {
                PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] [JOG-] Nhấp Jog- motor (M4568=1 trong 350ms)...");
                await _syncService.SetManualMotorJogAsync(false, true);
                await Task.Delay(350);
                await _syncService.SetManualMotorJogAsync(false, false);
            }, () => IsConnected);

            TriggerBarcodeScanCommand = new AsyncRelayCommand(TriggerManualBarcodeScanAsync, () => IsConnected && IsMatrix220Connected && !IsReplayLocked);
            SendSimulatedBarcodeCommand = new AsyncRelayCommand(SendSimulatedBarcodeAsync, () => IsConnected && !IsReplayLocked);
            ResetProductionStatsCommand = new RelayCommand(ResetProductionStats);

            RunConvFwdCommand = new AsyncRelayCommand(() => _syncService.SetManualConveyorAsync(1), () => IsConnected);
            RunConvBkCommand = new AsyncRelayCommand(() => _syncService.SetManualConveyorAsync(2), () => IsConnected);
            StopConvCommand = new AsyncRelayCommand(() => _syncService.SetManualConveyorAsync(0), () => IsConnected);

            JogMotorPlusCommand = new AsyncRelayCommand<bool>(active => _syncService.SetManualMotorJogAsync(true, active), _ => IsConnected);
            JogMotorMinusCommand = new AsyncRelayCommand<bool>(active => _syncService.SetManualMotorJogAsync(false, active), _ => IsConnected);
            PushSngCylCommand = new AsyncRelayCommand(() => _syncService.SetManualSortNgCylinderAsync(true), () => IsConnected);
            RetSngCylCommand = new AsyncRelayCommand(() => _syncService.SetManualSortNgCylinderAsync(false), () => IsConnected);
            PushSt1CylCommand = new AsyncRelayCommand(() => _syncService.SetManualSortType1CylinderAsync(true), () => IsConnected);
            RetSt1CylCommand = new AsyncRelayCommand(() => _syncService.SetManualSortType1CylinderAsync(false), () => IsConnected);

            OpenRs485AnalyzerCommand = new RelayCommand(() => NavigateToWorkspaceRequested?.Invoke("RS485"));
            OpenRs422AnalyzerCommand = new RelayCommand(() => NavigateToWorkspaceRequested?.Invoke("RS422"));
            OpenMatrix220CameraCommand = new RelayCommand(() => NavigateToWorkspaceRequested?.Invoke("Ethernet"));
            OpenEthernetAnalyzerCommand = new RelayCommand(() => NavigateToWorkspaceRequested?.Invoke("Ethernet"));

            // Đăng ký sự kiện từ PlcEthernetSyncService
            _syncService.SnapshotUpdated += OnSnapshotUpdated;
            _syncService.ConnectionChanged += OnSyncConnectionChanged;
            _syncService.HeartbeatPulsed += OnHeartbeatPulsed;
            _syncService.LogMessage += OnSyncLogMessage;
            _syncService.PlcFrameLogged += OnPlcFrameLogged;
            _syncService.BarcodeScanRequested += OnBarcodeScanRequestedAsync;
            _syncService.BarcodeHandshakeCompleted += OnBarcodeHandshakeCompleted;
            _syncService.LinkNotification += OnSyncLinkNotification;

            // Đăng ký sự kiện từ Matrix220Service (cho cả trigger ngoài / phần cứng sa bàn)
            if (_matrix220Service != null)
            {
                _matrix220Service.ConnectionStatusChanged += OnMatrixConnectionChanged;
                _matrix220Service.BarcodeReceived += OnExternalBarcodeReceived;
            }

            // Đăng ký sự kiện từ controller cũ
            _controller.OnM1000Changed += OnM1000Changed;
            _controller.CanSwitchChanged += OnCanSwitchChanged;
            _controller.ConnectionChanged += OnConnectionChanged;

            PlcLogs.Add($"[{DateTime.Now:HH:mm:ss}] Khởi tạo PLC SCADA Dashboard. Sẵn sàng kết nối {PlcIp}:{PlcPort}.");
        }

        // ================================================================== //
        //  EVENT HANDLERS & UI UPDATES                                       //
        // ================================================================== //

        private void OnSnapshotUpdated(object? sender, PlcEthernetSnapshot snap)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                Snapshot = snap;
                SystemStateText = snap.SystemStateText;
                SystemStateBrush = snap.SystemState switch
                {
                    4 => new SolidColorBrush(Color.FromRgb(16, 185, 129)),  // Green - RUNNING
                    2 or 3 => new SolidColorBrush(Color.FromRgb(59, 130, 246)), // Blue - AUTO
                    1 => new SolidColorBrush(Color.FromRgb(14, 165, 233)), // Sky - HOME & MANUAL
                    0 => new SolidColorBrush(Color.FromRgb(234, 179, 8)),  // Yellow - MANUAL
                    5 => new SolidColorBrush(Color.FromRgb(239, 68, 68)),   // Red - ERROR
                    _ => new SolidColorBrush(Color.FromRgb(148, 163, 184))
                };

                CurrentModel = snap.CurrentModel;
                HasPlcError = snap.HasPlcError;
                MainErrorDescription = snap.HasPlcError
                    ? $"LỖI: Main={snap.SysErrorMain}, Barcode={snap.SysErrorBarcodeScan}, SortNG={snap.SysErrorSortNg}, Sort1={snap.SysErrorSortType1}, RS485/VFD={snap.SysErrorRs485Vfd}"
                    : "Hệ thống hoạt động bình thường";

                // Acknowledge LEDs
                StartAckLed = snap.StartAck;
                StopAckLed = snap.StopAck;
                ResetAckLed = snap.ResetAck;
                ReturnAckLed = snap.ReturnAck;

                // Barcode status & Cảm biến quang X10 phát hiện phôi
                IsBarcodeRequested = snap.IsBarcodeTriggerRequested;
                SensorX10DetectProd = snap.IsBarcodeTriggerRequested;

                // Tháp đèn 3 màu Y20..Y23 đồng bộ theo trạng thái sa bàn
                if (snap.HasPlcError || snap.SystemState == 5)
                {
                    TowerLampRed = true;
                    TowerLampYellow = false;
                    TowerLampGreen = false;
                    TowerLampBuzzer = true;
                }
                else if (snap.SystemState == 4)
                {
                    TowerLampRed = false;
                    TowerLampYellow = false;
                    TowerLampGreen = true;
                    TowerLampBuzzer = false;
                }
                else
                {
                    TowerLampRed = false;
                    TowerLampYellow = true;
                    TowerLampGreen = false;
                    TowerLampBuzzer = false;
                }

                // VFD
                VfdCurrentFreqHz = snap.VfdCurrentFreqHz;
                VfdCurSetFreqHz = snap.VfdCurSetFreqHz;
                VfdOutputCurrentA = snap.VfdOutputCurrentA;
                VfdCurAcclSec = Math.Round(snap.VfdAccl1 / 10.0, 1);
                VfdCurDeAcclSec = Math.Round(snap.VfdDeAccl1 / 10.0, 1);
                VfdCurJogFreqHz = snap.VfdJogFreqHz;
                VfdCurJogAcclSec = Math.Round(snap.VfdJogAccl / 10.0, 1);
                VfdCurJogDeAcclSec = Math.Round(snap.VfdJogDeAccl / 10.0, 1);
                VfdStatus = snap.VfdStatus;
                VfdErrorCode = snap.VfdErrorCode;
            });
        }

        private void OnHeartbeatPulsed(object? sender, bool bit)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                HeartbeatActive = bit;
            });
        }

        private void OnSyncLogMessage(object? sender, string msg)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                PlcLogs.Insert(0, msg);
                while (PlcLogs.Count > 300) PlcLogs.RemoveAt(PlcLogs.Count - 1);
            });
        }

        private void OnPlcFrameLogged(object? sender, PlcEthernetSyncService.PlcFrameEvent frame)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                bool isPcToPlc = frame.Direction?.StartsWith("PC", StringComparison.OrdinalIgnoreCase) == true;

                var item = new NetworkFrameItem
                {
                    SequenceNumber = PlcFrames.Count + 1,
                    Timestamp = frame.Timestamp,
                    Protocol = NetworkProtocolType.Ethernet,
                    Direction = isPcToPlc ? "Tx" : "Rx",
                    SourceDestination = $"{frame.Source} -> {frame.Destination}",
                    FrameType = frame.Kind,
                    Length = 8,
                    RawHexString = string.Empty,
                    ParsedSummary = frame.Detail,
                    StatusText = frame.Status,
                    IsValid = string.Equals(frame.Status, "OK", StringComparison.Ordinal)
                };
                item.InspectorLines.Add($"[GIAO THUC] Ethernet TCP/IP - SLMP (Kenh: {frame.Source} -> {frame.Destination})");
                item.InspectorLines.Add($"[Noi dung] {frame.Detail}");
                item.InspectorLines.Add($"[Trang thai] {frame.Status}");

                PlcFrames.Insert(0, item);
                if (PlcFrames.Count > 100) PlcFrames.RemoveAt(PlcFrames.Count - 1);
            });
        }

        private void OnSyncConnectionChanged(object? sender, bool connected)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                IsConnected = connected;
                if (connected)
                {
                    IsReconnecting = false;
                    ConnectionStatus = "Đã kết nối (Online)";
                }
                else
                {
                    // Nếu đang trong tiến trình tự kết nối lại thì giữ nguyên nhãn trạng thái.
                    ConnectionStatus = IsReconnecting ? "Đang kết nối lại..." : "Đã ngắt kết nối";
                }
                OnPropertyChanged(nameof(PlcStatusText));
                RefreshCommandStates();
            });
        }

        /// <summary>
        /// Nhận thông báo trạng thái liên kết TCP từ PlcEthernetSyncService:
        /// ghi nhật ký, cập nhật nhãn trạng thái nổi bật và đẩy banner lên App.
        /// </summary>
        private void OnSyncLinkNotification(object? sender, PlcEthernetSyncService.PlcLinkNotification n)
        {
            void Apply()
            {
                IsReconnecting = n.Kind == "LOST" || n.Kind == "RETRY";

                switch (n.Kind)
                {
                    case "LOST":
                        ConnectionStatus = "Mất kết nối - đang thử lại...";
                        _controller.Disconnect();
                        break;
                    case "RETRY":
                        ConnectionStatus = $"Đang kết nối lại ({n.Attempt}/{n.MaxAttempts})...";
                        break;
                    case "RECONNECTED":
                        ConnectionStatus = "Đã kết nối lại (Online)";
                        _ = _controller.StartAsync();
                        break;
                    case "FAILED":
                        ConnectionStatus = "Mất kết nối PLC";
                        _controller.Disconnect();
                        break;
                }

                if (n.Kind == "RETRY")
                {
                    PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] [RECONNECT] {n.Message}");
                }
                else
                {
                    PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] [{n.Severity.ToUpperInvariant()}] {n.Title}: {n.Message}");
                    AppNotificationRequested?.Invoke(n.Severity, n.Title, n.Message);
                }
                if (PlcLogs.Count > 200) PlcLogs.RemoveAt(PlcLogs.Count - 1);

                OnPropertyChanged(nameof(PlcStatusText));
            }

            // Dùng BeginInvoke để không chặn vòng poll/tiến trình disconnect khi UI đang bận.
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) Apply();
            else dispatcher.BeginInvoke(Apply);
        }

        private void OnMatrixConnectionChanged(bool connected)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                OnPropertyChanged(nameof(IsMatrix220Connected));
                OnPropertyChanged(nameof(Matrix220StatusText));
                OnPropertyChanged(nameof(Matrix220StatusBrush));
                OnPropertyChanged(nameof(BarcodeStatusText));
                RefreshCommandStates();
            });
            _ = _syncService.SetBarcodeReaderConnectedAsync(connected);
        }

        private void OnExternalBarcodeReceived(string code, string sym, IReadOnlyList<Point> corners)
        {
            if (IsReplayLocked) return;
            // Không đẩy kết quả Benchmark hoặc ManualScada về PLC qua đường trigger ngoài
            if (Coordinator != null && (Coordinator.IsBenchmarkSessionActive ||
                Coordinator.ActiveTransaction?.Origin == MangTruyenThong.Models.Tracing.TransactionOrigin.Benchmark ||
                Coordinator.ActiveTransaction?.Origin == MangTruyenThong.Models.Tracing.TransactionOrigin.ManualScada))
            {
                return;
            }

            // Xử lý khi đầu đọc mã vạch quét được từ trigger ngoài (cảm biến X10 / cờ cứng PLC)
            if (_syncService.BarcodeState == BarcodeHandshakeState.Idle && _syncService.AutoBarcodeHandshakeEnabled)
            {
                int type = ClassifyBarcode(code, sym);
                var payload = new BarcodeResultPayload
                {
                    BarcodeType = type,
                    BarcodeText = code,
                    IsOk = (type > 1)
                };

                Application.Current?.Dispatcher.Invoke(() =>
                {
                    PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] [TRIGGER NGOÀI/PHẦN CỨNG] Quét được: '{code}' ({sym}) -> Type={type}. Gửi PLC & kích bit...");
                });

                _ = _syncService.CompleteBarcodeScanAsync(payload, fromD751: false);
            }
        }

        public static int ClassifyBarcode(string? code, string? sym)
        {
            if (string.IsNullOrEmpty(code) || code.Equals("NO_READ", StringComparison.OrdinalIgnoreCase) || code.Equals("READ_NG", StringComparison.OrdinalIgnoreCase))
                return 1; // 1 = NG
            if (!string.IsNullOrEmpty(sym))
            {
                if (sym.Contains("EAN", StringComparison.OrdinalIgnoreCase)) return 2;
                if (sym.Contains("128", StringComparison.OrdinalIgnoreCase)) return 3;
                if (sym.Contains("QR", StringComparison.OrdinalIgnoreCase)) return 4;
            }
            if (code.Length == 13 && long.TryParse(code, out _)) return 2; // EAN13
            if (code.StartsWith("QR", StringComparison.OrdinalIgnoreCase)) return 4;
            return 3; // Code 128
        }

        private Task<BarcodeResultPayload?> OnBarcodeScanRequestedAsync() =>
            ExecuteBarcodeScanRequestAsync(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751);

        private async Task<BarcodeResultPayload?> ExecuteBarcodeScanRequestAsync(MangTruyenThong.Models.Tracing.TransactionOrigin origin)
        {
            if (IsReplayLocked)
            {
                return new BarcodeResultPayload { BarcodeType = 1, BarcodeText = "REPLAY_LOCKED", IsOk = false };
            }

            Application.Current?.Dispatcher.Invoke(() =>
            {
                BarcodeStateText = "ĐANG CHỤP MÃ...";
            });

            // Nếu có kết nối thật với đầu đọc Matrix 220
            if (_matrix220Service != null && _matrix220Service.IsConnected)
            {
                MangTruyenThong.Models.Tracing.ScanTransaction? tx = null;
                if (Coordinator != null)
                {
                    if (Coordinator.IsBenchmarkSessionActive || Coordinator.NeedsResync)
                    {
                        return new BarcodeResultPayload { BarcodeType = 1, BarcodeText = "BLOCKED_BY_COORDINATOR", IsOk = false };
                    }
                    // Nếu SnapshotUpdated vừa tạo giao dịch Created cho chu kỳ Auto D751 này thì dùng lại; các trường hợp khác mở giao dịch mới qua Coordinator
                    tx = Coordinator.ActiveTransaction;
                    if (tx == null ||
                        tx.Origin != origin ||
                        tx.State != MangTruyenThong.Models.Tracing.ScanTransactionState.Created)
                    {
                        if (!Coordinator.TryBeginTransaction(
                            origin,
                            _syncService.EffectiveResultHoldMs,
                            out tx))
                        {
                            return new BarcodeResultPayload { BarcodeType = 1, BarcodeText = "BUSY_OR_LOCKED", IsOk = false };
                        }
                    }
                }

                var tcs = new TaskCompletionSource<BarcodeResultPayload?>();
                Action<string, string, IReadOnlyList<Point>>? onBarcode = null;

                onBarcode = (code, sym, pts) =>
                {
                    _matrix220Service.BarcodeReceived -= onBarcode;
                    int type = ClassifyBarcode(code, sym);
                    tcs.TrySetResult(new BarcodeResultPayload
                    {
                        BarcodeType = type,
                        BarcodeText = code,
                        IsOk = (type > 1)
                    });
                };

                _matrix220Service.BarcodeReceived += onBarcode;
                bool triggered = await _matrix220Service.TriggerAsync();
                if (triggered && tx != null)
                {
                    Coordinator?.MarkTriggerSent(tx.TransactionId);
                }
                if (!triggered)
                {
                    _matrix220Service.BarcodeReceived -= onBarcode;
                    if (tx != null)
                    {
                        Coordinator?.CancelUnstartedTransaction(tx.TransactionId, "Gửi trigger 'T' thất bại");
                    }
                    return new BarcodeResultPayload { BarcodeType = 1, BarcodeText = "TRIGGER_FAILED", IsOk = false };
                }

                // Matrix220Service.ResponseTimeoutMs = 3000ms. Cho phép tối đa 3500ms để bắt sự kiện.
                var completedTask = await Task.WhenAny(tcs.Task, Task.Delay(3500));
                if (completedTask == tcs.Task)
                {
                    return await tcs.Task;
                }
                else
                {
                    _matrix220Service.BarcodeReceived -= onBarcode;
                    Coordinator?.ForceTimeoutActiveTransaction();
                    return new BarcodeResultPayload { BarcodeType = 1, BarcodeText = "TIMEOUT", IsOk = false };
                }
            }
            else
            {
                // Khi chưa kết nối đầu đọc thật: báo lỗi NG ngay, không tự động sinh chuỗi rác
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] [CẢNH BÁO] Đầu đọc Matrix 220 chưa kết nối! Trả về NG (M4556=1, D800=1).");
                });
                return new BarcodeResultPayload
                {
                    BarcodeType = 1,
                    BarcodeText = "CAMERA_DISCONNECTED",
                    IsOk = false
                };
            }
        }

        private void OnBarcodeHandshakeCompleted(object? sender, BarcodeResultPayload result)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                LastBarcodeData = result.BarcodeText;
                LastBarcodeTypeText = result.BarcodeType switch
                {
                    2 => "EAN-13",
                    3 => "Code 128",
                    4 => "QR Code",
                    _ => "NG / NO_READ"
                };
                BarcodeStateText = result.IsOk ? "THÀNH CÔNG (OK)" : "LỖI / KHÔNG ĐỌC ĐƯỢC (NG)";

                // Cập nhật thống kê phân loại 4 nhóm chuẩn sa bàn thực tế
                TotalProcessedCount++;
                if (result.IsOk)
                {
                    TotalOkCount++;
                    if (result.BarcodeType == 3)
                    {
                        CountCode128++;
                        SensorX15SortL1 = true;
                        _ = Task.Delay(2500).ContinueWith(_ => Application.Current?.Dispatcher.Invoke(() => SensorX15SortL1 = false));
                    }
                    else if (result.BarcodeType == 4)
                    {
                        CountQr++;
                        SensorX16PassOk = true;
                        _ = Task.Delay(2500).ContinueWith(_ => Application.Current?.Dispatcher.Invoke(() => SensorX16PassOk = false));
                    }
                    else
                    {
                        CountEan13++;
                        SensorX16PassOk = true;
                        _ = Task.Delay(2500).ContinueWith(_ => Application.Current?.Dispatcher.Invoke(() => SensorX16PassOk = false));
                    }
                }
                else
                {
                    TotalNgCount++;
                    CountNg++;
                    SensorX14SortNg = true;
                    _ = Task.Delay(2500).ContinueWith(_ => Application.Current?.Dispatcher.Invoke(() => SensorX14SortNg = false));
                }

                GoodReadRatePercent = TotalProcessedCount > 0
                    ? Math.Round((double)TotalOkCount / TotalProcessedCount * 100.0, 1)
                    : 100.0;
            });
        }

        public void ResetProductionStats()
        {
            TotalProcessedCount = 0;
            TotalOkCount = 0;
            TotalNgCount = 0;
            CountCode128 = 0;
            CountEan13 = 0;
            CountQr = 0;
            CountNg = 0;
            GoodReadRatePercent = 100.0;
            PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Đã đặt lại toàn bộ thống kê sản lượng ca làm việc.");
        }

        // ================================================================== //
        //  ASYNC COMMAND IMPLEMENTATIONS                                     //
        // ================================================================== //

        private async Task ConnectAsync()
        {
            PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Đang kết nối PLC {PlcIp}:{PlcPort}...");

            // Dọn trạng thái cũ / kết nối stale trước khi nối lại — không cần bấm Ngắt trước.
            _syncService.Disconnect();
            _controller.Disconnect();
            IsConnected = false;

            _syncService.IsBarcodeReaderOnline = _matrix220Service?.IsConnected ?? false;
            bool ok = await _syncService.ConnectAsync(PlcIp, PlcPort);
            if (ok)
            {
                IsConnected = true;
                ConnectionStatus = "Đã kết nối (Online)";
                PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] ✓ Kết nối SLMP thành công!");
                _ = _controller.StartAsync(); // Đồng bộ controller cũ nếu cần
                RefreshCommandStates();
            }
            else
            {
                IsConnected = false;
                ConnectionStatus = "Kết nối thất bại";
                PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] ✗ Kết nối PLC thất bại.");
                RefreshCommandStates();
            }
        }

        private Task DisconnectAsync()
        {
            _syncService.Disconnect();
            _controller.Disconnect();
            IsConnected = false;
            ConnectionStatus = "Đã ngắt kết nối";
            SystemStateText = "CHƯA KẾT NỐI";
            RefreshCommandStates();
            return Task.CompletedTask;
        }

        private async Task TriggerManualBarcodeScanAsync()
        {
            if (IsReplayLocked) return;
            if (Coordinator != null && (Coordinator.IsBenchmarkSessionActive || Coordinator.NeedsResync))
            {
                PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] [CHẶN] Camera đang chạy Benchmark hoặc đang chờ ConfirmResync.");
                return;
            }
            // Chỉ quét & ghi PLC khi đầu đọc đã kết nối (kết nối tại tab Matrix 220).
            if (_matrix220Service == null || !IsMatrix220Connected)
            {
                PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] [CẢNH BÁO] Đầu đọc Matrix 220 chưa kết nối — không gửi PLC. Hãy kết nối tại tab Matrix 220.");
                return;
            }

            if (_syncService.BarcodeState != BarcodeHandshakeState.Idle)
            {
                PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] [CẢNH BÁO] Đang bận giao dịch Barcode ({_syncService.BarcodeState}) — bỏ qua lệnh quét.");
                return;
            }

            PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Quét & gửi PLC: kích hoạt Matrix 220...");
            var res = await ExecuteBarcodeScanRequestAsync(MangTruyenThong.Models.Tracing.TransactionOrigin.ManualScada);
            if (res == null) return;

            if (string.Equals(res.BarcodeText, "TRIGGER_FAILED", StringComparison.OrdinalIgnoreCase))
            {
                PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] [LỖI] Gửi trigger thất bại — KHÔNG ghi kết quả NG xuống PLC.");
                return;
            }

            await _syncService.CompleteBarcodeScanAsync(res, fromD751: false);
        }

        private async Task SendSimulatedBarcodeAsync()
        {
            PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Gửi barcode mô phỏng: {SimulatedBarcodeText} (Type={SimulatedBarcodeType})...");
            await _syncService.CompleteBarcodeScanAsync(new BarcodeResultPayload
            {
                BarcodeType = SimulatedBarcodeType,
                BarcodeText = SimulatedBarcodeText,
                IsOk = (SimulatedBarcodeType > 1)
            }, fromD751: false);
        }

        private async Task ApplyVfdAcclAsync()
        {
            ushort tenthSec = (ushort)Math.Clamp(Math.Round(TargetVfdAccl * 10), 1, 6000);
            PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Cài đặt thời gian tăng tốc VFD: {TargetVfdAccl:F1}s (D822={tenthSec}), kích M4560=1...");
            await _syncService.SetVfdAcclAsync(tenthSec);
        }

        private async Task ApplyVfdDeAcclAsync()
        {
            ushort tenthSec = (ushort)Math.Clamp(Math.Round(TargetVfdDeAccl * 10), 1, 6000);
            PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Cài đặt thời gian giảm tốc VFD: {TargetVfdDeAccl:F1}s (D823={tenthSec}), kích M4561=1...");
            await _syncService.SetVfdDeAcclAsync(tenthSec);
        }

        private async Task ApplyVfdJogAcclAsync()
        {
            ushort tenthSec = (ushort)Math.Clamp(Math.Round(TargetVfdJogAccl * 10), 1, 6000);
            PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Cài đặt thời gian Jog Accel VFD: {TargetVfdJogAccl:F1}s (D825={tenthSec}), kích M4562=1...");
            await _syncService.SetVfdJogAcclAsync(tenthSec);
        }

        private async Task ApplyVfdJogDeAcclAsync()
        {
            ushort tenthSec = (ushort)Math.Clamp(Math.Round(TargetVfdJogDeAccl * 10), 1, 6000);
            PlcLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Cài đặt thời gian Jog Decel VFD: {TargetVfdJogDeAccl:F1}s (D826={tenthSec}), kích M4563=1...");
            await _syncService.SetVfdJogDeAcclAsync(tenthSec);
        }

        private async Task SwitchToVfdAsync()
        {
            bool success = await _controller.SwitchToVfdAsync(true);
            PlcLogs.Insert(0, success ? "[VFD] Đã chuyển M1000=1 (VFD)" : "[VFD] Chuyển M1000 thất bại");
        }

        private Task StartAsync()
        {
            _controller.Start();
            return Task.CompletedTask;
        }

        private void ClearLogs()
        {
            PlcLogs.Clear();
            PlcLogs.Add($"[{DateTime.Now:HH:mm:ss}] Đã xóa nhật ký.");
        }

        private void RefreshCommandStates()
        {
            // Báo cho các RelayCommands biết CanExecute đã thay đổi trạng thái
            (ConnectCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (DisconnectCommand as IRelayCommand)?.NotifyCanExecuteChanged();

            (StartSystemCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (StopSystemCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (ResetSystemCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (ReturnHomeCommand as IRelayCommand)?.NotifyCanExecuteChanged();

            (ApplyVfdFreqCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (ApplyVfdAcclCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (ApplyVfdDeAcclCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (ApplyVfdJogFreqCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (ApplyVfdJogAcclCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (ApplyVfdJogDeAcclCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (JogPlusPulseCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (JogMinusPulseCommand as IRelayCommand)?.NotifyCanExecuteChanged();

            (TriggerBarcodeScanCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (SendSimulatedBarcodeCommand as IRelayCommand)?.NotifyCanExecuteChanged();

            (RunConvFwdCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (RunConvBkCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (StopConvCommand as IRelayCommand)?.NotifyCanExecuteChanged();

            (PushSngCylCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (RetSngCylCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (PushSt1CylCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (RetSt1CylCommand as IRelayCommand)?.NotifyCanExecuteChanged();

            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            });

            OnPropertyChanged(nameof(ConnectCommand));
            OnPropertyChanged(nameof(DisconnectCommand));
            OnPropertyChanged(nameof(IsMatrix220Connected));
            OnPropertyChanged(nameof(Matrix220StatusText));
            OnPropertyChanged(nameof(Matrix220StatusBrush));

            OnPropertyChanged(nameof(StartSystemCommand));
            OnPropertyChanged(nameof(StopSystemCommand));
            OnPropertyChanged(nameof(ResetSystemCommand));
            OnPropertyChanged(nameof(ReturnHomeCommand));

            OnPropertyChanged(nameof(SendStartCommand));
            OnPropertyChanged(nameof(SendStopCommand));
            OnPropertyChanged(nameof(SendResetCommand));
            OnPropertyChanged(nameof(SendHomeCommand));
            OnPropertyChanged(nameof(SetVfdFreqCommand));
            OnPropertyChanged(nameof(SetVfdAcclCommand));
            OnPropertyChanged(nameof(SetVfdDeAcclCommand));
            OnPropertyChanged(nameof(SetVfdJogFreqCommand));
            OnPropertyChanged(nameof(SetVfdJogAcclCommand));
            OnPropertyChanged(nameof(SetVfdJogDeAcclCommand));
            OnPropertyChanged(nameof(StartVfdForwardCommand));
            OnPropertyChanged(nameof(StartVfdReverseCommand));
            OnPropertyChanged(nameof(StopVfdCommand));
            OnPropertyChanged(nameof(JogPlusCommand));
            OnPropertyChanged(nameof(JogMinusCommand));
            OnPropertyChanged(nameof(JogPlusPulseCommand));
            OnPropertyChanged(nameof(JogMinusPulseCommand));
            OnPropertyChanged(nameof(OpenRs422AnalyzerCommand));
            OnPropertyChanged(nameof(TriggerBarcodeCommand));
            OnPropertyChanged(nameof(PushNgCylCommand));
            OnPropertyChanged(nameof(RetNgCylCommand));

            OnPropertyChanged(nameof(ApplyVfdFreqCommand));
            OnPropertyChanged(nameof(ApplyVfdAcclCommand));
            OnPropertyChanged(nameof(ApplyVfdDeAcclCommand));
            OnPropertyChanged(nameof(ApplyVfdJogFreqCommand));
            OnPropertyChanged(nameof(ApplyVfdJogAcclCommand));
            OnPropertyChanged(nameof(ApplyVfdJogDeAcclCommand));
            OnPropertyChanged(nameof(TriggerBarcodeScanCommand));
            OnPropertyChanged(nameof(SendSimulatedBarcodeCommand));
        }

        private void OnM1000Changed(object? sender, bool state)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                VfdMode = state;
                M1000State = state ? "VFD (1)" : "OFF (0)";
            });
        }

        private void OnCanSwitchChanged(object? sender, EventArgs e) => RefreshCommandStates();
        private void OnConnectionChanged(object? sender, EventArgs e) => RefreshCommandStates();

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _syncService.SnapshotUpdated -= OnSnapshotUpdated;
            _syncService.ConnectionChanged -= OnSyncConnectionChanged;
            _syncService.HeartbeatPulsed -= OnHeartbeatPulsed;
            _syncService.LogMessage -= OnSyncLogMessage;
            _syncService.PlcFrameLogged -= OnPlcFrameLogged;
            _syncService.BarcodeScanRequested -= OnBarcodeScanRequestedAsync;
            _syncService.BarcodeHandshakeCompleted -= OnBarcodeHandshakeCompleted;
            _syncService.LinkNotification -= OnSyncLinkNotification;
            _syncService.Dispose();

            if (_matrix220Service != null)
            {
                _matrix220Service.ConnectionStatusChanged -= OnMatrixConnectionChanged;
                _matrix220Service.BarcodeReceived -= OnExternalBarcodeReceived;
            }

            _controller.OnM1000Changed -= OnM1000Changed;
            _controller.CanSwitchChanged -= OnCanSwitchChanged;
            _controller.ConnectionChanged -= OnConnectionChanged;
            _controller.Dispose();
        }
    }
}
