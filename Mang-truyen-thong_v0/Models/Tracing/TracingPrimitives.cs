using System;
using System.Diagnostics;

namespace MangTruyenThong.Models.Tracing
{
    /// <summary>
    /// Nguồn khởi tạo một giao dịch quét mã vạch (ScanTransaction).
    /// </summary>
    public enum TransactionOrigin
    {
        PlcAutoD751 = 0,
        ManualScada = 1,
        Benchmark = 2
    }

    /// <summary>
    /// Trạng thái vòng đời của một giao dịch quét mã vạch (ScanTransaction).
    /// </summary>
    public enum ScanTransactionState
    {
        Created = 0,
        TriggerSent = 1,
        WaitingBarcode = 2,
        BarcodeReceived = 3,
        TimedOut = 4,
        WritingPlc = 5,
        PlcWriteCompleted = 6,
        WaitingPlcClear = 7,
        CompletedPlcCleared = 8,
        CompletedHoldElapsed = 9,
        Faulted = 10
    }

    /// <summary>
    /// Trạng thái ghép ảnh JPEG từ cổng 1000 vào giao dịch hiện tại (không giả định camera gửi ID).
    /// </summary>
    public enum ImageMatchStatus
    {
        WaitingImage = 0,
        MatchedInTransactionWindow = 1,
        MissingImageTimeout = 2,
        AmbiguousMultipleImages = 3,
        UnassignedImage = 4
    }

    /// <summary>
    /// Chiều chất lượng 1: Tính hợp lệ cấu trúc khung tin (CRC, Checksum, Độ dài).
    /// </summary>
    public enum FrameValidityState
    {
        Valid = 0,
        CrcError = 1,
        ChecksumError = 2,
        MalformedLength = 3,
        ValidSwappedCrc = 4
    }

    /// <summary>
    /// Chiều chất lượng 2: Khả năng diễn giải ngữ nghĩa theo hồ sơ thiết bị.
    /// </summary>
    public enum InterpretabilityState
    {
        FullProfile = 0,
        StructuralOnlyNoProfile = 1,
        RawOnly = 2
    }

    /// <summary>
    /// Chiều chất lượng 3: Độ mới của dữ liệu theo quan sát tại SCADA.
    /// </summary>
    public enum FreshnessState
    {
        LiveUpdated = 0,
        StaleObserved = 1,
        GatewayCachedUnknownAge = 2
    }

    /// <summary>
    /// Chiều chất lượng 4: Độ chắc chắn liên kết với giao dịch quét.
    /// </summary>
    public enum CorrelationCertaintyState
    {
        PrimaryTransaction = 0,
        ContextTimeWindow = 1,
        Unassigned = 2,
        LateOrRejected = 3
    }

    /// <summary>
    /// Mức độ cảnh báo của quy tắc chẩn đoán.
    /// </summary>
    public enum DiagnosticSeverity
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }

    /// <summary>
    /// Nhãn chất lượng 4 chiều độc lập cho mỗi sự kiện hoặc giá trị tag.
    /// </summary>
    public sealed class DataQualityBadge
    {
        public FrameValidityState FrameValidity { get; set; } = FrameValidityState.Valid;
        public InterpretabilityState Interpretability { get; set; } = InterpretabilityState.FullProfile;
        public FreshnessState Freshness { get; set; } = FreshnessState.LiveUpdated;
        public CorrelationCertaintyState CorrelationCertainty { get; set; } = CorrelationCertaintyState.PrimaryTransaction;

        /// <summary>
        /// Tuổi dữ liệu thực đo từ kênh chẩn đoán GWCP (0x37 Group 1 / 0x4D) khi đang kết nối Gateway.
        /// Null nếu chưa đọc qua GWCP (giữ nguyên hành vi GatewayCachedUnknownAge).
        /// </summary>
        public uint? ObservedGatewayCacheAgeMs { get; set; }
        public bool? GatewayCacheFresh { get; set; }

        public string SummaryText
        {
            get
            {
                string freshnessText = Freshness == FreshnessState.GatewayCachedUnknownAge && ObservedGatewayCacheAgeMs.HasValue
                    ? $"GatewayCache ({ObservedGatewayCacheAgeMs.Value} ms{(GatewayCacheFresh == false ? ", Quá hạn" : ", GWCP Live")})"
                    : Freshness.ToString();
                return $"Khung: {FrameValidity} | Hồ sơ: {Interpretability} | Độ mới: {freshnessText} | Liên kết: {CorrelationCertainty}";
            }
        }
    }

    /// <summary>
    /// Hợp đồng đồng hồ phiên thu: tách đồng hồ hệ thống UTC (tra cứu) và đồng hồ đơn điệu (đo khoảng thời gian).
    /// </summary>
    public interface ISessionClock
    {
        string SessionId { get; }
        DateTimeOffset UtcNow { get; }
        long ElapsedMicroseconds { get; }
        double ElapsedMilliseconds { get; }
        void ResetSession(string? newSessionId = null);
        void SetReplayTime(DateTimeOffset utcNow, long monotonicUs);
        void ClearReplayTime();
    }

    /// <summary>
    /// Đồng hồ phiên thu thời gian thực dựa trên DateTimeOffset.UtcNow và Stopwatch đơn điệu.
    /// Hỗ trợ ghi đè thời gian tạm thời khi phát lại phiên thu (Offline Replay).
    /// </summary>
    public sealed class SessionClock : ISessionClock
    {
        private long _startTimestamp;
        private bool _isReplayOverride;
        private DateTimeOffset _replayUtc;
        private long _replayMonotonicUs;

        public string SessionId { get; private set; }

        public SessionClock(string? sessionId = null)
        {
            SessionId = string.IsNullOrWhiteSpace(sessionId)
                ? $"SES_{DateTime.Now:yyyyMMdd_HHmmss}"
                : sessionId;
            _startTimestamp = Stopwatch.GetTimestamp();
        }

        public DateTimeOffset UtcNow => _isReplayOverride ? _replayUtc : DateTimeOffset.UtcNow;

        public long ElapsedMicroseconds
        {
            get
            {
                if (_isReplayOverride) return _replayMonotonicUs;
                long deltaTicks = Stopwatch.GetTimestamp() - _startTimestamp;
                return (long)(deltaTicks * 1_000_000.0 / Stopwatch.Frequency);
            }
        }

        public double ElapsedMilliseconds => ElapsedMicroseconds / 1000.0;

        public void ResetSession(string? newSessionId = null)
        {
            SessionId = string.IsNullOrWhiteSpace(newSessionId)
                ? $"SES_{DateTime.Now:yyyyMMdd_HHmmss}"
                : newSessionId;
            _startTimestamp = Stopwatch.GetTimestamp();
            _isReplayOverride = false;
        }

        public void SetReplayTime(DateTimeOffset utcNow, long monotonicUs)
        {
            _isReplayOverride = true;
            _replayUtc = utcNow;
            _replayMonotonicUs = monotonicUs;
        }

        public void ClearReplayTime()
        {
            _isReplayOverride = false;
        }
    }

    /// <summary>
    /// Đồng hồ giả lập đơn điệu phục vụ kiểm thử đơn vị (Unit Test) xác định 100%.
    /// </summary>
    public sealed class FakeSessionClock : ISessionClock
    {
        private DateTimeOffset _currentUtc;
        private long _elapsedUs;

        public string SessionId { get; private set; }

        public FakeSessionClock(string sessionId = "SES_TEST_01", DateTimeOffset? initialUtc = null)
        {
            SessionId = sessionId;
            _currentUtc = initialUtc ?? new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
            _elapsedUs = 0;
        }

        public DateTimeOffset UtcNow => _currentUtc;
        public long ElapsedMicroseconds => _elapsedUs;
        public double ElapsedMilliseconds => _elapsedUs / 1000.0;

        public void AdvanceMicroseconds(long deltaUs)
        {
            if (deltaUs < 0) deltaUs = 0;
            _elapsedUs += deltaUs;
            _currentUtc = _currentUtc.AddTicks(deltaUs * 10); // 1 us = 10 ticks
        }

        public void AdvanceMilliseconds(double deltaMs)
        {
            AdvanceMicroseconds((long)Math.Round(deltaMs * 1000.0));
        }

        public void ResetSession(string? newSessionId = null)
        {
            if (!string.IsNullOrWhiteSpace(newSessionId))
                SessionId = newSessionId;
            _elapsedUs = 0;
        }

        public void SetReplayTime(DateTimeOffset utcNow, long monotonicUs)
        {
            _currentUtc = utcNow;
            _elapsedUs = monotonicUs;
        }

        public void ClearReplayTime()
        {
        }
    }
}
