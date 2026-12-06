using System;

namespace MangTruyenThong.Utils
{
    /// <summary>
    /// Tiện ích tính toán và kiểm tra mã kiểm soát lỗi CRC-16 (Cyclic Redundancy Check)
    /// chuẩn Modbus RTU (giao thức RS-485 / Serial).
    /// Đa thức toán học: X^16 + X^15 + X^2 + 1 (0xA001 nghịch đảo / 0x8005), giá trị khởi tạo 0xFFFF.
    /// </summary>
    public static class Crc16Utility
    {
        /// <summary>
        /// Đa thức Modbus CRC-16 (Bit-reversed representation: 0xA001)
        /// </summary>
        public const ushort ModbusPolynomial = 0xA001;

        /// <summary>
        /// Giá trị nạp khởi tạo của thanh ghi dịch CRC-16
        /// </summary>
        public const ushort InitialValue = 0xFFFF;

        /// <summary>
        /// Tính mã CRC-16 cho toàn bộ mảng dữ liệu byte.
        /// </summary>
        /// <param name="data">Mảng byte dữ liệu cần tính CRC.</param>
        /// <returns>Giá trị CRC-16 (16-bit unsigned integer).</returns>
        public static ushort CalculateCRC16(byte[] data)
        {
            if (data == null || data.Length == 0) return 0;
            return CalculateCRC16(data, 0, data.Length);
        }

        /// <summary>
        /// Tính mã CRC-16 cho một phân đoạn trong mảng byte dữ liệu.
        /// Thuật toán dịch bit chuẩn Modbus:
        /// 1. Nạp thanh ghi 16-bit với giá trị 0xFFFF.
        /// 2. XOR byte dữ liệu đầu tiên với byte thấp của thanh ghi.
        /// 3. Dịch phải thanh ghi 1 bit, kiểm tra cờ LSB (bị đẩy ra).
        /// 4. Nếu LSB = 1, XOR thanh ghi với 0xA001; nếu LSB = 0, tiếp tục lặp.
        /// 5. Lặp lại 8 lần cho đủ 1 byte dữ liệu, sau đó chuyển sang byte kế tiếp.
        /// </summary>
        /// <param name="data">Mảng byte nguồn.</param>
        /// <param name="offset">Vị trí bắt đầu tính.</param>
        /// <param name="length">Số lượng byte cần tính.</param>
        /// <returns>Mã CRC-16 (16-bit ushort).</returns>
        public static ushort CalculateCRC16(byte[] data, int offset, int length)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (offset < 0 || length < 0 || offset + length > data.Length)
                throw new ArgumentOutOfRangeException(nameof(length), "Phạm vi offset và length vượt quá kích thước mảng byte.");

            ushort crc = InitialValue;

            for (int i = offset; i < offset + length; i++)
            {
                crc ^= (ushort)data[i];
                for (int bit = 0; bit < 8; bit++)
                {
                    if ((crc & 0x0001) != 0)
                    {
                        crc = (ushort)((crc >> 1) ^ ModbusPolynomial);
                    }
                    else
                    {
                        crc = (ushort)(crc >> 1);
                    }
                }
            }

            return crc;
        }

        /// <summary>
        /// Tính và trả về 2 byte CRC theo thứ tự truyền chuẩn Modbus RTU: Low Byte trước, High Byte sau.
        /// </summary>
        /// <param name="data">Mảng dữ liệu cần tính.</param>
        /// <returns>Mảng 2 byte [CRC_Low, CRC_High].</returns>
        public static byte[] ComputeCrcBytes(byte[] data)
        {
            ushort crc = CalculateCRC16(data);
            return new byte[]
            {
                (byte)(crc & 0xFF),         // Byte thấp (Low byte)
                (byte)((crc >> 8) & 0xFF)   // Byte cao (High byte)
            };
        }

        /// <summary>
        /// Kiểm tra tính toàn vẹn của khung tin Modbus RTU.
        /// Khung tin hợp lệ phải có độ dài >= 3 bytes và 2 byte cuối cùng khớp với mã CRC-16 tính toán.
        /// </summary>
        /// <param name="frameWithCrc">Khung tin đã bao gồm 2 byte CRC ở cuối.</param>
        /// <returns>True nếu CRC trùng khớp hoàn hảo; ngược lại False.</returns>
        public static bool VerifyCRC16(byte[] frameWithCrc)
        {
            if (frameWithCrc == null || frameWithCrc.Length < 3) return false;

            int payloadLength = frameWithCrc.Length - 2;
            ushort calculatedCrc = CalculateCRC16(frameWithCrc, 0, payloadLength);

            byte expectedLow = (byte)(calculatedCrc & 0xFF);
            byte expectedHigh = (byte)((calculatedCrc >> 8) & 0xFF);

            return frameWithCrc[payloadLength] == expectedLow &&
                   frameWithCrc[payloadLength + 1] == expectedHigh;
        }

        /// <summary>
        /// Kiểm tra CRC-16 Modbus RTU theo CHUẨN REFERENCE DEMOAPPWPF (CheckModbusRtuCrc):
        /// - Tính CRC trên đoạn [offset, offset+length-2)
        /// - So khớp 2 byte cuối theo CẢ HAI thứ tự: chuẩn (Low trước, High sau) VÀ đảo byte (High trước, Low sau)
        /// </summary>
        /// <param name="frame">Mảng byte khung tin (bao gồm cả 2 byte CRC ở cuối đoạn kiểm tra)</param>
        /// <param name="offset">Vị trí bắt đầu tính CRC</param>
        /// <param name="length">Tổng độ dài đoạn kiểm tra (bao gồm 2 byte CRC)</param>
        /// <returns>True nếu CRC khớp theo thứ tự chuẩn hoặc đảo byte</returns>
        public static bool CheckModbusRtuCrc(byte[] frame, int offset, int length)
        {
            if (frame == null || length < 4 || offset < 0 || offset + length > frame.Length) return false;

            ushort crc = InitialValue;

            for (int pos = offset; pos < offset + length - 2; pos++)
            {
                crc ^= (ushort)frame[pos];
                for (int i = 8; i != 0; i--)
                {
                    if ((crc & 0x0001) != 0)
                    {
                        crc = (ushort)((crc >> 1) ^ ModbusPolynomial);
                    }
                    else
                    {
                        crc = (ushort)(crc >> 1);
                    }
                }
            }

            byte bLow = (byte)(crc & 0xFF);
            byte bHigh = (byte)((crc >> 8) & 0xFF);

            byte actual1 = frame[offset + length - 2];
            byte actual2 = frame[offset + length - 1];

            // Chấp nhận cả chuẩn thông thường (Low trước, High sau) lẫn biến thể đảo byte
            bool isStandardOrder = (actual1 == bLow && actual2 == bHigh);
            bool isSwappedOrder = (actual1 == bHigh && actual2 == bLow);

            return isStandardOrder || isSwappedOrder;
        }

        /// <summary>
        /// Kiểm tra CRC-16 Modbus linh hoạt (wrapper tiện lợi): kiểm tra toàn bộ mảng frame (chuẩn & đảo byte).
        /// </summary>
        public static bool VerifyCrc16Flexible(byte[] frameWithCrc)
        {
            if (frameWithCrc == null || frameWithCrc.Length < 4) return false;
            return CheckModbusRtuCrc(frameWithCrc, 0, frameWithCrc.Length);
        }

        /// <summary>
        /// Đa thức CRC-16/CCITT (CRC-16-CCITT / XModem nghịch đảo): X^16 + X^12 + X^5 + 1 (0x1021),
        /// giá trị khởi tạo 0xFFFF. Đây là mã kiểm tra dùng cho khung đóng gói của ESP32
        /// (Header 0xA5 + Payload) theo chuẩn reference DemoAppWPF.
        /// </summary>
        public const ushort CcittPolynomial = 0x1021;

        /// <summary>
        /// Tính mã CRC-16/CCITT (Poly 0x1021, Init 0xFFFF) cho một phân đoạn trong mảng byte.
        /// Thuật toán dịch bit trái (MSB-first) chuẩn CRC-16/CCITT.
        /// </summary>
        public static ushort CalculateCrc16Ccitt(byte[] data, int offset, int length)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (offset < 0 || length < 0 || offset + length > data.Length)
                throw new ArgumentOutOfRangeException(nameof(length), "Phạm vi offset và length vượt quá kích thước mảng byte.");

            ushort crc = InitialValue;

            for (int i = offset; i < offset + length; i++)
            {
                crc ^= (ushort)(data[i] << 8);
                for (int bit = 0; bit < 8; bit++)
                {
                    if ((crc & 0x8000) != 0)
                    {
                        crc = (ushort)((crc << 1) ^ CcittPolynomial);
                    }
                    else
                    {
                        crc = (ushort)(crc << 1);
                    }
                }
            }

            return crc;
        }

        /// <summary>
        /// Kiểm tra tính toàn vẹn khung tin ESP32 đóng gói theo chuẩn CRC-16/CCITT.
        /// 2 byte cuối khung phải khớp với mã CRC-16/CCITT tính toán trên toàn bộ phần trước đó.
        /// </summary>
        public static bool VerifyCrc16Ccitt(byte[] frameWithCrc)
        {
            if (frameWithCrc == null || frameWithCrc.Length < 4) return false;

            int payloadLength = frameWithCrc.Length - 2;
            ushort calculatedCrc = CalculateCrc16Ccitt(frameWithCrc, 0, payloadLength);

            ushort receivedCrc = (ushort)(frameWithCrc[payloadLength] | (frameWithCrc[payloadLength + 1] << 8));

            return calculatedCrc == receivedCrc;
        }
    }
}