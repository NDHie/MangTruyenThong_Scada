using System;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Kết quả của thao tác cố ý chèn lỗi bit vào khung tin Modbus (phục vụ minh họa sư phạm phát hiện lỗi CRC-16)
    /// </summary>
    public class ErrorInjectionResult
    {
        public byte[] OriginalFrame { get; set; } = Array.Empty<byte>();
        public byte[] CorruptedFrame { get; set; } = Array.Empty<byte>();
        public int InjectedByteIndex { get; set; }
        public int InjectedBitIndex { get; set; }
        public byte OriginalByteValue { get; set; }
        public byte CorruptedByteValue { get; set; }

        public ushort OriginalCrc { get; set; }
        public ushort ReceivedCrcInCorruptedFrame { get; set; }
        public ushort RecalculatedCrc { get; set; }
        public bool IsCrcValid { get; set; }

        public string DiagnosticExplanation { get; set; } = string.Empty;
        public ModbusFrame? CorruptedModbusFrame { get; set; }
    }
}
