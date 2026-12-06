using System;
using System.Collections.Generic;
using MangTruyenThong.Models.Tracing;

namespace MangTruyenThong.Services.Tracing
{
    /// <summary>
    /// Bản ghi cảnh báo chẩn đoán sinh từ các quy tắc định lượng RULE-01..RULE-06 (Hướng E2, Mục 3.8).
    /// </summary>
    public sealed class DiagnosticAlertItem
    {
        public string RuleId { get; set; } = string.Empty;
        public DiagnosticSeverity Severity { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        public string? TransactionId { get; set; }
        public long EventId { get; set; }
        public DateTimeOffset TimestampUtc { get; set; }

        public string TimeText => TimestampUtc.ToLocalTime().ToString("HH:mm:ss.fff");
    }

    /// <summary>
    /// Bộ thực thi quy tắc chẩn đoán nhỏ, kiểm chứng được, không suy diễn quá dữ liệu hỗ trợ.
    /// Các quy tắc:
    /// - RULE-01: Khung lỗi CRC/Checksum/độ dài -> Không cập nhật giá trị kỹ thuật đang tin cậy.
    /// - RULE-02: Địa chỉ/Slave không có hồ sơ ngữ nghĩa -> Chỉ hiển thị giá trị thô, không đoán đơn vị.
    /// - RULE-03: Quá thời hạn StaleThresholdMs không nhận cập nhật -> Đánh dấu dữ liệu cũ theo quan sát SCADA.
    /// - RULE-04: Giao dịch camera timeout chờ mã vạch (> BarcodeTimeoutMs).
    /// - RULE-05: Thiếu ảnh (MissingImageTimeout), nhiều ảnh mơ hồ (Ambiguous), hoặc kết quả mã/ảnh ngoài giao dịch.
    /// - RULE-06: PLC chưa hạ yêu cầu D751 trong thời gian chờ an toàn.
    /// </summary>
    public sealed class DiagnosticRuleEngine
    {
        private readonly SemanticTagRegistry _registry;
        private readonly object _lock = new();
        private readonly List<DiagnosticAlertItem> _alerts = new();

        public DiagnosticRuleEngine(SemanticTagRegistry registry)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        }

        public IReadOnlyList<DiagnosticAlertItem> Alerts
        {
            get { lock (_lock) { return _alerts.ToArray(); } }
        }

        public void ClearAlerts()
        {
            lock (_lock) { _alerts.Clear(); }
        }

        /// <summary>
        /// Đánh giá một khung tin Modbus RTU vừa giải mã (RULE-01 & RULE-02).
        /// </summary>
        public List<DiagnosticAlertItem> EvaluateFrame(SemanticFrameEvaluation eval, long eventId, DateTimeOffset nowUtc, string? transactionId = null)
        {
            var list = new List<DiagnosticAlertItem>();
            if (eval == null) return list;

            if (eval.Quality.FrameValidity != FrameValidityState.Valid)
            {
                var alert = new DiagnosticAlertItem
                {
                    RuleId = "RULE-01",
                    Severity = DiagnosticSeverity.Warning,
                    Title = "Khung truyền thông không hợp lệ (CRC / Độ dài)",
                    Detail = $"{eval.StructuralSummary} Giữ nguyên giá trị kỹ thuật tin cậy gần nhất.",
                    TransactionId = transactionId,
                    EventId = eventId,
                    TimestampUtc = nowUtc
                };
                AddAlertInternal(alert);
                list.Add(alert);
            }
            else if (eval.Quality.Interpretability == InterpretabilityState.StructuralOnlyNoProfile)
            {
                var alert = new DiagnosticAlertItem
                {
                    RuleId = "RULE-02",
                    Severity = DiagnosticSeverity.Info,
                    Title = "Thanh ghi chưa có hồ sơ ngữ nghĩa (Chỉ giải mã cấu trúc)",
                    Detail = $"{eval.StructuralSummary} Chỉ hiển thị giá trị thô Hex/Dec, không suy đoán đơn vị.",
                    TransactionId = transactionId,
                    EventId = eventId,
                    TimestampUtc = nowUtc
                };
                AddAlertInternal(alert);
                list.Add(alert);
            }

            return list;
        }

        /// <summary>
        /// Đánh giá một giao dịch quét mã vạch hoặc sự kiện điều phối (RULE-04, RULE-05, RULE-06).
        /// </summary>
        public List<DiagnosticAlertItem> EvaluateTransactionOrEvent(ScanTransaction? tx, UnifiedObservedEvent? ev, DateTimeOffset nowUtc)
        {
            var list = new List<DiagnosticAlertItem>();

            if (tx != null)
            {
                if (tx.State == ScanTransactionState.TimedOut)
                {
                    var alert = new DiagnosticAlertItem
                    {
                        RuleId = "RULE-04",
                        Severity = DiagnosticSeverity.Error,
                        Title = $"Giao dịch {tx.TransactionId} quá hạn chờ mã vạch (Camera Timeout)",
                        Detail = $"Không nhận được bản tin kết quả trên cổng 51236 trong thời hạn quy định. Đã ghi NG (D800=1, M4556=1).",
                        TransactionId = tx.TransactionId,
                        EventId = ev?.EventId ?? 0,
                        TimestampUtc = nowUtc
                    };
                    AddAlertInternal(alert);
                    list.Add(alert);
                }

                if (tx.ImageStatus == ImageMatchStatus.MissingImageTimeout ||
                    tx.ImageStatus == ImageMatchStatus.AmbiguousMultipleImages)
                {
                    var alert = new DiagnosticAlertItem
                    {
                        RuleId = "RULE-05",
                        Severity = DiagnosticSeverity.Warning,
                        Title = $"Giao dịch {tx.TransactionId} có trạng thái ảnh [{tx.ImageStatus}]",
                        Detail = tx.ImageStatus == ImageMatchStatus.MissingImageTimeout
                            ? "Đã đóng cửa sổ chờ ảnh JPEG (1500 ms) để không ghép nhầm ảnh của lượt quét sau."
                            : "Có nhiều hơn 1 khung ảnh JPEG rơi vào cùng cửa sổ giao dịch.",
                        TransactionId = tx.TransactionId,
                        EventId = ev?.EventId ?? 0,
                        TimestampUtc = nowUtc
                    };
                    AddAlertInternal(alert);
                    list.Add(alert);
                }
            }

            if (ev != null)
            {
                if (ev.EventType == "LATE_OR_UNSOLICITED_BARCODE" || ev.EventType == "CAM_IMAGE_UNASSIGNED" || ev.EventType == "TRIGGER_REJECTED_BUSY")
                {
                    var alert = new DiagnosticAlertItem
                    {
                        RuleId = "RULE-05",
                        Severity = DiagnosticSeverity.Warning,
                        Title = $"Phát hiện sự kiện ngoài giao dịch chính [{ev.EventType}]",
                        Detail = ev.Summary,
                        TransactionId = ev.TransactionId,
                        EventId = ev.EventId,
                        TimestampUtc = nowUtc
                    };
                    AddAlertInternal(alert);
                    list.Add(alert);
                }
                else if (ev.EventType == "PLC_D751_CLEAR_TIMEOUT")
                {
                    var alert = new DiagnosticAlertItem
                    {
                        RuleId = "RULE-06",
                        Severity = DiagnosticSeverity.Error,
                        Title = "PLC chưa hạ yêu cầu D751 trong thời gian chờ quy định",
                        Detail = ev.Summary,
                        TransactionId = ev.TransactionId,
                        EventId = ev.EventId,
                        TimestampUtc = nowUtc
                    };
                    AddAlertInternal(alert);
                    list.Add(alert);
                }
            }

            return list;
        }

        /// <summary>
        /// Kiểm tra độ mới của các tag đã nhận (RULE-03: quá thời hạn StaleThresholdMs không nhận mẫu mới).
        /// </summary>
        public List<DiagnosticAlertItem> CheckStaleTags(long nowMonotonicUs, DateTimeOffset nowUtc, int staleThresholdMs = 3000)
        {
            var list = new List<DiagnosticAlertItem>();
            long thresholdUs = (long)staleThresholdMs * 1000L;
            var snapshots = _registry.GetTrustedSnapshots();

            foreach (var kv in snapshots)
            {
                long ageUs = nowMonotonicUs - kv.Value.UpdatedMonotonicUs;
                if (ageUs > thresholdUs)
                {
                    var alert = new DiagnosticAlertItem
                    {
                        RuleId = "RULE-03",
                        Severity = DiagnosticSeverity.Warning,
                        Title = $"Dữ liệu tag [{kv.Key}] đã cũ theo quan sát SCADA (StaleObserved)",
                        Detail = $"Tag {kv.Key} (giá trị gần nhất = {kv.Value.ScaledValue:0.##}) chưa có bản cập nhật mới sau {ageUs / 1000.0:F0} ms (> {staleThresholdMs} ms).",
                        TransactionId = null,
                        EventId = 0,
                        TimestampUtc = nowUtc
                    };
                    AddAlertInternal(alert);
                    list.Add(alert);
                }
            }

            return list;
        }

        private void AddAlertInternal(DiagnosticAlertItem alert)
        {
            lock (_lock)
            {
                _alerts.Insert(0, alert);
                if (_alerts.Count > 500)
                {
                    _alerts.RemoveAt(_alerts.Count - 1);
                }
            }
        }
    }
}
