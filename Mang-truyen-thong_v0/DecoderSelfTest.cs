using System;
using System.Linq;
using System.Text;
using MangTruyenThong.Models;
using MangTruyenThong.Services;
using MangTruyenThong.Utils;

namespace MangTruyenThong
{
    /// <summary>
    /// Bộ kiểm chứng (verification harness) cho ModbusDeepAnalyzer.
    /// Chạy độc lập để đối chiếu kết quả giải mã với các ví dụ trong
    /// Manual/RTU_TK4S.md và Manual/RTU_VFD.md.
    /// </summary>
    public static class DecoderSelfTest
    {
        private static int _pass;
        private static int _fail;

        public static int RunAll()
        {
            _pass = 0; _fail = 0;
            var sb = new StringBuilder();
            sb.AppendLine("══════════════════════════════════════════════════════════════");
            sb.AppendLine("   KIỂM CHỨNG BỘ GIẢI MÃ SÂU (ModbusDeepAnalyzer)");
            sb.AppendLine("   Nguồn: Manual/RTU_VFD.md · Delta-VFD-EL-Series-Users-Manual.pdf");
            sb.AppendLine("══════════════════════════════════════════════════════════════");

            Test3_VfdRequest(sb);
            Test4_VfdResponse(sb);
            Test5_Exception(sb);
            Test6_CrcMismatch(sb);
            Test7_VfdControlCommand(sb);
            Test8_Melsec(sb);
            Test9_Unknown(sb);
            Test10_CrcSwapped(sb);

            sb.AppendLine("══════════════════════════════════════════════════════════════");
            sb.AppendLine($"   KẾT QUẢ:  {_pass} PASS  /  {_fail} FAIL");
            sb.AppendLine("══════════════════════════════════════════════════════════════");

            Console.WriteLine(sb.ToString());
            return _fail == 0 ? 0 : 1;
        }

        private static void Check(StringBuilder sb, string name, bool ok, string detail)
        {
            if (ok) { _pass++; sb.AppendLine($"  [PASS] {name}"); }
            else { _fail++; sb.AppendLine($"  [FAIL] {name} → {detail}"); }
        }

        private static byte[] Frame(params int[] b) => Array.ConvertAll(b, x => (byte)x);

        // Khung hợp lệ kèm CRC chuẩn Modbus (Low trước, High sau)
        private static byte[] WithCrc(params int[] payload)
        {
            var data = Frame(payload);
            ushort crc = Crc16Utility.CalculateCRC16(data, 0, data.Length);
            return System.Linq.Enumerable.Concat(data, Frame(crc & 0xFF, crc >> 8)).ToArray();        }

        // ---------------------------------------------------------------
        // 3. Delta VFD — Yêu cầu đọc Output Frequency 0x2103 (manual VFD-EL §3.5; ladder: ADPRW K2 H3 H2103 K1 D50)
        // ---------------------------------------------------------------
        private static void Test3_VfdRequest(StringBuilder sb)
        {
            sb.AppendLine();
            sb.AppendLine("── [3] Delta VFD — Yêu cầu đọc tần số ngõ ra 0x2103 (ladder ADPRW K2 H3 H2103 K1 D50) ──");
            var f = WithCrc(0x02, 0x03, 0x21, 0x03, 0x00, 0x01);
            var a = ModbusDeepAnalyzer.Shared.Analyze(f, "Tx", NetworkProtocolType.RS485);

            Check(sb, "Slave ID = 2", a.SlaveId == 2, $"got {a.SlaveId}");
            Check(sb, "Function Code = 0x03 (Holding)", a.FunctionCode == 0x03, $"got 0x{a.FunctionCode:X2}");
            Check(sb, "Địa chỉ = 0x2103 (8451)", a.StartAddress == 0x2103, $"got 0x{a.StartAddress:X4}");
            Check(sb, "Nhận diện thiết bị Delta VFD", a.Device?.Vendor == "Delta", "device null");

            var addrField = Find(a, "Địa chỉ thanh ghi bắt đầu");
            Check(sb, "Tra cứu tên 'Tần số ngõ ra thực tế'",
                addrField != null && addrField.Note.Contains("Tần số ngõ ra"),
                addrField?.Note ?? "null");
        }

        // ---------------------------------------------------------------
        // 4. Delta VFD — Phản hồi raw 1740 @0x2103 → 17.40 Hz (manual VFD-EL: unit 0.01 Hz)
        // ---------------------------------------------------------------
        private static void Test4_VfdResponse(StringBuilder sb)
        {
            sb.AppendLine();
            sb.AppendLine("── [4] Delta VFD — Phản hồi Fout 0x2103: thô 1740 → 17.40 Hz ──");
            var req = WithCrc(0x02, 0x03, 0x21, 0x03, 0x00, 0x01);
            ModbusDeepAnalyzer.Shared.Analyze(req, "Tx", NetworkProtocolType.RS485);

            var f = WithCrc(0x02, 0x03, 0x02, 0x06, 0xC4);
            var a = ModbusDeepAnalyzer.Shared.Analyze(f, "Rx", NetworkProtocolType.RS485);

            Check(sb, "CRC hợp lệ", a.IsValid, "CRC fail");
            Check(sb, "Ghép địa chỉ 0x2103 từ lệnh hỏi", a.StartAddress == 0x2103, $"got 0x{a.StartAddress:X4}");

            var reg = FirstRegisterField(a);
            Check(sb, "Quy đổi thô 1740 → 17.40 Hz",
                reg != null && reg.Engineering.Contains("17.40") && reg.Engineering.Contains("Hz"),
                reg?.Engineering ?? "null");
            Check(sb, "Ghi chú chứa đơn vị Hz", reg != null && reg.Note.Contains("Hz"), reg?.Note ?? "null");
        }

        // ---------------------------------------------------------------
        // 5. Exception Response (FC 0x84 → Illegal Data Address 0x02)
        // ---------------------------------------------------------------
        private static void Test5_Exception(StringBuilder sb)
        {
            sb.AppendLine();
            sb.AppendLine("── [5] Exception Response 0x84 — Illegal Data Address (0x02) ──");
            var f = WithCrc(0x01, 0x84, 0x02);
            var a = ModbusDeepAnalyzer.Shared.Analyze(f, "Rx", NetworkProtocolType.RS485);

            Check(sb, "Nhận diện Exception Response", a.IsException, "IsException=false");
            Check(sb, "Exception Code = 0x02", a.ExceptionCode == 0x02, $"got 0x{a.ExceptionCode:X2}");
            Check(sb, "Trạng thái hiển thị là lỗi", !a.IsValid, "IsValid=true");
            Check(sb, "Chẩn đoán giải mã đúng mã lỗi",
                a.ErrorDiagnostic.Contains("Illegal Data Address"), a.ErrorDiagnostic);
            Check(sb, "Chẩn đoán có gợi ý nguyên nhân",
                a.ErrorDiagnostic.Contains("GỢI Ý"), a.ErrorDiagnostic);
            Check(sb, "Exception Code hiển thị trong bảng trường",
                Find(a, "Mã lỗi (Exception Code)") != null, "thiếu field Exception");
        }

        // ---------------------------------------------------------------
        // 6. CRC sai — phải chỉ ra đúng byte lệch
        // ---------------------------------------------------------------
        private static void Test6_CrcMismatch(StringBuilder sb)
        {
            sb.AppendLine();
            sb.AppendLine("── [6] Lỗi CRC — nhận vs tính toán ──");
            var f = WithCrc(0x01, 0x04, 0x03, 0xE8, 0x00, 0x01);
            f[f.Length - 1] ^= 0xFF; // làm hỏng byte CRC cao

            var a = ModbusDeepAnalyzer.Shared.Analyze(f, "Tx", NetworkProtocolType.RS485);

            Check(sb, "Phát hiện CRC không hợp lệ", !a.IsValid, "IsValid=true");
            Check(sb, "Xác định đúng vị trí byte CRC lệch",
                a.CrcMismatchByteIndex == f.Length - 1,
                $"got {a.CrcMismatchByteIndex}, expect {f.Length - 1}");
            Check(sb, "Chẩn đoán CRC nêu rõ giá trị nhận/tính toán",
                a.CrcDiagnostic.Contains("KHÔNG HỢP LỆ") && a.CrcDiagnostic.Contains("0x"),
                a.CrcDiagnostic);
            Check(sb, "Tóm tắt ghi rõ lỗi CRC",
                a.ErrorDiagnostic.Contains("LỖI CRC-16"), a.ErrorDiagnostic);
            Check(sb, "Trường CRC được đánh dấu IsError",
                a.Fields.Any(f2 => f2.IsError), "không field nào IsError");
        }

        // ---------------------------------------------------------------
        // 7. VFD — Ghi lệnh điều khiển 0x2000 = 0x0012 (Run + FWD — chạy thuận, manual VFD-EL)
        // ---------------------------------------------------------------
        private static void Test7_VfdControlCommand(StringBuilder sb)
        {
            sb.AppendLine();
            sb.AppendLine("── [7] Delta VFD — Ghi lệnh điều khiển 0x2000 = 0x0012 (Run + FWD = chạy thuận) ──");
            var f = WithCrc(0x02, 0x06, 0x20, 0x00, 0x00, 0x12);
            var a = ModbusDeepAnalyzer.Shared.Analyze(f, "Tx", NetworkProtocolType.RS485);

            Check(sb, "Function Code = 0x06", a.FunctionCode == 0x06, $"got 0x{a.FunctionCode:X2}");
            Check(sb, "Phân loại Request (ghi)", a.IsRequest, "IsRequest=false");
            Check(sb, "Địa chỉ = 0x2000", a.StartAddress == 0x2000, $"got 0x{a.StartAddress:X4}");

            var valField = Find(a, "Giá trị ghi");
            Check(sb, "Dịch mã lệnh thành 'chạy thuận'",
                valField != null && valField.Engineering.Contains("chạy thuận") && valField.Engineering.Contains("Run"),
                valField?.Engineering ?? "null");
            Check(sb, "Tra cứu đúng tên lệnh điều khiển",
                valField != null && valField.Note.Contains("Lệnh điều khiển"),
                valField?.Note ?? "null");
            Check(sb, "Tóm tắt chứa nghĩa lệnh",
                a.FrameSummary.Contains("chạy thuận"), a.FrameSummary);
        }

        // ---------------------------------------------------------------
        // 8. MELSEC FX (RS-422) — tự nhận diện, không nhầm sang Modbus
        // ---------------------------------------------------------------
        private static void Test8_Melsec(StringBuilder sb)
        {
            sb.AppendLine();
            sb.AppendLine("── [8] RS-422 MELSEC FX — Batch Read 3E/1E nhị phân ──");
            // Cấu trúc khung MELSEC 3E/1E nhị phân:
            //   [STX 10 02] [Net 00] [PC FF] [IO 00 00] [Sta 00] [Len 00]
            //   [Cmd 01 04]  ← little-endian của 0x0401 (Batch Read)
            //   [Sub 00 00] [Data 00 00] [Sum] [ETX 10 03]
            var body = Frame(
                0x00,             // 2: Network No = 0 (1E)
                0xFF,             // 3: PC No
                0x00, 0x00,       // 4-5: I/O No
                0x00,             // 6: Station No
                0x00,             // 7: Data Length
                0x01, 0x04,       // 8-9: Command = 0x0401 (Batch Read), little-endian
                0x00, 0x00,       // 10-11: Subcommand = 0x0000 (WORD)
                0x00, 0x00);      // 12-13: Data

            // Sum tính trên các byte từ sau STX (tức là toàn bộ `body`) — byte Sum đứng sau body
            int sum = 0; foreach (var x in body) sum += x;

            var frame = new byte[2 + body.Length + 3];
            frame[0] = 0x10; frame[1] = 0x02;                 // STX
            body.CopyTo(frame, 2);
            frame[frame.Length - 3] = (byte)(sum & 0xFF);      // Sum Check
            frame[frame.Length - 2] = 0x10;                    // ETX
            frame[frame.Length - 1] = 0x03;

            var a = ModbusDeepAnalyzer.Shared.Analyze(frame, "Tx", NetworkProtocolType.RS422);

            Check(sb, "Nhận diện MELSEC (không nhầm Modbus)",
                a.ProtocolKind == DeepProtocolKind.MelsecBinary, a.ProtocolKind.ToString());
            Check(sb, "Tổng kiểm tra hợp lệ", a.IsValid, "IsValid=false");
            Check(sb, "Nhận diện Batch Read",
                a.FrameSummary.Contains("Batch Read"), a.FrameSummary);
            Check(sb, "Có trường STX", Find(a, "STX - Bắt đầu khung") != null, "thiếu STX");
            Check(sb, "Có trường Command", Find(a, "Mã lệnh (Command)") != null, "thiếu Command");
            Check(sb, "Có trường Sum Check", Find(a, "Tổng kiểm tra (Sum Check)") != null, "thiếu Sum");
        }

        // ---------------------------------------------------------------
        // 9. Dữ liệu rác — không được crash, phải chẩn đoán rõ
        // ---------------------------------------------------------------
        private static void Test9_Unknown(StringBuilder sb)
        {
            sb.AppendLine();
            sb.AppendLine("── [9] Khung rác (không nhận diện được) ──");
            var f = Frame(0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x11);
            var a = ModbusDeepAnalyzer.Shared.Analyze(f, "Rx", NetworkProtocolType.RS485);

            Check(sb, "Không crash, trả về Unknown", a.ProtocolKind == DeepProtocolKind.Unknown, a.ProtocolKind.ToString());
            Check(sb, "Đánh dấu không hợp lệ", !a.IsValid, "IsValid=true");
            Check(sb, "Có chẩn đoán giải thích",
                a.ErrorDiagnostic.Contains("Không nhận diện được"), a.ErrorDiagnostic);
        }

        // ---------------------------------------------------------------
        // 10. CRC đảo byte (High → Low) — phải coi là HỢP LỆ
        // ---------------------------------------------------------------
        private static void Test10_CrcSwapped(StringBuilder sb)
        {
            sb.AppendLine();
            sb.AppendLine("── [10] CRC đảo byte (High → Low) ──");
            var payload = Frame(0x02, 0x03, 0x21, 0x03, 0x00, 0x01);
            ushort crc = Crc16Utility.CalculateCRC16(payload, 0, payload.Length);
            var f = System.Linq.Enumerable.Concat(payload, Frame((crc >> 8) & 0xFF, crc & 0xFF)).ToArray();

            var a = ModbusDeepAnalyzer.Shared.Analyze(f, "Tx", NetworkProtocolType.RS485);

            Check(sb, "Coi là khung HỢP LỆ", a.IsValid, "IsValid=false");
            Check(sb, "Ghi nhận thứ tự đảo byte", a.CrcSwappedOrder && !a.CrcStandardOrder,
                $"std={a.CrcStandardOrder} swap={a.CrcSwappedOrder}");
            Check(sb, "Chẩn đoán giải thích là đảo byte",
                a.CrcDiagnostic.Contains("đảo byte"),
                a.CrcDiagnostic);
        }

        private static ModbusParsedField? Find(ModbusFrameAnalysis a, string fieldName)
        {
            foreach (var f in a.Fields)
                if (f.Field == fieldName) return f;
            return null;
        }

        private static ModbusParsedField? FirstRegisterField(ModbusFrameAnalysis a)
        {
            foreach (var f in a.Fields)
                if (f.Category == "Register Data") return f;
            return null;
        }
    }
}
