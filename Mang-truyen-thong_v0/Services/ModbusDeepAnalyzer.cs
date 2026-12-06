using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using MangTruyenThong.Models;
using MangTruyenThong.Utils;

namespace MangTruyenThong.Services
{
    /// <summary>Giao thức được bộ giải mã sâu nhận diện tự động từ mảng byte thô.</summary>
    public enum DeepProtocolKind
    {
        /// <summary>Không nhận diện được / dữ liệu quá ngắn.</summary>
        Unknown = 0,
        /// <summary>Modbus RTU (RS-485 bán song công: Delta VFD-EL).</summary>
        ModbusRtu = 1,
        /// <summary>MELSOFT / GOT Connection hoặc MC 4C Format 5 nhị phân (RS-422 toàn song công: HMI ↔ PLC).</summary>
        MelsecBinary = 2
    }

    /// <summary>
    /// Kết quả phân tích sâu một khung tin (Tầng 1 + Tầng 2).
    /// Dùng chung cho RS-485 (Modbus RTU) và RS-422 (MELSOFT / GOT Serial hoặc Modbus RTU).
    /// </summary>
    public sealed class ModbusFrameAnalysis
    {
        /// <summary>Mảng byte gốc đã giải mã từ phần cứng.</summary>
        public byte[] RawBytes { get; init; } = Array.Empty<byte>();

        /// <summary>Loại giao thức nhận diện tự động.</summary>
        public DeepProtocolKind ProtocolKind { get; init; } = DeepProtocolKind.Unknown;

        /// <summary>Giao thức vật lý đang chạy (để giao diện hiển thị RS-485 / RS-422).</summary>
        public NetworkProtocolType LinkProtocol { get; init; } = NetworkProtocolType.RS485;

        /// <summary>Chiều truyền "Tx" (Master → Slave) hoặc "Rx" (Slave → Master).</summary>
        public string Direction { get; init; } = "Rx";

        /// <summary>Khung tin có hợp lệ về mặt kiểm tra lỗi (CRC-16 Modbus hoặc Sum MELSEC) không.</summary>
        public bool IsValid { get; init; }

        // ---------------- Trạng thái Modbus RTU ----------------
        public byte SlaveId { get; init; }
        public byte FunctionCode { get; init; }
        public ushort StartAddress { get; init; }
        public ushort Quantity { get; init; }
        public byte ByteCount { get; init; }
        public bool IsRequest { get; init; }
        public bool IsException { get; init; }
        public byte ExceptionCode { get; init; }

        /// <summary>CRC-16 nhận được trên bus (little-endian: Low byte trước).</summary>
        public ushort CrcReceived { get; init; }

        /// <summary>CRC-16 tính lại từ dữ liệu nhận.</summary>
        public ushort CrcCalculated { get; init; }

        /// <summary>CRC khớp theo thứ tự chuẩn Modbus (Low → High).</summary>
        public bool CrcStandardOrder { get; init; }

        /// <summary>CRC khớp theo thứ tự đảo byte (High → Low).</summary>
        public bool CrcSwappedOrder { get; init; }

        /// <summary>Byte CRC đầu tiên lệch (nếu xác định được), phục vụ định vị lỗi nhanh.</summary>
        public int? CrcMismatchByteIndex { get; init; }

        // ---------------- Kết quả giải mã ----------------
        public string FrameTypeLabel { get; init; } = string.Empty;
        public string SourceDestination { get; init; } = string.Empty;
        public string FrameSummary { get; init; } = string.Empty;
        public ModbusDeviceProfile? Device { get; init; }

        /// <summary>Tầng 1: bảng trường đã phân rã (Slave ID, Function, Address, Quantity, Register, CRC).</summary>
        public IReadOnlyList<ModbusParsedField> Fields { get; init; } = Array.Empty<ModbusParsedField>();

        /// <summary>Tầng 3: dải byte tô màu theo loại phục vụ panel PHÂN RÃ GÓI TIN.</summary>
        public IReadOnlyList<ParsedByteItem> ByteBlocks { get; init; } = Array.Empty<ParsedByteItem>();

        /// <summary>Tầng 2: mô tả CRC nhận vs tính toán.</summary>
        public string CrcDiagnostic { get; init; } = string.Empty;

        /// <summary>Tầng 2: chẩn đoán nguyên nhân lỗi (CRC sai, Exception, Byte Count lệch...).</summary>
        public string ErrorDiagnostic { get; init; } = string.Empty;

        /// <summary>Chuỗi tổng hợp hiển thị trên Packet Inspector.</summary>
        public string InspectorText { get; init; } = string.Empty;
    }

    /// <summary>
    /// Bộ giải mã sâu nội dung gói tin — ĐIỂM CHUNG cho RS-485 và RS-422.
    ///
    /// Tầng 1 (Deep Packet Parser): tách mỗi khung tin thành các trường có nhãn
    ///   Slave ID / Function Code / Starting Address / Quantity / Byte Count /
    ///   Register Data / Exception Code / CRC-16, kèm quy đổi giá trị thô sang
    ///   đơn vị kỹ thuật theo hồ sơ thiết bị (Delta VFD-EL).
    ///
    /// Tầng 2 (Smart Error Decoding): đối chiếu CRC nhận/tính toán (kể cả thứ tự đảo byte),
    ///   và giải mã Exception Response (FC | 0x80) thành nguyên nhân cụ thể.
    ///
    /// Tầng 3: sinh ByteBlocks để UI tô màu tức thời khi người dùng chọn dòng.
    ///
    /// Giao thức nhận diện tự động: MELSEC (10 02 ... 10 03) hoặc Modbus RTU.
    /// </summary>
    public sealed class ModbusDeepAnalyzer
    {
        /// <summary>
        /// Instance dùng chung toàn ứng dụng — CẦN THIẾT để bộ nhớ ghép lệnh đọc/phản hồi
        /// hoạt động xuyên suốt (Response Modbus không chứa địa chỉ thanh ghi,
        /// nên phải ghép từ lệnh hỏi của chính Slave đó vừa nhận).
        /// </summary>
        public static ModbusDeepAnalyzer Shared { get; } = new();

        /// <summary>Độ dài tối thiểu của khung Modbus RTU hợp lệ: Slave + Func + CRC(2).</summary>
        private const int MinModbusFrameLength = 4;

        /// <summary>
        /// Kho nhớ các lệnh đọc gần nhất, dùng để "ghép" địa chỉ thanh ghi của lệnh hỏi
        /// vào phản hồi (Response chuẩn Modbus KHÔNG chứa địa chỉ).
        /// Key = SlaveId, giá trị = thông tin lệnh đọc đang chờ phản hồi.
        /// </summary>
        private readonly Dictionary<byte, PendingReadRequest> _pendingReads = new();
        private readonly object _cacheLock = new();

        /// <summary>Số byte lệnh đọc sẽ được giữ trong bộ nhớ (đủ cho phản hồi dài nhất 250 byte).</summary>
        private const int MaxPendingReadAgeMs = 3000;

        private sealed class PendingReadRequest
        {
            public ushort StartAddress { get; init; }
            public ushort Quantity { get; init; }
            public DateTime Timestamp { get; init; } = DateTime.Now;
        }

        // =====================================================================
        // ĐIỂM VÀO CHÍNH
        // =====================================================================

        /// <summary>
        /// Giải mã sâu một khung tin. Hàm này là điểm vào DUY NHẤT cho cả RS-485 và RS-422.
        /// </summary>
        /// <param name="raw">Mảng byte thô đã giải mã từ phần cứng (RMT / UART).</param>
        /// <param name="direction">"Tx" nếu Master phát, "Rx" nếu Slave phản hồi.</param>
        /// <param name="link">Giao thức vật lý đang hoạt động (để hiển thị trên UI).</param>
        public ModbusFrameAnalysis Analyze(byte[]? raw, string direction = "Rx", NetworkProtocolType link = NetworkProtocolType.RS485)
        {
            byte[] data = raw ?? Array.Empty<byte>();
            string dir = direction ?? "Rx";

            if (data.Length == 0)
            {
                return BuildUnknown(data, dir, link, "Khung tin rỗng — không có byte nào để phân tích.");
            }

            // Ưu tiên 1: MELSEC FX nhị phân (đặc trưng: STX 10 02 ở đầu)
            if (LooksLikeMelsec(data))
            {
                return AnalyzeMelsec(data, dir, link);
            }

            // Ưu tiên 2: Modbus RTU
            if (data.Length >= 2 && IsPlausibleModbus(data))
            {
                return AnalyzeModbusRtu(data, dir, link);
            }

            // Ưu tiên 3: Không nhận diện được — vẫn trả về cấu trúc để người dùng debug
            return BuildUnknown(data, dir, link,
                $"Không nhận diện được giao thức (CRC-16 Modbus không khớp và không có đặc trưng MELSEC 10 02). " +
                $"Có thể do nhiễu bus, sai baudrate hoặc cắt đứt khung.");
        }

        /// <summary>Xóa bộ nhớ lệnh đọc tạm (gọi khi người dùng bấm Xóa bảng tin).</summary>
        public void ResetRequestCache()
        {
            lock (_cacheLock)
            {
                _pendingReads.Clear();
            }
        }

        /// <summary>
        /// Phân tích sâu rồi đổ kết quả vào một <see cref="NetworkFrameItem"/>.
        /// Đây là hàm TIỆN ÍCH dùng chung để cả RS-485 và RS-422 đổ dữ liệu hiển thị
        /// theo đúng một chuẩn (ParsedBytes, DecodedFields, CrcDiagnostic, ErrorDiagnostic...).
        /// </summary>
        public ModbusFrameAnalysis ApplyTo(NetworkFrameItem item, string direction, NetworkProtocolType link)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));

            var analysis = Analyze(item.RawBytes, direction, link);

            item.IsValid = analysis.IsValid;
            item.SourceDestination = analysis.SourceDestination;
            item.ParsedSummary = analysis.FrameSummary;
            item.FrameType = analysis.ProtocolKind switch
            {
                DeepProtocolKind.ModbusRtu => $"Modbus RTU 0x{analysis.FunctionCode:X2}",
                DeepProtocolKind.MelsecBinary => string.IsNullOrEmpty(analysis.FrameTypeLabel)
                    ? "MELSOFT / GOT"
                    : analysis.FrameTypeLabel,
                _ => "Không xác định"
            };
            item.StatusText = BuildStatusText(analysis);
            item.CrcDiagnostic = analysis.CrcDiagnostic;
            item.ErrorDiagnostic = analysis.ErrorDiagnostic;
            item.DecodedFields = new ObservableCollection<ModbusParsedField>(analysis.Fields);

            // Giữ nguyên ParsedBytes đã có (nếu nguồn khác đã bóc tách giàu thông tin hơn)
            if (item.ParsedBytes.Count == 0 && analysis.ByteBlocks.Count > 0)
            {
                item.ParsedBytes = new ObservableCollection<ParsedByteItem>(analysis.ByteBlocks);
            }

            item.InspectorLines.Clear();
            foreach (var line in analysis.InspectorText.Split('\n'))
            {
                var t = line.TrimEnd('\r');
                if (!string.IsNullOrWhiteSpace(t)) item.InspectorLines.Add(t);
            }

            return analysis;
        }

        private static string BuildStatusText(ModbusFrameAnalysis a)
        {
            if (a.ProtocolKind == DeepProtocolKind.Unknown) return "KHÔNG ĐỌC ĐƯỢC";
            if (a.ProtocolKind == DeepProtocolKind.MelsecBinary)
            {
                if (a.IsValid) return "OK";
                int stx = FindMelsecStx(a.RawBytes);
                int etx = stx >= 0 ? FindMelsecEtx(a.RawBytes, stx) : -1;
                return etx < 0 ? "THIẾU ETX (CẮT KHUNG)" : "LỖI SUM";
            }

            if (a.IsException) return "LỖI THIẾT BỊ (EXCEPTION)";
            return a.IsValid ? "OK (CRC hợp lệ)" : "LỖI CRC";
        }

        // =====================================================================
        // NHẬN DIỆN
        // =====================================================================

        private static bool LooksLikeMelsec(byte[] data)
        {
            // Khung MELSOFT / GOT Serial và MC 4C Format 5 bắt đầu bằng DLE+STX (0x10 0x02)
            if (data.Length >= 2 && data[0] == 0x10 && data[1] == 0x02) return true;

            // Đơn vị điều khiển 1 byte: ACK (0x06) / NAK (0x15)
            if (data.Length == 1 && (data[0] == 0x06 || data[0] == 0x15)) return true;

            return false;
        }

        private static bool IsPlausibleModbus(byte[] data)
        {
            if (data.Length < MinModbusFrameLength) return false;

            // Slave ID hợp lệ: 0 (Broadcast) hoặc 1..247
            if (data[0] > 247) return false;

            byte fc = data[1];

            // Exception Response: FC gốc | 0x80 — mã gốc phải là hàm chuẩn Modbus (0x01..0x2B),
            // nếu không thì coi như dữ liệu rác chứ không phải gói tin Modbus.
            if ((fc & 0x80) != 0)
            {
                byte baseFc = (byte)(fc & 0x7F);
                return IsStandardFunction(baseFc);
            }

            return IsStandardFunction(fc);
        }

        private static bool IsStandardFunction(byte fc)
        {
            return fc is 0x01 or 0x02 or 0x03 or 0x04 or 0x05 or 0x06 or 0x07 or 0x08
                     or 0x0B or 0x0C or 0x0F or 0x10 or 0x11 or 0x14 or 0x15 or 0x16 or 0x17 or 0x2B;
        }

        // =====================================================================
        // TẦNG 1 + 2: MODBUS RTU
        // =====================================================================

        private ModbusFrameAnalysis AnalyzeModbusRtu(byte[] data, string direction, NetworkProtocolType link)
        {
            byte slaveId = data[0];
            byte fc = data[1];
            int len = data.Length;
            int crcLowIdx = len - 2;
            int crcHighIdx = len - 1;

            byte crcLowByte = data[crcLowIdx];
            byte crcHighByte = data[crcHighIdx];

            ushort crcReceived = (ushort)(crcLowByte | (crcHighByte << 8));
            ushort crcCalculated = Crc16Utility.CalculateCRC16(data, 0, len - 2);

            byte calcLow = (byte)(crcCalculated & 0xFF);
            byte calcHigh = (byte)((crcCalculated >> 8) & 0xFF);

            bool crcStandard = (crcLowByte == calcLow && crcHighByte == calcHigh);
            bool crcSwapped = (crcLowByte == calcHigh && crcHighByte == calcLow);
            bool crcOk = crcStandard || crcSwapped;

            // Khung hợp lệ: đủ dài + CRC khớp.
            // Lưu ý: Exception Response KHÔNG phải khung "hợp lệ" — CRC đúng nhưng thiết bị
            // đang báo lỗi, nên phải đánh dấu IsValid = false để UI tô đỏ.
            bool isValid = crcOk && len >= MinModbusFrameLength;

            var device = ModbusDeviceRegistry.Resolve(slaveId);
            var fields = new List<ModbusParsedField>();
            var blocks = new List<ParsedByteItem>();

            ushort startAddress = 0;
            ushort quantity = 0;
            byte byteCount = 0;
            bool isRequest;
            bool isException = (fc & 0x80) != 0;
            byte exceptionCode = 0;

            // ---------------------------------------------------------------
            // Phân loại Request / Response
            // ---------------------------------------------------------------
            if (isException)
            {
                isRequest = false;
                exceptionCode = len >= 3 ? data[2] : (byte)0;
            }
            else if (fc is 0x01 or 0x02 or 0x03 or 0x04)
            {
                // Request luôn dài 8 byte: [Slave][FC][Addr(2)][Qty(2)][CRC(2)]
                // Response có Byte Count ở byte 2 nên độ dài = 5 + ByteCount
                if (len == 8)
                {
                    isRequest = true;
                    startAddress = ReadU16(data, 2);
                    quantity = ReadU16(data, 4);
                    if (crcOk)
                    {
                        StorePendingRead(slaveId, fc, startAddress, quantity);
                    }
                }
                else
                {
                    isRequest = false;
                    byteCount = len >= 3 ? data[2] : (byte)0;

                    // Ghép địa chỉ từ lệnh hỏi gần nhất (Response không mang địa chỉ)
                    var pending = TakePendingRead(slaveId, fc);
                    if (pending.HasValue)
                    {
                        startAddress = pending.Value.StartAddress;
                        quantity = pending.Value.Quantity;
                    }
                }
            }
            else if (fc is 0x05 or 0x06)
            {
                // Request và Echo có cùng cấu trúc 8 byte — phân biệt bằng chiều truyền
                isRequest = !string.Equals(direction, "Rx", StringComparison.OrdinalIgnoreCase);
                startAddress = ReadU16(data, 2);
                quantity = 1;
            }
            else if (fc is 0x0F or 0x10)
            {
                startAddress = ReadU16(data, 2);
                quantity = ReadU16(data, 4);
                byteCount = len >= 7 ? data[6] : (byte)0;
                isRequest = len > 8;
            }
            else
            {
                isRequest = len == 8;
            }

            // ---------------------------------------------------------------
            // Sinh danh sách trường (Tầng 1)
            // ---------------------------------------------------------------
            var slaveMeaning = DescribeSlave(slaveId, device);
            fields.Add(NewField("Địa chỉ trạm (Slave ID)", 0, 1, data, slaveId, slaveMeaning, "Slave ID",
                ParsedByteItem.SlaveIdBrush));

            if (isException)
            {
                string fcBase = $"0x{fc & 0x7F:X2}";
                string excDesc = ModbusDictionary.GetExceptionDescription(exceptionCode);
                fields.Add(NewField($"Mã hàm lỗi (0x{fc:X2})", 1, 1, data, fc,
                    $"Phản hồi ngoại lệ cho mã hàm gốc {fcBase} — {ModbusDictionary.GetFunctionDescription((byte)(fc & 0x7F))}",
                    "Function Code", ParsedByteItem.ExceptionBrush, isError: true));

                fields.Add(NewField("Mã lỗi (Exception Code)", 2, 1, data, exceptionCode,
                    $"{excDesc}", "Exception Code", ParsedByteItem.ExceptionBrush, isError: true));

                AddCrcFields(fields, data, crcLowIdx, crcHighIdx, crcOk, crcStandard);
            }
            else
            {
                string fcMeaning = ModbusDictionary.GetFunctionDescription(fc);
                fields.Add(NewField($"Mã hàm (Function Code 0x{fc:X2})", 1, 1, data, fc, fcMeaning,
                    "Function Code", ParsedByteItem.FunctionBrush));

                // Byte dữ liệu trung gian
                if (len > MinModbusFrameLength)
                {
                    BuildDataFields(fields, data, fc, isRequest, startAddress, quantity, byteCount, device);
                }

                AddCrcFields(fields, data, crcLowIdx, crcHighIdx, crcOk, crcStandard);
            }

            // ---------------------------------------------------------------
            // Sinh dải byte tô màu (Tầng 3)
            // ---------------------------------------------------------------
            BuildByteBlocks(blocks, data, fc, isRequest, isException, crcOk, slaveId, device, exceptionCode, startAddress);

            // ---------------------------------------------------------------
            // Tóm tắt ý nghĩa
            // ---------------------------------------------------------------
            string sourceDest = BuildSourceDestination(direction, slaveId);
            string summary = BuildSummary(data, fc, isRequest, isException, exceptionCode,
                startAddress, quantity, byteCount, direction, device);

            // ---------------------------------------------------------------
            // Tầng 2: chẩn đoán
            // ---------------------------------------------------------------
            string crcDiag = BuildCrcDiagnostic(data, crcLowIdx, crcHighIdx,
                crcReceived, crcCalculated, crcOk, crcStandard, crcSwapped);

            var errorNotes = new List<string>();

            if (isException)
            {
                errorNotes.Add($"THIẾT BỊ TỪ CHỐI LỆNH — Trạm #{slaveId} trả về Exception Response " +
                               $"(Function 0x{fc:X2} = 0x{fc & 0x7F:X2} | 0x80). " +
                               $"Mã lỗi 0x{exceptionCode:X2}: {ModbusDictionary.GetExceptionDescription(exceptionCode)}");

                errorNotes.Add(BuildExceptionHint(exceptionCode, slaveId, startAddress, fc));
            }

            if (!crcOk)
            {
                var (idx, lowMismatch) = FindCrcMismatch(crcLowIdx, crcHighIdx, crcLowByte, crcHighByte, calcLow, calcHigh);
                string where = idx.HasValue
                    ? $"Lệch tại byte CRC {(idx.Value == crcLowIdx ? "thấp (LSB)" : "cao (MSB)")} — vị trí Byte {idx.Value}: " +
                      $"thiết bị gửi 0x{(idx.Value == crcLowIdx ? crcLowByte : crcHighByte):X2}, phần mềm tính được 0x{(idx.Value == crcLowIdx ? calcLow : calcHigh):X2}."
                    : "Cả 2 byte CRC đều không khớp.";
                _ = lowMismatch;

                errorNotes.Add($"LỖI CRC-16 — {where} " +
                               "Nguyên nhân thường gặp: nhiễu đường truyền, sai thứ tự byte CRC, " +
                               "thiết bị phát theo biến thể CRC khác, hoặc khung tin bị cắt đứt.");
            }

            if (!isException && !isRequest && byteCount > 0)
            {
                int expectedLength = 5 + byteCount;
                if (len != expectedLength)
                {
                    errorNotes.Add($"ĐỘ DÀI KHÔNG KHỚP Byte Count — Slave khai báo Byte Count = {byteCount} " +
                                   $"(kỳ vọng tổng {expectedLength} bytes) nhưng khung thực tế dài {len} bytes. " +
                                   "Có thể khung tin bị thiếu byte do nhiễu hoặc thiết bị phản hồi sai.");
                }
            }

            string errorDiag = string.Join("\n", errorNotes);

            // Ghi nhớ lệnh đọc để ghép cho phản hồi kế tiếp
            if (isRequest && fc is 0x01 or 0x02 or 0x03 or 0x04)
            {
                StorePendingRead(slaveId, fc, startAddress, quantity);
            }

            // ---------------------------------------------------------------
            // Packet Inspector
            // ---------------------------------------------------------------
            string linkLabel = link == NetworkProtocolType.RS485
                ? "RS-485 (Bán song công — 2 dây)"
                : "RS-422 (Toàn song công — 4 dây)";

            var sb = new StringBuilder();
            sb.AppendLine($"[GIAO THỨC] {linkLabel} | Chiều: {direction} | Giao thức nội dung: Modbus RTU");
            sb.AppendLine($"[ĐỐI TƯỢNG] {sourceDest}");
            sb.AppendLine($"[THIẾT BỊ] {device?.Describe() ?? ModbusDeviceRegistry.DescribeUnknown(slaveId)}");
            sb.AppendLine($"[MÃ HÀM] 0x{fc:X2} — {ModbusDictionary.GetFunctionDescription(fc)}");
            sb.AppendLine($"[DỮ LIỆU THÔ] {ToHex(data)} ({len} bytes)");
            sb.AppendLine($"[Ý NGHĨA] {summary}");
            sb.AppendLine($"[CRC-16] {crcDiag}");
            if (!string.IsNullOrEmpty(errorDiag)) sb.AppendLine($"[CHẨN ĐOÁN] {errorDiag}");

            return new ModbusFrameAnalysis
            {
                RawBytes = data,
                ProtocolKind = DeepProtocolKind.ModbusRtu,
                LinkProtocol = link,
                Direction = direction,
                IsValid = isValid && !isException,
                SlaveId = slaveId,
                FunctionCode = fc,
                StartAddress = startAddress,
                Quantity = quantity,
                ByteCount = byteCount,
                IsRequest = isRequest,
                IsException = isException,
                ExceptionCode = exceptionCode,
                CrcReceived = crcReceived,
                CrcCalculated = crcCalculated,
                CrcStandardOrder = crcStandard,
                CrcSwappedOrder = crcSwapped,
                CrcMismatchByteIndex = crcOk ? null : FindCrcMismatch(crcLowIdx, crcHighIdx, crcLowByte, crcHighByte, calcLow, calcHigh).Index,
                SourceDestination = sourceDest,
                FrameSummary = summary,
                Device = device,
                Fields = fields,
                ByteBlocks = blocks,
                CrcDiagnostic = crcDiag,
                ErrorDiagnostic = errorDiag,
                InspectorText = sb.ToString().TrimEnd()
            };
        }

        /// <summary>
        /// Sinh các trường dữ liệu trung gian (Start Address, Quantity, Byte Count, Register Data)
        /// với quy đổi giá trị kỹ thuật theo hồ sơ thiết bị.
        /// </summary>
        private void BuildDataFields(
            List<ModbusParsedField> fields, byte[] data, byte fc, bool isRequest,
            ushort startAddress, ushort quantity, byte byteCount, ModbusDeviceProfile? device)
        {
            int len = data.Length;
            int lastDataIdx = len - 3;

            // --- Nhóm lệnh đọc: FC 0x01..0x04 ---
            if (fc is 0x01 or 0x02 or 0x03 or 0x04)
            {
                if (isRequest)
                {
                    // [Addr Hi][Addr Lo] [Qty Hi][Qty Lo]
                    var addrReg = device?.FindRegister(startAddress);
                    string addrNote = addrReg != null
                        ? $"{addrReg.Name} — {addrReg.Access}"
                        : BuildUnknownAddressNote(device, startAddress);

                    fields.Add(NewField("Địa chỉ thanh ghi bắt đầu", 2, 2, data, startAddress,
                        addrNote, "Starting Address", ParsedByteItem.AddressBrush));

                    fields.Add(NewField("Số lượng thanh ghi cần đọc", 4, 2, data, quantity,
                        $"Đọc {quantity} thanh ghi liên tiếp từ 0x{startAddress:X4} đến 0x{startAddress + quantity - 1:X4}.",
                        "Quantity", ParsedByteItem.QuantityBrush));
                }
                else
                {
                    // [ByteCount] [Data...]
                    fields.Add(NewField("Số byte dữ liệu (Byte Count)", 2, 1, data, byteCount,
                        $"Slave phản hồi {byteCount} byte = {byteCount / 2} thanh ghi 16-bit.",
                        "Byte Count", ParsedByteItem.ByteCountBrush,
                        isError: len != 5 + byteCount));

                    AddRegisterFields(fields, data, startAddress, byteCount, device);
                }
                return;
            }

            // --- Nhóm ghi đơn: FC 0x05 / 0x06 ---
            if (fc is 0x05 or 0x06)
            {
                var reg = device?.FindRegister(startAddress);
                string regNote = reg != null ? $"{reg.Name} — {reg.Access}" : BuildUnknownAddressNote(device, startAddress);
                fields.Add(NewField(isRequest ? "Địa chỉ thanh ghi ghi" : "Địa chỉ thanh ghi (Echo)",
                    2, 2, data, startAddress, regNote,
                    "Starting Address", ParsedByteItem.AddressBrush));

                ushort rawVal = ReadU16(data, 4);
                int decVal = ModbusRegisterInfo.DecodeRaw(rawVal, reg?.IsSigned ?? true);

                string valNote;
                string eng;

                if (fc == 0x05)
                {
                    valNote = DescribeCoilState(rawVal);
                    eng = valNote;
                }
                else if (reg != null && IsControlCommandRegister(reg))
                {
                    // Thanh ghi lệnh rời rạc (VD: Delta 0x2000) — dịch mã lệnh thay vì chỉ ra số
                    string cmdName = ModbusTcpPayloadDecoder.DescribeControlCommand(decVal);
                    valNote = $"{reg.Name} → {cmdName}";
                    eng = cmdName;
                }
                else if (reg != null)
                {
                    valNote = reg.Name;
                    eng = reg.FormatEngineering(decVal);
                }
                else
                {
                    valNote = "Giá trị ghi vào thanh ghi.";
                    eng = decVal.ToString();
                }

                fields.Add(NewField(isRequest ? "Giá trị ghi" : "Giá trị xác nhận (Echo)",
                    4, 2, data, decVal, $"{valNote} (giá trị thô 0x{rawVal:X4})",
                    "Register Value", ParsedByteItem.PayloadBrush, eng));
                return;
            }

            // --- Nhóm ghi nhiều: FC 0x0F / 0x10 ---
            if (fc is 0x0F or 0x10)
            {
                fields.Add(NewField("Địa chỉ thanh ghi bắt đầu", 2, 2, data, startAddress,
                    BuildUnknownAddressNote(device, startAddress),
                    "Starting Address", ParsedByteItem.AddressBrush));

                fields.Add(NewField("Số lượng đối tượng ghi", 4, 2, data, quantity,
                    $"Ghi {quantity} đối tượng từ 0x{startAddress:X4}.",
                    "Quantity", ParsedByteItem.QuantityBrush));

                if (len >= 7)
                {
                    fields.Add(NewField("Số byte dữ liệu ghi (Byte Count)", 6, 1, data, byteCount,
                        $"Payload dữ liệu ghi = {byteCount} bytes.",
                        "Byte Count", ParsedByteItem.ByteCountBrush));

                    AddRegisterFields(fields, data, (ushort)(startAddress + 1), byteCount, device);
                }
                return;
            }

            // --- Mã hàm khác: hiển thị dữ liệu thô ---
            for (int i = 2; i <= lastDataIdx; i++)
            {
                fields.Add(NewField($"Dữ liệu PDU #{i - 1}", i, 1, data, data[i],
                    $"Byte dữ liệu thô: 0x{data[i]:X2} ({data[i]}).",
                    "Data Payload", ParsedByteItem.PayloadBrush));
            }
        }

        /// <summary>
        /// Sinh trường cho từng thanh ghi 16-bit trong phần dữ liệu phản hồi,
        /// kèm giá trị kỹ thuật đã quy đổi theo hệ số thiết bị.
        /// </summary>
        private static void AddRegisterFields(
            List<ModbusParsedField> fields, byte[] data, ushort startAddress, int byteCount, ModbusDeviceProfile? device)
        {
            int dataStart = 3;
            int dataEnd = dataStart + byteCount - 1;
            if (dataEnd > data.Length - 3) dataEnd = data.Length - 3;

            int regIndex = 0;
            for (int i = dataStart; i <= dataEnd; i += 2)
            {
                ushort rawWord = (i + 1 < dataEnd + 1 && i + 1 <= data.Length - 3)
                    ? ReadU16(data, i)
                    : data[i];

                ushort regAddress = (ushort)(startAddress + regIndex);
                var reg = device?.FindRegister(regAddress);
                int decValue = ModbusRegisterInfo.DecodeRaw(rawWord, reg?.IsSigned ?? true);

                string fieldName = reg != null
                    ? $"{reg.Name}"
                    : $"Thanh ghi #{(regIndex + 1)} @0x{regAddress:X4}";

                string note;
                string engineering;

                if (reg != null)
                {
                    engineering = reg.FormatEngineering(decValue);
                    note = $"{reg.Address:X4} — {reg.Name}. Truy cập: {reg.Access}.";
                    if (!string.IsNullOrEmpty(reg.Note)) note += " " + reg.Note;
                }
                else
                {
                    engineering = decValue.ToString();
                    note = device != null
                        ? $"Địa chỉ 0x{regAddress:X4} KHÔNG nằm trong bản đồ thanh ghi của {device.DeviceName}. " +
                          $"Thiết bị có thể dùng bộ nhớ mở rộng — cần bổ sung vào bản đồ để hiển thị đơn vị."
                        : $"Địa chỉ 0x{regAddress:X4} chưa xác định thiết bị (Slave ID ngoài bản đồ đã biết).";
                }

                // Cảnh báo giá trị bất thường đối với thanh ghi đo lường
                bool suspicious = false;
                if (reg != null && string.Equals(reg.Unit, "%", StringComparison.Ordinal))
                {
                    suspicious = decValue < 0 || decValue > 1000;
                }
                if (suspicious)
                {
                    note += " ⚠ Giá trị nằm ngoài dải thông thường — kiểm tra lại đơn vị hoặc địa chỉ.";
                }

                fields.Add(NewField(fieldName, i, 2, data, decValue, note, "Register Data",
                    ParsedByteItem.PayloadBrush, engineering, isError: false));

                regIndex++;
            }
        }

        // =====================================================================
        // MELSOFT / GOT SERIAL & MC 4C (RS-422)
        // =====================================================================

        private ModbusFrameAnalysis AnalyzeMelsec(byte[] data, string direction, NetworkProtocolType link)
        {
            var fields = new List<ModbusParsedField>();
            var blocks = new List<ParsedByteItem>();
            int len = data.Length;

            var decoded = MelsoftSerialFrameDecoder.Decode(data, direction);
            string sourceDest = direction == "Tx" ? "HMI GS2107 (Master) → PLC FX5U" : "PLC FX5U → HMI GS2107 (Master)";
            string summary = decoded.Summary;
            bool valid = decoded.SumOk;

            if (decoded.Variant == SerialMelsecVariant.Ack)
            {
                fields.Add(NewField("Mã ACK", 0, 1, data, 0x06, summary, "ACK", ParsedByteItem.PayloadBrush));
                blocks.Add(MakeBlock(data, 0, 1, "ACK", summary, ParsedByteItem.PayloadBrush));
            }
            else if (decoded.Variant == SerialMelsecVariant.Nak)
            {
                fields.Add(NewField("Mã NAK", 0, 1, data, 0x15, summary, "NAK", ParsedByteItem.ExceptionBrush, isError: true));
                blocks.Add(MakeBlock(data, 0, 1, "NAK", summary, ParsedByteItem.ExceptionBrush));
            }
            else
            {
                if (decoded.StxRawIndex >= 0 && decoded.StxRawIndex + 2 <= len)
                {
                    blocks.Add(MakeBlock(data, decoded.StxRawIndex, 2, "STX (10 02)",
                        $"DLE + STX — Bắt đầu khung {decoded.ProtocolDisplayName}.", ParsedByteItem.SlaveIdBrush));
                    fields.Add(NewField("STX - Bắt đầu khung", decoded.StxRawIndex, 2, data, 0x1002,
                        "0x10 0x02 (DLE + STX) — Đánh dấu bắt đầu khung serial nhị phân.", "STX", ParsedByteItem.SlaveIdBrush));
                }

                if (decoded.Variant == SerialMelsecVariant.MelsoftGotSerial)
                {
                    BuildMelsoftSerialFields(data, decoded, fields, blocks);
                }
                else if (decoded.Variant == SerialMelsecVariant.Mc4CFormat5)
                {
                    BuildMc4CFormat5Fields(data, decoded, fields, blocks);
                }
                else
                {
                    int payloadStart = decoded.StxRawIndex >= 0 ? decoded.StxRawIndex + 2 : 0;
                    int payloadEnd = decoded.EtxRawIndex >= 0 ? decoded.EtxRawIndex : len;
                    if (payloadEnd > payloadStart)
                    {
                        fields.Add(NewField("Nội dung khung", payloadStart, payloadEnd - payloadStart, data,
                            data[payloadStart], "Dữ liệu bên trong khung DLE+STX.", "Payload", ParsedByteItem.PayloadBrush));
                        blocks.Add(MakeBlock(data, payloadStart, payloadEnd - payloadStart, "Payload",
                            "Dữ liệu bên trong khung DLE+STX.", ParsedByteItem.PayloadBrush));
                    }
                }

                AppendMelsecTailFields(data, decoded, fields, blocks);
            }

            BuildMelsecDiagnostics(data, decoded, out string diag, out List<string> errParts);

            var sb = new StringBuilder();
            sb.AppendLine($"[GIAO THỨC] RS-422 (Toàn song công — 4 dây) | Chiều: {direction} | Giao thức nội dung: {decoded.ProtocolDisplayName}");
            sb.AppendLine($"[ĐỐI TƯỢNG] {sourceDest}");
            sb.AppendLine($"[DỮ LIỆU THÔ] {ToHex(data)} ({len} bytes)");
            sb.AppendLine($"[Ý NGHĨA] {summary}");
            if (!string.IsNullOrEmpty(diag)) sb.AppendLine($"[TỔNG KIỂM TRA] {diag}");
            if (errParts.Count > 0) sb.AppendLine($"[CHẨN ĐOÁN] {string.Join("\n", errParts)}");

            return new ModbusFrameAnalysis
            {
                RawBytes = data,
                ProtocolKind = DeepProtocolKind.MelsecBinary,
                LinkProtocol = link,
                Direction = direction,
                IsValid = valid,
                FrameTypeLabel = decoded.CompactFrameType,
                SourceDestination = sourceDest,
                FrameSummary = summary,
                Fields = fields,
                ByteBlocks = blocks,
                CrcDiagnostic = diag,
                ErrorDiagnostic = string.Join("\n", errParts),
                InspectorText = sb.ToString().TrimEnd()
            };
        }

        private static void BuildMelsoftSerialFields(
            byte[] data,
            MelsoftSerialDecodedInfo decoded,
            List<ModbusParsedField> fields,
            List<ParsedByteItem> blocks)
        {
            int len = data.Length;
            int innerEnd = decoded.EtxRawIndex >= 0 ? decoded.EtxRawIndex : len;

            if (decoded.SubheaderRawOffset >= 0 && decoded.SubheaderRawLength > 0)
            {
                fields.Add(NewField("MELSOFT Serial Header", decoded.SubheaderRawOffset, decoded.SubheaderRawLength,
                    data, 0xFC,
                    "Header cố định MELSOFT Connection qua Serial (00 00 FC 00 00 00 11 11 00) — khác Frame ID F8 (4C) / F9 (3C).",
                    "MELSOFT Header", ParsedByteItem.AddressBrush));
                blocks.Add(MakeBlock(data, decoded.SubheaderRawOffset, decoded.SubheaderRawLength,
                    "MELSOFT Header", "Subheader MELSOFT/GOT Serial (0xFC / 0x1111).", ParsedByteItem.AddressBrush));
            }

            if (decoded.RouteRawOffset >= 0 && decoded.RouteRawLength > 0)
            {
                ushort ioVal = decoded.TargetIoNo ?? (ushort)0x03FF;
                string routeDesc = decoded.TargetIoNo.HasValue
                    ? $"Định tuyến đến module CPU I/O = 0x{decoded.TargetIoNo.Value:X4}."
                    : "Thông tin định tuyến trạm MELSOFT.";
                fields.Add(NewField("Tuyến truy cập (Route)", decoded.RouteRawOffset, decoded.RouteRawLength,
                    data, ioVal, routeDesc, "Route", ParsedByteItem.AddressBrush));
                blocks.Add(MakeBlock(data, decoded.RouteRawOffset, decoded.RouteRawLength,
                    "Route", routeDesc, ParsedByteItem.AddressBrush));
            }

            if (decoded.BodyLenRawOffset >= 0 && decoded.BodyLenRawLength > 0)
            {
                string bodyDesc = $"{decoded.BodyLength} bytes (0x{decoded.BodyLength:X4}) — độ dài phần thân MELSOFT sau khử DLE.";
                fields.Add(NewField("Độ dài thân (BodyLen)", decoded.BodyLenRawOffset, decoded.BodyLenRawLength,
                    data, (ushort)Math.Min(decoded.BodyLength, ushort.MaxValue), bodyDesc, "BodyLen", ParsedByteItem.QuantityBrush));
                blocks.Add(MakeBlock(data, decoded.BodyLenRawOffset, decoded.BodyLenRawLength,
                    $"Len ({decoded.BodyLength}B)", bodyDesc, ParsedByteItem.QuantityBrush));
            }

            if (decoded.TokenRawOffset >= 0 && decoded.TokenRawLength > 0)
            {
                ushort tokVal = ReadU16LE(data, decoded.TokenRawOffset);
                string tokDesc = decoded.IsResponse
                    ? $"Response Token ({decoded.TokenHex}) — PLC FX5U phản hồi HMI GOT."
                    : $"Request Token ({decoded.TokenHex}) — HMI GOT gửi yêu cầu tới PLC FX5U.";
                fields.Add(NewField("Loại khung MELSOFT", decoded.TokenRawOffset, decoded.TokenRawLength,
                    data, tokVal, tokDesc, "MELSOFT Token", ParsedByteItem.AddressBrush));
                blocks.Add(MakeBlock(data, decoded.TokenRawOffset, decoded.TokenRawLength,
                    decoded.IsResponse ? "Resp Token" : "Req Token", tokDesc, ParsedByteItem.AddressBrush));
            }

            if (decoded.HasOpcode && decoded.OpcodeRawOffset >= 0 && decoded.OpcodeRawLength > 0)
            {
                int gapStart = decoded.TokenRawOffset >= 0 ? decoded.TokenRawOffset + decoded.TokenRawLength : (decoded.SubheaderRawOffset + decoded.SubheaderRawLength);
                if (decoded.OpcodeRawOffset > gapStart)
                {
                    int gapLen = decoded.OpcodeRawOffset - gapStart;
                    blocks.Add(MakeBlock(data, gapStart, gapLen, "Đệm",
                        "Vùng đệm header mở rộng MELSOFT (20 byte 0x00).", ParsedByteItem.AddressBrush));
                }

                ushort opVal = (ushort)((decoded.CmdClass << 8) | decoded.CmdSub);
                string opBadge = string.IsNullOrEmpty(decoded.OpCategory)
                    ? $"CMD {decoded.OpcodeHex}"
                    : $"{decoded.OpCategory} {decoded.OpcodeHex}";
                fields.Add(NewField("Mã lệnh MELSOFT (Opcode)", decoded.OpcodeRawOffset, decoded.OpcodeRawLength,
                    data, opVal, decoded.OpcodeDescription, "Opcode", ParsedByteItem.FunctionBrush));
                blocks.Add(MakeBlock(data, decoded.OpcodeRawOffset, decoded.OpcodeRawLength,
                    opBadge, decoded.OpcodeDescription, ParsedByteItem.FunctionBrush));

                int payloadStart = decoded.OpcodeRawOffset + decoded.OpcodeRawLength;
                if (decoded.HasDeviceTarget && decoded.DeviceTypeRawOffset >= payloadStart)
                {
                    if (decoded.DeviceTypeRawOffset > payloadStart)
                    {
                        blocks.Add(MakeBlock(data, payloadStart, decoded.DeviceTypeRawOffset - payloadStart,
                            "Đệm lệnh", "Vùng đệm tham số lệnh MELSOFT.", ParsedByteItem.AddressBrush));
                    }

                    string typeDesc = decoded.DeviceTypeCode switch
                    {
                        0x0001 => "0x0001 — Bit Relay M (M1, M100...).",
                        0x0002 => "0x0002 — Special Relay SM (SM400...).",
                        0x0003 => "0x0003 — Latch Relay L (L12...).",
                        0x0008 => "0x0008 — Step Relay S (S3...).",
                        0x0010 => "0x0010 — Input Relay X (hệ Bát phân: X1, X10...).",
                        0x0011 => "0x0011 — Output Relay Y (hệ Bát phân: Y2, Y10...).",
                        0x0014 => "0x0014 — Link Relay B (đánh số Hex: B0...).",
                        0x0020 => "0x0020 — Data Register D (D0, D1, D1018...).",
                        0x0021 => "0x0021 — Special Register SD (SD10680...).",
                        0x0027 => "0x0027 — File Register R (R8...).",
                        0x0030 => "0x0030 — Link Register W (đánh số Hex: W10...).",
                        _ => $"0x{decoded.DeviceTypeCode:X4} — Mã nhóm thiết bị PLC FX5U."
                    };
                    string typeBadge = decoded.DeviceTypeCode switch
                    {
                        0x0001 => "Dev: M",
                        0x0002 => "Dev: SM",
                        0x0003 => "Dev: L",
                        0x0008 => "Dev: S",
                        0x0010 => "Dev: X",
                        0x0011 => "Dev: Y",
                        0x0014 => "Dev: B",
                        0x0020 => "Dev: D",
                        0x0021 => "Dev: SD",
                        0x0027 => "Dev: R",
                        0x0030 => "Dev: W",
                        _ => $"Dev: 0x{decoded.DeviceTypeCode:X4}"
                    };
                    fields.Add(NewField("Loại thiết bị (DevType)", decoded.DeviceTypeRawOffset, decoded.DeviceTypeRawLength,
                        data, decoded.DeviceTypeCode, typeDesc, "DevType", ParsedByteItem.AddressBrush));
                    blocks.Add(MakeBlock(data, decoded.DeviceTypeRawOffset, decoded.DeviceTypeRawLength,
                        typeBadge, typeDesc, ParsedByteItem.AddressBrush));

                    string addrDesc = $"Địa chỉ đầu: {decoded.DeviceLabel} (giá trị 32-bit LE = {decoded.HeadAddress}).";
                    fields.Add(NewField("Địa chỉ đầu (HeadAddr)", decoded.HeadAddrRawOffset, decoded.HeadAddrRawLength,
                        data, unchecked((int)decoded.HeadAddress), addrDesc, "Address", ParsedByteItem.AddressBrush));
                    blocks.Add(MakeBlock(data, decoded.HeadAddrRawOffset, decoded.HeadAddrRawLength,
                        $"Addr {decoded.DeviceLabel}", addrDesc, ParsedByteItem.AddressBrush));

                    int midStart = decoded.HeadAddrRawOffset + decoded.HeadAddrRawLength;
                    if (decoded.QtyRawOffset > midStart)
                    {
                        blocks.Add(MakeBlock(data, midStart, decoded.QtyRawOffset - midStart,
                            "Mở rộng", "Byte mở rộng địa chỉ (00 00 00 00).", ParsedByteItem.AddressBrush));
                    }

                    string qtyDesc = $"Số điểm / word yêu cầu: {decoded.Quantity}.";
                    fields.Add(NewField("Số lượng (Qty)", decoded.QtyRawOffset, decoded.QtyRawLength,
                        data, decoded.Quantity, qtyDesc, "Quantity", ParsedByteItem.QuantityBrush));
                    blocks.Add(MakeBlock(data, decoded.QtyRawOffset, decoded.QtyRawLength,
                        $"Qty={decoded.Quantity}", qtyDesc, ParsedByteItem.QuantityBrush));

                    int tailStart = decoded.QtyRawOffset + decoded.QtyRawLength;
                    if (decoded.HasDataValues && decoded.DataRawOffset >= tailStart && decoded.DataRawLength > 0)
                    {
                        string valDesc = $"Giá trị ghi xuống PLC: {decoded.DataValuesText}.";
                        ushort firstWord = decoded.DataWords.Count > 0 ? decoded.DataWords[0] : (ushort)0;
                        fields.Add(NewField("Dữ liệu ghi (WriteData)", decoded.DataRawOffset, decoded.DataRawLength,
                            data, firstWord, valDesc, "WriteData", ParsedByteItem.PayloadBrush));
                        blocks.Add(MakeBlock(data, decoded.DataRawOffset, decoded.DataRawLength,
                            $"Val={decoded.DataValuesText}", valDesc, ParsedByteItem.PayloadBrush));
                        tailStart = decoded.DataRawOffset + decoded.DataRawLength;
                    }

                    if (innerEnd > tailStart)
                    {
                        blocks.Add(MakeBlock(data, tailStart, innerEnd - tailStart,
                            "Payload", "Phần dư cuối khung trước DLE ETX.", ParsedByteItem.PayloadBrush));
                    }
                }
                else if (!string.IsNullOrEmpty(decoded.MultiTargetSummary) && decoded.MultiTargetRawOffset >= payloadStart)
                {
                    if (decoded.MultiTargetRawOffset > payloadStart)
                    {
                        blocks.Add(MakeBlock(data, payloadStart, decoded.MultiTargetRawOffset - payloadStart,
                            "Header 04 11", $"Đệm + số lượng mục đọc gộp ({decoded.MultiTargetCount} điểm).", ParsedByteItem.QuantityBrush));
                    }

                    string multiDesc = $"Đọc gộp {decoded.MultiTargetCount} thiết bị: {decoded.MultiTargetSummary}.";
                    fields.Add(NewField("Danh sách thiết bị (MultiRead)", decoded.MultiTargetRawOffset, decoded.MultiTargetRawLength,
                        data, decoded.MultiTargetCount, multiDesc, "MultiRead", ParsedByteItem.PayloadBrush));
                    blocks.Add(MakeBlock(data, decoded.MultiTargetRawOffset, decoded.MultiTargetRawLength,
                        decoded.MultiTargetSummary, multiDesc, ParsedByteItem.PayloadBrush));
                }
                else if (decoded.IsResponse && decoded.HasDataValues && decoded.DataRawOffset >= payloadStart && decoded.DataRawLength > 0)
                {
                    if (decoded.DataRawOffset > payloadStart)
                    {
                        int stLen = decoded.DataRawOffset - payloadStart;
                        int stVal = stLen >= 4
                            ? (data[payloadStart] | (data[payloadStart + 1] << 8) | (data[payloadStart + 2] << 16) | (data[payloadStart + 3] << 24))
                            : data[payloadStart];
                        string stDesc = stVal == 0
                            ? "0x00000000 — PLC thực thi lệnh thành công."
                            : $"Mã trạng thái phản hồi 0x{stVal:X8}.";
                        fields.Add(NewField("Trạng thái lệnh (Status)", payloadStart, stLen,
                            data, stVal, stDesc, "Status", ParsedByteItem.AddressBrush));
                        blocks.Add(MakeBlock(data, payloadStart, stLen,
                            stVal == 0 ? "OK (0)" : $"St=0x{stVal:X}", stDesc, ParsedByteItem.AddressBrush));
                    }

                    ushort firstWord = decoded.DataWords.Count > 0 ? decoded.DataWords[0] : (ushort)0;
                    string rxDesc = $"Dữ liệu PLC trả về: {decoded.DataValuesText} ({decoded.DataWords.Count} word / {decoded.DataRawLength}B).";
                    fields.Add(NewField("Dữ liệu đọc (ReadData)", decoded.DataRawOffset, decoded.DataRawLength,
                        data, firstWord, rxDesc, "ReadData", ParsedByteItem.PayloadBrush));
                    blocks.Add(MakeBlock(data, decoded.DataRawOffset, decoded.DataRawLength,
                        $"Data={decoded.DataValuesText}", rxDesc, ParsedByteItem.PayloadBrush));
                }
                else if (innerEnd > payloadStart)
                {
                    int payloadLen = innerEnd - payloadStart;
                    string payloadDesc = $"Tham số địa chỉ / dữ liệu thiết bị ({payloadLen} byte raw trước DLE ETX).";
                    fields.Add(NewField("Dữ liệu lệnh (Payload)", payloadStart, payloadLen,
                        data, data[payloadStart], payloadDesc, "Payload", ParsedByteItem.PayloadBrush));
                    blocks.Add(MakeBlock(data, payloadStart, payloadLen, "Payload", payloadDesc, ParsedByteItem.PayloadBrush));
                }
            }
            else if (decoded.TokenRawOffset >= 0 && innerEnd > decoded.TokenRawOffset + decoded.TokenRawLength)
            {
                int restStart = decoded.TokenRawOffset + decoded.TokenRawLength;
                int restLen = innerEnd - restStart;
                blocks.Add(MakeBlock(data, restStart, restLen, "Thân (cắt ngắn)",
                    "Phần thân bị cắt trước khi tới vị trí mã lệnh MELSOFT.", ParsedByteItem.ExceptionBrush));
            }
        }

        private static void BuildMc4CFormat5Fields(
            byte[] data,
            MelsoftSerialDecodedInfo decoded,
            List<ModbusParsedField> fields,
            List<ParsedByteItem> blocks)
        {
            int len = data.Length;
            int innerEnd = decoded.EtxRawIndex >= 0 ? decoded.EtxRawIndex : len;
            if (len >= 5)
            {
                ushort byteCnt = ReadU16LE(data, 2);
                fields.Add(NewField("Số byte dữ liệu (MC 4C)", 2, 2, data, byteCnt,
                    $"{byteCnt} bytes từ Frame ID (F8H) tới trước DLE+ETX.", "MC 4C Header", ParsedByteItem.QuantityBrush));
                fields.Add(NewField("Frame ID No.", 4, 1, data, data[4],
                    "0xF8 — Khung MC Protocol 4C (Format 5 Binary).", "MC 4C Header", ParsedByteItem.FunctionBrush));
                blocks.Add(MakeBlock(data, 2, 3, "4C Header (F8)", "Len + Frame ID F8H (MC Protocol 4C Format 5).", ParsedByteItem.AddressBrush));
                if (innerEnd > 5)
                {
                    blocks.Add(MakeBlock(data, 5, innerEnd - 5, "Access Route + Data",
                        "Tuyến truy cập & dữ liệu lệnh MC 4C.", ParsedByteItem.PayloadBrush));
                }
            }
        }

        private static void AppendMelsecTailFields(
            byte[] data,
            MelsoftSerialDecodedInfo decoded,
            List<ModbusParsedField> fields,
            List<ParsedByteItem> blocks)
        {
            int len = data.Length;
            int etxIdx = decoded.EtxRawIndex;
            bool sumOk = decoded.SumOk;

            if (etxIdx >= 0 && etxIdx + 2 < len)
            {
                int sumLen = (etxIdx + 3 < len) ? 2 : 1;
                fields.Add(NewField("ETX - Kết thúc khung", etxIdx, 2, data, 0x1003,
                    "0x10 0x03 (DLE + ETX) — Đánh dấu kết thúc khung.", "ETX", ParsedByteItem.CrcHighBrush));

                string sumHex = sumLen == 2
                    ? $"0x{data[etxIdx + 2]:X2} 0x{data[etxIdx + 3]:X2} ('{(char)data[etxIdx + 2]}{(char)data[etxIdx + 3]}')"
                    : $"0x{data[etxIdx + 2]:X2}";
                ushort sumVal = sumLen == 2
                    ? (ushort)((data[etxIdx + 2] << 8) | data[etxIdx + 3])
                    : data[etxIdx + 2];
                fields.Add(NewField("Tổng kiểm tra (Sum Check)", etxIdx + 2, sumLen, data, sumVal,
                    sumOk ? $"Tổng kiểm tra hợp lệ (0x{decoded.ExpectedSum:X2})."
                          : $"Tổng kiểm tra KHÔNG hợp lệ — thiết bị gửi {sumHex}, phần mềm tính 0x{decoded.ExpectedSum:X2}.",
                    "Sum Check", sumOk ? ParsedByteItem.CrcLowBrush : ParsedByteItem.ExceptionBrush, isError: !sumOk));

                blocks.Add(MakeBlock(data, etxIdx, 2 + sumLen, "ETX + Sum",
                    sumOk ? "ETX + Tổng kiểm tra hợp lệ." : "ETX + LỖI tổng kiểm tra.",
                    sumOk ? ParsedByteItem.CrcLowBrush : ParsedByteItem.ExceptionBrush));
            }
            else if (etxIdx == len - 2 && len >= 5)
            {
                int sumIdx = len - 3;
                byte sum = data[sumIdx];
                fields.Add(NewField("Tổng kiểm tra (Sum Check)", sumIdx, 1, data, sum,
                    sumOk ? "Tổng kiểm tra hợp lệ."
                          : $"Tổng kiểm tra KHÔNG hợp lệ — thiết bị gửi 0x{sum:X2}, phần mềm tính 0x{decoded.ExpectedSum:X2}.",
                    "Sum Check", sumOk ? ParsedByteItem.CrcLowBrush : ParsedByteItem.ExceptionBrush, isError: !sumOk));
                fields.Add(NewField("ETX - Kết thúc khung", sumIdx + 1, 2, data, 0x1003,
                    "0x10 0x03 (DLE + ETX) — Đánh dấu kết thúc khung.", "ETX", ParsedByteItem.CrcHighBrush));
                blocks.Add(MakeBlock(data, sumIdx, 3, "Sum + ETX",
                    sumOk ? "Tổng kiểm tra hợp lệ + ETX." : "LỖI tổng kiểm tra + ETX.",
                    sumOk ? ParsedByteItem.CrcLowBrush : ParsedByteItem.ExceptionBrush));
            }
            else if (etxIdx < 0)
            {
                int tailStart = Math.Max(decoded.StxRawIndex >= 0 ? decoded.StxRawIndex + 2 : 0, len - 3);
                int tailLen = len - tailStart;
                if (tailLen > 0)
                {
                    blocks.Add(MakeBlock(data, tailStart, tailLen, "Thiếu ETX",
                        "Khung kết thúc trước khi gặp DLE ETX (10 03).", ParsedByteItem.ExceptionBrush));
                }
            }
        }

        private static void BuildMelsecDiagnostics(
            byte[] data,
            MelsoftSerialDecodedInfo decoded,
            out string diag,
            out List<string> errParts)
        {
            diag = string.Empty;
            errParts = new List<string>();
            int len = data.Length;

            if (decoded.Variant == SerialMelsecVariant.Nak)
            {
                errParts.Add("THIẾT BỊ TỪ CHỐI (NAK) — PLC không chấp nhận lệnh. " +
                             "Kiểm tra: địa chỉ trạm, thiết bị ngoại vi có tồn tại, hoặc chế độ chạy/dừng của CPU.");
                return;
            }

            if (decoded.Variant == SerialMelsecVariant.Ack || len < 4) return;

            if (!decoded.HasEtx)
            {
                diag = $"THIẾU ETX (10 03) — Khung dài {len} bytes bị cắt trước khi kết thúc.";
                errParts.Add("KHUNG BỊ CẮT NGANG (THIẾU DLE ETX 10 03) — Không phải lỗi đường truyền HMI–PLC. " +
                             "Nguyên nhân phổ biến: vượt ngưỡng bộ nhớ phần cứng RMT (256 rmt_item32_t khi mem_block_num=4) của ESP32 trên các khung poll dài.");
            }
            else if (!decoded.SumOk)
            {
                byte recv = (decoded.EtxRawIndex + 2 < len) ? data[decoded.EtxRawIndex + 2] : (len >= 4 ? data[len - 3] : (byte)0);
                diag = $"LỖI — Nhận: 0x{recv:X2} | Tính toán: 0x{decoded.ExpectedSum:X2} (tổng byte sau STX đến trước ETX, đã khử DLE 10 10).";
                errParts.Add($"TỔNG KIỂM TRA KHÔNG HỢP LỆ — Thiết bị gửi 0x{recv:X2}, " +
                             $"phần mềm tính 0x{decoded.ExpectedSum:X2}. Nguyên nhân: nhiễu đường truyền 4 dây, " +
                             "sai parity (8E1/8O1), hoặc baudrate không khớp.");
            }
            else
            {
                diag = $"HỢP LỆ — Tổng kiểm tra khớp (0x{decoded.ExpectedSum:X2}).";
            }
        }

        private static byte CalcMelsecSum(byte[] raw) => MelsoftSerialFrameDecoder.CalcSum(raw);

        private static int FindMelsecStx(byte[] raw) => MelsoftSerialFrameDecoder.FindStx(raw);

        private static int FindMelsecEtx(byte[] raw, int stxIdx) => MelsoftSerialFrameDecoder.FindEtx(raw, stxIdx);

        private static bool CheckMelsecSum(byte[] raw) => MelsoftSerialFrameDecoder.CheckSum(raw);

        // =====================================================================
        // TẦNG 2: CHẨN ĐOÁN
        // =====================================================================

        private static string BuildCrcDiagnostic(byte[] data, int crcLowIdx, int crcHighIdx,
            ushort crcReceived, ushort crcCalculated, bool crcOk, bool standard, bool swapped)
        {
            string recvBytes = $"0x{data[crcLowIdx]:X2} {data[crcHighIdx]:X2}";
            string calcBytes = $"0x{(byte)(crcCalculated & 0xFF):X2} 0x{(byte)(crcCalculated >> 8):X2}";

            if (!crcOk)
            {
                return $"KHÔNG HỢP LỆ — Thiết bị gửi: {recvBytes} (0x{crcReceived:X4}) | " +
                       $"Phần mềm tính toán: {calcBytes} (0x{crcCalculated:X4}). Hai giá trị không trùng nhau.";
            }

            if (standard)
            {
                return $"HỢP LỆ — Nhận: {recvBytes} (0x{crcReceived:X4}) | Tính toán: {calcBytes} (0x{crcCalculated:X4}) | " +
                       $"Khớp theo thứ tự chuẩn Modbus (Low byte → High byte).";
            }

            if (swapped)
            {
                return $"HỢP LỆ (đảo byte) — Nhận: {recvBytes} (0x{crcReceived:X4}) | Tính toán: {calcBytes} (0x{crcCalculated:X4}) | " +
                       $"Khớp theo thứ tự ĐẢO BYTE (High → Low).";
            }

            return $"HỢP LỆ — Nhận 0x{crcReceived:X4} | Tính toán 0x{crcCalculated:X4}";
        }

        private static (int? Index, bool LowMismatch) FindCrcMismatch(
            int crcLowIdx, int crcHighIdx, byte recvLow, byte recvHigh, byte calcLow, byte calcHigh)
        {
            if (recvLow != calcLow && recvHigh == calcHigh) return (crcLowIdx, true);
            if (recvHigh != calcHigh && recvLow == calcLow) return (crcHighIdx, false);
            return (null, false);
        }

        private static string BuildExceptionHint(byte exceptionCode, byte slaveId, ushort startAddress, byte fc)
        {
            string fcBase = $"0x{fc & 0x7F:X2}";
            return exceptionCode switch
            {
                0x01 => $"GỢI Ý: PLC FX5U yêu cầu mã hàm {fcBase} nhưng thiết bị #{slaveId} không hỗ trợ. " +
                        "Kiểm tra lại mã hàm trong chương trình PLC hoặc nâng cấp firmware thiết bị.",

                0x02 => $"GỢI Ý: Địa chỉ thanh ghi 0x{startAddress:X4} (Dec {startAddress}) không tồn tại trên thiết bị #{slaveId}. " +
                        "Đối chiếu với bản đồ thanh ghi của thiết bị — lưu ý Modbus quy ứng dụng thường lệch 1 đơn vị so với " +
                        "địa chỉ ghi trong tài liệu (manual ghi 40001 ↔ địa chỉ Modbus 0).",

                0x03 => "GỢI Ý: Giá trị ghi không hợp lệ — nằm ngoài dải cho phép của tham số " +
                        "(ví dụ tần số cài đặt vượt quá giới hạn, hoặc giá trị chưa đúng định dạng của thiết bị).",

                0x04 => "GỢI Ý: Thiết bị báo lỗi phần cứng/không thể xử lý lệnh. " +
                        "Có thể do lỗi nội bộ, nguồn cấp hoặc cảm biến đứt.",

                0x06 => "GỢI Ý: Thiết bị đang bận. Thử tăng thời gian chờ (timeout) của PLC hoặc giảm tần suất polling.",

                _ => $"GỢI Ý: Xem lại mã hàm {fcBase} và địa chỉ thanh ghi 0x{startAddress:X4} trong manual thiết bị #{slaveId}."
            };
        }

        private string BuildSummary(byte[] data, byte fc, bool isRequest, bool isException,
            byte exceptionCode, ushort startAddress, ushort quantity, byte byteCount,
            string direction, ModbusDeviceProfile? device)
        {
            if (isException)
            {
                return $"Phản hồi LỖI từ trạm #{data[0]}: {ModbusDictionary.GetExceptionDescription(exceptionCode)}";
            }

            string devName = device?.DeviceName ?? ModbusDeviceRegistry.DescribeUnknown(data[0]);

            if (fc is 0x01 or 0x02 or 0x03 or 0x04)
            {
                string regType = fc switch
                {
                    0x01 => "Coils (ngõ ra số)",
                    0x02 => "Discrete Inputs (ngõ vào số)",
                    0x03 => "Holding Registers (thanh ghi giữ)",
                    _ => "Input Registers (thanh ghi đo lường)"
                };

                if (isRequest)
                {
                    var reg = device?.FindRegister(startAddress);
                    string regHint = reg != null
                        ? $" — {reg.Name}"
                        : (device != null ? string.Empty : $" [{devName}]");

                    return $"YÊU CẦU: Đọc {quantity} {regType} từ địa chỉ 0x{startAddress:X4}{regHint}";
                }

                int regCount = byteCount / 2;
                string values = BuildValuePreview(data, byteCount, device, startAddress);
                return $"PHẢN HỒI: {byteCount} bytes = {regCount} thanh ghi từ 0x{startAddress:X4} — {values}";
            }

            if (fc is 0x05 or 0x06)
            {
                ushort value = ReadU16(data, 4);
                var reg = device?.FindRegister(startAddress);
                int dec = ModbusRegisterInfo.DecodeRaw(value, reg?.IsSigned ?? true);

                string eng;
                if (fc == 0x05) eng = DescribeCoilState(value);
                else if (reg != null && IsControlCommandRegister(reg)) eng = ModbusTcpPayloadDecoder.DescribeDiscrete(reg, dec);
                else if (reg != null) eng = reg.FormatEngineering(dec);
                else eng = dec.ToString();

                string verb = isRequest ? "YÊU CẦU ghi" : "XÁC NHẬN ghi";
                string target = reg != null ? reg.Name : $"thanh ghi 0x{startAddress:X4}";
                return $"{verb} (0x{fc:X2}): {target} = {eng}";
            }

            if (fc is 0x0F or 0x10)
            {
                string verb = isRequest ? "YÊU CẦU ghi" : "XÁC NHẬN ghi";
                return $"{verb} nhiều (0x{fc:X2}): {quantity} đối tượng từ 0x{startAddress:X4} ({byteCount} bytes payload)";
            }

            return $"Trạm #{data[0]} — {ModbusDictionary.GetFunctionDescription(fc)} — {data.Length} bytes";
        }

        private static string BuildValuePreview(byte[] data, byte byteCount, ModbusDeviceProfile? device, ushort startAddress)
        {
            var parts = new List<string>();
            int count = Math.Min(byteCount / 2, 3); // giới hạn 3 giá trị để dòng tóm tắt vừa đọc

            for (int i = 0; i < count; i++)
            {
                int idx = 3 + i * 2;
                if (idx + 1 > data.Length - 3) break;

                ushort rawWord = ReadU16(data, idx);
                ushort addr = (ushort)(startAddress + i);
                var reg = device?.FindRegister(addr);
                int dec = ModbusRegisterInfo.DecodeRaw(rawWord, reg?.IsSigned ?? true);

                // Có tên trong bản đồ → "PV = 30.0 °C" (đọc nhanh khi kéo danh sách)
                // Rời rạc           → "Output frequency (H) = 17.40 Hz", "Mã lỗi = 1 — oc: Quá dòng"
                // Không có          → "0x2102 = 8450"
                parts.Add(reg == null
                    ? $"0x{addr:X4} = {dec}"
                    : reg.ValueKind == "Numeric"
                        ? $"{ShortName(reg.Name)} = {reg.FormatEngineering(dec)}"
                        : $"{ShortName(reg.Name)} = {DescribeDiscrete(reg, dec)}");
            }

            if (byteCount / 2 > count) parts.Add("…");
            return string.Join(" · ", parts);
        }

        /// <summary>
        /// Rút gọn tên thanh ghi cho dòng tóm tắt trong DataGrid:
        /// "F-cmd - Tần số cài đặt" → "F-cmd".
        /// </summary>
        private static string ShortName(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return fullName;
            int dash = fullName.IndexOf('-');
            string head = dash > 0 ? fullName.Substring(0, dash).Trim() : fullName;

            // Giới hạn độ dài để cột "Ý nghĩa" không bị quá rộng
            return head.Length <= 22 ? head : head.Substring(0, 20) + "…";
        }

        private static string DescribeCoilState(ushort value)
        {
            if (value == 0xFF00) return "ON (0xFF00)";
            if (value == 0x0000) return "OFF (0x0000)";
            return $"0x{value:X4}";
        }

        /// <summary>
        /// Thanh ghi mang giá trị rời rạc cần dịch thành lệnh (VD: Delta VFD 0x2000 Control Command).
        /// </summary>
        private static bool IsControlCommandRegister(ModbusRegisterInfo reg)
        {
            return reg.ValueKind == "Command";
        }

        private static string DescribeDiscrete(ModbusRegisterInfo reg, int value) =>
            ModbusTcpPayloadDecoder.DescribeDiscrete(reg, value);

        private static string BuildSourceDestination(string direction, byte slaveId)
        {
            return direction == "Tx"
                ? $"Master → Trạm #{slaveId}"
                : $"Trạm #{slaveId} → Master";
        }

        private static string DescribeSlave(byte slaveId, ModbusDeviceProfile? device)
        {
            if (slaveId == 0) return "Địa chỉ Broadcast (0) — lệnh áp dụng cho toàn bộ thiết bị trên bus, thiết bị KHÔNG phản hồi.";
            return device != null
                ? $"{device.DeviceName} — {device.Vendor} (Slave ID {slaveId})"
                : ModbusDeviceRegistry.DescribeUnknown(slaveId);
        }

        private static string BuildUnknownAddressNote(ModbusDeviceProfile? device, ushort address)
        {
            return device != null
                ? $"Địa chỉ 0x{address:X4} không có trong bản đồ thanh ghi của {device.DeviceName}. " +
                  $"Thiết bị gần nhất: {DescribeNearest(device, address)}"
                : $"Địa chỉ 0x{address:X4} — chưa xác định được thiết bị nào sở hữu thanh ghi này.";
        }

        private static string DescribeNearest(ModbusDeviceProfile device, ushort address)
        {
            var near = device.FindNearestRegister(address);
            return near.HasValue
                ? $"{near.Value.Register.Name} @ 0x{near.Value.Register.Address:X4} (lệch {near.Value.Delta} đơn vị)"
                : "không có";
        }

        // =====================================================================
        // TẦNG 3: DẢI BYTE TÔ MÀU
        // =====================================================================

        private static void BuildByteBlocks(List<ParsedByteItem> blocks, byte[] data, byte fc,
            bool isRequest, bool isException, bool crcOk, byte slaveId,
            ModbusDeviceProfile? device, byte exceptionCode, ushort startAddress)
        {
            int len = data.Length;
            if (len == 0) return;

            if (isException)
            {
                blocks.Add(MakeBlock(data, 0, 1, "Slave ID", DescribeSlave(slaveId, device), ParsedByteItem.SlaveIdBrush));
                blocks.Add(MakeBlock(data, 1, 1, "Function", $"Mã hàm lỗi 0x{fc:X2}", ParsedByteItem.ExceptionBrush));
                if (len >= 3)
                {
                    blocks.Add(MakeBlock(data, 2, 1, "Exception Code",
                        ModbusDictionary.GetExceptionDescription(exceptionCode),
                        ParsedByteItem.ExceptionBrush));
                }
                if (len >= 5)
                {
                    blocks.Add(MakeBlock(data, len - 2, 2, "CRC-16",
                        crcOk ? "CRC hợp lệ" : "CRC KHÔNG hợp lệ",
                        crcOk ? ParsedByteItem.CrcHighBrush : ParsedByteItem.ExceptionBrush));
                }
                return;
            }

            blocks.Add(MakeBlock(data, 0, 1, "Slave ID", DescribeSlave(slaveId, device), ParsedByteItem.SlaveIdBrush));

            if (len < 2) return;
            blocks.Add(MakeBlock(data, 1, 1, "Function",
                ModbusDictionary.GetFunctionDescription(fc), ParsedByteItem.FunctionBrush));

            int dataStart = 2;
            int dataEnd = len - 3;
            if (dataEnd >= dataStart)
            {
                if (fc is 0x01 or 0x02 or 0x03 or 0x04)
                {
                    if (isRequest && len >= 6)
                    {
                        ushort addr = ReadU16(data, 2);
                        ushort qty = ReadU16(data, 4);
                        var reg = device?.FindRegister(addr);
                        blocks.Add(MakeBlock(data, 2, 2, "Start Address",
                            reg != null ? reg.Name : BuildUnknownAddressNote(device, addr),
                            ParsedByteItem.AddressBrush));
                        blocks.Add(MakeBlock(data, 4, 2, "Quantity",
                            $"Đọc {qty} thanh ghi", ParsedByteItem.QuantityBrush));
                    }
                    else if (dataEnd >= 2)
                    {
                        byte bc = data[2];
                        blocks.Add(MakeBlock(data, 2, 1, "Byte Count",
                            $"{bc} bytes = {bc / 2} thanh ghi", ParsedByteItem.ByteCountBrush));

                        int regCount = bc / 2;
                        for (int r = 0; r < regCount; r++)
                        {
                            int start = 3 + r * 2;
                            if (start + 1 > dataEnd) break;

                            ushort addr = (ushort)(startAddress + r);
                            var reg = device?.FindRegister(addr);
                            int dec = ModbusRegisterInfo.DecodeRaw(ReadU16(data, start), reg?.IsSigned ?? true);

                            blocks.Add(MakeBlock(data, start, 2, $"Reg {r + 1}",
                                reg == null
                                    ? $"0x{addr:X4} = {dec}"
                                    : reg.ValueKind == "Numeric"
                                        ? $"{reg.Name} = {reg.FormatEngineering(dec)}"
                                        : $"{reg.Name} = {DescribeDiscrete(reg, dec)}",
                                ParsedByteItem.PayloadBrush));
                        }
                    }
                }
                else if (fc is 0x05 or 0x06 && len >= 6)
                {
                    ushort addr = ReadU16(data, 2);
                    ushort val = ReadU16(data, 4);
                    var reg = device?.FindRegister(addr);
                    int dec = ModbusRegisterInfo.DecodeRaw(val, reg?.IsSigned ?? true);

                    blocks.Add(MakeBlock(data, 2, 2, "Start Address",
                        reg != null ? reg.Name : BuildUnknownAddressNote(device, addr),
                        ParsedByteItem.AddressBrush));
                    blocks.Add(MakeBlock(data, 4, 2, "Register Value",
                        fc == 0x05 ? DescribeCoilState(val)
                                   : (reg != null && IsControlCommandRegister(reg)
                                        ? ModbusTcpPayloadDecoder.DescribeControlCommand(dec)
                                        : (reg != null ? reg.FormatEngineering(dec) : dec.ToString())),
                        ParsedByteItem.PayloadBrush));
                }
                else
                {
                    blocks.Add(MakeBlock(data, dataStart, dataEnd - dataStart + 1,
                        "Data Payload", $"Dữ liệu PDU ({dataEnd - dataStart + 1} bytes)",
                        ParsedByteItem.PayloadBrush));
                }
            }

            if (len >= 5)
            {
                blocks.Add(MakeBlock(data, len - 2, 2, "CRC-16",
                    crcOk ? "CRC-16 hợp lệ" : "LỖI CRC-16",
                    crcOk ? ParsedByteItem.CrcHighBrush : ParsedByteItem.ExceptionBrush));
            }
        }

        private static ParsedByteItem MakeBlock(byte[] data, int start, int count, string category,
            string meaning, System.Windows.Media.SolidColorBrush brush)
        {
            count = Math.Max(1, Math.Min(count, data.Length - start));
            string hex = string.Join(" ", data.Skip(start).Take(count).Select(b => b.ToString("X2")));

            var item = new ParsedByteItem
            {
                HexValue = hex,
                Category = category,
                Meaning = meaning,
                BackgroundColor = brush,
                ByteIndex = start
            };

            item.TooltipDescription =
                $"[{category.ToUpperInvariant()}] Byte {start}{(count > 1 ? $"..{start + count - 1}" : "")}: {hex}\n{meaning}";
            return item;
        }

        // =====================================================================
        // KHÔNG NHẬN DIỆN ĐƯỢC
        // =====================================================================

        private static ModbusFrameAnalysis BuildUnknown(byte[] data, string direction,
            NetworkProtocolType link, string reason)
        {
            var blocks = new List<ParsedByteItem>();
            if (data.Length > 0)
            {
                blocks.Add(MakeBlock(data, 0, data.Length, "Dữ liệu thô", reason, ParsedByteItem.DefaultBrush));
            }

            var sb = new StringBuilder();
            sb.AppendLine("[GIAO THỨC] Không xác định được nội dung gói tin");
            sb.AppendLine($"[DỮ LIỆU THÔ] {ToHex(data)} ({data.Length} bytes)");
            sb.AppendLine($"[CHẨN ĐOÁN] {reason}");

            return new ModbusFrameAnalysis
            {
                RawBytes = data,
                ProtocolKind = DeepProtocolKind.Unknown,
                LinkProtocol = link,
                Direction = direction,
                IsValid = false,
                SourceDestination = "Bus không xác định",
                FrameSummary = reason,
                Fields = new List<ModbusParsedField>
                {
                    new() { Field = "Dữ liệu không phân tích được", ByteStart = 0, ByteCount = Math.Max(1, data.Length), IsError = true, Note = reason }
                },
                ByteBlocks = blocks,
                ErrorDiagnostic = reason,
                InspectorText = sb.ToString().TrimEnd()
            };
        }

        // =====================================================================
        // TIỆN ÍCH
        // =====================================================================

        private static void AddCrcFields(List<ModbusParsedField> fields, byte[] data,
            int crcLowIdx, int crcHighIdx, bool crcOk, bool standard)
        {
            byte low = data[crcLowIdx];
            byte high = data[crcHighIdx];

            string orderNote = !crcOk
                ? "CRC KHÔNG hợp lệ — vui lòng xem khối Chẩn đoán CRC bên dưới."
                : (standard
                    ? "Khớp thứ tự chuẩn Modbus (Low → High)."
                    : "Khớp thứ tự đảo byte (High → Low).");

            var brush = crcOk ? ParsedByteItem.CrcLowBrush : ParsedByteItem.ExceptionBrush;

            fields.Add(NewField("CRC-16 — Byte thấp (LSB)", crcLowIdx, 1, data, low,
                $"Byte thấp của CRC-16. {orderNote}", "CRC-16", brush, isError: !crcOk));

            fields.Add(NewField("CRC-16 — Byte cao (MSB)", crcHighIdx, 1, data, high,
                $"Byte cao của CRC-16. {orderNote}", "CRC-16",
                crcOk ? ParsedByteItem.CrcHighBrush : ParsedByteItem.ExceptionBrush, isError: !crcOk));
        }

        private static ModbusParsedField NewField(string field, int byteStart, int byteCount,
            byte[] data, int decValue, string note, string category,
            System.Windows.Media.SolidColorBrush brush,
            string engineering = "", bool isError = false)
        {
            int count = Math.Max(1, Math.Min(byteCount, data.Length - byteStart));
            string hex = string.Join(" ", data.Skip(byteStart).Take(count).Select(b => b.ToString("X2")));

            return new ModbusParsedField
            {
                Field = field,
                Category = category,
                ByteStart = byteStart,
                ByteCount = count,
                HexValue = hex,
                DecValue = decValue,
                Engineering = engineering,
                Note = note,
                IsError = isError
            };
        }

        private static ushort ReadU16(byte[] data, int index)
        {
            if (index + 1 >= data.Length) return 0;
            return (ushort)((data[index] << 8) | data[index + 1]);
        }

        private static ushort ReadU16LE(byte[] data, int index)
        {
            if (index + 1 >= data.Length) return 0;
            return (ushort)(data[index] | (data[index + 1] << 8));
        }

        private static string ToHex(byte[] data)
        {
            return data.Length == 0 ? "(rỗng)" : string.Join(" ", data.Select(b => b.ToString("X2")));
        }

        private void StorePendingRead(byte slaveId, byte fc, ushort startAddress, ushort quantity)
        {
            lock (_cacheLock)
            {
                _pendingReads[slaveId] = new PendingReadRequest
                {
                    StartAddress = startAddress,
                    Quantity = quantity,
                    Timestamp = DateTime.Now
                };
            }
        }

        private (ushort StartAddress, ushort Quantity)? TakePendingRead(byte slaveId, byte fc)
        {
            lock (_cacheLock)
            {
                // Dọn rác các lệnh quá hạn
                var stale = new List<byte>();
                foreach (var kv in _pendingReads)
                {
                    if ((DateTime.Now - kv.Value.Timestamp).TotalMilliseconds > MaxPendingReadAgeMs)
                        stale.Add(kv.Key);
                }
                foreach (var k in stale) _pendingReads.Remove(k);

                if (_pendingReads.TryGetValue(slaveId, out var req))
                {
                    _pendingReads.Remove(slaveId);
                    return (req.StartAddress, req.Quantity);
                }
            }
            return null;
        }
    }
}
