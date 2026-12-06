using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Bộ giải mã ngữ nghĩa thanh ghi Modbus & gói Modbus TCP (:502) thuần C# (không phụ thuộc UI/SharpPcap).
    /// <para>Căn cứ tài liệu:</para>
    /// <list type="bullet">
    ///   <item>Modbus Application Protocol Specification V1.1b3 &amp; Modbus Messaging on TCP/IP Implementation Guide V1.0b (MBAP header + PDU Big-Endian).</item>
    ///   <item>Manual/Delta-VFD-EL-Series-Users-Manual.pdf (Chương 4, mục 3.5, trang 4-79..4-81) &amp; Manual/RTU_VFD.md.</item>
    /// </list>
    /// </summary>
    public sealed class ModbusTcpPayloadDecoder
    {
        private readonly object _lock = new();
        private readonly Dictionary<(ushort TransId, byte UnitId, byte Fc), PendingRead> _pendingReads = new();

        private readonly record struct PendingRead(ushort StartAddress, ushort Quantity, DateTimeOffset SeenAtUtc);

        private static readonly TimeSpan PendingTtl = TimeSpan.FromSeconds(10);
        private const int MaxPendingReads = 512;

        /// <summary>Xóa cache ghép cặp Request/Response khi dừng hoặc khởi động lại capture.</summary>
        public void ClearPending()
        {
            lock (_lock)
            {
                _pendingReads.Clear();
            }
        }

        /// <summary>
        /// Giải mã gói Modbus TCP (:502) từ TCP payload (bắt đầu từ byte 0 của MBAP header).
        /// Tự động ghép cặp Request/Response qua khóa (TransId, UnitId, FC) trong 10 giây gần nhất.
        /// Không suy đoán địa chỉ thanh ghi nếu chưa bắt được Request tương ứng.
        /// </summary>
        public bool TryAnalyze(
            byte[] data,
            bool isRequest,
            out string summary,
            out string detailBlock,
            DateTimeOffset? timestampUtc = null)
        {
            summary = string.Empty;
            detailBlock = string.Empty;
            if (data == null || data.Length < 8) return false;

            ushort protoId = ReadBigEndianU16(data, 2);
            if (protoId != 0x0000) return false;

            ushort transId = ReadBigEndianU16(data, 0);
            ushort mbapLen = ReadBigEndianU16(data, 4);
            byte unitId = data[6];
            byte fc = data[7];
            DateTimeOffset nowUtc = timestampUtc ?? DateTimeOffset.UtcNow;

            var device = ModbusDeviceRegistry.Resolve(unitId);
            string unitLabel = FormatUnitLabel(unitId, device);
            string deviceDesc = device != null
                ? $"{device.DeviceName} ({device.Vendor})"
                : ModbusDeviceRegistry.DescribeUnknown(unitId);

            var detail = new StringBuilder();
            detail.AppendLine($"• Modbus TCP (MBAP): TransID=#{transId} | Len={mbapLen}B | Unit={unitId} ({deviceDesc}) | FC=0x{fc:X2}");

            if ((fc & 0x80) != 0 && data.Length >= 9)
            {
                byte baseFc = (byte)(fc & 0x7F);
                byte exCode = data[8];
                string exName = DescribeException(exCode);
                summary = $"[Trans #{transId} • {unitLabel}] Exception FC=0x{baseFc:X2}: {exName} (0x{exCode:X2})";
                detail.AppendLine($"• Phản hồi lỗi Modbus Exception: BaseFC=0x{baseFc:X2} | Code=0x{exCode:X2} ({exName})");
                detailBlock = detail.ToString().TrimEnd();
                return true;
            }

            string fcName = DescribeFunction(fc);

            if (isRequest && (fc is 0x01 or 0x02 or 0x03 or 0x04) && data.Length >= 12)
            {
                ushort addr = ReadBigEndianU16(data, 8);
                ushort qty = ReadBigEndianU16(data, 10);
                TrackPendingRead(transId, unitId, fc, addr, qty, nowUtc);

                bool isRegisterFc = fc is 0x03 or 0x04;
                string addrDesc = isRegisterFc
                    ? FormatRegisterRangeShort(addr, qty, device)
                    : FormatAddressRange(addr, qty);
                summary = $"[Trans #{transId} • {unitLabel}] {fcName} (0x{fc:X2}) @ {addrDesc}, Qty={qty}";

                detail.AppendLine($"• Yêu cầu đọc {qty} {(isRegisterFc ? "thanh ghi 16-bit" : "bit")} từ 0x{addr:X4} đến 0x{(ushort)(addr + Math.Max(1, (int)qty) - 1):X4}");
                if (isRegisterFc && device != null)
                {
                    AppendMappedRegisterSchema(detail, addr, qty, device);
                }

                detailBlock = detail.ToString().TrimEnd();
                return true;
            }

            if (isRequest && (fc is 0x05 or 0x06) && data.Length >= 12)
            {
                ushort addr = ReadBigEndianU16(data, 8);
                ushort rawVal = ReadBigEndianU16(data, 10);
                string formatted = FormatSingleWriteValue(fc, addr, rawVal, device, out string regTag);

                string target = string.IsNullOrEmpty(regTag) ? $"0x{addr:X4}" : $"0x{addr:X4} ({regTag})";
                summary = $"[Trans #{transId} • {unitLabel}] {fcName} (0x{fc:X2}) @ {target}: {formatted}";
                detail.AppendLine($"• Ghi đơn (Req) @ {target} = {formatted} [raw 0x{rawVal:X4}]");
                AppendRegisterNoteIfKnown(detail, addr, device);
                detailBlock = detail.ToString().TrimEnd();
                return true;
            }

            if (isRequest && fc == 0x10 && data.Length >= 13)
            {
                ushort addr = ReadBigEndianU16(data, 8);
                ushort qty = ReadBigEndianU16(data, 10);
                byte byteCount = data[12];
                int availWords = Math.Min(byteCount, data.Length - 13) / 2;

                var previewItems = FormatDecodedWords(data, 13, availWords, addr, device, detail);
                string addrDesc = FormatRegisterRangeShort(addr, qty, device);
                string inlineVals = previewItems.Count > 0 ? $": {string.Join(" | ", previewItems.Take(4))}" : string.Empty;
                if (previewItems.Count > 4) inlineVals += $" (+{previewItems.Count - 4})";

                summary = $"[Trans #{transId} • {unitLabel}] {fcName} (0x10) @ {addrDesc}, Qty={qty}{inlineVals}";
                detailBlock = detail.ToString().TrimEnd();
                return true;
            }

            if (isRequest && data.Length >= 12)
            {
                ushort addr = ReadBigEndianU16(data, 8);
                ushort valOrQty = ReadBigEndianU16(data, 10);
                summary = $"[Trans #{transId} • {unitLabel}] {fcName} (0x{fc:X2}) @ 0x{addr:X4}, Val/Qty={valOrQty}";
                detail.AppendLine($"• Yêu cầu FC=0x{fc:X2} @ 0x{addr:X4}, Val/Qty={valOrQty} (0x{valOrQty:X4})");
                detailBlock = detail.ToString().TrimEnd();
                return true;
            }

            if (!isRequest && (fc is 0x03 or 0x04) && data.Length >= 9)
            {
                byte byteCount = data[8];
                int availWords = Math.Min(byteCount, data.Length - 9) / 2;

                if (TryConsumePendingRead(transId, unitId, fc, nowUtc, out var pending))
                {
                    var items = FormatDecodedWords(data, 9, availWords, pending.StartAddress, device, detail);
                    string addrRange = FormatAddressRange(pending.StartAddress, (ushort)Math.Max(1, availWords));
                    string inlineVals = items.Count > 0
                        ? string.Join(" | ", items.Take(5)) + (items.Count > 5 ? $" (+{items.Count - 5})" : string.Empty)
                        : $"{byteCount} bytes";
                    summary = $"[Trans #{transId} • {unitLabel}] {fcName} Resp @ {addrRange}: {inlineVals}";
                }
                else
                {
                    summary = $"[Trans #{transId} • {unitLabel}] {fcName} Resp: {byteCount} bytes ({availWords} words — chưa có Req khớp để ánh xạ địa chỉ)";
                    detail.AppendLine($"• Lưu ý: Chưa bắt được gói Request TransID=#{transId} trước đó nên không suy đoán địa chỉ thanh ghi.");
                    AppendRawWords(detail, data, 9, availWords);
                }

                detailBlock = detail.ToString().TrimEnd();
                return true;
            }

            if (!isRequest && (fc is 0x01 or 0x02) && data.Length >= 9)
            {
                byte byteCount = data[8];
                bool matched = TryConsumePendingRead(transId, unitId, fc, nowUtc, out var pending);
                string rangeSuffix = matched
                    ? $" @ {FormatAddressRange(pending.StartAddress, pending.Quantity)} (Qty={pending.Quantity})"
                    : string.Empty;
                summary = $"[Trans #{transId} • {unitLabel}] {fcName} Resp{rangeSuffix}: {byteCount} bytes";
                detail.AppendLine($"• ByteCount={byteCount} ({Math.Min(byteCount, data.Length - 9)} bytes dữ liệu bit trong gói).");
                detailBlock = detail.ToString().TrimEnd();
                return true;
            }

            if (!isRequest && (fc is 0x05 or 0x06 or 0x0F or 0x10) && data.Length >= 12)
            {
                ushort addr = ReadBigEndianU16(data, 8);
                ushort rawValOrQty = ReadBigEndianU16(data, 10);

                if (fc is 0x05 or 0x06)
                {
                    string formatted = FormatSingleWriteValue(fc, addr, rawValOrQty, device, out string regTag);
                    string target = string.IsNullOrEmpty(regTag) ? $"0x{addr:X4}" : $"0x{addr:X4} ({regTag})";
                    summary = $"[Trans #{transId} • {unitLabel}] {fcName} Ack @ {target}: {formatted}";
                    detail.AppendLine($"• Xác nhận ghi đơn (Ack) @ {target} = {formatted} [raw 0x{rawValOrQty:X4}]");
                    AppendRegisterNoteIfKnown(detail, addr, device);
                }
                else
                {
                    string range = FormatAddressRange(addr, rawValOrQty);
                    summary = $"[Trans #{transId} • {unitLabel}] {fcName} Ack @ {range}, Qty={rawValOrQty}";
                    detail.AppendLine($"• Xác nhận ghi nhiều (Ack) @ {range}, số lượng={rawValOrQty}");
                }

                detailBlock = detail.ToString().TrimEnd();
                return true;
            }

            summary = $"[Trans #{transId} • {unitLabel}] {fcName} ({data.Length}B)";
            detailBlock = detail.ToString().TrimEnd();
            return true;
        }

        // ─── Ngữ nghĩa thanh ghi Delta VFD-EL (dùng chung cho RS-485 RTU & Modbus TCP) ───

        /// <summary>Lệnh điều khiển 2000H theo manual Delta VFD-EL (trang 4-79).</summary>
        public static string DescribeControlCommand(int value)
        {
            if (value == 0) return "0 — Không thao tác";

            string op = (value & 0x03) switch
            {
                1 => "Stop",
                2 => "Run",
                3 => "Jog + Run",
                _ => string.Empty
            };
            string dir = ((value >> 4) & 0x03) switch
            {
                1 => "FWD (chạy thuận)",
                2 => "REV (chạy nghịch)",
                3 => "Đổi chiều",
                _ => string.Empty
            };

            var parts = new List<string>();
            if (op.Length > 0) parts.Add(op);
            if (dir.Length > 0) parts.Add(dir);

            return parts.Count > 0
                ? $"0x{value:X4} — {string.Join(" + ", parts)}"
                : $"0x{value:X4} (mã lệnh chưa có trong bản đồ)";
        }

        /// <summary>Mã lỗi 2100H của Delta VFD-EL theo manual (trang 4-80).</summary>
        public static string DescribeErrorCode(int value)
        {
            return value switch
            {
                0 => "0 — Không có lỗi (oc/ov đã phục hồi)",
                1 => "1 — oc: Quá dòng",
                2 => "2 — ov: Quá áp",
                3 => "3 — oH1: IGBT quá nhiệt",
                5 => "5 — oL: Quá tải",
                6 => "6 — oL1: Quá tải 1",
                7 => "7 — oL2: Quá tải 2",
                8 => "8 — EF: Lỗi ngoài (EF)",
                9 => "9 — ocA: Quá dòng 2× định mức khi tăng tốc",
                10 => "10 — ocd: Quá dòng 2× định mức khi giảm tốc",
                11 => "11 — ocn: Quá dòng 2× định mức khi chạy ổn định",
                12 => "12 — GFF: Chạm đất",
                14 => "14 — PHL: Mất pha",
                16 => "16 — cFA: Lỗi tự tăng/giảm tốc",
                32 => "32 — AErr: Lỗi tín hiệu ACI",
                _ => $"{value} (mã lỗi chưa có trong bản đồ)"
            };
        }

        /// <summary>Từ trạng thái 2101H của Delta VFD-EL theo manual (trang 4-80).</summary>
        public static string DescribeStatusWord(int value)
        {
            var parts = new List<string>
            {
                (value & 0x03) switch
                {
                    0 => "Đã dừng (RUN off/STOP on)",
                    1 => "Đang giảm tốc dừng",
                    2 => "Chờ lệnh (standby)",
                    3 => "Đang chạy",
                    _ => "—"
                }
            };

            if ((value & 0x04) != 0) parts.Add("JOG");

            parts.Add(((value >> 3) & 0x03) switch
            {
                0 => "FWD",
                2 => "chuyển FWD→REV",
                3 => "REV",
                _ => "—"
            });

            if ((value & 0x0100) != 0) parts.Add("nguồn tần số: communication");
            else if ((value & 0x0200) != 0) parts.Add("nguồn tần số: analog");
            else if ((value & 0x0300) != 0) parts.Add("nguồn tần số: mở rộng");

            return string.Join(" · ", parts);
        }

        /// <summary>Dịch giá trị rời rạc (lệnh / mã lỗi / status word) sang chuỗi có ý nghĩa.</summary>
        public static string DescribeDiscrete(ModbusRegisterInfo reg, int value)
        {
            return reg.ValueKind switch
            {
                "Command" => DescribeControlCommand(value),
                "ErrorCode" => DescribeErrorCode(value),
                "StatusWord" => DescribeStatusWord(value),
                _ => reg.FormatEngineering(value)
            };
        }

        /// <summary>Định dạng thống nhất 1 thanh ghi 16-bit Big-Endian kèm hệ số kỹ thuật hoặc bit trạng thái.</summary>
        public static string FormatDecodedRegisterValue(ModbusRegisterInfo? reg, ushort rawWord)
        {
            int decVal = ModbusRegisterInfo.DecodeRaw(rawWord, reg?.IsSigned ?? true);
            if (reg == null) return decVal.ToString();

            return reg.ValueKind is "Command" or "ErrorCode" or "StatusWord"
                ? DescribeDiscrete(reg, decVal)
                : reg.FormatEngineering(decVal);
        }

        // ─── Helper nội bộ ───

        private void TrackPendingRead(ushort transId, byte unitId, byte fc, ushort startAddress, ushort quantity, DateTimeOffset nowUtc)
        {
            lock (_lock)
            {
                PruneExpiredLocked(nowUtc);
                if (_pendingReads.Count >= MaxPendingReads)
                {
                    _pendingReads.Clear();
                }
                _pendingReads[(transId, unitId, fc)] = new PendingRead(startAddress, quantity, nowUtc);
            }
        }

        private bool TryConsumePendingRead(ushort transId, byte unitId, byte fc, DateTimeOffset nowUtc, out PendingRead pending)
        {
            lock (_lock)
            {
                PruneExpiredLocked(nowUtc);
                if (_pendingReads.Remove((transId, unitId, fc), out pending))
                {
                    return (nowUtc - pending.SeenAtUtc) <= PendingTtl;
                }
            }

            pending = default;
            return false;
        }

        private void PruneExpiredLocked(DateTimeOffset nowUtc)
        {
            if (_pendingReads.Count == 0) return;

            List<(ushort, byte, byte)>? expired = null;
            foreach (var kv in _pendingReads)
            {
                if (nowUtc - kv.Value.SeenAtUtc > PendingTtl)
                {
                    expired ??= new List<(ushort, byte, byte)>();
                    expired.Add(kv.Key);
                }
            }

            if (expired == null) return;
            foreach (var key in expired)
            {
                _pendingReads.Remove(key);
            }
        }

        private static ushort ReadBigEndianU16(byte[] data, int offset) =>
            (ushort)((data[offset] << 8) | data[offset + 1]);

        private static string FormatUnitLabel(byte unitId, ModbusDeviceProfile? device)
        {
            if (device == null) return $"Unit {unitId}";
            return unitId switch
            {
                2 => $"Unit {unitId} • Delta VFD",
                _ => $"Unit {unitId} • {device.Vendor}"
            };
        }

        private static string DescribeFunction(byte fc) => fc switch
        {
            0x01 => "Read Coils",
            0x02 => "Read Discrete Inputs",
            0x03 => "Read Holding Regs",
            0x04 => "Read Input Regs",
            0x05 => "Write Single Coil",
            0x06 => "Write Single Reg",
            0x0F => "Write Multiple Coils",
            0x10 => "Write Multiple Regs",
            _ => $"FC 0x{fc:X2}"
        };

        private static string DescribeException(byte exCode) => exCode switch
        {
            0x01 => "Illegal Function",
            0x02 => "Illegal Data Address",
            0x03 => "Illegal Data Value",
            0x04 => "Server Device Failure / Cache Not Fresh",
            0x05 => "Acknowledge",
            0x06 => "Server Device Busy",
            0x0A => "Gateway Path Unavailable",
            0x0B => "Gateway Target Failed to Respond",
            _ => "Unknown Exception"
        };

        private static string ExtractShortRegisterTag(ModbusRegisterInfo reg)
        {
            int sep = reg.Name.IndexOf(" - ", StringComparison.Ordinal);
            return sep > 0 ? reg.Name[..sep].Trim() : reg.Name;
        }

        private static string FormatAddressRange(ushort startAddr, ushort qty)
        {
            if (qty <= 1) return $"0x{startAddr:X4}";
            ushort endAddr = (ushort)(startAddr + qty - 1);
            return $"0x{startAddr:X4}..0x{endAddr:X4}";
        }

        private static string FormatRegisterRangeShort(ushort startAddr, ushort qty, ModbusDeviceProfile? device)
        {
            string range = FormatAddressRange(startAddr, qty);
            if (device == null || qty == 0) return range;

            int shown = Math.Min((int)qty, 6);
            var tags = new List<string>(shown);
            bool anyKnown = false;
            for (int i = 0; i < shown; i++)
            {
                var reg = device.FindRegister((ushort)(startAddr + i));
                if (reg != null)
                {
                    anyKnown = true;
                    tags.Add(ExtractShortRegisterTag(reg));
                }
                else
                {
                    tags.Add($"0x{(ushort)(startAddr + i):X4}");
                }
            }

            if (!anyKnown) return range;
            string tagList = string.Join(", ", tags) + (qty > shown ? ", ..." : string.Empty);
            return $"{range} ({tagList})";
        }

        private static string FormatSingleWriteValue(
            byte fc,
            ushort addr,
            ushort rawVal,
            ModbusDeviceProfile? device,
            out string regTag)
        {
            regTag = string.Empty;
            if (fc == 0x05)
            {
                return rawVal == 0xFF00 ? "ON (0xFF00)" : (rawVal == 0x0000 ? "OFF (0x0000)" : $"0x{rawVal:X4}");
            }

            var reg = device?.FindRegister(addr);
            if (reg == null)
            {
                short signedVal = unchecked((short)rawVal);
                return signedVal == rawVal ? $"{rawVal} (0x{rawVal:X4})" : $"{rawVal} / {signedVal} (0x{rawVal:X4})";
            }

            regTag = ExtractShortRegisterTag(reg);
            string valText = FormatDecodedRegisterValue(reg, rawVal);
            return reg.ValueKind == "Command"
                ? valText
                : $"{valText} (raw={ModbusRegisterInfo.DecodeRaw(rawVal, reg.IsSigned)})";
        }

        private static List<string> FormatDecodedWords(
            byte[] data,
            int offset,
            int wordCount,
            ushort startAddr,
            ModbusDeviceProfile? device,
            StringBuilder detail)
        {
            var inlineItems = new List<string>(wordCount);
            for (int i = 0; i < wordCount && offset + i * 2 + 1 < data.Length; i++)
            {
                ushort addr = (ushort)(startAddr + i);
                ushort rawWord = ReadBigEndianU16(data, offset + i * 2);
                var reg = device?.FindRegister(addr);

                if (reg != null)
                {
                    string tag = ExtractShortRegisterTag(reg);
                    string formatted = FormatDecodedRegisterValue(reg, rawWord);
                    inlineItems.Add($"{tag}={formatted}");
                    detail.AppendLine($"  • 0x{addr:X4} [{reg.Name}]: {formatted} (raw=0x{rawWord:X4} / {ModbusRegisterInfo.DecodeRaw(rawWord, reg.IsSigned)})");
                }
                else
                {
                    int decVal = unchecked((short)rawWord);
                    inlineItems.Add($"0x{addr:X4}={rawWord}");
                    detail.AppendLine($"  • 0x{addr:X4} [Chưa có trong bản đồ]: raw={rawWord} (signed={decVal}, hex=0x{rawWord:X4})");
                }
            }
            return inlineItems;
        }

        private static void AppendMappedRegisterSchema(StringBuilder detail, ushort startAddr, ushort qty, ModbusDeviceProfile device)
        {
            int count = Math.Min((int)qty, 16);
            for (int i = 0; i < count; i++)
            {
                ushort addr = (ushort)(startAddr + i);
                var reg = device.FindRegister(addr);
                if (reg != null)
                {
                    detail.AppendLine($"  • 0x{addr:X4}: {reg.Name} [{reg.Access}]");
                }
                else
                {
                    detail.AppendLine($"  • 0x{addr:X4}: (ngoài bản đồ thanh ghi hiện tại của {device.DeviceName})");
                }
            }
            if (qty > count)
            {
                detail.AppendLine($"  • ... (+{qty - count} thanh ghi tiếp theo)");
            }
        }

        private static void AppendRegisterNoteIfKnown(StringBuilder detail, ushort addr, ModbusDeviceProfile? device)
        {
            var reg = device?.FindRegister(addr);
            if (reg == null) return;
            detail.AppendLine($"  • Thanh ghi: {reg.Name} | Quyền: {reg.Access}");
            if (!string.IsNullOrEmpty(reg.Note))
            {
                detail.AppendLine($"  • Ghi chú manual: {reg.Note}");
            }
        }

        private static void AppendRawWords(StringBuilder detail, byte[] data, int offset, int wordCount)
        {
            for (int i = 0; i < wordCount && offset + i * 2 + 1 < data.Length; i++)
            {
                ushort rawWord = ReadBigEndianU16(data, offset + i * 2);
                detail.AppendLine($"  • Word[{i}]: 0x{rawWord:X4} (unsigned={rawWord}, signed={unchecked((short)rawWord)})");
            }
        }
    }
}
