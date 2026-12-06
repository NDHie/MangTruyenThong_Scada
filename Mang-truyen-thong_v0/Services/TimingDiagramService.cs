using System;
using System.Collections.Generic;
using System.Text;
using MangTruyenThong.Models;
using MangTruyenThong.Utils;
using ScottPlot;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Dịch vụ tái tạo giản đồ xung thời gian (Timing Diagram / Oscilloscope) và phân tích cấu trúc khung tin
    /// Hỗ trợ mô phỏng bản chất vật lý chính xác và trực quan hóa lỗi cho 4 chuẩn giao thức:
    /// Ethernet, RS-232, RS-485, RS-422.
    /// </summary>
    public class TimingDiagramService : ITimingDiagramService
    {
        public void RenderTimingDiagram(Plot plot, NetworkFrameItem? frame)
        {

            plot.Clear();
            plot.FigureBackground.Color = Color.FromHex("#1E1E1E");
            plot.DataBackground.Color = Color.FromHex("#18181B");
            plot.Axes.Color(Color.FromHex("#94A3B8"));
            plot.Grid.MajorLineColor = Color.FromHex("#27272A");

            if (frame == null)
            {
                RenderStandbyScreen(plot);
                return;
            }

            // Nếu là khung tin RS-422 có dữ liệu xung thực tế: ưu tiên hiển thị chế độ đa kênh Multi-Axis (Master Tx vs Slave Rx)
            if (frame.Protocol == NetworkProtocolType.RS422 && frame.RmtDurations != null && frame.RmtDurations.Count > 0)
            {
                var packet = new RawPulsePacket
                {
                    Channel = frame.Channel,
                    Durations = new List<int>(frame.RmtDurations),
                    Levels = frame.RmtLevels.ConvertAll(l => (byte)l)
                };
                SetupRs422MultiAxisPlot(plot);
                RenderRs422PulsePacket(plot, packet);
                return;
            }

            // Nếu khung tin có dữ liệu xung thực tế từ ngoại vi RMT của ESP32: ưu tiên vẽ dạng sóng vuông thực tế RMT
            if (frame.RmtDurations != null && frame.RmtDurations.Count > 0)
            {
                string title = $"CHI TIẾT XUNG THẬT (ESP32 RMT): [{frame.FrameType}] | Data: {frame.RawHexString} | {frame.ParsedSummary} | Tổng thời gian: {frame.RmtDurations.Sum()} µs";
                RenderRmtWaveform(plot, frame.RmtLevels, frame.RmtDurations, title);
                return;
            }

            switch (frame.Protocol)
            {
                case NetworkProtocolType.Ethernet:
                    RenderEthernetBlockDiagram(plot, frame);
                    break;

                case NetworkProtocolType.RS232:
                case NetworkProtocolType.RS485:
                case NetworkProtocolType.RS422:
                default:
                    RenderSerialUartWaveform(plot, frame);
                    break;
            }
        }

        public double GetTotalXSpan(NetworkFrameItem? frame)
        {
            if (frame == null) return 50.0;

            if (frame.RmtDurations != null && frame.RmtDurations.Count > 0)
            {
                return Math.Max(frame.RmtDurations.Sum(), 100);
            }

            if (frame.Protocol == NetworkProtocolType.Ethernet)
            {
                int payloadLen = Math.Max(frame.Length, 12);
                return 61.0 + payloadLen + 5.0;
            }

            if (frame.BitStream != null && frame.BitStream.Length > 0)
            {
                return 1.0 + frame.BitStream.Length + 2.0;
            }

            byte[] bytes = frame.RawBytes;
            if (bytes == null || bytes.Length == 0)
            {
                bytes = ParseHexToBytes(frame.RawHexString, new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x01, 0x84, 0x0A });
            }

            int maxBytes = Math.Min(bytes.Length, 8);
            // 1.0 initial idle + 10 bits per byte + 2.0 end idle
            return 1.0 + (maxBytes * 10.0) + 2.0;
        }

        private void RenderStandbyScreen(Plot plot)
        {
            plot.Title("HỆ THỐNG TÁI TẠO GIẢN ĐỒ THỜI GIAN & OSCILLOSCOPE [CHẾ ĐỘ CHỜ]", 12);
            plot.Axes.Title.Label.ForeColor = Color.FromHex("#94A3B8");
            plot.Axes.Bottom.Label.Text = "Thời Gian T (Chu kỳ mẫu tín hiệu)";
            plot.Axes.Left.Label.Text = "Mức Biên Độ Logic (0 - 1)";

            // Đường mức chuẩn Idle
            var line = plot.Add.ScatterLine(new double[] { 0, 10, 20, 30, 40, 50 }, new double[] { 1, 1, 1, 1, 1, 1 }, Color.FromHex("#334155"));
            line.LineWidth = 1.5f;

            var standbyAnno = plot.Add.Annotation(
                "+=============================================================+\n" +
                "|            CHUA CHON KHUNG TIN DE BOC TACH TIN HIEU         |\n" +
                "+-------------------------------------------------------------+\n" +
                "| - Bam nut [Bat Gia Lap] hoac click chon mot hang trong bang |\n" +
                "| - Toan bo gian do xung va telemetry se tu dong quet hien thi|\n" +
                "+=============================================================+",
                Alignment.MiddleCenter);
            standbyAnno.LabelFontName = "Consolas";
            standbyAnno.LabelFontSize = 11;
            standbyAnno.LabelFontColor = Color.FromHex("#38BDF8");
            standbyAnno.LabelBackgroundColor = Color.FromHex("#090D16").WithAlpha(0.92f);
            standbyAnno.LabelBorderColor = Color.FromHex("#1E293B");

            plot.Axes.SetLimits(-2, 52, -0.2, 1.4);
        }

        #region 1. SERIAL UART WAVEFORM (RS-232, RS-485, RS-422)
        /// <summary>
        /// Chuyển đổi chuỗi Hex thành mảng nhị phân và vẽ xung vuông UART với Start bit (0), Stop bit (1)
        /// Hỗ trợ can thiệp dạng sóng theo bản chất vật lý từng giao thức khi có lỗi (Error Overlay)
        /// </summary>
        private void RenderSerialUartWaveform(Plot plot, NetworkFrameItem frame)
        {
            byte[] bytes = frame.RawBytes;
            if (bytes == null || bytes.Length == 0)
            {
                bytes = ParseHexToBytes(frame.RawHexString, new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x01, 0x84, 0x0A });
            }

            int maxBytes = Math.Min(bytes.Length, 8);
            const int samplesPerBit = 10;
            const double bitPeriod = 1.0;
            double sampleInterval = bitPeriod / samplesPerBit;

            bool isRs422Fault = (frame.Protocol == NetworkProtocolType.RS422 && !frame.IsValid);
            // Với RS-422 bị lỗi suy giảm vi sai: Bóp nghẹt biên độ xung chỉ còn dao động sát trục 0 (Biên độ < 0.2)
            double logicHighLevel = isRs422Fault ? 0.15 : 1.0;
            double logicLowLevel = isRs422Fault ? 0.03 : 0.0;

            var sampleList = new List<double>();

            // 1. Mức Idle ban đầu (1 bit = logicHighLevel ở Logic 1 - Mark)
            for (int s = 0; s < samplesPerBit; s++)
            {
                sampleList.Add(logicHighLevel);
            }

            double currentBitTime = 1.0;
            var byteStartTimes = new List<double>();

            if (frame.BitStream != null && frame.BitStream.Length > 0)
            {
                // Ánh xạ trực tiếp từ BitStream (mảng các bit 0 và 1) của khung tin vào mẫu sóng ScottPlot
                for (int i = 0; i < frame.BitStream.Length; i++)
                {
                    double bit = frame.BitStream[i];
                    double level = bit > 0.5 ? logicHighLevel : logicLowLevel;
                    for (int s = 0; s < samplesPerBit; s++)
                    {
                        sampleList.Add(level);
                    }
                }
                currentBitTime = 1.0 + frame.BitStream.Length;

                // Thêm nhãn và vạch ranh giới các byte
                int bitsPerByte = maxBytes > 0 ? (frame.BitStream.Length / maxBytes) : 10;
                if (bitsPerByte < 8) bitsPerByte = 10;

                for (int bIdx = 0; bIdx < maxBytes; bIdx++)
                {
                    byte b = (bytes != null && bIdx < bytes.Length) ? bytes[bIdx] : (byte)0;
                    double byteStartTime = 1.0 + (bIdx * bitsPerByte);

                    // Nhãn Start bit & Stop bit
                    AddPeakLabel(plot, "ST:0", byteStartTime + 0.5, -0.15, Color.FromHex("#F59E0B"), 8.5f);
                    AddPeakLabel(plot, "SP:1", byteStartTime + bitsPerByte - 0.5, isRs422Fault ? 0.35 : 1.15, Color.FromHex("#38BDF8"), 8.5f);

                    // Đường dóng dọc phân tách giữa các byte
                    var vl = plot.Add.VerticalLine(byteStartTime + bitsPerByte);
                    vl.Color = Color.FromHex("#475569");
                    vl.LinePattern = LinePattern.Dashed;
                    vl.LineWidth = 1;

                    // Gắn nhãn giải mã chức năng lên trên đỉnh sóng
                    string byteRole = GetUartByteRole(bIdx, b, maxBytes);
                    double byteMid = byteStartTime + (bitsPerByte / 2.0);
                    AddPeakLabel(plot, byteRole, byteMid, isRs422Fault ? 0.45 : 1.30, Color.FromHex("#34D399"), 9.5f, true);
                }
            }
            else
            {
                for (int bIdx = 0; bIdx < maxBytes; bIdx++)
                {
                    byte b = bytes[bIdx];
                    double byteStartTime = currentBitTime;
                    byteStartTimes.Add(byteStartTime);

                    // [Bit Start = 0 (Space)]
                    for (int s = 0; s < samplesPerBit; s++) sampleList.Add(logicLowLevel);
                    AddPeakLabel(plot, "ST:0", byteStartTime + 0.5, -0.15, Color.FromHex("#F59E0B"), 8.5f);
                    currentBitTime += 1.0;

                    // [8 Data Bits (LSB First: bit 0 -> bit 7)]
                    for (int i = 0; i < 8; i++)
                    {
                        double bitVal = ((b >> i) & 1) == 1 ? logicHighLevel : logicLowLevel;
                        for (int s = 0; s < samplesPerBit; s++) sampleList.Add(bitVal);
                        AddPeakLabel(plot, ((b >> i) & 1) == 1 ? "1" : "0", currentBitTime + 0.5, bitVal >= (logicHighLevel * 0.8) ? (logicHighLevel - 0.15) : 0.15, Color.FromHex("#94A3B8"), 8f);
                        currentBitTime += 1.0;
                    }

                    // [Bit Stop = 1 (Mark)]
                    for (int s = 0; s < samplesPerBit; s++) sampleList.Add(logicHighLevel);
                    AddPeakLabel(plot, "SP:1", currentBitTime + 0.5, isRs422Fault ? 0.35 : 1.15, Color.FromHex("#38BDF8"), 8.5f);
                    currentBitTime += 1.0;

                    // Đường dóng dọc phân tách giữa các byte
                    var vl = plot.Add.VerticalLine(currentBitTime);
                    vl.Color = Color.FromHex("#475569");
                    vl.LinePattern = LinePattern.Dashed;
                    vl.LineWidth = 1;

                    // Gắn nhãn giải mã chức năng lên trên đỉnh sóng của Byte
                    string byteRole = GetUartByteRole(bIdx, b, maxBytes);
                    double byteMid = byteStartTime + 5.0;
                    AddPeakLabel(plot, byteRole, byteMid, isRs422Fault ? 0.45 : 1.30, Color.FromHex("#34D399"), 9.5f, true);
                }
            }

            // Mức Idle kết thúc (2 bit = 2.0 ở Logic 1)
            for (int s = 0; s < samplesPerBit * 2; s++)
            {
                sampleList.Add(logicHighLevel);
            }
            currentBitTime += 2.0;

            // Đường vạch ranh giới đầu tiên
            var vlStart = plot.Add.VerticalLine(1.0);
            vlStart.Color = Color.FromHex("#475569");
            vlStart.LinePattern = LinePattern.Dashed;
            vlStart.LineWidth = 1;

            // Sử dụng Signal để vẽ xung vuông sắc nét với hiệu năng tối ưu
            var sig = plot.Add.Signal(sampleList.ToArray());
            sig.Data.Period = sampleInterval;
            sig.Data.XOffset = 0.0;

            // Màu dạ quang Oscilloscope: Xanh lá neon (#00E676), Vàng neon (#FFD600), hoặc Đỏ cảnh báo (#EF4444)
            if (isRs422Fault)
            {
                sig.Color = Color.FromHex("#EF4444"); // Đỏ báo suy hao
            }
            else
            {
                sig.Color = frame.Protocol == NetworkProtocolType.RS422 ? Color.FromHex("#FFD600") : Color.FromHex("#00E676");
            }
            sig.LineWidth = 2.5f;

            // =========================================================================
            // GỌI CHỒNG LỚP (ERROR OVERLAY) CHO TỪNG GIAO THỨC THEO BẢN CHẤT VẬT LÝ
            // =========================================================================

            if (!frame.IsValid)
            {
                if (frame.Protocol == NetworkProtocolType.RS232)
                {
                    // 2. Giao thức RS-232: Lỗi Framing Error / Lệch Baudrate
                    // Xác định vị trí Stop Bit của byte cuối cùng
                    int targetByteIdx = Math.Max(0, maxBytes - 1);
                    double stopBitStart = byteStartTimes[targetByteIdx] + 9.0;
                    double stopBitEnd = stopBitStart + 1.0;
                    RenderFramingError(plot, stopBitStart, stopBitEnd);
                }
                else if (frame.Protocol == NetworkProtocolType.RS485)
                {
                    // 3. Giao thức RS-485: Lỗi CRC-16 do can nhiễu EMI
                    // Khoanh vùng 16 bit cuối (2 bytes CRC)
                    int crcStartByteIdx = Math.Max(0, maxBytes - 2);
                    double crcStartX = byteStartTimes[crcStartByteIdx];
                    double crcEndX = byteStartTimes[maxBytes - 1] + 10.0;
                    RenderCrcHatch(plot, crcStartX, crcEndX);
                }
                else if (frame.Protocol == NetworkProtocolType.RS422)
                {
                    // 4. Giao thức RS-422: Lỗi suy giảm vi sai
                    RenderDifferentialAttenuation(plot, 1.0, currentBitTime - 2.0);
                }
            }

            plot.Title($"GIẢN ĐỒ XUNG THỜI GIAN & GIẢI MÃ BỘ TRUYỀN THÔNG {frame.ProtocolName.ToUpper()}", 12);
            plot.Axes.Title.Label.ForeColor = Color.FromHex("#38BDF8");
            plot.Axes.Bottom.Label.Text = "Thời Gian T (Chu kỳ bit T_bit = 1/Baudrate)";
            plot.Axes.Left.Label.Text = "Mức Logic (0: Space/Low, 1: Mark/High)";
            plot.Axes.SetLimits(-1, currentBitTime, -0.35, 1.6);
        }

        #region 1.1 ERROR OVERLAY HELPERS (RS-232, RS-485, RS-422)

        /// <summary>
        /// RS-232 Framing Error: Vẽ chồng lớp tại vị trí Stop Bit.
        /// Đường 1 (Sóng lý tưởng): Nét đứt màu xám giật lên mức Logic 1.
        /// Đường 2 (Sóng lỗi thực tế): Nét liền màu đỏ cắm thẳng xuống mức Logic 0 đè lên cùng tọa độ.
        /// </summary>
        private void RenderFramingError(Plot plot, double startX, double endX)
        {
            // Đường 1: Sóng lý tưởng (Expected Stop Bit = Logic 1) nét đứt màu xám
            var idealLine = plot.Add.ScatterLine(
                new double[] { startX, startX, endX, endX },
                new double[] { 0.0, 1.0, 1.0, 1.0 },
                Color.FromHex("#94A3B8")
            );
            idealLine.LineWidth = 2.5f;
            idealLine.LinePattern = LinePattern.Dashed;

            // Đường 2: Sóng lỗi thực tế (Actual Pin State = Logic 0) nét liền màu đỏ cắm thẳng xuống 0
            var errorLine = plot.Add.ScatterLine(
                new double[] { startX, endX },
                new double[] { 0.0, 0.0 },
                Color.FromHex("#EF4444")
            );
            errorLine.LineWidth = 3.5f;

            // Nhãn cảnh báo Framing Error tại tọa độ Stop Bit
            var flag = plot.Add.Polygon(new Coordinates[]
            {
                new(startX, 0.0),
                new(endX, 0.0),
                new(endX, -0.25),
                new(startX, -0.25)
            });
            flag.FillColor = Color.FromHex("#EF4444").WithAlpha(0.25f);
            flag.LineColor = Color.FromHex("#EF4444");
            flag.LineWidth = 1.5f;

            AddPeakLabel(plot, "FRAMING ERROR (SP=0)", (startX + endX) / 2.0, -0.28, Color.FromHex("#EF4444"), 8.5f, true);
        }

        /// <summary>
        /// RS-485 CRC-16 Error: Tính toán tọa độ X của 16 bit cuối (2 bytes CRC).
        /// Vẽ đè mảng nền Polygon màu đỏ bán trong suốt với hiệu ứng gạch chéo để khoanh vùng khu vực bị lật bit do nhiễu EMI.
        /// </summary>
        private void RenderCrcHatch(Plot plot, double startX, double endX)
        {
            double yBottom = -0.05;
            double yTop = 1.05;

            // Mảng nền đỏ bán trong suốt bao trùm toàn bộ khu vực 2 bytes CRC
            var poly = plot.Add.Polygon(new Coordinates[]
            {
                new(startX, yBottom),
                new(endX, yBottom),
                new(endX, yTop),
                new(startX, yTop)
            });
            poly.FillColor = Color.FromHex("#EF4444").WithAlpha(0.28f);
            poly.LineColor = Color.FromHex("#EF4444");
            poly.LineWidth = 2.0f;
            poly.LinePattern = LinePattern.Dashed;

            // Vẽ các đường gạch chéo Hatch Pattern mô phỏng can nhiễu EMI lật bit
            double step = 1.5;
            for (double x = startX - 2.0; x <= endX + 2.0; x += step)
            {
                double x1 = Math.Max(startX, x);
                double y1 = Math.Max(yBottom, yBottom + (x1 - x));
                double x2 = Math.Min(endX, x + (yTop - yBottom));
                double y2 = Math.Min(yTop, yBottom + (x2 - x));

                if (x2 > x1 && y2 > y1)
                {
                    var hatch = plot.Add.ScatterLine(new double[] { x1, x2 }, new double[] { y1, y2 }, Color.FromHex("#EF4444").WithAlpha(0.6f));
                    hatch.LineWidth = 1.2f;
                }
            }

            // Nhãn cảnh báo vùng CRC bị can nhiễu
            AddPeakLabel(plot, "[EMI NOISE / BIT FLIP REGION]", (startX + endX) / 2.0, 1.45, Color.FromHex("#EF4444"), 9.5f, true);
        }

        /// <summary>
        /// Vẽ dải đỏ bán trong suốt đánh dấu vùng firmware đã bỏ khung (CHANNEL_OVERFLOW 0xFE).
        /// Dùng cho cả RS-422 (neo cuối trace) và RS-485 (neo theo mốc thời gian thật).
        /// <paramref name="yAxis"/> quyết định hệ toạ độ Y (mỗi kênh RS-422 nằm trên một trục riêng).
        /// </summary>
        private void DrawGapBand(Plot plot, double x1, double x2, IYAxis yAxis, double yBottom, double yTop, string? label)
        {
            if (plot == null || x2 <= x1) return;

            var poly = plot.Add.Polygon(new Coordinates[]
            {
                new(x1, yBottom),
                new(x2, yBottom),
                new(x2, yTop),
                new(x1, yTop)
            });
            poly.FillColor = Color.FromHex("#EF4444").WithAlpha(0.22f);
            poly.LineColor = Color.FromHex("#EF4444");
            poly.LineWidth = 1.5f;
            poly.LinePattern = LinePattern.Dashed;
            poly.Axes.YAxis = yAxis;

            // Vạch dọc đánh dấu đúng mốc bắt đầu mất khung
            var vline = plot.Add.ScatterLine(
                new double[] { x1, x1 },
                new double[] { yBottom, yTop },
                Color.FromHex("#EF4444"));
            vline.Axes.YAxis = yAxis;
            vline.LineWidth = 2.0f;
            vline.LinePattern = LinePattern.Dashed;

            if (!string.IsNullOrEmpty(label))
            {
                // Đặt nhãn bên trong dải (10% dưới mép trên) để không bị cắt bởi giới hạn trục
                double labelY = yTop - (yTop - yBottom) * 0.10;
                var txt = plot.Add.Text(label, (x1 + x2) / 2.0, labelY);
                txt.Axes.YAxis = yAxis;
                txt.LabelFontName = "Consolas";
                txt.LabelFontColor = Color.FromHex("#FCA5A5");
                txt.LabelFontSize = 8.5f;
                txt.LabelBold = true;
                txt.LabelAlignment = Alignment.MiddleCenter;
            }
        }

        /// <summary>
        /// RS-422 Differential Attenuation: Vẽ chú thích điện áp suy hao vi sai < 200mV
        /// </summary>
        private void RenderDifferentialAttenuation(Plot plot, double startX, double endX)
        {
            // Vùng ngưỡng tiêu chuẩn chuẩn RS-422 (> 200mV / > 0.2V)
            var thresholdLine = plot.Add.ScatterLine(new double[] { startX, endX }, new double[] { 0.2, 0.2 }, Color.FromHex("#F59E0B"));
            thresholdLine.LineWidth = 1.5f;
            thresholdLine.LinePattern = LinePattern.Dashed;

            AddPeakLabel(plot, "--- NGUONG VI SAI CHUAN RS-422 (V_diff = 200mV) ---", (startX + endX) / 2.0, 0.25, Color.FromHex("#F59E0B"), 8f, false);
            AddPeakLabel(plot, "[SUY GIAM DIEN AP VI SAI: V_diff < 200mV -> INVALID]", (startX + endX) / 2.0, -0.28, Color.FromHex("#EF4444"), 9f, true);
        }

        #endregion

        private string GetUartByteRole(int index, byte val, int totalBytes)
        {
            return index switch
            {
                0 => $"[SLAVE ID: 0x{val:X2}]",
                1 => $"[MÃ HÀM: 0x{val:X2}]",
                2 => $"[REG HI: 0x{val:X2}]",
                3 => $"[REG LO: 0x{val:X2}]",
                4 => $"[QTY HI: 0x{val:X2}]",
                5 => $"[QTY LO: 0x{val:X2}]",
                _ when index == totalBytes - 2 => $"[CRC LO: 0x{val:X2}]",
                _ when index == totalBytes - 1 => $"[CRC HI: 0x{val:X2}]",
                _ => $"[DATA: 0x{val:X2}]"
            };
        }
        #endregion

        #region 2. ETHERNET BLOCK DIAGRAM
        private void RenderEthernetBlockDiagram(Plot plot, NetworkFrameItem frame)
        {
            // Nhóm Ethernet: Biểu đồ khối ngang (Block Diagram) thể hiện phân lớp theo chuẩn OSI / TCP-IP
            int payloadLen = Math.Max(frame.Length, 12);
            double yBottom = 0.20;
            double yTop = 0.80;

            bool isEthernetFault = !frame.IsValid;

            // Khối 1: MAC Header (0 đến 14 bytes)
            AddBlock(plot, 0, 14, yBottom, yTop, Color.FromHex("#0284C7"), "MAC HEADER\n14 Bytes\nEtherType: 0x0800 (IPv4)");

            // Khối 2: IP Header (14 đến 34 bytes)
            AddBlock(plot, 14, 34, yBottom, yTop, Color.FromHex("#0D9488"), "IP HEADER\n20 Bytes\nProtocol: TCP (6)");

            // Khối 3: TCP Header (34 đến 54 bytes) - Nếu lỗi TCP Checksum: xác định viền đỏ nét đứt dày
            bool isTcpCorrupted = isEthernetFault && (frame.StatusText.Contains("TCP") || frame.ParsedSummary.Contains("TCP"));
            AddBlock(plot, 34, 54, yBottom, yTop, Color.FromHex("#EA580C"), "TCP HEADER\n20 Bytes\nPort: 502 (Modbus TCP)", isCorrupted: isTcpCorrupted);

            // Khối 4: Modbus TCP Header - MBAP (54 đến 61 bytes) - Nếu lỗi MBAP Header: viền đỏ nét đứt dày
            bool isMbapCorrupted = isEthernetFault && (frame.StatusText.Contains("MBAP") || frame.ParsedSummary.Contains("MBAP") || (!isTcpCorrupted));
            AddBlock(plot, 54, 61, yBottom, yTop, Color.FromHex("#8B5CF6"), "MBAP HEADER\n7 Bytes\nTrans/Proto/Unit ID", isCorrupted: isMbapCorrupted);

            // Khối 5: Modbus TCP Payload / PDU (61 đến 61 + payloadLen)
            AddBlock(plot, 61, 61 + payloadLen, yBottom, yTop, Color.FromHex("#10B981"), $"MODBUS PDU\n{payloadLen} Bytes\nFunction: 03 (Read)");

            if (isEthernetFault)
            {
                plot.Title("CẤU TRÚC GÓI TIN ETHERNET [PHÁT HIỆN LỖI CORRUPTED HEADER / CHECKSUM]", 12);
                plot.Axes.Title.Label.ForeColor = Color.FromHex("#EF4444");
            }
            else
            {
                plot.Title("CẤU TRÚC KHỐI PHÂN LỚP GÓI TIN ETHERNET / TCP-IP / MODBUS TCP (BLOCK DIAGRAM)", 12);
                plot.Axes.Title.Label.ForeColor = Color.FromHex("#38BDF8");
            }

            plot.Axes.Bottom.Label.Text = "Byte Offset (Dung lượng phân bố các trường theo chuẩn IEEE 802.3 / IETF)";
            plot.Axes.Left.Label.Text = "Các Tầng Giao Thức Mạng (OSI Layers 2 - 7)";
            plot.Axes.SetLimits(-3, 61 + payloadLen + 5, -0.25, 1.25);
        }

        private void AddBlock(Plot plot, double x1, double x2, double y1, double y2, Color color, string label, bool isCorrupted = false)
        {
            var coords = new Coordinates[]
            {
                new(x1, y1),
                new(x2, y1),
                new(x2, y2),
                new(x1, y2)
            };

            var poly = plot.Add.Polygon(coords);
            poly.FillColor = color.WithAlpha(isCorrupted ? 0.90f : 0.80f);
            poly.LineColor = isCorrupted ? Color.FromHex("#EF4444") : Color.FromHex("#FFFFFF");
            poly.LineWidth = isCorrupted ? 3.0f : 1.8f;
            poly.LinePattern = isCorrupted ? LinePattern.Dashed : LinePattern.Solid;

            double midX = (x1 + x2) / 2.0;
            double midY = (y1 + y2) / 2.0;
            var txt = plot.Add.Text(label, midX, midY);
            txt.LabelFontName = "Consolas";
            txt.LabelFontColor = Color.FromHex("#FFFFFF");
            txt.LabelFontSize = 10.5f;
            txt.LabelBold = true;
            txt.LabelAlignment = Alignment.MiddleCenter;

            // Thêm nhãn kích thước ở cạnh dưới của khối
            string sizeLabel = isCorrupted ? $"[{x1:0}-{x2:0}B: CORRUPTED!]" : $"[{x1:0} - {x2:0}B]";
            var subText = plot.Add.Text(sizeLabel, midX, y1 - 0.12);
            subText.LabelFontName = "Consolas";
            subText.LabelFontColor = isCorrupted ? Color.FromHex("#EF4444") : Color.FromHex("#94A3B8");
            subText.LabelFontSize = 8.5f;
            subText.LabelBold = isCorrupted;
            subText.LabelAlignment = Alignment.MiddleCenter;
        }
        #endregion

        private static string TruncateString(string value, int maxLen)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Length <= maxLen ? value : value.Substring(0, maxLen - 3) + "...";
        }

        private string GetModbusFunctionName(byte func)
        {
            return func switch
            {
                0x01 => "Read Coils",
                0x02 => "Read Discrete Inputs",
                0x03 => "Read Holding Regs",
                0x04 => "Read Input Regs",
                0x05 => "Write Single Coil",
                0x06 => "Write Single Reg",
                0x10 => "Write Multi Regs",
                _ => "User Function"
            };
        }

        #region 3. HELPER METHODS
        private void AddPeakLabel(Plot plot, string text, double x, double y, Color color, float size, bool bold = false)
        {
            var txt = plot.Add.Text(text, x, y);
            txt.LabelFontName = "Consolas";
            txt.LabelFontColor = color;
            txt.LabelFontSize = size;
            txt.LabelBold = bold;
            txt.LabelAlignment = Alignment.MiddleCenter;
        }

        private byte[] ParseHexToBytes(string hex, byte[] fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            try
            {
                string[] parts = hex.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                byte[] res = new byte[parts.Length];
                for (int i = 0; i < parts.Length; i++)
                    res[i] = Convert.ToByte(parts[i], 16);
                return res;
            }
            catch
            {
                return fallback;
            }
        }
        #region 3. RMT HARDWARE PULSE WAVEFORM (ESP32)
        /// <summary>
        /// Vẽ dạng sóng vuông (Step/Square Wave) trực tiếp từ List levels và List durations đo được từ ngoại vi RMT của ESP32.
        /// Tạo mảng double[] xs và double[] ys bằng cách cộng dồn thời gian (durations) cho trục X, và map (1 -> 3.3V, 0 -> 0V) cho trục Y.
        /// </summary>
        /// <summary>
        /// Vẽ dạng sóng vuông (Step/Square Wave) trực tiếp lên control ScottPlot:WpfPlot từ ngoại vi RMT của ESP32.
        /// </summary>
        public void RenderRmtWaveform(ScottPlot.WPF.WpfPlot plot, List<int> levels, List<int> durations, string? title = null)
        {
            if (plot == null) return;
            RenderRmtWaveform(plot.Plot, levels, durations, title);
        }

        public void RenderRmtWaveform(Plot plot, List<int> levels, List<int> durations, string? title = null)
        {
            if (plot == null) return;

            plot.Clear();
            plot.FigureBackground.Color = Color.FromHex("#1E1E1E");
            plot.DataBackground.Color = Color.FromHex("#18181B");
            plot.Axes.Color(Color.FromHex("#94A3B8"));
            plot.Grid.MajorLineColor = Color.FromHex("#27272A");

            if (levels == null || durations == null || durations.Count == 0)
            {
                RenderStandbyScreen(plot);
                return;
            }

            // 1. Tạo mảng double[] xs và double[] ys bằng cách cộng dồn thời gian (durations) cho trục X,
            // và map (1 -> 3.3V, 0 -> 0V) cho trục Y để tạo dạng sóng vuông (Step/Square Wave)
            double currentPointX = 0.0;
            var xList = new List<double>();
            var yList = new List<double>();

            int count = Math.Min(levels.Count, durations.Count);
            for (int i = 0; i < count; i++)
            {
                double y = (levels[i] == 1) ? 3.3 : 0.0;
                double pulseWidth = durations[i];

                xList.Add(currentPointX);
                yList.Add(y);
                currentPointX += pulseWidth;
                xList.Add(currentPointX);
                yList.Add(y);
            }

            double[] xs = xList.ToArray();
            double[] ys = yList.ToArray();

            // 2. Vẽ 2 đường mức chuẩn điện áp logic: Mức 1 (3.3V) và Mức 0 (0.0V)
            var grid1 = plot.Add.ScatterLine(new double[] { -10, currentPointX + 50 }, new double[] { 3.3, 3.3 }, Color.FromHex("#334155"));
            grid1.LineWidth = 1.0f;
            grid1.LinePattern = LinePattern.Dashed;

            var grid0 = plot.Add.ScatterLine(new double[] { -10, currentPointX + 50 }, new double[] { 0.0, 0.0 }, Color.FromHex("#334155"));
            grid0.LineWidth = 1.0f;
            grid0.LinePattern = LinePattern.Dashed;

            // 3. Đẩy mảng này vào ScottPlot với kiểu vẽ dạng sóng vuông (Step/Square Wave)
            var wave = plot.Add.ScatterLine(xs, ys, Color.FromHex("#06B6D4")); // Màu Cyan hiện đại
            wave.LineWidth = 2.0f;

            // 4. Nhãn và tiêu đề
            plot.Axes.Bottom.Label.Text = "Thời Gian T (µs - Microgiây)";
            plot.Axes.Left.Label.Text = "Điện Áp Logic (V)";
            plot.Title(title ?? "DẠNG SÓNG XUNG THẬT ĐO QUA RMT (ESP32) | 3.3V MARK / 0V SPACE", 12);
            plot.Axes.Title.Label.ForeColor = Color.FromHex("#38BDF8");

            // Đặt khung nhìn Y từ -0.5V đến 4.0V để hiển thị rộng rãi, rõ ràng mức 0V và 3.3V
            plot.Axes.SetLimits(-10, Math.Max(currentPointX + 20, 100), -0.5, 4.0);
        }
        #endregion

        #region 4. RS-422 FULL-DUPLEX DUAL CHANNEL MULTI-AXIS (ScottPlot)
        /// <summary>
        /// Khởi tạo cấu hình đa trục (Multi-Axis) cho RS-422 trên đồ thị ScottPlot:
        /// - Trục Y bên trái cho "Master (Tx)" dao động từ 0-1
        /// - Trục Y bên phải cho "Slave (Rx)" dao động từ 0-1
        /// Giới hạn hiển thị được phân chia (Upper band vs Lower band) để hai tín hiệu độc lập không bị đè lên nhau.
        /// </summary>
        public void SetupRs422MultiAxisPlot(Plot plot)
        {
            if (plot == null) return;

            plot.Clear();
            plot.FigureBackground.Color = Color.FromHex("#181818");
            plot.DataBackground.Color = Color.FromHex("#141416");
            plot.Axes.Color(Color.FromHex("#A0A0A0"));
            plot.Grid.MajorLineColor = Color.FromHex("#2B2B2E");

            // 1. Trục Y bên trái: Master (Tx) - chỉ hiện mốc logic 0 và 1 (bỏ số âm / >1 gây hiểu nhầm)
            plot.Axes.Left.Label.Text = "Master (Tx) [0 - 1]";
            plot.Axes.Left.Label.ForeColor = Color.FromHex("#2EA043");
            plot.Axes.Left.FrameLineStyle.Color = Color.FromHex("#2EA043");
            plot.Axes.SetLimitsY(-0.25, 2.35, plot.Axes.Left); // Chiếm nửa trên đồ thị
            var masterTicks = new ScottPlot.TickGenerators.NumericManual();
            masterTicks.AddMajor(0.0, "0");
            masterTicks.AddMajor(1.0, "1");
            plot.Axes.Left.TickGenerator = masterTicks;

            // 2. Trục Y bên phải: Slave (Rx) - chỉ hiện mốc logic 0 và 1 + đệm lề phải để không sát mép cửa sổ
            plot.Axes.Right.Label.Text = "Slave (Rx) [0 - 1]";
            plot.Axes.Right.Label.ForeColor = Color.FromHex("#D29922");
            plot.Axes.Right.FrameLineStyle.Color = Color.FromHex("#D29922");
            plot.Axes.Right.MinimumSize = 54;
            plot.Axes.SetLimitsY(-1.35, 1.25, plot.Axes.Right); // Chiếm nửa dưới đồ thị
            var slaveTicks = new ScottPlot.TickGenerators.NumericManual();
            slaveTicks.AddMajor(0.0, "0");
            slaveTicks.AddMajor(1.0, "1");
            plot.Axes.Right.TickGenerator = slaveTicks;

            // 3. Trục X thời gian (µs) & tiêu đề thoáng rõ
            plot.Axes.Bottom.Label.Text = "Thời gian T (µs - Microgiây)";
            plot.Axes.Bottom.Label.ForeColor = Color.FromHex("#A0A0A0");
            plot.Axes.Top.MinimumSize = 28;

            plot.Title("Giản đồ xung RS-422 toàn song công (Full-Duplex)", 13.0f);
            plot.Axes.Title.Label.ForeColor = Color.FromHex("#D0D7DE");

            // Đường chuẩn mức 1 Master (Xanh nhạt mờ)
            var refMasterHigh = plot.Add.ScatterLine(new double[] { -10, 1000 }, new double[] { 1.0, 1.0 }, Color.FromHex("#2EA043").WithAlpha(0.28f));
            refMasterHigh.Axes.YAxis = plot.Axes.Left;
            refMasterHigh.LinePattern = LinePattern.Dashed;
            refMasterHigh.LineWidth = 1.0f;

            // Đường chuẩn mức 1 Slave (Cam nhạt mờ)
            var refSlaveHigh = plot.Add.ScatterLine(new double[] { -10, 1000 }, new double[] { 1.0, 1.0 }, Color.FromHex("#D29922").WithAlpha(0.28f));
            refSlaveHigh.Axes.YAxis = plot.Axes.Right;
            refSlaveHigh.LinePattern = LinePattern.Dashed;
            refSlaveHigh.LineWidth = 1.0f;
        }

        /// <summary>
        /// Khi nhận được RawPulsePacket, tính toán mảng tọa độ X (cộng dồn thời gian từ Durations) và tọa độ Y (Levels).
        /// Nếu Channel == 0: dùng Plot.Add.ScatterStep() vẽ màu Xanh lá.
        /// Nếu Channel == 1: vẽ màu Cam.
        /// Gọi Plot.Refresh() để cập nhật UI mượt mà.
        /// </summary>
        public void RenderRs422PulsePacket(Plot plot, RawPulsePacket packet)
        {
            if (plot == null || packet == null || packet.Durations.Count == 0 || packet.Levels.Count == 0) return;

            int count = Math.Min(packet.Durations.Count, packet.Levels.Count);
            if (count == 0) return;

            // Tính toán mảng tọa độ X (cộng dồn thời gian từ Durations) và tọa độ Y (Levels)
            var xList = new List<double>(count + 1);
            var yList = new List<double>(count + 1);
            double currentX = 0;

            for (int i = 0; i < count; i++)
            {
                xList.Add(currentX);
                yList.Add(packet.Levels[i]);
                currentX += packet.Durations[i];
            }
            xList.Add(currentX);
            yList.Add(packet.Levels[count - 1]);

            double[] xs = xList.ToArray();
            double[] ys = yList.ToArray();

            // Nếu Channel == 0: dùng Plot.Add.ScatterStep() vẽ màu Xanh lá
            // Nếu Channel == 1: vẽ màu Cam
            if (packet.Channel == 0)
            {
                var scatter = plot.Add.ScatterStep(xs, ys, Color.FromHex("#22C55E")); // Xanh lá
                scatter.Axes.YAxis = plot.Axes.Left;
                scatter.LineWidth = 2.0f;
                scatter.LegendText = "Master (Tx)";
            }
            else
            {
                var scatter = plot.Add.ScatterStep(xs, ys, Color.FromHex("#F97316")); // Cam
                scatter.Axes.YAxis = plot.Axes.Right;
                scatter.LineWidth = 2.0f;
                scatter.LegendText = "Slave (Rx)";
            }

            plot.Axes.SetLimitsX(-10, Math.Max(currentX + 50, 100));
            plot.Refresh();
        }

        /// <summary>
        /// Hiển thị đồng thời cả 2 kênh Master (Tx - Kênh 0) và Slave (Rx - Kênh 1) trên cùng một đồ thị
        /// </summary>
        public void RenderRs422DualWaveforms(
            Plot plot,
            RawPulsePacket? masterPacket,
            RawPulsePacket? slavePacket,
            int droppedOnChannel0 = 0,
            int droppedOnChannel1 = 0)
        {
            if (plot == null) return;

            SetupRs422MultiAxisPlot(plot);

            double maxX = 100.0;
            double masterEnd = 0.0;
            double slaveEnd = 0.0;
            bool hasMaster = false;
            bool hasSlave = false;

            // Kênh 0: Master (Tx) - Xanh lá
            if (masterPacket != null && masterPacket.Durations.Count > 0 && masterPacket.Levels.Count > 0)
            {
                int count = Math.Min(masterPacket.Durations.Count, masterPacket.Levels.Count);
                var xList = new List<double>(count + 1);
                var yList = new List<double>(count + 1);
                double curX = 0;

                for (int i = 0; i < count; i++)
                {
                    xList.Add(curX);
                    yList.Add(masterPacket.Levels[i]);
                    curX += masterPacket.Durations[i];
                }
                xList.Add(curX);
                yList.Add(masterPacket.Levels[count - 1]);

                var scatter = plot.Add.ScatterStep(xList.ToArray(), yList.ToArray(), Color.FromHex("#22C55E"));
                scatter.Axes.YAxis = plot.Axes.Left;
                scatter.LineWidth = 2.0f;
                scatter.LegendText = "Master (Tx)";

                masterEnd = curX;
                hasMaster = true;
                if (curX > maxX) maxX = curX;
            }

            // Kênh 1: Slave (Rx) - Cam
            if (slavePacket != null && slavePacket.Durations.Count > 0 && slavePacket.Levels.Count > 0)
            {
                int count = Math.Min(slavePacket.Durations.Count, slavePacket.Levels.Count);
                var xList = new List<double>(count + 1);
                var yList = new List<double>(count + 1);
                double curX = 0;

                for (int i = 0; i < count; i++)
                {
                    xList.Add(curX);
                    yList.Add(slavePacket.Levels[i]);
                    curX += slavePacket.Durations[i];
                }
                xList.Add(curX);
                yList.Add(slavePacket.Levels[count - 1]);

                var scatter = plot.Add.ScatterStep(xList.ToArray(), yList.ToArray(), Color.FromHex("#F97316"));
                scatter.Axes.YAxis = plot.Axes.Right;
                scatter.LineWidth = 2.0f;
                scatter.LegendText = "Slave (Rx)";

                slaveEnd = curX;
                hasSlave = true;
                if (curX > maxX) maxX = curX;
            }

            // Dải đỏ cảnh báo firmware đã bỏ khung (0xFE).
            // RS-422 chỉ vẽ snapshot khung cuối nên không có mốc thời gian liên tục:
            // neo dải đỏ ngay sau trace của đúng kênh bị mất khung.
            if (droppedOnChannel0 > 0)
            {
                double anchor = hasMaster ? masterEnd : 0.0;
                double pad = Math.Max(20.0, anchor * 0.02);
                double width = Math.Max(60.0, anchor * 0.08);
                DrawGapBand(plot, anchor + pad, anchor + pad + width,
                    plot.Axes.Left, -0.2, 2.4, $"⚠ MẤT {droppedOnChannel0} GÓI (0xFE)");
                maxX = Math.Max(maxX, anchor + pad + width);
            }

            if (droppedOnChannel1 > 0)
            {
                double anchor = hasSlave ? slaveEnd : 0.0;
                double pad = Math.Max(20.0, anchor * 0.02);
                double width = Math.Max(60.0, anchor * 0.08);
                DrawGapBand(plot, anchor + pad, anchor + pad + width,
                    plot.Axes.Right, -1.4, 1.2, $"⚠ MẤT {droppedOnChannel1} GÓI (0xFE)");
                maxX = Math.Max(maxX, anchor + pad + width);
            }

            plot.Axes.SetLimitsX(-10, maxX + 50);
            plot.Refresh();
        }
        #endregion

        #region 5. RS-485 INTERACTIVE OSCILLOSCOPE (LIVE ROLLING & PEDAGOGICAL REVIEW MODE)

        /// <summary>
        /// Chế độ Review Mode: Vẽ biểu đồ xung vuông (Step Plot) của riêng khung tin RS-485 đó tràn vừa khít lên màn hình (ScaleX),
        /// hiển thị rõ ràng nhãn Start Bit, Data Bits (D0..D7), Parity, Stop Bit và ranh giới các byte để phục vụ chấm điểm thuật toán.
        /// </summary>
        public void RenderRs485ReviewMode(Plot plot, NetworkFrameItem frame)
        {
            if (plot == null) return;

            plot.Clear();
            plot.FigureBackground.Color = Color.FromHex("#1E1E1E");
            plot.DataBackground.Color = Color.FromHex("#18181B");
            plot.Axes.Color(Color.FromHex("#94A3B8"));
            plot.Grid.MajorLineColor = Color.FromHex("#27272A");

            if (frame == null)
            {
                RenderStandbyScreen(plot);
                return;
            }

            // 1. Thu thập hoặc tái tạo các xung RMT
            // CHÚ Ý: RmtDurations của khung RS-485 (kênh 2/3) nay ở đơn vị TICK (1 tick = 0.25 µs —
            // Rs422DemuxService giữ nguyên tick để tránh sai số làm tròn khi giải mã UART).
            // Quy đổi sang µs ngay tại đây để toàn bộ phần còn lại của RenderRs485ReviewMode
            // (heuristic nhận diện baud, vẽ sóng vuông, nhãn bit theo T_bit) nhất quán đơn vị.
            var durations = (frame.RmtDurations != null && frame.RmtDurations.Count > 0)
                ? frame.RmtDurations.Select(d => (int)Math.Round(d * 0.25)).ToList()
                : null;
            var levels = (frame.RmtLevels != null && frame.RmtLevels.Count > 0)
                ? new List<int>(frame.RmtLevels)
                : null;

            byte[] bytes = frame.RawBytes;
            if (bytes == null || bytes.Length == 0)
            {
                bytes = ParseHexToBytes(frame.RawHexString, new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x01, 0x84, 0x0A });
            }

            float tBitUs = 104.1667f;
            int baudRate = 9600;

            if (frame.UartConfigAutoDetected != null)
            {
                string[] parts = frame.UartConfigAutoDetected.Split(new[] { ' ', ',', '@' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var p in parts)
                {
                    if (p.EndsWith("bps", StringComparison.OrdinalIgnoreCase) && int.TryParse(p.Substring(0, p.Length - 3), out int b))
                    {
                        baudRate = b;
                        tBitUs = 1_000_000.0f / baudRate;
                        break;
                    }
                }
            }
            else if (frame.InspectorLines != null)
            {
                foreach (var line in frame.InspectorLines)
                {
                    if (line.Contains("T_bit = ") && line.Contains("µs"))
                    {
                        int sIdx = line.IndexOf("T_bit = ") + 8;
                        int eIdx = line.IndexOf(" µs", sIdx);
                        if (sIdx > 0 && eIdx > sIdx && float.TryParse(line.Substring(sIdx, eIdx - sIdx), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float tb))
                        {
                            tBitUs = tb;
                            baudRate = (int)Math.Round(1_000_000.0f / tBitUs);
                        }
                    }
                }
            }

            // Nếu có mảng durations thực tế, tự động hiệu chỉnh Baudrate và tBitUs theo xung thực tế
            if (durations != null && durations.Count > 0)
            {
                var validDurs = durations.Where(d => d >= 4).ToList();
                if (validDurs.Count > 0)
                {
                    int minDur = validDurs.Min();
                    if (minDur <= 12) { baudRate = 115200; tBitUs = 1_000_000.0f / 115200; }
                    else if (minDur <= 22) { baudRate = 57600; tBitUs = 1_000_000.0f / 57600; }
                    else if (minDur <= 32) { baudRate = 38400; tBitUs = 1_000_000.0f / 38400; }
                    else if (minDur <= 60) { baudRate = 19200; tBitUs = 1_000_000.0f / 19200; }
                    else if (minDur <= 130) { baudRate = 9600; tBitUs = 1_000_000.0f / 9600; }
                }
            }

            // Kiểm tra cấu hình Parity từ chuỗi nhận diện tự động (8E1, 8O1 hoặc 8N1)
            string uartConfig = frame.UartConfigAutoDetected ?? string.Empty;
            bool is8E1 = uartConfig.Contains("8E1", StringComparison.OrdinalIgnoreCase) || uartConfig.Contains("Even", StringComparison.OrdinalIgnoreCase);
            bool is8O1 = uartConfig.Contains("8O1", StringComparison.OrdinalIgnoreCase) || uartConfig.Contains("Odd", StringComparison.OrdinalIgnoreCase);
            bool hasParity = is8E1 || is8O1;

            // Nếu không có mảng xung thật, sinh mảng xung từ chuỗi byte
            if (durations == null || levels == null || durations.Count == 0)
            {
                durations = new List<int>();
                levels = new List<int>();

                int bitUs = (int)Math.Round(tBitUs);
                // Idle 1 bit trước khi truyền
                durations.Add(bitUs);
                levels.Add(1);

                foreach (byte b in bytes)
                {
                    // Start bit (0)
                    durations.Add(bitUs);
                    levels.Add(0);

                    // 8 data bits (LSB-first)
                    int ones = 0;
                    for (int bit = 0; bit < 8; bit++)
                    {
                        int bitVal = (b >> bit) & 1;
                        if (bitVal == 1) ones++;
                        durations.Add(bitUs);
                        levels.Add(bitVal);
                    }

                    // Parity bit (nếu có cấu hình 8E1/8O1)
                    if (hasParity)
                    {
                        int parityVal = is8E1 ? ((ones % 2 != 0) ? 1 : 0) : ((ones % 2 == 0) ? 1 : 0);
                        durations.Add(bitUs);
                        levels.Add(parityVal);
                    }

                    // Stop bit (1)
                    durations.Add(bitUs);
                    levels.Add(1);
                }

                // Idle kết thúc
                durations.Add(bitUs * 2);
                levels.Add(1);
            }

            // 2. Tái tạo dạng sóng vuông (Step/Square Wave)
            double curX = 0;
            var xList = new List<double>();
            var yList = new List<double>();
            int count = Math.Min(durations.Count, levels.Count);

            for (int i = 0; i < count; i++)
            {
                double y = levels[i] == 1 ? 3.3 : 0.0;
                double dur = durations[i];

                xList.Add(curX);
                yList.Add(y);
                curX += dur;
                xList.Add(curX);
                yList.Add(y);
            }

            double totalSpan = curX;

            // 3. Tự động tính toán ScaleX để vẽ biểu đồ tràn vừa khít lên màn hình
            double marginX = Math.Max(totalSpan * 0.015, 5.0);
            plot.Axes.SetLimitsX(-marginX, totalSpan + marginX);
            plot.Axes.SetLimitsY(-0.7, 4.3);

            // 4. Vẽ 2 đường mức chuẩn điện áp: Mức 1 (3.3V) và Mức 0 (0.0V)
            var lineHigh = plot.Add.ScatterLine(new double[] { -marginX, totalSpan + marginX }, new double[] { 3.3, 3.3 }, Color.FromHex("#334155"));
            lineHigh.LineWidth = 1.0f;
            lineHigh.LinePattern = LinePattern.Dashed;

            var lineLow = plot.Add.ScatterLine(new double[] { -marginX, totalSpan + marginX }, new double[] { 0.0, 0.0 }, Color.FromHex("#334155"));
            lineLow.LineWidth = 1.0f;
            lineLow.LinePattern = LinePattern.Dashed;

            // Nhãn điện áp bên trục trái
            AddPeakLabel(plot, "3.3V (MARK)", -marginX / 2.0, 3.45, Color.FromHex("#64748B"), 8.0f);
            AddPeakLabel(plot, "0.0V (SPACE)", -marginX / 2.0, 0.15, Color.FromHex("#64748B"), 8.0f);

            // 5. Vẽ sóng xung vuông chính
            var stepWave = plot.Add.ScatterLine(xList.ToArray(), yList.ToArray(), Color.FromHex("#06B6D4")); // Cyan neon
            stepWave.LineWidth = 2.2f;

            // 6. Gắn nhãn sư phạm: Start Bit, Data Bits (D0..D7), Parity, Stop Bit và phân tách Byte
            AnnotatePedagogicalBits(plot, bytes, totalSpan, tBitUs, frame, hasParity, is8E1, is8O1);

            // 7. Tiêu đề và nhãn trục
            string parityLabel = hasParity ? (is8E1 ? "Even (8E1)" : "Odd (8O1)") : "None (8N1)";
            string frameInfo = $"[REVIEW MODE] KHUNG #{frame.SequenceNumber} | {frame.FrameType} | {frame.Direction} | Cấu hình: {baudRate} bps, Parity: {parityLabel}";
            plot.Title(frameInfo, 11.5f);
            plot.Axes.Title.Label.ForeColor = Color.FromHex("#38BDF8");
            plot.Axes.Bottom.Label.Text = $"Thời Gian T (µs - Microgiây) | T_bit = {tBitUs:F1} µs | ScaleX: 0 đến {totalSpan:N0} µs (Tràn vừa khít màn hình)";
            plot.Axes.Bottom.Label.ForeColor = Color.FromHex("#94A3B8");
            plot.Axes.Left.Label.Text = "Điện Áp Logic RS-485 (V)";
            plot.Axes.Left.Label.ForeColor = Color.FromHex("#94A3B8");
        }

        /// <summary>
        /// Đính nhãn sư phạm chi tiết: Start Bit, Data Bits (D0..D7), Parity, Stop Bit, Sampling Point và phân tách các byte
        /// </summary>
        private void AnnotatePedagogicalBits(Plot plot, byte[] bytes, double totalSpan, float tBitUs, NetworkFrameItem frame, bool hasParity, bool is8E1, bool is8O1)
        {
            if (bytes == null || bytes.Length == 0 || tBitUs <= 0) return;

            // Giới hạn số lượng byte hiển thị chi tiết nhãn để không bị rối mắt (tối đa 12 bytes đầu tiên)
            int displayByteCount = Math.Min(bytes.Length, 12);
            double bitsPerByte = hasParity ? 11.0 : 10.0;
            double byteDuration = bitsPerByte * tBitUs;

            // Ước lượng vị trí bắt đầu byte đầu tiên (bỏ qua khoảng Idle ban đầu nếu có)
            double initialIdle = Math.Max(tBitUs, totalSpan > (displayByteCount * byteDuration) ? (totalSpan - displayByteCount * byteDuration) / 2.0 : 0.0);
            if (initialIdle > 200.0) initialIdle = tBitUs;

            for (int bIdx = 0; bIdx < displayByteCount; bIdx++)
            {
                byte b = bytes[bIdx];
                double bStart = initialIdle + (bIdx * byteDuration);
                double bEnd = bStart + byteDuration;

                if (bEnd > totalSpan + 50) break;

                // 1. Start Bit: 0 (Màu hổ phách / Vàng cam)
                double stCenter = bStart + (0.5 * tBitUs);
                AddPeakLabel(plot, "ST:0", stCenter, -0.22, Color.FromHex("#F59E0B"), 8.0f, true);

                // Đường dóng nhẹ đầu Start bit
                var vlSt = plot.Add.VerticalLine(bStart);
                vlSt.Color = Color.FromHex("#F59E0B").WithAlpha(0.35f);
                vlSt.LineWidth = 1.0f;
                vlSt.LinePattern = LinePattern.Dotted;

                // 2. 8 Data Bits (LSB-First: bit 0 đến bit 7)
                int onesCount = 0;
                for (int bit = 0; bit < 8; bit++)
                {
                    int bitVal = (b >> bit) & 1;
                    if (bitVal == 1) onesCount++;

                    double bitCenter = bStart + ((1.5 + bit) * tBitUs);
                    double yLabel = (bitVal == 1) ? 2.70 : 0.40;
                    Color bitColor = (bitVal == 1) ? Color.FromHex("#38BDF8") : Color.FromHex("#94A3B8");

                    AddPeakLabel(plot, $"D{bit}:{bitVal}", bitCenter, yLabel, bitColor, 7.5f);

                    // Điểm lấy mẫu Phase-Locked (Sampling Point) ở tâm bit
                    double sampleY = (bitVal == 1) ? 3.3 : 0.0;
                    var marker = plot.Add.Marker(bitCenter, sampleY);
                    marker.Size = 4.0f;
                    marker.Color = Color.FromHex("#F43F5E"); // Chấm đỏ hồng tại tâm mẫu
                }

                // 3. Parity Bit & Stop Bit
                if (hasParity)
                {
                    // Parity Bit (8E1 hoặc 8O1)
                    int parBitVal = is8E1 ? ((onesCount % 2 != 0) ? 1 : 0) : ((onesCount % 2 == 0) ? 1 : 0);
                    double parCenter = bStart + (9.5 * tBitUs);
                    double parY = (parBitVal == 1) ? 2.70 : 0.40;
                    string parLabel = is8E1 ? $"P(E):{parBitVal}" : $"P(O):{parBitVal}";

                    AddPeakLabel(plot, parLabel, parCenter, parY, Color.FromHex("#C084FC"), 7.5f, true);

                    // Điểm lấy mẫu cho Parity bit
                    double parSampleY = (parBitVal == 1) ? 3.3 : 0.0;
                    var parMarker = plot.Add.Marker(parCenter, parSampleY);
                    parMarker.Size = 4.0f;
                    parMarker.Color = Color.FromHex("#A855F7");

                    // Stop Bit: 1 tại vị trí bit 11 (offset 10.5)
                    double spCenter = bStart + (10.5 * tBitUs);
                    AddPeakLabel(plot, "SP:1", spCenter, 3.65, Color.FromHex("#38BDF8"), 8.0f, true);
                }
                else
                {
                    // Stop Bit: 1 tại vị trí bit 10 (offset 9.5) cho 8N1
                    double spCenter = bStart + (9.5 * tBitUs);
                    AddPeakLabel(plot, "SP:1", spCenter, 3.65, Color.FromHex("#38BDF8"), 8.0f, true);
                }

                // 4. Vạch phân tách Byte (Dashed Line)
                var vlByte = plot.Add.VerticalLine(bEnd);
                vlByte.Color = Color.FromHex("#64748B");
                vlByte.LineWidth = 1.2f;
                vlByte.LinePattern = LinePattern.Dashed;

                // 5. Banner vai trò Byte trên đỉnh đồ thị (y = 4.05)
                string roleText = GetUartByteRole(bIdx, b, bytes.Length);
                double byteMid = bStart + (byteDuration / 2.0);
                AddPeakLabel(plot, roleText, byteMid, 4.05, Color.FromHex("#34D399"), 9.0f, true);
            }
        }

        /// <summary>
        /// Chế độ Live Mode: Vẽ dòng chảy các xung RMT dạng cuộn tự động (Rolling Window Oscilloscope) theo thời gian thực.
        /// </summary>
        public void RenderRs485LiveRolling(
            Plot plot,
            List<double> rollingXs,
            List<double> rollingYs,
            double currentT,
            double windowSizeUs,
            int baudRate,
            IReadOnlyList<double>? gapTimesUs = null)
        {
            if (plot == null) return;

            plot.Clear();
            plot.FigureBackground.Color = Color.FromHex("#181818");
            plot.DataBackground.Color = Color.FromHex("#141416");
            plot.Axes.Color(Color.FromHex("#A0A0A0"));
            plot.Grid.MajorLineColor = Color.FromHex("#2B2B2E");

            double minX = Math.Max(0, currentT - windowSizeUs);
            double maxX = minX + windowSizeUs;

            // 1. Đường chuẩn 3.3V và 0.0V
            var refHigh = plot.Add.ScatterLine(new double[] { minX - 100, maxX + 100 }, new double[] { 3.3, 3.3 }, Color.FromHex("#383838"));
            refHigh.LineWidth = 1.0f;
            refHigh.LinePattern = LinePattern.Dashed;

            var refLow = plot.Add.ScatterLine(new double[] { minX - 100, maxX + 100 }, new double[] { 0.0, 0.0 }, Color.FromHex("#383838"));
            refLow.LineWidth = 1.0f;
            refLow.LinePattern = LinePattern.Dashed;

            // 2. Dòng sóng cuộn thực tế
            if (rollingXs != null && rollingYs != null && rollingXs.Count > 1)
            {
                var wave = plot.Add.ScatterLine(rollingXs.ToArray(), rollingYs.ToArray(), Color.FromHex("#3794FF"));
                wave.LineWidth = 2.0f;
            }

            // 3. Dải đỏ cảnh báo firmware bỏ khung (CHANNEL_OVERFLOW 0xFE).
            //    Neo theo đúng mốc thời gian nên tự cuộn ra khỏi cửa sổ như một sự kiện thật trên bus.
            if (gapTimesUs != null && gapTimesUs.Count > 0)
            {
                double gapWidth = Math.Max(1.0, windowSizeUs * 0.10);
                for (int i = 0; i < gapTimesUs.Count; i++)
                {
                    double gapStart = gapTimesUs[i];
                    double gapEnd = gapStart + gapWidth;
                    if (gapEnd < minX || gapStart > maxX) continue; // đã cuộn ra khỏi khung nhìn

                    bool isNewest = i == gapTimesUs.Count - 1;
                    DrawGapBand(plot, gapStart, gapEnd, plot.Axes.Left, -0.2, 3.6,
                        isNewest ? "⚠ MẤT GÓI 0xFE" : null);
                }
            }

            // 4. Khung nhìn cuộn tự động + mốc trục Y thoáng (0 / 1.65 / 3.3 V) + chừa lề phải tránh cắt 30,000
            plot.Axes.SetLimitsX(minX, maxX);
            plot.Axes.SetLimitsY(-0.4, 3.8);

            var voltageTicks = new ScottPlot.TickGenerators.NumericManual();
            voltageTicks.AddMajor(0.0, "0 V");
            voltageTicks.AddMajor(1.65, "1.65 V");
            voltageTicks.AddMajor(3.3, "3.3 V");
            plot.Axes.Left.TickGenerator = voltageTicks;

            plot.Axes.Right.MinimumSize = 36;
            plot.Axes.Top.MinimumSize = 28;

            plot.Title($"Giám sát RMT RS-485  |  Cửa sổ cuộn: {windowSizeUs:N0} µs  |  Baudrate: {baudRate} bps", 13.0f);
            plot.Axes.Title.Label.ForeColor = Color.FromHex("#D0D7DE");
            plot.Axes.Bottom.Label.Text = "Thời gian T (µs — cuộn thời gian thực) · Nhấp một dòng ở bảng trên để vào chế độ Xem lại";
            plot.Axes.Bottom.Label.ForeColor = Color.FromHex("#A0A0A0");
            plot.Axes.Left.Label.Text = "Điện áp logic (V)";
            plot.Axes.Left.Label.ForeColor = Color.FromHex("#A0A0A0");
        }

        #endregion
        #endregion
    }
}

