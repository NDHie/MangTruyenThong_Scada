using System;
using System.Text;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Bản đồ thanh ghi Ethernet (SLMP) giữa PC và PLC Mitsubishi FX5U
    /// trích xuất chính xác theo Sheet 'Interface' trong file Mapping_List.xlsx.
    /// Bao gồm:
    ///   - PC Read Data:  D750..D789 (40 Words đọc liên tục)
    ///   - PLC Config Data: D2500..D2502 (đọc riêng, D2500 = Recv CMD Flags Hold Time)
    ///   - PC Write Data: M4550..M4573 (Bits điều khiển), D800..D826 (Registers dữ liệu)
    ///   - Tiện ích chuyển đổi chuỗi Barcode sang Word (2 ký tự/word, Byte cao trước theo VISC).
    /// </summary>
    public static class PlcEthernetRegisterMap
    {
        // ================================================================== //
        //  1. PC READ DATA (PLC -> PC): D750..D789                           //
        // ================================================================== //
        public const int ReadBlockStart = 750;
        public const int ReadBlockCount = 40; // D750..D789

        public const int AddrSystemState = 750;          // 0=Manual, 1=Home&Manual, 2=Auto, 3=Auto&Home, 4=Running, 5=Error
        public const int AddrPlcCommand = 751;           // 0=None, 1=Rq Trigger Barcode
        public const int AddrPlcCommandData1 = 752;      // D752.0: Return Barcode Data Not Req
        public const int AddrPlcCommandData2 = 753;
        public const int AddrPlcCommandData3 = 754;
        public const int AddrPlcConfigData1 = 755;       // D755.0: Recv CMD Flags ON Not Req, D755.1: CMD bit Auto OFF Not Req
        public const int AddrPlcConfigData2 = 756;
        public const int AddrPlcRecvCmdFlags1 = 757;
        public const int AddrPlcRecvCmdFlags2 = 758;      // D758.0: Start Ack, D758.1: Stop Ack, D758.2: Reset Ack, D758.3: Return Ack
        public const int AddrPlcRecvCmdFlags3 = 759;      // D759.0: VFD Freq Ack, .1: Accl Ack, .2: DeAccl Ack, .3: Jog Accl Ack, .4: Jog DeAccl Ack, .5: Jog Freq Ack
        public const int AddrPlcRecvCmdFlags4 = 760;
        public const int AddrPlcRecvCmdFlags5 = 761;
        public const int AddrExecutionFlags1 = 762;
        public const int AddrExecutionFlags2 = 763;
        public const int AddrExecutionFlags3 = 764;
        public const int AddrCurrentModel = 765;
        public const int AddrPlcError = 766;              // 0=Không lỗi, 1=Lỗi
        public const int AddrSysErrorMain = 767;          // MAIN Error
        public const int AddrSysErrorBarcodeScan = 768;   // Lỗi Sequence Barcode Scan
        public const int AddrSysErrorSortNg = 769;        // Lỗi Sequence Sort NG
        public const int AddrSysErrorSortType1 = 770;     // Lỗi Sequence Sort Type 1
        public const int AddrSysErrorRs485Vfd = 771;      // 3 bit đầu: lỗi RS485; 10 bit sau: lỗi RS485-VFD
        public const int AddrSysErrorSpare6 = 772;
        public const int AddrSysErrorSpare7 = 773;
        public const int AddrSysErrorSpare8 = 774;
        public const int AddrSysErrorSpare9 = 775;
        public const int AddrSysErrorSpare10 = 776;

        // VFD Telemetry
        public const int AddrVfdAccl1 = 777;             // IF_VFD Accl1 Set Val
        public const int AddrVfdDeAccl1 = 778;           // IF_VFD DeAccl1 Set Val
        public const int AddrVfdErrorCode = 779;         // IF_VFD Error Code
        public const int AddrVfdStatus = 780;            // IF_VFD Status
        public const int AddrVfdCurSetFreq = 781;        // IF_VFD Cur Set Freq (0.01 Hz)
        public const int AddrVfdCurrentFreq = 782;       // IF_VFD Current Freq (0.01 Hz)
        public const int AddrVfdOutputCurrent = 783;     // IF_VFD Output Current (0.01 A)
        public const int AddrVfdJogAccl = 784;           // IF_VFD Jog Accl
        public const int AddrVfdJogDeAccl = 785;         // IF_VFD Jog DeAccl
        public const int AddrVfdJogFreq = 786;           // IF_VFD Jog Freq
        // D787..D789: Dự phòng trong khối đọc 40 word D750..D789

        // ================================================================== //
        //  1b. PLC CONFIG DATA (PLC -> PC): D2500..D2502                     //
        //  Nằm NGOÀI khối đọc 40 word D750..D789 nên phải đọc riêng.         //
        // ================================================================== //
        public const int ConfigBlockStart = 2500;
        public const int ConfigBlockCount = 3;           // D2500..D2502 (D2501, D2502 dự phòng)

        /// <summary>
        /// D2500 — Recv CMD Flags Hold Time (ms). Thời gian giữ cờ lệnh/kết quả
        /// trước khi PC tự hạ. 0 hoặc ngoài khoảng 100..5000 → dùng mặc định.
        /// </summary>
        public const int AddrRecvCmdFlagsHoldTime = 2500;
        public const int AddrConfigReserved1 = 2501;
        public const int AddrConfigReserved2 = 2502;

        /// <summary>Giá trị Hold Time hợp lệ nhỏ nhất (ms).</summary>
        public const int MinHoldTimeMs = 100;

        /// <summary>Giá trị Hold Time hợp lệ lớn nhất (ms).</summary>
        public const int MaxHoldTimeMs = 5000;

        /// <summary>Hold Time mặc định khi PLC chưa cấu hình D2500 (ms).</summary>
        public const int DefaultHoldTimeMs = 500;

        /// <summary>Timeout chờ Ack mặc định khi PLC chưa cấu hình D2500 (ms).</summary>
        public const int DefaultAckTimeoutMs = 1500;

        /// <summary>Kiểm tra một giá trị Hold Time đọc từ PLC có hợp lệ để áp dụng hay không.</summary>
        public static bool IsValidHoldTime(int holdTimeMs)
            => holdTimeMs is >= MinHoldTimeMs and <= MaxHoldTimeMs;

        // ================================================================== //
        //  2. PC WRITE DATA (PC -> PLC): M4550..M4573 (Bits)                 //
        // ================================================================== //
        public const int BitPcHeartbeat = 4550;          // PC Heart Bit (nhấp nháy báo sống)
        public const int BitPcStart = 4551;              // PC Start Command -> Ack: D758.0
        public const int BitPcStop = 4552;               // PC Stop Command -> Ack: D758.1
        public const int BitPcReset = 4553;              // PC Reset Command -> Ack: D758.2
        public const int BitPcReturn = 4554;             // PC Return (Home) Command -> Ack: D758.3
        public const int BitBarcodeResultOk = 4555;      // Barcode Result OK
        public const int BitBarcodeResultNg = 4556;      // Barcode Result NG
        public const int BitBarcodeReaderConnected = 4557;// Barcode Reader Connected
        public const int BitRqChangeVfdFreq = 4559;      // Rq Change VFD Freq (Set D821 trước) -> Ack: D759.0
        public const int BitRqChangeVfdAccl = 4560;      // Rq Change VFD Accl (Set D822 trước) -> Ack: D759.1
        public const int BitRqChangeVfdDeAccl = 4561;    // Rq Change VFD DeAccl (Set D823 trước) -> Ack: D759.2
        public const int BitRqChangeVfdJogAccl = 4562;   // Rq Change VFD Jog Accl (Set D825 trước) -> Ack: D759.3
        public const int BitRqChangeVfdJogDeAccl = 4563; // Rq Change VFD Jog DeAccl (Set D826 trước) -> Ack: D759.4
        public const int BitManualRunConvFd = 4564;      // PC Manual Run Conv Fd
        public const int BitManualRunConvBk = 4565;      // PC Manual Run Conv Bk
        public const int BitManualConvStop = 4566;       // PC Manual Conv Stop
        public const int BitManualJogPlusMotor = 4567;   // PC Manual Jog+ Motor
        public const int BitManualJogMinusMotor = 4568;  // PC Manual Jog- Motor
        public const int BitManualSngCylFd = 4569;       // PC Manual SNG Cyl Fd
        public const int BitManualSngCylBk = 4570;       // PC Manual SNG Cyl Bk
        public const int BitManualSt1CylFd = 4571;       // PC Manual ST1 Cyl Fd
        public const int BitManualSt1CylBk = 4572;       // PC Manual ST1 Cyl Bk
        public const int BitRqChangeVfdJogFreq = 4573;   // Rq Change VFD Jog Freq (Set D824 trước) -> Ack: D759.5

        // ================================================================== //
        //  3. PC WRITE DATA (PC -> PLC): D800..D826 (Registers)              //
        // ================================================================== //
        public const int AddrBarcodeType = 800;          // 1 = NG, 2 = EAN13, 3 = Code 128
        public const int AddrBarcodeResultStart = 801;   // D801..D820: Barcode Result Data 1..20
        public const int BarcodeResultWords = 20;        // Tối đa 40 ký tự ASCII
        public const int AddrRqVfdFreqVal = 821;         // Đặt tần số (0.01 Hz) trước khi bật M4559
        public const int AddrRqVfdAcclVal = 822;         // Đặt gia tốc trước khi bật M4560
        public const int AddrRqVfdDeAcclVal = 823;       // Đặt giảm tốc trước khi bật M4561
        public const int AddrRqVfdJogFreqVal = 824;      // Đặt Jog Freq trước khi bật M4573
        public const int AddrRqVfdJogAcclVal = 825;      // Đặt Jog Accl trước khi bật M4562
        public const int AddrRqVfdJogDeAcclVal = 826;    // Đặt Jog DeAccl trước khi bật M4563

        // ================================================================== //
        //  4. STRING <-> WORDS CONVERTER (2 ký tự/word, Byte thấp trước)    //
        // ================================================================== //

        /// <summary>
        /// Đóng gói chuỗi ký tự ASCII vào mảng ushort[] theo quy ước PLC Mitsubishi FX5U:
        /// 2 ký tự/word, Byte thấp (bits 0..7) trước, Byte cao (bits 8..15) sau.
        /// </summary>
        public static ushort[] StringToWords(string? text, int wordCount)
        {
            if (wordCount <= 0) return Array.Empty<ushort>();
            var words = new ushort[wordCount];
            if (string.IsNullOrEmpty(text)) return words;

            int maxChars = wordCount * 2;
            string s = text.Length > maxChars ? text.Substring(0, maxChars) : text;

            for (int w = 0; w < wordCount; w++)
            {
                char low = (w * 2) < s.Length ? s[w * 2] : '\0';
                char high = (w * 2 + 1) < s.Length ? s[w * 2 + 1] : '\0';
                words[w] = (ushort)(((byte)high << 8) | (byte)low);
            }
            return words;
        }

        /// <summary>
        /// Giải mã mảng ushort[] thành chuỗi ASCII (Byte thấp trước, Byte cao sau, bỏ ký tự '\0' và khoảng trắng đệm).
        /// </summary>
        public static string WordsToString(ushort[]? words)
        {
            if (words == null || words.Length == 0) return string.Empty;
            var sb = new StringBuilder(words.Length * 2);
            for (int w = 0; w < words.Length; w++)
            {
                char low = (char)(words[w] & 0xFF);
                char high = (char)(words[w] >> 8);
                if (low != '\0') sb.Append(low);
                if (high != '\0') sb.Append(high);
            }
            return sb.ToString().TrimEnd('\0').Trim();
        }

        /// <summary>
        /// Kiểm tra bit tại vị trí index (0..15) của một thanh ghi 16-bit.
        /// </summary>
        public static bool IsBitSet(ushort registerValue, int bitIndex)
        {
            if (bitIndex is < 0 or > 15) return false;
            return ((registerValue >> bitIndex) & 1) == 1;
        }
    }
}

