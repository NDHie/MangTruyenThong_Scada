using System;
using System.Collections.Generic;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Phân loại biến thể khung nhị phân trên bus RS-422 Mitsubishi.
    /// </summary>
    public enum SerialMelsecVariant
    {
        Unknown = 0,
        Ack = 1,
        Nak = 2,
        /// <summary>MELSOFT Connection / GOT Direct CPU đóng gói DLE+STX (header 0xFC / 0x1111).</summary>
        MelsoftGotSerial = 3,
        /// <summary>MC Protocol 4C Format 5 chuẩn (Frame ID = 0xF8 sau DLE+STX+Len).</summary>
        Mc4CFormat5 = 4
    }

    /// <summary>
    /// Ánh xạ 1 byte logic (đã khử DLE escape 10 10 -> 10) về vị trí trong mảng raw.
    /// </summary>
    public readonly struct UnescapedByteEntry
    {
        public UnescapedByteEntry(byte value, int rawOffset, int rawLength)
        {
            Value = value;
            RawOffset = rawOffset;
            RawLength = rawLength;
        }

        public byte Value { get; }
        public int RawOffset { get; }
        public int RawLength { get; }
    }

    /// <summary>
    /// Kết quả bóc tách khung MELSOFT/GOT Serial (RS-422) hoặc MC Protocol 4C.
    /// </summary>
    public sealed class MelsoftSerialDecodedInfo
    {
        public SerialMelsecVariant Variant { get; init; }
        public int StxRawIndex { get; init; } = -1;
        public int EtxRawIndex { get; init; } = -1;
        public bool HasEtx => EtxRawIndex >= 0;
        public bool SumOk { get; init; }
        public byte ExpectedSum { get; init; }
        public int SumRawOffset { get; init; } = -1;
        public int SumRawLength { get; init; }

        public bool IsResponse { get; init; }
        public int SubheaderRawOffset { get; init; } = -1;
        public int SubheaderRawLength { get; init; }

        public int RouteRawOffset { get; init; } = -1;
        public int RouteRawLength { get; init; }
        public ushort? TargetIoNo { get; init; }

        public int BodyLenRawOffset { get; init; } = -1;
        public int BodyLenRawLength { get; init; }
        public int BodyLength { get; init; }

        public int TokenRawOffset { get; init; } = -1;
        public int TokenRawLength { get; init; }
        public string TokenHex { get; init; } = string.Empty;

        public bool HasOpcode { get; init; }
        public int OpcodeRawOffset { get; init; } = -1;
        public int OpcodeRawLength { get; init; }
        public byte CmdClass { get; init; }
        public byte CmdSub { get; init; }
        public string OpcodeHex { get; init; } = string.Empty;
        public string OpCategory { get; init; } = string.Empty;
        public string OpcodeDescription { get; init; } = string.Empty;

        // Trích xuất địa chỉ thiết bị & dữ liệu (cho lệnh đọc/ghi 04 10, 04 11 & 14 10)
        public bool HasDeviceTarget { get; init; }
        public ushort DeviceTypeCode { get; init; }
        public string DeviceLabel { get; init; } = string.Empty;
        public string MultiTargetSummary { get; init; } = string.Empty;
        public int MultiTargetRawOffset { get; init; } = -1;
        public int MultiTargetRawLength { get; init; }
        public int MultiTargetCount { get; init; }
        public int DeviceTypeRawOffset { get; init; } = -1;
        public int DeviceTypeRawLength { get; init; }
        public uint HeadAddress { get; init; }
        public int HeadAddrRawOffset { get; init; } = -1;
        public int HeadAddrRawLength { get; init; }
        public ushort Quantity { get; init; }
        public int QtyRawOffset { get; init; } = -1;
        public int QtyRawLength { get; init; }

        public bool HasDataValues { get; init; }
        public int DataRawOffset { get; init; } = -1;
        public int DataRawLength { get; init; }
        public IReadOnlyList<ushort> DataWords { get; init; } = Array.Empty<ushort>();
        public string DataValuesText { get; init; } = string.Empty;

        public string CompactFrameType { get; init; } = "MELSOFT / GOT";
        public string ProtocolDisplayName { get; init; } = "MELSOFT / GOT (Serial DLE-STX)";
        public string Summary { get; init; } = string.Empty;
        public IReadOnlyList<UnescapedByteEntry> UnescapedPayload { get; init; } = Array.Empty<UnescapedByteEntry>();
    }

    /// <summary>
    /// Bộ giải mã thuần C# cho khung serial Mitsubishi qua RS-422:
    /// - MELSOFT / GOT Connection (10 02 00 00 FC 00 00 00 11 11 ... 10 03 SUM)
    /// - MC Protocol 4C Format 5 (10 02 ... F8 ... 10 03 SUM)
    /// - Khử DLE stuffing (10 10 -> 10) trước khi định vị trường và tính Sum Check.
    /// </summary>
    public static class MelsoftSerialFrameDecoder
    {
        public static int FindStx(byte[]? raw)
        {
            if (raw == null) return -1;
            for (int i = 0; i + 1 < raw.Length; i++)
            {
                if (raw[i] == 0x10 && raw[i + 1] == 0x02) return i;
            }
            return -1;
        }

        public static int FindEtx(byte[]? raw, int stxIdx)
        {
            if (raw == null || stxIdx < 0) return -1;
            for (int i = stxIdx + 2; i + 1 < raw.Length;)
            {
                if (raw[i] == 0x10 && raw[i + 1] == 0x10)
                {
                    i += 2;
                    continue;
                }
                if (raw[i] == 0x10 && raw[i + 1] == 0x03) return i;
                i++;
            }
            return -1;
        }

        public static List<UnescapedByteEntry> UnescapeInnerPayload(byte[] raw, int stxIdx, int etxIdx)
        {
            var result = new List<UnescapedByteEntry>();
            if (stxIdx < 0 || stxIdx + 2 >= raw.Length) return result;

            int limit = (etxIdx >= 0) ? etxIdx : raw.Length;
            int i = stxIdx + 2;
            while (i < limit)
            {
                if (raw[i] == 0x10 && i + 1 < limit && raw[i + 1] == 0x10)
                {
                    result.Add(new UnescapedByteEntry(0x10, i, 2));
                    i += 2;
                }
                else
                {
                    result.Add(new UnescapedByteEntry(raw[i], i, 1));
                    i += 1;
                }
            }
            return result;
        }

        public static byte CalcSum(byte[]? raw)
        {
            if (raw == null || raw.Length < 4) return 0;
            int stx = FindStx(raw);
            if (stx < 0) return 0;
            int etx = FindEtx(raw, stx);
            int endIdx = (etx >= 0) ? etx : Math.Max(stx + 2, raw.Length - 3);

            int sum = 0;
            foreach (var b in UnescapeInnerPayload(raw, stx, endIdx))
            {
                sum += b.Value;
            }
            return (byte)(sum & 0xFF);
        }

        public static bool CheckSum(byte[]? raw)
        {
            if (raw == null || raw.Length < 6) return false;
            int stxIdx = FindStx(raw);
            if (stxIdx < 0) return false;
            int etxIdx = FindEtx(raw, stxIdx);

            if (etxIdx >= 0 && etxIdx + 2 < raw.Length)
            {
                var unescaped = UnescapeInnerPayload(raw, stxIdx, etxIdx);
                byte sumStd = 0;
                foreach (var entry in unescaped) sumStd += entry.Value;

                byte sumSys = (byte)(sumStd - 0x10);
                byte sumRaw = 0;
                for (int i = stxIdx + 2; i < etxIdx; i++) sumRaw += raw[i];

                byte[] candidates = { sumStd, sumSys, sumRaw };
                char c1 = char.ToUpperInvariant((char)raw[etxIdx + 2]);
                char c2 = (etxIdx + 3 < raw.Length) ? char.ToUpperInvariant((char)raw[etxIdx + 3]) : ' ';

                foreach (byte s in candidates)
                {
                    char exp1 = "0123456789ABCDEF"[(s >> 4) & 0x0F];
                    char exp2 = "0123456789ABCDEF"[s & 0x0F];
                    if (c2 != ' ')
                    {
                        if (c1 == exp1 && c2 == exp2) return true;
                    }
                    else if (raw[etxIdx + 2] == s)
                    {
                        return true;
                    }
                }
                return false;
            }

            if (etxIdx < 0 || etxIdx != raw.Length - 2) return false;
            int sumIdx = raw.Length - 3;
            if (sumIdx <= stxIdx + 2) return false;

            byte sumPre = 0;
            for (int i = stxIdx + 2; i < sumIdx; i++) sumPre += raw[i];
            return raw[sumIdx] == sumPre;
        }

        public static MelsoftSerialDecodedInfo Decode(byte[]? raw, string direction = "Rx")
        {
            if (raw == null || raw.Length == 0)
            {
                return new MelsoftSerialDecodedInfo
                {
                    Variant = SerialMelsecVariant.Unknown,
                    Summary = "Khung rỗng"
                };
            }

            if (raw.Length == 1 && raw[0] == 0x06)
            {
                return new MelsoftSerialDecodedInfo
                {
                    Variant = SerialMelsecVariant.Ack,
                    SumOk = true,
                    CompactFrameType = "MELSOFT ACK",
                    ProtocolDisplayName = "MELSOFT / GOT (Serial DLE-STX)",
                    Summary = "MELSOFT ACK (0x06) — Thiết bị xác nhận đã nhận khung."
                };
            }

            if (raw.Length == 1 && raw[0] == 0x15)
            {
                return new MelsoftSerialDecodedInfo
                {
                    Variant = SerialMelsecVariant.Nak,
                    SumOk = false,
                    CompactFrameType = "MELSOFT NAK",
                    ProtocolDisplayName = "MELSOFT / GOT (Serial DLE-STX)",
                    Summary = "MELSOFT NAK (0x15) — Thiết bị từ chối khung lệnh."
                };
            }

            int stx = FindStx(raw);
            int etx = FindEtx(raw, stx);
            bool hasEtx = etx >= 0;
            bool sumOk = hasEtx && CheckSum(raw);
            byte expectedSum = CalcSum(raw);
            int sumRawOffset = -1;
            int sumRawLen = 0;

            if (hasEtx && etx + 2 < raw.Length)
            {
                sumRawOffset = etx + 2;
                sumRawLen = (etx + 3 < raw.Length) ? 2 : 1;
            }
            else if (etx == raw.Length - 2 && raw.Length - 3 > stx + 2)
            {
                sumRawOffset = raw.Length - 3;
                sumRawLen = 1;
            }

            var logical = UnescapeInnerPayload(raw, stx, etx);

            // Nhận diện khung MELSOFT / GOT Serial: 00 00 FC 00 00 00 11 11 ...
            bool isMelsoftHeader = logical.Count >= 9 &&
                                   logical[2].Value == 0xFC &&
                                   logical[6].Value == 0x11 &&
                                   logical[7].Value == 0x11;

            // Nhận diện MC Protocol 4C Format 5 chuẩn: DLE STX [Len(2B)] [F8H] ...
            bool isMc4C = !isMelsoftHeader && logical.Count >= 3 && logical[2].Value == 0xF8;

            if (isMelsoftHeader)
            {
                return BuildMelsoftInfo(raw, logical, stx, etx, sumOk, expectedSum, sumRawOffset, sumRawLen, direction);
            }

            string dirDesc = direction == "Tx" ? "Master → PLC" : "PLC → Master";
            string frameType = isMc4C ? "MC 4C (F8)" : "MELSOFT / GOT";
            string protoName = isMc4C ? "MC Protocol 4C (Format 5 Nhị phân)" : "MELSOFT / GOT (Serial DLE-STX)";
            string summary = isMc4C
                ? $"MC Protocol 4C (Format 5, F8H) — {dirDesc}"
                : $"Khung Serial DLE-STX ({raw.Length}B) — {dirDesc}";

            if (!hasEtx) summary += " — THIẾU ETX (CẮT KHUNG)";
            else if (!sumOk) summary += " — LỖI TỔNG KIỂM TRA";

            return new MelsoftSerialDecodedInfo
            {
                Variant = isMc4C ? SerialMelsecVariant.Mc4CFormat5 : SerialMelsecVariant.Unknown,
                StxRawIndex = stx,
                EtxRawIndex = etx,
                SumOk = sumOk,
                ExpectedSum = expectedSum,
                SumRawOffset = sumRawOffset,
                SumRawLength = sumRawLen,
                IsResponse = direction != "Tx",
                SubheaderRawOffset = logical.Count >= 4 ? logical[0].RawOffset : -1,
                SubheaderRawLength = logical.Count >= 4 ? (logical[2].RawOffset + logical[2].RawLength - logical[0].RawOffset) : 0,
                CompactFrameType = frameType,
                ProtocolDisplayName = protoName,
                Summary = summary,
                UnescapedPayload = logical
            };
        }

        private static MelsoftSerialDecodedInfo BuildMelsoftInfo(
            byte[] raw,
            List<UnescapedByteEntry> logical,
            int stx,
            int etx,
            bool sumOk,
            byte expectedSum,
            int sumRawOffset,
            int sumRawLen,
            string direction)
        {
            // Subheader cố định 9 byte logic sau STX: [0..8] = 00 00 FC 00 00 00 11 11 00
            int subStartRaw = logical[0].RawOffset;
            int subEndRaw = logical[8].RawOffset + logical[8].RawLength;

            // Định vị Body Token (1C 02 cho Request hoặc 9C 02 cho Response) sau cụm route.
            // Trước Token đúng 2 byte là BodyLen (U16 LE).
            int tokenLogicalIdx = -1;
            bool isRespToken = direction != "Tx";
            for (int i = 11; i + 1 < logical.Count && i <= 24; i++)
            {
                byte b0 = logical[i].Value;
                byte b1 = logical[i + 1].Value;
                if ((b0 == 0x1C || b0 == 0x9C) && b1 == 0x02)
                {
                    tokenLogicalIdx = i;
                    isRespToken = b0 == 0x9C;
                    break;
                }
            }

            int routeStartRaw = logical.Count > 9 ? logical[9].RawOffset : -1;
            int routeLenRaw = 0;
            ushort? targetIoNo = null;

            int bodyLenStartRaw = -1;
            int bodyLenLenRaw = 0;
            int bodyLength = 0;

            int tokenStartRaw = -1;
            int tokenLenRaw = 0;
            string tokenHex = string.Empty;

            bool hasOpcode = false;
            int opcodeStartRaw = -1;
            int opcodeLenRaw = 0;
            byte cmdClass = 0;
            byte cmdSub = 0;
            string opcodeHex = string.Empty;
            string opCategory = string.Empty;
            string opcodeDesc = string.Empty;

            bool hasDeviceTarget = false;
            ushort deviceTypeCode = 0;
            string deviceLabel = string.Empty;
            string multiTargetSummary = string.Empty;
            int multiTargetRawOff = -1, multiTargetRawLen = 0, multiTargetCount = 0;
            int deviceTypeRawOff = -1, deviceTypeRawLen = 0;
            uint headAddress = 0;
            int headAddrRawOff = -1, headAddrRawLen = 0;
            ushort quantity = 0;
            int qtyRawOff = -1, qtyRawLen = 0;

            bool hasDataValues = false;
            int dataRawOff = -1, dataRawLen = 0;
            var dataWordsList = new List<ushort>();
            string dataValuesText = string.Empty;

            if (tokenLogicalIdx >= 2)
            {
                int bodyLenLogicalIdx = tokenLogicalIdx - 2;
                bodyLenStartRaw = logical[bodyLenLogicalIdx].RawOffset;
                bodyLenLenRaw = (logical[bodyLenLogicalIdx + 1].RawOffset + logical[bodyLenLogicalIdx + 1].RawLength) - bodyLenStartRaw;
                bodyLength = logical[bodyLenLogicalIdx].Value | (logical[bodyLenLogicalIdx + 1].Value << 8);

                if (bodyLenLogicalIdx > 9)
                {
                    int routeLastIdx = bodyLenLogicalIdx - 1;
                    routeLenRaw = (logical[routeLastIdx].RawOffset + logical[routeLastIdx].RawLength) - routeStartRaw;
                    if (bodyLenLogicalIdx - 9 >= 3)
                    {
                        // Tìm I/O No 0x03FF (FF 03) hoặc lấy 2 byte sau PC No trong tuyến route
                        for (int r = 9; r + 1 < bodyLenLogicalIdx; r++)
                        {
                            if (logical[r].Value == 0xFF && logical[r + 1].Value == 0x03)
                            {
                                targetIoNo = 0x03FF;
                                break;
                            }
                        }
                        if (!targetIoNo.HasValue && logical.Count > 13)
                        {
                            targetIoNo = (ushort)(logical[12].Value | (logical[13].Value << 8));
                        }
                    }
                }

                int tokenLastLogicalIdx = Math.Min(tokenLogicalIdx + 3, logical.Count - 1);
                tokenStartRaw = logical[tokenLogicalIdx].RawOffset;
                tokenLenRaw = (logical[tokenLastLogicalIdx].RawOffset + logical[tokenLastLogicalIdx].RawLength) - tokenStartRaw;
                tokenHex = tokenLastLogicalIdx - tokenLogicalIdx >= 3
                    ? $"{logical[tokenLogicalIdx].Value:X2} {logical[tokenLogicalIdx + 1].Value:X2} {logical[tokenLogicalIdx + 2].Value:X2} {logical[tokenLogicalIdx + 3].Value:X2}"
                    : $"{logical[tokenLogicalIdx].Value:X2} {logical[tokenLogicalIdx + 1].Value:X2}";

                // Mã lệnh MELSOFT nằm tại offset +24 (Request 1C 02) hoặc +26 (Response 9C 02) tính từ Token
                int opLogicalIdx = tokenLogicalIdx + (isRespToken ? 26 : 24);
                if (opLogicalIdx + 1 < logical.Count)
                {
                    hasOpcode = true;
                    cmdClass = logical[opLogicalIdx].Value;
                    cmdSub = logical[opLogicalIdx + 1].Value;
                    opcodeStartRaw = logical[opLogicalIdx].RawOffset;
                    opcodeLenRaw = (logical[opLogicalIdx + 1].RawOffset + logical[opLogicalIdx + 1].RawLength) - opcodeStartRaw;
                    opcodeHex = $"{cmdClass:X2} {cmdSub:X2}";

                    (opCategory, opcodeDesc) = ClassifyMelsoftOpcode(cmdClass, cmdSub, isRespToken);

                    // Bóc tách tham số thiết bị cho 04 10 / 14 10 (đơn vùng) và 04 11 (đọc gộp nhiều điểm)
                    if ((cmdClass == 0x04 || cmdClass == 0x14) && cmdSub == 0x10)
                    {
                        if (!isRespToken && opLogicalIdx + 28 <= logical.Count)
                        {
                            hasDeviceTarget = true;
                            deviceTypeCode = (ushort)(logical[opLogicalIdx + 16].Value | (logical[opLogicalIdx + 17].Value << 8));
                            deviceTypeRawOff = logical[opLogicalIdx + 16].RawOffset;
                            deviceTypeRawLen = (logical[opLogicalIdx + 17].RawOffset + logical[opLogicalIdx + 17].RawLength) - deviceTypeRawOff;

                            headAddress = (uint)(logical[opLogicalIdx + 18].Value
                                | (logical[opLogicalIdx + 19].Value << 8)
                                | (logical[opLogicalIdx + 20].Value << 16)
                                | (logical[opLogicalIdx + 21].Value << 24));
                            headAddrRawOff = logical[opLogicalIdx + 18].RawOffset;
                            headAddrRawLen = (logical[opLogicalIdx + 21].RawOffset + logical[opLogicalIdx + 21].RawLength) - headAddrRawOff;

                            quantity = (ushort)(logical[opLogicalIdx + 26].Value | (logical[opLogicalIdx + 27].Value << 8));
                            qtyRawOff = logical[opLogicalIdx + 26].RawOffset;
                            qtyRawLen = (logical[opLogicalIdx + 27].RawOffset + logical[opLogicalIdx + 27].RawLength) - qtyRawOff;

                            deviceLabel = FormatDeviceTarget(deviceTypeCode, headAddress);

                            if (cmdClass == 0x14 && opLogicalIdx + 30 <= logical.Count)
                            {
                                ExtractWordValues(logical, opLogicalIdx + 28, dataWordsList, out dataRawOff, out dataRawLen);
                                hasDataValues = dataWordsList.Count > 0;
                                dataValuesText = FormatWordValues(dataWordsList, deviceTypeCode);
                            }
                        }
                        else if (isRespToken && cmdClass == 0x04 && etx >= 0 && opLogicalIdx + 8 <= logical.Count)
                        {
                            ExtractWordValues(logical, opLogicalIdx + 6, dataWordsList, out dataRawOff, out dataRawLen);
                            hasDataValues = dataWordsList.Count > 0;
                            dataValuesText = FormatWordValues(dataWordsList, 0);
                        }
                    }
                    else if (cmdClass == 0x04 && cmdSub == 0x11 && isRespToken && etx >= 0 && opLogicalIdx + 10 <= logical.Count)
                    {
                        // 04 11 Response co 6 byte header (op+2..+7 = 00 00 00 00 00 00), du lieu tra ve bat dau tai op+8
                        ExtractWordValues(logical, opLogicalIdx + 8, dataWordsList, out dataRawOff, out dataRawLen);
                        hasDataValues = dataWordsList.Count > 0;
                        dataValuesText = dataWordsList.Count == 1
                            ? $"0x{dataWordsList[0]:X4} (bitmask)"
                            : FormatWordValues(dataWordsList, 0);
                    }
                    else if (cmdClass == 0x04 && cmdSub == 0x11 && !isRespToken && opLogicalIdx + 26 <= logical.Count)
                    {
                        // 04 11 ho tro doc gop 2 nhom lien tiep: [WordCount 4B + N_w*10B] (neu WordCount>0) roi [BitCount 4B + N_b*10B] (neu BitCount>0)
                        byte wordCntHdr = logical[opLogicalIdx + 16].Value;
                        byte bitCntHdr = logical[opLogicalIdx + 17].Value;
                        int pos = opLogicalIdx + 22;
                        var labels = new List<string>();
                        int firstItemRawOff = -1;
                        int lastItemRawEnd = -1;

                        void ParseGroup(byte hdrCount)
                        {
                            if (hdrCount == 0 || pos + 4 > logical.Count) return;
                            uint gCnt = (uint)(logical[pos].Value
                                | (logical[pos + 1].Value << 8)
                                | (logical[pos + 2].Value << 16)
                                | (logical[pos + 3].Value << 24));
                            pos += 4;
                            if (gCnt > 64) { pos = logical.Count; return; }

                            for (uint k = 0; k < gCnt; k++)
                            {
                                if (pos + 10 > logical.Count)
                                {
                                    pos = logical.Count;
                                    return;
                                }
                                ushort tCode = (ushort)(logical[pos].Value | (logical[pos + 1].Value << 8));
                                uint addr = (uint)(logical[pos + 2].Value
                                    | (logical[pos + 3].Value << 8)
                                    | (logical[pos + 4].Value << 16)
                                    | (logical[pos + 5].Value << 24));
                                if (firstItemRawOff < 0) firstItemRawOff = logical[pos].RawOffset;
                                lastItemRawEnd = logical[pos + 9].RawOffset + logical[pos + 9].RawLength;
                                labels.Add(FormatDeviceTarget(tCode, addr));
                                pos += 10;
                            }
                        }

                        if (wordCntHdr > 0 || bitCntHdr > 0)
                        {
                            ParseGroup(wordCntHdr);
                            ParseGroup(bitCntHdr);
                        }
                        else
                        {
                            // Fallback neu header count = 0 nhưng vẫn có danh sách ở +22
                            ParseGroup(1);
                        }

                        if (labels.Count > 0 && firstItemRawOff >= 0 && lastItemRawEnd > firstItemRawOff)
                        {
                            multiTargetCount = labels.Count;
                            multiTargetRawOff = firstItemRawOff;
                            multiTargetRawLen = lastItemRawEnd - firstItemRawOff;
                            multiTargetSummary = string.Join(", ", labels);
                        }
                    }
                }
            }

            string dirTag = isRespToken ? "PLC → HMI" : "HMI → PLC";
            string compactType = hasOpcode && !string.IsNullOrEmpty(opCategory)
                ? $"MELSOFT {opCategory}"
                : "MELSOFT / GOT";

            string summary;
            if (hasOpcode)
            {
                string kindWord = isRespToken ? "Response" : "Request";
                string opPart = !string.IsNullOrEmpty(opCategory) ? $"{opCategory} {opcodeHex}" : opcodeHex;
                var detailParts = new List<string>();
                if (!string.IsNullOrEmpty(multiTargetSummary)) detailParts.Add($"{multiTargetSummary} ({multiTargetCount} điểm)");
                else if (hasDeviceTarget) detailParts.Add($"{deviceLabel} (Qty={quantity})");
                if (hasDataValues) detailParts.Add($"Val={dataValuesText}");
                string detailSuffix = detailParts.Count > 0 ? $" | {string.Join(", ", detailParts)}" : $", Body={bodyLength}B";
                summary = $"[{dirTag}] MELSOFT {kindWord} [{opPart}]{detailSuffix}";
            }
            else
            {
                string kindWord = isRespToken ? "Response" : "Request";
                summary = $"[{dirTag}] MELSOFT {kindWord}, Body={bodyLength}B";
            }

            if (etx < 0) summary += " — THIẾU ETX (CẮT KHUNG)";
            else if (!sumOk) summary += " — LỖI TỔNG KIỂM TRA";

            return new MelsoftSerialDecodedInfo
            {
                Variant = SerialMelsecVariant.MelsoftGotSerial,
                StxRawIndex = stx,
                EtxRawIndex = etx,
                SumOk = sumOk,
                ExpectedSum = expectedSum,
                SumRawOffset = sumRawOffset,
                SumRawLength = sumRawLen,
                IsResponse = isRespToken,
                SubheaderRawOffset = subStartRaw,
                SubheaderRawLength = subEndRaw - subStartRaw,
                RouteRawOffset = routeStartRaw,
                RouteRawLength = routeLenRaw,
                TargetIoNo = targetIoNo,
                BodyLenRawOffset = bodyLenStartRaw,
                BodyLenRawLength = bodyLenLenRaw,
                BodyLength = bodyLength,
                TokenRawOffset = tokenStartRaw,
                TokenRawLength = tokenLenRaw,
                TokenHex = tokenHex,
                HasOpcode = hasOpcode,
                OpcodeRawOffset = opcodeStartRaw,
                OpcodeRawLength = opcodeLenRaw,
                CmdClass = cmdClass,
                CmdSub = cmdSub,
                OpcodeHex = opcodeHex,
                OpCategory = opCategory,
                OpcodeDescription = opcodeDesc,
                HasDeviceTarget = hasDeviceTarget,
                DeviceTypeCode = deviceTypeCode,
                DeviceLabel = deviceLabel,
                MultiTargetSummary = multiTargetSummary,
                MultiTargetRawOffset = multiTargetRawOff,
                MultiTargetRawLength = multiTargetRawLen,
                MultiTargetCount = multiTargetCount,
                DeviceTypeRawOffset = deviceTypeRawOff,
                DeviceTypeRawLength = deviceTypeRawLen,
                HeadAddress = headAddress,
                HeadAddrRawOffset = headAddrRawOff,
                HeadAddrRawLength = headAddrRawLen,
                Quantity = quantity,
                QtyRawOffset = qtyRawOff,
                QtyRawLength = qtyRawLen,
                HasDataValues = hasDataValues,
                DataRawOffset = dataRawOff,
                DataRawLength = dataRawLen,
                DataWords = dataWordsList,
                DataValuesText = dataValuesText,
                CompactFrameType = compactType,
                ProtocolDisplayName = "MELSOFT / GOT (Serial DLE-STX)",
                Summary = summary,
                UnescapedPayload = logical
            };
        }

        private static string FormatDeviceTarget(ushort deviceTypeCode, uint headAddress)
        {
            return deviceTypeCode switch
            {
                0x0001 => $"M{headAddress}",
                0x0002 => $"SM{headAddress}",
                0x0003 => $"L{headAddress}",
                0x0008 => $"S{headAddress}",
                0x0010 => $"X{Convert.ToString(headAddress, 8)}",
                0x0011 => $"Y{Convert.ToString(headAddress, 8)}",
                0x0014 => $"B{headAddress:X}",
                0x0020 => $"D{headAddress}",
                0x0021 => $"SD{headAddress}",
                0x0027 => $"R{headAddress}",
                0x0030 => $"W{headAddress:X}",
                _ => $"Type 0x{deviceTypeCode:X4} @ {headAddress}"
            };
        }

        private static void ExtractWordValues(
            List<UnescapedByteEntry> logical,
            int startLogicalIdx,
            List<ushort> wordsOut,
            out int rawOff,
            out int rawLen)
        {
            rawOff = -1;
            rawLen = 0;
            if (startLogicalIdx + 1 >= logical.Count) return;

            rawOff = logical[startLogicalIdx].RawOffset;
            int lastRawEnd = rawOff;
            for (int i = startLogicalIdx; i + 1 < logical.Count; i += 2)
            {
                ushort w = (ushort)(logical[i].Value | (logical[i + 1].Value << 8));
                wordsOut.Add(w);
                lastRawEnd = logical[i + 1].RawOffset + logical[i + 1].RawLength;
            }
            rawLen = lastRawEnd - rawOff;
        }

        private static string FormatWordValues(List<ushort> words, ushort deviceTypeCode)
        {
            if (words.Count == 0) return string.Empty;
            if (words.Count == 1 && (deviceTypeCode == 0x0001 || words[0] <= 1))
            {
                return words[0] == 0 ? "0 (OFF)" : (words[0] == 1 ? "1 (ON)" : words[0].ToString());
            }
            if (words.Count == 1) return words[0].ToString();
            return $"[{string.Join(", ", words)}]";
        }

        private static (string Category, string Description) ClassifyMelsoftOpcode(byte cmdClass, byte cmdSub, bool isResp)
        {
            if (cmdClass == 0x01 && cmdSub == 0x40)
            {
                return ("SYS", isResp
                    ? "SYS/RTC Response (01 40) — PLC trả thông tin CPU / đồng hồ thời gian thực."
                    : "SYS/RTC Read (01 40) — HMI đọc thông tin hệ thống / đồng hồ CPU FX5U.");
            }

            if (cmdClass == 0x04)
            {
                return cmdSub switch
                {
                    0x10 => ("READ", isResp
                        ? "READ Response (04 10) — PLC trả dữ liệu đọc thanh ghi/bit."
                        : "READ Request (04 10) — HMI đọc dữ liệu thiết bị PLC (cùng họ lệnh cổng 5562)."),
                    0x11 => ("READ", "READ Response (04 11) — PLC phản hồi dữ liệu đọc về HMI GOT."),
                    0x13 => ("READ", "READ Extended (04 13) — Đọc trạng thái / thiết bị mở rộng."),
                    _ => ("READ", $"READ ({cmdClass:X2} {cmdSub:X2}) — Đọc dữ liệu thiết bị PLC.")
                };
            }

            if (cmdClass == 0x14)
            {
                return cmdSub switch
                {
                    0x10 => ("WRITE", "WRITE (14 10) — HMI ghi giá trị bit/word xuống PLC FX5U."),
                    _ => ("WRITE", $"WRITE ({cmdClass:X2} {cmdSub:X2}) — Ghi dữ liệu xuống PLC.")
                };
            }

            return (string.Empty, $"Mã lệnh MELSOFT ({cmdClass:X2} {cmdSub:X2}).");
        }
    }
}
