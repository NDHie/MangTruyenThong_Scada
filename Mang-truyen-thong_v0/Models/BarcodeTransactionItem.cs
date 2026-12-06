using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Bản ghi lịch sử giao dịch quét mã Ethernet Matrix 220.
    /// Lưu trữ đầy đủ dữ liệu gói tin, ảnh chụp tương ứng, độ trễ và các chỉ số thị giác máy.
    /// </summary>
    public class BarcodeTransactionItem
    {
        public int SequenceNumber { get; set; }
        public string TimeString { get; set; } = string.Empty;
        public string Barcode { get; set; } = string.Empty;
        public string Symbology { get; set; } = string.Empty;
        public double LatencyMs { get; set; }
        public string LatencyText => $"{LatencyMs:F1} ms";

        public bool IsGoodRead { get; set; }
        public string StatusText => IsGoodRead ? "GOOD READ" : "READ_NG";

        /// <summary>
        /// Thuộc tính dùng chung cho FrameStatusTextStyle (IsValid: true = Xanh, false = Đỏ)
        /// </summary>
        public bool IsValid => IsGoodRead;

        public IReadOnlyList<Point> Corners { get; set; } = Array.Empty<Point>();
        public string CornersSummary { get; set; } = string.Empty;

        public string RawHex { get; set; } = string.Empty;
        public string RawPayload { get; set; } = string.Empty;

        /// <summary>
        /// Ảnh chụp snapshot của lượt quét này để xem lại lịch sử
        /// </summary>
        public WriteableBitmap? ImageSnapshot { get; set; }

        // ===== CHỈ SỐ THỊ GIÁC MÁY & TỌA ĐỘ ROBOT/PLC =====
        public double CenterX { get; set; }
        public double CenterY { get; set; }
        public double RotationAngleDeg { get; set; }
        public double BoundingWidth { get; set; }
        public double BoundingHeight { get; set; }

        public string CenterText => IsGoodRead ? $"({CenterX:F0}, {CenterY:F0})" : "---";
        public string RotationAngleText => IsGoodRead ? $"{RotationAngleDeg:F1}°" : "---";
        public string BoundingBoxText => IsGoodRead ? $"{BoundingWidth:F0} × {BoundingHeight:F0} px" : "---";
        public string SpatialSummary => IsGoodRead 
            ? $"Tâm: {CenterText} | Góc xoay: {RotationAngleText} | Size: {BoundingBoxText}"
            : "Không có tọa độ không gian";

        /// <summary>
        /// Tính toán tự động tọa độ tâm, góc xoay và kích thước bao từ 4 điểm góc
        /// </summary>
        public void ComputeSpatialMetrics()
        {
            if (Corners == null || Corners.Count < 4)
            {
                CenterX = 0;
                CenterY = 0;
                RotationAngleDeg = 0;
                BoundingWidth = 0;
                BoundingHeight = 0;
                return;
            }

            // 1. Tọa độ trọng tâm
            CenterX = Corners.Average(p => p.X);
            CenterY = Corners.Average(p => p.Y);

            // 2. Góc nghiêng xoay (tính theo cạnh nối corner[0] và corner[1])
            double dx = Corners[1].X - Corners[0].X;
            double dy = Corners[1].Y - Corners[0].Y;
            RotationAngleDeg = Math.Atan2(dy, dx) * (180.0 / Math.PI);

            // 3. Kích thước bao (Bounding Box W x H)
            double minX = Corners.Min(p => p.X);
            double maxX = Corners.Max(p => p.X);
            double minY = Corners.Min(p => p.Y);
            double maxY = Corners.Max(p => p.Y);
            BoundingWidth = Math.Max(0, maxX - minX);
            BoundingHeight = Math.Max(0, maxY - minY);
        }
    }
}

