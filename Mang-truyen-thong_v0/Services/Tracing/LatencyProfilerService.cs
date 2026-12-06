using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using MangTruyenThong.Models.Tracing;

namespace MangTruyenThong.Services.Tracing
{
    public sealed class OriginStatsSummary
    {
        public int TotalCount { get; set; }
        public int AutoCount { get; set; }
        public int ManualCount { get; set; }
        public int BenchmarkCount { get; set; }
        public int OkCount { get; set; }
        public int NgCount { get; set; }
        public int TimeoutCount { get; set; }
        public int MissingImageCount { get; set; }
    }

    /// <summary>
    /// Bộ phân rã độ trễ theo mốc quan sát tại SCADA (A->B, B->C, C->D, D->E, A->F, B->I)
    /// và tính toán phân bố thống kê (Min, Avg, Median/P50, P95, Max) phục vụ Bảng 3.4 & Bảng 5.4 (Hướng E3).
    /// </summary>
    public sealed class LatencyProfilerService
    {
        /// <summary>
        /// Thống kê tách bạch theo nguồn khởi tạo (Auto / Manual / Benchmark) và phân loại rõ Timeout, NG, Thiếu ảnh.
        /// </summary>
        public OriginStatsSummary ComputeOriginSummary(IEnumerable<ScanTransaction> transactions)
        {
            var summary = new OriginStatsSummary();
            foreach (var tx in transactions ?? Enumerable.Empty<ScanTransaction>())
            {
                summary.TotalCount++;
                switch (tx.Origin)
                {
                    case TransactionOrigin.PlcAutoD751: summary.AutoCount++; break;
                    case TransactionOrigin.ManualScada: summary.ManualCount++; break;
                    case TransactionOrigin.Benchmark: summary.BenchmarkCount++; break;
                }

                if (tx.State == ScanTransactionState.TimedOut || string.Equals(tx.BarcodeText, "TIMEOUT", StringComparison.OrdinalIgnoreCase))
                {
                    summary.TimeoutCount++;
                }
                else if (tx.IsOk)
                {
                    summary.OkCount++;
                }
                else
                {
                    summary.NgCount++;
                }

                if (tx.ImageStatus == ImageMatchStatus.MissingImageTimeout)
                {
                    summary.MissingImageCount++;
                }
            }
            return summary;
        }
        /// <summary>
        /// Tính toán phân rã từng đoạn (ms) từ các mốc đơn điệu (µs) của một giao dịch ScanTransaction.
        /// Không tự suy diễn mốc A và F cho các giao dịch Trigger tay / Benchmark.
        /// </summary>
        public LatencyBreakdown ComputeBreakdown(ScanTransaction tx)
        {
            if (tx == null) throw new ArgumentNullException(nameof(tx));

            return new LatencyBreakdown
            {
                TransactionId = tx.TransactionId,
                Origin = tx.Origin,
                FinalState = tx.State,
                ImageStatus = tx.ImageStatus,
                ConfiguredHoldTimeMs = tx.ConfiguredHoldTimeMs,
                SegmentAB_Ms = (tx.Origin == TransactionOrigin.PlcAutoD751 && tx.MilestoneA_Us.HasValue && tx.MilestoneB_Us.HasValue)
                    ? Math.Round((tx.MilestoneB_Us.Value - tx.MilestoneA_Us.Value) / 1000.0, 2)
                    : null,
                SegmentBC_Ms = (tx.MilestoneB_Us.HasValue && tx.MilestoneC_Us.HasValue)
                    ? Math.Round((tx.MilestoneC_Us.Value - tx.MilestoneB_Us.Value) / 1000.0, 2)
                    : null,
                SegmentCD_Ms = (tx.MilestoneC_Us.HasValue && tx.MilestoneD_Us.HasValue)
                    ? Math.Round((tx.MilestoneD_Us.Value - tx.MilestoneC_Us.Value) / 1000.0, 2)
                    : null,
                SegmentDE_Ms = (tx.MilestoneD_Us.HasValue && tx.MilestoneE_Us.HasValue)
                    ? Math.Round((tx.MilestoneE_Us.Value - tx.MilestoneD_Us.Value) / 1000.0, 2)
                    : null,
                SegmentAF_Ms = (tx.Origin == TransactionOrigin.PlcAutoD751 && tx.MilestoneA_Us.HasValue && tx.MilestoneF_Us.HasValue)
                    ? Math.Round((tx.MilestoneF_Us.Value - tx.MilestoneA_Us.Value) / 1000.0, 2)
                    : null,
                SegmentBI_Ms = (tx.MilestoneB_Us.HasValue && tx.MilestoneI_Us.HasValue)
                    ? Math.Round((tx.MilestoneI_Us.Value - tx.MilestoneB_Us.Value) / 1000.0, 2)
                    : null
            };
        }

        /// <summary>
        /// Tính thống kê phân bố (SampleCount, Min, Avg, Median/P50, P95, Max) cho 6 đoạn đo trên tập giao dịch.
        /// </summary>
        public List<LatencySegmentStats> ComputeSegmentStats(IEnumerable<ScanTransaction> transactions)
        {
            var breakdowns = (transactions ?? Enumerable.Empty<ScanTransaction>())
                .Select(ComputeBreakdown)
                .ToList();

            return new List<LatencySegmentStats>
            {
                BuildStats("A->B", "Nhận yêu cầu D751=1 -> Bắt đầu gửi Trigger 'T'", breakdowns.Select(b => b.SegmentAB_Ms),
                    "Chỉ áp dụng cho giao dịch khởi tạo từ PLC D751"),
                BuildStats("B->C", "Gửi Trigger 'T' -> Nhận đủ chuỗi mã vạch (:51236)", breakdowns.Select(b => b.SegmentBC_Ms),
                    "Độ trễ phản hồi kênh điều khiển/kết quả Matrix 220"),
                BuildStats("C->D", "Nhận mã -> Bắt đầu ghi kết quả xuống PLC", breakdowns.Select(b => b.SegmentCD_Ms),
                    "Thời gian phân loại mã & đóng gói mảng 21 word tại SCADA"),
                BuildStats("D->E", "Ghi kết quả -> Nhận phản hồi SLMP EndCode=0x0000", breakdowns.Select(b => b.SegmentDE_Ms),
                    "Độ trễ giao dịch ghi SLMP 3E Binary qua Ethernet :5007"),
                BuildStats("A->F", "Toàn giao dịch quan sát tại SCADA (D751=1 -> D751=0)", breakdowns.Select(b => b.SegmentAF_Ms),
                    "Bao gồm thời gian giữ cờ tối thiểu D2500; không đồng nhất với thời gian cơ khí xy lanh"),
                BuildStats("B->I", "Nhánh ảnh JPEG: Gửi Trigger 'T' -> Nhận đủ JPEG (:1000)", breakdowns.Select(b => b.SegmentBI_Ms),
                    "Tách riêng với nhánh mã vạch vì PLC không chờ truyền xong ảnh")
            };
        }

        /// <summary>
        /// Xuất bảng tổng hợp thống kê độ trễ theo đoạn ra chuỗi CSV (khớp Bảng 5.4 trong báo cáo).
        /// </summary>
        public string ExportSummaryCsv(IEnumerable<LatencySegmentStats> stats)
        {
            var sb = new StringBuilder();
            sb.AppendLine("SegmentCode,SegmentDescription,SampleCount,MinMs,AvgMs,MedianMs,P95Ms,MaxMs,Note");
            foreach (var s in stats ?? Enumerable.Empty<LatencySegmentStats>())
            {
                sb.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "\"{0}\",\"{1}\",{2},{3:F2},{4:F2},{5:F2},{6:F2},{7:F2},\"{8}\"",
                    s.SegmentCode, s.SegmentDescription, s.SampleCount,
                    s.MinMs, s.AvgMs, s.MedianMs, s.P95Ms, s.MaxMs, s.Note));
            }
            return sb.ToString();
        }

        /// <summary>
        /// Xuất dữ liệu độ trễ của từng mẫu giao dịch ra chuỗi CSV để kiểm chứng độc lập.
        /// </summary>
        public string ExportSamplesCsv(IEnumerable<ScanTransaction> transactions)
        {
            var sb = new StringBuilder();
            sb.AppendLine("TransactionId,Origin,State,ImageStatus,BarcodeText,BarcodeType,SegmentAB_Ms,SegmentBC_Ms,SegmentCD_Ms,SegmentDE_Ms,SegmentAF_Ms,SegmentBI_Ms,ConfiguredHoldTimeMs");
            foreach (var tx in transactions ?? Enumerable.Empty<ScanTransaction>())
            {
                var b = ComputeBreakdown(tx);
                sb.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "\"{0}\",\"{1}\",\"{2}\",\"{3}\",\"{4}\",{5},{6},{7},{8},{9},{10},{11},{12}",
                    tx.TransactionId,
                    tx.Origin,
                    tx.State,
                    tx.ImageStatus,
                    tx.BarcodeText.Replace("\"", "'"),
                    tx.BarcodeType,
                    FormatNullable(b.SegmentAB_Ms),
                    FormatNullable(b.SegmentBC_Ms),
                    FormatNullable(b.SegmentCD_Ms),
                    FormatNullable(b.SegmentDE_Ms),
                    FormatNullable(b.SegmentAF_Ms),
                    FormatNullable(b.SegmentBI_Ms),
                    b.ConfiguredHoldTimeMs));
            }
            return sb.ToString();
        }

        private static string FormatNullable(double? val)
            => val.HasValue ? val.Value.ToString("F2", CultureInfo.InvariantCulture) : "";

        private static LatencySegmentStats BuildStats(string code, string desc, IEnumerable<double?> rawSamples, string note)
        {
            var sorted = rawSamples
                .Where(v => v.HasValue && v.Value >= 0)
                .Select(v => v!.Value)
                .OrderBy(v => v)
                .ToList();

            if (sorted.Count == 0)
            {
                return new LatencySegmentStats
                {
                    SegmentCode = code,
                    SegmentDescription = desc,
                    SampleCount = 0,
                    Note = note
                };
            }

            return new LatencySegmentStats
            {
                SegmentCode = code,
                SegmentDescription = desc,
                SampleCount = sorted.Count,
                MinMs = Math.Round(sorted[0], 2),
                AvgMs = Math.Round(sorted.Average(), 2),
                MedianMs = Math.Round(ComputePercentile(sorted, 0.50), 2),
                P95Ms = Math.Round(ComputePercentile(sorted, 0.95), 2),
                MaxMs = Math.Round(sorted[sorted.Count - 1], 2),
                Note = note
            };
        }

        /// <summary>
        /// Tính phân vị bằng nội suy tuyến tính chuẩn trên mảng đã sắp xếp tăng dần.
        /// </summary>
        public static double ComputePercentile(IReadOnlyList<double> sortedValues, double percentile)
        {
            if (sortedValues == null || sortedValues.Count == 0) return 0;
            if (sortedValues.Count == 1) return sortedValues[0];

            double clamped = Math.Clamp(percentile, 0.0, 1.0);
            double pos = clamped * (sortedValues.Count - 1);
            int lowerIdx = (int)Math.Floor(pos);
            int upperIdx = (int)Math.Ceiling(pos);
            if (lowerIdx == upperIdx) return sortedValues[lowerIdx];

            double weight = pos - lowerIdx;
            return sortedValues[lowerIdx] + weight * (sortedValues[upperIdx] - sortedValues[lowerIdx]);
        }
    }
}
