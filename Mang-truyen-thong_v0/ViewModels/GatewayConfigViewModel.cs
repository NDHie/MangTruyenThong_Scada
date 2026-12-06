using System;
using System.Collections.ObjectModel;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MangTruyenThong.Models;
using MangTruyenThong.Services;

namespace MangTruyenThong.ViewModels
{
    public sealed class GatewayRouteRow : ObservableObject
    {
        public byte TcpUnitId { get; set; } = 1;
        public byte RtuSlaveId { get; set; } = 1;
        public bool Enabled { get; set; } = true;
    }

    public sealed class GatewayAddressMapRow : ObservableObject
    {
        public byte SlaveEntryId { get; set; } = 1;
        public GwAreaType AreaType { get; set; } = GwAreaType.HoldingRegister;
        private ushort _protocolStart;
        public ushort ProtocolStart
        {
            get => _protocolStart;
            set
            {
                if (SetProperty(ref _protocolStart, value))
                    OnPropertyChanged(nameof(HexAddressDisplay));
            }
        }
        public ushort LogicalStart { get; set; }
        public ushort Count { get; set; } = 4;
        public GwAccessFlags AccessFlags { get; set; } = GwAccessFlags.ReadWrite;

        public string HexAddressDisplay => $"0x{ProtocolStart:X4}";
    }

    public sealed class GatewayPollRow : ObservableObject
    {
        public byte SlaveEntryId { get; set; } = 1;
        public byte FunctionCode { get; set; } = 0x03;
        private ushort _deviceStart;
        public ushort DeviceStart
        {
            get => _deviceStart;
            set
            {
                if (SetProperty(ref _deviceStart, value))
                    OnPropertyChanged(nameof(HexRangeDisplay));
            }
        }
        public ushort LogicalStart { get; set; }
        private ushort _count = 5;
        public ushort Count
        {
            get => _count;
            set
            {
                if (SetProperty(ref _count, value))
                    OnPropertyChanged(nameof(HexRangeDisplay));
            }
        }
        public ushort PeriodMs { get; set; } = 100;
        public bool AllowBatch { get; set; } = true;
        public bool InitOnly { get; set; }
        public bool Enabled { get; set; } = true;

        public string HexRangeDisplay => Count > 1
            ? $"0x{DeviceStart:X4}..0x{(ushort)(DeviceStart + Count - 1):X4}"
            : $"0x{DeviceStart:X4}";
    }

    public readonly record struct GwParityOption(byte Value, string Name);

    /// <summary>
    /// ViewModel cấu hình ESP32 Industrial Protocol Gateway qua UART0 (GWCP / GWCF V1 &amp; V2).
    /// </summary>
    public partial class GatewayConfigViewModel : ObservableObject, IDisposable
    {
        private readonly GatewayConfigTransportService _transport = new();
        private readonly string _jsonConfigPath = GatewayConfigJsonStore.GetDefaultFilePath();
        private bool _canAutoSaveJson = true;
        private bool _disposed;

        public GatewayConfigTransportService Transport => _transport;
        public EthernetSnifferViewModel? SnifferVm { get; set; }
        public GatewayDiagnosticsViewModel DiagnosticsVm { get; }

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(PingCommand))]
        [NotifyCanExecuteChangedFor(nameof(ReadConfigCommand))]
        [NotifyCanExecuteChangedFor(nameof(UploadAndCommitCommand))]
        private bool _isReplayLocked;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsGatewaySubTabSelected))]
        [NotifyPropertyChangedFor(nameof(IsSnifferSubTabSelected))]
        [NotifyPropertyChangedFor(nameof(IsDiagnosticsSubTabSelected))]
        private int _activeSubTabIndex;

        public bool IsGatewaySubTabSelected => ActiveSubTabIndex == 0;
        public bool IsSnifferSubTabSelected => ActiveSubTabIndex == 1;
        public bool IsDiagnosticsSubTabSelected => ActiveSubTabIndex == 2;

        [RelayCommand]
        private void SelectGatewaySubTab() => ActiveSubTabIndex = 0;

        [RelayCommand]
        private void SelectSnifferSubTab() => ActiveSubTabIndex = 1;

        [RelayCommand]
        private void SelectDiagnosticsSubTab() => ActiveSubTabIndex = 2;

        public ObservableCollection<string> AvailablePorts { get; } = new();
        public ObservableCollection<GatewayRouteRow> Routes { get; } = new();
        public ObservableCollection<GatewayAddressMapRow> AddressMaps { get; } = new();
        public ObservableCollection<GatewayPollRow> Polls { get; } = new();
        public ObservableCollection<string> Logs { get; } = new();

        public int[] AvailableGwcpBaudrates { get; } = new int[] { 57600, 115200 };
        public uint[] AvailableBaudrates { get; } = new uint[] { 9600, 19200, 38400, 57600, 115200 };
        public GwParityOption[] AvailableParities { get; } = new[]
        {
            // Khớp chính xác ModbusRtuMaster.cpp: 0=None, 1=Even (SERIAL_8E1/2), 2=Odd (SERIAL_8O1/2)
            new GwParityOption(0, "None"),
            new GwParityOption(1, "Even"),
            new GwParityOption(2, "Odd")
        };
        public byte[] AvailableStopBits { get; } = new byte[] { 1, 2 };
        public GwAreaType[] AvailableAreaTypes { get; } = new[] { GwAreaType.HoldingRegister, GwAreaType.InputRegister, GwAreaType.Coil, GwAreaType.DiscreteInput };
        public GwAccessFlags[] AvailableAccessFlags { get; } = new[] { GwAccessFlags.Read, GwAccessFlags.Write, GwAccessFlags.ReadWrite };
        public GwPollingMode[] AvailablePollingModes { get; } = new[] { GwPollingMode.Adaptive, GwPollingMode.Contiguous, GwPollingMode.Individual };

        [ObservableProperty]
        private int _gwcpBaud = GatewayConfigTransportService.DefaultBaudRate;

        [ObservableProperty]
        private GwPollingMode _policyPollingMode = GwPollingMode.Adaptive;

        [ObservableProperty]
        private byte _policyMaxConsecutiveWrites = 3;

        [ObservableProperty]
        private ushort _policyMaxReadWaitMs = 200;

        [ObservableProperty]
        private uint _policyTcpIdleTimeoutMs = 10000;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(PingCommand))]
        [NotifyCanExecuteChangedFor(nameof(ReadConfigCommand))]
        [NotifyCanExecuteChangedFor(nameof(UploadAndCommitCommand))]
        private string? _selectedPort;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(PingCommand))]
        [NotifyCanExecuteChangedFor(nameof(ReadConfigCommand))]
        [NotifyCanExecuteChangedFor(nameof(UploadAndCommitCommand))]
        private bool _isBusy;

        [ObservableProperty]
        private int _uploadProgress;

        [ObservableProperty]
        private string _statusText = "Sẵn sàng cấu hình ESP32 Gateway qua UART0 (57600 8N1).";

        // --- Ethernet W5500 ---
        [ObservableProperty] private string _ethIp = "192.168.3.80";
        [ObservableProperty] private string _ethSubnet = "255.255.255.0";
        [ObservableProperty] private string _ethGateway = "192.168.3.1";
        [ObservableProperty] private ushort _tcpListenPort = 502;
        [ObservableProperty] private byte _tcpMaxClients = 2;

        // --- RS-485 Master ---
        [ObservableProperty] private uint _rs485Baud = 9600;
        [ObservableProperty] private byte _rs485Parity = 1; // Theo ESP32 ModbusRtuMaster.cpp: 0=None, 1=Even, 2=Odd
        [ObservableProperty] private byte _rs485StopBits = 1; // 1 hoặc 2
        [ObservableProperty] private ushort _rtuTimeoutMs = 500;
        [ObservableProperty] private byte _rtuRetryLimit = 2;

        public byte[]? LastReadbackBackupBytes { get; private set; }

        public GatewayConfigViewModel()
        {
            DiagnosticsVm = new GatewayDiagnosticsViewModel(this, _transport);
            RefreshPorts();
            LoadInitialProfile();
        }

        private void LoadInitialProfile()
        {
            var profile = GatewayConfigJsonStore.LoadOrCreateDefault(
                _jsonConfigPath,
                out bool loadedFromFile,
                out string? errorMessage);

            ApplyJsonProfileToUi(profile, applySerialPort: true);

            if (loadedFromFile)
            {
                _canAutoSaveJson = true;
                AddLog($"[CẤU HÌNH] Đã nạp cấu hình động từ {_jsonConfigPath}");
                StatusText = $"Đã nạp cấu hình từ gateway_config.json ({EthIp}:{TcpListenPort} ↔ RS-485 {Rs485Baud}).";
            }
            else if (errorMessage != null)
            {
                _canAutoSaveJson = false;
                AddLog($"[CẢNH BÁO] Lỗi đọc {_jsonConfigPath}: {errorMessage}. Tạm dùng cấu hình mặc định.");
            }
            else
            {
                _canAutoSaveJson = true;
                AddLog($"[CẤU HÌNH] Đã tạo tệp cấu hình động mặc định tại {_jsonConfigPath}");
                StatusText = "Đã khởi tạo cấu hình mặc định (gateway_config.json).";
            }
        }

        [RelayCommand]
        private void RefreshPorts()
        {
            string? prev = SelectedPort;
            AvailablePorts.Clear();
            foreach (var p in SerialPort.GetPortNames().OrderBy(x => x))
            {
                AvailablePorts.Add(p);
            }
            SelectedPort = prev != null && AvailablePorts.Contains(prev)
                ? prev
                : AvailablePorts.FirstOrDefault();
        }

        [RelayCommand]
        private void LoadSaBanDefault()
        {
            ApplyDocumentToUi(GwConfigurationDocument.CreateStandardVfdSaBan());
            SaveCurrentProfileToJson();
            AddLog("[UI] Đã nạp cấu hình chuẩn Sa Bàn (VFD Slave 2: 0x2000..0x2002 + 0x2100..0x2104 Cyclic + 0x0109..0x010F InitOnly) và lưu JSON.");
            StatusText = "Đã nạp cấu hình chuẩn Sa Bàn — sẵn sàng Nạp & Commit xuống Gateway.";
        }

        [RelayCommand]
        private void AddRoute()
        {
            byte nextUnit = (byte)(Routes.Count + 1);
            Routes.Add(new GatewayRouteRow { TcpUnitId = nextUnit, RtuSlaveId = nextUnit, Enabled = true });
        }

        [RelayCommand]
        private void AddAddressMap()
        {
            AddressMaps.Add(new GatewayAddressMapRow
            {
                SlaveEntryId = 1,
                AreaType = GwAreaType.HoldingRegister,
                ProtocolStart = 0,
                LogicalStart = 0,
                Count = 4,
                AccessFlags = GwAccessFlags.ReadWrite
            });
        }

        [RelayCommand]
        private void AddPoll()
        {
            Polls.Add(new GatewayPollRow
            {
                SlaveEntryId = 1,
                FunctionCode = 0x03,
                DeviceStart = 0,
                LogicalStart = 0,
                Count = 4,
                PeriodMs = 100,
                Enabled = true
            });
        }

        private bool CanExecuteSerialOp() => !IsBusy && !IsReplayLocked && !string.IsNullOrWhiteSpace(SelectedPort);

        [RelayCommand(CanExecute = nameof(CanExecuteSerialOp))]
        private async Task PingAsync()
        {
            if (string.IsNullOrWhiteSpace(SelectedPort)) return;
            IsBusy = true;
            StatusText = $"Đang PING {SelectedPort} ({GwcpBaud} 8N1)...";
            try
            {
                await _transport.PingAsync(SelectedPort, GwcpBaud);
                var st = await _transport.GetStatusAsync(SelectedPort, GwcpBaud);
                StatusText = $"PING OK ({SelectedPort}) — Uploading={st.Uploading}, Validated={st.Validated}, Restart={st.RestartRequested}";
                AddLog($"[UART0] {StatusText}");
            }
            catch (Exception ex)
            {
                StatusText = $"Lỗi PING: {ex.Message}";
                AddLog($"[LỖI UART0] {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanExecuteSerialOp))]
        private async Task ReadConfigAsync()
        {
            if (string.IsNullOrWhiteSpace(SelectedPort)) return;
            IsBusy = true;
            StatusText = $"Đang đọc cấu hình NVS từ {SelectedPort}...";
            try
            {
                byte[] image = await _transport.ReadConfigImageAsync(SelectedPort, AddLog, GwcpBaud);
                LastReadbackBackupBytes = image;
                var doc = GatewayConfigCodec.Decode(image);
                ApplyDocumentToUi(doc);
                SaveCurrentProfileToJson();
                StatusText = $"Đã đọc thành công {image.Length} byte cấu hình từ Gateway.";
            }
            catch (Exception ex)
            {
                StatusText = $"Lỗi đọc cấu hình: {ex.Message}";
                AddLog($"[LỖI UART0] {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanExecuteSerialOp))]
        private async Task UploadAndCommitAsync()
        {
            if (string.IsNullOrWhiteSpace(SelectedPort)) return;
            IsBusy = true;
            UploadProgress = 0;
            StatusText = $"Đang đóng gói cấu hình & nạp xuống {SelectedPort}...";
            try
            {
                var doc = BuildDocumentFromUi();
                var validationErrors = GatewayConfigCodec.ValidateDocument(doc);
                if (validationErrors.Count > 0)
                {
                    string summary = string.Join("; ", validationErrors);
                    StatusText = $"Cấu hình không hợp lệ: {summary}";
                    AddLog($"[KIỂM TRA LỖI] {summary}");
                    return;
                }

                SaveCurrentProfileToJson();
                byte[] image = GatewayConfigCodec.Encode(doc);
                AddLog($"[CẤU HÌNH] Đóng gói thành công {image.Length} bytes.");

                var progress = new Progress<int>(p => UploadProgress = p);
                var commit = await _transport.UploadAndCommitAsync(SelectedPort, image, progress, AddLog, GwcpBaud);

                UploadProgress = 100;
                StatusText = $"Nạp & Commit thành công (Slot={commit.Slot}, Gen={commit.Generation}). Gateway đang reboot!";
            }
            catch (Exception ex)
            {
                StatusText = $"Lỗi nạp cấu hình: {ex.Message}";
                AddLog($"[LỖI UART0] {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        public GwConfigurationDocument BuildDocumentFromUi()
            => GatewayConfigJsonStore.ToDocument(BuildProfileFromUi());

        private GatewayConfigJsonProfile BuildProfileFromUi()
        {
            var profile = new GatewayConfigJsonProfile
            {
                Uart0Port = SelectedPort,
                Uart0Baud = GwcpBaud,
                EthIp = EthIp,
                EthSubnet = EthSubnet,
                EthGateway = EthGateway,
                TcpListenPort = TcpListenPort,
                TcpMaxClients = Math.Clamp(TcpMaxClients, (byte)1, (byte)4),
                Rs485Baud = Rs485Baud,
                Rs485Parity = GatewayConfigJsonStore.FormatParity(Rs485Parity),
                Rs485StopBits = (byte)(Rs485StopBits == 2 ? 2 : 1),
                RtuTimeoutMs = RtuTimeoutMs,
                RtuRetryLimit = RtuRetryLimit,
                PollingMode = PolicyPollingMode,
                MaxConsecutiveWrites = Math.Clamp(PolicyMaxConsecutiveWrites, (byte)1, (byte)32),
                MaxReadWaitMs = Math.Clamp(PolicyMaxReadWaitMs, (ushort)1, (ushort)60000),
                TcpIdleTimeoutMs = Math.Clamp(PolicyTcpIdleTimeoutMs, 1000u, 600000u)
            };

            foreach (var r in Routes)
            {
                profile.Routes.Add(new GatewayJsonRoute
                {
                    TcpUnitId = r.TcpUnitId,
                    RtuSlaveId = r.RtuSlaveId,
                    Enabled = r.Enabled
                });
            }

            foreach (var m in AddressMaps)
            {
                profile.AddressMaps.Add(new GatewayJsonAddressMap
                {
                    SlaveEntryId = m.SlaveEntryId,
                    AreaType = m.AreaType,
                    ProtocolStart = m.ProtocolStart,
                    LogicalStart = m.LogicalStart,
                    Count = m.Count,
                    AccessFlags = m.AccessFlags
                });
            }

            foreach (var p in Polls)
            {
                profile.Polls.Add(new GatewayJsonPoll
                {
                    SlaveEntryId = p.SlaveEntryId,
                    FunctionCode = p.FunctionCode,
                    DeviceStart = p.DeviceStart,
                    LogicalStart = p.LogicalStart,
                    Count = p.Count,
                    PeriodMs = p.PeriodMs,
                    AllowBatch = p.AllowBatch,
                    InitOnly = p.InitOnly,
                    Enabled = p.Enabled
                });
            }

            return profile;
        }

        private void ApplyJsonProfileToUi(GatewayConfigJsonProfile profile, bool applySerialPort)
        {
            if (applySerialPort)
            {
                if (AvailableGwcpBaudrates.Contains(profile.Uart0Baud))
                    GwcpBaud = profile.Uart0Baud;
                if (!string.IsNullOrWhiteSpace(profile.Uart0Port) && AvailablePorts.Contains(profile.Uart0Port))
                    SelectedPort = profile.Uart0Port;
            }

            EthIp = string.IsNullOrWhiteSpace(profile.EthIp) ? "192.168.3.80" : profile.EthIp.Trim();
            EthSubnet = string.IsNullOrWhiteSpace(profile.EthSubnet) ? "255.255.255.0" : profile.EthSubnet.Trim();
            EthGateway = string.IsNullOrWhiteSpace(profile.EthGateway) ? "192.168.3.1" : profile.EthGateway.Trim();
            TcpListenPort = profile.TcpListenPort;
            TcpMaxClients = Math.Clamp(profile.TcpMaxClients, (byte)1, (byte)4);

            Rs485Baud = profile.Rs485Baud > 0 ? profile.Rs485Baud : 9600;
            Rs485Parity = GatewayConfigJsonStore.ParseParity(profile.Rs485Parity);
            Rs485StopBits = (byte)(profile.Rs485StopBits == 2 ? 2 : 1);
            RtuTimeoutMs = profile.RtuTimeoutMs;
            RtuRetryLimit = profile.RtuRetryLimit;

            PolicyPollingMode = profile.PollingMode;
            PolicyMaxConsecutiveWrites = Math.Clamp(profile.MaxConsecutiveWrites, (byte)1, (byte)32);
            PolicyMaxReadWaitMs = Math.Clamp(profile.MaxReadWaitMs, (ushort)1, (ushort)60000);
            PolicyTcpIdleTimeoutMs = Math.Clamp(profile.TcpIdleTimeoutMs, 1000u, 600000u);

            Routes.Clear();
            foreach (var r in profile.Routes)
            {
                Routes.Add(new GatewayRouteRow
                {
                    TcpUnitId = r.TcpUnitId,
                    RtuSlaveId = r.RtuSlaveId,
                    Enabled = r.Enabled
                });
            }

            AddressMaps.Clear();
            foreach (var m in profile.AddressMaps)
            {
                AddressMaps.Add(new GatewayAddressMapRow
                {
                    SlaveEntryId = m.SlaveEntryId,
                    AreaType = m.AreaType,
                    ProtocolStart = m.ProtocolStart,
                    LogicalStart = m.LogicalStart,
                    Count = m.Count,
                    AccessFlags = m.AccessFlags
                });
            }

            Polls.Clear();
            foreach (var p in profile.Polls)
            {
                Polls.Add(new GatewayPollRow
                {
                    SlaveEntryId = p.SlaveEntryId,
                    FunctionCode = p.FunctionCode,
                    DeviceStart = p.DeviceStart,
                    LogicalStart = p.LogicalStart,
                    Count = p.Count,
                    PeriodMs = p.PeriodMs,
                    AllowBatch = p.AllowBatch,
                    InitOnly = p.InitOnly,
                    Enabled = p.Enabled
                });
            }
        }

        private void SaveCurrentProfileToJson()
        {
            try
            {
                GatewayConfigJsonStore.Save(_jsonConfigPath, BuildProfileFromUi());
                _canAutoSaveJson = true;
            }
            catch (Exception ex)
            {
                AddLog($"[CẢNH BÁO] Không lưu được JSON cấu hình: {ex.Message}");
            }
        }

        private void ApplyDocumentToUi(GwConfigurationDocument doc)
        {
            var eth = doc.Ports.FirstOrDefault(p => p.Type == GwPortType.Ethernet);
            if (eth != null)
            {
                EthIp = new IPAddress(eth.Ip).ToString();
                EthSubnet = new IPAddress(eth.Subnet).ToString();
                EthGateway = new IPAddress(eth.Gateway).ToString();
            }

            var rs = doc.Ports.FirstOrDefault(p => p.Type == GwPortType.Rs485);
            if (rs != null)
            {
                Rs485Baud = rs.Baud;
                Rs485Parity = (byte)(rs.Parity <= 2 ? rs.Parity : 0);
                Rs485StopBits = (byte)(rs.StopBits == 2 ? 2 : 1);
            }

            var tcpEp = doc.Endpoints.FirstOrDefault(e => e.ProtocolRole == GwProtocolRole.ModbusTcpServer);
            if (tcpEp != null)
            {
                TcpListenPort = tcpEp.TcpListenPort;
                TcpMaxClients = tcpEp.TcpMaxClients;
            }

            var rtuEp = doc.Endpoints.FirstOrDefault(e => e.ProtocolRole == GwProtocolRole.ModbusRtuMaster);
            if (rtuEp != null)
            {
                RtuTimeoutMs = rtuEp.RtuResponseTimeoutMs;
                RtuRetryLimit = rtuEp.RtuRetryLimit;
            }

            Routes.Clear();
            foreach (var rt in doc.Routes)
            {
                var slave = doc.Slaves.FirstOrDefault(s => s.EntryId == rt.RtuSlaveEntryId);
                Routes.Add(new GatewayRouteRow
                {
                    TcpUnitId = rt.TcpUnitId,
                    RtuSlaveId = slave?.SlaveId ?? rt.TcpUnitId,
                    Enabled = slave == null || slave.Enabled != 0
                });
            }

            AddressMaps.Clear();
            foreach (var m in doc.AddressMaps)
            {
                AddressMaps.Add(new GatewayAddressMapRow
                {
                    SlaveEntryId = m.MemoryId,
                    AreaType = m.AreaType,
                    ProtocolStart = m.ProtocolStart,
                    LogicalStart = m.LogicalStart,
                    Count = m.Count,
                    AccessFlags = m.AccessFlags
                });
            }

            if (doc.RuntimePolicy != null)
            {
                PolicyPollingMode = doc.RuntimePolicy.PollingMode;
                PolicyMaxConsecutiveWrites = doc.RuntimePolicy.MaxConsecutiveWrites;
                PolicyMaxReadWaitMs = doc.RuntimePolicy.MaxReadWaitMs;
                PolicyTcpIdleTimeoutMs = doc.RuntimePolicy.TcpIdleTimeoutMs;
            }
            else
            {
                PolicyPollingMode = GwPollingMode.Adaptive;
            }

            Polls.Clear();
            foreach (var p in doc.Polls)
            {
                Polls.Add(new GatewayPollRow
                {
                    SlaveEntryId = p.RtuSlaveEntryId,
                    FunctionCode = p.FunctionCode,
                    DeviceStart = p.DeviceStart,
                    LogicalStart = p.LogicalStart,
                    Count = p.Count,
                    PeriodMs = p.PeriodMs,
                    AllowBatch = (p.PolicyFlags & GwPollPolicyFlags.NoBatch) == 0,
                    InitOnly = (p.PolicyFlags & GwPollPolicyFlags.InitOnly) != 0,
                    Enabled = p.Enabled != 0
                });
            }
        }

        private void AddLog(string msg)
        {
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                Logs.Insert(0, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}");
                while (Logs.Count > 200) Logs.RemoveAt(Logs.Count - 1);
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            if (_canAutoSaveJson) SaveCurrentProfileToJson();
            _disposed = true;
            DiagnosticsVm.Dispose();
            _transport.Dispose();
        }
    }
}
