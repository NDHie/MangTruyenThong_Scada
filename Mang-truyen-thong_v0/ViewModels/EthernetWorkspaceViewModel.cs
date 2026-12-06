using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MangTruyenThong.Models;
using MangTruyenThong.Services;
using Microsoft.Win32;

namespace MangTruyenThong.ViewModels
{
    /// <summary>
    /// ViewModel quản lý không gian làm việc Kênh Ethernet (Protocol Analyzer).
    /// Hợp nhất toàn diện Đầu đọc mã vạch Datalogic Matrix 220:
    /// - 2 kênh TCP Socket song song: Port 51236 (Lệnh Trigger & Dữ liệu Barcode) + Port 1000 (Luồng ảnh JPEG)
    /// - Bảng tin dòng chảy gói tin chuẩn Wireshark (Packet Stream DataGrid)
    /// - Nhấp đúp mở cửa sổ Deep Packet Inspector (TelemetryPopupWindow) bóc tách từng byte: STX, Barcode, AIM Symbology, Coordinates, CRLF
    /// - Thị giác máy: Khung nhìn Camera Viewport 1280x960, vẽ viền Bounding Box dạ quang (#00FF66), 4 điểm góc, tính tâm (Xc, Yc), góc xoay, kích thước
    /// - Đo đạc độ trễ truyền thông thời gian thực và kiểm thử tự động Benchmark N lần kèm xuất báo cáo CSV
    /// </summary>
    public partial class EthernetWorkspaceViewModel : ObservableObject, IDisposable, ICaptureSession
    {
        public MainViewModel MainVm { get; }
        public ITimingDiagramService TimingService { get; }
        private readonly IMatrix220Service _matrixService;
        private readonly string _settingsPath;
        private readonly Stopwatch _latencyStopwatch = new();
        private int _frameSeq = 0;
        private double _latencySum = 0;
        private int _latencyCount = 0;
        private string? _ownedManualTxId;
        private bool _disposed = false;

        #region ICaptureSession

        public bool IsCapturing => IsConnected;

        public string CaptureDescription => $"Ethernet Matrix 220 — {SelectedIp} (lệnh {ControlPort} + ảnh {ImagePort})";

        public Task StopCaptureAsync()
        {
            Disconnect();
            return Task.CompletedTask;
        }

        #endregion

        // ---- Settings Keys ----
        private const string Setting_RecentIps = "Matrix220_RecentIps";
        private const string Setting_SaveFolder = "Matrix220_SaveFolder";
        private const string Setting_LastIp = "Matrix220_LastIp";
        private const string Setting_ControlPort = "Matrix220_ControlPort";
        private const string Setting_ImagePort = "Matrix220_ImagePort";

        // ---- Danh sách gói tin (DataGrid Wireshark) ----
        public ObservableCollection<NetworkFrameItem> EthernetFrames { get; } = new();

        /// <summary>
        /// Bí danh Frames tương thích ngược
        /// </summary>
        public ObservableCollection<NetworkFrameItem> Frames => EthernetFrames;

        // ---- Cấu hình kết nối TCP Socket ----
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ConnectButtonText))]
        [NotifyPropertyChangedFor(nameof(CanConnect))]
        [NotifyPropertyChangedFor(nameof(CanDisconnect))]
        [NotifyPropertyChangedFor(nameof(CanTrigger))]
        private bool _isConnected;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ConnectButtonText))]
        [NotifyPropertyChangedFor(nameof(CanConnect))]
        private bool _isConnecting;

        public string ConnectButtonText => IsConnecting ? "Đang kết nối..." : (IsConnected ? "Ngắt TCP" : "Kết nối TCP");

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ImageChannelStatusText))]
        [NotifyPropertyChangedFor(nameof(ImageChannelStatusBrush))]
        private bool _isImageClientConnected;

        public string ImageChannelStatusText => IsImageClientConnected
            ? $"Ảnh :{ImagePort} (Đã nối)"
            : $"Ảnh :{ImagePort} (Chờ camera)";

        public System.Windows.Media.Brush ImageChannelStatusBrush => IsImageClientConnected
            ? (Application.Current?.TryFindResource("ColorOKBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.LimeGreen)
            : (Application.Current?.TryFindResource("ColorWarnBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Orange);

        [ObservableProperty]
        private string _connectionStatus = "Đang chờ kết nối (Offline)";

        [ObservableProperty]
        private string _selectedIp = "192.168.3.70";

        [ObservableProperty]
        private int _controlPort = 51236;

        [ObservableProperty]
        private int _imagePort = 1000;

        [ObservableProperty]
        private ObservableCollection<string> _recentIps = new();

        // ---- Bộ đếm thống kê ----
        [ObservableProperty]
        private int _totalRxCount;

        [ObservableProperty]
        private int _totalTxCount;

        [ObservableProperty]
        private int _totalErrorCount;

        [ObservableProperty]
        private bool _isAutoScroll = true;

        [ObservableProperty]
        private bool _isFilterDataChange;

        [ObservableProperty]
        private bool _isFilterErrorOnly;

        [ObservableProperty]
        private bool _isLive = true;

        public System.ComponentModel.ICollectionView EthernetFramesView { get; }

        public IRelayCommand ResumeLiveCommand { get; }

        partial void OnIsFilterDataChangeChanged(bool value) => EthernetFramesView?.Refresh();
        partial void OnIsFilterErrorOnlyChanged(bool value) => EthernetFramesView?.Refresh();

        private bool FilterEthernetFrame(object obj)
        {
            if (obj is not NetworkFrameItem f) return true;
            if (IsFilterErrorOnly && f.IsValid) return false;
            if (IsFilterDataChange && f.IsValid)
            {
                int idx = EthernetFrames.IndexOf(f);
                if (idx >= 0 && idx + 1 < EthernetFrames.Count)
                {
                    var prev = EthernetFrames[idx + 1];
                    if (prev.IsValid && prev.FrameType == f.FrameType && prev.RawHexString == f.RawHexString)
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private void ResumeLive()
        {
            IsLive = true;
            if (EthernetFrames.Count > 0)
            {
                SelectedFrame = EthernetFrames[0];
            }
        }

        // ---- Gói tin đang chọn ----
        [ObservableProperty]
        private NetworkFrameItem? _selectedFrame;

        // ---- Dữ liệu thị giác máy & Kết quả quét ----
        [ObservableProperty]
        private WriteableBitmap? _latestImage;

        [ObservableProperty]
        private IReadOnlyList<Point> _lastCorners = Array.Empty<Point>();

        [ObservableProperty]
        private string _lastBarcode = "---";

        [ObservableProperty]
        private string _lastSymbology = "---";

        [ObservableProperty]
        private string _lastScanTime = "---";

        [ObservableProperty]
        private int _totalScanCount;

        [ObservableProperty]
        private int _goodReadCount;

        [ObservableProperty]
        private int _noReadCount;

        // ---- Độ trễ truyền thông ----
        [ObservableProperty]
        private double _lastLatencyMs;

        [ObservableProperty]
        private double _minLatencyMs;

        [ObservableProperty]
        private double _avgLatencyMs;

        [ObservableProperty]
        private double _maxLatencyMs;

        // ---- Tọa độ không gian thị giác máy ----
        [ObservableProperty]
        private string _spatialCenter = "---";

        [ObservableProperty]
        private string _spatialAngle = "---";

        [ObservableProperty]
        private string _spatialDimensions = "---";

        // ---- Thư mục lưu ảnh ----
        [ObservableProperty]
        private string _saveFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "Matrix220");

        // ---- Benchmark kiểm thử độ trễ N lần ----
        [ObservableProperty]
        private int _benchmarkN = 10;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanTrigger))]
        private bool _isBenchmarking;

        [ObservableProperty]
        private string _benchmarkStatus = "Sẵn sàng kiểm thử";

        // ---- Nhật ký Raw Stream & Sự kiện ----
        [ObservableProperty]
        private ObservableCollection<string> _scanLogs = new();

        public MangTruyenThong.Services.Tracing.CameraTransactionCoordinator? Coordinator { get; set; }

        [ObservableProperty]
        private bool _isReplayLocked;

        partial void OnIsReplayLockedChanged(bool value) => RefreshCommandStates();

        // ---- Command conditions ----
        public bool CanConnect => !IsConnecting && !IsReplayLocked;
        public bool CanDisconnect => IsConnected;
        public bool CanTrigger => IsConnected && !IsBenchmarking && !IsReplayLocked;

        // ---- Commands ----
        public IAsyncRelayCommand ConnectCommand { get; }
        public IRelayCommand DisconnectCommand { get; }
        public IAsyncRelayCommand TriggerCommand { get; }
        public IAsyncRelayCommand RunBenchmarkCommand { get; }
        public IRelayCommand ClearFramesCommand { get; }
        public IRelayCommand ClearLogsCommand { get; }
        public IRelayCommand ClearViewCommand { get; }
        public IRelayCommand BrowseSaveFolderCommand { get; }
        public IRelayCommand OpenSaveFolderCommand { get; }
        public IRelayCommand ExportCsvCommand { get; }

        public EthernetWorkspaceViewModel(
            MainViewModel mainVm,
            ITimingDiagramService timingService,
            IMatrix220Service? matrixService = null)
        {
            MainVm = mainVm ?? throw new ArgumentNullException(nameof(mainVm));
            TimingService = timingService ?? throw new ArgumentNullException(nameof(timingService));
            _matrixService = matrixService ?? new Matrix220Service();

            _settingsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MangTruyenThong",
                "Matrix220Settings.json");

            LoadSettings();

            if (string.IsNullOrWhiteSpace(_saveFolder))
            {
                SaveFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                    "Matrix220");
            }
            _matrixService.SaveFolder = SaveFolder;

            // Wire Service Events
            _matrixService.ConnectionStatusChanged += OnConnectionStatusChanged;
            _matrixService.ImageClientConnectionChanged += OnImageClientConnectionChanged;
            _matrixService.TxFrameEmitted += OnTxFrameEmitted;
            _matrixService.RawControlReceived += OnRawControlReceived;
            _matrixService.BarcodeReceived += OnBarcodeReceived;
            _matrixService.ImageReceived += OnImageReceived;
            _matrixService.LogEmitted += OnLogEmitted;
            _matrixService.ErrorOccurred += OnErrorOccurred;

            // Initialize Commands
            ConnectCommand = new AsyncRelayCommand(ConnectAsync, () => CanConnect);
            DisconnectCommand = new RelayCommand(Disconnect, () => CanDisconnect);
            TriggerCommand = new AsyncRelayCommand(TriggerAsync, () => CanTrigger);
            RunBenchmarkCommand = new AsyncRelayCommand(RunBenchmarkAsync, () => CanTrigger);
            ClearFramesCommand = new RelayCommand(ClearFrames);
            ClearLogsCommand = new RelayCommand(ClearLogs);
            ClearViewCommand = new RelayCommand(ClearView);
            BrowseSaveFolderCommand = new RelayCommand(BrowseSaveFolder);
            OpenSaveFolderCommand = new RelayCommand(OpenSaveFolder);
            ExportCsvCommand = new RelayCommand(ExportCsv, () => EthernetFrames.Count > 0);
            ResumeLiveCommand = new RelayCommand(ResumeLive);

            EthernetFramesView = System.Windows.Data.CollectionViewSource.GetDefaultView(EthernetFrames);
            EthernetFramesView.Filter = FilterEthernetFrame;

            // Tự mở sẵn TCP Server kênh ảnh (:1000) ngay khi khởi động app để camera kết nối lại sớm
            _matrixService.StartImageServer(ImagePort);
            IsImageClientConnected = _matrixService.IsImageClientConnected;

            // Log khởi tạo
            ScanLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Khởi tạo Kênh Ethernet Analyzer (Datalogic Matrix 220). Sẵn sàng kết nối.");
        }

        partial void OnSelectedFrameChanged(NetworkFrameItem? value)
        {
            if (value == null) return;

            // Nếu khung tin có snapshot ảnh & tọa độ, hiển thị để người dùng đối chiếu lại
            if (value.ImageSnapshot != null)
            {
                LatestImage = value.ImageSnapshot;
            }
            if (value.Corners != null && value.Corners.Count > 0)
            {
                LastCorners = value.Corners;
            }
            else if (value.ImageSnapshot != null || string.Equals(value.FrameType, "READ_NG", StringComparison.Ordinal))
            {
                LastCorners = Array.Empty<Point>();
            }
        }

        // =====================================================================
        // KẾT NỐI & NGẮT KẾT NỐI
        // =====================================================================

        private async Task ConnectAsync()
        {
            if (IsConnecting) return;
            if (IsConnected)
            {
                Disconnect();
                return;
            }

            IsConnecting = true;
            ConnectionStatus = $"Đang kết nối {SelectedIp}:{ControlPort}...";

            try
            {
                bool ok = await _matrixService.ConnectAsync(SelectedIp, ControlPort, ImagePort);
                if (ok)
                {
                    IsConnected = true;
                    ConnectionStatus = $"Đã kết nối (Online) — {SelectedIp}:{ControlPort}";
                    AddRecentIp(SelectedIp);
                    SaveSettings();
                }
                else
                {
                    IsConnected = false;
                    ConnectionStatus = "Kết nối thất bại";
                }
            }
            catch (Exception ex)
            {
                IsConnected = false;
                ConnectionStatus = $"Lỗi kết nối: {ex.Message}";
                ScanLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Lỗi kết nối: {ex.Message}");
            }
            finally
            {
                IsConnecting = false;
                RefreshCommandStates();
            }
        }

        public void Disconnect()
        {
            try
            {
                _matrixService.Disconnect();
            }
            catch { }

            IsConnected = false;
            ConnectionStatus = "Đã ngắt kết nối (Offline)";
            RefreshCommandStates();
        }

        private void OnConnectionStatusChanged(bool connected)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                IsConnected = connected;
                ConnectionStatus = connected ? $"Đã kết nối (Online) — {SelectedIp}:{ControlPort}" : "Đã ngắt kết nối (Offline)";
                RefreshCommandStates();
            });
        }

        private void OnImageClientConnectionChanged(bool connected)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                IsImageClientConnected = connected;
                OnPropertyChanged(nameof(ImageChannelStatusText));
                OnPropertyChanged(nameof(ImageChannelStatusBrush));
            });
        }

        // =====================================================================
        // GỬI LỆNH TRIGGER
        // =====================================================================

        public async Task<bool> TriggerAsync()
        {
            if (!CanTrigger) return false;

            MangTruyenThong.Models.Tracing.ScanTransaction? tx = null;
            if (Coordinator != null && !Coordinator.TryBeginTransaction(
                MangTruyenThong.Models.Tracing.TransactionOrigin.ManualScada, 500, out tx))
            {
                ScanLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] [CHẶN TRIGGER] Camera đang bận, đang Benchmark hoặc đang chờ ConfirmResync.");
                return false;
            }

            _ownedManualTxId = tx?.TransactionId;
            _latencyStopwatch.Restart();
            ScanLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Gửi trigger quét mã (ASCII 'T')...");

            bool sent = await _matrixService.TriggerAsync();
            if (sent && tx != null)
            {
                Coordinator?.MarkTriggerSent(tx.TransactionId);
            }
            else if (!sent)
            {
                _ownedManualTxId = null;
                if (tx != null)
                {
                    Coordinator?.CancelUnstartedTransaction(tx.TransactionId, "Gửi trigger 'T' thất bại");
                }
                _latencyStopwatch.Reset();
                ScanLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Gửi trigger thất bại.");
            }
            return sent;
        }

        // =====================================================================
        // BÓC TÁCH GÓI TIN & ĐÓNG GÓI NETWORK FRAME ITEM
        // =====================================================================

        private void OnTxFrameEmitted(byte[] cmd)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                LastCorners = Array.Empty<Point>();
                TotalTxCount++;
                _frameSeq++;

                var frameItem = new NetworkFrameItem
                {
                    SequenceNumber = _frameSeq,
                    Timestamp = DateTime.Now,
                    Protocol = NetworkProtocolType.Ethernet,
                    Direction = "Tx",
                    SourceDestination = $"PC → {SelectedIp}:{ControlPort}",
                    FrameType = "Trigger Lệnh ('T')",
                    Length = cmd.Length,
                    RawBytes = cmd,
                    RawHexString = BitConverter.ToString(cmd).Replace("-", " "),
                    ParsedSummary = "[TX] Gửi lệnh Trigger (ASCII 'T' = 0x54) qua TCP Socket",
                    StatusText = "TRIGGER TX",
                    IsValid = true
                };

                // Dải byte Hovering
                frameItem.ParsedBytes.Add(new ParsedByteItem(
                    "54",
                    "LỆNH TRIGGER (1 BYTE)",
                    "Gửi mã ký tự 'T' (0x54) yêu cầu đầu đọc chụp 1 frame ảnh và giải mã",
                    ParsedByteItem.SlaveIdBrush) { AsciiValue = "'T'" });

                // Bảng trường giải mã tầng 1
                frameItem.DecodedFields.Add(new ModbusParsedField
                {
                    Field = "Mã Lệnh (Trigger)",
                    ByteStart = 0,
                    ByteCount = 1,
                    HexValue = "54",
                    DecValue = 84,
                    Engineering = "'T' (Trigger)",
                    Note = "Kích hoạt cảm biến CMOS 1.2 MP và thuật toán giải mã Datalogic Matrix 220"
                });

                // Diễn giải văn bản
                frameItem.InspectorLines.Add("[GIAO THỨC] Ethernet TCP/IP — Port 51236 (Control & Command Channel)");
                frameItem.InspectorLines.Add("[LỆNH GỬI ĐI] Gửi ký tự ASCII 'T' (0x54) kích hoạt phiên đọc.");
                frameItem.InspectorLines.Add($"[THIẾT BỊ ĐÍCH] Matrix 220 tại {SelectedIp}:{ControlPort}");

                EthernetFrames.Insert(0, frameItem);
                ExportCsvCommand.NotifyCanExecuteChanged();

                // Nếu giao dịch được khởi tạo từ nút Quét (T) (không qua PLC), hoàn tất trạng thái điều khiển để mở khóa lượt quét kế tiếp
                if (!string.IsNullOrEmpty(_ownedManualTxId))
                {
                    string ownedId = _ownedManualTxId;
                    _ownedManualTxId = null;
                    Coordinator?.CompleteManualOrBenchmarkHold(ownedId);
                }
            });
        }

        private void OnRawControlReceived(byte[] rawBytes, string barcode, string symbology, IReadOnlyList<Point> corners)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                double latency = _matrixService.LastLatencyMs > 0
                    ? _matrixService.LastLatencyMs
                    : (_latencyStopwatch.IsRunning ? _latencyStopwatch.Elapsed.TotalMilliseconds : 0);
                _latencyStopwatch.Reset();

                TotalRxCount++;
                TotalScanCount++;
                _frameSeq++;
                LastLatencyMs = latency;

                // Thống kê min/avg/max
                if (latency > 0)
                {
                    _latencySum += latency;
                    _latencyCount++;
                    AvgLatencyMs = _latencySum / _latencyCount;

                    if (MinLatencyMs == 0 || latency < MinLatencyMs)
                        MinLatencyMs = latency;

                    if (latency > MaxLatencyMs)
                        MaxLatencyMs = latency;
                }

                bool isGood = barcode != "READ_NG" && !string.IsNullOrEmpty(barcode);

                if (isGood)
                {
                    GoodReadCount++;
                    LastBarcode = barcode;
                    LastSymbology = symbology;
                    LastScanTime = DateTime.Now.ToString("HH:mm:ss.fff");

                    // Tính toán tọa độ không gian (khung polygon sẽ được đồng bộ vẽ khi ảnh JPEG tương ứng về tới tại OnImageReceived)
                    ComputeSpatialMetrics(corners);
                }
                else
                {
                    NoReadCount++;
                    TotalErrorCount++;
                    LastBarcode = "READ_NG";
                    LastSymbology = "NONE";
                    LastCorners = Array.Empty<Point>();
                    SpatialCenter = "---";
                    SpatialAngle = "---";
                    SpatialDimensions = "---";
                }

                var frameItem = new NetworkFrameItem
                {
                    SequenceNumber = _frameSeq,
                    Timestamp = DateTime.Now,
                    Protocol = NetworkProtocolType.Ethernet,
                    Direction = "Rx",
                    SourceDestination = $"{SelectedIp}:{ControlPort} → PC",
                    FrameType = isGood ? $"Barcode ({symbology})" : "READ_NG",
                    Length = rawBytes.Length,
                    RawBytes = rawBytes,
                    RawHexString = BitConverter.ToString(rawBytes).Replace("-", " "),
                    ParsedSummary = isGood
                        ? $"[RX] Barcode: {barcode} | Chuẩn: {symbology} | Độ trễ: {latency:F1} ms"
                        : $"[RX] Không đọc được mã vạch (READ_NG) | Độ trễ: {latency:F1} ms",
                    StatusText = isGood ? "GOOD READ" : "READ_NG",
                    IsValid = isGood,
                    LatencyMs = latency,
                    ImageSnapshot = LatestImage,
                    Corners = corners,
                    SpatialSummary = isGood ? $"Tâm: {SpatialCenter} | Góc: {SpatialAngle} | Size: {SpatialDimensions}" : "Không có tọa độ"
                };

                // Phân rã Dải Byte Hovering & Trường dữ liệu
                BuildFrameBreakdown(frameItem, rawBytes, barcode, symbology, corners, latency, isGood);

                EthernetFrames.Insert(0, frameItem);
                ExportCsvCommand.NotifyCanExecuteChanged();

                // Nếu giao dịch được khởi tạo từ nút Quét (T) (không qua PLC), hoàn tất trạng thái điều khiển để mở khóa lượt quét kế tiếp
                if (!string.IsNullOrEmpty(_ownedManualTxId))
                {
                    string ownedId = _ownedManualTxId;
                    _ownedManualTxId = null;
                    Coordinator?.CompleteManualOrBenchmarkHold(ownedId);
                }
            });
        }

        private void BuildFrameBreakdown(
            NetworkFrameItem item,
            byte[] rawBytes,
            string barcode,
            string symbology,
            IReadOnlyList<Point> corners,
            double latency,
            bool isGood)
        {
            if (rawBytes.Length < 3) return;

            // STX byte 0
            item.ParsedBytes.Add(new ParsedByteItem(
                "02",
                "STX (1 BYTE)",
                "Start of TeXt (0x02) — Khởi đầu khung bản tin Matrix 220",
                ParsedByteItem.SlaveIdBrush) { AsciiValue = "STX (0x02)" });

            item.DecodedFields.Add(new ModbusParsedField
            {
                Field = "STX (Start of Text)",
                ByteStart = 0,
                ByteCount = 1,
                HexValue = "02",
                DecValue = 2,
                Engineering = "STX (0x02)",
                Note = "Ký tự điều khiển bắt đầu khung tin"
            });

            if (!isGood)
            {
                // READ_NG payload (Grouped Segment)
                int ngLen = Math.Max(1, rawBytes.Length - 3);
                string ngHex = BitConverter.ToString(rawBytes, 1, ngLen).Replace("-", " ");
                item.ParsedBytes.Add(new ParsedByteItem(
                    ngHex,
                    $"LỖI ĐỌC ({ngLen} BYTES)",
                    "Báo lỗi: Đầu đọc không tìm thấy mã vạch hợp lệ trong trường nhìn cảm biến",
                    ParsedByteItem.ExceptionBrush) { AsciiValue = "READ_NG" });

                item.DecodedFields.Add(new ModbusParsedField
                {
                    Field = "Trạng Thái Giải Mã",
                    ByteStart = 1,
                    ByteCount = ngLen,
                    HexValue = ngHex,
                    Engineering = "READ_NG",
                    Note = "Đầu đọc không tìm thấy mã vạch hợp lệ trong trường nhìn cảm biến",
                    IsError = true
                });
            }
            else
            {
                // Barcode payload (Grouped Segment)
                byte[] barcodeBytes = Encoding.ASCII.GetBytes(barcode);
                string barcodeHex = BitConverter.ToString(barcodeBytes).Replace("-", " ");
                item.ParsedBytes.Add(new ParsedByteItem(
                    barcodeHex,
                    $"MÃ VẠCH ({barcodeBytes.Length} BYTES)",
                    $"Dữ liệu mã vạch: {barcode} (Hex: {barcodeHex})",
                    ParsedByteItem.PayloadBrush) { AsciiValue = barcode });

                item.DecodedFields.Add(new ModbusParsedField
                {
                    Field = "Nội Dung Mã Vạch",
                    ByteStart = 1,
                    ByteCount = barcodeBytes.Length,
                    HexValue = barcodeHex,
                    Engineering = barcode,
                    Note = $"Nội dung mã vạch giải mã thành công ({barcode})"
                });

                // Symbology (Grouped Segment)
                byte[] symBytes = Encoding.ASCII.GetBytes(symbology);
                string symHex = BitConverter.ToString(symBytes).Replace("-", " ");
                item.ParsedBytes.Add(new ParsedByteItem(
                    symHex,
                    $"CHUẨN AIM ({symBytes.Length} BYTES)",
                    $"Mã định danh symbology theo tiêu chuẩn ISO/IEC 15424 ({symbology})",
                    ParsedByteItem.QuantityBrush) { AsciiValue = symbology });

                item.DecodedFields.Add(new ModbusParsedField
                {
                    Field = "Chuẩn Mã Vạch (AIM)",
                    ByteStart = 1 + barcodeBytes.Length + 1,
                    ByteCount = symBytes.Length,
                    HexValue = symHex,
                    Engineering = symbology,
                    Note = "Mã định danh symbology theo tiêu chuẩn ISO/IEC 15424"
                });

                // Coordinates (Grouped Segment)
                string cornersStr = string.Join(" ", corners);
                item.ParsedBytes.Add(new ParsedByteItem(
                    "POLYGON",
                    "TỌA ĐỘ 4 GÓC (POLYGON)",
                    $"Tọa độ 4 đỉnh bao quanh mã vạch: {cornersStr}",
                    ParsedByteItem.AddressBrush) { AsciiValue = cornersStr });

                item.DecodedFields.Add(new ModbusParsedField
                {
                    Field = "Tọa Độ 4 Góc Không Gian",
                    ByteStart = 1 + barcodeBytes.Length + 1 + symBytes.Length + 1,
                    ByteCount = Math.Max(1, rawBytes.Length - (1 + barcodeBytes.Length + 1 + symBytes.Length + 1) - 2),
                    HexValue = "... [ASCII]",
                    Engineering = $"{SpatialCenter} | {SpatialAngle}",
                    Note = $"Tâm: {SpatialCenter}, Góc: {SpatialAngle}, Size: {SpatialDimensions} (4 góc: {cornersStr})"
                });
            }

            // CR LF (Grouped Segment)
            item.ParsedBytes.Add(new ParsedByteItem(
                "0D 0A",
                "CRLF (2 BYTES)",
                "Carriage Return (0x0D) & Line Feed (0x0A) — Ký tự ngắt khung tin tiêu chuẩn",
                ParsedByteItem.CrcLowBrush) { AsciiValue = @"\r\n" });

            item.DecodedFields.Add(new ModbusParsedField
            {
                Field = "Ký Tự Kết Thúc (Terminator)",
                ByteStart = rawBytes.Length - 2,
                ByteCount = 2,
                HexValue = "0D 0A",
                Engineering = "CR LF",
                Note = "Ký tự ngắt khung tin tiêu chuẩn"
            });

            // Inspector Lines
            item.InspectorLines.Add("[GIAO THỨC] Ethernet TCP/IP — Port 51236 (Control & Result Channel)");
            item.InspectorLines.Add(isGood
                ? $"[KẾT QUẢ ĐỌC] Barcode: {barcode} | Chuẩn: {symbology}"
                : "[KẾT QUẢ ĐỌC] Thất bại — READ_NG");
            item.InspectorLines.Add($"[ĐỘ TRỄ TRUYỀN THÔNG] {latency:F1} ms (Tính từ lúc phát Trigger 'T' đến khi nhận kết quả)");
            if (isGood)
            {
                item.InspectorLines.Add($"[THỊ GIÁC MÁY] Tâm: {SpatialCenter} | Góc: {SpatialAngle} | Kích thước: {SpatialDimensions}");
                item.InspectorLines.Add($"[4 ĐIỂM GÓC POLYGON] {string.Join(" | ", corners)}");
            }
        }

        private void OnImageReceived(byte[] imageBytes, string barcode, IReadOnlyList<Point> corners)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                LatestImage = _matrixService.LatestImage;
                LastCorners = (corners != null && corners.Count > 0) ? corners : Array.Empty<Point>();

                // Tab Matrix 220 chỉ hiển thị ảnh thô theo thời gian thực; việc ghép ảnh vào giao dịch chuẩn
                // được thực hiện duy nhất qua CameraTransactionCoordinator tại tab Timeline & Chẩn đoán.

                TotalRxCount++;
                _frameSeq++;

                var frameItem = new NetworkFrameItem
                {
                    SequenceNumber = _frameSeq,
                    Timestamp = DateTime.Now,
                    Protocol = NetworkProtocolType.Ethernet,
                    Direction = "Rx",
                    SourceDestination = $"{SelectedIp}:{ImagePort} → PC",
                    FrameType = "Ảnh JPEG (Port 1000)",
                    Length = imageBytes.Length,
                    RawBytes = imageBytes.Take(32).ToArray(),
                    RawHexString = BitConverter.ToString(imageBytes.Take(Math.Min(16, imageBytes.Length)).ToArray()).Replace("-", " ") + " ... [JPEG STREAM]",
                    ParsedSummary = $"[RX] Luồng ảnh JPEG thời gian thực ({imageBytes.Length:N0} bytes, 1280×960 px)",
                    StatusText = "IMAGE OK",
                    IsValid = true,
                    ImageSnapshot = LatestImage,
                    Corners = corners,
                    SpatialSummary = $"Ảnh gốc CMOS 1.2 MP ({imageBytes.Length:N0} bytes)"
                };

                // Dải byte Hovering
                frameItem.ParsedBytes.Add(new ParsedByteItem("FF D8", "JPEG SOI (2 BYTES)", "Start of Image (0xFF 0xD8)", ParsedByteItem.SlaveIdBrush) { AsciiValue = "0xFFD8" });
                frameItem.ParsedBytes.Add(new ParsedByteItem($".. [{imageBytes.Length:N0} bytes]", $"PAYLOAD NÉN JPEG ({imageBytes.Length:N0} BYTES)", $"Dữ liệu nén ảnh {imageBytes.Length:N0} bytes", ParsedByteItem.PayloadBrush) { AsciiValue = $"{imageBytes.Length:N0} B" });
                frameItem.ParsedBytes.Add(new ParsedByteItem("FF D9", "JPEG EOI (2 BYTES)", "End of Image (0xFF 0xD9)", ParsedByteItem.CrcLowBrush) { AsciiValue = "0xFFD9" });

                // Bảng trường
                frameItem.DecodedFields.Add(new ModbusParsedField
                {
                    Field = "JPEG SOI Marker",
                    ByteStart = 0,
                    ByteCount = 2,
                    HexValue = "FF D8",
                    Engineering = "Start of Image",
                    Note = "Điểm bắt đầu luồng dữ liệu nén JPEG tiêu chuẩn ISO/IEC 10918-1"
                });

                frameItem.DecodedFields.Add(new ModbusParsedField
                {
                    Field = "Độ Phân Giải Cảm Biến",
                    ByteStart = 2,
                    ByteCount = 0,
                    HexValue = "--",
                    Engineering = "1280 × 960 px",
                    Note = "Cảm biến CMOS Global Shutter 1.2 Megapixels của Matrix 220"
                });

                frameItem.DecodedFields.Add(new ModbusParsedField
                {
                    Field = "Kích Thước Khung Ảnh",
                    ByteStart = 2,
                    ByteCount = imageBytes.Length - 4,
                    HexValue = "--",
                    Engineering = $"{imageBytes.Length:N0} bytes",
                    Note = "Dung lượng truyền tải qua TCP Socket Port 1000"
                });

                frameItem.DecodedFields.Add(new ModbusParsedField
                {
                    Field = "JPEG EOI Marker",
                    ByteStart = imageBytes.Length - 2,
                    ByteCount = 2,
                    HexValue = "FF D9",
                    Engineering = "End of Image",
                    Note = "Điểm kết thúc ảnh nén JPEG"
                });

                frameItem.InspectorLines.Add("[GIAO THỨC] Ethernet TCP/IP — Port 1000 (High-Speed JPEG Image Server)");
                frameItem.InspectorLines.Add($"[CAMERA STREAM] Độ phân giải: 1280x960 px | Kích thước: {imageBytes.Length:N0} bytes");
                frameItem.InspectorLines.Add("[TIỀN XỬ LÝ ẢNH] Lớp phủ đồ họa Bounding Box được đồng bộ trực tiếp trên Viewbox 1280x960.");

                EthernetFrames.Insert(0, frameItem);
                ExportCsvCommand.NotifyCanExecuteChanged();

                // Nếu giao dịch được khởi tạo từ nút Quét (T) (không qua PLC), hoàn tất trạng thái điều khiển để mở khóa lượt quét kế tiếp
                if (!string.IsNullOrEmpty(_ownedManualTxId))
                {
                    string ownedId = _ownedManualTxId;
                    _ownedManualTxId = null;
                    Coordinator?.CompleteManualOrBenchmarkHold(ownedId);
                }
            });
        }

        private void OnBarcodeReceived(string barcode, string symbology, IReadOnlyList<Point> corners)
        {
            if (string.Equals(barcode, "NO_READ", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(symbology, "NONE", StringComparison.OrdinalIgnoreCase))
            {
                _ownedManualTxId = null;
            }
        }

        private void OnLogEmitted(string log)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                ScanLogs.Insert(0, log);
                while (ScanLogs.Count > 300)
                {
                    ScanLogs.RemoveAt(ScanLogs.Count - 1);
                }
            });
        }

        private void OnErrorOccurred(string error)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                ScanLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] [LỖI] {error}");
                TotalErrorCount++;
            });
        }

        // =====================================================================
        // TÍNH TOÁN THỊ GIÁC MÁY
        // =====================================================================

        private void ComputeSpatialMetrics(IReadOnlyList<Point> corners)
        {
            if (corners == null || corners.Count < 4)
            {
                SpatialCenter = "---";
                SpatialAngle = "---";
                SpatialDimensions = "---";
                return;
            }

            double cx = corners.Average(p => p.X);
            double cy = corners.Average(p => p.Y);
            SpatialCenter = $"({cx:F0}, {cy:F0})";

            double dx = corners[1].X - corners[0].X;
            double dy = corners[1].Y - corners[0].Y;
            double angle = Math.Atan2(dy, dx) * (180.0 / Math.PI);
            SpatialAngle = $"{angle:F1}°";

            double minX = corners.Min(p => p.X);
            double maxX = corners.Max(p => p.X);
            double minY = corners.Min(p => p.Y);
            double maxY = corners.Max(p => p.Y);
            double w = Math.Max(0, maxX - minX);
            double h = Math.Max(0, maxY - minY);
            SpatialDimensions = $"{w:F0} × {h:F0} px";
        }

        // =====================================================================
        // BENCHMARK KIỂM THỬ ĐỘ TRỄ N LẦN
        // =====================================================================

        private async Task RunBenchmarkAsync()
        {
            if (!CanTrigger || IsBenchmarking) return;

            if (Coordinator != null && !Coordinator.BeginBenchmarkSession())
            {
                BenchmarkStatus = "Bị từ chối: Camera đang bận Auto/Manual hoặc đang chờ ConfirmResync";
                ScanLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] [CHẶN BENCHMARK] Không thể chiếm quyền camera.");
                return;
            }

            int n = BenchmarkN;
            if (n <= 0) n = 10;

            IsBenchmarking = true;
            BenchmarkStatus = $"Đang chạy kiểm thử (0/{n})...";
            ScanLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] BẮT ĐẦU KIỂM THỬ ĐỘ TRỄ ({n} LẦN)...");

            int okCount = 0;
            int ngCount = 0;
            double min = double.MaxValue;
            double max = 0;
            double sum = 0;

            try
            {
                for (int i = 1; i <= n; i++)
                {
                    if (!IsConnected || IsReplayLocked) break;

                    BenchmarkStatus = $"Đang chạy lượt {i}/{n}...";
                    MangTruyenThong.Models.Tracing.ScanTransaction? benchTx = null;
                    if (Coordinator != null && !Coordinator.TryBeginTransaction(
                        MangTruyenThong.Models.Tracing.TransactionOrigin.Benchmark, 500, out benchTx))
                    {
                        ngCount++;
                        await Task.Delay(100);
                        continue;
                    }

                try
                {
                    var sw = Stopwatch.StartNew();
                    bool triggered = await _matrixService.TriggerAsync();
                    if (triggered && benchTx != null)
                    {
                        Coordinator?.MarkTriggerSent(benchTx.TransactionId);
                    }
                    else if (!triggered && benchTx != null)
                    {
                        Coordinator?.CancelUnstartedTransaction(benchTx.TransactionId, "Benchmark gửi trigger thất bại");
                    }

                    if (triggered)
                    {
                        // Chờ phản hồi tối đa 1.5s
                        var waitStart = DateTime.Now;
                        while ((DateTime.Now - waitStart).TotalMilliseconds < 1500)
                        {
                            await Task.Delay(50);
                            if (LastLatencyMs > 0 && Math.Abs(LastLatencyMs - sw.Elapsed.TotalMilliseconds) < 100)
                            {
                                break;
                            }
                        }

                        double lat = LastLatencyMs;
                        if (lat > 0)
                        {
                            sum += lat;
                            if (lat < min) min = lat;
                            if (lat > max) max = lat;

                            if (LastBarcode != "READ_NG" && !string.IsNullOrEmpty(LastBarcode))
                                okCount++;
                            else
                                ngCount++;
                        }
                    }
                    else
                    {
                        ngCount++;
                    }
                }
                finally
                {
                    if (benchTx != null)
                    {
                        Coordinator?.CompleteManualOrBenchmarkHold(benchTx.TransactionId);
                    }
                }

                await Task.Delay(100); // Khoảng nghỉ giữa các trigger
                }
            }
            finally
            {
                Coordinator?.EndBenchmarkSession();
                IsBenchmarking = false;
                RefreshCommandStates();
            }

            double avg = okCount + ngCount > 0 ? sum / (okCount + ngCount) : 0;
            if (min == double.MaxValue) min = 0;

            BenchmarkStatus = $"Hoàn tất {n} lần: {okCount} OK / {ngCount} NG (TB: {avg:F1}ms)";
            ScanLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] KẾT THÚC BENCHMARK: {okCount} OK, {ngCount} NG | Min: {min:F1}ms | Avg: {avg:F1}ms | Max: {max:F1}ms");
        }

        // =====================================================================
        // THAO TÁC KHÁC & LƯU TỆP
        // =====================================================================

        private void ClearFrames()
        {
            EthernetFrames.Clear();
            _frameSeq = 0;
            TotalRxCount = 0;
            TotalTxCount = 0;
            TotalErrorCount = 0;
            ExportCsvCommand.NotifyCanExecuteChanged();
        }

        private void ClearLogs()
        {
            ScanLogs.Clear();
        }

        private void ClearView()
        {
            LatestImage = null;
            LastCorners = Array.Empty<Point>();
            LastBarcode = "---";
            LastSymbology = "---";
            SpatialCenter = "---";
            SpatialAngle = "---";
            SpatialDimensions = "---";
            _matrixService.Clear();
        }

        private void BrowseSaveFolder()
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Chọn thư mục lưu ảnh Matrix 220",
                InitialDirectory = SaveFolder
            };

            if (dialog.ShowDialog() == true)
            {
                SaveFolder = dialog.FolderName;
                _matrixService.SaveFolder = SaveFolder;
                SaveSettings();
            }
        }

        private void OpenSaveFolder()
        {
            try
            {
                if (Directory.Exists(SaveFolder))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = SaveFolder,
                        UseShellExecute = true
                    });
                }
            }
            catch { }
        }

        private void ExportCsv()
        {
            var dialog = new SaveFileDialog
            {
                Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*",
                FileName = $"Ethernet_Matrix220_Frames_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("No,Thời gian,Chiều,Nguồn/Đích,Loại khung,Độ dài,Hex,Nội dung bóc tách,Độ trễ (ms),Trạng thái");

                    foreach (var f in EthernetFrames.Reverse())
                    {
                        sb.AppendLine($"{f.SequenceNumber},{f.TimeString},{f.Direction},\"{f.SourceDestination}\",\"{f.FrameType}\",{f.Length},\"{f.RawHexString}\",\"{f.ParsedSummary.Replace("\"", "\"\"")}\",{f.LatencyMs:F1},{f.StatusText}");
                    }

                    File.WriteAllText(dialog.FileName, sb.ToString(), Encoding.UTF8);
                    ScanLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Đã xuất CSV: {dialog.FileName}");
                }
                catch (Exception ex)
                {
                    ScanLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Lỗi xuất CSV: {ex.Message}");
                }
            }
        }

        private void AddRecentIp(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return;
            ip = ip.Trim();
            if (RecentIps.Contains(ip))
            {
                RecentIps.Remove(ip);
            }
            RecentIps.Insert(0, ip);
            while (RecentIps.Count > 10)
            {
                RecentIps.RemoveAt(RecentIps.Count - 1);
            }
        }

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(_settingsPath))
                {
                    RecentIps.Add("192.168.3.70");
                    RecentIps.Add("192.168.3.100");
                    return;
                }

                string json = File.ReadAllText(_settingsPath);
                var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (root.TryGetProperty(Setting_LastIp, out var lastIpProp))
                    SelectedIp = lastIpProp.GetString() ?? "192.168.3.70";

                if (root.TryGetProperty(Setting_ControlPort, out var cpProp))
                    ControlPort = cpProp.GetInt32();

                if (root.TryGetProperty(Setting_ImagePort, out var ipProp))
                    ImagePort = ipProp.GetInt32();

                if (root.TryGetProperty(Setting_SaveFolder, out var sfProp))
                {
                    SaveFolder = sfProp.GetString() ?? SaveFolder;
                    _matrixService.SaveFolder = SaveFolder;
                }

                if (root.TryGetProperty(Setting_RecentIps, out var ipsProp) && ipsProp.ValueKind == JsonValueKind.Array)
                {
                    RecentIps.Clear();
                    foreach (var elem in ipsProp.EnumerateArray())
                    {
                        var s = elem.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) RecentIps.Add(s);
                    }
                }

                if (RecentIps.Count == 0)
                {
                    RecentIps.Add(SelectedIp);
                }
            }
            catch { }
        }

        private void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
                var data = new Dictionary<string, object>
                {
                    [Setting_LastIp] = SelectedIp,
                    [Setting_ControlPort] = ControlPort,
                    [Setting_ImagePort] = ImagePort,
                    [Setting_SaveFolder] = SaveFolder,
                    [Setting_RecentIps] = RecentIps.ToList()
                };

                string json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_settingsPath, json);
            }
            catch { }
        }

        private void RefreshCommandStates()
        {
            ConnectCommand.NotifyCanExecuteChanged();
            DisconnectCommand.NotifyCanExecuteChanged();
            TriggerCommand.NotifyCanExecuteChanged();
            RunBenchmarkCommand.NotifyCanExecuteChanged();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _matrixService.ConnectionStatusChanged -= OnConnectionStatusChanged;
            _matrixService.ImageClientConnectionChanged -= OnImageClientConnectionChanged;
            _matrixService.TxFrameEmitted -= OnTxFrameEmitted;
            _matrixService.RawControlReceived -= OnRawControlReceived;
            _matrixService.BarcodeReceived -= OnBarcodeReceived;
            _matrixService.ImageReceived -= OnImageReceived;
            _matrixService.LogEmitted -= OnLogEmitted;
            _matrixService.ErrorOccurred -= OnErrorOccurred;

            SaveSettings();
            _matrixService.Dispose();
        }
    }
}
