using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Mô tả một thanh ghi (register) trong bản đồ địa chỉ của một thiết bị Modbus cụ thể.
    /// Dùng để quy đổi giá trị thô (raw) sang giá trị kỹ thuật có đơn vị (VD: 1740 × 0.01 = 17.40 Hz).
    /// </summary>
    public sealed class ModbusRegisterInfo
    {
        /// <summary>Địa chỉ thanh ghi dạng Modbus (0..65535).</summary>
        public ushort Address { get; init; }

        /// <summary>Tên thông số (VD: "H - Tần số ngõ ra thực tế tới động cơ").</summary>
        public string Name { get; init; } = string.Empty;

        /// <summary>Đơn vị kỹ thuật (VD: "°C", "Hz", "A", "%"). Rỗng nếu là giá trị rời rạc/lệnh.</summary>
        public string Unit { get; init; } = string.Empty;

        /// <summary>Hệ số quy đổi: Giá trị kỹ thuật = Raw × Scale.</summary>
        public double Scale { get; init; } = 1.0;

        /// <summary>
        /// Phân loại ngữ nghĩa giá trị phục vụ hiển thị:
        /// "Numeric" — giá trị đo lường có quy đổi (mặc định);
        /// "Command" — lệnh điều khiển rời rạc (VD: Delta 0x2000);
        /// "ErrorCode" — mã lỗi hiện tại (VD: Delta 0x2100);
        /// "StatusWord" — từ trạng thái bit-field (VD: Delta 0x2101).
        /// </summary>
        public string ValueKind { get; init; } = "Numeric";

        /// <summary>
        /// Số chữ số thập phân khi hiển thị. Nếu &lt; 0 thì tự suy ra từ <see cref="Scale"/>.
        /// Dùng cho các giá trị cố định 1 chữ số (VD: nhiệt độ 30 → "30.0 °C") khi Scale = 1.0.
        /// </summary>
        public int Decimals { get; init; } = -1;

        /// <summary>true nếu thanh ghi mang giá trị Signed 16-bit (bù hai), false nếu Unsigned.</summary>
        public bool IsSigned { get; init; } = true;

        /// <summary>Quyền truy cập (VD: "Read-only (0x04)", "Read/Write (0x03 / 0x06)").</summary>
        public string Access { get; init; } = string.Empty;

        /// <summary>Ghi chú bổ sung / chú giải giáo trình.</summary>
        public string Note { get; init; } = string.Empty;

        /// <summary>Giá trị thô dạng số nguyên (đã áp dụng Signed nếu cần).</summary>
        public static int DecodeRaw(ushort raw, bool isSigned)
        {
            if (!isSigned) return raw;
            return (ushort)raw >= 0x8000 ? (short)raw : raw;
        }

        /// <summary>
        /// Định dạng giá trị kỹ thuật kèm đơn vị.
        /// Quy tắc: quyết định số thập phân dựa trên việc hệ số chia có phải là
        /// mũ của 10 thuần (0.1 → 1 chữ số, 0.01 → 2 chữ số, 0.001 → 3 chữ số).
        /// Nhờ vậy 0.1 hiển thị "30.0 °C" chứ không phải "3.00 °C".
        /// </summary>
        public string FormatEngineering(int rawValue)
        {
            double eng = rawValue * Scale;

            int decimals = Decimals >= 0 ? Decimals : DecimalPlacesOfScale();
            string number = eng.ToString("F" + decimals, CultureInfo.InvariantCulture);

            return string.IsNullOrEmpty(Unit) ? number : $"{number} {Unit}";
        }

        /// <summary>Số chữ số thập phân quy đổi, suy ra từ hệ số Scale (1 → 0, 0.1 → 1, 0.01 → 2).</summary>
        private int DecimalPlacesOfScale()
        {
            if (Scale == 0) return 0;
            if (Scale == 1.0) return 0;

            // Chuỗi hệ số dạng thập phân: "0.1" → 1, "0.01" → 2, "0.001" → 3
            string s = Scale.ToString("0.###############", CultureInfo.InvariantCulture);
            int dot = s.IndexOf('.');
            return dot < 0 ? 0 : s.Length - dot - 1;
        }
    }

    /// <summary>
    /// Hồ sơ thiết bị Modbus RTU: gom danh tính thiết bị + bảng địa chỉ thanh ghi để giải mã sâu.
    /// Áp dụng cho biến tần Delta VFD-EL (Slave ID 2).
    /// </summary>
    public sealed class ModbusDeviceProfile
    {
        /// <summary>Địa chỉ Slave ID của thiết bị trên bus.</summary>
        public byte SlaveId { get; init; }

        /// <summary>Tên thiết bị hiển thị trên giao diện.</summary>
        public string DeviceName { get; init; } = string.Empty;

        /// <summary>Nhà sản xuất.</summary>
        public string Vendor { get; init; } = string.Empty;

        /// <summary>Bảng địa chỉ thanh ghi của thiết bị.</summary>
        public IReadOnlyList<ModbusRegisterInfo> Registers { get; init; } = Array.Empty<ModbusRegisterInfo>();

        /// <summary>Tra cứu chính xác theo địa chỉ.</summary>
        public ModbusRegisterInfo? FindRegister(ushort address)
        {
            for (int i = 0; i < Registers.Count; i++)
            {
                if (Registers[i].Address == address) return Registers[i];
            }
            return null;
        }

        /// <summary>
        /// Tra cứu gần nhất: nếu địa chỉ lệch khỏi bản đồ (thiết bị dùng bộ nhớ mở rộng),
        /// trả về thanh ghi có khoảng cách nhỏ nhất kèm khoảng lệch để cảnh báo.
        /// </summary>
        public (ModbusRegisterInfo Register, int Delta)? FindNearestRegister(ushort address)
        {
            ModbusRegisterInfo? best = null;
            int bestDelta = int.MaxValue;

            for (int i = 0; i < Registers.Count; i++)
            {
                int delta = Math.Abs(Registers[i].Address - (int)address);
                if (delta < bestDelta)
                {
                    bestDelta = delta;
                    best = Registers[i];
                }
            }

            return best == null ? null : (best, bestDelta);
        }

        /// <summary>Chuỗi mô tả ngắn cho tooltip.</summary>
        public string Describe()
        {
            return $"{DeviceName} (Slave ID {SlaveId} - {Vendor}) - {Registers.Count} thanh ghi đã lập bản đồ";
        }
    }

    /// <summary>
    /// Kho đăng ký hồ sơ thiết bị + hàm tự nhận diện thiết bị theo Slave ID.
    /// Nguồn dữ liệu: Manual/Delta-VFD-EL-Series-Users-Manual.pdf và Manual/RTU_VFD.md.
    /// </summary>
    public static class ModbusDeviceRegistry
    {
        /// <summary>Biến tần Delta VFD — Slave ID 2.</summary>
        public static readonly ModbusDeviceProfile DeltaVfd = new()
        {
            SlaveId = 2,
            DeviceName = "Biến tần Delta VFD",
            Vendor = "Delta",
            Registers = new List<ModbusRegisterInfo>
            {
                // ─── Bản đồ theo manual gốc Delta VFD-EL (Chương 4 §3.5 Address list, Rev 2016/03) ───
                // Đối chiếu: Manual/Delta-VFD-EL-Series-Users-Manual.pdf, trang 4-79…4-81.
                // Ladder PLC thực tế: ADPRW K2 H3 H2103 K1 D50 → D50 = tần số ngõ ra (raw × 0.01 = Hz).

                new()
                {
                    Address = 0x0107, Name = "Pr.01.07 - Giới hạn trên tần số ngõ ra",
                    Unit = "Hz", Scale = 0.01, IsSigned = false,
                    Access = "Read/Write (FC 0x03 / 0x06)",
                    Note = "Tham số giới hạn tần số cấp cho động cơ theo manual Delta."
                },
                new()
                {
                    Address = 0x0109, Name = "Pr.01.09 - Thời gian tăng tốc 1 (Accl1)",
                    Unit = "s", Scale = 0.1, IsSigned = false,
                    Access = "Read/Write (FC 0x03 / 0x06)",
                    Note = "Thời gian tăng tốc mặc định của biến tần (raw 25 → 2.5 s)."
                },
                new()
                {
                    Address = 0x010A, Name = "Pr.01.10 - Thời gian giảm tốc 1 (DeAccl1)",
                    Unit = "s", Scale = 0.1, IsSigned = false,
                    Access = "Read/Write (FC 0x03 / 0x06)",
                    Note = "Thời gian giảm tốc mặc định của biến tần (raw 15 → 1.5 s)."
                },
                new()
                {
                    Address = 0x010D, Name = "Pr.01.13 - Thời gian tăng tốc JOG",
                    Unit = "s", Scale = 0.1, IsSigned = false,
                    Access = "Read/Write (FC 0x03 / 0x06)",
                    Note = "Thời gian tăng tốc ở chế độ JOG (raw 8 → 0.8 s)."
                },
                new()
                {
                    Address = 0x010E, Name = "Pr.01.14 - Thời gian giảm tốc JOG",
                    Unit = "s", Scale = 0.1, IsSigned = false,
                    Access = "Read/Write (FC 0x03 / 0x06)",
                    Note = "Thời gian giảm tốc ở chế độ JOG (raw 12 → 1.2 s)."
                },
                new()
                {
                    Address = 0x010F, Name = "Pr.01.15 - Tần số chạy JOG",
                    Unit = "Hz", Scale = 0.01, IsSigned = false,
                    Access = "Read/Write (FC 0x03 / 0x06)",
                    Note = "Tần số tham chiếu JOG (raw 650 → 6.50 Hz)."
                },

                // ─── Nhóm lệnh (Write-only 2000H–2002H) ───
                new()
                {
                    Address = 0x2000, Name = "CMD - Lệnh điều khiển (chạy/dừng/đổi chiều)",
                    Unit = "", Scale = 1.0, IsSigned = false,
                    ValueKind = "Command",
                    Access = "Write-only (FC 0x06)",
                    Note = "Theo manual VFD-EL: Bit0–1 = 01 Stop / 10 Run / 11 Jog+Run; Bit4–5 = 01 FWD / 10 REV. " +
                           "Ví dụ: 0x0012 = Run thuận, 0x0022 = Run nghịch, 0x0001 = Stop."
                },
                new()
                {
                    Address = 0x2001, Name = "F-cmd - Tần số cài đặt do Master đặt",
                    Unit = "Hz", Scale = 0.01, IsSigned = false,
                    Access = "Read/Write (FC 0x03 / 0x06)",
                    Note = "Giá trị thô 5000 (0x1388) → 50.00 Hz. Tốc độ mong muốn do Master đặt."
                },
                new()
                {
                    Address = 0x2002, Name = "RST - Lệnh lỗi ngoài / Reset",
                    Unit = "", Scale = 1.0, IsSigned = false,
                    ValueKind = "Command",
                    Access = "Write-only (FC 0x06)",
                    Note = "Bit0 = 1: EF (lỗi ngoài) bật; Bit1 = 1: Reset lỗi."
                },

                // ─── Nhóm giám sát trạng thái (Read-only 2100H–210AH, 2116H–2117H) ───
                new()
                {
                    Address = 0x2100, Name = "ERR - Mã lỗi hiện tại",
                    Unit = "", Scale = 1.0, IsSigned = false,
                    ValueKind = "ErrorCode",
                    Access = "Read-only (FC 0x03)",
                    Note = "0 = không lỗi; 1 = oc (quá dòng); 2 = ov (quá áp); 3 = oH1 (IGBT quá nhiệt); " +
                           "5/6/7 = oL/oL1/oL2 (quá tải); 8 = EF; 12 = GFF; 14 = PHL (mất pha)."
                },
                new()
                {
                    Address = 0x2101, Name = "STA - Trạng thái chạy của biến tần",
                    Unit = "", Scale = 1.0, IsSigned = false,
                    ValueKind = "StatusWord",
                    Access = "Read-only (FC 0x03)",
                    Note = "Bit0–1: trạng thái dừng/đang chạy; Bit2: JOG; Bit3–4: chiều chạy FWD/REV; " +
                           "Bit8/9: nguồn lệnh tần số (communication/analog)."
                },
                new()
                {
                    Address = 0x2102, Name = "F - Tần số lệnh đang áp dụng",
                    Unit = "Hz", Scale = 0.01, IsSigned = false,
                    Access = "Read-only (FC 0x03)",
                    Note = "Tần số lệnh (F trên keypad) đang áp dụng. Thô 6000 (0x1770) → 60.00 Hz."
                },
                new()
                {
                    Address = 0x2103, Name = "H - Tần số ngõ ra thực tế tới động cơ",
                    Unit = "Hz", Scale = 0.01, IsSigned = false,
                    Access = "Read-only (FC 0x03)",
                    Note = "Tần số ngõ ra thực tế (chữ H trên keypad — Output frequency). " +
                           "Ladder: ADPRW K2 H3 H2103 K1 D50 → D50 thô 1740 → 17.40 Hz."
                },
                new()
                {
                    Address = 0x2104, Name = "A - Dòng điện ngõ ra",
                    Unit = "A", Scale = 0.1, IsSigned = false,
                    Access = "Read-only (FC 0x03)",
                    Note = "Dòng điện ngõ ra — chỉ số quá tải. Vượt định mức danh định → cảnh báo Overload."
                },
                new()
                {
                    Address = 0x2105, Name = "RES - Địa chỉ dành riêng",
                    Unit = "", Scale = 1.0, IsSigned = false,
                    Access = "Read-only (FC 0x03)",
                    Note = "Địa chỉ dành riêng theo manual VFD-EL — không mang ý nghĩa đo lường."
                },
                new()
                {
                    Address = 0x2106, Name = "PID - Tín hiệu analog phản hồi",
                    Unit = "", Scale = 1.0, IsSigned = false,
                    Access = "Read-only (FC 0x03)",
                    Note = "Hiển thị tín hiệu analog ngõ vào PID từ terminal (AVI/ACI)."
                },
                new()
                {
                    Address = 0x2107, Name = "RES - Địa chỉ dành riêng",
                    Unit = "", Scale = 1.0, IsSigned = false,
                    Access = "Read-only (FC 0x03)",
                    Note = "Địa chỉ dành riêng theo manual VFD-EL — không mang ý nghĩa đo lường."
                },
                new()
                {
                    Address = 0x2108, Name = "U - Điện áp đường một chiều (DC-BUS)",
                    Unit = "V", Scale = 0.1, IsSigned = false,
                    Access = "Read-only (FC 0x03)",
                    Note = "Điện áp ngã một chiều (U trên keypad) — cao bất thường = tụ hỏng/quá kích."
                },
                new()
                {
                    Address = 0x2109, Name = "E - Điện áp ngõ ra",
                    Unit = "V", Scale = 0.1, IsSigned = false,
                    Access = "Read-only (FC 0x03)",
                    Note = "Điện áp ngõ ra (E trên keypad) — theo dõi sụt áp đầu ra, tải quá nặng."
                },
                new()
                {
                    Address = 0x210A, Name = "T-IGBT - Nhiệt độ mô-đun IGBT",
                    Unit = "°C", Scale = 1.0, IsSigned = false,
                    Access = "Read-only (FC 0x03)",
                    Note = "Nhiệt độ mô-đun công suất IGBT. Nếu giá trị lệch ×10 với thực tế chỉnh Scale = 0.1."
                },
                new()
                {
                    Address = 0x2116, Name = "UDL - Hiển thị theo Pr.00.04 (word thấp)",
                    Unit = "", Scale = 1.0, IsSigned = false,
                    Access = "Read-only (FC 0x03)",
                    Note = "Hiển thị theo tham số Pr.00.04 (do người dùng chọn)."
                },
                new()
                {
                    Address = 0x2117, Name = "UDH - Hiển thị theo Pr.00.04 (word cao)",
                    Unit = "", Scale = 1.0, IsSigned = false,
                    Access = "Read-only (FC 0x03)",
                    Note = "Byte cao = số lẻ thập phân của 0x2116; byte thấp = ký tự hiển thị Pr.00.04."
                }
            }
        };

        /// <summary>Danh sách toàn bộ hồ sơ thiết bị đã biết.</summary>
        public static IReadOnlyList<ModbusDeviceProfile> All { get; } = new List<ModbusDeviceProfile>
        {
            DeltaVfd
        };

        /// <summary>
        /// Tự nhận diện hồ sơ thiết bị theo Slave ID truyền trên bus (Slave 2 → Delta VFD).
        /// Không nhận diện được trả về null.
        /// </summary>
        public static ModbusDeviceProfile? Resolve(byte slaveId)
        {
            return All.FirstOrDefault(p => p.SlaveId == slaveId);
        }

        /// <summary>Mô tả thiết bị dạng text (dùng khi không tra được hồ sơ cụ thể).</summary>
        public static string DescribeUnknown(byte slaveId)
        {
            return slaveId == 0
                ? "Broadcast (toàn mạng - không có phản hồi)"
                : $"Trạm #{slaveId} (thiết bị chưa có trong bản đồ)";
        }
    }
}
