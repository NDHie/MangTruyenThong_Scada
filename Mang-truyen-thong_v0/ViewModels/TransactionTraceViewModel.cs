using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MangTruyenThong.Models;
using MangTruyenThong.Models.Tracing;
using MangTruyenThong.Services;
using MangTruyenThong.Services.Tracing;
using MangTruyenThong.Utils;
using Microsoft.Win32;

namespace MangTruyenThong.ViewModels
{
    /// <summary>
    /// ViewModel cho Tab "Truy Vết Giao Dịch & Độ Trễ" trên Sidebar (Hình 4.5 & Hình 4.6 trong báo cáo).
    /// Tích hợp 4 hướng nghiên cứu E1–E4:
    /// - E1: Quản lý giao dịch ScanTransaction + Timeline mốc A->F / B->I + Cửa sổ bản tin bối cảnh.
    /// - E2: Hồ sơ ngữ nghĩa thiết bị + Chất lượng 4 chiều + Quy tắc chẩn đoán RULE-01..06.
    /// - E3: Phân rã độ trễ từng đoạn + Thống kê Min/Avg/Median(P50)/P95/Max + Xuất CSV.
    /// - E4: Ghi phiên thu (manifest.json + events.jsonl + images/) & Phát lại ngoại tuyến (Offline Replay).
    /// </summary>
    public partial class TransactionTraceViewModel : ObservableObject
    {
        private readonly SessionClock _liveClock;
        private readonly CameraTransactionCoordinator _coordinator;
        private readonly SemanticTagRegistry _tagRegistry;
        private readonly DiagnosticRuleEngine _ruleEngine;
        private readonly LatencyProfilerService _profiler;
        private readonly TransactionTraceService _traceService;
        private readonly SessionRecorderService _recorder;
        private readonly SessionReplayService _replayService;

        // Bộ đệm cô lập hoàn toàn cho Offline Replay (không chạm vào _liveClock hay _coordinator thật)
        private readonly FakeSessionClock _replayClock;
        private readonly CameraTransactionCoordinator _replayCoordinator;
        private readonly SemanticTagRegistry _replayTagRegistry;
        private readonly DiagnosticRuleEngine _replayRuleEngine;
        private readonly TransactionTraceService _replayTraceService;
        private readonly DispatcherTimer _periodicMonitorTimer;

        private bool _lastObservedD751;
        private volatile bool _isBulkLoadingReplay;
        private int _unassignedImgSeq;

        public Func<bool>? CanEnterReplayCheck { get; set; }
        public Action<bool>? SetReplayLockedCallback { get; set; }
        public Func<string>? GetGatewayIpFunc { get; set; }
        public Func<(bool Online, uint? MaxCacheAgeMs, ulong StaleCount)>? GetGatewayCacheTelemetryFunc { get; set; }

        public CameraTransactionCoordinator Coordinator => _coordinator;
        public CameraTransactionCoordinator ActiveCoordinator => IsReplayMode ? _replayCoordinator : _coordinator;
        public TransactionTraceService ActiveTraceService => IsReplayMode ? _replayTraceService : _traceService;
        public SemanticTagRegistry TagRegistry => _tagRegistry;
        public DiagnosticRuleEngine RuleEngine => _ruleEngine;
        public LatencyProfilerService Profiler => _profiler;
        public TransactionTraceService TraceService => _traceService;
        public SessionRecorderService Recorder => _recorder;

        // ---- Chuyển đổi 2 Sub-Tab (Hình 4.5 vs Hình 4.6) ----
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsTimelineTabSelected))]
        [NotifyPropertyChangedFor(nameof(IsLatencyTabSelected))]
        private int _activeSubTabIndex = 0;

        public bool IsTimelineTabSelected => ActiveSubTabIndex == 0;
        public bool IsLatencyTabSelected => ActiveSubTabIndex == 1;

        // ---- Trạng thái Phiên thu & Replay ----
        [ObservableProperty]
        private bool _isRecordingSession;

        [ObservableProperty]
        private bool _isReplayMode;

        [ObservableProperty]
        private string _sessionModeBadgeText = "LIVE OBSERVATION (QUAN SÁT TRỰC TIẾP)";

        [ObservableProperty]
        private string _sessionStatusText = "Sẵn sàng thu thập sự kiện đa giao thức hoặc nạp phiên Replay ngoại tuyến.";

        [ObservableProperty]
        private string _recorderCountersText = "Nhận: 0 | Đã ghi: 0 | Bị bỏ (Drop): 0";

        [ObservableProperty]
        private int _contextPaddingMs = 500;

        public ObservableCollection<int> AvailablePaddingOptions { get; } = new() { 200, 500, 1000, 2000 };

        // ---- Danh sách Giao dịch & Chi tiết Giao dịch đang chọn (Hình 4.5) ----
        public ObservableCollection<ScanTransaction> Transactions { get; } = new();

        [ObservableProperty]
        private ScanTransaction? _selectedTransaction;

        public ObservableCollection<UnifiedObservedEvent> SelectedPrimaryEvents { get; } = new();
        public ObservableCollection<UnifiedObservedEvent> SelectedContextEvents { get; } = new();

        [ObservableProperty]
        private UnifiedObservedEvent? _selectedContextEvent;

        public ObservableCollection<SemanticTagValue> SelectedEventSemanticTags { get; } = new();

        [ObservableProperty]
        private string _selectedTransactionSummary = "Chọn một giao dịch ở bảng bên trái để xem các mốc A→F, nhánh ảnh B→I và bản tin bối cảnh.";

        [ObservableProperty]
        private string _selectedBreakdownText = "A→B: -- | B→C: -- | C→D: -- | D→E: -- | A→F: -- | B→I: --";

        [ObservableProperty]
        private string _selectedImageStatusText = "Chưa chọn giao dịch";

        [ObservableProperty]
        private string _selectedQualityBadgeText = "Khung: -- | Hồ sơ: -- | Độ mới: -- | Liên kết: --";

        // ---- Thống kê Độ trễ, Cảnh báo Chẩn đoán & Hồ sơ Tag (Hình 4.6) ----
        public ObservableCollection<LatencySegmentStats> LatencyStats { get; } = new();
        public ObservableCollection<DiagnosticAlertItem> DiagnosticAlerts { get; } = new();
        public ObservableCollection<SemanticTagProfile> TagProfiles { get; } = new();

        [ObservableProperty]
        private int _totalTransactionsCount;

        [ObservableProperty]
        private int _okTransactionsCount;

        [ObservableProperty]
        private int _timeoutOrNgCount;

        [ObservableProperty]
        private int _missingOrAmbiguousImageCount;

        [ObservableProperty]
        private int _lateOrRejectedCount;

        [ObservableProperty]
        private bool _needsResync;

        [ObservableProperty]
        private string _segmentedOriginStatsText = "Auto: 0 | Manual: 0 | Benchmark: 0 | OK: 0 | NG: 0 | Timeout: 0 | Thiếu ảnh: 0";

        public Action? RequestLatencyPlotRefresh { get; set; }

        public TransactionTraceViewModel()
        {
            _liveClock = new SessionClock();
            _coordinator = new CameraTransactionCoordinator(_liveClock);
            _tagRegistry = new SemanticTagRegistry();
            _ruleEngine = new DiagnosticRuleEngine(_tagRegistry);
            _profiler = new LatencyProfilerService();
            _traceService = new TransactionTraceService(_liveClock, _coordinator, _tagRegistry, _ruleEngine, _profiler);
            _recorder = new SessionRecorderService(_liveClock);
            _replayService = new SessionReplayService();

            _replayClock = new FakeSessionClock("SES_REPLAY");
            _replayCoordinator = new CameraTransactionCoordinator(_replayClock);
            _replayTagRegistry = new SemanticTagRegistry();
            _replayRuleEngine = new DiagnosticRuleEngine(_replayTagRegistry);
            _replayTraceService = new TransactionTraceService(_replayClock, _replayCoordinator, _replayTagRegistry, _replayRuleEngine, _profiler);

            _traceService.EventRecorded += OnTraceEventRecorded;
            _traceService.AlertRaised += OnTraceAlertRaised;
            _coordinator.TransactionUpdated += OnCoordinatorTransactionUpdated;

            _periodicMonitorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _periodicMonitorTimer.Tick += (_, _) =>
            {
                if (IsReplayMode) return;
                _coordinator.CheckTimeouts();
                NeedsResync = _coordinator.NeedsResync;
                var staleAlerts = _ruleEngine.CheckStaleTags(_liveClock.ElapsedMicroseconds, _liveClock.UtcNow, 3000);
                foreach (var alert in staleAlerts)
                {
                    OnTraceAlertRaised(this, alert);
                }
            };
            _periodicMonitorTimer.Start();

            RefreshTagProfilesList();
            RefreshLatencyStatistics();
        }

        /// <summary>
        /// Kết nối không xâm lấn (Event Tap) vào các dịch vụ đang chạy trên MainViewModel.
        /// Khi ở chế độ Replay (IsReplayMode == true), ngắt nhận sự kiện từ thiết bị thật.
        /// </summary>
        public void AttachLiveSources(
            PlcSlmpViewModel plcVm,
            IMatrix220Service matrix220,
            IRs485RmtService rs485Rmt,
            IPulseDecoderService pulseDecoder,
            EthernetSnifferViewModel ethSnifferVm)
        {
            if (plcVm?.SyncService != null)
            {
                plcVm.SyncService.SnapshotUpdated += (_, snap) =>
                {
                    if (IsReplayMode) return;
                    bool d751 = snap.IsBarcodeTriggerRequested;
                    if (d751 && !_lastObservedD751)
                    {
                        _coordinator.TryBeginTransaction(
                            TransactionOrigin.PlcAutoD751,
                            plcVm.SyncService.EffectiveResultHoldMs,
                            out ScanTransaction? _,
                            snap.ReturnBarcodeDataNotReq);
                    }
                    else if (!d751 && _lastObservedD751)
                    {
                        _coordinator.OnPlcD751Observed(false);
                    }
                    _lastObservedD751 = d751;
                };

                plcVm.SyncService.BarcodeWriteStarting += (_, _) =>
                {
                    if (IsReplayMode) return;
                    var active = _coordinator.ActiveTransaction;
                    if (active != null)
                    {
                        _coordinator.MarkPlcWriteStarted(active.TransactionId);
                    }
                };

                plcVm.SyncService.BarcodeHandshakeCompleted += (_, res) =>
                {
                    if (IsReplayMode) return;
                    var active = _coordinator.ActiveTransaction;
                    if (active != null)
                    {
                        if (!active.MilestoneD_Us.HasValue)
                        {
                            _coordinator.MarkPlcWriteStarted(active.TransactionId);
                        }
                        _coordinator.MarkPlcWriteAcked(active.TransactionId);
                        if (active.Origin != TransactionOrigin.PlcAutoD751)
                        {
                            _coordinator.CompleteManualOrBenchmarkHold(active.TransactionId);
                        }
                    }
                };
            }

            if (matrix220 != null)
            {
                matrix220.TxFrameEmitted += bytes =>
                {
                    if (IsReplayMode) return;
                    if (bytes != null && bytes.Length == 1 && bytes[0] == 0x54 &&
                        _coordinator.ActiveTransaction != null &&
                        !_coordinator.ActiveTransaction.MilestoneB_Us.HasValue)
                    {
                        _coordinator.MarkTriggerSent(_coordinator.ActiveTransaction.TransactionId);
                    }
                };

                // Ghi nhận mốc C ngay trên luồng nhận socket (trước _uiContext.Post)
                matrix220.RawBarcodeCaptured += (_, code, sym, rawFrame) =>
                {
                    if (IsReplayMode) return;
                    int bType = PlcSlmpViewModel.ClassifyBarcode(code, sym);
                    string hex = BitConverter.ToString(rawFrame ?? Array.Empty<byte>()).Replace("-", " ");
                    _coordinator.OnBarcodePacketObserved(code ?? "NO_READ", bType, bType > 1, hex);
                };

                // Chỉ xử lý tín hiệu timeout nội bộ từ OnResponseTimeout
                matrix220.BarcodeReceived += (code, sym, _) =>
                {
                    if (IsReplayMode) return;
                    if (string.Equals(code, "NO_READ", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(sym, "NONE", StringComparison.OrdinalIgnoreCase) &&
                        _coordinator.ActiveTransaction != null)
                    {
                        _coordinator.ForceTimeoutActiveTransaction();
                    }
                };

                // Ghi nhận mốc I ngay trên luồng socket (trước PostToUi, decode BitmapImage & AutoSaveJpeg)
                matrix220.RawImageCaptured += (_, imgBytes) =>
                {
                    if (IsReplayMode) return;
                    string? relPath = null;
                    if (_recorder.IsRecording)
                    {
                        bool canMatch = _coordinator.CanAcceptImageNow() && _coordinator.ActiveTransaction != null;
                        string fileKey = canMatch
                            ? _coordinator.ActiveTransaction!.TransactionId
                            : $"UNASSIGNED-{++_unassignedImgSeq:D4}";
                        relPath = _recorder.SaveTransactionImage(fileKey, imgBytes);
                        if (string.IsNullOrEmpty(relPath) && _recorder.HasWriteError)
                        {
                            SessionStatusText = $"[LỖI GHI ẢNH] {_recorder.LastWriteErrorMessage}";
                        }
                    }
                    _coordinator.OnImageFrameObserved(imgBytes, relPath);
                };
            }

            if (rs485Rmt != null)
            {
                rs485Rmt.FrameDecoded += (_, frame) =>
                {
                    if (IsReplayMode || frame == null || frame.RawBytes == null || frame.RawBytes.Length == 0) return;
                    string hex = BitConverter.ToString(frame.RawBytes).Replace("-", " ");
                    _traceService.RecordContextPacket(
                        source: "SNIFFER_RS485",
                        eventType: "RS485_FRAME",
                        customMonotonicUs: null,
                        rawBytesHex: hex,
                        summary: frame.ParsedSummary ?? $"RS-485 ({frame.RawBytes.Length}B)",
                        rawBytes: frame.RawBytes,
                        isModbusRequest: frame.IsMasterRequest,
                        rmtDurations: frame.Durations?.ToArray(),
                        rmtLevels: frame.Levels?.ToArray());
                };
            }

            if (pulseDecoder != null)
            {
                pulseDecoder.FrameDecoded += (_, e) =>
                {
                    if (IsReplayMode || e == null || e.DecodedBytes == null || e.DecodedBytes.Length == 0) return;
                    string hex = BitConverter.ToString(e.DecodedBytes).Replace("-", " ");
                    string dir = e.Channel == 0 ? "Master Tx (HMI->PLC)" : "Slave Rx (PLC->HMI)";
                    _traceService.RecordContextPacket(
                        source: "SNIFFER_RS422",
                        eventType: "RS422_FRAME",
                        customMonotonicUs: null,
                        rawBytesHex: hex,
                        summary: $"RS-422 {dir}: {hex} ({e.BaudRate} bps, {e.DetectedParity})",
                        rmtDurations: e.OriginalPacket?.Durations?.ToArray(),
                        rmtLevels: e.OriginalPacket?.Levels?.ToArray());
                };
            }

            if (ethSnifferVm != null)
            {
                ethSnifferVm.RawPacketObserved += pkt =>
                {
                    if (IsReplayMode || pkt == null) return;
                    string gwIp = GetGatewayIpFunc?.Invoke() ?? "192.168.3.80";
                    bool isGatewayCacheRead = pkt.IsModbusTcpReadResponse &&
                                              pkt.SourcePort == 502 &&
                                              string.Equals(pkt.SourceIp, gwIp, StringComparison.OrdinalIgnoreCase);
                    string summaryText = $"[{pkt.Protocol}] {pkt.Source} -> {pkt.Destination} | {pkt.Summary}";
                    uint? gwCacheAgeMs = null;
                    bool? gwCacheFresh = null;
                    if (isGatewayCacheRead && GetGatewayCacheTelemetryFunc != null)
                    {
                        var tel = GetGatewayCacheTelemetryFunc();
                        if (tel.Online && tel.MaxCacheAgeMs.HasValue)
                        {
                            gwCacheAgeMs = tel.MaxCacheAgeMs.Value;
                            gwCacheFresh = tel.StaleCount == 0 && tel.MaxCacheAgeMs.Value <= 3000;
                            summaryText += $" [GWCP CacheAge={tel.MaxCacheAgeMs.Value} ms, Stale={tel.StaleCount}]";
                        }
                    }

                    var recordedEv = _traceService.RecordContextPacket(
                        source: "SNIFFER_ETH",
                        eventType: "ETH_PACKET",
                        customMonotonicUs: null,
                        rawBytesHex: pkt.PayloadHex,
                        summary: summaryText,
                        rawBytes: pkt.RawPayloadBytes,
                        isFromGatewayCache: isGatewayCacheRead,
                        captureTimestampUtc: pkt.CaptureTimestampUtc != default ? pkt.CaptureTimestampUtc : DateTimeOffset.UtcNow,
                        captureTimestampKind: "NpcapDriver");
                    if (gwCacheAgeMs.HasValue)
                    {
                        recordedEv.Quality.ObservedGatewayCacheAgeMs = gwCacheAgeMs;
                        recordedEv.Quality.GatewayCacheFresh = gwCacheFresh;
                    }
                };
            }
        }

        [RelayCommand]
        private void SelectTimelineSubTab() => ActiveSubTabIndex = 0;

        [RelayCommand]
        private void SelectLatencySubTab()
        {
            ActiveSubTabIndex = 1;
            RefreshLatencyStatistics();
        }

        partial void OnContextPaddingMsChanged(int value)
        {
            RefreshSelectedTransactionDetails();
        }

        partial void OnSelectedTransactionChanged(ScanTransaction? value)
        {
            RefreshSelectedTransactionDetails();
        }

        partial void OnSelectedContextEventChanged(UnifiedObservedEvent? value)
        {
            SelectedEventSemanticTags.Clear();
            if (value == null)
            {
                SelectedQualityBadgeText = "Khung: -- | Hồ sơ: -- | Độ mới: -- | Liên kết: --";
                return;
            }

            SelectedQualityBadgeText = value.Quality.SummaryText;
            foreach (var tag in value.SemanticTags)
            {
                SelectedEventSemanticTags.Add(tag);
            }
        }

        [RelayCommand]
        private void StartRecordingSession()
        {
            if (IsReplayMode)
            {
                SessionStatusText = "Đang ở chế độ Replay ngoại tuyến — hãy thoát Replay trước khi ghi phiên mới.";
                return;
            }

            string baseDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RecordedSessions");
            string dir = _recorder.StartSession(baseDir, new SessionConfigInfo
            {
                ContextWindowPaddingMs = ContextPaddingMs
            });
            IsRecordingSession = true;
            SessionModeBadgeText = "RECORDING SESSION (ĐANG GHI PHIÊN)";
            SessionStatusText = $"Đang ghi phiên thu vào: {dir}";
            UpdateRecorderCounterText();
        }

        [RelayCommand]
        private async Task StopRecordingSessionAsync()
        {
            if (!_recorder.IsRecording) return;
            var manifest = await _recorder.StopAndFlushAsync(_coordinator.Transactions.Count);
            IsRecordingSession = false;
            SessionModeBadgeText = "LIVE OBSERVATION (ĐÃ LƯU PHIÊN)";
            SessionStatusText = $"Đã lưu phiên [{manifest.SessionId}]: {manifest.EventsRecorded} sự kiện, {manifest.TotalTransactions} giao dịch tại {_recorder.CurrentSessionDirectory}";
            UpdateRecorderCounterText();
        }

        [RelayCommand]
        private void ConfirmResync()
        {
            if (IsReplayMode) return;
            _coordinator.ConfirmResync("Người vận hành đã kiểm tra camera/kết nối và xác nhận sẵn sàng");
            NeedsResync = _coordinator.NeedsResync;
            SessionStatusText = "Đã xác nhận đồng bộ lại (ConfirmResync) — Hệ thống sẵn sàng nhận giao dịch mới.";
        }

        public async Task FlushRecordingOnClosingAsync()
        {
            if (_recorder.IsRecording)
            {
                await _recorder.StopAndFlushAsync(_coordinator.Transactions.Count, isIncomplete: true);
                IsRecordingSession = false;
            }
        }

        [RelayCommand]
        private async Task OpenReplaySessionAsync()
        {
            if (CanEnterReplayCheck != null && !CanEnterReplayCheck())
            {
                SessionStatusText = "Hãy ngắt kết nối PLC, Matrix 220, Benchmark và Ethernet Sniffer trước khi vào chế độ Offline Replay.";
                return;
            }

            var dlg = new OpenFileDialog
            {
                Title = "Chọn tệp manifest.json hoặc events.jsonl của phiên thu cần phát lại",
                Filter = "Tệp phiên thu (manifest.json;events.jsonl)|manifest.json;events.jsonl|Tất cả tệp (*.*)|*.*"
            };

            if (dlg.ShowDialog() != true) return;
            string? folder = Path.GetDirectoryName(dlg.FileName);
            if (string.IsNullOrWhiteSpace(folder)) return;

            if (_recorder.IsRecording)
            {
                await _recorder.StopAndFlushAsync(_coordinator.Transactions.Count, isIncomplete: false);
                IsRecordingSession = false;
            }

            IsReplayMode = true;
            SetReplayLockedCallback?.Invoke(true);
            SessionModeBadgeText = "OFFLINE REPLAY MODE (PHÁT LẠI NGOẠI TUYẾN — KHÓA LỆNH THIẾT BỊ)";

            _isBulkLoadingReplay = true;
            SessionReplayResult res;
            try
            {
                res = await _replayService.LoadAndReplayAsync(folder, _replayTraceService);
            }
            finally
            {
                _isBulkLoadingReplay = false;
            }
            SyncUiFromTraceService();

            string warn = string.Empty;
            if (res.HasMissingManifestWarning) warn += " | CẢNH BÁO: Thiếu manifest.json";
            if (res.IsIncompleteSessionWarning) warn += " | CẢNH BÁO: Phiên dừng bất thường (INCOMPLETE)";

            SessionStatusText = res.Success
                ? $"[REPLAY AN TOÀN] Đã tái hiện {res.EventsReplayed} sự kiện, {res.TransactionsReconstructed} giao dịch từ '{Path.GetFileName(folder)}' (Bỏ qua dòng lỗi: {res.CorruptedLinesSkipped}, Thiếu file ảnh: {res.MissingImageFilesCount}){warn}."
                : $"[LỖI REPLAY] {res.ErrorMessage}";
        }

        [RelayCommand]
        private void ExitReplayMode()
        {
            IsReplayMode = false;
            _replayTraceService.IsReplayMode = false;
            _replayTraceService.ClearSession();
            SetReplayLockedCallback?.Invoke(false);
            SyncUiFromTraceService();
            SessionModeBadgeText = "LIVE OBSERVATION (QUAN SÁT TRỰC TIẾP)";
            SessionStatusText = "Đã thoát chế độ Replay ngoại tuyến — quay lại quan sát trực tiếp (không tự động kết nối lại thiết bị).";
        }

        /// <summary>
        /// Sinh bộ phiên thực nghiệm chuẩn gồm đủ các kịch bản (Bình thường, Ảnh đến trước mã, Thiếu ảnh, Camera Timeout + Kết quả muộn, Khung sai CRC, Dữ liệu bối cảnh RS-485/RS-422/Ethernet)
        /// phục vụ kiểm tra nhanh trên giao diện, lưu phiên thu thật và chụp Hình 4.5 & Hình 4.6 cho báo cáo.
        /// </summary>
        [RelayCommand]
        private async Task RunVerificationScenarioSuiteAsync()
        {
            string baseDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RecordedSessions");
            var simClock = new FakeSessionClock($"SES_LAB_{DateTime.Now:HHmmss}");
            var simCoord = new CameraTransactionCoordinator(simClock);
            var simReg = new SemanticTagRegistry();
            var simRules = new DiagnosticRuleEngine(simReg);
            var simTrace = new TransactionTraceService(simClock, simCoord, simReg, simRules, _profiler);
            var simRec = new SessionRecorderService(simClock);

            string folder = simRec.StartSession(baseDir, new SessionConfigInfo { ContextWindowPaddingMs = ContextPaddingMs });
            simTrace.EventRecorded += (_, ev) => simRec.EnqueueEvent(ev);

            byte[] WithCrc(params byte[] payload)
            {
                ushort crc = Crc16Utility.CalculateCRC16(payload, 0, payload.Length);
                var full = new byte[payload.Length + 2];
                Array.Copy(payload, full, payload.Length);
                full[payload.Length] = (byte)(crc & 0xFF);
                full[payload.Length + 1] = (byte)((crc >> 8) & 0xFF);
                return full;
            }

            // 1. 5 giao dịch chuẩn từ D751=1 với các thông số thực tế và bản tin bối cảnh RS-485 (Delta VFD) / RS-422 (HMI) / Ethernet (SLMP & Gateway)
            string[] sampleCodes = { "8935001234567", "CODE128-BOX-A01", "8935009876543", "QR-PALLET-2026", "8935004567890" };
            int[] sampleTypes = { 2, 3, 2, 4, 2 };
            int[] sampleBcUs = { 18_400, 19_100, 17_800, 21_200, 18_700 };
            int[] sampleBiUs = { 23_500, 24_100, 22_400, 26_800, 23_900 };

            for (int i = 0; i < sampleCodes.Length; i++)
            {
                simClock.AdvanceMicroseconds(200_000);
                simCoord.TryBeginTransaction(TransactionOrigin.PlcAutoD751, 500, out var tx);
                simClock.AdvanceMicroseconds(2_400 + i * 200);
                simCoord.MarkTriggerSent(tx!.TransactionId);

                // Bản tin bối cảnh RS-485: PLC hỏi tần số thực tế VFD 0x2103
                simClock.AdvanceMicroseconds(6_000);
                byte[] reqVfd = WithCrc(0x02, 0x03, 0x21, 0x03, 0x00, 0x02);
                simTrace.RecordContextPacket("SNIFFER_RS485", "RS485_FRAME", simClock.ElapsedMicroseconds,
                    BitConverter.ToString(reqVfd).Replace("-", " "), "Request VFD 0x2103..0x2104",
                    rawBytes: reqVfd, isModbusRequest: true, rmtDurations: new[] { 104, 208, 104, 312 }, rmtLevels: new byte[] { 0, 1, 0, 1 });

                simClock.AdvanceMicroseconds(sampleBcUs[i] - 6_000);
                simCoord.OnBarcodePacketObserved(sampleCodes[i], sampleTypes[i], true,
                    BitConverter.ToString(Encoding.ASCII.GetBytes(sampleCodes[i])).Replace("-", " "));

                // Phản hồi bối cảnh RS-485: VFD trả tần số 25.00 Hz (2500 = 0x09C4) và dòng 1.8 A (18 = 0x0012)
                simClock.AdvanceMicroseconds(2_000);
                byte[] respVfd = WithCrc(0x02, 0x03, 0x04, 0x09, 0xC4, 0x00, 0x12);
                simTrace.RecordContextPacket("SNIFFER_RS485", "RS485_FRAME", simClock.ElapsedMicroseconds,
                    BitConverter.ToString(respVfd).Replace("-", " "), "Response VFD 25.00 Hz, 1.8 A",
                    rawBytes: respVfd, isModbusRequest: false, rmtDurations: new[] { 104, 104, 208, 416 }, rmtLevels: new byte[] { 0, 1, 0, 1 });

                // Ảnh JPEG đến ở mốc B->I
                int remainToImg = Math.Max(1000, sampleBiUs[i] - sampleBcUs[i] - 2_000);
                simClock.AdvanceMicroseconds(remainToImg);
                byte[] dummyJpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)i, 0xFF, 0xD9 };
                string relImg = simRec.SaveTransactionImage(tx.TransactionId, dummyJpeg);
                simCoord.OnImageFrameObserved(dummyJpeg, relImg);

                // Bản tin bối cảnh RS-422 (HMI <-> PLC) & Ethernet Gateway Cache
                simClock.AdvanceMicroseconds(1_100);
                simTrace.RecordContextPacket("SNIFFER_RS422", "RS422_FRAME", simClock.ElapsedMicroseconds,
                    "02 30 31 30 45 30 32 03 36 43", "RS-422 Master Tx (HMI GS2107 -> PLC CPU): Đọc vùng nhớ D0..D1",
                    rmtDurations: new[] { 17, 34, 17, 51 }, rmtLevels: new byte[] { 0, 1, 0, 1 });

                simCoord.MarkPlcWriteStarted(tx.TransactionId);
                simClock.AdvanceMicroseconds(5_200 + i * 150);
                simCoord.MarkPlcWriteAcked(tx.TransactionId);

                if (i == 2)
                {
                    // Kịch bản bản tin đọc từ cache ESP32 Gateway (:502) -> GatewayCachedUnknownAge
                    simTrace.RecordContextPacket("SNIFFER_ETH", "ETH_PACKET", simClock.ElapsedMicroseconds,
                        "00 01 00 00 00 05 02 03 02 09 C4", "Modbus TCP :502 Response từ ESP32 Gateway Cache (Unit 2 -> 25.00 Hz)",
                        rawBytes: respVfd, isModbusRequest: false, isFromGatewayCache: true,
                        captureTimestampUtc: simClock.UtcNow, captureTimestampKind: "NpcapDriver");
                }

                simClock.AdvanceMicroseconds(508_000);
                simCoord.OnPlcD751Observed(false);
            }

            // 2. Kịch bản Giao dịch thiếu ảnh (MissingImageTimeout)
            simClock.AdvanceMicroseconds(150_000);
            simCoord.TryBeginTransaction(TransactionOrigin.PlcAutoD751, 500, out var txNoImg);
            simClock.AdvanceMicroseconds(2_600);
            simCoord.MarkTriggerSent(txNoImg!.TransactionId);
            simClock.AdvanceMicroseconds(18_900);
            simCoord.OnBarcodePacketObserved("8935007770001", 2, true, "38 39 33");
            simCoord.MarkPlcWriteStarted(txNoImg.TransactionId);
            simClock.AdvanceMicroseconds(5_100);
            simCoord.MarkPlcWriteAcked(txNoImg.TransactionId);
            simClock.AdvanceMicroseconds(1_600_000);
            simCoord.OnPlcD751Observed(false);
            simCoord.CheckTimeouts();

            // 3. Kịch bản Khung RS-485 sai CRC (RULE-01) + Camera Timeout (RULE-04) + Kết quả đến muộn (RULE-05)
            simClock.AdvanceMicroseconds(100_000);
            simCoord.TryBeginTransaction(TransactionOrigin.PlcAutoD751, 500, out var txTimeout);
            simClock.AdvanceMicroseconds(2_500);
            simCoord.MarkTriggerSent(txTimeout!.TransactionId);
            simClock.AdvanceMicroseconds(200_000);
            byte[] badCrcFrame = new byte[] { 0x02, 0x03, 0x02, 0x13, 0x88, 0xFF, 0x00 };
            simTrace.RecordContextPacket("SNIFFER_RS485", "RS485_FRAME", simClock.ElapsedMicroseconds,
                "02 03 02 13 88 FF 00", "Khung phản hồi VFD bị nhiễu sai CRC-16",
                rawBytes: badCrcFrame, isModbusRequest: false);
            simClock.AdvanceMicroseconds(3_000_000);
            simCoord.CheckTimeouts();

            simClock.AdvanceMicroseconds(120_000);
            simCoord.OnBarcodePacketObserved("LATE-AFTER-TIMEOUT-01", 3, true, "4C 41 54 45");

            await simRec.StopAndFlushAsync(simCoord.Transactions.Count);

            // Phát lại phiên vừa tạo lên giao diện chính để người dùng kiểm tra trực quan
            if (CanEnterReplayCheck != null && !CanEnterReplayCheck())
            {
                SessionStatusText = $"Đã tạo phiên mẫu tại {folder}, nhưng chưa nạp Replay vì thiết bị thật đang kết nối.";
                return;
            }
            IsReplayMode = true;
            SetReplayLockedCallback?.Invoke(true);
            SessionModeBadgeText = "OFFLINE REPLAY MODE (PHIÊN KIỂM CHỨNG E1–E4 — KHÓA LỆNH THIẾT BỊ)";
            _isBulkLoadingReplay = true;
            SessionReplayResult replayRes;
            try
            {
                replayRes = await _replayService.LoadAndReplayAsync(folder, _replayTraceService);
            }
            finally
            {
                _isBulkLoadingReplay = false;
            }
            SyncUiFromTraceService();

            SessionStatusText = $"Đã tạo và nạp phiên kiểm chứng chuẩn ({replayRes.TransactionsReconstructed} giao dịch, {replayRes.EventsReplayed} sự kiện) tại: {folder}";
        }

        [RelayCommand]
        private void ExportLatencyCsv()
        {
            var dlg = new SaveFileDialog
            {
                Title = "Xuất báo cáo phân rã độ trễ (Bảng 5.4 & mẫu chi tiết)",
                Filter = "Tệp CSV (*.csv)|*.csv",
                FileName = $"SCADA_Latency_Report_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };

            if (dlg.ShowDialog() != true) return;

            var exportTx = ActiveCoordinator.Transactions;
            var stats = _profiler.ComputeSegmentStats(exportTx);
            var sb = new StringBuilder();
            sb.AppendLine("# 1. BANG TONG HOP PHAN RA DO TRE THEO DOAN (BANG 5.4)");
            sb.Append(_profiler.ExportSummaryCsv(stats));
            sb.AppendLine();
            sb.AppendLine("# 2. DU LIEU TUNG MAU GIAO DICH (SAMPLE BREAKDOWN)");
            sb.Append(_profiler.ExportSamplesCsv(exportTx));

            File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
            SessionStatusText = $"Đã xuất báo cáo độ trễ ({exportTx.Count} mẫu) ra: {dlg.FileName}";
        }

        [RelayCommand]
        private void ExportTagProfilesJson()
        {
            var dlg = new SaveFileDialog
            {
                Title = "Xuất hồ sơ ngữ nghĩa thiết bị (device_profiles.v1.json)",
                Filter = "Tệp JSON (*.json)|*.json",
                FileName = "device_profiles.v1.json"
            };

            if (dlg.ShowDialog() != true) return;
            File.WriteAllText(dlg.FileName, _tagRegistry.ExportToJson(), Encoding.UTF8);
            SessionStatusText = $"Đã xuất {TagProfiles.Count} hồ sơ ngữ nghĩa thiết bị ra: {dlg.FileName}";
        }

        private void OnTraceEventRecorded(object? sender, UnifiedObservedEvent ev)
        {
            if (_recorder.IsRecording)
            {
                _recorder.EnqueueEvent(ev);
            }
            if (_isBulkLoadingReplay) return;

            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                UpdateRecorderCounterText();
                LateOrRejectedCount = _coordinator.LateOrUnsolicitedBarcodeCount + _coordinator.RejectedBusyCount;
            });
        }

        private void OnTraceAlertRaised(object? sender, DiagnosticAlertItem alert)
        {
            if (_isBulkLoadingReplay) return;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                DiagnosticAlerts.Insert(0, alert);
                while (DiagnosticAlerts.Count > 200)
                {
                    DiagnosticAlerts.RemoveAt(DiagnosticAlerts.Count - 1);
                }
            });
        }

        private void OnCoordinatorTransactionUpdated(object? sender, ScanTransaction tx)
        {
            if (_isBulkLoadingReplay) return;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                var existing = Transactions.FirstOrDefault(t => t.TransactionId == tx.TransactionId);
                if (existing == null)
                {
                    Transactions.Insert(0, tx);
                    if (SelectedTransaction == null)
                    {
                        SelectedTransaction = tx;
                    }
                }

                if (ReferenceEquals(SelectedTransaction, tx))
                {
                    RefreshSelectedTransactionDetails();
                }

                RefreshLatencyStatistics();
            });
        }

        private void SyncUiFromTraceService()
        {
            var activeCoord = ActiveCoordinator;
            var activeRules = IsReplayMode ? _replayRuleEngine : _ruleEngine;

            Transactions.Clear();
            foreach (var tx in activeCoord.Transactions.Reverse())
            {
                Transactions.Add(tx);
            }

            DiagnosticAlerts.Clear();
            foreach (var alert in activeRules.Alerts)
            {
                DiagnosticAlerts.Add(alert);
            }

            NeedsResync = activeCoord.NeedsResync;
            SelectedTransaction = Transactions.FirstOrDefault();
            RefreshLatencyStatistics();
            UpdateRecorderCounterText();
        }

        private void RefreshSelectedTransactionDetails()
        {
            SelectedPrimaryEvents.Clear();
            SelectedContextEvents.Clear();
            SelectedEventSemanticTags.Clear();

            var tx = SelectedTransaction;
            if (tx == null)
            {
                SelectedTransactionSummary = "Chọn một giao dịch ở bảng bên trái để xem các mốc A→F, nhánh ảnh B→I và bản tin bối cảnh.";
                SelectedBreakdownText = "A→B: -- | B→C: -- | C→D: -- | D→E: -- | A→F: -- | B→I: --";
                SelectedImageStatusText = "Chưa chọn giao dịch";
                return;
            }

            foreach (var pev in tx.PrimaryEvents)
            {
                SelectedPrimaryEvents.Add(pev);
            }

            var ctxList = ActiveTraceService.GetContextEventsForTransaction(tx, ContextPaddingMs);
            foreach (var cev in ctxList)
            {
                SelectedContextEvents.Add(cev);
            }

            var bd = _profiler.ComputeBreakdown(tx);
            string Fmt(double? v) => v.HasValue ? $"{v.Value:F2} ms" : "N/A";
            SelectedBreakdownText =
                $"A→B: {Fmt(bd.SegmentAB_Ms)} | B→C: {Fmt(bd.SegmentBC_Ms)} | C→D: {Fmt(bd.SegmentCD_Ms)} | D→E: {Fmt(bd.SegmentDE_Ms)} | A→F: {Fmt(bd.SegmentAF_Ms)} (Hold D2500={bd.ConfiguredHoldTimeMs}ms) | B→I (Ảnh): {Fmt(bd.SegmentBI_Ms)}";

            SelectedImageStatusText = tx.ImageStatus switch
            {
                ImageMatchStatus.MatchedInTransactionWindow => $"GHÉP ĐÚNG TRONG CỬA SỔ GIAO DỊCH ({tx.ImageRelativePath})",
                ImageMatchStatus.MissingImageTimeout => "THIẾU ẢNH (ĐÃ ĐÓNG CỬA SỔ 1500ms — KHÔNG NHẬN ẢNH LƯỢT SAU)",
                ImageMatchStatus.AmbiguousMultipleImages => $"MƠ HỒ ({tx.MatchedImageCount} ẢNH TRONG CÙNG CỬA SỔ)",
                ImageMatchStatus.WaitingImage => "ĐANG CHỜ ẢNH JPEG (:1000)...",
                _ => tx.ImageStatus.ToString()
            };

            SelectedTransactionSummary =
                $"[{tx.TransactionId}] Nguồn: {tx.OriginText} | Trạng thái: {tx.State} | Mã: '{tx.BarcodeText}' ({tx.BarcodeTypeText}) | Bản tin bối cảnh (±{ContextPaddingMs}ms): {SelectedContextEvents.Count} gói";

            SelectedContextEvent = SelectedContextEvents.FirstOrDefault() ?? SelectedPrimaryEvents.FirstOrDefault();
        }

        private void RefreshLatencyStatistics()
        {
            var activeCoord = ActiveCoordinator;
            var allTx = activeCoord.Transactions;
            var originSummary = _profiler.ComputeOriginSummary(allTx);

            TotalTransactionsCount = originSummary.TotalCount;
            OkTransactionsCount = originSummary.OkCount;
            TimeoutOrNgCount = originSummary.TimeoutCount + originSummary.NgCount;
            MissingOrAmbiguousImageCount = allTx.Count(t =>
                t.ImageStatus == ImageMatchStatus.MissingImageTimeout ||
                t.ImageStatus == ImageMatchStatus.AmbiguousMultipleImages);
            LateOrRejectedCount = activeCoord.LateOrUnsolicitedBarcodeCount + activeCoord.RejectedBusyCount;
            SegmentedOriginStatsText =
                $"Auto: {originSummary.AutoCount} | Manual: {originSummary.ManualCount} | Benchmark: {originSummary.BenchmarkCount} | OK: {originSummary.OkCount} | NG: {originSummary.NgCount} | Timeout: {originSummary.TimeoutCount} | Thiếu ảnh: {originSummary.MissingImageCount}";

            var stats = _profiler.ComputeSegmentStats(allTx);
            LatencyStats.Clear();
            foreach (var s in stats)
            {
                LatencyStats.Add(s);
            }

            RequestLatencyPlotRefresh?.Invoke();
        }

        private void RefreshTagProfilesList()
        {
            TagProfiles.Clear();
            foreach (var p in _tagRegistry.AllProfiles)
            {
                TagProfiles.Add(p);
            }
        }

        private void UpdateRecorderCounterText()
        {
            string errPart = _recorder.HasWriteError ? $" | LỖI GHI: {_recorder.WriteErrorCount}" : "";
            RecorderCountersText =
                $"Nhận: {_recorder.EventsReceived} | Hàng đợi: {_recorder.EventsEnqueued} | Đã ghi: {_recorder.EventsRecorded} | Drop: {_recorder.EventsDropped}{errPart} | RAM: {ActiveTraceService.AllEvents.Count}";
        }
    }
}
