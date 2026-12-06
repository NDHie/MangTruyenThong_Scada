using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using MangTruyenThong.Controllers;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    public enum BarcodeHandshakeState
    {
        Idle,
        Triggering,
        SendingResult,
        WaitingPlcClear
    }

    public class BarcodeResultPayload
    {
        public int BarcodeType { get; set; } = 1; // 1 = NG, 2 = EAN13, 3 = Code 128
        public string BarcodeText { get; set; } = string.Empty;
        public bool IsOk { get; set; }
    }

    /// <summary>
    /// Cổng kiểm soát sườn lên D751=1 và khóa kích hoạt lại nếu PLC giữ D751=1 xuyên qua ngưỡng hard timeout.
    /// Chỉ cho phép kích hoạt chu kỳ mới sau khi quan sát D751==0.
    /// </summary>
    public sealed class PlcD751TriggerGate
    {
        private bool _requireD751ZeroBeforeRearm;

        public bool RequireD751ZeroBeforeRearm => _requireD751ZeroBeforeRearm;

        public void NotifyTimedOutWhileHeld()
        {
            _requireD751ZeroBeforeRearm = true;
        }

        public void Reset()
        {
            _requireD751ZeroBeforeRearm = false;
        }

        public bool ShouldTriggerOnPoll(bool d751Requested, bool hasActiveSession)
        {
            if (!d751Requested)
            {
                _requireD751ZeroBeforeRearm = false;
                return false;
            }

            if (_requireD751ZeroBeforeRearm || hasActiveSession)
            {
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Service quản lý giao tiếp Ethernet SLMP giữa PC và PLC FX5U:
    ///   - Vòng lặp poll chu kỳ 100ms đọc 40 Word (D750..D789)
    ///   - Đọc cấu hình PLC D2500 (Recv CMD Flags Hold Time) tối đa 5s/lần
    ///   - Phát nhịp tim định kỳ M4550 (Heartbeat)
    ///   - Quản lý các lệnh Start/Stop/Reset/Home với cơ chế tự hạ cờ khi PLC bật Ack (D758.0..3)
    ///   - Quản lý thay đổi tần số/tham số VFD kèm cờ Ack (D759.0..5)
    ///   - Máy trạng thái Barcode Handshake (D751 <-> M4555/M4556 và D800..D820)
    ///   - Tôn trọng cờ cấu hình PLC: D752.0 (Return Barcode Data Not Req),
    ///     D755.1 (CMD bit Auto OFF Not Req)
    /// </summary>
    public class PlcEthernetSyncService : IDisposable
    {
        private SlmpTcpIoService? _ioService;
        private readonly bool _ownsIoService;
        private CancellationTokenSource? _cts;
        private Task? _pollTask;
        private readonly object _stateLock = new();
        private readonly PlcD751TriggerGate _d751Gate = new();

        // ---- Giám sát liên kết & tự động kết nối lại (Auto-Reconnect) ----
        /// <summary>Tổng số lần thử kết nối lại tối đa: 3 lượt đầu + 3 lần (sau 10s, mỗi 5s) + 3 lần (sau 20s, mỗi 5s) + 1 lần cuối (sau 30s, timeout 10s).</summary>
        public const int AutoReconnectMaxAttempts = 10;
        /// <summary>Thời gian chờ (ms) trước mỗi lần thử kết nối lại (1..10).</summary>
        private static readonly int[] ReconnectDelaysMs =
        {
            1500, 2500, 4000,         // 3 lượt đầu như cũ
            10_000, 5000, 5000,       // Sau 3 lượt đầu: đợi 10s rồi thử liên tiếp 3 lần (mỗi lần 5s)
            20_000, 5000, 5000,       // Sau 3 lượt tiếp: đợi 20s rồi thử liên tiếp 3 lần (mỗi lần 5s)
            30_000                    // Sau 3 lượt tiếp: đợi 30s rồi thử lại lần cuối
        };
        /// <summary>Timeout kết nối (ms) tương ứng từng lần thử (1..10).</summary>
        private static readonly int[] ReconnectTimeoutsMs =
        {
            1500, 1500, 1500,         // 3 lượt đầu như cũ
            5000, 5000, 5000,         // Nhóm 2: mỗi lần 5s
            5000, 5000, 5000,         // Nhóm 3: mỗi lần 5s
            10_000                    // Lần cuối: 10s
        };

        public static int GetReconnectDelayMs(int attempt)
        {
            int idx = Math.Clamp(attempt - 1, 0, ReconnectDelaysMs.Length - 1);
            return ReconnectDelaysMs[idx];
        }

        public static int GetReconnectTimeoutMs(int attempt)
        {
            int idx = Math.Clamp(attempt - 1, 0, ReconnectTimeoutsMs.Length - 1);
            return ReconnectTimeoutsMs[idx];
        }

        private volatile bool _allowAutoReconnect;   // true sau khi người dùng kết nối; false khi ngắt chủ động
        private volatile bool _linkDownNotified;
        private int _consecutiveReadFailures;
        private int _currentPort = SlmpTcpIoService.DefaultSlmpPort;

        private bool _heartbeatBit;
        private DateTime _lastHeartbeatTime = DateTime.MinValue;

        // PLC Config Data (D2500..D2502)
        private const int ConfigReadIntervalMs = 5000;
        private DateTime _lastConfigReadTime = DateTime.MinValue;
        private volatile int _plcHoldTimeMs = 0; // 0 = PLC chưa cấu hình D2500

        /// <summary>
        /// Giá trị D2500 (Recv CMD Flags Hold Time) đọc được từ PLC.
        /// 0 nghĩa là PLC chưa cấu hình → service dùng mặc định.
        /// </summary>
        public int PlcHoldTimeMs => _plcHoldTimeMs;

        /// <summary>
        /// Thời gian giữ cờ kết quả M4555/M4556 trước khi tự hạ.
        /// Lấy theo D2500 nếu hợp lệ (100..5000 ms), ngược lại 500 ms.
        /// </summary>
        public int EffectiveResultHoldMs =>
            PlcEthernetRegisterMap.IsValidHoldTime(_plcHoldTimeMs)
                ? _plcHoldTimeMs
                : PlcEthernetRegisterMap.DefaultHoldTimeMs;

        /// <summary>
        /// Timeout chờ PLC xác nhận lệnh (D758/D759).
        /// Lấy theo D2500 nếu hợp lệ (100..5000 ms), ngược lại 1500 ms.
        /// </summary>
        public int EffectiveAckTimeoutMs =>
            PlcEthernetRegisterMap.IsValidHoldTime(_plcHoldTimeMs)
                ? _plcHoldTimeMs
                : PlcEthernetRegisterMap.DefaultAckTimeoutMs;

        /// <summary>
        /// Ngưỡng an toàn tuyệt đối để tránh kẹt bit lệnh khi PLC bật
        /// D755.1 (CMD bit Auto OFF Not Req) nhưng không bao giờ Ack.
        /// </summary>
        private int HardAckSafetyTimeoutMs => Math.Max(EffectiveAckTimeoutMs * 5, 10_000);

        // Command Acknowledge Tracking (Flag + Timeout safety 1.5s)
        private volatile bool _pendingStart;
        private DateTime _startSentTime;
        private volatile bool _pendingStop;
        private DateTime _stopSentTime;
        private volatile bool _pendingReset;
        private DateTime _resetSentTime;
        private volatile bool _pendingReturn;
        private DateTime _returnSentTime;

        // VFD Acknowledge Tracking
        private volatile bool _pendingVfdFreq;
        private DateTime _vfdFreqSentTime;
        private volatile bool _pendingVfdAccl;
        private DateTime _vfdAcclSentTime;
        private volatile bool _pendingVfdDeAccl;
        private DateTime _vfdDeAcclSentTime;
        private volatile bool _pendingVfdJogAccl;
        private DateTime _vfdJogAcclSentTime;
        private volatile bool _pendingVfdJogDeAccl;
        private DateTime _vfdJogDeAcclSentTime;
        private volatile bool _pendingVfdJogFreq;
        private DateTime _vfdJogFreqSentTime;

        // Barcode Handshake State
        public BarcodeHandshakeState BarcodeState { get; private set; } = BarcodeHandshakeState.Idle;
        private DateTime _barcodeStateTime = DateTime.MinValue;
        private volatile bool _wasTriggeredByD751;
        public bool IsBarcodeReaderOnline { get; set; } = false;

        public bool IsConnected => _ioService?.IsConnected ?? false;
        public string PeerIp => _ioService?.PeerIp ?? "192.168.3.250";
        public PlcEthernetSnapshot CurrentSnapshot { get; private set; } = new();

        public bool AutoBarcodeHandshakeEnabled { get; set; } = true;

        /// <summary>
        /// Cập nhật cờ kết nối đầu đọc M4557 (Barcode Reader Connected) xuống PLC.
        /// </summary>
        public async Task SetBarcodeReaderConnectedAsync(bool connected)
        {
            IsBarcodeReaderOnline = connected;
            if (_ioService != null && IsConnected)
            {
                await Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitBarcodeReaderConnected, connected));
                RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "CMD_WRITE", "Ghi M" + PlcEthernetRegisterMap.BitBarcodeReaderConnected + " = " + (connected ? 1 : 0) + " (Barcode Reader Connected)", "OK");
                Log($"[PLC] Cập nhật cờ M4557 (Barcode Reader Connected) = {(connected ? "1 (ONLINE)" : "0 (OFFLINE)")}");
            }
        }

        // Events
        public event EventHandler<PlcEthernetSnapshot>? SnapshotUpdated;
        public event EventHandler<bool>? ConnectionChanged;
        public event EventHandler<bool>? HeartbeatPulsed;
        public event EventHandler<string>? LogMessage;
        public event Func<Task<BarcodeResultPayload?>>? BarcodeScanRequested;
        public event EventHandler<BarcodeResultPayload>? BarcodeWriteStarting;
        public event EventHandler<BarcodeResultPayload>? BarcodeHandshakeCompleted;
        public event EventHandler<PlcFrameEvent>? PlcFrameLogged;

        /// <summary>
        /// Thông báo trạng thái liên kết TCP tới PLC (mất kết nối / thử lại / kết nối lại / thất bại)
        /// để ViewModel đẩy lên App (banner + nhật ký).
        /// </summary>
        public event EventHandler<PlcLinkNotification>? LinkNotification;

        /// <summary>Một sự kiện trạng thái liên kết TCP PLC.</summary>
        public sealed class PlcLinkNotification
        {
            public string Kind { get; set; } = string.Empty;       // LOST / RETRY / RECONNECTED / FAILED
            public string Severity { get; set; } = "Info";         // Info / Success / Warning / Error
            public string Title { get; set; } = string.Empty;
            public string Message { get; set; } = string.Empty;
            public int Attempt { get; set; }
            public int MaxAttempts { get; set; }
        }

        private void RaiseLinkNotification(string kind, string severity, string title, string message, int attempt = 0, int maxAttempts = 0)
        {
            LinkNotification?.Invoke(this, new PlcLinkNotification
            {
                Kind = kind,
                Severity = severity,
                Title = title,
                Message = message,
                Attempt = attempt,
                MaxAttempts = maxAttempts
            });
        }

        /// <summary>
        /// Một frame giao thông SLMP được ghi nhận giữa PC (SCADA) và PLC (FX5U).
        /// </summary>
        public sealed class PlcFrameEvent
        {
            public DateTime Timestamp { get; set; } = DateTime.Now;
            public string Direction { get; set; } = string.Empty; // "PC→PLC" hoặc "PLC→PC"
            public string Source { get; set; } = string.Empty;
            public string Destination { get; set; } = string.Empty;
            public string Kind { get; set; } = string.Empty; // POLL_READ / CMD_WRITE / ACK / BARCODE / CONFIG
            public string Detail { get; set; } = string.Empty;
            public string Status { get; set; } = "OK";
        }

        private void RaisePlcFrame(string direction, string source, string destination, string kind, string detail, string status = "OK")
        {
            PlcFrameLogged?.Invoke(this, new PlcFrameEvent
            {
                Timestamp = DateTime.Now,
                Direction = direction,
                Source = source,
                Destination = destination,
                Kind = kind,
                Detail = detail,
                Status = status
            });
        }

        public PlcEthernetSyncService(SlmpTcpIoService? ioService = null)
        {
            if (ioService != null)
            {
                _ioService = ioService;
                _ownsIoService = false;
            }
            else
            {
                _ownsIoService = true;
            }
        }

        public async Task<bool> ConnectAsync(string ip = "192.168.3.250", int port = 5007)
        {
            _allowAutoReconnect = false;
            await StopPollLoopAsync();
            ResetSessionTransientState();

            _currentPort = port;

            if (_ownsIoService || _ioService == null)
            {
                _ioService?.Dispose();
                _ioService = new SlmpTcpIoService(ip, port, timeoutMs: 1500);
            }

            bool ok = await _ioService.ConnectAsync();
            if (ok)
            {
                // Xác thực thông suốt ở tầng SLMP (không chỉ TCP SYN/ACK): đọc D750..D789 và bật nhịp tim M4550
                bool slmpProbeOk = await VerifySlmpSessionAsync();
                if (!slmpProbeOk)
                {
                    Log($"TCP tới {ip}:{port} đã mở nhưng PLC không phản hồi khung SLMP ({_ioService.LastError ?? "timeout/đóng kết nối"}).");
                    if (_ownsIoService) _ioService.Disconnect();
                    ConnectionChanged?.Invoke(this, false);
                    return false;
                }

                // Cho phép giám sát tự kết nối lại kể từ khi kết nối thành công.
                _allowAutoReconnect = true;
                _linkDownNotified = false;
                _consecutiveReadFailures = 0;
                _lastHeartbeatTime = DateTime.UtcNow;

                ConnectionChanged?.Invoke(this, true);
                Log($"Đã kết nối tới PLC FX5U tại {ip}:{port} (SLMP OK, M4550=1). Bắt đầu vòng poll 100ms.");
                _cts = new CancellationTokenSource();
                _pollTask = Task.Run(() => PollLoopAsync(_cts.Token));
            }
            else
            {
                ConnectionChanged?.Invoke(this, false);
                Log($"Kết nối thất bại tới PLC: {_ioService.LastConnectError}");
            }
            return ok;
        }

        private void ResetSessionTransientState()
        {
            BarcodeState = BarcodeHandshakeState.Idle;
            _wasTriggeredByD751 = false;
            _d751Gate.Reset();
            _lastConfigReadTime = DateTime.MinValue;
            _lastHeartbeatTime = DateTime.MinValue;
            _consecutiveReadFailures = 0;

            _pendingStart = false;
            _pendingStop = false;
            _pendingReset = false;
            _pendingReturn = false;
            _pendingVfdFreq = false;
            _pendingVfdAccl = false;
            _pendingVfdDeAccl = false;
            _pendingVfdJogFreq = false;
            _pendingVfdJogAccl = false;
            _pendingVfdJogDeAccl = false;
        }

        private async Task<bool> VerifySlmpSessionAsync()
        {
            if (_ioService == null) return false;
            return await Task.Run(() =>
            {
                ushort[]? snap = _ioService.BatchRead(
                    SlmpTcpIoService.DevCodeD,
                    PlcEthernetRegisterMap.ReadBlockStart,
                    PlcEthernetRegisterMap.ReadBlockCount);
                if (snap == null || snap.Length < PlcEthernetRegisterMap.ReadBlockCount)
                {
                    return false;
                }

                _heartbeatBit = true;
                bool hbOk = _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitPcHeartbeat, _heartbeatBit);
                if (!hbOk)
                {
                    return false;
                }

                _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitBarcodeReaderConnected, IsBarcodeReaderOnline);
                return true;
            });
        }

        public void Disconnect()
        {
            _allowAutoReconnect = false;
            StopPollLoop();
            BarcodeState = BarcodeHandshakeState.Idle;
            _wasTriggeredByD751 = false;
            _d751Gate.Reset();
            if (_ioService != null)
            {
                try
                {
                    _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitBarcodeReaderConnected, false);
                }
                catch { }

                if (_ownsIoService)
                {
                    _ioService.Disconnect();
                }
            }
            ConnectionChanged?.Invoke(this, false);
            Log("Đã ngắt kết nối PLC.");
        }

        private void StopPollLoop()
        {
            var pollTask = _pollTask;
            try
            {
                _cts?.Cancel();
                pollTask?.Wait(2000);
            }
            catch { }
            _cts = null;
            _pollTask = null;
        }

        private async Task StopPollLoopAsync()
        {
            var pollTask = _pollTask;
            try
            {
                _cts?.Cancel();
                if (pollTask != null)
                {
                    await Task.WhenAny(pollTask, Task.Delay(2000));
                }
            }
            catch { }
            _cts = null;
            _pollTask = null;
        }

        // ================================================================== //
        //  VÒNG LẶP POLL CHU KỲ (100ms)                                      //
        // ================================================================== //
        private async Task PollLoopAsync(CancellationToken token)
        {
            var stopwatch = new Stopwatch();

            while (!token.IsCancellationRequested)
            {
                // 0. Nếu liên kết TCP đã mất → thử kết nối lại vài lần trước khi tiếp tục poll.
                if (!IsConnected)
                {
                    if (!await TryAutoReconnectAsync(token)) break;
                    continue;
                }

                stopwatch.Restart();

                try
                {
                    // 0. Đọc cấu hình PLC (D2500..D2502) — tối đa 5s/lần
                    if ((DateTime.UtcNow - _lastConfigReadTime).TotalMilliseconds >= ConfigReadIntervalMs)
                    {
                        _lastConfigReadTime = DateTime.UtcNow;
                        TryReadPlcConfig();
                    }

                    // 1. Batch Read 40 word từ D750..D789
                    ushort[]? registers = _ioService?.BatchRead(
                        SlmpTcpIoService.DevCodeD,
                        PlcEthernetRegisterMap.ReadBlockStart,
                        PlcEthernetRegisterMap.ReadBlockCount);

                    if (registers != null && registers.Length >= PlcEthernetRegisterMap.ReadBlockCount)
                    {
                        _consecutiveReadFailures = 0;

                        var snap = PlcEthernetSnapshot.FromRegisters(registers, PlcEthernetRegisterMap.ReadBlockStart);
                        CurrentSnapshot = snap;
                        SnapshotUpdated?.Invoke(this, snap);

                        // 1. Ghi nhận frame nhận dữ liệu từ PLC (BatchRead D750..D789)
                        RaisePlcFrame("PLC->PC", "PLC (FX5U)", "PC (SCADA)", "POLL_READ",
                            $"BatchRead D{PlcEthernetRegisterMap.ReadBlockStart}..D{PlcEthernetRegisterMap.ReadBlockStart + PlcEthernetRegisterMap.ReadBlockCount - 1} ({PlcEthernetRegisterMap.ReadBlockCount} words)", "OK");

                        // 2. Xử lý Acknowledge cho các lệnh
                        await ProcessAcknowledgeFlagsAsync(snap);

                        // 3. Xử lý máy trạng thái Barcode Handshake
                        await ProcessBarcodeHandshakeAsync(snap);
                    }
                    else
                    {
                        _consecutiveReadFailures++;
                        if (!IsConnected && _consecutiveReadFailures >= 2)
                        {
                            HandleLinkLost();
                        }
                        else if (IsConnected && _consecutiveReadFailures >= 3)
                        {
                            // Socket con trang thai Connected nhung PLC khong tra loi SLMP / bi dong nua chung -> ngat de reconnect
                            Log($"[SLMP TIMEOUT] Đọc D750..D789 thất bại {_consecutiveReadFailures} lần liên tiếp ({_ioService?.LastError ?? "timeout"}) — reset kết nối TCP.");
                            if (_ownsIoService) _ioService?.Disconnect();
                            HandleLinkLost();
                        }
                    }

                    // 4. Phát nhịp tim Heartbeat M4550 mỗi 500ms
                    if (IsConnected && (DateTime.UtcNow - _lastHeartbeatTime).TotalMilliseconds >= 500)
                    {
                        _lastHeartbeatTime = DateTime.UtcNow;
                        _heartbeatBit = !_heartbeatBit;
                        bool hbOk = _ioService?.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitPcHeartbeat, _heartbeatBit) ?? false;
                        RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "POLL_HEARTBEAT",
                            "M" + PlcEthernetRegisterMap.BitPcHeartbeat + " (PC Heartbeat) = " + (_heartbeatBit ? 1 : 0),
                            hbOk ? "OK" : "ERROR");
                        if (hbOk)
                        {
                            HeartbeatPulsed?.Invoke(this, _heartbeatBit);
                        }
                        else if (!IsConnected)
                        {
                            HandleLinkLost();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log($"Lỗi trong vòng poll: {ex.Message}");
                    if (!IsConnected)
                    {
                        _consecutiveReadFailures++;
                        if (_consecutiveReadFailures >= 2) HandleLinkLost();
                    }
                }

                stopwatch.Stop();
                int delay = Math.Max(10, 100 - (int)stopwatch.ElapsedMilliseconds);
                try { await Task.Delay(delay, token); }
                catch (TaskCanceledException) { break; }
            }
        }

        // ================================================================== //
        //  GIÁM SÁT LIÊN KẾT & TỰ ĐỘNG KẾT NỐI LẠI (AUTO-RECONNECT)          //
        // ================================================================== //

        /// <summary>Báo mất liên kết TCP (chỉ 1 lần cho mỗi lần đứt) + phát thông báo lên App.</summary>
        private void HandleLinkLost()
        {
            _consecutiveReadFailures = 0;
            if (_linkDownNotified) return;
            _linkDownNotified = true;

            ConnectionChanged?.Invoke(this, false);
            Log($"[MẤT KẾT NỐI] Mất kết nối PLC {PeerIp}:{_currentPort}. Tự động thử lại tối đa {AutoReconnectMaxAttempts} lần.");
            RaiseLinkNotification(
                "LOST", "Error", "MẤT KẾT NỐI PLC",
                $"Mất kết nối PLC ({PeerIp}:{_currentPort}). Đang tự động kết nối lại...");
        }

        /// <summary>
        /// Thử kết nối lại PLC tối đa <see cref="AutoReconnectMaxAttempts"/> lần.
        /// Trả true nếu kết nối lại được; false nếu đã thử hết hoặc bị ngắt chủ động.
        /// </summary>
        private async Task<bool> TryAutoReconnectAsync(CancellationToken token)
        {
            if (!_allowAutoReconnect || _ioService == null) return false;

            for (int attempt = 1; attempt <= AutoReconnectMaxAttempts; attempt++)
            {
                if (token.IsCancellationRequested || !_allowAutoReconnect) return false;

                int delay = GetReconnectDelayMs(attempt);
                int connectTimeoutMs = GetReconnectTimeoutMs(attempt);

                Log($"[RECONNECT] Thử lại {attempt}/{AutoReconnectMaxAttempts} (chờ {delay / 1000.0:0.#}s)...");
                RaiseLinkNotification(
                    "RETRY", "Warning", "Đang kết nối lại PLC",
                    $"Thử lại {attempt}/{AutoReconnectMaxAttempts}...",
                    attempt, AutoReconnectMaxAttempts);

                try { await Task.Delay(delay, token); }
                catch (TaskCanceledException) { return false; }

                if (token.IsCancellationRequested || !_allowAutoReconnect) return false;

                bool ok = await _ioService.ConnectAsync(connectTimeoutMs, token);
                if (ok && await VerifySlmpSessionAsync())
                {
                    _consecutiveReadFailures = 0;
                    _linkDownNotified = false;

                    // Kết nối lại thành công → reset trạng thái transient (barcode kẹt, đếm lỗi...) cho sạch.
                    ResetSessionTransientState();
                    _lastHeartbeatTime = DateTime.UtcNow;

                    ConnectionChanged?.Invoke(this, true);
                    Log($"[RECONNECT] Đã kết nối lại PLC (lần {attempt}/{AutoReconnectMaxAttempts}).");
                    RaiseLinkNotification(
                        "RECONNECTED", "Success", "ĐÃ KẾT NỐI LẠI PLC",
                        $"Đã kết nối lại PLC (lần {attempt}/{AutoReconnectMaxAttempts}).",
                        attempt, AutoReconnectMaxAttempts);

                    return true;
                }

                if (ok && _ownsIoService)
                {
                    _ioService.Disconnect();
                }

                Log($"[RECONNECT] Thử lại {attempt}/{AutoReconnectMaxAttempts} thất bại.");
            }

            _allowAutoReconnect = false;
            if (_ownsIoService) _ioService.Disconnect();
            ResetSessionTransientState();

            Log($"[RECONNECT] Thất bại sau {AutoReconnectMaxAttempts} lần thử.");
            RaiseLinkNotification(
                "FAILED", "Error", "KHÔNG THỂ KẾT NỐI LẠI PLC",
                $"Không thể kết nối lại PLC sau {AutoReconnectMaxAttempts} lần thử. Kiểm tra nguồn PLC / dây LAN.",
                AutoReconnectMaxAttempts, AutoReconnectMaxAttempts);

            ConnectionChanged?.Invoke(this, false);
            return false;
        }

        // ================================================================== //
        //  ĐỌC CẤU HÌNH PLC (D2500 — Recv CMD Flags Hold Time)                //
        // ================================================================== //
        private void TryReadPlcConfig()
        {
            if (_ioService == null) return;

            // Đọc riêng vì D2500 nằm ngoài khối 40 word D750..D789.
            var config = _ioService.BatchRead(
                SlmpTcpIoService.DevCodeD,
                PlcEthernetRegisterMap.ConfigBlockStart,
                PlcEthernetRegisterMap.ConfigBlockCount);

            if (config is not { Length: >= 1 })
            {
                // Lỗi đọc → giữ nguyên cấu hình cũ, không reset về 0.
                return;
            }

            int hold = config[0];
            if (hold == _plcHoldTimeMs) return;

            _plcHoldTimeMs = hold;

            if (PlcEthernetRegisterMap.IsValidHoldTime(hold))
            {
                Log($"Đọc cấu hình PLC: D2500 (Recv CMD Flags Hold Time) = {hold} ms → " +
                    $"giữ cờ kết quả {EffectiveResultHoldMs} ms, timeout Ack {EffectiveAckTimeoutMs} ms.");
            }
            else
            {
                Log($"D2500 = {hold} ms không hợp lệ (cho phép 100..5000) → dùng mặc định " +
                    $"giữ cờ {EffectiveResultHoldMs} ms, timeout Ack {EffectiveAckTimeoutMs} ms.");
            }

            RaisePlcFrame("PLC->PC", "PLC (FX5U)", "PC (SCADA)", "CONFIG", $"BatchRead D{PlcEthernetRegisterMap.ConfigBlockStart} (Recv CMD Flags Hold Time = {hold} ms)", "OK");
        }

        // ================================================================== //
        //  XỬ LÝ ACKNOWLEDGE CỦA CÁC NÚT ĐIỀU KHIỂN & CÀI ĐẶT                //
        // ================================================================== //
        private async Task ProcessAcknowledgeFlagsAsync(PlcEthernetSnapshot snap)
        {
            if (_ioService == null) return;
            var now = DateTime.UtcNow;

            // Start (M4551 -> D758.0)
            if (_pendingStart && ShouldResetCommand(snap.StartAck, _startSentTime, now, snap))
            {
                _pendingStart = false;
                await Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitPcStart, false));
                Log(AckLog("START", "M4551", "D758.0", snap.StartAck));
                RaisePlcFrame("PLC->PC", "PLC (FX5U)", "PC (SCADA)", "ACK", "PLC Ack cho lenh START M4551 -> D758.0 = " + snap.StartAck, snap.StartAck ? "OK" : "TIMEOUT");
            }

            // Stop (M4552 -> D758.1)
            if (_pendingStop && ShouldResetCommand(snap.StopAck, _stopSentTime, now, snap))
            {
                _pendingStop = false;
                await Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitPcStop, false));
                Log(AckLog("STOP", "M4552", "D758.1", snap.StopAck));
                RaisePlcFrame("PLC->PC", "PLC (FX5U)", "PC (SCADA)", "ACK", "PLC Ack cho lenh STOP M4552 -> D758.1 = " + snap.StopAck, snap.StopAck ? "OK" : "TIMEOUT");
            }

            // Reset (M4553 -> D758.2)
            if (_pendingReset && ShouldResetCommand(snap.ResetAck, _resetSentTime, now, snap))
            {
                _pendingReset = false;
                await Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitPcReset, false));
                Log(AckLog("RESET", "M4553", "D758.2", snap.ResetAck));
                RaisePlcFrame("PLC->PC", "PLC (FX5U)", "PC (SCADA)", "ACK", "PLC Ack cho lenh RESET M4553 -> D758.2 = " + snap.ResetAck, snap.ResetAck ? "OK" : "TIMEOUT");
            }

            // Return Home (M4554 -> D758.3)
            if (_pendingReturn && ShouldResetCommand(snap.ReturnAck, _returnSentTime, now, snap))
            {
                _pendingReturn = false;
                await Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitPcReturn, false));
                Log(AckLog("RETURN HOME", "M4554", "D758.3", snap.ReturnAck));
                RaisePlcFrame("PLC->PC", "PLC (FX5U)", "PC (SCADA)", "ACK", "PLC Ack cho lenh RETURN HOME M4554 -> D758.3 = " + snap.ReturnAck, snap.ReturnAck ? "OK" : "TIMEOUT");
            }

            // VFD Freq (M4559 -> D759.0)
            if (_pendingVfdFreq && ShouldResetCommand(snap.VfdFreqAck, _vfdFreqSentTime, now, snap))
            {
                _pendingVfdFreq = false;
                await Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitRqChangeVfdFreq, false));
                Log(AckLog("đổi tần số VFD", "M4559", "D759.0", snap.VfdFreqAck));
                RaisePlcFrame("PLC->PC", "PLC (FX5U)", "PC (SCADA)", "ACK", "PLC Ack cho lenh đổi tần số VFD M4559 -> D759.0 = " + snap.VfdFreqAck, snap.VfdFreqAck ? "OK" : "TIMEOUT");
            }

            // VFD Accl (M4560 -> D759.1)
            if (_pendingVfdAccl && ShouldResetCommand(snap.VfdAcclAck, _vfdAcclSentTime, now, snap))
            {
                _pendingVfdAccl = false;
                await Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitRqChangeVfdAccl, false));
                Log(AckLog("đổi gia tốc VFD", "M4560", "D759.1", snap.VfdAcclAck));
                RaisePlcFrame("PLC->PC", "PLC (FX5U)", "PC (SCADA)", "ACK", "PLC Ack cho lenh đổi gia tốc VFD M4560 -> D759.1 = " + snap.VfdAcclAck, snap.VfdAcclAck ? "OK" : "TIMEOUT");
            }

            // VFD DeAccl (M4561 -> D759.2)
            if (_pendingVfdDeAccl && ShouldResetCommand(snap.VfdDeAcclAck, _vfdDeAcclSentTime, now, snap))
            {
                _pendingVfdDeAccl = false;
                await Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitRqChangeVfdDeAccl, false));
                Log(AckLog("đổi giảm tốc VFD", "M4561", "D759.2", snap.VfdDeAcclAck));
                RaisePlcFrame("PLC->PC", "PLC (FX5U)", "PC (SCADA)", "ACK", "PLC Ack cho lenh đổi giảm tốc VFD M4561 -> D759.2 = " + snap.VfdDeAcclAck, snap.VfdDeAcclAck ? "OK" : "TIMEOUT");
            }

            // VFD Jog Accl (M4562 -> D759.3)
            if (_pendingVfdJogAccl && ShouldResetCommand(snap.VfdJogAcclAck, _vfdJogAcclSentTime, now, snap))
            {
                _pendingVfdJogAccl = false;
                await Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitRqChangeVfdJogAccl, false));
                Log(AckLog("đổi Jog Accel VFD", "M4562", "D759.3", snap.VfdJogAcclAck));
                RaisePlcFrame("PLC->PC", "PLC (FX5U)", "PC (SCADA)", "ACK", "PLC Ack cho lenh đổi Jog Accel VFD M4562 -> D759.3 = " + snap.VfdJogAcclAck, snap.VfdJogAcclAck ? "OK" : "TIMEOUT");
            }

            // VFD Jog DeAccl (M4563 -> D759.4)
            if (_pendingVfdJogDeAccl && ShouldResetCommand(snap.VfdJogDeAcclAck, _vfdJogDeAcclSentTime, now, snap))
            {
                _pendingVfdJogDeAccl = false;
                await Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitRqChangeVfdJogDeAccl, false));
                Log(AckLog("đổi Jog Decel VFD", "M4563", "D759.4", snap.VfdJogDeAcclAck));
                RaisePlcFrame("PLC->PC", "PLC (FX5U)", "PC (SCADA)", "ACK", "PLC Ack cho lenh đổi Jog Decel VFD M4563 -> D759.4 = " + snap.VfdJogDeAcclAck, snap.VfdJogDeAcclAck ? "OK" : "TIMEOUT");
            }

            // VFD Jog Freq (M4573 -> D759.5)
            if (_pendingVfdJogFreq && ShouldResetCommand(snap.VfdJogFreqAck, _vfdJogFreqSentTime, now, snap))
            {
                _pendingVfdJogFreq = false;
                await Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitRqChangeVfdJogFreq, false));
                Log(AckLog("đổi Jog Freq VFD", "M4573", "D759.5", snap.VfdJogFreqAck));
                RaisePlcFrame("PLC->PC", "PLC (FX5U)", "PC (SCADA)", "ACK", "PLC Ack cho lenh đổi Jog Freq VFD M4573 -> D759.5 = " + snap.VfdJogFreqAck, snap.VfdJogFreqAck ? "OK" : "TIMEOUT");
            }
        }

        /// <summary>
        /// Quyết định PC có hạ bit lệnh hay chưa:
        /// - PLC đã Ack (bit ON) → hạ ngay.
        /// - D755.1 = 0 (mặc định) → hạ khi quá <see cref="EffectiveAckTimeoutMs"/>.
        /// - D755.1 = 1 (CMD bit Auto OFF Not Req) → KHÔNG hạ theo timeout thường,
        ///   chỉ hạ theo Ack hoặc ngưỡng an toàn tuyệt đối <see cref="HardAckSafetyTimeoutMs"/>.
        /// </summary>
        private bool ShouldResetCommand(bool ack, DateTime sentTime, DateTime now, PlcEthernetSnapshot snap)
        {
            if (ack) return true;

            double elapsedMs = (now - sentTime).TotalMilliseconds;
            if (!snap.CmdBitAutoOffNotReq && elapsedMs > EffectiveAckTimeoutMs) return true;

            return elapsedMs > HardAckSafetyTimeoutMs;
        }

        private static string AckLog(string name, string pcBit, string plcReg, bool acked)
            => acked
                ? $"PLC đã xác nhận lệnh {name} ({plcReg} ON). Reset {pcBit} = 0."
                : $"Hết thời gian chờ xác nhận {name} ({plcReg}). Reset {pcBit} = 0.";

        // ================================================================== //
        //  MÁY TRẠNG THÁI BARCODE HANDSHAKE                                  //
        // ================================================================== //
        private async Task ProcessBarcodeHandshakeAsync(PlcEthernetSnapshot snap)
        {
            if (_ioService == null) return;

            switch (BarcodeState)
            {
                case BarcodeHandshakeState.Idle:
                    if (_d751Gate.ShouldTriggerOnPoll(snap.IsBarcodeTriggerRequested && AutoBarcodeHandshakeEnabled, hasActiveSession: false))
                    {
                        BarcodeState = BarcodeHandshakeState.Triggering;
                        _wasTriggeredByD751 = true;
                        _barcodeStateTime = DateTime.UtcNow;
                        Log("[BARCODE HANDSHAKE] Phát hiện PLC yêu cầu đọc mã (D751 = 1). Kích hoạt chụp mã...");

                        _ = Task.Run(async () =>
                        {
                            BarcodeResultPayload? result = null;
                            if (BarcodeScanRequested != null)
                            {
                                try
                                {
                                    result = await BarcodeScanRequested.Invoke();
                                }
                                catch (Exception ex)
                                {
                                    Log($"[BARCODE HANDSHAKE] Lỗi khi gọi scanner: {ex.Message}");
                                }
                            }

                            if (result == null)
                            {
                                result = new BarcodeResultPayload { BarcodeType = 1, BarcodeText = "NO_READ", IsOk = false };
                            }

                            await CompleteBarcodeScanAsync(result, fromD751: true);
                        });
                    }
                    break;

                case BarcodeHandshakeState.WaitingPlcClear:
                    double elapsedMs = (DateTime.UtcNow - _barcodeStateTime).TotalMilliseconds;
                    // Giữ cờ M4555/M4556 theo D2500 (mặc định 500ms) cho PLC và SCADA kịp nhận diện.
                    // Nếu bắt đầu từ D751: sau thời gian giữ, đợi PLC hạ D751 thì tắt cờ kết quả.
                    // Nếu trigger ngoài / manual: tự động hạ cờ sau thời gian giữ.
                    int holdMs = EffectiveResultHoldMs;
                    bool plcCleared = _wasTriggeredByD751
                        ? (!snap.IsBarcodeTriggerRequested && elapsedMs >= holdMs)
                        : (elapsedMs >= holdMs);
                    // Timeout an toàn: luôn lớn hơn hold time ít nhất 5x (và không dưới 5s)
                    // để cấu hình D2500 dài không bị cắt ngang.
                    bool timeout = elapsedMs > Math.Max(5000, holdMs * 5);

                    if (plcCleared || timeout)
                    {
                        await Task.Run(() =>
                        {
                            _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitBarcodeResultOk, false);
                            _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitBarcodeResultNg, false);
                        });

                        if (timeout && snap.IsBarcodeTriggerRequested)
                        {
                            _d751Gate.NotifyTimedOutWhileHeld();
                        }

                        BarcodeState = BarcodeHandshakeState.Idle;
                        _wasTriggeredByD751 = false;
                        Log(plcCleared
                            ? "[BARCODE HANDSHAKE] Hoàn tất chu trình. Tắt cờ M4555/M4556, sẵn sàng cho sản phẩm tiếp theo."
                            : "[BARCODE HANDSHAKE] Timeout chờ PLC phản hồi. Tự động reset M4555/M4556 về 0 (chờ D751=0 trước chu kỳ mới).");
                    }
                    break;
            }
        }

        /// <summary>
        /// Gửi kết quả Barcode xuống PLC:
        /// - Khi thành công (IsOk = true) và D752.0 = 0: ghi D800 (Type), D801..D820 (Chuỗi mã vạch),
        ///   bật M4555=1, M4556=0.
        /// - Khi thành công nhưng D752.0 = 1 (Return Barcode Data Not Req): chỉ ghi D800 (Type),
        ///   KHÔNG ghi D801..D820; vẫn bật M4555=1, M4556=0.
        /// - Khi lỗi/NG (IsOk = false): chỉ ghi D800 (Type NG = 1), KHÔNG ghi đè D801..D820, bật M4555=0, M4556=1.
        /// </summary>
        public async Task CompleteBarcodeScanAsync(BarcodeResultPayload result, bool fromD751 = false)
        {
            if (_ioService == null) return;

            _wasTriggeredByD751 = fromD751;
            BarcodeState = BarcodeHandshakeState.SendingResult;
            BarcodeWriteStarting?.Invoke(this, result);

            await Task.Run(() =>
            {
                if (result.IsOk)
                {
                    ushort typeWord = (ushort)result.BarcodeType;

                    if (CurrentSnapshot.ReturnBarcodeDataNotReq)
                    {
                        // PLC bật D752.0 = "Return Barcode Data Not Req":
                        // chỉ ghi D800 (loại mã), KHÔNG ghi D801..D820.
                        _ioService.WriteWord(SlmpTcpIoService.DevCodeD, PlcEthernetRegisterMap.AddrBarcodeType, typeWord);
                    }
                    else
                    {
                        // Chuẩn bị mảng 21 Word ghi vào D800..D820:
                        // D800: Barcode Type (2=EAN13, 3=Code 128, 4=QR)
                        // D801..D820: Data chuỗi ASCII (20 word, Low Byte trước theo chuẩn FX5U)
                        var batchWords = new ushort[1 + PlcEthernetRegisterMap.BarcodeResultWords];
                        batchWords[0] = typeWord;

                        ushort[] dataWords = PlcEthernetRegisterMap.StringToWords(result.BarcodeText, PlcEthernetRegisterMap.BarcodeResultWords);
                        Array.Copy(dataWords, 0, batchWords, 1, PlcEthernetRegisterMap.BarcodeResultWords);

                        // Ghi đồng loạt D800..D820
                        _ioService.BatchWrite(SlmpTcpIoService.DevCodeD, PlcEthernetRegisterMap.AddrBarcodeType, batchWords);
                    }

                    RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "BARCODE", "Ghi D" + PlcEthernetRegisterMap.AddrBarcodeType + ".." + (PlcEthernetRegisterMap.AddrBarcodeType + PlcEthernetRegisterMap.BarcodeResultWords - 1) + " (chuoi ma vach) -> M" + PlcEthernetRegisterMap.BitBarcodeResultOk, "OK");
                    // Bật cờ kết quả OK
                    _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitBarcodeResultOk, true);
                    _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitBarcodeResultNg, false);
                }
                else
                {
                    // Khi lỗi / NG: Chỉ ghi D800, KHÔNG ghi bất kỳ dữ liệu nào vào D801..D820
                    ushort ngType = (ushort)(result.BarcodeType > 0 ? result.BarcodeType : 1);
                    _ioService.WriteWord(SlmpTcpIoService.DevCodeD, PlcEthernetRegisterMap.AddrBarcodeType, ngType);

                    RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "BARCODE", "Ghi D" + PlcEthernetRegisterMap.AddrBarcodeType + " (loai ma vach) -> M" + PlcEthernetRegisterMap.BitBarcodeResultNg, "OK");
                    // Bật cờ kết quả NG
                    _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitBarcodeResultOk, false);
                    _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitBarcodeResultNg, true);
                }
            });

            _barcodeStateTime = DateTime.UtcNow;
            BarcodeState = BarcodeHandshakeState.WaitingPlcClear;

            if (result.IsOk)
            {
                if (CurrentSnapshot.ReturnBarcodeDataNotReq)
                {
                    Log($"[BARCODE HANDSHAKE] PLC yêu cầu không trả dữ liệu (D752.0=1): chỉ gửi D800={result.BarcodeType}, " +
                        "bỏ qua D801..D820. Flag: M4555 (OK)=1. Đang chờ PLC phản hồi...");
                }
                else
                {
                    Log($"[BARCODE HANDSHAKE] Đã gửi D800={result.BarcodeType}, D801..D820='{result.BarcodeText}', " +
                        "Flag: M4555 (OK)=1. Đang chờ PLC phản hồi...");
                }
            }
            else
            {
                Log($"[BARCODE HANDSHAKE] Scan lỗi/NG: Chỉ gửi D800={result.BarcodeType} (không ghi D801..D820), " +
                    "Flag: M4556 (NG)=1. Đang chờ PLC phản hồi...");
            }

            BarcodeHandshakeCompleted?.Invoke(this, result);
        }

        // ================================================================== //
        //  CÁC LỆNH ĐIỀU KHIỂN HỆ THỐNG (PC -> PLC)                          //
        // ================================================================== //

        public Task SendStartCommandAsync()
        {
            if (_ioService == null) return Task.CompletedTask;
            _pendingStart = true;
            _startSentTime = DateTime.UtcNow;
            Log("Gửi lệnh START: Bật M4551 = 1 (Chờ D758.0 xác nhận)...");
            RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "CMD_WRITE", "M" + PlcEthernetRegisterMap.BitPcStart + " (Start) = 1 -> cho ACK D758.0", "OK");
            return Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitPcStart, true));
        }

        public Task SendStopCommandAsync()
        {
            if (_ioService == null) return Task.CompletedTask;
            _pendingStop = true;
            _stopSentTime = DateTime.UtcNow;
            Log("Gửi lệnh STOP: Bật M4552 = 1 (Chờ D758.1 xác nhận)...");
            RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "CMD_WRITE", "M" + PlcEthernetRegisterMap.BitPcStop + " (Stop) = 1 -> cho ACK D758.1", "OK");
            return Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitPcStop, true));
        }

        public Task SendResetCommandAsync()
        {
            if (_ioService == null) return Task.CompletedTask;
            _pendingReset = true;
            _resetSentTime = DateTime.UtcNow;
            Log("Gửi lệnh RESET: Bật M4553 = 1 (Chờ D758.2 xác nhận)...");
            RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "CMD_WRITE", "M" + PlcEthernetRegisterMap.BitPcReset + " (Reset) = 1 -> cho ACK D758.2", "OK");
            return Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitPcReset, true));
        }

        public Task SendReturnHomeCommandAsync()
        {
            if (_ioService == null) return Task.CompletedTask;
            _pendingReturn = true;
            _returnSentTime = DateTime.UtcNow;
            Log("Gửi lệnh RETURN HOME: Bật M4554 = 1 (Chờ D758.3 xác nhận)...");
            RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "CMD_WRITE", "M" + PlcEthernetRegisterMap.BitPcReturn + " (ReturnHome) = 1 -> cho ACK D758.3", "OK");
            return Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitPcReturn, true));
        }

        // ================================================================== //
        //  CÀI ĐẶT THAM SỐ BIẾN TẦN DELTA VFD                                //
        // ================================================================== //

        public async Task SetVfdFrequencyAsync(double freqHz)
        {
            if (_ioService == null) return;
            ushort regVal = (ushort)Math.Clamp(Math.Round(freqHz * 100), 0, 6000); // 0..60.00 Hz
            _pendingVfdFreq = true;
            _vfdFreqSentTime = DateTime.UtcNow;

            await Task.Run(() =>
            {
                _ioService.WriteWord(SlmpTcpIoService.DevCodeD, PlcEthernetRegisterMap.AddrRqVfdFreqVal, regVal);
                _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitRqChangeVfdFreq, true);
            });
            Log($"Ghi D821 = {regVal} ({freqHz:F2} Hz) và kích hoạt M4559 = 1.");
            RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "CMD_WRITE", "Ghi D821=" + regVal + " và kích M" + PlcEthernetRegisterMap.BitRqChangeVfdFreq, "OK");
        }

        public async Task SetVfdAcclAsync(ushort acclTenthSec)
        {
            if (_ioService == null) return;
            _pendingVfdAccl = true;
            _vfdAcclSentTime = DateTime.UtcNow;

            await Task.Run(() =>
            {
                _ioService.WriteWord(SlmpTcpIoService.DevCodeD, PlcEthernetRegisterMap.AddrRqVfdAcclVal, acclTenthSec);
                _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitRqChangeVfdAccl, true);
            });
            Log($"Ghi D822 = {acclTenthSec} và kích hoạt M4560 = 1.");
            RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "CMD_WRITE", "Ghi D822=" + acclTenthSec + " và kích M" + PlcEthernetRegisterMap.BitRqChangeVfdAccl, "OK");
        }

        public async Task SetVfdDeAcclAsync(ushort deacclTenthSec)
        {
            if (_ioService == null) return;
            _pendingVfdDeAccl = true;
            _vfdDeAcclSentTime = DateTime.UtcNow;

            await Task.Run(() =>
            {
                _ioService.WriteWord(SlmpTcpIoService.DevCodeD, PlcEthernetRegisterMap.AddrRqVfdDeAcclVal, deacclTenthSec);
                _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitRqChangeVfdDeAccl, true);
            });
            Log($"Ghi D823 = {deacclTenthSec} và kích hoạt M4561 = 1.");
            RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "CMD_WRITE", "Ghi D823=" + deacclTenthSec + " và kích M" + PlcEthernetRegisterMap.BitRqChangeVfdDeAccl, "OK");
        }

        public async Task SetVfdJogFreqAsync(double freqHz)
        {
            if (_ioService == null) return;
            ushort regVal = (ushort)Math.Clamp(Math.Round(freqHz * 100), 0, 6000);
            _pendingVfdJogFreq = true;
            _vfdJogFreqSentTime = DateTime.UtcNow;

            await Task.Run(() =>
            {
                _ioService.WriteWord(SlmpTcpIoService.DevCodeD, PlcEthernetRegisterMap.AddrRqVfdJogFreqVal, regVal);
                _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitRqChangeVfdJogFreq, true);
            });
            Log($"Ghi D824 = {regVal} ({freqHz:F2} Hz) và kích hoạt M4573 = 1.");
            RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "CMD_WRITE", "Ghi D824=" + regVal + " và kích M" + PlcEthernetRegisterMap.BitRqChangeVfdJogFreq, "OK");
        }

        public async Task SetVfdJogAcclAsync(ushort accl)
        {
            if (_ioService == null) return;
            _pendingVfdJogAccl = true;
            _vfdJogAcclSentTime = DateTime.UtcNow;

            await Task.Run(() =>
            {
                _ioService.WriteWord(SlmpTcpIoService.DevCodeD, PlcEthernetRegisterMap.AddrRqVfdJogAcclVal, accl);
                _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitRqChangeVfdJogAccl, true);
            });
            Log($"Ghi D825 = {accl} và kích hoạt M4562 = 1.");
        }

        public async Task SetVfdJogDeAcclAsync(ushort deaccl)
        {
            if (_ioService == null) return;
            _pendingVfdJogDeAccl = true;
            _vfdJogDeAcclSentTime = DateTime.UtcNow;

            await Task.Run(() =>
            {
                _ioService.WriteWord(SlmpTcpIoService.DevCodeD, PlcEthernetRegisterMap.AddrRqVfdJogDeAcclVal, deaccl);
                _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitRqChangeVfdJogDeAccl, true);
            });
            Log($"Ghi D826 = {deaccl} và kích hoạt M4563 = 1.");
        }

        // ================================================================== //
        //  THAO TÁC TAY MANUAL IO (BĂNG TẢI, MOTOR, XYLANH)                  //
        // ================================================================== //

        public Task SetManualConveyorAsync(int mode) // 1=Fwd, 2=Bk, 0=Stop
        {
            if (_ioService == null) return Task.CompletedTask;
            RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "CMD_WRITE", "Manual conveyor mode=" + mode, "OK");
            return Task.Run(() =>
            {
                switch (mode)
                {
                    case 1:
                        _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitManualConvStop, false);
                        _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitManualRunConvBk, false);
                        _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitManualRunConvFd, true);
                        Log("Manual: Băng tải chạy THUẬN (M4564=1).");
                        break;
                    case 2:
                        _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitManualConvStop, false);
                        _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitManualRunConvFd, false);
                        _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitManualRunConvBk, true);
                        Log("Manual: Băng tải chạy NGHỊCH (M4565=1).");
                        break;
                    default:
                        _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitManualRunConvFd, false);
                        _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitManualRunConvBk, false);
                        _ioService.WriteBit(SlmpTcpIoService.DevCodeM, PlcEthernetRegisterMap.BitManualConvStop, true);
                        Log("Manual: DỪNG băng tải (M4566=1).");
                        break;
                }
            });
        }

        public Task SetManualMotorJogAsync(bool jogPlus, bool active)
        {
            if (_ioService == null) return Task.CompletedTask;
            int bit = jogPlus ? PlcEthernetRegisterMap.BitManualJogPlusMotor : PlcEthernetRegisterMap.BitManualJogMinusMotor;
            RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "CMD_WRITE", "Jog " + (jogPlus ? "+" : "-") + " -> M" + bit + " = " + (active ? 1 : 0), "OK");
            return Task.Run(() => _ioService.WriteBit(SlmpTcpIoService.DevCodeM, bit, active));
        }

        public Task SetManualSortNgCylinderAsync(bool push)
        {
            if (_ioService == null) return Task.CompletedTask;
            RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "CMD_WRITE", "Manual SNG cylinder push=" + (push ? 1 : 0), "OK");
            return Task.Run(() =>
            {
                _ioService.WriteBit(SlmpTcpIoService.DevCodeM, push ? PlcEthernetRegisterMap.BitManualSngCylBk : PlcEthernetRegisterMap.BitManualSngCylFd, false);
                _ioService.WriteBit(SlmpTcpIoService.DevCodeM, push ? PlcEthernetRegisterMap.BitManualSngCylFd : PlcEthernetRegisterMap.BitManualSngCylBk, true);
            });
        }

        public Task SetManualSortType1CylinderAsync(bool push)
        {
            if (_ioService == null) return Task.CompletedTask;
            RaisePlcFrame("PC->PLC", "PC (SCADA)", "PLC (FX5U)", "CMD_WRITE", "Manual ST1 cylinder push=" + (push ? 1 : 0), "OK");
            return Task.Run(() =>
            {
                _ioService.WriteBit(SlmpTcpIoService.DevCodeM, push ? PlcEthernetRegisterMap.BitManualSt1CylBk : PlcEthernetRegisterMap.BitManualSt1CylFd, false);
                _ioService.WriteBit(SlmpTcpIoService.DevCodeM, push ? PlcEthernetRegisterMap.BitManualSt1CylFd : PlcEthernetRegisterMap.BitManualSt1CylBk, true);
            });
        }

        private void Log(string msg)
        {
            Debug.WriteLine($"[PlcEthernetSyncService] {msg}");
            LogMessage?.Invoke(this, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}");
        }

        public void Dispose()
        {
            Disconnect();
            if (_ownsIoService)
            {
                _ioService?.Dispose();
            }
        }
    }
}
