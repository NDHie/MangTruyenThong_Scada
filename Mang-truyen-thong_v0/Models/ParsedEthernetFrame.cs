using System;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Đối tượng lưu trữ khung tin Ethernet công nghiệp (Modbus TCP) đã bóc tách thành 4 khối cấu trúc chuẩn:
    /// Khối 1: MAC Header (14 bytes)
    /// Khối 2: IP Header (20 bytes)
    /// Khối 3: TCP Header (20 bytes)
    /// Khối 4: MBAP Header & Modbus PDU Payload
    /// Kế thừa NetworkFrameItem để liên kết trực tiếp với DataGrid và Packet Inspector.
    /// </summary>
    public class ParsedEthernetFrame : NetworkFrameItem
    {
        #region Khối 1: MAC Header (14 Bytes)
        public byte[] MacHeaderBytes { get; set; } = Array.Empty<byte>();
        public string DestinationMac { get; set; } = "00:00:00:00:00:00";
        public string SourceMac { get; set; } = "00:00:00:00:00:00";
        public ushort EtherType { get; set; } = 0x0800; // 0x0800 = IPv4
        #endregion

        #region Khối 2: IP Header (20 Bytes)
        public byte[] IpHeaderBytes { get; set; } = Array.Empty<byte>();
        public byte IpVersion { get; set; } = 4;
        public byte IpHeaderLength { get; set; } = 20;
        public ushort IpTotalLength { get; set; }
        public ushort IpIdentification { get; set; }
        public byte TimeToLive { get; set; } = 64;
        public byte IpProtocol { get; set; } = 6; // 6 = TCP
        public ushort IpChecksum { get; set; }
        public ushort CalculatedIpChecksum { get; set; }
        public bool IsIpChecksumValid { get; set; } = true;
        public string SourceIp { get; set; } = "192.168.1.10";
        public string DestinationIp { get; set; } = "192.168.1.20";
        #endregion

        #region Khối 3: TCP Header (20 Bytes)
        public byte[] TcpHeaderBytes { get; set; } = Array.Empty<byte>();
        public ushort SourcePort { get; set; } = 502;
        public ushort DestinationPort { get; set; } = 502;
        public uint TcpSequenceNumber { get; set; }
        public uint TcpAcknowledgmentNumber { get; set; }
        public byte DataOffsetBytes { get; set; } = 20;
        public ushort TcpFlags { get; set; }
        public ushort WindowSize { get; set; }
        public ushort TcpChecksum { get; set; }
        public ushort CalculatedTcpChecksum { get; set; }
        public bool IsTcpChecksumValid { get; set; } = true;
        #endregion

        #region Khối 4: MBAP Header & Modbus Payload
        public byte[] ModbusPayloadBytes { get; set; } = Array.Empty<byte>();
        public ushort TransactionId { get; set; }
        public ushort ProtocolId { get; set; } // 0x0000 = Modbus TCP
        public ushort MbapLength { get; set; }
        public byte UnitId { get; set; } = 1;
        public new byte FunctionCode { get; set; }
        public new string FunctionDescription { get; set; } = string.Empty;
        public byte[] ModbusData { get; set; } = Array.Empty<byte>();
        #endregion

        public ParsedEthernetFrame()
        {
            Protocol = NetworkProtocolType.Ethernet;
        }
    }
}
