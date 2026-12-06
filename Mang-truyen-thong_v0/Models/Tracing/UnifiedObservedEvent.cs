using System;
using System.Collections.Generic;

namespace MangTruyenThong.Models.Tracing
{
    /// <summary>
    /// Giá trị kỹ thuật đã được diễn giải theo hồ sơ ngữ nghĩa kèm thông tin truy vết manual.
    /// </summary>
    public sealed class SemanticTagValue
    {
        public string TagId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public string SourceAddress { get; set; } = string.Empty;
        public string PlcIntermediateAddress { get; set; } = string.Empty;
        public long RawValue { get; set; }
        public double ScaledValue { get; set; }
        public string Unit { get; set; } = string.Empty;
        public string FormattedEngineeringValue =>
            string.IsNullOrWhiteSpace(Unit) ? $"{ScaledValue:0.##}" : $"{ScaledValue:0.##} {Unit}";
        public string ReferenceSource { get; set; } = string.Empty;
        public string ProfileVersion { get; set; } = "1.0";
        public DataQualityBadge Quality { get; set; } = new();
    }

    /// <summary>
    /// Sự kiện quan sát thống nhất từ mọi nguồn (PLC SLMP, Matrix 220, Sniffer RS-485, Sniffer RS-422, Ethernet Sniffer, Coordinator).
    /// Tương ứng Bảng 2.2 trong báo cáo đồ án.
    /// </summary>
    public sealed class UnifiedObservedEvent
    {
        public string SessionId { get; set; } = string.Empty;
        public long EventId { get; set; }
        public string Source { get; set; } = string.Empty;
        public string EventType { get; set; } = string.Empty;
        public string? TransactionId { get; set; }
        public string CorrelationRole { get; set; } = "ContextWindow";
        public DateTimeOffset ScadaTimestampUtc { get; set; }
        public long MonotonicUs { get; set; }
        public DateTimeOffset? CaptureTimestampUtc { get; set; }
        public string CaptureTimestampKind { get; set; } = "ScadaObserved";
        public DataQualityBadge Quality { get; set; } = new();
        public string? RawBytesHex { get; set; }
        public int[]? RmtDurations { get; set; }
        public byte[]? RmtLevels { get; set; }
        public string? ImageRelativePath { get; set; }
        public string Summary { get; set; } = string.Empty;
        public List<SemanticTagValue> SemanticTags { get; set; } = new();

        public double MonotonicMs => MonotonicUs / 1000.0;
        public string LocalTimeText => ScadaTimestampUtc.ToLocalTime().ToString("HH:mm:ss.fff");
    }

    /// <summary>
    /// Thông tin cấu hình kết nối tại thời điểm thu phiên (lưu trong manifest.json).
    /// </summary>
    public sealed class SessionConfigInfo
    {
        public string PlcEndpoint { get; set; } = "192.168.3.250:5007";
        public int PlcPollIntervalMs { get; set; } = 100;
        public string CameraEndpoint { get; set; } = "192.168.3.100:51236 / :1000";
        public string Rs485ComPort { get; set; } = "COM_RS485 (921600 bps)";
        public string Rs422ComPort { get; set; } = "COM_RS422 (921600 bps)";
        public string GatewayEndpoint { get; set; } = "192.168.3.80:502";
        public int ContextWindowPaddingMs { get; set; } = 500;
        public int BarcodeTimeoutMs { get; set; } = 3000;
        public int ImageWaitWindowMs { get; set; } = 1500;
    }

    /// <summary>
    /// Tệp manifest.json của một phiên thu thập dữ liệu.
    /// </summary>
    public sealed class SessionManifest
    {
        public string SessionId { get; set; } = string.Empty;
        public string AppVersion { get; set; } = "SCADA-Explorer-UET-2.0";
        public string ProfileVersion { get; set; } = "1.0";
        public DateTimeOffset StartTimeUtc { get; set; }
        public DateTimeOffset EndTimeUtc { get; set; }
        public SessionConfigInfo Configuration { get; set; } = new();
        public long EventsReceived { get; set; }
        public long EventsRecorded { get; set; }
        public long EventsDropped { get; set; }
        public int TotalTransactions { get; set; }
        public int ImageFileCount { get; set; }
    }
}
