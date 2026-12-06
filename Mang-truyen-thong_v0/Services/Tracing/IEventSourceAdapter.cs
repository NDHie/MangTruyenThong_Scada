using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MangTruyenThong.Models.Tracing;

namespace MangTruyenThong.Services.Tracing
{
    /// <summary>
    /// Hợp đồng nguồn phát sự kiện quan sát thống nhất (Hướng E4 — Mục 2.3).
    /// Tách biệt nguồn quan sát chỉ đọc (Sniffer, Replay) với các hàm gửi lệnh điều khiển thật.
    /// </summary>
    public interface IEventSourceAdapter
    {
        string SourceName { get; }
        bool IsReplaySource { get; }
        bool IsRunning { get; }
        event EventHandler<UnifiedObservedEvent>? EventObserved;
    }

    /// <summary>
    /// Dịch vụ trung tâm quản lý toàn bộ sự kiện quan sát được của phiên thu,
    /// liên kết với CameraTransactionCoordinator, SemanticTagRegistry, DiagnosticRuleEngine và LatencyProfilerService.
    /// Không phụ thuộc giới hạn 100–300 dòng của các bảng hiển thị trên UI.
    /// </summary>
    public sealed class TransactionTraceService
    {
        private readonly ISessionClock _clock;
        private readonly CameraTransactionCoordinator _coordinator;
        private readonly SemanticTagRegistry _tagRegistry;
        private readonly DiagnosticRuleEngine _ruleEngine;
        private readonly LatencyProfilerService _profiler;
        private readonly object _lock = new();
        private readonly List<UnifiedObservedEvent> _allEvents = new();
        private long _contextEventSeq = 10_000;

        public bool IsReplayMode { get; set; }
        public int MaxRetainedEventsInMemory { get; set; } = 50_000;

        public event EventHandler<UnifiedObservedEvent>? EventRecorded;
        public event EventHandler<DiagnosticAlertItem>? AlertRaised;

        public TransactionTraceService(
            ISessionClock clock,
            CameraTransactionCoordinator coordinator,
            SemanticTagRegistry tagRegistry,
            DiagnosticRuleEngine ruleEngine,
            LatencyProfilerService profiler)
        {
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
            _tagRegistry = tagRegistry ?? throw new ArgumentNullException(nameof(tagRegistry));
            _ruleEngine = ruleEngine ?? throw new ArgumentNullException(nameof(ruleEngine));
            _profiler = profiler ?? throw new ArgumentNullException(nameof(profiler));

            _coordinator.EventEmitted += OnCoordinatorEventEmitted;
            _coordinator.TransactionUpdated += OnCoordinatorTransactionUpdated;
        }

        public ISessionClock Clock => _clock;
        public CameraTransactionCoordinator Coordinator => _coordinator;
        public SemanticTagRegistry TagRegistry => _tagRegistry;
        public DiagnosticRuleEngine RuleEngine => _ruleEngine;
        public LatencyProfilerService Profiler => _profiler;

        public IReadOnlyList<UnifiedObservedEvent> AllEvents
        {
            get { lock (_lock) { return _allEvents.ToArray(); } }
        }

        public void AttachAdapter(IEventSourceAdapter adapter)
        {
            if (adapter == null) return;
            adapter.EventObserved += (_, ev) => RecordObservedEvent(ev);
        }

        public void ClearSession()
        {
            lock (_lock)
            {
                _allEvents.Clear();
            }
            _coordinator.Reset();
            _ruleEngine.ClearAlerts();
        }

        /// <summary>
        /// Ghi nhận một sự kiện truyền thông bối cảnh (RS-485, RS-422, Ethernet, SLMP Poll) kèm giải mã ngữ nghĩa nếu là Modbus RTU.
        /// </summary>
        public UnifiedObservedEvent RecordContextPacket(
            string source,
            string eventType,
            long? customMonotonicUs,
            string? rawBytesHex,
            string summary,
            byte[]? rawBytes = null,
            bool isModbusRequest = false,
            bool isFromGatewayCache = false,
            int[]? rmtDurations = null,
            byte[]? rmtLevels = null,
            DateTimeOffset? captureTimestampUtc = null,
            string captureTimestampKind = "ScadaObserved")
        {
            long monoUs = customMonotonicUs ?? _clock.ElapsedMicroseconds;
            long evId = Interlocked.Increment(ref _contextEventSeq);

            var ev = new UnifiedObservedEvent
            {
                SessionId = _clock.SessionId,
                EventId = evId,
                Source = source,
                EventType = eventType,
                TransactionId = null,
                CorrelationRole = "ContextWindow",
                ScadaTimestampUtc = _clock.UtcNow,
                MonotonicUs = monoUs,
                CaptureTimestampUtc = captureTimestampUtc,
                CaptureTimestampKind = captureTimestampKind,
                RawBytesHex = rawBytesHex,
                RmtDurations = rmtDurations,
                RmtLevels = rmtLevels,
                Summary = summary,
                Quality = new DataQualityBadge
                {
                    FrameValidity = FrameValidityState.Valid,
                    Interpretability = InterpretabilityState.FullProfile,
                    Freshness = isFromGatewayCache ? FreshnessState.GatewayCachedUnknownAge : FreshnessState.LiveUpdated,
                    CorrelationCertainty = CorrelationCertaintyState.ContextTimeWindow
                }
            };

            if (rawBytes != null && rawBytes.Length > 0 && (source == "SNIFFER_RS485" || source == "SNIFFER_ETH"))
            {
                var eval = _tagRegistry.DecodeModbusRtuFrame(
                    rawBytes,
                    isModbusRequest,
                    monoUs,
                    isFromGatewayCache,
                    CorrelationCertaintyState.ContextTimeWindow);
                ev.Quality = eval.Quality;
                ev.SemanticTags = eval.DecodedTags;
                if (eval.DecodedTags.Count > 0 && !string.IsNullOrWhiteSpace(eval.StructuralSummary))
                {
                    ev.Summary = $"{summary} [{eval.StructuralSummary}]";
                }

                var alerts = _ruleEngine.EvaluateFrame(eval, ev.EventId, ev.ScadaTimestampUtc);
                foreach (var a in alerts) AlertRaised?.Invoke(this, a);
            }

            RecordObservedEvent(ev);
            return ev;
        }

        /// <summary>
        /// Đưa trực tiếp một UnifiedObservedEvent vào bộ đệm phiên thu.
        /// </summary>
        public void RecordObservedEvent(UnifiedObservedEvent ev)
        {
            if (ev == null) return;
            lock (_lock)
            {
                if (ev.EventId <= 0)
                {
                    ev.EventId = Interlocked.Increment(ref _contextEventSeq);
                }
                _allEvents.Add(ev);
                if (_allEvents.Count > MaxRetainedEventsInMemory)
                {
                    _allEvents.RemoveAt(0);
                }
            }
            EventRecorded?.Invoke(this, ev);
        }

        /// <summary>
        /// Lọc danh sách các bản tin truyền thông bối cảnh (RS-485, RS-422, Ethernet, SLMP)
        /// nằm trong cửa sổ thời gian [T_start - paddingMs, T_end + paddingMs] của một giao dịch.
        /// Nhãn bắt buộc: "Bản tin quan sát được trong khoảng thời gian này" (ContextWindow), không gán quan hệ nhân quả cứng.
        /// </summary>
        public List<UnifiedObservedEvent> GetContextEventsForTransaction(ScanTransaction tx, int paddingMs = 500)
        {
            if (tx == null) return new List<UnifiedObservedEvent>();

            long padUs = Math.Max(0, paddingMs) * 1000L;
            long windowStartUs = tx.StartMonotonicUs - padUs;
            long windowEndUs = Math.Max(tx.EndMonotonicUs, tx.StartMonotonicUs) + padUs;

            lock (_lock)
            {
                return _allEvents
                    .Where(e =>
                        e.TransactionId != tx.TransactionId &&
                        e.CorrelationRole != "PrimaryTransaction" &&
                        e.MonotonicUs >= windowStartUs &&
                        e.MonotonicUs <= windowEndUs)
                    .OrderBy(e => e.MonotonicUs)
                    .ToList();
            }
        }

        private void OnCoordinatorEventEmitted(object? sender, UnifiedObservedEvent ev)
        {
            RecordObservedEvent(ev);
            var alerts = _ruleEngine.EvaluateTransactionOrEvent(null, ev, ev.ScadaTimestampUtc);
            foreach (var a in alerts) AlertRaised?.Invoke(this, a);
        }

        private void OnCoordinatorTransactionUpdated(object? sender, ScanTransaction tx)
        {
            if (tx.State == ScanTransactionState.TimedOut ||
                tx.State == ScanTransactionState.CompletedPlcCleared ||
                tx.State == ScanTransactionState.CompletedHoldElapsed)
            {
                var alerts = _ruleEngine.EvaluateTransactionOrEvent(tx, null, _clock.UtcNow);
                foreach (var a in alerts) AlertRaised?.Invoke(this, a);
            }
        }
    }
}
