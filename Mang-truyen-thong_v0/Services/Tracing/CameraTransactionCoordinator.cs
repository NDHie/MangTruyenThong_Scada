using System;
using System.Collections.Generic;
using System.Threading;
using MangTruyenThong.Models.Tracing;

namespace MangTruyenThong.Services.Tracing
{
    /// <summary>
    /// Bộ điều phối tập trung cho mọi giao dịch quét mã vạch và ghép ảnh Matrix 220 (Hướng E1).
    /// Đảm bảo:
    /// - Mỗi thời điểm chỉ có tối đa 1 giao dịch camera đang hoạt động.
    /// - Chặn tranh chấp giữa chu kỳ tự động (D751=1), trigger tay và benchmark.
    /// - Đóng khung cửa sổ ghép ảnh theo giao dịch (không mở vô thời hạn khi thiếu ảnh).
    /// - Cô lập kết quả mã vạch đến muộn sau timeout (LateOrRejected).
    /// </summary>
    public sealed class CameraTransactionCoordinator
    {
        private readonly ISessionClock _clock;
        private readonly object _lock = new();
        private readonly List<ScanTransaction> _transactions = new();
        private readonly List<UnifiedObservedEvent> _emittedEvents = new();

        private ScanTransaction? _activeTransaction;
        private int _txSequence;
        private long _eventSequence;
        private long? _lastTimeoutMonotonicUs;
        private bool _lastD751State;
        private bool _isBenchmarkSessionActive;

        public int BarcodeTimeoutMs { get; set; } = 3000;
        public int ImageWaitWindowMs { get; set; } = 1500;
        public int LateResultGuardWindowMs { get; set; } = 500;
        public int PlcClearSafetyTimeoutMs { get; set; } = 5000;

        public int RejectedBusyCount { get; private set; }
        public int LateOrUnsolicitedBarcodeCount { get; private set; }
        public int UnassignedImageCount { get; private set; }
        public bool NeedsResync { get; private set; }
        public bool IsBenchmarkSessionActive { get { lock (_lock) return _isBenchmarkSessionActive; } }

        public event EventHandler<UnifiedObservedEvent>? EventEmitted;
        public event EventHandler<ScanTransaction>? TransactionUpdated;

        public CameraTransactionCoordinator(ISessionClock clock)
        {
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        }

        public IReadOnlyList<ScanTransaction> Transactions
        {
            get { lock (_lock) { return _transactions.ToArray(); } }
        }

        public IReadOnlyList<UnifiedObservedEvent> EmittedEvents
        {
            get { lock (_lock) { return _emittedEvents.ToArray(); } }
        }

        public ScanTransaction? ActiveTransaction
        {
            get { lock (_lock) { return _activeTransaction; } }
        }

        public bool IsBusy
        {
            get
            {
                lock (_lock)
                {
                    CheckTimeoutsInternal();
                    long nowUs = _clock.ElapsedMicroseconds;
                    if (IsInCooldownGuardWindow(nowUs)) return true;
                    return _activeTransaction != null && !IsTerminalState(_activeTransaction.State);
                }
            }
        }

        public void Reset()
        {
            lock (_lock)
            {
                _transactions.Clear();
                _emittedEvents.Clear();
                _activeTransaction = null;
                _txSequence = 0;
                _eventSequence = 0;
                _lastTimeoutMonotonicUs = null;
                _lastD751State = false;
                RejectedBusyCount = 0;
                LateOrUnsolicitedBarcodeCount = 0;
                UnassignedImageCount = 0;
                NeedsResync = false;
                _isBenchmarkSessionActive = false;
            }
        }

        /// <summary>
        /// Chiếm quyền sở hữu camera độc quyền cho một phiên Benchmark (từ chối nếu đang bận giao dịch Auto/Manual hoặc đang NeedsResync).
        /// </summary>
        public bool BeginBenchmarkSession()
        {
            lock (_lock)
            {
                CheckTimeoutsInternal();
                long nowUs = _clock.ElapsedMicroseconds;
                if (NeedsResync || IsInCooldownGuardWindow(nowUs) ||
                    (_activeTransaction != null && !IsTerminalState(_activeTransaction.State)) ||
                    _isBenchmarkSessionActive)
                {
                    RejectedBusyCount++;
                    EmitEventInternal(
                        source: "COORDINATOR",
                        eventType: "BENCHMARK_LOCK_REJECTED",
                        transactionId: _activeTransaction?.TransactionId,
                        correlationRole: "LateOrRejected",
                        summary: "Từ chối khóa Benchmark vì camera đang bận hoặc đang chờ ConfirmResync.");
                    return false;
                }

                _isBenchmarkSessionActive = true;
                EmitEventInternal(
                    source: "COORDINATOR",
                    eventType: "BENCHMARK_LOCK_ACQUIRED",
                    transactionId: null,
                    correlationRole: "PrimaryTransaction",
                    summary: "Benchmark đã chiếm quyền sở hữu độc quyền phiên camera.");
                return true;
            }
        }

        public void EndBenchmarkSession()
        {
            lock (_lock)
            {
                if (!_isBenchmarkSessionActive) return;
                _isBenchmarkSessionActive = false;
                EmitEventInternal(
                    source: "COORDINATOR",
                    eventType: "BENCHMARK_LOCK_RELEASED",
                    transactionId: null,
                    correlationRole: "PrimaryTransaction",
                    summary: "Benchmark đã trả lại quyền sở hữu camera.");
            }
        }

        /// <summary>
        /// Xác nhận thủ công của người vận hành sau khi kiểm tra camera/kết nối để xóa trạng thái NeedsResync.
        /// </summary>
        public bool ConfirmResync(string operatorNote = "Operator confirmed camera idle/ready")
        {
            lock (_lock)
            {
                long nowUs = _clock.ElapsedMicroseconds;
                if (_activeTransaction != null && !IsTerminalState(_activeTransaction.State))
                {
                    var stale = _activeTransaction;
                    stale.State = ScanTransactionState.Faulted;
                    stale.EndMonotonicUs = Math.Max(stale.EndMonotonicUs, nowUs);
                    if (stale.ImageStatus == ImageMatchStatus.WaitingImage)
                    {
                        stale.ImageStatus = ImageMatchStatus.MissingImageTimeout;
                    }
                    var abortEv = EmitEventInternal(
                        source: "COORDINATOR",
                        eventType: "COORDINATOR_TXN_ABORTED_BY_RESYNC",
                        transactionId: stale.TransactionId,
                        correlationRole: "PrimaryTransaction",
                        summary: $"[{stale.TransactionId}] Đóng giao dịch treo khi ConfirmResync: {operatorNote}");
                    stale.PrimaryEvents.Add(abortEv);
                    NotifyTransactionUpdated(stale);
                }

                _lastTimeoutMonotonicUs = null;
                NeedsResync = false;
                EmitEventInternal(
                    source: "COORDINATOR",
                    eventType: "COORDINATOR_RESYNC_CONFIRMED",
                    transactionId: _activeTransaction?.TransactionId,
                    correlationRole: "PrimaryTransaction",
                    summary: $"Đã xác nhận đồng bộ lại (ConfirmResync): {operatorNote}");
                return true;
            }
        }

        public bool CanAcceptImageNow()
        {
            lock (_lock)
            {
                CheckTimeoutsInternal();
                long nowUs = _clock.ElapsedMicroseconds;
                return _activeTransaction != null && IsImageWindowOpen(_activeTransaction, nowUs);
            }
        }

        /// <summary>
        /// Thử bắt đầu một giao dịch quét mới. Nếu đang có giao dịch chưa kết thúc, đang NeedsResync hoặc Benchmark đang giữ quyền, từ chối rõ ràng.
        /// </summary>
        public bool TryBeginTransaction(TransactionOrigin origin, int configuredHoldTimeMs, out ScanTransaction? transaction, bool returnBarcodeDataNotReq = false)
        {
            lock (_lock)
            {
                CheckTimeoutsInternal();
                long nowUs = _clock.ElapsedMicroseconds;

                if (NeedsResync)
                {
                    RejectedBusyCount++;
                    EmitEventInternal(
                        source: "COORDINATOR",
                        eventType: "TRIGGER_REJECTED_NEEDS_RESYNC",
                        transactionId: _activeTransaction?.TransactionId,
                        correlationRole: "LateOrRejected",
                        summary: $"Từ chối yêu cầu quét [{origin}] vì hệ thống đang ở trạng thái NeedsResync (cần ConfirmResync thủ công).");
                    transaction = null;
                    return false;
                }

                if (_isBenchmarkSessionActive && origin != TransactionOrigin.Benchmark)
                {
                    RejectedBusyCount++;
                    EmitEventInternal(
                        source: "COORDINATOR",
                        eventType: "TRIGGER_REJECTED_BENCHMARK_OWNER",
                        transactionId: _activeTransaction?.TransactionId,
                        correlationRole: "LateOrRejected",
                        summary: $"Từ chối yêu cầu quét [{origin}] vì phiên Benchmark đang giữ quyền sở hữu camera.");
                    transaction = null;
                    return false;
                }

                if (IsInCooldownGuardWindow(nowUs))
                {
                    NeedsResync = true;
                    RejectedBusyCount++;
                    EmitEventInternal(
                        source: "COORDINATOR",
                        eventType: "TRIGGER_REJECTED_BUSY",
                        transactionId: _activeTransaction?.TransactionId,
                        correlationRole: "LateOrRejected",
                        summary: $"Từ chối yêu cầu quét [{origin}] vì đang trong cửa sổ canh gác kết quả trễ ({LateResultGuardWindowMs} ms) sau timeout.");
                    transaction = null;
                    return false;
                }

                if (_activeTransaction != null && !IsTerminalState(_activeTransaction.State))
                {
                    RejectedBusyCount++;
                    EmitEventInternal(
                        source: "COORDINATOR",
                        eventType: "TRIGGER_REJECTED_BUSY",
                        transactionId: _activeTransaction.TransactionId,
                        correlationRole: "LateOrRejected",
                        summary: $"Từ chối yêu cầu quét [{origin}] vì đang bận giao dịch {_activeTransaction.TransactionId} ({_activeTransaction.State}).");
                    transaction = null;
                    return false;
                }

                _txSequence++;
                var tx = new ScanTransaction
                {
                    TransactionId = $"TXN-{_txSequence:D4}",
                    SessionId = _clock.SessionId,
                    Origin = origin,
                    State = ScanTransactionState.Created,
                    ImageStatus = ImageMatchStatus.WaitingImage,
                    CreatedUtc = _clock.UtcNow,
                    StartMonotonicUs = nowUs,
                    EndMonotonicUs = nowUs,
                    ConfiguredHoldTimeMs = configuredHoldTimeMs > 0 ? configuredHoldTimeMs : 500,
                    ReturnBarcodeDataNotReq = returnBarcodeDataNotReq
                };

                if (origin == TransactionOrigin.PlcAutoD751)
                {
                    tx.MilestoneA_Us = nowUs;
                    _lastD751State = true;
                }

                _activeTransaction = tx;
                _transactions.Add(tx);

                var ev = EmitEventInternal(
                    source: origin == TransactionOrigin.PlcAutoD751 ? "SLMP_PLC" : "COORDINATOR",
                    eventType: origin == TransactionOrigin.PlcAutoD751 ? "D751_RISING" : "MANUAL_TXN_START",
                    transactionId: tx.TransactionId,
                    correlationRole: "PrimaryTransaction",
                    summary: $"Khởi tạo giao dịch {tx.TransactionId} từ nguồn [{tx.OriginText}].");
                tx.PrimaryEvents.Add(ev);

                NotifyTransactionUpdated(tx);
                transaction = tx;
                return true;
            }
        }

        /// <summary>
        /// Ghi nhận mốc B: SCADA bắt đầu gửi lệnh trigger 'T' (0x54) tới Matrix 220. Không ghi đè nếu mốc B đã tồn tại.
        /// </summary>
        public UnifiedObservedEvent? MarkTriggerSent(string transactionId)
        {
            lock (_lock)
            {
                var tx = FindTransactionInternal(transactionId) ?? _activeTransaction;
                if (tx == null || IsTerminalState(tx.State)) return null;

                long nowUs = _clock.ElapsedMicroseconds;
                if (!tx.MilestoneB_Us.HasValue)
                {
                    tx.MilestoneB_Us = nowUs;
                }
                tx.EndMonotonicUs = Math.Max(tx.EndMonotonicUs, nowUs);
                if (tx.State == ScanTransactionState.Created || tx.State == ScanTransactionState.TriggerSent)
                {
                    tx.State = ScanTransactionState.WaitingBarcode;
                }

                var ev = EmitEventInternal(
                    source: "CAMERA_CTRL",
                    eventType: "CAM_TRIGGER_TX",
                    transactionId: tx.TransactionId,
                    correlationRole: "PrimaryTransaction",
                    summary: $"[{tx.TransactionId}] Mốc B: Gửi lệnh Trigger ASCII 'T' (0x54) tới Matrix 220 :51236.",
                    rawBytesHex: "54");
                tx.PrimaryEvents.Add(ev);
                NotifyTransactionUpdated(tx);
                return ev;
            }
        }

        /// <summary>
        /// Xử lý bản tin mã vạch nhận được trên cổng 51236 (Mốc C hoặc cô lập kết quả muộn).
        /// </summary>
        public UnifiedObservedEvent OnBarcodePacketObserved(string barcodeText, int barcodeType, bool isOk, string? rawBytesHex = null)
        {
            lock (_lock)
            {
                CheckTimeoutsInternal();
                long nowUs = _clock.ElapsedMicroseconds;

                // Nếu vẫn đang trong cửa sổ canh gác ngay sau một giao dịch vừa TimedOut -> cô lập tuyệt đối
                if (IsInCooldownGuardWindow(nowUs))
                {
                    LateOrUnsolicitedBarcodeCount++;
                    NeedsResync = true;
                    return EmitEventInternal(
                        source: "CAMERA_CTRL",
                        eventType: "LATE_OR_UNSOLICITED_BARCODE",
                        transactionId: null,
                        correlationRole: "LateOrRejected",
                        summary: $"Cô lập bản tin mã đến muộn trong cửa sổ canh gác sau timeout: '{barcodeText}' (Type={barcodeType}). Không gán sang giao dịch mới.",
                        rawBytesHex: rawBytesHex);
                }

                // Kiểm tra có giao dịch đang đợi mã hợp lệ hay không
                if (_activeTransaction != null &&
                    (_activeTransaction.State == ScanTransactionState.WaitingBarcode ||
                     _activeTransaction.State == ScanTransactionState.TriggerSent ||
                     _activeTransaction.State == ScanTransactionState.Created))
                {
                    var tx = _activeTransaction;
                    tx.MilestoneC_Us = nowUs;
                    tx.EndMonotonicUs = Math.Max(tx.EndMonotonicUs, nowUs);
                    tx.BarcodeText = barcodeText ?? string.Empty;
                    tx.BarcodeType = barcodeType;
                    tx.IsOk = isOk;
                    tx.State = ScanTransactionState.BarcodeReceived;

                    var ev = EmitEventInternal(
                        source: "CAMERA_CTRL",
                        eventType: "CAM_RESULT_RX",
                        transactionId: tx.TransactionId,
                        correlationRole: "PrimaryTransaction",
                        summary: $"[{tx.TransactionId}] Mốc C: Nhận kết quả mã vạch '{tx.BarcodeText}' ({tx.BarcodeTypeText}).",
                        rawBytesHex: rawBytesHex);
                    tx.PrimaryEvents.Add(ev);
                    NotifyTransactionUpdated(tx);
                    return ev;
                }

                // Không có giao dịch đang chờ mã -> Kết quả đến muộn sau timeout hoặc trigger ngoài không đồng bộ
                LateOrUnsolicitedBarcodeCount++;
                NeedsResync = IsInCooldownGuardWindow(nowUs);

                return EmitEventInternal(
                    source: "CAMERA_CTRL",
                    eventType: "LATE_OR_UNSOLICITED_BARCODE",
                    transactionId: null,
                    correlationRole: "LateOrRejected",
                    summary: $"Cô lập bản tin mã đến muộn/ngoài giao dịch: '{barcodeText}' (Type={barcodeType}). Không gán sang giao dịch mới.",
                    rawBytesHex: rawBytesHex);
            }
        }

        /// <summary>
        /// Xử lý khung ảnh JPEG nhận được trên cổng 1000 (Mốc I hoặc đánh dấu Ambiguous / Unassigned).
        /// </summary>
        public UnifiedObservedEvent OnImageFrameObserved(byte[]? jpegBytes, string? imageRelativePath = null)
        {
            lock (_lock)
            {
                CheckTimeoutsInternal();
                long nowUs = _clock.ElapsedMicroseconds;
                string rawPreview = (jpegBytes != null && jpegBytes.Length >= 4)
                    ? $"FF D8 ... FF D9 ({jpegBytes.Length} bytes)"
                    : "FF D8 ... FF D9";

                // Chỉ ghép vào giao dịch hiện hành nếu cửa sổ chờ ảnh của giao dịch đó còn mở
                if (_activeTransaction != null && IsImageWindowOpen(_activeTransaction, nowUs))
                {
                    var tx = _activeTransaction;
                    tx.MatchedImageCount++;
                    tx.EndMonotonicUs = Math.Max(tx.EndMonotonicUs, nowUs);

                    if (tx.MatchedImageCount == 1)
                    {
                        tx.MilestoneI_Us = nowUs;
                        tx.ImageRelativePath = imageRelativePath ?? $"images/{tx.TransactionId}.jpg";
                        tx.ImageStatus = ImageMatchStatus.MatchedInTransactionWindow;

                        var ev = EmitEventInternal(
                            source: "CAMERA_IMAGE",
                            eventType: "CAM_IMAGE_RX",
                            transactionId: tx.TransactionId,
                            correlationRole: "PrimaryTransaction",
                            summary: $"[{tx.TransactionId}] Mốc I: Ghép thành công ảnh JPEG vào cửa sổ giao dịch ({tx.ImageRelativePath}).",
                            rawBytesHex: rawPreview,
                            imageRelativePath: tx.ImageRelativePath);
                        tx.PrimaryEvents.Add(ev);
                        NotifyTransactionUpdated(tx);
                        return ev;
                    }
                    else
                    {
                        tx.ImageStatus = ImageMatchStatus.AmbiguousMultipleImages;
                        var ev = EmitEventInternal(
                            source: "CAMERA_IMAGE",
                            eventType: "CAM_IMAGE_AMBIGUOUS",
                            transactionId: tx.TransactionId,
                            correlationRole: "PrimaryTransaction",
                            summary: $"[{tx.TransactionId}] Cảnh báo: Nhận nhiều ảnh ({tx.MatchedImageCount} ảnh) trong cùng một cửa sổ giao dịch.",
                            rawBytesHex: rawPreview,
                            imageRelativePath: imageRelativePath);
                        tx.PrimaryEvents.Add(ev);
                        NotifyTransactionUpdated(tx);
                        return ev;
                    }
                }

                // Ảnh đến ngoài cửa sổ giao dịch đang mở -> tuyệt đối không gán lùi vào giao dịch cũ thiếu ảnh
                UnassignedImageCount++;
                return EmitEventInternal(
                    source: "CAMERA_IMAGE",
                    eventType: "CAM_IMAGE_UNASSIGNED",
                    transactionId: null,
                    correlationRole: "Unassigned",
                    summary: "Ảnh JPEG nhận ngoài cửa sổ giao dịch (UnassignedImage) — không gán lùi vào giao dịch cũ.",
                    rawBytesHex: rawPreview,
                    imageRelativePath: imageRelativePath);
            }
        }

        /// <summary>
        /// Ghi nhận mốc D: SCADA bắt đầu ghi kết quả (D800..D820, M4555/M4556) xuống PLC.
        /// </summary>
        public UnifiedObservedEvent? MarkPlcWriteStarted(string transactionId)
        {
            lock (_lock)
            {
                var tx = FindTransactionInternal(transactionId) ?? _activeTransaction;
                if (tx == null) return null;

                long nowUs = _clock.ElapsedMicroseconds;
                tx.MilestoneD_Us = nowUs;
                tx.EndMonotonicUs = Math.Max(tx.EndMonotonicUs, nowUs);
                tx.State = ScanTransactionState.WritingPlc;

                var ev = EmitEventInternal(
                    source: "SLMP_PLC",
                    eventType: "PLC_RESULT_WRITE_START",
                    transactionId: tx.TransactionId,
                    correlationRole: "PrimaryTransaction",
                    summary: $"[{tx.TransactionId}] Mốc D: Bắt đầu ghi kết quả xuống PLC (D800={tx.BarcodeType}, IsOk={tx.IsOk}).");
                tx.PrimaryEvents.Add(ev);
                NotifyTransactionUpdated(tx);
                return ev;
            }
        }

        /// <summary>
        /// Ghi nhận mốc E: Nhận phản hồi SLMP (EndCode == 0x0000) hoàn tất thao tác bật cờ kết quả M4555/M4556.
        /// </summary>
        public UnifiedObservedEvent? MarkPlcWriteAcked(string transactionId)
        {
            lock (_lock)
            {
                var tx = FindTransactionInternal(transactionId) ?? _activeTransaction;
                if (tx == null) return null;

                long nowUs = _clock.ElapsedMicroseconds;
                tx.MilestoneE_Us = nowUs;
                tx.EndMonotonicUs = Math.Max(tx.EndMonotonicUs, nowUs);
                tx.State = ScanTransactionState.WaitingPlcClear;

                var ev = EmitEventInternal(
                    source: "SLMP_PLC",
                    eventType: "PLC_RESULT_WRITE_ACK",
                    transactionId: tx.TransactionId,
                    correlationRole: "PrimaryTransaction",
                    summary: $"[{tx.TransactionId}] Mốc E: Nhận phản hồi SLMP EndCode=0x0000 cho lệnh ghi cờ kết quả.");
                tx.PrimaryEvents.Add(ev);
                NotifyTransactionUpdated(tx);
                return ev;
            }
        }

        /// <summary>
        /// Quan sát trạng thái D751 mỗi chu kỳ poll SLMP để ghi nhận mốc F (quan sát PLC hạ yêu cầu D751 về 0).
        /// </summary>
        public UnifiedObservedEvent? OnPlcD751Observed(bool isTriggerRequested)
        {
            lock (_lock)
            {
                _lastD751State = isTriggerRequested;

                if (_activeTransaction == null) return null;
                var tx = _activeTransaction;

                if (!isTriggerRequested &&
                    tx.Origin == TransactionOrigin.PlcAutoD751 &&
                    (tx.State == ScanTransactionState.WaitingPlcClear || tx.State == ScanTransactionState.PlcWriteCompleted))
                {
                    long nowUs = _clock.ElapsedMicroseconds;
                    tx.MilestoneF_Us = nowUs;
                    tx.EndMonotonicUs = Math.Max(tx.EndMonotonicUs, nowUs);
                    tx.State = ScanTransactionState.CompletedPlcCleared;

                    // Nếu đến khi kết thúc giao dịch và quá hạn chờ ảnh thì đóng cửa sổ ảnh luôn
                    FinalizeImageWindowIfExpired(tx, nowUs);

                    var ev = EmitEventInternal(
                        source: "SLMP_PLC",
                        eventType: "D751_FALLING",
                        transactionId: tx.TransactionId,
                        correlationRole: "PrimaryTransaction",
                        summary: $"[{tx.TransactionId}] Mốc F: Quan sát PLC hạ D751 về 0 (kết thúc giao dịch).");
                    tx.PrimaryEvents.Add(ev);
                    NotifyTransactionUpdated(tx);
                    return ev;
                }

                return null;
            }
        }

        /// <summary>
        /// Hoàn tất giao dịch khởi tạo từ Trigger tay / Benchmark sau khi hết thời gian giữ cờ (không có mốc F của D751).
        /// Không ghi đè nếu giao dịch đã ở trạng thái kết thúc (như TimedOut hoặc Faulted).
        /// </summary>
        public void CompleteManualOrBenchmarkHold(string transactionId)
        {
            lock (_lock)
            {
                var tx = FindTransactionInternal(transactionId) ?? _activeTransaction;
                if (tx == null || IsTerminalState(tx.State)) return;

                long nowUs = _clock.ElapsedMicroseconds;
                tx.EndMonotonicUs = Math.Max(tx.EndMonotonicUs, nowUs);
                tx.State = ScanTransactionState.CompletedHoldElapsed;
                FinalizeImageWindowIfExpired(tx, nowUs);
                NotifyTransactionUpdated(tx);
            }
        }

        /// <summary>
        /// Hủy giao dịch vừa khởi tạo khi gửi lệnh trigger xuống camera thất bại ngay từ đầu, tránh chờ 3000ms rồi bật nhầm NeedsResync.
        /// </summary>
        public void CancelUnstartedTransaction(string transactionId, string reason = "Trigger send failed")
        {
            lock (_lock)
            {
                var tx = FindTransactionInternal(transactionId) ?? _activeTransaction;
                if (tx == null || tx.State != ScanTransactionState.Created) return;

                long nowUs = _clock.ElapsedMicroseconds;
                tx.State = ScanTransactionState.Faulted;
                tx.EndMonotonicUs = Math.Max(tx.EndMonotonicUs, nowUs);
                if (string.IsNullOrEmpty(tx.BarcodeText))
                {
                    tx.BarcodeText = "TRIGGER_FAILED";
                    tx.BarcodeType = 1;
                    tx.IsOk = false;
                }
                if (tx.ImageStatus == ImageMatchStatus.WaitingImage)
                {
                    tx.ImageStatus = ImageMatchStatus.MissingImageTimeout;
                }

                var ev = EmitEventInternal(
                    source: "COORDINATOR",
                    eventType: "CAM_TRIGGER_SEND_FAILED",
                    transactionId: tx.TransactionId,
                    correlationRole: "PrimaryTransaction",
                    summary: $"[{tx.TransactionId}] Hủy giao dịch chưa gửi được trigger: {reason}");
                tx.PrimaryEvents.Add(ev);
                NotifyTransactionUpdated(tx);
            }
        }

        public void ForceTimeoutActiveTransaction()
        {
            lock (_lock)
            {
                if (_activeTransaction == null) return;
                var active = _activeTransaction;
                if (active.State == ScanTransactionState.WaitingBarcode ||
                    active.State == ScanTransactionState.TriggerSent ||
                    active.State == ScanTransactionState.Created)
                {
                    long nowUs = _clock.ElapsedMicroseconds;
                    TransitionToTimedOutInternal(active, nowUs);
                }
            }
        }

        public void RecordRejectedBusyFromReplay(UnifiedObservedEvent ev)
        {
            lock (_lock)
            {
                RejectedBusyCount++;
                EmitEventInternal(
                    source: "COORDINATOR",
                    eventType: "TRIGGER_REJECTED_BUSY",
                    transactionId: ev.TransactionId,
                    correlationRole: "LateOrRejected",
                    summary: ev.Summary);
            }
        }

        /// <summary>
        /// Kiểm tra và cập nhật các giao dịch quá hạn chờ mã (3000ms) hoặc quá hạn chờ ảnh (1500ms).
        /// </summary>
        public void CheckTimeouts()
        {
            lock (_lock)
            {
                CheckTimeoutsInternal();
            }
        }

        private void CheckTimeoutsInternal()
        {
            long nowUs = _clock.ElapsedMicroseconds;

            foreach (var tx in _transactions)
            {
                FinalizeImageWindowIfExpired(tx, nowUs);
            }

            if (_activeTransaction == null) return;
            var active = _activeTransaction;

            // 1. Timeout chờ mã vạch từ Matrix 220
            if (active.State == ScanTransactionState.WaitingBarcode ||
                active.State == ScanTransactionState.TriggerSent ||
                active.State == ScanTransactionState.Created)
            {
                long refUs = active.MilestoneB_Us ?? active.StartMonotonicUs;
                if (nowUs - refUs > (long)BarcodeTimeoutMs * 1000L)
                {
                    TransitionToTimedOutInternal(active, nowUs);
                }
            }

            // 2. Timeout an toàn chờ PLC hạ D751
            if (active.State == ScanTransactionState.WaitingPlcClear)
            {
                long refUs = active.MilestoneE_Us ?? active.MilestoneD_Us ?? active.StartMonotonicUs;
                long limitUs = (long)Math.Max(PlcClearSafetyTimeoutMs, active.ConfiguredHoldTimeMs * 5) * 1000L;
                if (nowUs - refUs > limitUs)
                {
                    active.State = ScanTransactionState.CompletedHoldElapsed;
                    active.EndMonotonicUs = nowUs;
                    FinalizeImageWindowIfExpired(active, nowUs);

                    var ev = EmitEventInternal(
                        source: "COORDINATOR",
                        eventType: "PLC_D751_CLEAR_TIMEOUT",
                        transactionId: active.TransactionId,
                        correlationRole: "PrimaryTransaction",
                        summary: $"[{active.TransactionId}] PLC chưa hạ D751 sau ngưỡng chờ an toàn ({limitUs / 1000} ms) -> Tự hạ cờ kết quả.");
                    active.PrimaryEvents.Add(ev);
                    NotifyTransactionUpdated(active);
                }
            }
        }

        private void TransitionToTimedOutInternal(ScanTransaction active, long nowUs)
        {
            active.State = ScanTransactionState.TimedOut;
            active.EndMonotonicUs = nowUs;
            active.BarcodeText = "TIMEOUT";
            active.BarcodeType = 1;
            active.IsOk = false;
            if (active.ImageStatus == ImageMatchStatus.WaitingImage)
            {
                active.ImageStatus = ImageMatchStatus.MissingImageTimeout;
            }
            _lastTimeoutMonotonicUs = nowUs;
            NeedsResync = true;

            var ev = EmitEventInternal(
                source: "COORDINATOR",
                eventType: "CAM_BARCODE_TIMEOUT",
                transactionId: active.TransactionId,
                correlationRole: "PrimaryTransaction",
                summary: $"[{active.TransactionId}] Quá thời gian chờ mã vạch ({BarcodeTimeoutMs} ms) -> Chuyển trạng thái TimedOut.");
            active.PrimaryEvents.Add(ev);
            NotifyTransactionUpdated(active);
        }

        private bool IsInCooldownGuardWindow(long nowUs)
        {
            return _lastTimeoutMonotonicUs.HasValue &&
                   nowUs >= _lastTimeoutMonotonicUs.Value &&
                   (nowUs - _lastTimeoutMonotonicUs.Value) <= (long)LateResultGuardWindowMs * 1000L;
        }

        public bool IsImageWindowOpen(ScanTransaction tx, long nowUs)
        {
            if (tx.ImageStatus == ImageMatchStatus.MissingImageTimeout || tx.State == ScanTransactionState.TimedOut)
                return false;

            long windowStartUs = tx.MilestoneB_Us ?? tx.StartMonotonicUs;
            long windowEndUs = tx.MilestoneC_Us.HasValue
                ? tx.MilestoneC_Us.Value + (long)ImageWaitWindowMs * 1000L
                : (tx.MilestoneB_Us ?? tx.StartMonotonicUs) + (long)Math.Max(BarcodeTimeoutMs, ImageWaitWindowMs) * 1000L;

            return nowUs >= windowStartUs && nowUs <= windowEndUs;
        }

        private void FinalizeImageWindowIfExpired(ScanTransaction tx, long nowUs)
        {
            if (tx.ImageStatus != ImageMatchStatus.WaitingImage) return;

            long windowEndUs = tx.MilestoneC_Us.HasValue
                ? tx.MilestoneC_Us.Value + (long)ImageWaitWindowMs * 1000L
                : (tx.MilestoneB_Us ?? tx.StartMonotonicUs) + (long)Math.Max(BarcodeTimeoutMs, ImageWaitWindowMs) * 1000L;

            if (nowUs > windowEndUs)
            {
                tx.ImageStatus = ImageMatchStatus.MissingImageTimeout;
                NotifyTransactionUpdated(tx);
            }
        }

        private static bool IsTerminalState(ScanTransactionState state)
        {
            return state == ScanTransactionState.TimedOut ||
                   state == ScanTransactionState.CompletedPlcCleared ||
                   state == ScanTransactionState.CompletedHoldElapsed ||
                   state == ScanTransactionState.Faulted;
        }

        private ScanTransaction? FindTransactionInternal(string? transactionId)
        {
            if (string.IsNullOrWhiteSpace(transactionId)) return null;
            for (int i = _transactions.Count - 1; i >= 0; i--)
            {
                if (_transactions[i].TransactionId == transactionId)
                    return _transactions[i];
            }
            return null;
        }

        private UnifiedObservedEvent EmitEventInternal(
            string source,
            string eventType,
            string? transactionId,
            string correlationRole,
            string summary,
            string? rawBytesHex = null,
            string? imageRelativePath = null)
        {
            long id = Interlocked.Increment(ref _eventSequence);
            var certainty = correlationRole switch
            {
                "PrimaryTransaction" => CorrelationCertaintyState.PrimaryTransaction,
                "LateOrRejected" => CorrelationCertaintyState.LateOrRejected,
                "Unassigned" => CorrelationCertaintyState.Unassigned,
                _ => CorrelationCertaintyState.ContextTimeWindow
            };

            var ev = new UnifiedObservedEvent
            {
                SessionId = _clock.SessionId,
                EventId = id,
                Source = source,
                EventType = eventType,
                TransactionId = transactionId,
                CorrelationRole = correlationRole,
                ScadaTimestampUtc = _clock.UtcNow,
                MonotonicUs = _clock.ElapsedMicroseconds,
                CaptureTimestampKind = "ScadaObserved",
                RawBytesHex = rawBytesHex,
                ImageRelativePath = imageRelativePath,
                Summary = summary,
                Quality = new DataQualityBadge
                {
                    FrameValidity = FrameValidityState.Valid,
                    Interpretability = InterpretabilityState.FullProfile,
                    Freshness = FreshnessState.LiveUpdated,
                    CorrelationCertainty = certainty
                }
            };

            _emittedEvents.Add(ev);
            EventEmitted?.Invoke(this, ev);
            return ev;
        }

        private void NotifyTransactionUpdated(ScanTransaction tx)
        {
            TransactionUpdated?.Invoke(this, tx);
        }
    }
}
