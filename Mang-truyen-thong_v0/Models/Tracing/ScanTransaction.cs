using System;
using System.Collections.Generic;

namespace MangTruyenThong.Models.Tracing
{
    /// <summary>
    /// Kết quả phân rã độ trễ theo từng đoạn của một giao dịch ScanTransaction (đơn vị: ms).
    /// </summary>
    public sealed class LatencyBreakdown
    {
        public string TransactionId { get; set; } = string.Empty;
        public TransactionOrigin Origin { get; set; }
        public ScanTransactionState FinalState { get; set; }
        public ImageMatchStatus ImageStatus { get; set; }

        /// <summary>A -> B: Từ lúc SCADA phát hiện D751=1 đến lúc bắt đầu gửi trigger 'T' (chỉ có cho PlcAutoD751).</summary>
        public double? SegmentAB_Ms { get; set; }

        /// <summary>B -> C: Từ lúc gửi trigger 'T' đến khi nhận đủ bản tin mã vạch trên cổng 51236.</summary>
        public double? SegmentBC_Ms { get; set; }

        /// <summary>C -> D: Từ lúc nhận mã đến khi bắt đầu ghi kết quả xuống PLC qua SLMP.</summary>
        public double? SegmentCD_Ms { get; set; }

        /// <summary>D -> E: Từ lúc bắt đầu ghi kết quả đến khi nhận phản hồi SLMP EndCode=0x0000 cho cờ M4555/M4556.</summary>
        public double? SegmentDE_Ms { get; set; }

        /// <summary>A -> F: Toàn giao dịch quan sát tại SCADA từ khi thấy D751=1 đến khi quan sát PLC hạ D751=0.</summary>
        public double? SegmentAF_Ms { get; set; }

        /// <summary>B -> I: Nhánh ảnh JPEG từ lúc gửi trigger 'T' đến khi nhận đủ ảnh trên cổng 1000.</summary>
        public double? SegmentBI_Ms { get; set; }

        /// <summary>Thời gian giữ cờ tối thiểu theo cấu hình D2500 (hoặc mặc định 500ms) — tách riêng khỏi thời gian xử lý.</summary>
        public int ConfiguredHoldTimeMs { get; set; } = 500;
    }

    /// <summary>
    /// Thống kê phân bố độ trễ cho một đoạn đo (tương ứng Bảng 5.4 trong báo cáo).
    /// </summary>
    public sealed class LatencySegmentStats
    {
        public string SegmentCode { get; set; } = string.Empty;
        public string SegmentDescription { get; set; } = string.Empty;
        public int SampleCount { get; set; }
        public double MinMs { get; set; }
        public double AvgMs { get; set; }
        public double MedianMs { get; set; }
        public double P95Ms { get; set; }
        public double MaxMs { get; set; }
        public string Note { get; set; } = string.Empty;
    }

    /// <summary>
    /// Đơn vị giao dịch trung tâm: Yêu cầu -> Trigger Camera -> Nhận Mã & Ảnh -> Ghi kết quả PLC -> Quan sát PLC hạ D751.
    /// </summary>
    public sealed class ScanTransaction
    {
        public string TransactionId { get; set; } = string.Empty;
        public string SessionId { get; set; } = string.Empty;
        public TransactionOrigin Origin { get; set; }
        public ScanTransactionState State { get; set; } = ScanTransactionState.Created;
        public ImageMatchStatus ImageStatus { get; set; } = ImageMatchStatus.WaitingImage;

        public DateTimeOffset CreatedUtc { get; set; }
        public long StartMonotonicUs { get; set; }
        public long EndMonotonicUs { get; set; }

        // Các mốc thời gian đơn điệu (µs từ đầu phiên)
        public long? MilestoneA_Us { get; set; } // Nhận yêu cầu D751=1
        public long? MilestoneB_Us { get; set; } // Gửi trigger 'T'
        public long? MilestoneC_Us { get; set; } // Nhận kết quả mã vạch
        public long? MilestoneD_Us { get; set; } // Bắt đầu ghi kết quả xuống PLC (D800..D820)
        public long? MilestoneE_Us { get; set; } // Nhận phản hồi SLMP EndCode=0x0000 của thao tác bật M4555/M4556
        public long? MilestoneF_Us { get; set; } // Quan sát PLC hạ D751 về 0
        public long? MilestoneI_Us { get; set; } // Nhận xong ảnh JPEG trên cổng 1000

        public int ConfiguredHoldTimeMs { get; set; } = 500;
        public bool ReturnBarcodeDataNotReq { get; set; }

        public string BarcodeText { get; set; } = string.Empty;
        public int BarcodeType { get; set; } = 1;
        public bool IsOk { get; set; }
        public string? ImageRelativePath { get; set; }
        public int MatchedImageCount { get; set; }

        public List<UnifiedObservedEvent> PrimaryEvents { get; set; } = new();

        public string OriginText => Origin switch
        {
            TransactionOrigin.PlcAutoD751 => "PLC D751 (Tự động)",
            TransactionOrigin.ManualScada => "Trigger Tay (SCADA)",
            TransactionOrigin.Benchmark => "Benchmark Độ trễ",
            _ => Origin.ToString()
        };

        public string BarcodeTypeText => BarcodeType switch
        {
            2 => "EAN-13 (Type 2)",
            3 => "Code 128 (Type 3)",
            4 => "QR Code (Type 4)",
            _ => "NG / Lỗi (Type 1)"
        };
    }
}
