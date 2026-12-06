using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using MangTruyenThong.Models.Tracing;
using MangTruyenThong.Utils;

namespace MangTruyenThong.Services.Tracing
{
    /// <summary>
    /// Hồ sơ ngữ nghĩa chuẩn hóa cho một tag thiết bị / vùng nhớ PLC (Hướng E2, Bảng 3.3 & Phụ lục B).
    /// </summary>
    public sealed class SemanticTagProfile
    {
        public string TagId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Role { get; set; } = "Actual"; // Command / Setpoint / Actual / Status / ErrorCode
        public string DeviceName { get; set; } = string.Empty;
        public byte SlaveId { get; set; }
        public ushort RegisterAddress { get; set; }
        public string SourceAddress { get; set; } = string.Empty;
        public string PlcIntermediateAddress { get; set; } = string.Empty;
        public string DataType { get; set; } = "UInt16";
        public string ByteWordOrder { get; set; } = "Big-Endian (Modbus) / Little-Endian (SLMP)";
        public double Scale { get; set; } = 1.0;
        public double Offset { get; set; } = 0.0;
        public string Unit { get; set; } = string.Empty;
        public bool IsSigned { get; set; }
        public string ValidRangeText { get; set; } = string.Empty;
        public string ReferenceSource { get; set; } = string.Empty;
        public string ProfileVersion { get; set; } = "1.0";
    }

    /// <summary>
    /// Kết quả đánh giá cấu trúc & ngữ nghĩa của một khung tin Modbus RTU.
    /// </summary>
    public sealed class SemanticFrameEvaluation
    {
        public bool IsRequest { get; set; }
        public byte SlaveId { get; set; }
        public byte FunctionCode { get; set; }
        public ushort StartAddress { get; set; }
        public ushort Quantity { get; set; }
        public DataQualityBadge Quality { get; set; } = new();
        public string StructuralSummary { get; set; } = string.Empty;
        public List<SemanticTagValue> DecodedTags { get; set; } = new();
    }

    /// <summary>
    /// Danh mục hồ sơ ngữ nghĩa thiết bị (Delta VFD-EL, vùng nhớ PLC FX5U)
    /// kèm bộ lưu giá trị tin cậy cuối cùng và thời điểm cập nhật để kiểm tra Stale / CRC Error.
    /// </summary>
    public sealed class SemanticTagRegistry
    {
        private readonly object _lock = new();
        private readonly List<SemanticTagProfile> _profiles = new();
        private readonly Dictionary<string, (double ScaledValue, long UpdatedMonotonicUs)> _trustedValues = new();
        private readonly Dictionary<byte, ushort> _lastRequestedStartAddressBySlave = new();

        public SemanticTagRegistry()
        {
            LoadDefaultProfiles();
        }

        public IReadOnlyList<SemanticTagProfile> AllProfiles
        {
            get { lock (_lock) { return _profiles.ToArray(); } }
        }

        public void RegisterOrUpdateProfile(SemanticTagProfile profile)
        {
            if (profile == null || string.IsNullOrWhiteSpace(profile.TagId)) return;
            lock (_lock)
            {
                int idx = _profiles.FindIndex(p =>
                    string.Equals(p.TagId, profile.TagId, StringComparison.OrdinalIgnoreCase) ||
                    (p.SlaveId > 0 && p.SlaveId == profile.SlaveId && p.RegisterAddress == profile.RegisterAddress));
                if (idx >= 0) _profiles[idx] = profile;
                else _profiles.Add(profile);
            }
        }

        public double? GetLastTrustedScaledValue(string tagId)
        {
            lock (_lock)
            {
                return _trustedValues.TryGetValue(tagId, out var entry) ? entry.ScaledValue : null;
            }
        }

        public IReadOnlyDictionary<string, (double ScaledValue, long UpdatedMonotonicUs)> GetTrustedSnapshots()
        {
            lock (_lock)
            {
                return new Dictionary<string, (double ScaledValue, long UpdatedMonotonicUs)>(_trustedValues);
            }
        }

        /// <summary>
        /// Giải mã khung Modbus RTU thành kết quả ngữ nghĩa + chất lượng 4 chiều.
        /// Nếu khung lỗi CRC, giữ nguyên giá trị tin cậy trước đó.
        /// </summary>
        public SemanticFrameEvaluation DecodeModbusRtuFrame(
            byte[]? rawFrame,
            bool isRequest,
            long nowMonotonicUs,
            bool isFromGatewayCache = false,
            CorrelationCertaintyState correlation = CorrelationCertaintyState.ContextTimeWindow,
            bool allowSwappedCrc = false)
        {
            var eval = new SemanticFrameEvaluation
            {
                IsRequest = isRequest,
                Quality = new DataQualityBadge
                {
                    FrameValidity = FrameValidityState.Valid,
                    Interpretability = InterpretabilityState.FullProfile,
                    Freshness = isFromGatewayCache ? FreshnessState.GatewayCachedUnknownAge : FreshnessState.LiveUpdated,
                    CorrelationCertainty = correlation
                }
            };

            if (rawFrame == null || rawFrame.Length < 4)
            {
                eval.Quality.FrameValidity = FrameValidityState.MalformedLength;
                eval.Quality.Interpretability = InterpretabilityState.RawOnly;
                eval.StructuralSummary = "Khung tin quá ngắn (< 4 bytes).";
                return eval;
            }

            eval.SlaveId = rawFrame[0];
            eval.FunctionCode = rawFrame[1];

            // Kiểm tra CRC-16 Modbus chuẩn (Low-High). Chỉ chấp nhận CRC đảo byte khi bật allowSwappedCrc.
            bool standardCrcOk = Crc16Utility.VerifyCRC16(rawFrame);
            bool swappedCrcOk = !standardCrcOk && allowSwappedCrc && Crc16Utility.VerifyCrc16Flexible(rawFrame);
            if (!standardCrcOk && !swappedCrcOk)
            {
                ushort calcCrc = Crc16Utility.CalculateCRC16(rawFrame, 0, rawFrame.Length - 2);
                ushort recvCrc = (ushort)(rawFrame[rawFrame.Length - 2] | (rawFrame[rawFrame.Length - 1] << 8));
                eval.Quality.FrameValidity = FrameValidityState.CrcError;
                eval.Quality.Interpretability = InterpretabilityState.RawOnly;
                eval.StructuralSummary = $"Sai CRC-16 (Nhận: 0x{recvCrc:X4}, Tính: 0x{calcCrc:X4}) — Không cập nhật giá trị kỹ thuật.";
                return eval;
            }
            if (swappedCrcOk)
            {
                eval.Quality.FrameValidity = FrameValidityState.ValidSwappedCrc;
            }

            lock (_lock)
            {
                // Request FC 03/04/06 (8 bytes)
                if (isRequest && rawFrame.Length >= 8 && (eval.FunctionCode == 0x03 || eval.FunctionCode == 0x04 || eval.FunctionCode == 0x06))
                {
                    ushort startAddr = (ushort)((rawFrame[2] << 8) | rawFrame[3]);
                    ushort qtyOrVal = (ushort)((rawFrame[4] << 8) | rawFrame[5]);
                    eval.StartAddress = startAddr;
                    eval.Quantity = eval.FunctionCode == 0x06 ? (ushort)1 : qtyOrVal;
                    _lastRequestedStartAddressBySlave[eval.SlaveId] = startAddr;

                    var profile = FindProfileInternal(eval.SlaveId, startAddr);
                    if (profile == null)
                    {
                        eval.Quality.Interpretability = InterpretabilityState.StructuralOnlyNoProfile;
                        eval.StructuralSummary = $"Request Slave #{eval.SlaveId} FC 0x{eval.FunctionCode:X2} Addr 0x{startAddr:X4} (Chưa có hồ sơ ngữ nghĩa).";
                    }
                    else
                    {
                        eval.StructuralSummary = $"Request [{profile.DeviceName}] {profile.DisplayName} (0x{startAddr:X4}).";
                        if (eval.FunctionCode == 0x06)
                        {
                            var tagVal = BuildTagValue(profile, qtyOrVal, eval.Quality);
                            eval.DecodedTags.Add(tagVal);
                            _trustedValues[profile.TagId] = (tagVal.ScaledValue, nowMonotonicUs);
                        }
                    }
                    return eval;
                }

                // Response FC 03/04: [Slave][FC][ByteCount][Data...][CRCL][CRCH]
                if (!isRequest && (eval.FunctionCode == 0x03 || eval.FunctionCode == 0x04) && rawFrame.Length >= 5)
                {
                    int byteCount = rawFrame[2];
                    if (rawFrame.Length < 3 + byteCount + 2 || byteCount % 2 != 0)
                    {
                        eval.Quality.FrameValidity = FrameValidityState.MalformedLength;
                        eval.Quality.Interpretability = InterpretabilityState.RawOnly;
                        eval.StructuralSummary = $"Độ dài byteCount={byteCount} không khớp chiều dài khung ({rawFrame.Length}B).";
                        return eval;
                    }

                    int wordCount = byteCount / 2;
                    eval.Quantity = (ushort)wordCount;
                    ushort baseAddr = _lastRequestedStartAddressBySlave.TryGetValue(eval.SlaveId, out ushort lastStart)
                        ? lastStart
                        : GuessDefaultStartAddress(eval.SlaveId, eval.FunctionCode);
                    eval.StartAddress = baseAddr;

                    bool anyMatched = false;
                    for (int w = 0; w < wordCount; w++)
                    {
                        ushort regAddr = (ushort)(baseAddr + w);
                        ushort rawWord = (ushort)((rawFrame[3 + w * 2] << 8) | rawFrame[4 + w * 2]);
                        var profile = FindProfileInternal(eval.SlaveId, regAddr);
                        if (profile != null)
                        {
                            anyMatched = true;
                            var tagVal = BuildTagValue(profile, rawWord, eval.Quality);
                            eval.DecodedTags.Add(tagVal);
                            _trustedValues[profile.TagId] = (tagVal.ScaledValue, nowMonotonicUs);
                        }
                    }

                    if (!anyMatched)
                    {
                        eval.Quality.Interpretability = InterpretabilityState.StructuralOnlyNoProfile;
                        eval.StructuralSummary = $"Response Slave #{eval.SlaveId} FC 0x{eval.FunctionCode:X2} (0x{baseAddr:X4}, {wordCount} word) — Giá trị thô, chưa có hồ sơ.";
                    }
                    else
                    {
                        eval.StructuralSummary = string.Join("; ", eval.DecodedTags.Select(t => $"{t.DisplayName} = {t.FormattedEngineeringValue}"));
                    }
                    return eval;
                }

                // Các mã hàm khác (bao gồm khung Exception 0x80+): chỉ giải mã cấu trúc, không gắn FullProfile khi chưa ánh xạ thanh ghi cụ thể
                eval.Quality.Interpretability = InterpretabilityState.StructuralOnlyNoProfile;
                eval.StructuralSummary = $"Modbus Slave #{eval.SlaveId} FC 0x{eval.FunctionCode:X2} ({rawFrame.Length} bytes) — Chỉ giải mã cấu trúc.";
                return eval;
            }
        }

        public string ExportToJson()
        {
            lock (_lock)
            {
                return JsonSerializer.Serialize(_profiles, new JsonSerializerOptions { WriteIndented = true });
            }
        }

        public int LoadFromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return 0;
            var loaded = JsonSerializer.Deserialize<List<SemanticTagProfile>>(json);
            if (loaded == null || loaded.Count == 0) return 0;

            lock (_lock)
            {
                _profiles.Clear();
                _profiles.AddRange(loaded);
                return _profiles.Count;
            }
        }

        private SemanticTagProfile? FindProfileInternal(byte slaveId, ushort regAddr)
        {
            return _profiles.FirstOrDefault(p => p.SlaveId == slaveId && p.RegisterAddress == regAddr);
        }

        private static ushort GuessDefaultStartAddress(byte slaveId, byte fc)
        {
            if (slaveId == 2 && fc == 0x03) return 0x2103; // VFD Output Freq
            return 0x0000;
        }

        private static SemanticTagValue BuildTagValue(SemanticTagProfile profile, ushort rawWord, DataQualityBadge frameQuality)
        {
            long rawVal = profile.IsSigned ? (short)rawWord : rawWord;
            double scaled = Math.Round(rawVal * profile.Scale + profile.Offset, 3);
            return new SemanticTagValue
            {
                TagId = profile.TagId,
                DisplayName = profile.DisplayName,
                Role = profile.Role,
                DeviceName = profile.DeviceName,
                SourceAddress = profile.SourceAddress,
                PlcIntermediateAddress = profile.PlcIntermediateAddress,
                RawValue = rawVal,
                ScaledValue = scaled,
                Unit = profile.Unit,
                ReferenceSource = profile.ReferenceSource,
                ProfileVersion = profile.ProfileVersion,
                Quality = new DataQualityBadge
                {
                    FrameValidity = frameQuality.FrameValidity,
                    Interpretability = InterpretabilityState.FullProfile,
                    Freshness = frameQuality.Freshness,
                    CorrelationCertainty = frameQuality.CorrelationCertainty
                }
            };
        }

        private void LoadDefaultProfiles()
        {
            _profiles.Clear();

            // 1. Hồ sơ biến tần Delta VFD-EL (Slave 2 — Thiết bị vận hành chính trên bus RS-485)
            _profiles.AddRange(new[]
            {
                new SemanticTagProfile
                {
                    TagId = "VFD_CMD_WORD",
                    DisplayName = "Lệnh chạy/dừng/chiều biến tần (CMD)",
                    Role = "Command",
                    DeviceName = "Biến tần Delta VFD-EL (Slave 2)",
                    SlaveId = 2,
                    RegisterAddress = 0x2000,
                    SourceAddress = "0x2000",
                    PlcIntermediateAddress = "M4564..M4566 (PLC Ladder)",
                    DataType = "UInt16 (Bitfield)",
                    Scale = 1.0,
                    Unit = "",
                    ValidRangeText = "0x0001 Stop, 0x0012 Run FWD, 0x0022 Run REV",
                    ReferenceSource = "Delta VFD-EL User Manual Ch.4 §3.5 p.4-79 & Manual/RTU_VFD.md"
                },
                new SemanticTagProfile
                {
                    TagId = "VFD_FREQ_CMD",
                    DisplayName = "Tần số đặt mong muốn (F-cmd)",
                    Role = "Setpoint",
                    DeviceName = "Biến tần Delta VFD-EL (Slave 2)",
                    SlaveId = 2,
                    RegisterAddress = 0x2001,
                    SourceAddress = "0x2001",
                    PlcIntermediateAddress = "D821 / D781",
                    DataType = "UInt16",
                    Scale = 0.01,
                    Unit = "Hz",
                    ValidRangeText = "0.00 – 60.00 Hz (raw 0..6000)",
                    ReferenceSource = "Delta VFD-EL User Manual Ch.4 §3.5 p.4-79 & Mapping_List.xlsx (D781/D821)"
                },
                new SemanticTagProfile
                {
                    TagId = "VFD_ERR_CODE",
                    DisplayName = "Mã lỗi biến tần hiện tại (ERR)",
                    Role = "ErrorCode",
                    DeviceName = "Biến tần Delta VFD-EL (Slave 2)",
                    SlaveId = 2,
                    RegisterAddress = 0x2100,
                    SourceAddress = "0x2100",
                    PlcIntermediateAddress = "D779",
                    DataType = "UInt16",
                    Scale = 1.0,
                    Unit = "",
                    ValidRangeText = "0 = Không lỗi, 1 = oc, 2 = ov, 3 = oH1",
                    ReferenceSource = "Delta VFD-EL User Manual Ch.4 §3.5 p.4-80 & Mapping_List.xlsx (D779)"
                },
                new SemanticTagProfile
                {
                    TagId = "VFD_STATUS_WORD",
                    DisplayName = "Từ trạng thái biến tần (STA)",
                    Role = "Status",
                    DeviceName = "Biến tần Delta VFD-EL (Slave 2)",
                    SlaveId = 2,
                    RegisterAddress = 0x2101,
                    SourceAddress = "0x2101",
                    PlcIntermediateAddress = "D780",
                    DataType = "UInt16 (Bitfield)",
                    Scale = 1.0,
                    Unit = "",
                    ValidRangeText = "Bit0-1: Run/Stop, Bit3-4: FWD/REV",
                    ReferenceSource = "Delta VFD-EL User Manual Ch.4 §3.5 p.4-80 & Mapping_List.xlsx (D780)"
                },
                new SemanticTagProfile
                {
                    TagId = "VFD_FREQ_SET_MON",
                    DisplayName = "Tần số lệnh đang áp dụng (F)",
                    Role = "Setpoint",
                    DeviceName = "Biến tần Delta VFD-EL (Slave 2)",
                    SlaveId = 2,
                    RegisterAddress = 0x2102,
                    SourceAddress = "0x2102",
                    PlcIntermediateAddress = "D781",
                    DataType = "UInt16",
                    Scale = 0.01,
                    Unit = "Hz",
                    ValidRangeText = "0.00 – 60.00 Hz",
                    ReferenceSource = "Delta VFD-EL User Manual Ch.4 §3.5 p.4-80 & Mapping_List.xlsx (D781)"
                },
                new SemanticTagProfile
                {
                    TagId = "VFD_FREQ_OUT",
                    DisplayName = "Tần số ngõ ra thực tế tới động cơ (H)",
                    Role = "Actual",
                    DeviceName = "Biến tần Delta VFD-EL (Slave 2)",
                    SlaveId = 2,
                    RegisterAddress = 0x2103,
                    SourceAddress = "0x2103",
                    PlcIntermediateAddress = "D782",
                    DataType = "UInt16",
                    Scale = 0.01,
                    Unit = "Hz",
                    ValidRangeText = "0.00 – 60.00 Hz (raw 1740 -> 17.40 Hz)",
                    ReferenceSource = "Delta VFD-EL User Manual Ch.4 §3.5 p.4-80 & Mapping_List.xlsx (D782)"
                },
                new SemanticTagProfile
                {
                    TagId = "VFD_CURRENT_OUT",
                    DisplayName = "Dòng điện ngõ ra động cơ (A)",
                    Role = "Actual",
                    DeviceName = "Biến tần Delta VFD-EL (Slave 2)",
                    SlaveId = 2,
                    RegisterAddress = 0x2104,
                    SourceAddress = "0x2104",
                    PlcIntermediateAddress = "D783",
                    DataType = "UInt16",
                    Scale = 0.1,
                    Unit = "A",
                    ValidRangeText = "0.0 – 15.0 A (VFD raw × 0.1 A; PLC D783 × 0.01 A)",
                    ReferenceSource = "Delta VFD-EL User Manual Ch.4 §3.5 p.4-80 & Mapping_List.xlsx (D783)"
                },
                new SemanticTagProfile
                {
                    TagId = "VFD_DC_BUS_VOLT",
                    DisplayName = "Điện áp DC-BUS (U)",
                    Role = "Actual",
                    DeviceName = "Biến tần Delta VFD-EL (Slave 2)",
                    SlaveId = 2,
                    RegisterAddress = 0x2108,
                    SourceAddress = "0x2108",
                    PlcIntermediateAddress = "—",
                    DataType = "UInt16",
                    Scale = 0.1,
                    Unit = "V",
                    ValidRangeText = "0.0 – 450.0 V",
                    ReferenceSource = "Delta VFD-EL User Manual Ch.4 §3.5 p.4-81"
                }
            });

            // 2. Hồ sơ vùng nhớ giao tiếp PLC Mitsubishi FX5U (SLMP 3E Binary)
            _profiles.AddRange(new[]
            {
                new SemanticTagProfile
                {
                    TagId = "PLC_SYSTEM_STATE",
                    DisplayName = "Trạng thái vận hành hệ thống (SystemState)",
                    Role = "Status",
                    DeviceName = "PLC Mitsubishi FX5U (:5007)",
                    SlaveId = 0,
                    RegisterAddress = 750,
                    SourceAddress = "D750",
                    PlcIntermediateAddress = "D750",
                    DataType = "UInt16 (Enum)",
                    Scale = 1.0,
                    Unit = "",
                    ValidRangeText = "0=Manual, 1=Home&Manual, 2=Auto, 3=Auto&Home, 4=Running, 5=Error",
                    ReferenceSource = "Mapping_List.xlsx Sheet 'Interface' (D750)"
                },
                new SemanticTagProfile
                {
                    TagId = "PLC_BARCODE_TRIGGER_REQ",
                    DisplayName = "Yêu cầu quét mã vạch từ PLC (D751)",
                    Role = "Command",
                    DeviceName = "PLC Mitsubishi FX5U (:5007)",
                    SlaveId = 0,
                    RegisterAddress = 751,
                    SourceAddress = "D751",
                    PlcIntermediateAddress = "D751",
                    DataType = "UInt16",
                    Scale = 1.0,
                    Unit = "",
                    ValidRangeText = "0 = None, 1 = Rq Trigger Barcode",
                    ReferenceSource = "Mapping_List.xlsx Sheet 'Interface' (D751)"
                },
                new SemanticTagProfile
                {
                    TagId = "PLC_HOLD_TIME_CONFIG",
                    DisplayName = "Thời gian giữ cờ lệnh/kết quả (D2500)",
                    Role = "Setpoint",
                    DeviceName = "PLC Mitsubishi FX5U (:5007)",
                    SlaveId = 0,
                    RegisterAddress = 2500,
                    SourceAddress = "D2500",
                    PlcIntermediateAddress = "D2500",
                    DataType = "UInt16",
                    Scale = 1.0,
                    Unit = "ms",
                    ValidRangeText = "100 – 5000 ms (0 -> mặc định 500 ms)",
                    ReferenceSource = "Mapping_List.xlsx Sheet 'Interface' (D2500)"
                }
            });
        }
    }
}
