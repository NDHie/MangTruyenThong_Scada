using System;
using System.Collections.Generic;
using System.Linq;
using MangTruyenThong.Models;
using MangTruyenThong.Utils;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Dịch vụ giải mã xung ngoại vi RMT (Remote Control Peripheral) của ESP32 chuyển đổi từ Form1.cs.
    /// Hoàn toàn độc lập với System.Drawing và tuân thủ chặt chẽ mô hình MVVM.
    /// </summary>
    public class RmtDecoderService : IRmtDecoderService
    {
        /// <summary>
        /// Hệ số quy đổi đơn vị ngoại vi RMT của ESP32: 1 TICK = 0.25 micro-giây (µs).
        /// Phù hợp chuẩn reference DemoAppWPF (TICK_SCALE_US = 0.25f).
        /// </summary>
        public const float TickScaleUs = 0.25f;

        private readonly object _lock = new();
        private readonly List<byte> _streamBuffer = new();
        private readonly List<int> _currentFrameLevels = new();
        private readonly List<int> _currentFrameDurations = new();

        public event EventHandler<RmtDecodedFrame>? FrameDecoded;

        /// <summary>
        /// Xử lý luồng byte thô từ cổng Serial, quét delimiter 0xFF 0xFF 0xFF 0xFF để cắt và giải mã khung
        /// </summary>
        public List<RmtDecodedFrame> ProcessRawBytes(byte[] buffer)
        {
            var result = new List<RmtDecodedFrame>();
            if (buffer == null || buffer.Length == 0) return result;

            lock (_lock)
            {
                _streamBuffer.AddRange(buffer);

                int i = 0;
                while (i <= _streamBuffer.Count - 4)
                {
                    // Kiểm tra ký tự ngắt Frame: 0xFF, 0xFF, 0xFF, 0xFF
                    if (_streamBuffer[i] == 0xFF && _streamBuffer[i + 1] == 0xFF &&
                        _streamBuffer[i + 2] == 0xFF && _streamBuffer[i + 3] == 0xFF)
                    {
                        if (_currentFrameDurations.Count > 0)
                        {
                            var frame = FinalizeFrame(_currentFrameLevels, _currentFrameDurations);
                            if (frame != null)
                            {
                                result.Add(frame);
                                FrameDecoded?.Invoke(this, frame);
                            }
                            _currentFrameLevels.Clear();
                            _currentFrameDurations.Clear();
                        }
                        i += 4;
                        continue;
                    }

                    // Đọc 4 bytes thành 2 giá trị 16-bit (RmtItem32)
                    ushort val0 = (ushort)(_streamBuffer[i] | (_streamBuffer[i + 1] << 8));
                    ushort val1 = (ushort)(_streamBuffer[i + 2] | (_streamBuffer[i + 3] << 8));
                    i += 4;

                    int dur0 = val0 & 0x7FFF;
                    int lvl0 = (val0 >> 15) & 0x01;
                    int dur1 = val1 & 0x7FFF;
                    int lvl1 = (val1 >> 15) & 0x01;

                    // Quy đổi từ TICK RMT sang micro-giây (µs): 1 tick = 0.25 µs (TICK_SCALE_US)
                    int dur0Us = (int)Math.Round(dur0 * TickScaleUs);
                    int dur1Us = (int)Math.Round(dur1 * TickScaleUs);

                    if (dur0Us > 0)
                    {
                        _currentFrameLevels.Add(lvl0);
                        _currentFrameDurations.Add(dur0Us);
                    }

                    if (dur1Us > 0)
                    {
                        _currentFrameLevels.Add(lvl1);
                        _currentFrameDurations.Add(dur1Us);
                    }
                }

                // Xóa phần đã xử lý, giữ lại các byte lẻ chưa đủ 4 byte
                if (i > 0)
                {
                    _streamBuffer.RemoveRange(0, i);
                }
            }

            return result;
        }

        /// <summary>
        /// Toàn bộ thuật toán FinalizeFrame từ Form1.cs:
        /// - Tự động tính T_bit và Baudrate
        /// - Chuyển đổi thời lượng xung thành chuỗi Bit nhị phân
        /// - Quét giải mã đồng thời 8E1 (Even), 8O1 (Odd), 8N1 (None)
        /// - Đối chiếu CRC-16 để xác định cấu hình chính xác
        /// </summary>
        public RmtDecodedFrame? FinalizeFrame(List<int> levels, List<int> durations)
        {
            if (durations == null || durations.Count == 0 || levels == null || levels.Count == 0)
            {
                return null;
            }

            var validDurations = durations.Where(d => d >= 15).ToList();
            if (validDurations.Count == 0) return null;

            // 1. Tự động tính T_bit và Baudrate
            var pulseCandidates = validDurations.Where(d => d >= 75 && d <= 135).ToList();
            float bitTime = pulseCandidates.Count > 0 ? (float)pulseCandidates.Average() : 104.1667f;
            int baud = (int)Math.Round(1000000.0f / bitTime);
            if (baud >= 9000 && baud <= 10200) baud = 9600;

            // 2. Chuyển đổi thời lượng xung thành chuỗi Bit
            var bitStream = new List<int>();
            int minLen = Math.Min(levels.Count, durations.Count);
            for (int i = 0; i < minLen; i++)
            {
                int bits = (int)Math.Round(durations[i] / bitTime);
                if (bits <= 0) bits = 1;
                for (int b = 0; b < bits; b++)
                {
                    bitStream.Add(levels[i]);
                }
            }

            // Bổ sung các bit '1' (Mark/Idle) để kết thúc khung an toàn
            for (int k = 0; k < 35; k++)
            {
                bitStream.Add(1);
            }

            // 3. Quét giải mã đồng thời: 8E1 (Even), 8O1 (Odd), 8N1 (None)
            var bytes8E1 = new List<byte>();
            var bytes8O1 = new List<byte>();
            var bytes8N1 = new List<byte>();

            // --- Giải mã 8E1 (Even Parity - 11 bit) ---
            int idx = 0;
            while (idx <= bitStream.Count - 11)
            {
                if (bitStream[idx] == 0) // Start bit
                {
                    byte dataByte = 0;
                    int ones = 0;
                    for (int b = 0; b < 8; b++)
                    {
                        if (bitStream[idx + 1 + b] == 1)
                        {
                            dataByte |= (byte)(1 << b);
                            ones++;
                        }
                    }
                    int parityBit = bitStream[idx + 9];
                    int stopBit = bitStream[idx + 10];

                    if ((ones + parityBit) % 2 == 0 && stopBit == 1) // Kiểm tra tính chẵn
                    {
                        bytes8E1.Add(dataByte);
                        idx += 11;
                        while (idx < bitStream.Count && bitStream[idx] == 1 && (idx + 1 < bitStream.Count && bitStream[idx + 1] == 1)) idx++;
                        continue;
                    }
                }
                idx++;
            }

            // --- Giải mã 8O1 (Odd Parity - 11 bit) ---
            idx = 0;
            while (idx <= bitStream.Count - 11)
            {
                if (bitStream[idx] == 0) // Start bit
                {
                    byte dataByte = 0;
                    int ones = 0;
                    for (int b = 0; b < 8; b++)
                    {
                        if (bitStream[idx + 1 + b] == 1)
                        {
                            dataByte |= (byte)(1 << b);
                            ones++;
                        }
                    }
                    int parityBit = bitStream[idx + 9];
                    int stopBit = bitStream[idx + 10];

                    if ((ones + parityBit) % 2 != 0 && stopBit == 1) // Kiểm tra tính lẻ
                    {
                        bytes8O1.Add(dataByte);
                        idx += 11;
                        while (idx < bitStream.Count && bitStream[idx] == 1 && (idx + 1 < bitStream.Count && bitStream[idx + 1] == 1)) idx++;
                        continue;
                    }
                }
                idx++;
            }

            // --- Giải mã 8N1 (None Parity - 10 bit) ---
            idx = 0;
            while (idx <= bitStream.Count - 10)
            {
                if (bitStream[idx] == 0) // Start bit
                {
                    byte dataByte = 0;
                    for (int b = 0; b < 8; b++)
                    {
                        if (bitStream[idx + 1 + b] == 1)
                        {
                            dataByte |= (byte)(1 << b);
                        }
                    }
                    if (bitStream[idx + 9] == 1) // Stop bit
                    {
                        bytes8N1.Add(dataByte);
                        idx += 10;
                        while (idx < bitStream.Count && bitStream[idx] == 1 && (idx + 1 < bitStream.Count && bitStream[idx + 1] == 1)) idx++;
                        continue;
                    }
                }
                idx++;
            }

            // 4. Đối chiếu CRC-16 để kết luận cấu hình chính xác
            List<byte> finalBytes = bytes8N1;
            string configStr = $"{baud} bps, Parity: None (8N1)";

            bool CheckCRC(List<byte> bList)
            {
                if (bList.Count < 5) return false;
                ushort calc = CalculateModbusCRC(bList.Take(bList.Count - 2).ToArray());
                byte calcLow = (byte)(calc & 0xFF);
                byte calcHigh = (byte)((calc >> 8) & 0xFF);
                // Chấp nhận cả thứ tự chuẩn (Low trước, High sau) lẫn thứ tự đảo byte
                bool standard = bList[bList.Count - 2] == calcLow && bList[bList.Count - 1] == calcHigh;
                bool swapped = bList[bList.Count - 2] == calcHigh && bList[bList.Count - 1] == calcLow;
                return standard || swapped;
            }

            bool isCrcOk = false;
            if (CheckCRC(bytes8E1))
            {
                finalBytes = bytes8E1;
                configStr = $"{baud} bps, Parity: Even (8E1)";
                isCrcOk = true;
            }
            else if (CheckCRC(bytes8O1))
            {
                finalBytes = bytes8O1;
                configStr = $"{baud} bps, Parity: Odd (8O1)";
                isCrcOk = true;
            }
            else if (CheckCRC(bytes8N1))
            {
                finalBytes = bytes8N1;
                configStr = $"{baud} bps, Parity: None (8N1)";
                isCrcOk = true;
            }
            else
            {
                // Dự phòng nếu lỗi bit truyền thông: ưu tiên mảng nào gom được nhiều byte nhất
                if (bytes8E1.Count >= bytes8O1.Count && bytes8E1.Count >= bytes8N1.Count && bytes8E1.Count >= 5)
                {
                    finalBytes = bytes8E1;
                    configStr = $"{baud} bps, Parity: Even (8E1)";
                }
                else if (bytes8O1.Count >= bytes8N1.Count && bytes8O1.Count >= 5)
                {
                    finalBytes = bytes8O1;
                    configStr = $"{baud} bps, Parity: Odd (8O1)";
                }
                isCrcOk = CheckCRC(finalBytes);
            }

            if (finalBytes.Count < 4) return null;

            ushort calcCrc = 0;
            ushort frameCrc = 0;
            if (finalBytes.Count >= 5)
            {
                calcCrc = CalculateModbusCRC(finalBytes.Take(finalBytes.Count - 2).ToArray());
                frameCrc = (ushort)(finalBytes[finalBytes.Count - 2] | (finalBytes[finalBytes.Count - 1] << 8));
            }

            // Phân loại kiểu gói tin (Request vs Response)
            bool isRequest = (finalBytes.Count == 8 && (finalBytes[1] == 0x03 || finalBytes[1] == 0x04));
            bool isResponse = (finalBytes.Count >= 5 && finalBytes.Count != 8 && (finalBytes[1] == 0x03 || finalBytes[1] == 0x04));
            string frameType = isRequest ? "PLC Request" : (isResponse ? "Slave Response" : "Modbus RTU");

            string valStr = "---";
            if (isResponse && finalBytes.Count >= 5)
            {
                short rawPv = (short)((finalBytes[3] << 8) | finalBytes[4]);
                valStr = $"PV = {rawPv} °C";
            }

            return new RmtDecodedFrame
            {
                ModbusBytes = finalBytes.ToArray(),
                UartConfig = configStr,
                BitTimeUs = bitTime,
                BaudRate = baud,
                Levels = new List<int>(levels),
                Durations = new List<int>(durations),
                IsCrcValid = isCrcOk,
                CalculatedCrc = calcCrc,
                ReceivedCrc = frameCrc,
                FrameType = frameType,
                ValueStr = valStr
            };
        }

        public void Reset()
        {
            lock (_lock)
            {
                _streamBuffer.Clear();
                _currentFrameLevels.Clear();
                _currentFrameDurations.Clear();
            }
        }

        private static ushort CalculateModbusCRC(byte[] data)
        {
            ushort crc = 0xFFFF;
            for (int i = 0; i < data.Length; i++)
            {
                crc ^= data[i];
                for (int j = 0; j < 8; j++)
                {
                    if ((crc & 0x0001) != 0)
                    {
                        crc >>= 1;
                        crc ^= 0xA001;
                    }
                    else
                    {
                        crc >>= 1;
                    }
                }
            }
            return crc;
        }
    }
}
