using System;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MangTruyenThong.Controllers;
using MangTruyenThong.Models;
using MangTruyenThong.Services;
using MangTruyenThong.Utils;
using System.IO.Ports;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MangTruyenThong.ViewModels
{
    /// <summary>
    /// ViewModel trung tâm điều phối 4 giao thức truyền thông công nghiệp:
    /// Ethernet, RS-232, RS-485, RS-422.
    /// Tích hợp module 'Hybrid Serial Receiver' tự động nhận diện định dạng (Text Log Hex vs Raw Binary)
    /// và xuất BitStream phục vụ vẽ xung vuông Oscilloscope trên ScottPlot.
    /// </summary>
    public partial class MainViewModel : ObservableObject
    {
        public ICommunicationManagerService CommService { get; }
        public IProtocolParserService ParserService { get; }
        public ITimingDiagramService TimingService { get; }
        public IEthernetParserService EthernetParser { get; }
        public IModbusRtuParserService ModbusRtuParser { get; }
        public ISerialSnifferService SerialSniffer { get; }
        public IRmtDecoderService RmtDecoder { get; }
        public IRs422DemuxService Rs422Demux { get; }
        public IPulseDecoderService PulseDecoder { get; }
        public IRs485RmtService Rs485Rmt { get; }
        public Rs485WorkspaceViewModel Rs485WorkspaceVM { get; }
        public Rs422WorkspaceViewModel Rs422WorkspaceVM { get; }
        public EthernetWorkspaceViewModel EthernetWorkspaceVM { get; }
        public EthernetSnifferViewModel EthernetSnifferVM { get; }
        public GatewayConfigViewModel GatewayConfigVM { get; } = new();
        public SystemDashboardViewModel SystemDashboardVM { get; }
        public PlcSlmpViewModel PlcSlmpVM { get; }
        public TransactionTraceViewModel TransactionTraceVM { get; } = new();
        private static int _globalFrameCounter = 0;


        #region Hybrid Serial Receiver Fields & Objects
        private readonly Dictionary<NetworkProtocolType, SerialPort> _serialPorts = new();
        private readonly object _serialPortsLock = new();
        private readonly IRs422DemuxService _rs485Demux = new Rs422DemuxService();
        private readonly System.Timers.Timer _rxSilenceTimer = new(20) { AutoReset = false };
        private readonly List<byte> _rxBuffer = new();
        private readonly object _rxLock = new();
        private static readonly Regex HexRegex = new(@"(?:[0-9A-Fa-f]{2}[\s\-]+)+[0-9A-Fa-f]{2}", RegexOptions.Compiled);
        private byte[]? _lastHmiBytes;
        private byte[]? _lastPlcBytes;
        private long _totalRs422FrameCount = 0;
        private long _errorRs422FrameCount = 0;
        private long _totalRs485FrameCount = 0;
        private long _errorRs485FrameCount = 0;
        private const long MAX_FRAME_ROLLING_LIMIT = 1000000;

        /// <summary>Số khung tối đa giữ trong RAM cho một kênh trong phiên hiện tại (đủ xuất CSV).</summary>
        public const int MaxSessionFrames = 5000;

        // Batch UI update queue (reference pattern: pendingGridQueue)
        private readonly ConcurrentQueue<Rs485RmtFrame> _pendingRs485Frames = new();
        private byte[]? _lastModbusTxBytes; // For Filter Data Change (Tx)
        private byte[]? _lastModbusRxBytes; // For Filter Data Change (Rx)

        // ===== Cô lập phiên thu (Song song đa giao thức) =====
        private const string SessionRs485All = "RS485:ALL";
        private const string SessionRs485Vfd = "RS485:VFD";
        private const string SessionRs422 = "RS422";
        private const string SessionEthernet = "ETH";

        // ===== Map cổng COM ↔ board ESP32 (dựa trên deviceId trong khung 0xFF) =====
        /// <summary>Thời gian không nhận heartbeat thì coi board đã mất kết nối (3 × chu kỳ 1 s).</summary>
        private static readonly TimeSpan EspHeartbeatTimeout = TimeSpan.FromSeconds(3);

        private readonly Dictionary<NetworkProtocolType, SnifferConnection> _snifferConnections = new();
        private readonly Dictionary<NetworkProtocolType, int> _requestedEspBauds = new();
        private readonly Dictionary<NetworkProtocolType, int?> _warnedEspBauds = new();
        private readonly Dictionary<NetworkProtocolType, bool> _espFirmwareMismatches = new();
        private DispatcherTimer? _espWatchdogTimer;

        /// <summary>Chuỗi trạng thái ESP32 hiển thị trên status bar.</summary>
        [ObservableProperty]
        private string _espSnifferText = "ESP: chưa kết nối";

        /// <summary>True khi board của cổng đang mở còn gửi heartbeat.</summary>
        [ObservableProperty]
        private bool _espSnifferOnline;

        /// <summary>True khi firmware/board không khớp với tab đang mở (cắm nhầm cổng / nạp nhầm fw).</summary>
        [ObservableProperty]
        private bool _espSnifferMismatch;

        /// <summary>Tooltip nhiều dòng cho indicator ESP trên status bar (chi tiết board, bus, mất gói).</summary>
        [ObservableProperty]
        private string _espSnifferTooltip = "Chưa mở cổng COM nào cho ESP32 sniffer.";

        private volatile string? _activeSessionKey;
        private bool _suppressNavigation;

        /// <summary>
        /// Key phiên thu đang hoạt động: RS485:ALL / RS485:VFD / RS422 / ETH.
        /// null = không thu gì. Frame chỉ được xử lý khi khớp key này.
        /// </summary>
        public string? ActiveSessionKey => _activeSessionKey;

        private void SetActiveSession(string key) => _activeSessionKey = key;

        private void ClearActiveSession()
        {
            _activeSessionKey = null;
            while (_pendingRs485Frames.TryDequeue(out _)) { }
        }

        /// <summary>Kiểm tra một giao thức bất kỳ có đang kết nối/thu dữ liệu song song không.</summary>
        public bool IsProtocolConnected(NetworkProtocolType protocol)
        {
            if (protocol == NetworkProtocolType.Ethernet)
            {
                return CommService.IsConnected(protocol);
            }

            lock (_serialPortsLock)
            {
                return _serialPorts.TryGetValue(protocol, out var sp) && sp.IsOpen;
            }
        }

        private SerialPort? TryGetSerialPort(NetworkProtocolType protocol)
        {
            lock (_serialPortsLock)
            {
                return _serialPorts.TryGetValue(protocol, out var sp) && sp.IsOpen ? sp : null;
            }
        }

        private IRs422DemuxService GetDemuxForProtocol(NetworkProtocolType protocol)
            => protocol == NetworkProtocolType.RS485 ? _rs485Demux : Rs422Demux;

        /// <summary>True nếu protocol đang mở kết nối thu dữ liệu.</summary>
        private bool IsActiveSession(NetworkProtocolType protocol) => IsProtocolConnected(protocol);

        /// <summary>Slave ID đang được phép thu (0 = toàn bus).</summary>
        private int ActiveRs485SlaveFilter => _activeSessionKey switch
        {
            SessionRs485Vfd => 2,
            _ => 0
        };

        /// <summary>
        /// Chặn frame ngay tại tầng nhận: sai protocol hoặc cắm nhầm firmware ESP32 → vứt bỏ,
        /// không đếm, không log, không đưa vào waveform/DataGrid.
        /// </summary>
        private bool IsFrameAccepted(NetworkProtocolType protocol, byte[]? rawBytes)
        {
            if (!IsProtocolConnected(protocol)) return false;

            if (_espFirmwareMismatches.TryGetValue(protocol, out bool mismatch) && mismatch &&
                protocol is NetworkProtocolType.RS485 or NetworkProtocolType.RS422)
            {
                return false;
            }

            return true;
        }

        #endregion

        /// <summary>
        /// Sự kiện kích hoạt khi khung tin được chọn thay đổi để tái tạo giản đồ thời gian (Timing Diagram)
        /// </summary>
        public event Action<NetworkFrameItem>? SelectedFrameChangedForPlot;

        /// <summary>
        /// Sự kiện kích hoạt khi nhận được gói xung vật lý RawPulsePacket (RS-422 song công) để cập nhật ScottPlot
        /// </summary>
        public event Action<RawPulsePacket>? PulsePacketReceivedForPlot;

        /// <summary>
        /// Sự kiện phát khung tin cho các Device ViewModel (TK4S, VFD) để filter theo SlaveId
        /// </summary>
        // (đã bỏ: các tab thiết bị dùng lịch sử riêng trong Rs485WorkspaceViewModel)

        #region Observable Properties - Cấu hình 5 giao thức

        [ObservableProperty]
        private string _appTitle = "SCADA Explorer — Phần Mềm Giám Sát Mạng Truyền Thông Đa Giao Thức (VNU-UET)";

        [ObservableProperty]
        private EthernetConfigModel _ethernetConfig = new();

        [ObservableProperty]
        private Rs232ConfigModel _rs232Config = new();

        [ObservableProperty]
        private Rs485ConfigModel _rs485Config = new();

        [ObservableProperty]
        private Rs422ConfigModel _rs422Config = new();

        [ObservableProperty]
        private int _selectedBaudrate = 57600;

        private bool _suppressRs422BaudSend;

        partial void OnSelectedBaudrateChanged(int value)
        {
            if (Rs422Config != null)
            {
                Rs422Config.BaudRate = value;
            }

            if (_suppressRs422BaudSend) return;

            PulseDecoder?.SetPreferredBaudrate(value);

            var rs422Port = TryGetSerialPort(NetworkProtocolType.RS422);
            bool sent = Rs422Demux.SetHardwareBaudrate(value, rs422Port);
            if (sent)
            {
                _requestedEspBauds[NetworkProtocolType.RS422] = value;
                AddLog($"[RS-422 FEEDBACK] Đã gửi lệnh SET:{value} qua {rs422Port?.PortName} cấu hình lại RMT ESP32.");
            }
            else
            {
                AddLog($"[RS-422 FEEDBACK] Đã chọn Baudrate {value} bps (Chưa mở cổng COM RS-422).");
            }
        }

        /// <summary>
        /// Kích hoạt mỗi khi SelectedProtocol thay đổi: cập nhật trạng thái nút Connect và banner ESP32
        /// cho đúng tab đang xem mà không làm gián đoạn các giao thức khác đang chạy song song.
        /// </summary>
        partial void OnSelectedProtocolChanged(NetworkProtocolType value)
        {
            UpdateConnectionButtonState();
            UpdateEspStatusBanner(value);
        }

        partial void OnIsFilterErrorOnlyChanged(bool value)
        {
            Rs485Rmt.IsFilterErrorOnly = value;
        }

        partial void OnIsFilterDataChangeChanged(bool value)
        {
            _lastModbusTxBytes = null;
            _lastModbusRxBytes = null;
            _lastHmiBytes = null;
            _lastPlcBytes = null;
            Rs485Rmt.IsFilterDataChange = value;
        }

        public ScottPlot.Plot? Plot { get; set; }
        public Action? RequestPlotRefresh { get; set; }
        private const int MAX_RS422_HISTORY = 100;

        #endregion

        #region Observable Properties - Cây System Explorer & Điều hướng

        [ObservableProperty]
        private ObservableCollection<NavigationNode> _treeNodes = new();

        [ObservableProperty]
        private NavigationNode? _selectedTreeNode;

        [ObservableProperty]
        private object? _currentWorkspace;

        /// <summary>
        /// Ngữ cảnh dữ liệu cho thanh công cụ toàn cục (WorkspaceToolbar) đặt tại MainWindow.
        /// - Workspace RS-485 / RS-422: dùng chính workspace đó.
        /// - View thiết bị con (Delta VFD): dùng Rs485WorkspaceVM để vẫn Kết nối / Ngắt COM được.
        /// - Các workspace khác (Ethernet, Matrix 220, Dashboard...): không hiển thị toolbar.
        /// </summary>
        public object? ToolbarContext => CurrentWorkspace switch
        {
            Rs485WorkspaceViewModel rs485 => rs485,
            Rs422WorkspaceViewModel rs422 => rs422,
            _ => null
        };

        /// <summary>
        /// True khi workspace hiện tại cần thanh công cụ COM dùng chung (RS-485 / RS-422).
        /// </summary>
        public bool IsToolbarVisible => ToolbarContext != null;

        partial void OnCurrentWorkspaceChanged(object? value)
        {
            OnPropertyChanged(nameof(ToolbarContext));
            OnPropertyChanged(nameof(IsToolbarVisible));
        }

        [ObservableProperty]
        private ObservableCollection<NavigationNodeItem> _explorerNodes = new();

        [ObservableProperty]
        private NavigationNodeItem? _selectedExplorerNode;

        [ObservableProperty]
        private NetworkProtocolType _selectedProtocol = NetworkProtocolType.RS485;

        [ObservableProperty]
        private string _contextualHelpTitle = "Giao thức RS-485 (Bán Song Công & Modbus RTU)";

        [ObservableProperty]
        private string _contextualHelpContent = "Chuẩn vi sai 2 dây Half-duplex Modbus RTU phân cách bởi khoảng lặng t3.5 và mã kiểm tra CRC-16.";

        #endregion

        #region Observable Properties - Khung tin & Giám sát Wireshark-Style

        [ObservableProperty]
        private ObservableCollection<NetworkFrameItem> _frames = new();

        [ObservableProperty]
        private ObservableCollection<NetworkFrameItem> _masterFrames = new();

        [ObservableProperty]
        private ObservableCollection<NetworkFrameItem> _slaveFrames = new();

        /// <summary>
        /// Alias tương thích chuẩn tên MasterDataList và SlaveDataList
        /// </summary>
        public ObservableCollection<NetworkFrameItem> MasterDataList => MasterFrames;
        public ObservableCollection<NetworkFrameItem> SlaveDataList => SlaveFrames;

        [ObservableProperty]
        private NetworkFrameItem? _selectedFrame;

        [ObservableProperty]
        private bool _filterCurrentProtocolOnly = false;

        [ObservableProperty]
        private string _searchFilterText = string.Empty;

        [ObservableProperty]
        private int _totalRxCount = 0;

        [ObservableProperty]
        private int _totalTxCount = 0;

        [ObservableProperty]
        private int _totalErrorCount = 0;

        [ObservableProperty]
        private ObservableCollection<string> _availableComPorts = new();

        [ObservableProperty]
        private ObservableCollection<string> _systemLogs = new();

        [ObservableProperty]
        private string _connectionButtonText = "Kết nối COM";

        [ObservableProperty]
        private bool _isCurrentProtocolConnected = false;

        /// <summary>
        /// Giao thức đang kết nối SerialPort (null = chưa kết nối). Dùng để disable nút Connect tab khác.
        /// </summary>
        [ObservableProperty]
        private NetworkProtocolType? _connectedProtocol = null;

        /// <summary>
        /// Cho phép kết nối RS-485 độc lập, chạy song song với RS-422 và Ethernet.
        /// </summary>
        public bool CanConnectRs485 => true;

        /// <summary>
        /// Cho phép kết nối RS-422 độc lập, chạy song song với RS-485 và Ethernet.
        /// </summary>
        public bool CanConnectRs422 => true;

        [ObservableProperty]
        private bool _isAutoScroll = true;

        [ObservableProperty]
        private bool _isFilterDataChange = false;

        [ObservableProperty]
        private bool _isFilterErrorOnly = false;

        [ObservableProperty]
        private string _rs422DetectedParity = "None (8N1)";

        [ObservableProperty]
        private string _rs485ErrorRateText = "0.00%";

        [ObservableProperty]
        private string _rs422ErrorRateText = "0.00%";

        #endregion

        public MainViewModel(
            ICommunicationManagerService commService,
            IProtocolParserService parserService,
            ITimingDiagramService timingService,
            IEthernetParserService? ethernetParser = null,
            IModbusRtuParserService? modbusRtuParser = null,
            ISerialSnifferService? serialSniffer = null,
            IRmtDecoderService? rmtDecoder = null,
            IRs422DemuxService? rs422Demux = null,
            IPulseDecoderService? pulseDecoder = null,
            IRs485RmtService? rs485Rmt = null)
        {
            CommService = commService;
            ParserService = parserService;
            TimingService = timingService;
            EthernetParser = ethernetParser ?? new ModbusTcpParserService();
            ModbusRtuParser = modbusRtuParser ?? new ModbusRtuParserService();
            RmtDecoder = rmtDecoder ?? new RmtDecoderService();
            SerialSniffer = serialSniffer ?? new SerialSnifferService(RmtDecoder);
            Rs422Demux = rs422Demux ?? new Rs422DemuxService();
            PulseDecoder = pulseDecoder ?? new PulseDecoderService(Rs422Demux, ModbusRtuParser);
            PulseDecoder.SetPreferredBaudrate(_selectedBaudrate);
            Rs485Rmt = rs485Rmt ?? new Rs485RmtService(ModbusRtuParser);
            Rs485WorkspaceVM = new Rs485WorkspaceViewModel(this, TimingService, Rs485Rmt);
            Rs422WorkspaceVM = new Rs422WorkspaceViewModel(this, TimingService);
            var matrix220 = new Matrix220Service();
            EthernetWorkspaceVM = new EthernetWorkspaceViewModel(this, TimingService, matrix220);
            EthernetSnifferVM = new EthernetSnifferViewModel();
            GatewayConfigVM.SnifferVm = EthernetSnifferVM;
            SystemDashboardVM = new SystemDashboardViewModel(this);
            PlcSlmpVM = new PlcSlmpViewModel(new ModbusVfdController("192.168.3.250", 5007), matrix220Service: matrix220);
            PlcSlmpVM.AttachMainViewModel(this);
            PlcSlmpVM.NavigateToWorkspaceRequested = key => NavigateToKey(key);
            PlcSlmpVM.AppNotificationRequested = (severity, title, message) => PushNotification(severity, title, message);
            TransactionTraceVM.AttachLiveSources(PlcSlmpVM, matrix220, Rs485Rmt, PulseDecoder, EthernetSnifferVM);
            EthernetWorkspaceVM.Coordinator = TransactionTraceVM.Coordinator;
            PlcSlmpVM.Coordinator = TransactionTraceVM.Coordinator;
            TransactionTraceVM.CanEnterReplayCheck = () =>
                !PlcSlmpVM.IsConnected &&
                !EthernetWorkspaceVM.IsConnected &&
                !EthernetWorkspaceVM.IsBenchmarking &&
                !EthernetSnifferVM.IsCapturing;
            TransactionTraceVM.SetReplayLockedCallback = locked =>
            {
                PlcSlmpVM.IsReplayLocked = locked;
                EthernetWorkspaceVM.IsReplayLocked = locked;
                EthernetSnifferVM.IsReplayLocked = locked;
                GatewayConfigVM.IsReplayLocked = locked;
            };
            TransactionTraceVM.GetGatewayIpFunc = () => GatewayConfigVM.EthIp;
            TransactionTraceVM.GetGatewayCacheTelemetryFunc = () => GatewayConfigVM.DiagnosticsVm.GetLiveCacheTelemetry();

            // Endpoint Barcode hiển thị ở Trạm điều khiển lấy từ cấu hình duy nhất tại tab Matrix 220.
            PlcSlmpVM.RefreshBarcodeEndpoint($"{EthernetWorkspaceVM.SelectedIp}:{EthernetWorkspaceVM.ControlPort}");
            EthernetWorkspaceVM.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(EthernetWorkspaceViewModel.SelectedIp) ||
                    e.PropertyName == nameof(EthernetWorkspaceViewModel.ControlPort))
                {
                    PlcSlmpVM.RefreshBarcodeEndpoint($"{EthernetWorkspaceVM.SelectedIp}:{EthernetWorkspaceVM.ControlPort}");
                }
            };

            // Đăng ký sự kiện từ Rs485Rmt (Auto-Baudrate & Half-Duplex RMT)
            Rs485Rmt.FrameDecoded += OnRs485RmtFrameDecoded;
            Rs485Rmt.AutoBaudrateChanged += OnRs485RmtAutoBaudrateChanged;
            Rs485Rmt.SystemLogEmitted += log => AddLog(log);

            // Đăng ký sự kiện từ Rs422Demux & PulseDecoder (ESP #2 — RS-422 Full-Duplex)
            Rs422Demux.OnPacketReceived += OnRs422PacketReceived;
            PulseDecoder.FrameDecoded += OnPulseDecoded;
            PulseDecoder.AutoBaudrateChanged += OnPulseDecoderAutoBaudrateChanged;
            Rs422Demux.EspStatusReceived += (_, info) => OnEspStatusReceived(NetworkProtocolType.RS422, info);
            Rs422Demux.OverflowAlertReceived += (_, ch) => OnEspOverflowAlert(NetworkProtocolType.RS422, ch);
            Rs422Demux.SystemLogEmitted += log => AddLog(log);

            // Đăng ký sự kiện từ _rs485Demux (ESP #1 — RS-485 Half-Duplex kênh 0x02)
            _rs485Demux.Rs485FrameReceived += OnRs485PulseFrameReceived;
            _rs485Demux.EspStatusReceived += (_, info) => OnEspStatusReceived(NetworkProtocolType.RS485, info);
            _rs485Demux.OverflowAlertReceived += (_, ch) => OnEspOverflowAlert(NetworkProtocolType.RS485, ch);
            _rs485Demux.SystemLogEmitted += log => AddLog(log);

            // Đăng ký sự kiện từ Communication Service
            CommService.FrameCaptured += OnFrameCaptured;
            CommService.SystemLogEmitted += OnSystemLogEmitted;
            CommService.ConnectionStatusChanged += OnConnectionStatusChanged;

            // Khởi tạo danh sách cổng COM
            RefreshComPorts();

            // Khởi tạo Timer nhận diện khoảng lặng 20ms của Hybrid Serial Receiver
            _rxSilenceTimer.Elapsed += OnRxSilenceTimerElapsed;

            // Xây dựng cây 4 Node giao thức cũ
            BuildExplorerTree();

            // Dựng sẵn khung cấu trúc liên kết mạng tĩnh ban đầu (Topology)
            InitializeTopology();

            // Batch UI update loop (reference pattern: CompositionTarget.Rendering)
            CompositionTarget.Rendering += OnRenderingBatchUpdate;

            AddLog("Khởi động Trạm giám sát & bóc tách khung tin mạng công nghiệp (UET).");
            AddLog("Hệ thống sẵn sàng: Ethernet (PLC FX5U / Modbus TCP / ESP32 W5500), RS-232, RS-485, RS-422.");
            AddLog("[Hệ thống] Đã tích hợp Bộ giải mã xung ngoại vi RMT (ESP32 921600 baud).");
            AddLog("[Hệ thống] Đã tích hợp Bộ tách kênh song công RS-422 & Giải mã xung khóa pha (Phase-Locked).");
        }

        // ================================================================== //
        //  THÔNG BÁO NỔI TOÀN APP (BANNER GÓC PHẢI)                          //
        // ================================================================== //

        /// <summary>Danh sách banner đang hiển thị (mới nhất ở đầu).</summary>
        public ObservableCollection<AppNotification> AppNotifications { get; } = new();

        private const int MaxAppNotifications = 4;

        /// <summary>
        /// Đẩy một thông báo nổi lên App. An toàn với mọi luồng (tự marshal về UI thread).
        /// </summary>
        /// <param name="severity">Info / Success / Warning / Error.</param>
        /// <param name="autoDismissMs">Thời gian tự ẩn (ms); 0 = giữ cho tới khi người dùng đóng.</param>
        public void PushNotification(string severity, string title, string message, int autoDismissMs = 9000)
        {
            void Add()
            {
                var notification = new AppNotification
                {
                    Severity = string.IsNullOrWhiteSpace(severity) ? "Info" : severity,
                    Title = title ?? string.Empty,
                    Message = message ?? string.Empty
                };

                AppNotifications.Insert(0, notification);
                while (AppNotifications.Count > MaxAppNotifications)
                {
                    AppNotifications.RemoveAt(AppNotifications.Count - 1);
                }

                if (autoDismissMs > 0)
                {
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(autoDismissMs) };
                    timer.Tick += (_, _) =>
                    {
                        timer.Stop();
                        AppNotifications.Remove(notification);
                    };
                    timer.Start();
                }
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) Add();
            else dispatcher.BeginInvoke(Add);
        }

        [RelayCommand]
        private void DismissNotification(AppNotification? notification)
        {
            if (notification != null) AppNotifications.Remove(notification);
        }

        public MainViewModel() : this(
            new CommunicationManagerService(new ProtocolParserService()),
            new ProtocolParserService(),
            new TimingDiagramService(),
            new ModbusTcpParserService(),
            new ModbusRtuParserService(),
            new SerialSnifferService(),
            new RmtDecoderService(),
            new Rs422DemuxService(),
            null,
            null)
        {
        }

        partial void OnSelectedFrameChanged(NetworkFrameItem? value)
        {
            if (value != null)
            {
                SelectedFrameChangedForPlot?.Invoke(value);
            }
        }


        #region Explorer & Navigation Logic

        /// <summary>
        /// Khởi tạo sơ đồ đấu nối phần cứng cố định của sa bàn (Hardware Topology Tree):
        /// - Nút Gốc (Root): Name = "Máy tính PC (Analyzer Gateway)", Icon = "💻" → SystemDashboardVM
        ///   - Nhánh 1: Cổng Sniffer ESP32: Name = "Mạch Sniffer ESP32 (COM/UART)", Icon = "🔌" → GROUP
        ///     - Kênh RS-485: Name = "Kênh RS-485 (Bán song công)", Icon = "🌐" → GROUP
        ///       - Thiết bị: Name = "Biến tần Delta VFD (Slave 2)", Icon = "⚡" → Rs485WorkspaceVM (lọc Slave 2)
        ///     - Kênh RS-422: Name = "Kênh RS-422 (Toàn song công)", Icon = "🌐" → GROUP
        ///   - Nhánh 2: Mạng Ethernet: Name = "Kênh Ethernet (TCP/IP)", Icon = "🌍" → GROUP
        ///     - Thiết bị: Name = "PLC FX5U (SLMP 5007)", Icon = "🎛️" → PlcSlmpVM
        ///     - Thiết bị: Name = "Matrix 220 Barcode", Icon = "📷" → DatamanWorkspaceVM
        /// </summary>
        /// <summary>
        /// Khởi tạo sơ đồ điều hướng mới: Trọng tâm là Vận hành SCADA PLC & Ngoại vi,
        /// tích hợp module Phân tích & Bóc tách khung tin sâu bên trong.
        /// </summary>
        public void InitializeTopology()
        {
            TreeNodes.Clear();

            // =========================================================
            // NHÓM 1: VẬN HÀNH & ĐIỀU KHIỂN HỆ THỐNG (SCADA MASTER)
            // =========================================================
            var operationGroup = new NavigationNode("ĐIỀU KHIỂN & VẬN HÀNH SA BÀN", null, "")
            {
                Title = "ĐIỀU KHIỂN & VẬN HÀNH SA BÀN",
                NodeKey = "Group_Operation",
                Description = "Trạm điều khiển trung tâm (Master SCADA): Tương tác trực tiếp với PLC FX5U và Đầu đọc mã vạch Matrix 220.",
                StatusText = "SCADA / Master",
                IsExpanded = true,
                WorkspaceViewModel = null // GROUP
            };

            // PLC FX5U (SLMP 5007) — ĐẶT LÀM MÀN HÌNH CHÍNH
            var plcNode = new NavigationNode("Trạm Điều Khiển PLC FX5U", PlcSlmpVM, "")
            {
                Title = "Trạm Điều Khiển PLC FX5U",
                NodeKey = "PLC_FX5U",
                ProtocolType = NetworkProtocolType.Ethernet,
                Description = "SCADA trung tâm: Bật/tắt hệ thống (Start/Stop/Reset/Home), điều khiển xy lanh, cài đặt biến tần Delta VFD.",
                StatusText = "SLMP 3E (Port 5007)",
                IsExpanded = true,
                WorkspaceViewModel = PlcSlmpVM
            };

            var gatewayNode = new NavigationNode("ESP32 Gateway (TCP ↔ RTU)", GatewayConfigVM, "")
            {
                Title = "ESP32 Gateway (TCP ↔ RTU)",
                NodeKey = "Gateway",
                ProtocolType = NetworkProtocolType.Ethernet,
                Description = "Cấu hình bộ chuyển đổi giao thức ESP32 Gateway (Modbus TCP :502 ↔ RS-485 RTU) qua cổng UART0.",
                StatusText = "TCP :502 ↔ RS-485",
                WorkspaceViewModel = GatewayConfigVM
            };

            var traceNode = new NavigationNode("Truy Vết Giao Dịch & Độ Trễ", TransactionTraceVM, "")
            {
                Title = "Truy Vết Giao Dịch & Độ Trễ",
                NodeKey = "TRACE",
                ProtocolType = NetworkProtocolType.Ethernet,
                Description = "Hợp nhất giao dịch ScanTransaction (A->F, B->I), bản tin bối cảnh, ngữ nghĩa 4 chiều, phân rã độ trễ và phát lại phiên thu (Offline Replay).",
                StatusText = "E1–E4 Trace & Replay",
                WorkspaceViewModel = TransactionTraceVM
            };

            operationGroup.Children.Add(plcNode);
            operationGroup.Children.Add(gatewayNode);
            operationGroup.Children.Add(traceNode);

            // =========================================================
            // NHÓM 2: CHẨN ĐOÁN & BÓC TÁCH MẠNG (PROTOCOL ANALYZER)
            // =========================================================
            var analyzerGroup = new NavigationNode("CHẨN ĐOÁN & BÓC TÁCH KHUNG TIN", null, "")
            {
                Title = "CHẨN ĐOÁN & BÓC TÁCH KHUNG TIN",
                NodeKey = "Group_Analyzer",
                Description = "Công cụ phân tích chuyên sâu: Bóc tách cấu trúc khung tin từng byte, kiểm tra CRC và hiển thị dạng sóng xung thực tế (Logic Analyzer).",
                StatusText = "Deep Diagnostics",
                IsExpanded = true,
                WorkspaceViewModel = null // GROUP
            };

            // Kênh RS-485 Modbus RTU
            var rs485Node = new NavigationNode("Kênh RS-485 (Modbus RTU)", Rs485WorkspaceVM, "")
            {
                Title = "Kênh RS-485 (Modbus RTU)",
                NodeKey = "RS485",
                ProtocolType = NetworkProtocolType.RS485,
                Description = "Bóc tách gói tin Modbus RTU của biến tần Delta VFD, vẽ đồ thị dạng sóng xung thời gian thực từ mạch ESP32.",
                StatusText = "Bán song công (2-wire)",
                IsExpanded = true,
                WorkspaceViewModel = Rs485WorkspaceVM
            };

            var deltaNode = new NavigationNode("Biến tần Delta VFD (Slave 2)", Rs485WorkspaceVM, "")
            {
                Title = "Biến tần Delta VFD (Slave 2)",
                NodeKey = "Delta",
                ProtocolType = NetworkProtocolType.RS485,
                Description = "Lọc và bóc tách khung tin Modbus RTU Slave ID 2 (Biến tần điều khiển động cơ băng tải).",
                StatusText = "Slave ID 2",
                WorkspaceViewModel = Rs485WorkspaceVM
            };

            rs485Node.Children.Add(deltaNode);

            // Kênh RS-422 Toàn song công
            var rs422Node = new NavigationNode("Kênh RS-422 (Toàn song công)", Rs422WorkspaceVM, "")
            {
                Title = "Kênh RS-422 (Toàn song công)",
                NodeKey = "RS422",
                ProtocolType = NetworkProtocolType.RS422,
                Description = "Đường truyền 4 dây Full-duplex: 2 DataGrid độc lập cho Kênh 0 (Master Tx) & Kênh 1 (Slave Rx) kèm đồ thị Multi-Axis 2 kênh.",
                StatusText = "Full-duplex (4-wire)",
                IsExpanded = true,
                WorkspaceViewModel = Rs422WorkspaceVM
            };

            // Kênh Ethernet
            var ethernetNode = new NavigationNode("Kênh Ethernet (Matrix 220 & TCP/IP)", EthernetWorkspaceVM, "")
            {
                Title = "Kênh Ethernet (Matrix 220 & TCP/IP)",
                NodeKey = "Ethernet",
                ProtocolType = NetworkProtocolType.Ethernet,
                Description = "Bóc tách gói tin truyền thông Ethernet TCP/IP (Port 51236 / 1000), đo đạc độ trễ truyền nhận, thị giác máy và phân tích dòng chảy gói tin Wireshark.",
                StatusText = "TCP Port 51236 / 1000",
                WorkspaceViewModel = EthernetWorkspaceVM
            };

            analyzerGroup.Children.Add(rs485Node);
            analyzerGroup.Children.Add(rs422Node);
            analyzerGroup.Children.Add(ethernetNode);

            // =========================================================
            // NHÓM 3: TỔNG QUAN HỆ THỐNG
            // =========================================================
            var dashboardNode = new NavigationNode("Sơ Đồ Mạng & Thống Kê Sa Bàn", SystemDashboardVM, "")
            {
                Title = "Sơ Đồ Mạng & Thống Kê Sa Bàn",
                NodeKey = "Root",
                Description = "Sơ đồ liên kết mạng tĩnh (Topology) và bảng thống kê truyền thông toàn hệ thống.",
                StatusText = "Overview",
                WorkspaceViewModel = SystemDashboardVM
            };

            TreeNodes.Add(operationGroup);
            TreeNodes.Add(analyzerGroup);
            TreeNodes.Add(dashboardNode);

            // CÀI ĐẶT MẶC ĐỊNH: MỞ APP LÊN LÀ VÀO NGAY TRẠM ĐIỀU KHIỂN PLC FX5U!
            SelectTreeNode(plcNode);
        }

        /// <summary>
        /// Điều hướng nhanh tới node có NodeKey tương ứng (ví dụ: "RS485", "Matrix220").
        /// </summary>
        public void NavigateToKey(string key)
        {
            if (key == "EthernetSniffer")
            {
                GatewayConfigVM.ActiveSubTabIndex = 1;
                key = "Gateway";
            }
            else if (key == "Matrix220" || key == "Dataman")
            {
                key = "Ethernet";
            }
            var node = FindNodeByKey(TreeNodes, key);
            if (node != null)
            {
                SelectTreeNode(node);
            }
        }

        [RelayCommand]
        public void Navigate(string? key)
        {
            if (!string.IsNullOrEmpty(key))
            {
                NavigateToKey(key);
            }
        }

        private NavigationNode? FindNodeByKey(IEnumerable<NavigationNode> nodes, string key)
        {
            foreach (var node in nodes)
            {
                if (node.NodeKey == key) return node;
                var found = FindNodeByKey(node.Children, key);
                if (found != null) return found;
            }
            return null;
        }

        public void InitializeTree()
        {
            InitializeTopology();
        }

        public void BuildProjectTree()
        {
            InitializeTopology();
        }

        /// <summary>
        /// ICommand SelectNodeCommand nhận tham số là một NavigationNode.
        /// </summary>
        [RelayCommand]
        public Task SelectNodeAsync(NavigationNode? node) => SelectTreeNodeAsync(node);

        /// <summary>Wrapper đồng bộ (dùng lúc khởi tạo) — không chặn UI.</summary>
        public void SelectTreeNode(NavigationNode? node) => _ = SelectTreeNodeAsync(node);

        /// <summary>
        /// Định tuyến View (View Routing) có cô lập phiên thu:
        /// - Nếu tab hiện tại đang mở COM/socket mà user chuyển sang tab khác
        ///   → hỏi Yes/No; Yes = ngắt giao thức thật sự rồi mới chuyển.
        /// - GROUP node (không có WorkspaceViewModel) → chỉ expand/collapse.
        /// - RS-485: đổi phạm vi thiết bị (Delta VFD / toàn bus) và lịch sử tương ứng.
        /// </summary>
        public Task SelectTreeNodeAsync(NavigationNode? node)
        {
            if (node == null || _suppressNavigation) return Task.CompletedTask;

            // GROUP node: chỉ expand/collapse; KHÔNG đổi workspace, KHÔNG đổi protocol.
            if (node.WorkspaceViewModel == null)
            {
                SelectedTreeNode = node;
                node.IsExpanded = !node.IsExpanded;
                return Task.CompletedTask;
            }

            // Cho phép chuyển tab tự do trong khi tất cả giao thức & thiết bị (PLC FX5U, RS-485, RS-422, Ethernet)
            // vẫn chạy song song ở nền, không ngắt kết nối hay hỏi xác nhận khi chuyển màn hình.
            SelectedTreeNode = node;
            CurrentWorkspace = node.WorkspaceViewModel;

            if (node.ProtocolType != default)
            {
                SelectedProtocol = node.ProtocolType;
            }

            // RS-485: đổi phạm vi/lịch sử tab (KHÔNG mở COM, KHÔNG ghi M1000).
            if (node.WorkspaceViewModel is Rs485WorkspaceViewModel)
            {
                Rs485WorkspaceVM.SetActiveDevice(node.NodeKey);
            }

            UpdateConnectionButtonState();
            UpdateEspStatusBanner(SelectedProtocol);
            return Task.CompletedTask;
        }

        /// <summary>True nếu node đích cùng phạm vi thu với tab hiện tại (không cần hỏi).</summary>
        private bool IsSameCaptureTarget(NavigationNode node)
        {
            if (ReferenceEquals(node, SelectedTreeNode)) return true;

            // RS-485: cùng một VM nhưng khác phạm vi thiết bị (Delta VFD / toàn bus).
            if (CurrentWorkspace is Rs485WorkspaceViewModel &&
                node.WorkspaceViewModel is Rs485WorkspaceViewModel)
            {
                int targetSlave = node.NodeKey switch
                {
                    "Delta" => 2,
                    _ => 0
                };
                return Rs485WorkspaceVM.ActiveDeviceSlaveId == targetSlave;
            }

            return ReferenceEquals(node.WorkspaceViewModel, CurrentWorkspace);
        }

        /// <summary>Trả selection trên TreeView về node cũ khi user bấm "No".</summary>
        private void RevertSelection(NavigationNode? previous, NavigationNode attempted)
        {
            _suppressNavigation = true;
            try
            {
                attempted.IsSelected = false;
                if (previous != null && !ReferenceEquals(previous, attempted))
                {
                    previous.IsSelected = true;
                }
            }
            finally
            {
                _suppressNavigation = false;
            }
        }

        private void BuildExplorerTree()
        {
            ExplorerNodes.Clear();
            ExplorerNodes.Add(new NavigationNodeItem
            {
                Title = "Ethernet (TCP/IP & Modbus TCP)",
                ProtocolType = NetworkProtocolType.Ethernet,
                Description = "Giao thức Ethernet công nghiệp kết nối PLC FX5U (SLMP 3E) & Modbus TCP / ESP32",
                StatusText = "Sẵn Sàng"
            });

            ExplorerNodes.Add(new NavigationNodeItem
            {
                Title = "RS-232 (Điểm - Điểm Serial)",
                ProtocolType = NetworkProtocolType.RS232,
                Description = "Chuẩn nối tiếp UART ±12V truyền nhận điểm - điểm",
                StatusText = "Sẵn Sàng"
            });

            ExplorerNodes.Add(new NavigationNodeItem
            {
                Title = "RS-485 (Bán Song Công Modbus RTU)",
                ProtocolType = NetworkProtocolType.RS485,
                Description = "Đường truyền vi sai 2 dây A/B Multi-drop tới 32 trạm",
                StatusText = "Sẵn Sàng"
            });

            ExplorerNodes.Add(new NavigationNodeItem
            {
                Title = "RS-422 (Toàn Song Công 4 Dây Vi Sai)",
                ProtocolType = NetworkProtocolType.RS422,
                Description = "Chuẩn vi sai 4 dây (Tx+/-, Rx+/-) chống nhiễu tốc độ cao",
                StatusText = "Sẵn Sàng"
            });
        }

        [RelayCommand]
        public void SelectProtocol(NetworkProtocolType protocol)
        {
            SelectedProtocol = protocol;
            var node = ExplorerNodes.FirstOrDefault(n => n.ProtocolType == protocol);
            if (node != null)
            {
                SelectedExplorerNode = node;
            }

            UpdateContextualHelp(protocol);
            UpdateConnectionButtonState();
            UpdateEspStatusBanner(protocol);
        }

        partial void OnSelectedExplorerNodeChanged(NavigationNodeItem? value)
        {
            if (value != null && value.ProtocolType != SelectedProtocol)
            {
                SelectProtocol(value.ProtocolType);
            }
        }

        private void UpdateContextualHelp(NetworkProtocolType protocol)
        {
            switch (protocol)
            {
                case NetworkProtocolType.Ethernet:
                    ContextualHelpTitle = "Giao thức Ethernet (TCP/IP & Modbus TCP)";
                    ContextualHelpContent = "Ethernet công nghiệp (IEEE 802.3) kết nối PC với PLC Mitsubishi FX5U (giao thức SLMP 3E Binary cổng 5007) và Modbus TCP / ESP32 (cổng 502). Tầng liên kết Ethernet đảm bảo tính toàn vẹn dữ liệu bằng FCS/CRC-32 phần cứng.";
                    break;
                case NetworkProtocolType.RS232:
                    ContextualHelpTitle = "Chuẩn truyền thông RS-232 (EIA/TIA-232)";
                    ContextualHelpContent = "Chuẩn giao tiếp nối tiếp không đồng bộ điểm - điểm. Sử dụng điện áp lưỡng cực: Logic 0 (+3V đến +15V), Logic 1 (-3V đến -15V). Khoảng cách tối đa 15m ở 19200 bps. Thường dùng kết nối máy đo, cân điện tử, cảm biến và nạp cấu hình.";
                    break;
                case NetworkProtocolType.RS485:
                    ContextualHelpTitle = "Chuẩn truyền thông RS-485 & Modbus RTU";
                    ContextualHelpContent = "Chuẩn vi sai 2 dây (Data+ / Data-) bán song công (Half-duplex). Trở kháng phối hợp đầu cuối 120Ω. Hỗ trợ mạng Multi-drop tối đa 32 trạm, cự ly lên tới 1200m. Khung tin Modbus RTU phân cách bởi khoảng lặng t3.5 và mã kiểm tra CRC-16 (0xA001).";
                    break;
                case NetworkProtocolType.RS422:
                    ContextualHelpTitle = "Chuẩn truyền thông RS-422 (EIA-422)";
                    ContextualHelpContent = "Chuẩn vi sai 4 dây toàn song công (Full-duplex) gồm 2 cặp dây vi sai riêng biệt: Phát (Tx+, Tx-) và Nhận (Rx+, Rx-). Khả năng truyền nhận đồng thời hai chiều, tốc độ lên đến 10 Mbps, chống nhiễu chế độ chung cao trong nhà máy công nghiệp.";
                    break;
            }
        }

        private void UpdateConnectionButtonState()
        {
            bool connected = IsProtocolConnected(SelectedProtocol);
            IsCurrentProtocolConnected = connected;
            ConnectedProtocol = connected ? SelectedProtocol : null;

            OnPropertyChanged(nameof(CanConnectRs485));
            OnPropertyChanged(nameof(CanConnectRs422));
            Rs485WorkspaceVM?.NotifyCaptureStateChanged();
            Rs422WorkspaceVM?.NotifyCaptureStateChanged();
            PlcSlmpVM?.NotifySerialLinkStatesChanged();

            if (SelectedProtocol == NetworkProtocolType.Ethernet)
            {
                ConnectionButtonText = connected ? "Ngắt kết nối" : "Kết nối Ethernet";
            }
            else
            {
                ConnectionButtonText = connected ? "Ngắt kết nối" : "Kết nối COM";
            }
        }

        #endregion

        #region Hardware Commands

        [RelayCommand]
        public async Task ToggleConnectionAsync()
        {
            // Tự động đồng bộ SelectedProtocol theo Workspace hiện tại
            if (CurrentWorkspace is Rs422WorkspaceViewModel)
            {
                SelectedProtocol = NetworkProtocolType.RS422;
            }
            else if (CurrentWorkspace is Rs485WorkspaceViewModel)
            {
                SelectedProtocol = NetworkProtocolType.RS485;
            }
            else if (CurrentWorkspace is EthernetWorkspaceViewModel)
            {
                SelectedProtocol = NetworkProtocolType.Ethernet;
            }

            bool currentlyConnected = IsProtocolConnected(SelectedProtocol);
            object config = GetCurrentConfigObject();

            if (!currentlyConnected)
            {
                // RS-485: thử kích M2014 = 1 qua SLMP nếu có thể, nhưng KHÔNG chặn mở cổng COM sniffer
                // nếu Trạm PLC FX5U đang giữ sẵn cổng SLMP 5007 hoặc PLC đang chạy độc lập.
                if (SelectedProtocol == NetworkProtocolType.RS485)
                {
                    bool ready = await Rs485WorkspaceVM.PrepareSessionAsync();
                    if (!ready)
                    {
                        AddLog("[RS-485] Không ghi được M2014 qua kênh SLMP phụ (Trạm PLC FX5U có thể đang giữ cổng 5007) — vẫn tiếp tục mở cổng COM để nghe bus RS-485.");
                    }
                }

                if (SelectedProtocol == NetworkProtocolType.Ethernet)
                {
                    bool success = await CommService.ConnectAsync(SelectedProtocol, config);
                    if (success)
                    {
                        SetActiveSession(SessionEthernet);
                        AddLog($"Bắt đầu giám sát giao thức {SelectedProtocol}.");
                    }
                }
                else
                {
                    // RS-232, RS-485, RS-422: mỗi giao thức mở cổng COM độc lập để chạy song song
                    bool opened = StartHybridSerialReceiver(SelectedProtocol);
                    if (opened)
                    {
                        var openedPort = TryGetSerialPort(SelectedProtocol);
                        AddLog($"Bắt đầu giám sát phần cứng qua cổng {openedPort?.PortName} cho {SelectedProtocol} (song song).");
                    }
                }
            }
            else
            {
                if (SelectedProtocol == NetworkProtocolType.RS485)
                {
                    // Ghi M2014 = 0 + đóng COM RS-485.
                    await StopRs485SessionAsync();
                }
                else if (SelectedProtocol == NetworkProtocolType.Ethernet)
                {
                    await CommService.DisconnectAsync(SelectedProtocol);
                }
                else
                {
                    StopHybridSerialReceiver(SelectedProtocol);
                }
                AddLog($"Đã dừng giám sát giao thức {SelectedProtocol}.");
            }

            UpdateConnectionButtonState();
            UpdateNodeStatus(SelectedProtocol, IsProtocolConnected(SelectedProtocol));
        }

        /// <summary>
        /// Ngắt phiên RS-485 thật sự: ghi M2014 = 0 (PLC dừng poll), đóng COM RS-485, xoá queue chờ.
        /// Không ảnh hưởng tới RS-422 hoặc Ethernet đang chạy song song.
        /// </summary>
        public async Task StopRs485SessionAsync()
        {
            await Rs485WorkspaceVM.StopPlcCommunicationAsync();

            StopHybridSerialReceiver(NetworkProtocolType.RS485);
            while (_pendingRs485Frames.TryDequeue(out _)) { }

            UpdateConnectionButtonState();
            UpdateNodeStatus(NetworkProtocolType.RS485, false);
        }

        /// <summary>Ngắt phiên RS-422 / RS-232 (dùng cho ICaptureSession).</summary>
        public void StopSerialSession(NetworkProtocolType protocol)
        {
            if (protocol == NetworkProtocolType.RS485)
            {
                _ = StopRs485SessionAsync();
                return;
            }

            StopHybridSerialReceiver(protocol);
            UpdateConnectionButtonState();
            UpdateNodeStatus(protocol, false);
        }

        /// <summary>Ngắt phiên Ethernet (dùng cho ICaptureSession của EthernetWorkspaceViewModel).</summary>
        public async Task StopEthernetSessionAsync()
        {
            await CommService.DisconnectAsync(NetworkProtocolType.Ethernet);
            ClearActiveSession();
            UpdateConnectionButtonState();
            UpdateNodeStatus(NetworkProtocolType.Ethernet, false);
        }

        [RelayCommand]
        public async Task ReadHardwareConfigAsync()
        {
            AddLog($"Gửi lệnh đọc cấu hình phần cứng cho giao thức {SelectedProtocol}...");
            bool ok = await CommService.ReadHardwareConfigAsync(SelectedProtocol);
            if (ok)
            {
                MessageBox.Show($"Đã đọc và đồng bộ thành công tham số cấu hình phần cứng của giao thức {SelectedProtocol}!",
                    "Đọc Cấu Hình Thành Công", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        [RelayCommand]
        public async Task WriteHardwareConfigAsync()
        {
            object config = GetCurrentConfigObject();
            AddLog($"Nạp thông số cấu hình xuống phần cứng cho giao thức {SelectedProtocol}...");
            bool ok = await CommService.WriteHardwareConfigAsync(SelectedProtocol, config);
            if (ok)
            {
                MessageBox.Show($"Đã nạp và lưu thành công thông số cấu hình xuống thiết bị ({SelectedProtocol})!",
                    "Ghi Cấu Hình Thành Công", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        [RelayCommand]
        public void ClearFrames()
        {
            Action action = () =>
            {
                Frames.Clear();
                MasterFrames.Clear();
                SlaveFrames.Clear();
                TotalRxCount = 0;
                TotalTxCount = 0;
                TotalErrorCount = 0;
                SelectedFrame = null;
                _lastHmiBytes = null;
                _lastPlcBytes = null;
                _lastModbusTxBytes = null;
                _lastModbusRxBytes = null;
                System.Threading.Interlocked.Exchange(ref _totalRs422FrameCount, 0);
                System.Threading.Interlocked.Exchange(ref _errorRs422FrameCount, 0);
                System.Threading.Interlocked.Exchange(ref _totalRs485FrameCount, 0);
                System.Threading.Interlocked.Exchange(ref _errorRs485FrameCount, 0);
                Rs422ErrorRateText = "0.00%";
                Rs485ErrorRateText = "0.00%";

                // Xóa bộ nhớ ghép lệnh đọc/phản hồi của bộ giải mã sâu
                ModbusDeepAnalyzer.Shared.ResetRequestCache();

                // Xoá lịch sử + bộ đệm sóng của cả 3 tab RS-485
                Rs485WorkspaceVM.ClearAllHistories();
            };

            if (Application.Current?.Dispatcher != null)
            {
                Application.Current.Dispatcher.Invoke(action);
            }
            else
            {
                action();
            }

            AddLog("Đã xóa sạch danh sách khung tin đã bắt.");
        }

        [RelayCommand]
        public void ClearLogs()
        {
            Action action = () =>
            {
                SystemLogs.Clear();
            };

            if (Application.Current?.Dispatcher != null)
            {
                Application.Current.Dispatcher.Invoke(action);
            }
            else
            {
                action();
            }
        }

        [RelayCommand]
        public void ExportCsv()
        {
            var targetProtocol = SelectedProtocol;

            // 1. Xuất dữ liệu theo ngữ cảnh — khớp đúng bảng đang thấy:
            //    RS-422 dùng MasterFrames + SlaveFrames riêng; RS-485 dùng lịch sử riêng của tab đang mở (ActiveFrameHistory).
            var protocolFrames = targetProtocol switch
            {
                NetworkProtocolType.RS422 => MasterFrames.Concat(SlaveFrames).OrderBy(f => f.SequenceNumber).Cast<NetworkFrameItem>().ToList(),
                NetworkProtocolType.RS485 => Rs485WorkspaceVM.ActiveFrameHistory.Cast<NetworkFrameItem>().OrderBy(f => f.SequenceNumber).ToList(),
                _ => Frames.Where(f => f.Protocol == targetProtocol).ToList()
            };

            if (protocolFrames.Count == 0)
            {
                MessageBox.Show($"Không có khung tin nào thuộc giao thức {targetProtocol} để xuất file!",
                    "Thông Báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string protocolShortName = targetProtocol switch
            {
                NetworkProtocolType.Ethernet => "Ethernet",
                NetworkProtocolType.RS232 => "RS232",
                NetworkProtocolType.RS485 => "RS485",
                NetworkProtocolType.RS422 => "RS422",
                _ => targetProtocol.ToString()
            };

            // Quy tắc đặt tên file: Log_[TenGiaoThuc]_[yyyyMMdd_HHmmss].csv
            string defaultFileName = $"Log_{protocolShortName}_{DateTime.Now:yyyyMMdd_HHmmss}.csv";

            var dialog = new SaveFileDialog
            {
                Title = $"Xuất dữ liệu khung tin giao thức {targetProtocol} sang CSV",
                Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*",
                FileName = defaultFileName
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    // Sử dụng StreamWriter để ghi file tuần tự với mã hóa UTF-8
                    using var writer = new StreamWriter(dialog.FileName, false, Encoding.UTF8);

                    // 2. Bổ sung Metadata Header (khối chú thích bắt đầu bằng #)
                    writer.WriteLine($"# SYSTEM LOG - PROTOCOL: {GetProtocolDisplayName(targetProtocol)}");
                    writer.WriteLine($"# {GetProtocolConfigHeader(targetProtocol)}");

                    int rxCount = protocolFrames.Count(f => f.Direction == "Rx");
                    int txCount = protocolFrames.Count(f => f.Direction == "Tx");
                    int errorCount = protocolFrames.Count(f => !f.IsValid);
                    writer.WriteLine($"# Thống kê: Tổng Rx: {rxCount} | Tổng Tx: {txCount} | Lỗi: {errorCount}");
                    writer.WriteLine("# --------------------------------------------------");

                    // 3. Tối ưu cột dữ liệu hiển thị (Đã loại bỏ cột Protocol)
                    writer.WriteLine("Seq,Timestamp,Direction,SourceDestination,Length,RawHex,Summary,Status");

                    foreach (var f in protocolFrames)
                    {
                        string safeSummary = f.ParsedSummary.Replace("\"", "\"\"");
                        string safeSourceDest = f.SourceDestination.Replace("\"", "\"\"");
                        string line = $"{f.SequenceNumber},{f.TimeString},{f.Direction},\"{safeSourceDest}\",{f.Length},\"{f.RawHexString}\",\"{safeSummary}\",{f.StatusText}";
                        writer.WriteLine(line);
                    }

                    AddLog($"[XUẤT FILE] Đã lưu {protocolFrames.Count} khung tin ({targetProtocol}) vào: {dialog.FileName}");
                    MessageBox.Show($"Đã xuất thành công {protocolFrames.Count} khung tin giao thức {targetProtocol}!\nĐường dẫn: {dialog.FileName}",
                        "Xuất File CSV Hoàn Tất", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Lỗi trong quá trình xuất file CSV: {ex.Message}", "Lỗi Xuất File", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private string GetProtocolDisplayName(NetworkProtocolType protocol) => protocol switch
        {
            NetworkProtocolType.Ethernet => "Ethernet (Modbus TCP)",
            NetworkProtocolType.RS232 => "RS-232",
            NetworkProtocolType.RS485 => "RS-485 (Modbus RTU)",
            NetworkProtocolType.RS422 => "RS-422",
            _ => protocol.ToString()
        };

        private string GetProtocolConfigHeader(NetworkProtocolType protocol) => protocol switch
        {
            NetworkProtocolType.Ethernet =>
                $"IP Đích: {EthernetConfig.TargetIp}:{EthernetConfig.TargetPort} | IP Cục Bộ: {EthernetConfig.LocalIp} | Subnet: {EthernetConfig.SubnetMask} | Mode: {EthernetConfig.SocketMode} | MAC: {EthernetConfig.MacAddress}",

            NetworkProtocolType.RS232 =>
                $"Cổng COM: {Rs232Config.PortName} | Baudrate: {Rs232Config.BaudRate} | Khung ký tự: {Rs232Config.DataBits}-N-{Rs232Config.StopBits} | Flow: {Rs232Config.FlowControl}",

            NetworkProtocolType.RS485 =>
                $"Cổng COM: {Rs485Config.PortName} | Baudrate: {Rs485Config.BaudRate} | Slave ID: {Rs485Config.SlaveAddress} | Điều khiển DE/RE: {Rs485Config.DeReDirection} | Khoảng lặng t3.5: {Rs485Config.T35DurationMs:F2} ms",

            NetworkProtocolType.RS422 =>
                $"Cổng COM: {Rs422Config.PortName} | Baudrate: {Rs422Config.BaudRate} | Chế độ: {Rs422Config.WiringMode} | Trở kháng đầu cuối: {(Rs422Config.TerminationResistor ? "120 Ohm Active" : "Disabled")}",

            _ => "Cấu hình chuẩn"
        };

        [RelayCommand]
        public void RefreshComPorts()
        {
            var ports = CommService.GetAvailableComPorts();
            AvailableComPorts.Clear();
            foreach (var p in ports)
            {
                AvailableComPorts.Add(p);
            }

            if (AvailableComPorts.Count > 0)
            {
                // Ưu tiên chọn cổng COM của phần cứng USB thực tế (ví dụ: COM5 - CP210x UART bridge)
                string preferredPort = AvailableComPorts.Contains("COM5")
                    ? "COM5"
                    : (AvailableComPorts.FirstOrDefault(p => !p.Equals("COM3", StringComparison.OrdinalIgnoreCase) && !p.Equals("COM4", StringComparison.OrdinalIgnoreCase))
                       ?? AvailableComPorts[AvailableComPorts.Count - 1]);

                if (string.IsNullOrEmpty(Rs232Config.PortName) || !AvailableComPorts.Contains(Rs232Config.PortName))
                    Rs232Config.PortName = AvailableComPorts[0];

                bool need485 = string.IsNullOrEmpty(Rs485Config.PortName) || !AvailableComPorts.Contains(Rs485Config.PortName) || Rs485Config.PortName == "COM2";
                bool need422 = string.IsNullOrEmpty(Rs422Config.PortName) || !AvailableComPorts.Contains(Rs422Config.PortName) || Rs422Config.PortName == "COM3";

                if (need485)
                    Rs485Config.PortName = preferredPort;

                if (need422)
                {
                    // P1: không gán trùng cổng đã chọn cho RS-485 — 2 board sniffer riêng cần 2 COM khác nhau.
                    string? port422 = AvailableComPorts.FirstOrDefault(p => !string.Equals(p, Rs485Config.PortName, StringComparison.OrdinalIgnoreCase));
                    Rs422Config.PortName = port422 ?? Rs422Config.PortName;
                }
            }

            OnPropertyChanged(nameof(AvailableComPorts));
            AddLog($"[CỔNG COM] Đã quét {AvailableComPorts.Count} cổng COM: [{string.Join(", ", AvailableComPorts)}]. Cổng chọn: RS-422={Rs422Config.PortName}, RS-485={Rs485Config.PortName}.");
        }

        [RelayCommand]
        public async Task SendTestFrameAsync()
        {
            byte[] testBytes;
            string desc;

            switch (SelectedProtocol)
            {
                case NetworkProtocolType.Ethernet:
                    testBytes = new byte[] { 0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x01, 0x03, 0x00, 0x00, 0x00, 0x0A };
                    desc = "Modbus TCP Read Holding Registers";
                    break;
                case NetworkProtocolType.RS485:
                    testBytes = new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x02, 0xC4, 0x0B };
                    desc = "Modbus RTU Master Query";
                    break;
                case NetworkProtocolType.RS422:
                    testBytes = Encoding.ASCII.GetBytes("SPEED=1500RPM;VOLT=380V\r\n");
                    desc = "RS-422 Sensor Telemetry";
                    break;
                default:
                    testBytes = Encoding.ASCII.GetBytes("AT+INFO?\r\n");
                    desc = "RS-232 ASCII Command";
                    break;
            }

            await CommService.SendFrameAsync(SelectedProtocol, testBytes, desc);
        }

        // Add this helper method inside the MainViewModel class to send SET:{baud}\n to the ESP32 through the active SerialPort.
        public void SendHardwareSetBaud(int baudrate)
        {
            try
            {
                var targetProtocol = SelectedProtocol is NetworkProtocolType.RS485 or NetworkProtocolType.RS422
                    ? SelectedProtocol
                    : NetworkProtocolType.RS422;
                if (targetProtocol == NetworkProtocolType.RS422)
                {
                    PulseDecoder.SetPreferredBaudrate(baudrate);
                }
                var port = TryGetSerialPort(targetProtocol);
                var demux = GetDemuxForProtocol(targetProtocol);
                bool sent = demux.SetHardwareBaudrate(baudrate, port);
                if (sent)
                {
                    _requestedEspBauds[targetProtocol] = baudrate;
                    AddLog($"[AUTO-HANDSHAKE] Sent SET:{baudrate}\\n to ESP32 {targetProtocol} ({port?.PortName}).");
                }
                else
                {
                    AddLog($"[AUTO-HANDSHAKE] Could not send SET:{baudrate} ({targetProtocol} serial port not open).");
                }
            }
            catch (Exception ex)
            {
                AddLog($"[AUTO-HANDSHAKE ERROR] {ex.Message}");
            }
        }

        /// <summary>
        /// Gửi lệnh "MODE:{422|485}\n" xuống đúng cổng SerialPort của giao thức tương ứng.
        /// </summary>
        private void SendProtocolModeCommand(NetworkProtocolType protocol)
        {
            if (protocol == NetworkProtocolType.RS422)
            {
                var port = TryGetSerialPort(NetworkProtocolType.RS422);
                bool sent = Rs422Demux.SetHardwareMode("422", port);
                if (sent) AddLog($"[MODE] Đã gửi lệnh MODE:422 xuống ESP32 ({port?.PortName}).");
            }
            else if (protocol == NetworkProtocolType.RS485)
            {
                var port = TryGetSerialPort(NetworkProtocolType.RS485);
                bool sent = _rs485Demux.SetHardwareMode("485", port);
                if (sent) AddLog($"[MODE] Đã gửi lệnh MODE:485 xuống ESP32 ({port?.PortName}).");
            }
        }

        #region Event Handlers & Helpers

        private object GetCurrentConfigObject() => SelectedProtocol switch
        {
            NetworkProtocolType.Ethernet => EthernetConfig,
            NetworkProtocolType.RS232 => Rs232Config,
            NetworkProtocolType.RS485 => Rs485Config,
            NetworkProtocolType.RS422 => Rs422Config,
            _ => EthernetConfig
        };

        // --- modified OnFrameCaptured: avoid double-counting RS-422 and RS-485; refresh error-rate texts only ---
        private void OnFrameCaptured(object? sender, NetworkFrameItem frame)
        {
            // Cô lập phiên: chỉ nhận frame của protocol/slave thuộc tab đang mở.
            if (!IsFrameAccepted(frame.Protocol, frame.RawBytes)) return;

            Application.Current?.Dispatcher.Invoke(() =>
            {
                Frames.Add(frame);
                // Keep only latest 100 rows
                if (Frames.Count > MaxSessionFrames)
                {
                    Frames.RemoveAt(0);
                }

                // Avoid incrementing canonical counts for RS-422 and RS-485 here.
                if (frame.Protocol != NetworkProtocolType.RS422 && frame.Protocol != NetworkProtocolType.RS485)
                {
                    if (frame.Direction == "Rx")
                        TotalRxCount++;
                    else
                        TotalTxCount++;

                    if (!frame.IsValid)
                        TotalErrorCount++;
                }

                // RS-422: refresh displayed error rate from canonical counters (updated in OnPulseDecoded)
                if (frame.Protocol == NetworkProtocolType.RS422)
                {
                    long total = System.Threading.Interlocked.Read(ref _totalRs422FrameCount);
                    long errors = System.Threading.Interlocked.Read(ref _errorRs422FrameCount);
                    double errorRate = (total > 0) ? ((double)errors * 100.0 / total) : 0.0;
                    Rs422ErrorRateText = $"{errorRate:F2}%";
                }

                // RS-485: refresh displayed error rate from canonical counters (updated in OnRs485RmtFrameDecoded)
                if (frame.Protocol == NetworkProtocolType.RS485)
                {
                    long total = System.Threading.Interlocked.Read(ref _totalRs485FrameCount);
                    long errors = System.Threading.Interlocked.Read(ref _errorRs485FrameCount);
                    double errorRate = (total > 0) ? ((double)errors * 100.0 / total) : 0.0;
                    Rs485ErrorRateText = $"{errorRate:F2}%";
                }

                // Forward RS-485 frames to workspace VM (do not modify rolling counters here).
                if (frame.Protocol == NetworkProtocolType.RS485)
                {
                    Rs485WorkspaceVM.OnLiveFrameReceived(frame, frame.RmtDurations, frame.RmtLevels, Rs485Config.BaudRate);
                }

                // Do not auto-select the frame here
            });
        }

        private void OnSystemLogEmitted(object? sender, string log)
        {
            AddLog(log);
        }

        private void OnConnectionStatusChanged(object? sender, (NetworkProtocolType Protocol, bool IsConnected) args)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                UpdateNodeStatus(args.Protocol, args.IsConnected);
                if (args.Protocol == SelectedProtocol)
                {
                    UpdateConnectionButtonState();
                }
            });
        }

        private void UpdateNodeStatus(NetworkProtocolType protocol, bool isConnected)
        {
            foreach (var node in ExplorerNodes.Where(n => n.ProtocolType == protocol))
            {
                node.IsConnected = isConnected;
                node.StatusText = isConnected ? "Đang Giám Sát" : "Sẵn Sàng";
            }

            foreach (var root in TreeNodes)
            {
                UpdateTreeNodeStatusRecursive(root, protocol, isConnected);
            }
        }

        private static void UpdateTreeNodeStatusRecursive(NavigationNode node, NetworkProtocolType protocol, bool isConnected)
        {
            if (node.WorkspaceViewModel != null && node.ProtocolType == protocol)
            {
                node.StatusText = isConnected ? "Đang Giám Sát" : "Sẵn Sàng";
            }

            foreach (var child in node.Children)
            {
                UpdateTreeNodeStatusRecursive(child, protocol, isConnected);
            }
        }

        public void AddLog(string msg)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                if (SystemLogs.Count >= 300)
                {
                    SystemLogs.RemoveAt(0);
                }
                string text = msg.StartsWith("[") ? msg : $"[{DateTime.Now:HH:mm:ss}] {msg}";
                SystemLogs.Add(text);
            });
        }

        #endregion

        #region Waveform Rendering Helpers

        /// <summary>
        /// Hàm vẽ dạng sóng vuông (Step/Square Wave) trực tiếp từ List levels và List durations đo được từ ngoại vi RMT của ESP32
        /// </summary>
        public void RenderRmtWaveform(ScottPlot.Plot plot, List<int> levels, List<int> durations, string? title = null)
        {
            TimingService.RenderRmtWaveform(plot, levels, durations, title);
        }

        public void RenderRmtWaveform(ScottPlot.WPF.WpfPlot plot, List<int> levels, List<int> durations, string? title = null)
        {
            TimingService.RenderRmtWaveform(plot, levels, durations, title);
        }

        #endregion

        #region RS-485 Half-Duplex RMT & Auto-Baudrate Integration

        /// <summary>
        /// Xử lý khung tin Modbus RTU đã giải mã từ Rs485RmtService (RMT Half-Duplex Auto-Baudrate).
        /// Áp dụng Filter Error Only / Filter Data Change TRƯỚC khi enqueue (reference pattern).
        /// Batch cập nhật UI qua CompositionTarget.Rendering để tránh flood UI thread.
        /// </summary>
        private void OnRs485RmtFrameDecoded(object? sender, Rs485RmtFrame frame)
        {
            if (frame == null) return;

            // Cô lập phiên: vứt frame sai thiết bị ngay từ tầng giải mã (không đếm, không log).
            if (!IsFrameAccepted(NetworkProtocolType.RS485, frame.RawBytes)) return;

            // 1. Filter Error Only: chỉ hiện khi CRC fail
            if (IsFilterErrorOnly && frame.IsCrcValid) return;

            // 2. Filter Data Change: chỉ hiện khi dữ liệu thay đổi so với frame trước cùng hướng
            if (IsFilterDataChange && frame.IsCrcValid)
            {
                if (frame.IsMasterRequest)
                {
                    if (BytesEqual(frame.RawBytes, _lastModbusTxBytes)) return;
                    _lastModbusTxBytes = frame.RawBytes;
                }
                else
                {
                    if (BytesEqual(frame.RawBytes, _lastModbusRxBytes)) return;
                    _lastModbusRxBytes = frame.RawBytes;
                }
            }

            // Update rolling counters (canonical single-writer for RS-485)
            long totalCount = System.Threading.Interlocked.Increment(ref _totalRs485FrameCount);
            long errorCount = frame.IsCrcValid ? System.Threading.Interlocked.Read(ref _errorRs485FrameCount) : System.Threading.Interlocked.Increment(ref _errorRs485FrameCount);

            if (totalCount >= MAX_FRAME_ROLLING_LIMIT)
            {
                System.Threading.Interlocked.Exchange(ref _totalRs485FrameCount, totalCount / 2);
                System.Threading.Interlocked.Exchange(ref _errorRs485FrameCount, errorCount / 2);
            }

            double total = (double)System.Threading.Interlocked.Read(ref _totalRs485FrameCount);
            double errors = (double)System.Threading.Interlocked.Read(ref _errorRs485FrameCount);
            double errorRate = (total > 0) ? (errors * 100.0 / total) : 0.0;
            Rs485ErrorRateText = $"{errorRate:F2}%";

            // Enqueue for batch UI processing (reference pattern)
            _pendingRs485Frames.Enqueue(frame);
        }

        /// <summary>
        /// Xử lý khi Rs485RmtService phát hiện tốc độ mạng thay đổi và ổn định sau 3 khung liên tiếp
        /// </summary>
        private void OnRs485RmtAutoBaudrateChanged(object? sender, int newBaud)
        {
            _requestedEspBauds[NetworkProtocolType.RS485] = newBaud;
            Application.Current?.Dispatcher.Invoke(() =>
            {
                Rs485Config.BaudRate = newBaud;
                AddLog($"[AUTO-BAUDRATE] Đã tự động cập nhật Baudrate RS-485 sang {newBaud} bps.");
            });
        }

        /// <summary>
        /// Đồng bộ ComboBox Baudrate và _requestedEspBauds trên UI RS-422 khi PulseDecoderService tự phát hiện baudrate ổn định (3 khung).
        /// </summary>
        private void OnPulseDecoderAutoBaudrateChanged(object? sender, int newBaud)
        {
            _requestedEspBauds[NetworkProtocolType.RS422] = newBaud;
            Application.Current?.Dispatcher.Invoke(() =>
            {
                _suppressRs422BaudSend = true;
                try
                {
                    SelectedBaudrate = newBaud;
                    if (Rs422Config != null) Rs422Config.BaudRate = newBaud;
                }
                finally
                {
                    _suppressRs422BaudSend = false;
                }
                AddLog($"[AUTO-BAUDRATE] Đã tự động đồng bộ Baudrate RS-422 sang {newBaud} bps.");
            });
        }

        /// <summary>
        /// Batch UI update loop (reference pattern: CompositionTarget.Rendering).
        /// Xử lý tối đa 10 frame/lần để không block UI thread.
        /// </summary>
        private void OnRenderingBatchUpdate(object? sender, EventArgs e)
        {
            if (!IsProtocolConnected(NetworkProtocolType.RS485)) return;

            int batch = 0;
            while (_pendingRs485Frames.TryDequeue(out Rs485RmtFrame? frame) && batch < 10)
            {
                if (frame == null || !IsFrameAccepted(NetworkProtocolType.RS485, frame.RawBytes)) continue;

                int seq = System.Threading.Interlocked.Increment(ref _globalFrameCounter);
                var frameItem = frame.ToNetworkFrameItem(seq);

                Frames.Add(frameItem);
                if (Frames.Count > MaxSessionFrames) Frames.RemoveAt(0);

                if (frame.IsMasterRequest) TotalTxCount++; else TotalRxCount++;
                if (!frame.IsCrcValid) TotalErrorCount++;

                Rs485WorkspaceVM.OnLiveFrameReceived(frameItem, frame.Durations, frame.Levels, frame.BaudRate);

                RequestPlotRefresh?.Invoke();
                Rs485WorkspaceVM.RequestPlotRefresh?.Invoke();

                AddLog($"[RS-485 RMT AUTO-BAUD] Bóc tách: {frame.RawHexString} | {frame.FrameType} | {frame.ParsedSummary} | Lỗi: {(frame.IsCrcValid ? "0" : "1")}");
                batch++;
            }
        }

        #endregion

        #region RS-422 Full-Duplex Demux & Phase-Locked Decoder Integration

        /// <summary>
        /// Xử lý khi nhận được RawPulsePacket từ bộ tách kênh RS-422 (Rs422DemuxService).
        /// Kích hoạt sự kiện PulsePacketReceivedForPlot để vẽ dạng sóng lên ScottPlot.
        /// </summary>
        private void OnRs422PacketReceived(RawPulsePacket packet)
        {
            if (packet == null) return;
            Rs422WorkspaceVM?.OnPacketReceived(packet);
            PulsePacketReceivedForPlot?.Invoke(packet);
        }

        /// <summary>
        /// Xử lý khi bộ tách kênh 0xA5 bóc tách được khung xung của kênh RS-485 (2/3).
        /// Định tuyến vào Rs485RmtService để giải mã Phase-Locked thành khung Modbus RTU
        /// (phù hợp chuẩn reference DemoAppWPF: cùng bộ tách kênh cho cả RS-422 và RS-485).
        /// </summary>
        private void OnRs485PulseFrameReceived(object? sender, RawPulsePacket packet)
        {
            if (packet == null || packet.Durations.Count == 0) return;
            Rs485Rmt.PushPulseFrame(packet.Durations, packet.Levels);
        }

        private static bool BytesEqual(byte[]? a, byte[]? b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        /// <summary>
        /// Xử lý khi bộ giải mã xung khóa pha (PulseDecoderService) giải mã thành công một mảng byte từ gói xung RS-422.
        /// Chuyển tiếp mảng byte vào ProtocolParserService để bóc tách theo chuẩn MELSEC FX.
        /// Tích hợp bộ lọc "Chỉ hiện data đổi" (Filter Data Change), "Chỉ hiện lỗi" (Filter Error),
        /// và thống kê tỷ lệ lỗi % (Error Rate).
        /// </summary>
        private void OnPulseDecoded(object? sender, PulseDecodedEventArgs e)
        {
            if (e == null || e.DecodedBytes == null || e.DecodedBytes.Length == 0) return;

            // Chỉ xử lý khi RS-422 đang mở kết nối (chạy nền song song với các tab khác).
            if (!IsProtocolConnected(NetworkProtocolType.RS422)) return;

            bool isMaster = e.Channel == 0;
            string direction = isMaster ? "Tx" : "Rx";

            // 1. Áp dụng các bộ lọc theo chuẩn reference/DemoAppWPF:
            // a) Bộ lọc chỉ hiện lỗi
            if (IsFilterErrorOnly && e.IsCheckOk) return;

            // b) Bộ lọc chỉ hiện dữ liệu thay đổi
            if (IsFilterDataChange && e.IsCheckOk)
            {
                if (isMaster && BytesEqual(e.DecodedBytes, _lastHmiBytes)) return;
                if (!isMaster && BytesEqual(e.DecodedBytes, _lastPlcBytes)) return;
            }

            if (isMaster) _lastHmiBytes = e.DecodedBytes;
            else _lastPlcBytes = e.DecodedBytes;

            // 2. Bóc tách khung tin theo chuẩn giao thức MELSEC FX
            var frame = ParserService.ParseMelsecFrame(e.DecodedBytes, e.Channel, direction, e.DetectedParity);
            frame.RmtLevels = e.OriginalPacket?.Levels != null ? e.OriginalPacket.Levels.ConvertAll(l => (int)l) : new List<int>();
            frame.RmtDurations = e.OriginalPacket?.Durations != null ? new List<int>(e.OriginalPacket.Durations) : new List<int>();
            frame.UartConfigAutoDetected = $"{e.BaudRate} bps, {e.DetectedParity}";

            // 3. Cập nhật thống kê tỷ lệ lỗi % (Rolling limit 1.000.000 frame)
            long totalCount = System.Threading.Interlocked.Increment(ref _totalRs422FrameCount);
            long errorCount = e.IsCheckOk ? System.Threading.Interlocked.Read(ref _errorRs422FrameCount) : System.Threading.Interlocked.Increment(ref _errorRs422FrameCount);

            if (totalCount >= MAX_FRAME_ROLLING_LIMIT)
            {
                System.Threading.Interlocked.Exchange(ref _totalRs422FrameCount, totalCount / 2);
                System.Threading.Interlocked.Exchange(ref _errorRs422FrameCount, errorCount / 2);
            }

            double total = (double)(_totalRs422FrameCount);
            double errors = (double)(_errorRs422FrameCount);
            double errorRate = (total > 0) ? (errors * 100.0 / total) : 0.0;
            Rs422ErrorRateText = $"{errorRate:F2}%";
            string errorRateStr = Rs422ErrorRateText;

            // 5. Cập nhật ObservableCollection cho DataGrid và đồ thị ScottPlot
            Action uiAction = () =>
            {
                Rs422DetectedParity = e.DetectedParity;
                Rs422ErrorRateText = errorRateStr;

                if (isMaster)
                {
                    MasterFrames.Add(frame);
                    // Chỉ giữ tối đa 100 dòng mới nhất trên DataGrid
                    if (MasterFrames.Count > MaxSessionFrames)
                    {
                        MasterFrames.RemoveAt(0);
                    }
                    TotalTxCount++;
                }
                else
                {
                    SlaveFrames.Add(frame);
                    // Chỉ giữ tối đa 100 dòng mới nhất trên DataGrid
                    if (SlaveFrames.Count > MaxSessionFrames)
                    {
                        SlaveFrames.RemoveAt(0);
                    }
                    TotalRxCount++;
                }

                if (!frame.IsValid)
                {
                    TotalErrorCount++;
                }

                if (Rs422WorkspaceVM != null && Rs422WorkspaceVM.IsLive)
                {
                    RequestPlotRefresh?.Invoke();
                    Rs422WorkspaceVM.RequestPlotRefresh?.Invoke();
                }

                AddLog($"[RS-422 MELSEC KÊNH {e.Channel}] Bóc tách: {frame.RawHexString} | {frame.FrameType} | {frame.ParsedSummary} | Lỗi: {(long)errors}/{(long)total} ({errorRateStr})");
            };

            if (Application.Current != null && Application.Current.Dispatcher != null)
            {
                Application.Current.Dispatcher.Invoke(uiAction);
            }
            else
            {
                uiAction();
            }
        }

        /// <summary>
        /// Khởi tạo đồ thị ScottPlot cho RS-422 với 2 trục Y riêng biệt (Multi-Axis)
        /// </summary>
        public void SetupRs422Plot(ScottPlot.Plot plot)
        {
            TimingService.SetupRs422MultiAxisPlot(plot);
        }

        /// <summary>
        /// Vẽ gói xung RawPulsePacket lên ScottPlot theo kênh tương ứng (Kênh 0: Xanh lá, Kênh 1: Cam)
        /// </summary>
        public void RenderRs422Packet(ScottPlot.Plot plot, RawPulsePacket packet)
        {
            TimingService.RenderRs422PulsePacket(plot, packet);
        }

        #endregion

        #region Hybrid Serial Receiver (RS-232 / RS-485 / RS-422)

        /// <summary>
        /// [1. Hardware Layer] Thu thập dữ liệu vật lý từ cổng COM.
        /// Sử dụng SerialPort.DataReceived đọc toàn bộ byte vào _rxBuffer chung (thread-safe với lock).
        /// Sau đó lập tức Stop và Start lại Timer 20ms (t3.5 silence frame delimiter).
        /// </summary>
        private void OnSerialPortDataReceived(object sender, System.IO.Ports.SerialDataReceivedEventArgs e)
        {
            if (sender is not SerialPort port || !port.IsOpen) return;

            NetworkProtocolType? portProtocol = null;
            lock (_serialPortsLock)
            {
                foreach (var kv in _serialPorts)
                {
                    if (ReferenceEquals(kv.Value, port))
                    {
                        portProtocol = kv.Key;
                        break;
                    }
                }
            }

            if (portProtocol == null) return;

            try
            {
                int bytesToRead = port.BytesToRead;
                if (bytesToRead <= 0) return;

                byte[] chunk = new byte[bytesToRead];
                int readCount = port.Read(chunk, 0, bytesToRead);

                if (readCount < bytesToRead)
                {
                    Array.Resize(ref chunk, readCount);
                }

                if (portProtocol == NetworkProtocolType.RS485)
                {
                    // ESP #1 (ESP_RS485_v2.ino): kênh 0x02 → _rs485Demux → Rs485RmtService
                    _rs485Demux.PushData(chunk);
                }
                else if (portProtocol == NetworkProtocolType.RS422)
                {
                    // ESP #2 (ESP_RS422_v2.ino): kênh 0x00/0x01 → Rs422Demux → PulseDecoderService
                    Rs422Demux.PushData(chunk);
                }
                else if (portProtocol == NetworkProtocolType.RS232)
                {
                    lock (_rxLock)
                    {
                        for (int i = 0; i < readCount; i++)
                        {
                            _rxBuffer.Add(chunk[i]);
                        }
                    }

                    _rxSilenceTimer.Stop();
                    _rxSilenceTimer.Start();
                }
            }
            catch (Exception ex)
            {
                AddLog($"[HYBRID SERIAL LỖI RX - {portProtocol}] {ex.Message}");

                // B2: lỗi serial (rút USB / cổng hỏng) → dọn sạch cổng + sniffer + trạng thái kết nối.
                if (ex is System.IO.IOException or InvalidOperationException or ObjectDisposedException && portProtocol != null)
                {
                    StopHybridSerialReceiver(portProtocol.Value);
                    UpdateConnectionButtonState();
                }
            }
        }

        private void OnSerialPortErrorReceived(object sender, System.IO.Ports.SerialErrorReceivedEventArgs e)
        {
            NetworkProtocolType? portProtocol = null;
            lock (_serialPortsLock)
            {
                foreach (var kv in _serialPorts)
                {
                    if (ReferenceEquals(kv.Value, sender)) { portProtocol = kv.Key; break; }
                }
            }

            AddLog($"[HYBRID SERIAL LỖI - {portProtocol}] {e.EventType}.");

            if (portProtocol != null)
            {
                StopHybridSerialReceiver(portProtocol.Value);
                UpdateConnectionButtonState();
            }
        }

        private void OnSerialPinChanged(object sender, System.IO.Ports.SerialPinChangedEventArgs e)
        {
            // USB rút cáp thường biểu hiện thành lỗi đọc tiếp theo; chỉ ghi nhận ở đây, việc đóng cổng do ErrorReceived/IOException xử lý.
            AddLog($"[HYBRID SERIAL PIN] {e.EventType}.");
        }

        /// <summary>
        /// [2. Auto-Detect Preprocessor] Sự kiện Timer 20ms Elapsed (đường truyền đã tĩnh).
        /// Lấy toàn bộ dữ liệu từ _rxBuffer ra mảng byte[] rawPayload và xóa rỗng bộ đệm.
        /// Tự động phân luồng:
        /// - Luồng A (Text Log): Regex tìm thấy cấu trúc Hex -> Cắt lấy chuỗi Hex và dịch ngược lại thành byte[].
        /// - Luồng B (Raw Binary): Regex không tìm thấy -> Giữ nguyên mảng rawPayload ban đầu.
        /// </summary>
        private void OnRxSilenceTimerElapsed(object? sender, System.Timers.ElapsedEventArgs e)
        {
            byte[] rawPayload;
            lock (_rxLock)
            {
                if (_rxBuffer.Count == 0) return;
                rawPayload = _rxBuffer.ToArray();
                _rxBuffer.Clear();
            }

            byte[] normalizedBytes;
            bool isTextLog = false;

            try
            {
                // Chuyển đổi thử rawPayload sang chuỗi ASCII
                string asciiStr = Encoding.ASCII.GetString(rawPayload);

                // Dò quét regex cấu trúc Hex (?:[0-9A-Fa-f]{2}[\s\-]+)+[0-9A-Fa-f]{2}
                var match = HexRegex.Match(asciiStr);

                if (match.Success)
                {
                    // Luồng A: Chuỗi văn bản (Text Log) chứa định dạng Hex (VD: bỏ qua [FRAME] Length: 8 | Bytes: và chỉ lấy Hex)
                    string hexPart = match.Value;
                    string[] tokens = hexPart.Split(new char[] { ' ', '-', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    var parsedList = new List<byte>();

                    foreach (var token in tokens)
                    {
                        if (byte.TryParse(token, System.Globalization.NumberStyles.HexNumber, null, out byte b))
                        {
                            parsedList.Add(b);
                        }
                    }

                    if (parsedList.Count >= 2)
                    {
                        normalizedBytes = parsedList.ToArray();
                        isTextLog = true;
                    }
                    else
                    {
                        normalizedBytes = rawPayload;
                    }
                }
                else
                {
                    // Luồng B: Byte nhị phân thô (Raw Binary) chứa các mã điều khiển unprintable -> giữ nguyên rawPayload
                    normalizedBytes = rawPayload;
                }
            }
            catch
            {
                normalizedBytes = rawPayload;
            }

            // [3. Presentation Layer]
            // Áp dụng thuật toán Sliding Window De-fragmentation nếu là RS-485 Modbus RTU:
            // Khi nhận được mảng byte[] từ cổng COM, đưa qua hàm DefragmentFrames trước.
            // Với mỗi mảng con byte[] trả về, mới tạo một NetworkFrameItem riêng biệt và đẩy lên giao diện WPF
            // để tránh hoàn toàn tình trạng dính chùm chuỗi Hex.
            if (SelectedProtocol == NetworkProtocolType.RS485)
            {
                var defraggedFrames = ModbusRtuParser.DefragmentFrames(normalizedBytes);
                if (defraggedFrames.Count > 0)
                {
                    foreach (var subFrame in defraggedFrames)
                    {
                        PushSingleFrameToUi(subFrame, isTextLog);
                    }
                    return;
                }
            }

            PresentReceivedFrame(normalizedBytes, isTextLog);
        }

        /// <summary>
        /// [3. Presentation Layer] Gói mảng byte chuẩn hóa, tính toán BitStream theo cấu hình UART hiện tại,
        /// đưa qua Dispatcher.Invoke() thêm vào ObservableCollection và phục vụ vẽ sóng ScottPlot.
        /// Hỗ trợ tự động phân rã nếu mảng truyền vào chứa nhiều khung tin Modbus dính chùm.
        /// </summary>
        public void PresentReceivedFrame(byte[] normalizedBytes, bool isTextLog = false)
        {
            if (normalizedBytes == null || normalizedBytes.Length == 0) return;

            if (SelectedProtocol == NetworkProtocolType.RS485)
            {
                var defraggedFrames = ModbusRtuParser.DefragmentFrames(normalizedBytes);
                if (defraggedFrames.Count > 1)
                {
                    foreach (var subFrame in defraggedFrames)
                    {
                        PushSingleFrameToUi(subFrame, isTextLog);
                    }
                    return;
                }
                else if (defraggedFrames.Count == 1 && defraggedFrames[0].Length < normalizedBytes.Length)
                {
                    PushSingleFrameToUi(defraggedFrames[0], isTextLog);
                    return;
                }
            }

            PushSingleFrameToUi(normalizedBytes, isTextLog);
        }

        /// <summary>
        /// Tạo và đẩy một NetworkFrameItem đơn lẻ lên giao diện DataGrid và biểu đồ ScottPlot.
        /// </summary>
        // --- modified PushSingleFrameToUi: do not increment canonical counters for RS-422/RS-485 ---
        private void PushSingleFrameToUi(byte[] frameBytes, bool isTextLog = false)
        {
            if (frameBytes == null || frameBytes.Length == 0) return;

            // Cô lập phiên: vứt frame sai protocol/slave ngay từ tầng nhận.
            if (!IsFrameAccepted(SelectedProtocol, frameBytes)) return;

            Action updateAction = () =>
            {
                // 1. Bóc tách khung tin theo giao thức đang chọn
                var frame = ParserService.ParseFrame(frameBytes, SelectedProtocol, "Rx");

                // Cập nhật lại thuộc tính SourceDestination và Ý nghĩa bóc tách của đối tượng NetworkFrameItem
                // dựa trên cấu trúc gói tin (phân biệt Request vs Response) trước khi add vào ObservableCollection
                if (SelectedProtocol == NetworkProtocolType.RS485)
                {
                    var (sourceDest, summary) = ModbusRtuParser.ParseFrameDirectionAndSummary(frameBytes);
                    if (!string.IsNullOrEmpty(sourceDest))
                    {
                        frame.SourceDestination = sourceDest;
                    }
                    if (frame.IsValid && !string.IsNullOrEmpty(summary))
                    {
                        frame.ParsedSummary = summary;
                    }
                }

                // 2. Xác định tham số UART (DataBits, Parity, StopBits) theo cấu hình hiện tại
                int dataBits = 8;
                Parity parity = Parity.None;
                StopBits stopBits = StopBits.One;

                if (SelectedProtocol == NetworkProtocolType.RS232)
                {
                    dataBits = Rs232Config.DataBits;
                    parity = Rs232Config.Parity switch
                    {
                        "Even" => Parity.Even,
                        "Odd" => Parity.Odd,
                        _ => Parity.None
                    };
                    stopBits = Rs232Config.StopBits == "2" ? StopBits.Two : StopBits.One;
                }

                // 3. Đóng gói BitStream (mảng nhị phân có Start bit 0, 8 data bits LSB, Parity, Stop bit 1)
                frame.BitStream = BuildUartBitStream(frameBytes, dataBits, parity, stopBits);

                if (isTextLog)
                {
                    frame.InspectorLines.Insert(0, "[TIỀN XỬ LÝ] Auto-Detect Preprocessor: Bóc tách thành công chuỗi Hex từ Text Log");
                }

                Frames.Add(frame);
                // 4. Keep only latest 100 rows
                if (Frames.Count > MaxSessionFrames)
                {
                    Frames.RemoveAt(0);
                }

                // 5. Update stats: avoid incrementing canonical counters for RS-422 and RS-485 here.
                if (SelectedProtocol != NetworkProtocolType.RS422 && SelectedProtocol != NetworkProtocolType.RS485)
                {
                    TotalRxCount++;
                    if (!frame.IsValid)
                    {
                        TotalErrorCount++;
                    }
                }
                else
                {
                    // For RS-485/RS-422 the canonical handlers will update TotalTx/TotalRx/TotalErrorCount.
                }

                if (SelectedProtocol == NetworkProtocolType.RS485)
                {
                    Rs485WorkspaceVM.OnLiveFrameReceived(frame, frame.RmtDurations, frame.RmtLevels, Rs485Config.BaudRate);
                }

                string modeDesc = isTextLog ? "Text Log Hex" : "Raw Binary";
                AddLog($"[HYBRID RX - {SelectedProtocol}] Nhận khung {frame.Length} bytes: {frame.RawHexString} ({modeDesc})");
            };

            if (Application.Current != null && Application.Current.Dispatcher != null)
            {
                Application.Current.Dispatcher.Invoke(updateAction);
            }
            else
            {
                updateAction();
            }
        }

        /// <summary>
        /// Chuyển đổi chuỗi byte thành mảng nhị phân logic (BitStream) chuẩn UART
        /// Tự động chèn 1 bit Start (mức 0), N bit dữ liệu (LSB-first), bit Parity (nếu có), và bit Stop (mức 1).
        /// </summary>
        public static double[] BuildUartBitStream(byte[] bytes, int dataBits = 8, Parity parity = Parity.None, StopBits stopBits = StopBits.One)
        {
            if (bytes == null || bytes.Length == 0) return Array.Empty<double>();

            int maxBytes = Math.Min(bytes.Length, 8); // Tối đa 8 bytes hiển thị trên giản đồ
            var bitList = new List<double>();

            for (int bIdx = 0; bIdx < maxBytes; bIdx++)
            {
                byte b = bytes[bIdx];

                // 1. Bit Start (Mức 0.0 - Space)
                bitList.Add(0.0);

                // 2. Data Bits (LSB-first: bit 0 đến dataBits - 1)
                int onesCount = 0;
                for (int i = 0; i < dataBits; i++)
                {
                    double bit = ((b >> i) & 1) == 1 ? 1.0 : 0.0;
                    bitList.Add(bit);
                    if (bit == 1.0) onesCount++;
                }

                // 3. Bit Parity (nếu cấu hình khác None)
                if (parity != Parity.None)
                {
                    double parityBit = 0.0;
                    if (parity == Parity.Even)
                    {
                        parityBit = (onesCount % 2 != 0) ? 1.0 : 0.0;
                    }
                    else if (parity == Parity.Odd)
                    {
                        parityBit = (onesCount % 2 == 0) ? 1.0 : 0.0;
                    }
                    else if (parity == Parity.Mark)
                    {
                        parityBit = 1.0;
                    }
                    else if (parity == Parity.Space)
                    {
                        parityBit = 0.0;
                    }
                    bitList.Add(parityBit);
                }

                // 4. Bit Stop (Mức 1.0 - Mark)
                bitList.Add(1.0);
                if (stopBits == StopBits.Two)
                {
                    bitList.Add(1.0);
                }
            }

            return bitList.ToArray();
        }

        /// <summary>
        /// Khởi động module Hybrid Serial Receiver cho cổng COM của giao thức chỉ định
        /// </summary>
        public bool StartHybridSerialReceiver(NetworkProtocolType protocol)
        {
            StopHybridSerialReceiver(protocol);

            string portName = "COM1";
            int baudRate = 115200;
            int dataBits = 8;
            Parity parity = Parity.None;
            StopBits stopBits = StopBits.One;

            if (protocol == NetworkProtocolType.RS232)
            {
                portName = Rs232Config.PortName;
                baudRate = Rs232Config.BaudRate;
                dataBits = Rs232Config.DataBits;
                parity = Rs232Config.Parity switch
                {
                    "Even" => Parity.Even,
                    "Odd" => Parity.Odd,
                    _ => Parity.None
                };
                stopBits = Rs232Config.StopBits == "2" ? StopBits.Two : StopBits.One;
            }
            else if (protocol == NetworkProtocolType.RS485)
            {
                portName = Rs485Config.PortName;
                baudRate = 921600;
            }
            else if (protocol == NetworkProtocolType.RS422)
            {
                portName = Rs422Config.PortName;
                baudRate = 921600;
            }

            // Kiểm tra trùng cổng COM với giao thức khác đang chạy song song
            lock (_serialPortsLock)
            {
                foreach (var kv in _serialPorts)
                {
                    if (kv.Key != protocol && kv.Value.IsOpen &&
                        string.Equals(kv.Value.PortName, portName, StringComparison.OrdinalIgnoreCase))
                    {
                        MessageBox.Show(
                            $"Cổng {portName} đang được mở cho giao thức {kv.Key}!\n\n" +
                            $"Mỗi board ESP32 (RS-485 và RS-422) dùng một cổng COM riêng. Vui lòng chọn đúng cổng COM của {protocol}.",
                            "Trùng cổng COM", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return false;
                    }
                }
            }

            // P2: kiểm tra chéo — không cho sniffer chiếm COM đang là phiên Gateway UART0 (GWCP) của tab ESP32 Gateway.
            string? gatewayPort = GatewayConfigVM.Transport.ActivePortName;
            if (!string.IsNullOrEmpty(gatewayPort) && string.Equals(gatewayPort, portName, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(
                    $"Cổng {portName} đang được tab ESP32 Gateway dùng để nạp/đọc cấu hình (GWCP).\n\n" +
                    "Chọn cổng COM khác cho sniffer, hoặc ngắt phiên Gateway trước khi mở kênh thu.",
                    "Trùng cổng COM", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            SerialPort? port = null;
            try
            {
                port = new SerialPort(portName, baudRate, parity, dataBits, stopBits)
                {
                    ReadBufferSize = 131072
                };

                // Đăng ký vào dictionary TRƯỚC khi Open() để các byte đến sớm trong DataReceived không bị rơi
                lock (_serialPortsLock)
                {
                    _serialPorts[protocol] = port;
                }

                port.DataReceived += OnSerialPortDataReceived;
                port.ErrorReceived += OnSerialPortErrorReceived;
                port.PinChanged += OnSerialPinChanged;
                port.Open();

                if (protocol == NetworkProtocolType.RS485)
                {
                    _rs485Demux.ResetBuffer();
                    Rs485Rmt.ResetBuffer();
                    Rs485Rmt.AttachSerialPort(port);
                }
                else if (protocol == NetworkProtocolType.RS422)
                {
                    Rs422Demux.ResetBuffer();
                    Rs422Demux.SetCommandPort(port);
                    PulseDecoder.SetPreferredBaudrate(SelectedBaudrate);
                }

                // Tự động bắn lệnh SET:<baud> xuống ESP32 ngay khi mở cổng COM thành công
                int activeBaud = protocol switch
                {
                    NetworkProtocolType.RS485 => Rs485Config.BaudRate,
                    NetworkProtocolType.RS422 => SelectedBaudrate,
                    _ => baudRate
                };

                if (port.IsOpen)
                {
                    var demux = GetDemuxForProtocol(protocol);
                    demux.SetHardwareBaudrate(activeBaud, port);
                    if (protocol is NetworkProtocolType.RS485 or NetworkProtocolType.RS422)
                    {
                        _requestedEspBauds[protocol] = activeBaud;
                    }
                    AddLog($"[AUTO-HANDSHAKE] Đã tự động kích hoạt RMT ESP32 chạy ở Baudrate {activeBaud} bps cho {protocol} ({portName}).");

                    if (protocol is NetworkProtocolType.RS485 or NetworkProtocolType.RS422)
                    {
                        BeginSnifferSession(portName, protocol, activeBaud);

                        // Mở cổng COM trên Windows có thể kích reset ESP32 (~200-350ms), làm lệnh SET đầu bị rơi.
                        // Gửi nhắc lại 1 lần sau 500ms nếu board chưa ACK đúng baudrate yêu cầu.
                        var openedPort = port;
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(500);
                            if (openedPort.IsOpen && ReferenceEquals(TryGetSerialPort(protocol), openedPort))
                            {
                                demux.SetHardwareBaudrate(activeBaud, openedPort);
                            }
                        });
                    }
                }

                AddLog($"[HYBRID SERIAL RECEIVER] Đã mở cổng phần cứng {portName} (Baud {baudRate}, {dataBits}-{parity}-{stopBits}) cho {protocol}.");
                return true;
            }
            catch (Exception ex)
            {
                lock (_serialPortsLock)
                {
                    if (port != null && _serialPorts.TryGetValue(protocol, out var existing) && ReferenceEquals(existing, port))
                    {
                        _serialPorts.Remove(protocol);
                    }
                }
                if (port != null)
                {
                    try
                    {
                        port.DataReceived -= OnSerialPortDataReceived;
                        port.ErrorReceived -= OnSerialPortErrorReceived;
                        port.PinChanged -= OnSerialPinChanged;
                        if (port.IsOpen) port.Close();
                        port.Dispose();
                    }
                    catch { }
                }

                AddLog($"[HYBRID SERIAL RECEIVER CẢNH BÁO] Không mở được cổng vật lý {portName}: {ex.Message}.");
                MessageBox.Show($"Không thể mở cổng {portName}!\n\nLý do: {ex.Message}\n\n- Đảm bảo cáp nối USB đã cắm chắc chắn.\n- Nếu cổng {portName} đang mở ở phần mềm khác (Arduino IDE, VS Code, Hercules, Tera Term...), vui lòng đóng phần mềm đó lại.\n- Hãy kiểm tra và chọn đúng cổng COM trong danh sách trên giao diện (ví dụ: COM5).",
                    "Lỗi Mở Cổng COM", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        /// <summary>
        /// Dừng một cổng Serial cụ thể (hoặc tất cả các cổng khi tắt ứng dụng) mà không ảnh hưởng các giao thức khác.
        /// </summary>
        public void StopHybridSerialReceiver(NetworkProtocolType? targetProtocol = null)
        {
            if (targetProtocol == null)
            {
                _rxSilenceTimer.Stop();
                Rs485Rmt.DetachSerialPort();

                List<NetworkProtocolType> keys;
                lock (_serialPortsLock)
                {
                    keys = _serialPorts.Keys.ToList();
                }

                foreach (var p in keys)
                {
                    CloseSerialPortForProtocol(p);
                }

                lock (_rxLock)
                {
                    _rxBuffer.Clear();
                }
                return;
            }

            if (targetProtocol == NetworkProtocolType.RS485)
            {
                Rs485Rmt.DetachSerialPort();
            }
            else if (targetProtocol == NetworkProtocolType.RS232)
            {
                _rxSilenceTimer.Stop();
                lock (_rxLock)
                {
                    _rxBuffer.Clear();
                }
            }

            CloseSerialPortForProtocol(targetProtocol.Value);
        }

        private void CloseSerialPortForProtocol(NetworkProtocolType protocol)
        {
            EndSnifferSession(protocol);

            if (protocol == NetworkProtocolType.RS485)
            {
                _rs485Demux.ResetBuffer();
                Rs485Rmt.ResetBuffer();
            }
            else if (protocol == NetworkProtocolType.RS422)
            {
                Rs422Demux.SetCommandPort(null);
                Rs422Demux.ResetBuffer();
            }

            SerialPort? port = null;
            lock (_serialPortsLock)
            {
                if (_serialPorts.TryGetValue(protocol, out var existing))
                {
                    port = existing;
                    _serialPorts.Remove(protocol);
                }
            }

            if (port != null)
            {
                try
                {
                    port.DataReceived -= OnSerialPortDataReceived;
                    port.ErrorReceived -= OnSerialPortErrorReceived;
                    port.PinChanged -= OnSerialPinChanged;
                    if (port.IsOpen)
                    {
                        port.DiscardInBuffer();
                        port.Close();
                    }
                    port.Dispose();
                }
                catch { }
            }
        }

        #region ESP32 Sniffer Mapping (deviceId ↔ cổng COM)

        /// <summary>
        /// Bắt đầu một phiên nhận và gắn cổng COM với bản ghi <see cref="SnifferConnection"/>.
        /// Việc xác nhận "cổng này là board nào" chỉ hoàn tất khi khung trạng thái 0xFF đầu tiên
        /// tới (xem <see cref="HandleEspStatus"/>).
        /// </summary>
        private SnifferConnection BeginSnifferSession(string portName, NetworkProtocolType protocol, int requestedBaud)
        {
            EndSnifferSession(protocol);

            var conn = new SnifferConnection(portName, protocol);
            conn.ResetSession();
            _snifferConnections[protocol] = conn;
            _requestedEspBauds[protocol] = requestedBaud;
            _warnedEspBauds[protocol] = null;
            _espFirmwareMismatches[protocol] = false;

            if (protocol == NetworkProtocolType.RS422)
                Rs422WorkspaceVM.ResetGapCounters();
            else if (protocol == NetworkProtocolType.RS485)
                Rs485WorkspaceVM.ResetGapMarkers();

            UpdateEspStatusBanner(SelectedProtocol);

            _espWatchdogTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _espWatchdogTimer.Tick -= OnEspWatchdogTick;
            _espWatchdogTimer.Tick += OnEspWatchdogTick;
            _espWatchdogTimer.Start();

            AddLog($"[ESP32] Đã mở {portName} cho {protocol} — chờ heartbeat (0xFF) để xác nhận board.");
            return conn;
        }

        /// <summary>Kết thúc phiên nhận của một giao thức (hoặc tất cả nếu null).</summary>
        private void EndSnifferSession(NetworkProtocolType? protocol = null)
        {
            if (protocol == null)
            {
                _espWatchdogTimer?.Stop();
                foreach (var kv in _snifferConnections)
                {
                    kv.Value.MarkOffline();
                }
                _snifferConnections.Clear();
                _requestedEspBauds.Clear();
                _warnedEspBauds.Clear();
                _espFirmwareMismatches.Clear();
            }
            else
            {
                if (_snifferConnections.TryGetValue(protocol.Value, out var conn))
                {
                    conn.MarkOffline();
                    _snifferConnections.Remove(protocol.Value);
                }
                _requestedEspBauds.Remove(protocol.Value);
                _warnedEspBauds.Remove(protocol.Value);
                _espFirmwareMismatches.Remove(protocol.Value);

                if (_snifferConnections.Count == 0)
                    _espWatchdogTimer?.Stop();
            }

            UpdateEspStatusBanner(SelectedProtocol);
        }

        private void UpdateEspStatusBanner(NetworkProtocolType protocol)
        {
            if (_snifferConnections.TryGetValue(protocol, out var conn))
            {
                EspSnifferOnline = conn.IsOnline;
                EspSnifferMismatch = conn.IsFirmwareMismatch;
                EspSnifferText = $"ESP ({protocol}): {conn.StatusText}";
                EspSnifferTooltip = conn.BuildTooltip();
                return;
            }

            // Nếu tab hiện tại không phải serial ESP32 (ví dụ Ethernet/PLC), tóm tắt các board đang chạy nền
            var activeBoards = _snifferConnections.Values.Where(c => c.IsOnline).ToList();
            if (activeBoards.Count > 0)
            {
                EspSnifferOnline = true;
                EspSnifferMismatch = activeBoards.Any(c => c.IsFirmwareMismatch);
                EspSnifferText = $"ESP: {string.Join(" | ", activeBoards.Select(c => $"{c.ExpectedProtocol}({c.PortName})"))}";
                EspSnifferTooltip = string.Join("\n", activeBoards.Select(c => c.BuildTooltip()));
            }
            else
            {
                EspSnifferMismatch = false;
                EspSnifferOnline = false;
                EspSnifferText = _snifferConnections.TryGetValue(protocol, out var pending)
                    ? $"ESP: chờ heartbeat trên {pending.PortName}…"
                    : "ESP: chưa kết nối";
                EspSnifferTooltip = "Chưa mở cổng COM nào cho ESP32 sniffer.";
            }
        }

        private void OnEspStatusReceived(NetworkProtocolType protocol, EspStatusInfo info)
        {
            if (info == null) return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                HandleEspStatus(protocol, info);
            }
            else
            {
                dispatcher.BeginInvoke(new Action(() => HandleEspStatus(protocol, info)));
            }
        }

        private void HandleEspStatus(NetworkProtocolType protocol, EspStatusInfo info)
        {
            if (!_snifferConnections.TryGetValue(protocol, out var conn)) return;

            bool wasOnline = conn.IsOnline;
            bool wasMismatch = conn.IsFirmwareMismatch;

            _requestedEspBauds.TryGetValue(protocol, out int reqBaud);
            int? reqBaudNullable = _requestedEspBauds.ContainsKey(protocol) ? reqBaud : null;
            conn.Apply(info, DateTime.Now, reqBaudNullable);

            _espFirmwareMismatches[protocol] = conn.IsFirmwareMismatch;
            UpdateEspStatusBanner(SelectedProtocol);

            if (!wasOnline)
            {
                AddLog($"[ESP32 - {protocol}] {conn.PortName} online — {info.Describe(conn.ConfiguredBaud)}");
            }

            if (conn.IsFirmwareMismatch && !wasMismatch)
            {
                AddLog($"[ESP32 CẢNH BÁO - {protocol}] {conn.MismatchReason} Tạm chặn giải mã kênh này cho tới khi chọn đúng cổng.");
                PushNotification("Warning", $"Sai firmware / sai cổng COM ({protocol})", conn.MismatchReason);
            }
            else if (!conn.IsFirmwareMismatch && wasMismatch)
            {
                AddLog($"[ESP32 - {protocol}] Đã khớp lại: {conn.PortName} chạy {conn.FirmwareName}.");
            }

            if (reqBaudNullable.HasValue)
            {
                int requestedLow = reqBaudNullable.Value & 0xFFFF;
                if (info.ConfiguredBaud == requestedLow)
                {
                    _warnedEspBauds[protocol] = null;
                }
                else if (!_warnedEspBauds.TryGetValue(protocol, out var warned) || warned != info.ConfiguredBaud)
                {
                    _warnedEspBauds[protocol] = info.ConfiguredBaud;
                    AddLog($"[ESP32 ACK - {protocol}] Board báo {info.ConfiguredBaud} bps nhưng GUI đã gửi SET:{reqBaudNullable.Value}.");
                }
            }
        }

        private void OnEspWatchdogTick(object? sender, EventArgs e)
        {
            var now = DateTime.Now;
            bool anyChanged = false;
            var lost = new List<NetworkProtocolType>();

            foreach (var kv in _snifferConnections)
            {
                var conn = kv.Value;
                if (!conn.IsOnline) continue;
                if (conn.LastHeartbeat.HasValue && now - conn.LastHeartbeat.Value < EspHeartbeatTimeout)
                    continue;

                conn.MarkOffline();
                anyChanged = true;
                lost.Add(kv.Key);
                AddLog($"[ESP32 - {kv.Key}] {conn.PortName} mất heartbeat > {EspHeartbeatTimeout.TotalSeconds:0}s — kiểm tra cáp USB / nguồn board.");
                PushNotification("Warning", $"ESP32 {kv.Key} mất heartbeat",
                    $"{conn.PortName} không gửi khung trạng thái trong {EspHeartbeatTimeout.TotalSeconds:0} giây.");
            }

            // B1: mất heartbeat → dọn sạch cổng COM + sniffer session + cập nhật trạng thái kết nối.
            foreach (var p in lost)
            {
                StopHybridSerialReceiver(p);
            }

            if (anyChanged || lost.Count > 0)
            {
                UpdateConnectionButtonState();
                UpdateEspStatusBanner(SelectedProtocol);
            }
        }

        private void OnEspOverflowAlert(NetworkProtocolType protocol, byte channel)
        {
            if (!_snifferConnections.TryGetValue(protocol, out var conn)) return;

            void Apply()
            {
                conn.RegisterOverflowAlert();
                UpdateEspStatusBanner(SelectedProtocol);

                if (conn.IsFirmwareMismatch) return;

                if (conn.ExpectedProtocol == NetworkProtocolType.RS422)
                {
                    Rs422WorkspaceVM.RegisterGap(channel);
                }
                else
                {
                    Rs485WorkspaceVM.RegisterGap();
                }
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) Apply();
            else dispatcher.BeginInvoke(new Action(Apply));
        }

        #endregion

    }
    #endregion
}
#endregion  
