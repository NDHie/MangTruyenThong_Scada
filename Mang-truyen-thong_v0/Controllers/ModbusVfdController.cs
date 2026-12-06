using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace MangTruyenThong.Controllers
{
    /// <summary>
    /// Controller điều khiển bit VFD trên PLC FX5U qua SLMP (3E binary) over Ethernet TCP (port 5007):
    /// - M2014 = CÔNG TẮC START toàn bộ giao tiếp truyền thông:
    ///   ghi 1 khi bắt đầu phiên thu, ghi 0 khi ngắt kết nối (PLC dừng poll bus).
    /// - M1000 = bật/tắt chọn biến tần Delta VFD — đọc M1000 (bit-unit) mỗi 100 ms để đồng bộ 2 chiều.
    /// - Tự reconnect khi mất kết nối TCP.
    /// </summary>
    public class ModbusVfdController : IModbusVfdController
    {
        // ---- SLMP device addresses ----
        private const int M1000Address = 1000;   // 0x03E8 — bật/tắt VFD
        private const int M2014Address = 2014;   // 0x07DE — công tắc START giao tiếp

        private readonly SlmpTcpIoService _io;
        private readonly DispatcherTimer _syncTimer;
        private readonly int _syncIntervalMs;
        private volatile bool _disposed;
        private bool _readInFlight;
        private bool _canSwitch;
        private bool _isConnected;

        /// <summary>Trạng thái M1000 hiện tại của PLC (true = VFD ON / false = OFF).</summary>
        public bool M1000State { get; private set; }

        /// <summary>IP PLC đang kết nối ("—" nếu chưa kết nối).</summary>
        public string ConnectedIp => _io.IsConnected ? _io.PeerIp : "—";

        /// <summary>Mô tả lỗi SLMP cuối (null nếu OK) — dùng để hiển thị/log khi lệnh bị từ chối.</summary>
        public string? LastError => _io.LastError;

        /// <summary>Mã End Code SLMP cuối (null nếu OK).</summary>
        public ushort? LastErrorCode => _io.LastErrorCode;

        /// <summary>True nếu đang đồng bộ thành công (PLC phản hồi M1000).</summary>
        public bool CanSwitch
        {
            get => _canSwitch;
            private set
            {
                if (_canSwitch == value) return;
                _canSwitch = value;
                CanSwitchChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>True nếu socket TCP đang kết nối tới PLC.</summary>
        public bool IsConnected
        {
            get => _isConnected;
            private set
            {
                if (_isConnected == value) return;
                _isConnected = value;
                ConnectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>Phát ra khi M1000 thay đổi (do user thao tác hoặc HMI đổi từ bên ngoài).</summary>
        public event EventHandler<bool>? OnM1000Changed;

        /// <summary>Phát ra khi khả năng chuyển đổi thay đổi (read timeout / hồi phục).</summary>
        public event EventHandler? CanSwitchChanged;

        /// <summary>Phát ra khi trạng thái kết nối TCP thay đổi.</summary>
        public event EventHandler? ConnectionChanged;

        public ModbusVfdController(
            string ipAddress,
            int port = SlmpTcpIoService.DefaultSlmpPort,
            int syncIntervalMs = 100,
            int timeoutMs = 2000)
        {
            if (string.IsNullOrWhiteSpace(ipAddress))
                throw new ArgumentException("Phải truyền IP PLC.", nameof(ipAddress));

            _syncIntervalMs = Math.Max(50, syncIntervalMs);
            _io = new SlmpTcpIoService(ipAddress, port, timeoutMs);

            _syncTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(_syncIntervalMs)
            };
            _syncTimer.Tick += async (s, e) =>
            {
                try { await PollM1000Async(); }
                catch (Exception ex) { Debug.WriteLine($"[ModbusVfdController] Poll lỗi: {ex.Message}"); }
            };
        }

        /// <summary>Mở kết nối TCP tới PLC + bắt đầu vòng đọc đồng bộ M1000 (KHÔNG ghi M2014 — chỉ ghi khi user bấm).</summary>
        public void Start()
        {
            IsConnected = _io.ConnectAsync().GetAwaiter().GetResult();
            _syncTimer.Start();
        }

        /// <summary>Mở kết nối TCP (không block UI) + bắt đầu vòng đọc M1000. Trả true nếu thành công.</summary>
        public async Task<bool> StartAsync()
        {
            IsConnected = await _io.ConnectAsync();
            _syncTimer.Start();
            return IsConnected;
        }

        /// <summary>Dừng vòng đọc đồng bộ (không đóng socket — để Dispose).</summary>
        public void Stop()
        {
            _syncTimer.Stop();
        }

        private async Task PollM1000Async()
        {
            if (_readInFlight || _disposed) return;
            _readInFlight = true;
            try
            {
                bool[]? bits = await Task.Run(() => _io.ReadBits(SlmpTcpIoService.DevCodeM, M1000Address, 1));
                if (bits is { Length: > 0 })
                {
                    if (!IsConnected) IsConnected = true;
                    bool newState = bits[0];
                    if (M1000State != newState)
                    {
                        M1000State = newState;
                        OnM1000Changed?.Invoke(this, newState);
                    }
                    CanSwitch = true;
                }
                else
                {
                    bool reconnected = _io.IsConnected || await _io.ConnectAsync();
                    IsConnected = reconnected;
                    CanSwitch = false;
                    if (!reconnected && _io.LastConnectError != null)
                        Debug.WriteLine($"[ModbusVfdController] Reconnect lỗi: {_io.LastConnectError}");
                }
            }
            finally
            {
                _readInFlight = false;
            }
        }

        /// <summary>
        /// Kích hoạt hoặc tắt chọn VFD: ghi M2014 = 1 (CÔNG TẮC START giao tiếp) + M1000 = vfd (bit-unit).
        /// </summary>
        public async Task<bool> SwitchToVfdAsync(bool vfd)
        {
            if (_disposed) return false;

            bool okM2014 = await Task.Run(() => _io.WriteBit(SlmpTcpIoService.DevCodeM, M2014Address, true));
            bool okM1000 = await Task.Run(() => _io.WriteBit(SlmpTcpIoService.DevCodeM, M1000Address, vfd));

            if (okM2014 && okM1000)
            {
                if (M1000State != vfd)
                {
                    M1000State = vfd;
                    OnM1000Changed?.Invoke(this, vfd);
                }
                CanSwitch = true;
                return true;
            }

            Debug.WriteLine(
                $"[ModbusVfdController] Switch VFD={(vfd ? "ON" : "OFF")} thất bại: M2014={okM2014}, M1000={okM1000}. {_io.LastError ?? "(không có lỗi SLMP)"}");
            return false;
        }

        /// <summary>Chỉ ghi M2014 = 1 (START giao tiếp) — dùng cho chế độ quan sát toàn bus.</summary>
        public async Task<bool> StartCommunicationAsync()
        {
            if (_disposed) return false;
            return await Task.Run(() => _io.WriteBit(SlmpTcpIoService.DevCodeM, M2014Address, true));
        }

        /// <summary>Ghi M2014 = 0 (STOP giao tiếp) — PLC dừng poll bus.</summary>
        public async Task<bool> StopCommunicationAsync()
        {
            if (_disposed) return false;
            return await Task.Run(() => _io.WriteBit(SlmpTcpIoService.DevCodeM, M2014Address, false));
        }

        /// <summary>Ngắt socket TCP + dừng timer (có thể StartAsync lại sau đó).</summary>
        public void Disconnect()
        {
            _syncTimer.Stop();
            _io.Disconnect();
            CanSwitch = false;
            IsConnected = false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _syncTimer.Stop();
            _io.Dispose();
        }
    }
}
