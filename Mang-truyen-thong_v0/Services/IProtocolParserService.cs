using System;
using System.IO.Ports;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Giao diện dịch vụ phân tích và bóc tách khung tin mạng công nghiệp cho 5 giao thức:
    /// Ethernet, RS-232, RS-485 (Modbus RTU), RS-422, và CAN Bus.
    /// </summary>
    public interface IProtocolParserService
    {
        /// <summary>
        /// Bóc tách khung tin Ethernet (Modbus TCP hoặc gói tin dữ liệu thô TCP/UDP)
        /// </summary>
        NetworkFrameItem ParseEthernetFrame(byte[] data, string sourceEndpoint, string destEndpoint, string direction = "Rx");

        /// <summary>
        /// Bóc tách khung tin RS-232 (Chuỗi ký tự điều khiển ASCII hoặc gói nhị phân điểm - điểm)
        /// </summary>
        NetworkFrameItem ParseRs232Frame(byte[] data, string direction = "Rx");

        /// <summary>
        /// Bóc tách khung tin RS-485 (Modbus RTU: Slave ID, Function Code, Data, CRC16)
        /// </summary>
        NetworkFrameItem ParseRs485ModbusFrame(byte[] data, string direction = "Rx");

        /// <summary>
        /// Bóc tách khung tin RS-422 (Giao tiếp toàn song công 4 dây vi sai)
        /// </summary>
        NetworkFrameItem ParseRs422Frame(byte[] data, string direction = "Rx");

        /// <summary>
        /// Bóc tách khung tin MELSEC (Mitsubishi FX Series) cho mạng RS-422
        /// </summary>
        NetworkFrameItem ParseMelsecFrame(byte[] data, byte channel = 0, string direction = "Rx", string detectedParity = "None (8N1)");

        /// <summary>
        /// Kiểm tra Checksum chuẩn của giao thức MELSEC FX (khử DLE escape 10 10 và so khớp)
        /// </summary>
        bool CheckMelsecSum(byte[] raw);


        /// <summary>
        /// Phân tích khung tin theo loại giao thức chỉ định
        /// </summary>
        NetworkFrameItem ParseFrame(byte[] data, NetworkProtocolType protocol, string direction = "Rx", string sourceDest = "");

        /// <summary>
        /// Tính toán mã kiểm tra CRC-16 chuẩn Modbus RTU (Polynomial: 0xA001, Initial: 0xFFFF)
        /// </summary>
        ushort CalculateModbusCrc16(byte[] data, int length);

        /// <summary>
        /// Kiểm tra tính hợp lệ của mã CRC-16 trong khung Modbus RTU
        /// </summary>
        bool ValidateModbusCrc(byte[] frameBytes);

        /// <summary>
        /// Chuyển đổi mảng byte sang chuỗi HEX cách nhau bởi dấu cách (VD: "01 03 00 00 00 02 C4 0B")
        /// </summary>
        string ToHexString(byte[] data);
    }
}
