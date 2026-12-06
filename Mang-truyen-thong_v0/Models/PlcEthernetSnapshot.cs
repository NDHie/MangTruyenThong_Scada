using System;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Bản chụp trạng thái (Snapshot) toàn bộ khối 40 thanh ghi D750..D789
    /// được đọc về mỗi chu kỳ 100ms từ PLC qua SLMP 3E Binary.
    /// </summary>
    public class PlcEthernetSnapshot
    {
        public DateTime Timestamp { get; set; } = DateTime.Now;

        // ---- System State (D750) ----
        public int SystemState { get; set; }
        public string SystemStateText => SystemState switch
        {
            0 => "MANUAL (Chờ)",
            1 => "HOME & MANUAL (Đã về gốc)",
            2 => "AUTO (Sẵn sàng tự động)",
            3 => "AUTO & HOME (Sẵn sàng chạy)",
            4 => "RUNNING (Đang chạy tự động)",
            5 => "ERROR (Hệ thống có lỗi)",
            _ => $"UNKNOWN ({SystemState})"
        };

        // ---- PLC Command (D751..D754) ----
        public int PlcCommand { get; set; }
        public bool IsBarcodeTriggerRequested => PlcCommand == 1;
        public bool ReturnBarcodeDataNotReq { get; set; } // D752.0

        // ---- Config Data (D755..D756) ----
        public bool RecvCmdFlagsOnNotReq { get; set; }    // D755.0
        public bool CmdBitAutoOffNotReq { get; set; }     // D755.1

        // ---- Acknowledge Flags (D758..D759) ----
        public bool StartAck { get; set; }                // D758.0
        public bool StopAck { get; set; }                 // D758.1
        public bool ResetAck { get; set; }                // D758.2
        public bool ReturnAck { get; set; }               // D758.3

        public bool VfdFreqAck { get; set; }              // D759.0
        public bool VfdAcclAck { get; set; }              // D759.1
        public bool VfdDeAcclAck { get; set; }            // D759.2
        public bool VfdJogAcclAck { get; set; }           // D759.3
        public bool VfdJogDeAcclAck { get; set; }         // D759.4
        public bool VfdJogFreqAck { get; set; }           // D759.5

        // ---- Model & Error (D765..D771) ----
        public int CurrentModel { get; set; }             // D765
        public bool HasPlcError { get; set; }             // D766 == 1
        public ushort SysErrorMain { get; set; }          // D767
        public ushort SysErrorBarcodeScan { get; set; }   // D768
        public ushort SysErrorSortNg { get; set; }        // D769
        public ushort SysErrorSortType1 { get; set; }     // D770
        public ushort SysErrorRs485Vfd { get; set; }      // D771

        // ---- VFD Telemetry (D777..D786) ----
        public ushort VfdAccl1 { get; set; }              // D777
        public ushort VfdDeAccl1 { get; set; }            // D778
        public ushort VfdErrorCode { get; set; }          // D779
        public ushort VfdStatus { get; set; }             // D780
        public double VfdCurSetFreqHz { get; set; }       // D781 (0.01 Hz)
        public double VfdCurrentFreqHz { get; set; }      // D782 (0.01 Hz)
        public double VfdOutputCurrentA { get; set; }     // D783 (0.01 A)
        public ushort VfdJogAccl { get; set; }            // D784
        public ushort VfdJogDeAccl { get; set; }          // D785
        public double VfdJogFreqHz { get; set; }          // D786 (0.01 Hz)

        /// <summary>
        /// Tạo bản chụp từ mảng 40 word đọc về từ địa chỉ gốc D750.
        /// </summary>
        public static PlcEthernetSnapshot FromRegisters(ushort[] registers, int baseAddress = PlcEthernetRegisterMap.ReadBlockStart)
        {
            var snap = new PlcEthernetSnapshot();
            if (registers == null || registers.Length == 0) return snap;

            ushort GetReg(int addr)
            {
                int index = addr - baseAddress;
                return (index >= 0 && index < registers.Length) ? registers[index] : (ushort)0;
            }

            snap.SystemState = GetReg(PlcEthernetRegisterMap.AddrSystemState);
            snap.PlcCommand = GetReg(PlcEthernetRegisterMap.AddrPlcCommand);

            ushort d752 = GetReg(PlcEthernetRegisterMap.AddrPlcCommandData1);
            snap.ReturnBarcodeDataNotReq = PlcEthernetRegisterMap.IsBitSet(d752, 0);

            ushort d755 = GetReg(PlcEthernetRegisterMap.AddrPlcConfigData1);
            snap.RecvCmdFlagsOnNotReq = PlcEthernetRegisterMap.IsBitSet(d755, 0);
            snap.CmdBitAutoOffNotReq = PlcEthernetRegisterMap.IsBitSet(d755, 1);

            ushort d758 = GetReg(PlcEthernetRegisterMap.AddrPlcRecvCmdFlags2);
            snap.StartAck = PlcEthernetRegisterMap.IsBitSet(d758, 0);
            snap.StopAck = PlcEthernetRegisterMap.IsBitSet(d758, 1);
            snap.ResetAck = PlcEthernetRegisterMap.IsBitSet(d758, 2);
            snap.ReturnAck = PlcEthernetRegisterMap.IsBitSet(d758, 3);

            ushort d759 = GetReg(PlcEthernetRegisterMap.AddrPlcRecvCmdFlags3);
            snap.VfdFreqAck = PlcEthernetRegisterMap.IsBitSet(d759, 0);
            snap.VfdAcclAck = PlcEthernetRegisterMap.IsBitSet(d759, 1);
            snap.VfdDeAcclAck = PlcEthernetRegisterMap.IsBitSet(d759, 2);
            snap.VfdJogAcclAck = PlcEthernetRegisterMap.IsBitSet(d759, 3);
            snap.VfdJogDeAcclAck = PlcEthernetRegisterMap.IsBitSet(d759, 4);
            snap.VfdJogFreqAck = PlcEthernetRegisterMap.IsBitSet(d759, 5);

            snap.CurrentModel = GetReg(PlcEthernetRegisterMap.AddrCurrentModel);
            snap.HasPlcError = GetReg(PlcEthernetRegisterMap.AddrPlcError) == 1;

            snap.SysErrorMain = GetReg(PlcEthernetRegisterMap.AddrSysErrorMain);
            snap.SysErrorBarcodeScan = GetReg(PlcEthernetRegisterMap.AddrSysErrorBarcodeScan);
            snap.SysErrorSortNg = GetReg(PlcEthernetRegisterMap.AddrSysErrorSortNg);
            snap.SysErrorSortType1 = GetReg(PlcEthernetRegisterMap.AddrSysErrorSortType1);
            snap.SysErrorRs485Vfd = GetReg(PlcEthernetRegisterMap.AddrSysErrorRs485Vfd);

            snap.VfdAccl1 = GetReg(PlcEthernetRegisterMap.AddrVfdAccl1);
            snap.VfdDeAccl1 = GetReg(PlcEthernetRegisterMap.AddrVfdDeAccl1);
            snap.VfdErrorCode = GetReg(PlcEthernetRegisterMap.AddrVfdErrorCode);
            snap.VfdStatus = GetReg(PlcEthernetRegisterMap.AddrVfdStatus);
            snap.VfdCurSetFreqHz = GetReg(PlcEthernetRegisterMap.AddrVfdCurSetFreq) / 100.0;
            snap.VfdCurrentFreqHz = GetReg(PlcEthernetRegisterMap.AddrVfdCurrentFreq) / 100.0;
            snap.VfdOutputCurrentA = GetReg(PlcEthernetRegisterMap.AddrVfdOutputCurrent) / 100.0;
            snap.VfdJogAccl = GetReg(PlcEthernetRegisterMap.AddrVfdJogAccl);
            snap.VfdJogDeAccl = GetReg(PlcEthernetRegisterMap.AddrVfdJogDeAccl);
            snap.VfdJogFreqHz = GetReg(PlcEthernetRegisterMap.AddrVfdJogFreq) / 100.0;

            return snap;
        }
    }
}

