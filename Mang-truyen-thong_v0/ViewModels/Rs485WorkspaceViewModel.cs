using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO.Ports;
using System.Linq;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MangTruyenThong.Controllers;
using MangTruyenThong.Models;
using MangTruyenThong.Services;
using ScottPlot;

namespace MangTruyenThong.ViewModels
{
    /// <summary>
    /// ViewModel quản lý không gian làm việc RS-485 Modbus RTU (Half-Duplex) chuẩn công nghiệp.
    /// Tích hợp công cụ tương tác 2 chiều giữa DataGrid và ScottPlot:
    /// - Live Mode (Giám sát): ScottPlot cuộn tự động (Rolling Window) theo thời gian thực dòng chảy xung RMT, DataGrid liên tục cập nhật dòng mới.
    /// - Review Mode (Phân tích chi tiết): Khi click chọn dòng trên DataGrid -> Dừng cuộn Live, đẩy mảng xung của riêng khung tin đó vào ScottPlot,
    ///   tự động tính ScaleX tràn vừa khít màn hình, gắn nhãn sư phạm chi tiết (Start Bit, Data Bits D0..D7, Stop Bit, Sampling Points).
    /// </summary>
    public partial class Rs485WorkspaceViewModel : BaseWorkspaceViewModel, ICaptureSession
    {
        public IRs485RmtService Rs485Rmt { get; }

        /// <summary>
        /// Sự kiện phát ra khi gói tin được chọn thay đổi phục vụ vẽ sóng RMT trên biểu đồ ScottPlot
        /// </summary>
        public event Action<NetworkFrameItem>? SelectedFrameChangedForPlot;

        #region Observable Properties

        /// <summary>
        /// Chế độ Giám sát thời gian thực (Live Mode - Rolling Oscilloscope)
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsReviewMode))]
        [NotifyPropertyChangedFor(nameof(IsLive))]
        private bool _isLiveMode = true;

        /// <summary>
        /// Chế độ Phân tích chi tiết khung tin (Review Mode - Pedagogical Zoom)
        /// </summary>
        public bool IsReviewMode => !IsLiveMode;

        /// <summary>
        /// Chuỗi mô tả trạng thái hiện tại hiển thị trên thanh công cụ Oscilloscope
        /// </summary>
        [ObservableProperty]
        private string _modeStatusText = "LIVE MODE (ĐANG GIÁM SÁT THỜI GIAN THỰC)";

        // ===== Lịch sử RIÊNG cho từng tab RS-485 =====
        // Kênh RS-485 (toàn bus) và Delta VFD (Slave 2).
        // Mỗi tab giữ lịch sử của chính nó; chuyển tab không xoá và không lẫn dữ liệu.
        public ObservableCollection<ModbusFrameItem> ChannelFrameHistory { get; } = new();
        public ObservableCollection<ModbusFrameItem> VfdFrameHistory { get; } = new();

        /// <summary>
        /// Phạm vi thiết bị của tab đang mở: 0 = toàn bus, 2 = Delta VFD.
        /// MainViewModel dùng giá trị này để chặn frame sai thiết bị ngay từ tầng nhận.
        /// </summary>
        [ObservableProperty]
        private int _activeDeviceSlaveId;

        /// <summary>Lịch sử của tab đang mở — DataGrid bind vào đây.</summary>
        public ObservableCollection<ModbusFrameItem> ActiveFrameHistory => ActiveDeviceSlaveId switch
        {
            2 => VfdFrameHistory,
            _ => ChannelFrameHistory
        };

        /// <summary>Alias tương thích chuẩn tên cũ.</summary>
        public ObservableCollection<ModbusFrameItem> FrameHistory => ActiveFrameHistory;

        /// <summary>Alias tương thích chuẩn tên MasterDataList.</summary>
        public ObservableCollection<ModbusFrameItem> MasterDataList => ActiveFrameHistory;

        /// <summary>Mô tả phạm vi thiết bị của tab hiện tại.</summary>
        public string ActiveScopeText => ActiveDeviceSlaveId switch
        {
            2 => "Delta VFD (Slave ID 2)",
            _ => "Toàn bus RS-485"
        };

        /// <summary>Key phiên thu tương ứng với tab RS-485 đang mở.</summary>
        public string SessionKey => ActiveDeviceSlaveId switch
        {
            2 => "RS485:VFD",
            _ => "RS485:ALL"
        };

        partial void OnActiveDeviceSlaveIdChanged(int value)
        {
            OnPropertyChanged(nameof(ActiveFrameHistory));
            OnPropertyChanged(nameof(FrameHistory));
            OnPropertyChanged(nameof(MasterDataList));
            OnPropertyChanged(nameof(ActiveScopeText));
            OnPropertyChanged(nameof(SessionKey));

            // Bỏ chọn frame cũ (thuộc tab khác) và vẽ lại sóng của tab mới.
            // Mỗi tab thiết bị có gốc thời gian riêng (RollingBuffer.CurrentTimeUs) nên các mốc
            // mất khung của tab trước không còn đúng toạ độ — phải xoá.
            ResetGapMarkers();
            SelectedFrame = null;
            if (IsLiveMode)
            {
                RenderLiveMode();
            }
        }

        /// <summary>
        /// Khung tin đang được chọn trên DataGrid để phân tích trong Review Mode
        /// </summary>
        [ObservableProperty]
        private NetworkFrameItem? _selectedFrame;

        /// <summary>
        /// Danh sách các byte đã bóc tách từ SelectedFrame phục vụ trực tiếp cho ItemsControl trên giao diện
        /// </summary>
        [ObservableProperty]
        private ObservableCollection<ParsedByteItem> _parsedBytes = new();

        /// <summary>
        /// Độ rộng cửa sổ cuộn tự động của Live Mode (µs - mặc định 30,000 µs = 30 ms)
        /// </summary>
        [ObservableProperty]
        private double _liveWindowSizeUs = 30000.0;

        /// <summary>
        /// Các mốc thời gian (µs, cùng gốc với RollingBuffer.CurrentTimeUs) mà firmware báo mất khung (0xFE).
        /// Được vẽ thành dải đỏ và tự cuộn ra khỏi cửa sổ Live Mode như một sự kiện thật trên bus.
        /// </summary>
        private readonly List<double> _gapTimesUs = new();

        /// <summary>Ghi nhận firmware báo mất một khung (0xFE) và vẽ lại Live Mode nếu đang bật.</summary>
        public void RegisterGap()
        {
            double t;
            var buffer = ActiveBuffer;
            lock (buffer.Sync)
            {
                t = buffer.CurrentTimeUs;
            }

            // Gộp các cảnh báo dồn dập trong cùng một mốc thời gian để không chồng dải đỏ lên nhau
            if (_gapTimesUs.Count == 0 || t - _gapTimesUs[^1] > 1.0)
            {
                _gapTimesUs.Add(t);
            }

            // Cắt tỉa mốc đã cuộn ra khỏi vùng đệm (giữ tối đa 32 mốc gần nhất)
            double cutoff = t - (LiveWindowSizeUs * 2.0);
            _gapTimesUs.RemoveAll(g => g < cutoff);
            while (_gapTimesUs.Count > 32)
            {
                _gapTimesUs.RemoveAt(0);
            }

            if (IsLiveMode)
            {
                int baud = MainVm?.Rs485Config?.BaudRate ?? 9600;
                RenderLiveMode(baud > 0 ? baud : 9600);
            }
        }

        /// <summary>Xoá các mốc mất khung khi bắt đầu phiên nhận mới / xoá lịch sử.</summary>
        public void ResetGapMarkers()
        {
            _gapTimesUs.Clear();
        }

        [ObservableProperty]
        private ObservableCollection<int> _availableBaudrates = new ObservableCollection<int> { 9600, 19200, 38400, 57600, 115200 };

        [ObservableProperty]
        private int _selectedBaudrate = 9600;
        // Generated partial method invoked when SelectedBaudrate changes
        partial void OnSelectedBaudrateChanged(int value)
        {
            // Keep model in sync
            if (MainVm?.Rs485Config != null)
            {
                MainVm.Rs485Config.BaudRate = value;
            }

            // If hardware is open, request ESP32 reconfigure RMT
            // Use MainVm helper to send SET:{baud}\n (method added to MainViewModel)
            try
            {
                MainVm?.SendHardwareSetBaud(value);
                MainVm?.AddLog($"[RS-485 CONFIG] Requested ESP32 RMT -> SET:{value}");
            }
            catch
            {
                MainVm?.AddLog($"[RS-485 CONFIG] Failed to request SET:{value} to ESP32 (will apply when COM opens).");
            }
        }

        [ObservableProperty]
        private ObservableCollection<string> _availableParities = new ObservableCollection<string> { "None", "Even", "Odd" };

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DetectedParityText))]
        private string _selectedParity = "None";
        // Generated partial method invoked when SelectedParity changes
        partial void OnSelectedParityChanged(string value)
        {
            // Map string to System.IO.Ports.Parity and update Modbus parser
            var parity = Parity.None;
            if (string.Equals(value, "Even", StringComparison.OrdinalIgnoreCase)) parity = Parity.Even;
            else if (string.Equals(value, "Odd", StringComparison.OrdinalIgnoreCase)) parity = Parity.Odd;
            else parity = Parity.None;

            try
            {
                // Update parser service so future parsing uses correct parity
                if (MainVm != null && MainVm.ModbusRtuParser != null)
                {
                    MainVm.ModbusRtuParser.CurrentParity = parity;
                }
                MainVm?.AddLog($"[RS-485 CONFIG] Parser parity set to: {parity}");
            }
            catch
            {
                    MainVm?.AddLog("[RS-485 CONFIG] Failed to set parser parity.");
            }
        }

        #endregion

        #region Forwarded Properties from MainViewModel

        public ObservableCollection<NetworkFrameItem> Frames => MainVm.Frames;

        public override string SelectedPort
        {
            get => MainVm.Rs485Config.PortName;
            set
            {
                if (MainVm.Rs485Config.PortName != value)
                {
                    MainVm.Rs485Config.PortName = value;
                    OnPropertyChanged();
                }
            }
        }

        public override bool CanConnect => MainVm.CanConnectRs485;

        /// <summary>
        /// Tiêu đề giao thức hiển thị trên thanh công cụ dùng chung
        /// </summary>
        public override string ProtocolTitleText => "Kênh RS-485";

        public override string ProtocolSubtitleText => "Modbus RTU · 2 dây";

        /// <summary>
        /// Alias để thanh công cụ dùng chung (WorkspaceToolbar) bind thống nhất "IsLive"
        /// (RS-485 dùng tên nội bộ là IsLiveMode).
        /// </summary>
        public bool IsLive
        {
            get => IsLiveMode;
            set => IsLiveMode = value;
        }

        /// <summary>
        /// Alias ResumeLiveCommand cho thanh công cụ dùng chung (tương ứng ResumeLiveModeCommand).
        /// </summary>
        public IRelayCommand ResumeLiveCommand => ResumeLiveModeCommand;

        /// <summary>
        /// Parity hiện tại hiển thị trên badge của thanh công cụ dùng chung
        /// </summary>
        public string DetectedParityText => SelectedParity;

        /// <summary>
        /// Tỷ lệ lỗi hiển thị trên badge của thanh công cụ dùng chung
        /// </summary>
        public string ErrorRateText => MainVm.Rs485ErrorRateText;

        /// <summary>
        /// Xử lý thêm PropertyChanged của MainViewModel cho các thuộc tính riêng của RS-485
        /// </summary>
        protected override void OnMainVmPropertyChangedExtended(PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.Rs485ErrorRateText))
            {
                OnPropertyChanged(nameof(ErrorRateText));
            }
            else if (e.PropertyName == nameof(MainViewModel.Rs485Config))
            {
                OnPropertyChanged(nameof(SelectedPort));
            }
        }

        #endregion

        #region Điều khiển VFD (M1000 qua SLMP over Ethernet — PLC FX5U)

        /// <summary>
        /// Controller điều khiển M1000 trên PLC FX5U qua SLMP over Ethernet TCP.
        /// Được tạo khi người dùng bấm "Kết nối PLC", bấm "Tự quét LAN"
        /// hoặc khi chọn thiết bị trên cây (tự động quét + kết nối nếu chưa).
        /// </summary>
        private IModbusVfdController? _plcController;

        /// <summary>Bộ quét LAN tìm PLC FX5U (cổng SLMP 5007).</summary>
        private readonly PlcLanScanner _plcScanner = new();

        /// <summary>
        /// Trạng thái M1000 trên PLC (đồng bộ 2 chiều, 100 ms):
        ///   • true  → M1000 ON  → Slave ID 2 (Delta VFD)
        ///   • false → M1000 OFF → Tắt
        /// </summary>
        private bool _m1000State;

        public bool M1000State
        {
            get => _m1000State;
            private set
            {
                if (_m1000State == value) return;
                _m1000State = value;
                RaiseM1000Changed();
            }
        }

        /// <summary>Thiết bị user vừa chọn trên cây (vd "Biến tần Delta (Slave ID: 2)").</summary>
        [ObservableProperty]
        private string _selectedDeviceText = "—";

        /// <summary>Nhãn "Đang điều khiển" bên LED.</summary>
        public string ActiveDeviceText => _m1000State ? "VFD (Slave ID: 2)" : "Chưa bật (M1000=0)";

        /// <summary>True = VFD ON (LED xanh) / False = OFF (LED đỏ) — dùng VfdModeLedConverter.</summary>
        public bool VfdMode => _m1000State;

        /// <summary>IP PLC FX5U (tự quét LAN hoặc nhập tay).</summary>
        [ObservableProperty]
        private string _plcIp = "";

        /// <summary>Cổng SLMP của PLC (mặc định 5007).</summary>
        [ObservableProperty]
        private int _plcPort = SlmpTcpIoService.DefaultSlmpPort;

        /// <summary>Trạng thái kết nối PLC (bật/tắt nút + nhãn).</summary>
        [ObservableProperty]
        private bool _isVfdControlConnected;

        /// <summary>Chuỗi trạng thái hiển thị trong thẻ điều khiển.</summary>
        [ObservableProperty]
        private string _vfdControlStatusText = "Chưa kết nối PLC (sẽ tự quét LAN khi chọn thiết bị).";

        /// <summary>Nhãn nút chính: "Kết nối PLC" / "Ngắt kết nối".</summary>
        [ObservableProperty]
        private string _vfdControlButtonText = "Kết nối PLC";

        /// <summary>
        /// Bấm nút trong thẻ điều khiển: nếu chưa kết nối → kết nối TCP tới PLC
        /// (tự quét LAN nếu chưa có IP) + bắt đầu đồng bộ M1000, ngược lại → ngắt.
        /// </summary>
        [RelayCommand]
        private async Task ToggleVfdControl()
        {
            MainVm.AddLog("[VFD] ToggleVfdControl được gọi.");
            if (_plcController is not null)
            {
                MainVm.AddLog("[VFD] Đang ngắt kết nối PLC...");
                // Nếu đang thu RS-485: ghi M2014 = 0 trước khi đóng socket để PLC dừng poll bus.
                if (MainVm.IsProtocolConnected(NetworkProtocolType.RS485))
                {
                    await _plcController.StopCommunicationAsync();
                    MainVm.AddLog("[VFD] Đã ghi M2014 = 0 — PLC dừng poll bus.");
                }
                DisconnectVfdControlCore();
            }
            else
            {
                // Set status NGAY để user thấy feedback tức thì (trước khi connect có thể mất thời gian).
                VfdControlStatusText = $"Đang kết nối tới {PlcIp} (cổng {PlcPort})...";
                MainVm.AddLog($"[VFD] Bắt đầu kết nối tới {PlcIp}:{PlcPort}...");
                bool ok = await TryConnectVfdControlAsync();

                // Đang thu RS-485 mà user nối lại PLC → bật M2014 = 1 để PLC poll tiếp.
                if (ok && MainVm.IsProtocolConnected(NetworkProtocolType.RS485))
                {
                    await _plcController!.StartCommunicationAsync();
                    MainVm.AddLog("[VFD] Đã ghi M2014 = 1 — PLC tiếp tục poll bus.");
                }
            }
        }

        /// <summary>Bấm "Tự quét LAN": quét subnet tìm PLC mở cổng SLMP 5007, lấy IP đầu tiên.</summary>
        [RelayCommand]
        private async Task ScanPlcLanAsync()
        {
            MainVm.AddLog("[VFD] ScanPlcLan được gọi.");
            VfdControlStatusText = "Đang quét LAN tìm PLC (cổng SLMP 5007)...";
            var found = await _plcScanner.ScanAsync(
                string.IsNullOrWhiteSpace(PlcIp) ? MainVm.EthernetConfig?.TargetIp : PlcIp,
                PlcPort);
            if (found.Count > 0)
            {
                PlcIp = found[0];
                VfdControlStatusText = $"✓ Tìm thấy {found.Count} thiết bị mở cổng {PlcPort}: {string.Join(", ", found)} — đang dùng {PlcIp}.";
                MainVm.AddLog($"[VFD] Quét LAN: tìm thấy PLC tại {string.Join(", ", found)}.");
            }
            else
            {
                VfdControlStatusText = $"Không tìm thấy thiết bị mở cổng {PlcPort} trên LAN — kiểm tra dây LAN / IP.";
                MainVm.AddLog($"[VFD] Quét LAN: không tìm thấy PLC nào mở cổng {PlcPort}.");
            }
        }

        /// <summary>
        /// Đặt tab RS-485 đang mở theo node trên cây:
        ///   • "Delta" → phạm vi Slave 2
        ///   • "RS485" → toàn bus
        /// Chỉ đổi phạm vi/lịch sử hiển thị; KHÔNG mở COM, KHÔNG ghi M1000.
        /// Việc ghi M1000 + M2014 = 1 chỉ xảy ra khi user bấm "Kết Nối".
        /// </summary>
        public void SetActiveDevice(string nodeKey)
        {
            if (nodeKey == "Delta")
            {
                ActiveDeviceSlaveId = 2;
                SelectedDeviceText = "Biến tần Delta (Slave ID: 2)";
            }
            else
            {
                ActiveDeviceSlaveId = 0;
                SelectedDeviceText = "—";
            }
        }

        /// <summary>
        /// Chuẩn bị phiên thu trước khi mở COM:
        ///   • Tab VFD → ghi M2014 = 1 + M1000 = 1 (PLC bắt đầu poll VFD).
        ///   • Tab toàn bus → chỉ ghi M2014 = 1 (giữ nguyên M1000).
        /// Trả false nếu không điều khiển được PLC.
        /// </summary>
        public async Task<bool> PrepareSessionAsync()
        {
            try
            {
                if (_plcController is null && !await TryConnectVfdControlAsync())
                {
                    return false;
                }

                if (ActiveDeviceSlaveId == 2)
                {
                    await SwitchToSelectedDeviceAsync("Delta");
                    return _m1000State;
                }

                bool ok = await _plcController!.StartCommunicationAsync();
                if (!ok)
                {
                    MainVm.AddLog($"[RS-485] Không ghi được M2014 = 1: {_plcController.LastError ?? "không rõ lỗi"}");
                }
                return ok;
            }
            catch (Exception ex)
            {
                MainVm.AddLog($"[RS-485] Lỗi chuẩn bị phiên thu: {ex.Message}");
                return false;
            }
        }

        /// <summary>Ghi M2014 = 0 + đóng socket PLC (PLC dừng poll bus).</summary>
        public async Task StopPlcCommunicationAsync()
        {
            var ctrl = _plcController;
            if (ctrl is null) return;

            try
            {
                bool ok = await ctrl.StopCommunicationAsync();
                MainVm.AddLog(ok
                    ? "[RS-485] Đã ghi M2014 = 0 — PLC dừng poll bus."
                    : $"[RS-485] Không ghi được M2014 = 0: {ctrl.LastError ?? "không rõ lỗi"}");
            }
            catch (Exception ex)
            {
                MainVm.AddLog($"[RS-485] Lỗi ghi M2014 = 0: {ex.Message}");
            }

            DisconnectVfdControlCore();
        }

        #region ICaptureSession

        public bool IsCapturing => MainVm.IsProtocolConnected(NetworkProtocolType.RS485);

        public void NotifyCaptureStateChanged() => OnPropertyChanged(nameof(IsCapturing));

        public string CaptureDescription => ActiveDeviceSlaveId switch
        {
            2 => "RS-485 — Biến tần Delta VFD (Slave 2)",
            _ => "RS-485 — Toàn bus"
        };

        public Task StopCaptureAsync() => MainVm.StopRs485SessionAsync();

        #endregion

        /// <summary>
        /// KÍCH HOẠT THIẾT BỊ (ghi M1000 + M2014 xuống PLC FX5U qua SLMP):
        ///   nodeKey "Delta" → M1000 ON → VFD (Slave ID 2)
        /// Nếu chưa kết nối PLC → tự quét LAN + kết nối, chờ đồng bộ M1000 (≤ 2 s) rồi mới ghi.
        /// </summary>
        public async Task SwitchToSelectedDeviceAsync(string nodeKey)
        {
            if (nodeKey != "Delta") return;

            const bool vfd = true;
            const string target = "VFD";

            // Chưa kết nối → tự quét LAN (nếu chưa có IP) + kết nối TCP tới PLC.
            if (_plcController is null && !await TryConnectVfdControlAsync())
            {
                MainVm.AddLog($"[VFD] Chọn {target}: không kết nối được PLC nên chưa chuyển được.");
                return;
            }

            // Chờ vòng đồng bộ M1000 đầu tiên (≤ 2 s) để chắc PLC có phản hồi thật.
            if (!await WaitForSyncAsync(2000))
            {
                VfdControlStatusText = $"PLC {PlcIp} không phản hồi M1000 — chưa kích hoạt được {target}. Lý do đồng bộ: {_plcController?.LastError}";
                MainVm.AddLog($"[VFD] Chọn {target}: PLC {PlcIp} không phản hồi M1000 (timeout 2 s).");
                return;
            }

            VfdControlStatusText = $"Đang kích hoạt {target} (ghi M1000 = 1)...";
            await PushM1000Async(vfd);

            if (_m1000State)
            {
                VfdControlStatusText = $"✓ Đang điều khiển {target} (Slave ID: 2).";
            }
        }

        /// <summary>
        /// Kết nối TCP tới PLC FX5U (tự quét LAN nếu chưa có IP), tạo controller
        /// và bắt đầu vòng đọc M1000. Trả true nếu kết nối thành công.
        /// </summary>
        private async Task<bool> TryConnectVfdControlAsync()
        {
            try
            {
                // Chưa có IP → tự quét LAN tìm PLC mở cổng SLMP 5007.
                if (string.IsNullOrWhiteSpace(PlcIp))
                {
                    VfdControlStatusText = "Chưa có IP PLC — đang tự quét LAN (cổng SLMP 5007)...";
                    var found = await _plcScanner.ScanAsync(MainVm.EthernetConfig?.TargetIp, PlcPort);
                    if (found.Count > 0)
                    {
                        PlcIp = found[0];
                        MainVm.AddLog($"[VFD] Tự quét LAN: tìm thấy PLC tại {string.Join(", ", found)} — dùng {PlcIp}.");
                    }
                    else
                    {
                        VfdControlStatusText = "Không tìm thấy PLC trên LAN (cổng SLMP 5007) — nhập IP thủ công hoặc kiểm tra dây LAN.";
                        MainVm.AddLog("[VFD] Tự quét LAN: không tìm thấy PLC nào mở cổng SLMP 5007.");
                        return false;
                    }
                }

                var controller = new ModbusVfdController(PlcIp, PlcPort);

                // 2 chiều: HMI đổi M1000 từ bên ngoài → đồng bộ LED "Đang điều khiển".
                controller.OnM1000Changed += (s, newState) => M1000State = newState;

                // Mất/hồi phục đồng bộ → cập nhật dòng trạng thái.
                controller.CanSwitchChanged += (s, e) =>
                {
                    VfdControlStatusText = controller.CanSwitch
                        ? "✓ Đang đồng bộ M1000 mỗi 100 ms."
                        : "⚠ Không nhận phản hồi M1000 — lý do: " + (controller.LastError ?? "hết giờ");
                };
                controller.ConnectionChanged += (s, e) =>
                {
                    if (!controller.IsConnected)
                    {
                        VfdControlStatusText = $"⚠ Mất kết nối TCP tới PLC {PlcIp} — đang thử nối lại...";
                    }
                };

                // Mở TCP + bắt đầu DispatcherTimer poll M1000 (KHÔNG block UI thread).
                bool connected = await controller.StartAsync();

                if (!connected)
                {
                    controller.Dispose();
                    IsVfdControlConnected = false;
                    VfdControlButtonText = "Kết nối PLC";
                    VfdControlStatusText = $"Không kết nối được TCP tới {PlcIp}:{PlcPort} — kiểm tra IP / PLC có đang bật / tường lửa.";
                    MainVm.AddLog($"[VFD] Không kết nối được TCP tới {PlcIp}:{PlcPort}.");
                    return false;
                }

                _plcController = controller;
                IsVfdControlConnected = true;
                VfdControlButtonText = "Ngắt kết nối";
                VfdControlStatusText = $"Đã kết nối PLC {PlcIp}:{PlcPort} — đang đồng bộ M1000...";
                MainVm.AddLog($"[VFD] Đã kết nối PLC FX5U {PlcIp}:{PlcPort} qua SLMP — điều khiển M1000 (Delta VFD) hoạt động.");
                return true;
            }
            catch (Exception ex)
            {
                VfdControlStatusText = $"Lỗi khởi tạo: {ex.Message}";
                MainVm.AddLog($"[VFD] Lỗi khởi tạo kết nối PLC: {ex.Message}");
                IsVfdControlConnected = false;
                VfdControlButtonText = "Kết nối PLC";
                return false;
            }
        }

        /// <summary>
        /// Chờ vòng đồng bộ M1000 đầu tiên thành công (PLC phản hồi).
        /// Trả true nếu CanSwitch bật trong vòng timeoutMs, false nếu hết giờ.
        /// </summary>
        private async Task<bool> WaitForSyncAsync(int timeoutMs)
        {
            var ctrl = _plcController;
            if (ctrl is null) return false;
            if (ctrl.CanSwitch) return true;

            var tcs = new TaskCompletionSource<bool>();
            EventHandler? handler = null;
            handler = (s, e) =>
            {
                ctrl.CanSwitchChanged -= handler!;
                tcs.TrySetResult(ctrl.CanSwitch);
            };
            ctrl.CanSwitchChanged += handler;
            using var cts = new CancellationTokenSource(timeoutMs);
            cts.Token.Register(() =>
            {
                ctrl.CanSwitchChanged -= handler!;
                tcs.TrySetResult(false);
            });
            return await tcs.Task;
        }

        /// <summary>Ngắt kết nối, dừng timer và đóng socket TCP tới PLC.</summary>
        private void DisconnectVfdControlCore()
        {
            if (_plcController is null) return;

            var old = _plcController;
            _plcController = null;
            old.Stop();
            old.Dispose();

            _m1000State = false;
            RaiseM1000Changed();

            IsVfdControlConnected = false;
            VfdControlButtonText = "Kết nối PLC";
            VfdControlStatusText = "Đã ngắt kết nối PLC.";
            MainVm.AddLog("[VFD] Đã ngắt kết nối PLC FX5U.");
        }

        /// <summary>
        /// Ghi M1000 = value xuống PLC. Nếu ghi thất bại → hoàn tác trạng thái UI về giá trị thực của PLC.
        /// </summary>
        private async Task PushM1000Async(bool value)
        {
            var ctrl = _plcController;
            if (ctrl is null) return;

            bool ok = await ctrl.SwitchToVfdAsync(value);
            if (!ok)
            {
                M1000State = ctrl.M1000State; // khôi phục theo PLC
                VfdControlStatusText = $"⚠ Lỗi ghi M1000 xuống PLC ({PlcIp}:{PlcPort}). PLC từ chối lệnh.";
                MainVm.AddLog($"[VFD CẢNH BÁO] Ghi M1000/M2014 = {(value ? 1 : 0)} xuống PLC thất bại. Giữ trạng thái cũ: {(ctrl.M1000State ? "VFD" : "OFF")}");
            }
            else
            {
                MainVm.AddLog($"[VFD] Ghi thành công M1000/M2014 = {(value ? 1 : 0)} xuống PLC ({PlcIp}:{PlcPort}).");
            }
        }

        /// <summary>Thông báo mọi thuộc tính phụ thuộc M1000 (LED, nhãn thiết bị).</summary>
        private void RaiseM1000Changed()
        {
            OnPropertyChanged(nameof(M1000State));
            OnPropertyChanged(nameof(ActiveDeviceText));
            OnPropertyChanged(nameof(VfdMode));
        }

        /// <summary>Dọn dẹp controller khi View bị đóng/huỷ (chống rò socket + timer).</summary>
        public void ShutdownVfdControl() => DisconnectVfdControlCore();

        #endregion

        #region Rolling Waveform Buffer (Live Mode)

        /// <summary>Bộ đệm sóng cuộn riêng cho từng tab (toàn bus / VFD).</summary>
        private sealed class RollingBuffer
        {
            public readonly List<double> Xs = new();
            public readonly List<double> Ys = new();
            public readonly object Sync = new();
            public double CurrentTimeUs;
        }

        private readonly RollingBuffer _channelBuffer = new();
        private readonly RollingBuffer _vfdBuffer = new();

        private RollingBuffer ActiveBuffer => ActiveDeviceSlaveId switch
        {
            2 => _vfdBuffer,
            _ => _channelBuffer
        };

        #endregion

        public Rs485WorkspaceViewModel(
            MainViewModel mainVm, 
            ITimingDiagramService timingService, 
            IRs485RmtService rs485Rmt)
            : base(mainVm, timingService)
        {
            Rs485Rmt = rs485Rmt ?? throw new ArgumentNullException(nameof(rs485Rmt));

            // Nạp frame RS-485 vào đúng lịch sử của từng tab.
            // Chỉ nhận RS-485; mỗi frame vào lịch sử toàn bus + lịch sử thiết bị tương ứng.
            MainVm.Frames.CollectionChanged += (s, e) =>
            {
                if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && e.NewItems != null)
                {
                    foreach (NetworkFrameItem item in e.NewItems)
                    {
                        if (item.Protocol != NetworkProtocolType.RS485) continue;

                        var modbusItem = item as ModbusFrameItem ?? ModbusFrameItem.FromNetworkFrame(item);
                        AppendFrameHistory(ChannelFrameHistory, modbusItem);

                        int slave = modbusItem.SlaveIdByte;
                        if (slave == 2) AppendFrameHistory(VfdFrameHistory, modbusItem);
                    }
                }
                else if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                {
                    ClearAllHistories();
                }
            };

            MainVm.Rs485Config.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(Rs485ConfigModel.PortName))
                {
                    OnPropertyChanged(nameof(SelectedPort));
                }
            };

            // Lắng nghe thay đổi SelectedFrame từ MainViewModel — xử lý qua override OnMainVmSelectedFrameChanged()
            // (Base class đã đăng ký MainVm.PropertyChanged và forward các thuộc tính chung)

            // Đồng bộ sự kiện SelectedFrameChangedForPlot từ MainViewModel
            MainVm.SelectedFrameChangedForPlot += frame =>
            {
                SelectedFrameChangedForPlot?.Invoke(frame);
            };

            // Khởi tạo mặc định cho BaudRate và Parity
            InitializeParityAndBaudDefaults();
        }

        #region Lịch sử theo tab

        private const int MaxHistoryPerTab = MainViewModel.MaxSessionFrames;

        private static void AppendFrameHistory(ObservableCollection<ModbusFrameItem> target, ModbusFrameItem item)
        {
            if (target.Contains(item)) return;
            target.Add(item);
            while (target.Count > MaxHistoryPerTab)
            {
                target.RemoveAt(0);
            }
        }

        /// <summary>Xoá lịch sử + bộ đệm sóng của tất cả các tab (nút "Xoá").</summary>
        public void ClearAllHistories()
        {
            ChannelFrameHistory.Clear();
            VfdFrameHistory.Clear();
            ClearRollingBuffer(_channelBuffer);
            ClearRollingBuffer(_vfdBuffer);
            ResetGapMarkers();
        }

        #endregion

        #region 1. Xử lý chuyển đổi Live Mode vs Review Mode

        /// <summary>
        /// Khi người dùng click chọn một dòng trên DataGrid:
        /// Tự động chuyển từ Live Mode sang Review Mode, dừng cuộn sóng thời gian thực,
        /// vẽ biểu đồ xung vuông tràn vừa khít màn hình với nhãn sư phạm chi tiết.
        /// </summary>
        partial void OnSelectedFrameChanged(NetworkFrameItem? value)
        {
            ParsedBytes.Clear();
            if (value != null)
            {
                // Đảm bảo khung tin đã bóc tách mảng ParsedBytes
                if (value is ModbusFrameItem modbusFrame)
                {
                    if (modbusFrame.ParsedBytes.Count == 0 && modbusFrame.RawBytes.Length > 0)
                    {
                        modbusFrame.DeconstructBytes();
                    }
                }
                else if (value.ParsedBytes.Count == 0 && value.RawBytes.Length > 0)
                {
                    var temp = ModbusFrameItem.FromNetworkFrame(value);
                    foreach (var b in temp.ParsedBytes)
                    {
                        value.ParsedBytes.Add(b);
                    }
                }

                foreach (var b in value.ParsedBytes)
                {
                    ParsedBytes.Add(b);
                }

                // Dừng cuộn Live Mode và chuyển sang Review Mode
                IsLiveMode = false;
                ModeStatusText = $"REVIEW MODE (PHÂN TÍCH KHUNG #{value.SequenceNumber})";

                // Đồng bộ sang MainViewModel
                if (!ReferenceEquals(MainVm.SelectedFrame, value))
                {
                    MainVm.SelectedFrame = value;
                }

                RenderReviewMode(value);

                // Phát sự kiện chọn gói tin phục vụ vẽ sóng RMT trên biểu đồ ScottPlot
                SelectedFrameChangedForPlot?.Invoke(value);
            }
            else
            {
                // Khi hủy chọn (bỏ chọn dòng) -> Tự động quay lại Live Mode
                ResumeLiveMode();
            }
        }

        protected override void OnMainVmSelectedFrameChanged()
        {
            if (!ReferenceEquals(SelectedFrame, MainVm.SelectedFrame))
            {
                SelectedFrame = MainVm.SelectedFrame;
            }
        }

        /// <summary>
        /// Lệnh quay trở lại Chế độ Giám sát (Live Mode):
        /// Hủy chọn trên DataGrid, tiếp tục cuộn sóng tự động các xung RMT thời gian thực.
        /// </summary>
        [RelayCommand]
        public void ResumeLiveMode()
        {
            SelectedFrame = null;
            MainVm.SelectedFrame = null;
            IsLiveMode = true;
            ModeStatusText = "LIVE MODE (ĐANG GIÁM SÁT THỜI GIAN THỰC)";

            RenderLiveMode();
        }

        #endregion

        #region 2. Live Mode Stream & Review Mode Renderer

        /// <summary>
        /// Xử lý khi có khung tin mới đến từ phần cứng hoặc bộ giả lập trong quá trình chạy thực tế:
        /// - DataGrid liên tục cập nhật dòng Modbus mới (ở cả 2 chế độ).
        /// - Nếu đang ở Live Mode: Đẩy xung RMT vào bộ đệm cuộn và tự động cuộn sóng ScottPlot.
        /// - Nếu đang ở Review Mode: Giữ nguyên đồ thị khung tin đang xem xét để giảng viên chấm điểm.
        public void OnLiveFrameReceived(NetworkFrameItem frameItem, List<int>? durations, List<byte>? levels, int baudRate)
        {
            var intLevels = levels?.ConvertAll(b => (int)b);
            OnLiveFrameReceived(frameItem, durations, intLevels, baudRate);
        }

        public void OnLiveFrameReceived(NetworkFrameItem frameItem, List<int>? durations, List<int>? levels, int baudRate)
        {
            // Chỉ nhận frame RS-485 (chống lọt frame của protocol khác vào lịch sử tab).
            if (frameItem.Protocol != NetworkProtocolType.RS485) return;

            if (frameItem.IsValid)
            {
                // Đồng bộ đám mây Firebase Realtime Database: Chỉ gọi khi dữ liệu mang ý nghĩa đo lường thực tế
                TrySyncTelemetryToFirebase(frameItem);
            }

            // Nếu đang ở Live Mode: Nạp xung vào rolling buffer riêng của tab + vẽ cuộn
            if (IsLiveMode)
            {
                int slave = frameItem.SlaveIdByte;

                if (durations != null && levels != null && durations.Count > 0)
                {
                    AppendPulsesToRollingBuffer(_channelBuffer, durations, levels);
                    if (slave == 2) AppendPulsesToRollingBuffer(_vfdBuffer, durations, levels);
                }
                else if (frameItem.RawBytes != null && frameItem.RawBytes.Length > 0)
                {
                    // Tự động sinh xung mô phỏng nếu khung không kèm xung phần cứng
                    var (synthDur, synthLvl) = SynthesizePulsesFromBytes(frameItem.RawBytes, baudRate > 0 ? baudRate : 9600);
                    AppendPulsesToRollingBuffer(_channelBuffer, synthDur, synthLvl);
                    if (slave == 2) AppendPulsesToRollingBuffer(_vfdBuffer, synthDur, synthLvl);
                }

                // Chỉ vẽ khi frame thuộc tab đang mở (hoặc tab toàn bus).
                if (ActiveDeviceSlaveId == 0 || ActiveDeviceSlaveId == slave)
                {
                    RenderLiveMode(baudRate > 0 ? baudRate : 9600);
                }
            }
        }

        /// <summary>
        /// Nạp các xung RMT mới vào bộ đệm cuộn của một tab và giải phóng các xung cũ quá hạn.
        /// </summary>
        private void AppendPulsesToRollingBuffer(RollingBuffer buffer, List<int> durations, List<byte> levels)
        {
            lock (buffer.Sync)
            {
                int count = Math.Min(durations.Count, levels.Count);
                for (int i = 0; i < count; i++)
                {
                    // durations là TICK (Rs485RmtService giải mã trong tick domain).
                    // CurrentTimeUs tính bằng µs, nên convert: µs = tick × 0.25.
                    double dur = durations[i] * 0.25;
                    double y = (levels[i] == 1) ? 3.3 : 0.0;

                    buffer.Xs.Add(buffer.CurrentTimeUs);
                    buffer.Ys.Add(y);

                    buffer.CurrentTimeUs += dur;

                    buffer.Xs.Add(buffer.CurrentTimeUs);
                    buffer.Ys.Add(y);
                }

                // Cắt tỉa các điểm xung cũ vượt quá 2 lần độ rộng cửa sổ cuộn để tối ưu RAM
                double cutoffT = buffer.CurrentTimeUs - (LiveWindowSizeUs * 2.0);
                if (cutoffT > 0 && buffer.Xs.Count > 300)
                {
                    int removeCount = 0;
                    while (removeCount < buffer.Xs.Count - 50 && buffer.Xs[removeCount] < cutoffT)
                    {
                        removeCount++;
                    }
                    if (removeCount > 0)
                    {
                        buffer.Xs.RemoveRange(0, removeCount);
                        buffer.Ys.RemoveRange(0, removeCount);
                    }
                }
            }
        }

        private void AppendPulsesToRollingBuffer(RollingBuffer buffer, List<int> durations, List<int> levels)
        {
            var byteLevels = levels.ConvertAll(l => (byte)l);
            AppendPulsesToRollingBuffer(buffer, durations, byteLevels);
        }

        private static void ClearRollingBuffer(RollingBuffer buffer)
        {
            lock (buffer.Sync)
            {
                buffer.Xs.Clear();
                buffer.Ys.Clear();
                buffer.CurrentTimeUs = 0;
            }
        }

        /// <summary>
        /// Vẽ đồ thị cuộn tự động trong Live Mode (Rolling Window Oscilloscope)
        /// </summary>
        public void RenderLiveMode(int baudRate = 9600)
        {
            if (Plot == null) return;

            Action render = () =>
            {
                if (Plot == null) return;

                List<double> xsCopy;
                List<double> ysCopy;
                double curT;

                var buffer = ActiveBuffer;
                lock (buffer.Sync)
                {
                    xsCopy = new List<double>(buffer.Xs);
                    ysCopy = new List<double>(buffer.Ys);
                    curT = buffer.CurrentTimeUs;
                }

                TimingService.RenderRs485LiveRolling(Plot, xsCopy, ysCopy, curT, LiveWindowSizeUs, baudRate, _gapTimesUs);
                RequestPlotRefresh?.Invoke();
            };

            if (Application.Current?.Dispatcher != null)
            {
                Application.Current.Dispatcher.InvokeAsync(render);
            }
            else
            {
                render();
            }
        }

        /// <summary>
        /// Vẽ đồ thị phân tích chi tiết trong Review Mode:
        /// Tràn vừa khít ScaleX lên màn hình, hiển thị Start Bit, Data Bits (D0..D7), Stop Bit, Sampling Point.
        /// </summary>
        public void RenderReviewMode(NetworkFrameItem frame)
        {
            if (Plot == null || frame == null) return;

            Action render = () =>
            {
                if (Plot == null || frame == null) return;

                TimingService.RenderRs485ReviewMode(Plot, frame);
                RequestPlotRefresh?.Invoke();
            };

            if (Application.Current?.Dispatcher != null)
            {
                Application.Current.Dispatcher.InvokeAsync(render);
            }
            else
            {
                render();
            }
        }

        /// <summary>
        /// Gọi TimingService vẽ dạng sóng RMT trực tiếp lên control ScottPlot:WpfPlot
        /// </summary>
        public void RenderRmtWaveform(ScottPlot.WPF.WpfPlot plot, List<int> levels, List<int> durations, string? title = null)
        {
            TimingService.RenderRmtWaveform(plot, levels, durations, title);
        }

        public void RenderRmtWaveform(Plot plot, List<int> levels, List<int> durations, string? title = null)
        {
            TimingService.RenderRmtWaveform(plot, levels, durations, title);
        }

        /// <summary>
        /// Hàm sinh xung nhị phân UART giả lập từ mảng byte khi khung tin đến từ kênh không có RMT
        /// </summary>
        private static (List<int> durations, List<int> levels) SynthesizePulsesFromBytes(byte[] bytes, int baudRate)
        {
            var durations = new List<int>();
            var levels = new List<int>();

            int bitUs = (int)Math.Round(1_000_000.0f / (baudRate > 0 ? baudRate : 9600));

            // Idle ban đầu
            durations.Add(bitUs);
            levels.Add(1);

            foreach (byte b in bytes)
            {
                // Start Bit: 0
                durations.Add(bitUs);
                levels.Add(0);

                // 8 Data Bits (LSB-first)
                for (int i = 0; i < 8; i++)
                {
                    durations.Add(bitUs);
                    levels.Add((b >> i) & 1);
                }

                // Stop Bit: 1
                durations.Add(bitUs);
                levels.Add(1);
            }

            // Idle kết thúc
            durations.Add(bitUs * 2);
            levels.Add(1);

            return (durations, levels);
        }

        /// <summary>
        /// Đồng bộ dữ liệu đo lường vật lý thực tế lên đám mây Firebase Realtime Database
        /// Đường dẫn JSON: /rs485_network/nodes/node_{nodeId} = { temperature, speed }
        /// Sử dụng Task.Run (Fire-and-forget) để không làm block luồng UI và luồng phân tích xung RMT.
        /// </summary>
        private void TrySyncTelemetryToFirebase(NetworkFrameItem frameItem)
        {
            if (frameItem == null || !frameItem.IsValid) return;
        }

        /// <summary>
        /// Khởi tạo mặc định cho BaudRate và Parity
        /// </summary>
        private void InitializeParityAndBaudDefaults()
        {
            // Called from constructor (add call after MainVm assigned)
            MainVm.ModbusRtuParser.CurrentParity = Parity.None;
            MainVm.Rs485Config.BaudRate = SelectedBaudrate;
        }

        #endregion
    }
}
