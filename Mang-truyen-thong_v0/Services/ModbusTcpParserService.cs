using System;
using System.Collections.Generic;
using System.Linq;
using MangTruyenThong.Models;
using MangTruyenThong.Utils;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Triển khai dịch vụ bóc tách phân tích khung tin Ethernet công nghiệp (Modbus TCP).
    /// Chia tách mảng byte thành 4 khối cấu trúc chuẩn:
    /// - Khối 1: MAC Header (14 bytes)
    /// - Khối 2: IP Header (20 bytes)
    /// - Khối 3: TCP Header (20 bytes)
    /// - Khối 4: MBAP/Modbus Payload
    /// Sử dụng TcpChecksumUtility để kiểm tra tính toàn vẹn và set trạng thái Status = "Lỗi Checksum" nếu sai lệch.
    /// </summary>
    public class ModbusTcpParserService : IEthernetParserService
    {
        public ParsedEthernetFrame ParseFrame(byte[] rawData)
        {
            if (rawData == null || rawData.Length == 0)
            {
                return new ParsedEthernetFrame
                {
                    IsValid = false,
                    StatusText = "Khung Trống",
                    ParsedSummary = "Không có dữ liệu byte nào được cung cấp."
                };
            }

            var frame = new ParsedEthernetFrame
            {
                RawBytes = rawData,
                Length = rawData.Length,
                RawHexString = BitConverter.ToString(rawData).Replace("-", " "),
                Timestamp = DateTime.Now
            };

            // TRƯỜNG HỢP 1: KHUNG ETHERNET ĐẦY ĐỦ (>= 54 Bytes: MAC 14B + IP 20B + TCP 20B + MBAP)
            if (rawData.Length >= 54)
            {
                ParseFullEthernetFrame(frame, rawData);
            }
            // TRƯỜNG HỢP 2: GÓI TIN TẦNG ỨNG DỤNG MBAP THUẦN (7 Bytes MBAP + Function Code + Data)
            else if (rawData.Length >= 7)
            {
                ParseApplicationLayerMbap(frame, rawData);
            }
            // TRƯỜNG HỢP 3: KHUNG KHÔNG ĐỦ ĐỘ DÀI TỐI THIỂU
            else
            {
                frame.IsValid = false;
                frame.StatusText = "Lỗi Kích Thước";
                frame.ParsedSummary = $"Độ dài khung {rawData.Length} bytes không đủ để bóc tách MBAP Header (tối thiểu 7 bytes).";
            }

            return frame;
        }

        private void ParseFullEthernetFrame(ParsedEthernetFrame frame, byte[] data)
        {
            var lines = new List<string>();

            // =========================================================================
            // KHỐI 1: MAC HEADER (14 Bytes: Offset 0..13)
            // =========================================================================
            frame.MacHeaderBytes = data.Take(14).ToArray();
            frame.DestinationMac = FormatMacAddress(data, 0);
            frame.SourceMac = FormatMacAddress(data, 6);
            frame.EtherType = (ushort)((data[12] << 8) | data[13]);

            lines.Add("┌── [KHỐI 1: TẦNG LIÊN KẾT DỮ LIỆU - ETHERNET MAC HEADER (14 BYTES)]");
            lines.Add($"│   ├─ Destination MAC : {frame.DestinationMac}");
            lines.Add($"│   ├─ Source MAC      : {frame.SourceMac}");
            lines.Add($"│   └─ EtherType       : 0x{frame.EtherType:X4} ({(frame.EtherType == 0x0800 ? "IPv4 Protocol" : "Khác")})");

            // =========================================================================
            // KHỐI 2: IP HEADER (20 Bytes: Offset 14..33)
            // =========================================================================
            frame.IpHeaderBytes = data.Skip(14).Take(20).ToArray();
            frame.IpVersion = (byte)((data[14] >> 4) & 0x0F);
            frame.IpHeaderLength = (byte)((data[14] & 0x0F) * 4);
            frame.IpTotalLength = (ushort)((data[16] << 8) | data[17]);
            frame.IpIdentification = (ushort)((data[18] << 8) | data[19]);
            frame.TimeToLive = data[22];
            frame.IpProtocol = data[23];
            frame.IpChecksum = (ushort)((data[24] << 8) | data[25]);
            frame.SourceIp = $"{data[26]}.{data[27]}.{data[28]}.{data[29]}";
            frame.DestinationIp = $"{data[30]}.{data[31]}.{data[32]}.{data[33]}";

            // Kiểm tra IP Checksum bằng TcpChecksumUtility
            frame.CalculatedIpChecksum = TcpChecksumUtility.CalculateIPv4Checksum(data, 14, 20);
            frame.IsIpChecksumValid = TcpChecksumUtility.VerifyIPv4Checksum(data, 14, 20);

            lines.Add("├── [KHỐI 2: TẦNG MẠNG - IPV4 HEADER (20 BYTES)]");
            lines.Add($"│   ├─ Source IP       : {frame.SourceIp}");
            lines.Add($"│   ├─ Destination IP  : {frame.DestinationIp}");
            lines.Add($"│   ├─ Protocol        : 0x{frame.IpProtocol:X2} ({(frame.IpProtocol == 6 ? "TCP" : "Khác")}) | TTL: {frame.TimeToLive}");
            lines.Add($"│   ├─ Total Length    : {frame.IpTotalLength} Bytes | ID: 0x{frame.IpIdentification:X4}");
            lines.Add($"│   └─ IP Checksum     : 0x{frame.IpChecksum:X4} [{(frame.IsIpChecksumValid ? "HỢP LỆ (OK)" : $"SAI LỆCH! Tính toán: 0x{frame.CalculatedIpChecksum:X4}")}]");

            // =========================================================================
            // KHỐI 3: TCP HEADER (20 Bytes: Offset 34..53)
            // =========================================================================
            frame.TcpHeaderBytes = data.Skip(34).Take(20).ToArray();
            frame.SourcePort = (ushort)((data[34] << 8) | data[35]);
            frame.TcpSequenceNumber = (uint)((data[38] << 24) | (data[39] << 16) | (data[40] << 8) | data[41]);
            frame.TcpAcknowledgmentNumber = (uint)((data[42] << 24) | (data[43] << 16) | (data[44] << 8) | data[45]);
            frame.DataOffsetBytes = (byte)(((data[46] >> 4) & 0x0F) * 4);
            frame.TcpFlags = (ushort)(((data[46] & 0x0F) << 8) | data[47]);
            frame.WindowSize = (ushort)((data[48] << 8) | data[49]);
            frame.TcpChecksum = (ushort)((data[50] << 8) | data[51]);

            // Kiểm tra TCP Checksum bằng TcpChecksumUtility
            int tcpLength = data.Length - 34;
            frame.CalculatedTcpChecksum = TcpChecksumUtility.CalculateTcpChecksum(data, 14, 34, tcpLength);
            frame.IsTcpChecksumValid = TcpChecksumUtility.VerifyTcpChecksum(data, 14, 34, tcpLength);

            lines.Add("├── [KHỐI 3: TẦNG GIAO VẬN - TCP HEADER (20 BYTES)]");
            lines.Add($"│   ├─ Source Port     : {frame.SourcePort}");
            lines.Add($"│   ├─ Dest Port       : {frame.DestinationPort} (Modbus TCP Port 502)");
            lines.Add($"│   ├─ Seq: {frame.TcpSequenceNumber} | Ack: {frame.TcpAcknowledgmentNumber} | Window: {frame.WindowSize}");
            lines.Add($"│   └─ TCP Checksum    : 0x{frame.TcpChecksum:X4} [{(frame.IsTcpChecksumValid ? "HỢP LỆ (OK)" : $"SAI LỆCH! Tính toán: 0x{frame.CalculatedTcpChecksum:X4}")}]");

            // =========================================================================
            // KHỐI 4: MBAP HEADER & MODBUS PAYLOAD (Offset 54..End)
            // =========================================================================
            int payloadOffset = 54;
            int payloadLength = data.Length - payloadOffset;
            frame.ModbusPayloadBytes = data.Skip(payloadOffset).ToArray();

            if (payloadLength >= 7)
            {
                frame.TransactionId = (ushort)((data[payloadOffset] << 8) | data[payloadOffset + 1]);
                frame.ProtocolId = (ushort)((data[payloadOffset + 2] << 8) | data[payloadOffset + 3]);
                frame.MbapLength = (ushort)((data[payloadOffset + 4] << 8) | data[payloadOffset + 5]);
                frame.UnitId = data[payloadOffset + 6];

                if (payloadLength >= 8)
                {
                    frame.FunctionCode = data[payloadOffset + 7];
                    frame.FunctionDescription = ModbusDictionary.GetFunctionDescription(frame.FunctionCode);
                    frame.ModbusData = data.Skip(payloadOffset + 8).ToArray();
                }

                lines.Add("└── [KHỐI 4: TẦNG ỨNG DỤNG - MBAP HEADER & MODBUS PDU]");
                lines.Add($"    ├─ Transaction ID  : 0x{frame.TransactionId:X4} ({frame.TransactionId})");
                lines.Add($"    ├─ Protocol ID     : 0x{frame.ProtocolId:X4} (Modbus TCP = 0)");
                lines.Add($"    ├─ Length Field    : {frame.MbapLength} Bytes");
                lines.Add($"    ├─ Unit ID         : 0x{frame.UnitId:X2} ({frame.UnitId})");
                lines.Add($"    ├─ Function Code   : 0x{frame.FunctionCode:X2} -> {frame.FunctionDescription}");
                lines.Add($"    └─ Modbus Data     : {(frame.ModbusData.Length > 0 ? BitConverter.ToString(frame.ModbusData).Replace("-", " ") : "(Không có)")}");

                frame.SourceDestination = $"{frame.SourceIp}:{frame.SourcePort} → {frame.DestinationIp}:{frame.DestinationPort}";
                frame.FrameType = $"Modbus TCP [FC: 0x{frame.FunctionCode:X2}]";
                frame.ParsedSummary = $"[Trans: 0x{frame.TransactionId:X4}] Unit: {frame.UnitId} | {frame.FunctionDescription}";
            }
            else
            {
                lines.Add("└── [KHỐI 4: TẦNG ỨNG DỤNG - MBAP PAYLOAD]");
                lines.Add($"    └─ Payload Thô     : {BitConverter.ToString(frame.ModbusPayloadBytes).Replace("-", " ")}");
                frame.SourceDestination = $"{frame.SourceIp} → {frame.DestinationIp}";
                frame.FrameType = "Ethernet TCP Packet";
                frame.ParsedSummary = $"Khung TCP thông thường ({payloadLength} bytes payload)";
            }

            // =========================================================================
            // KẾT LUẬN TOÀN VẸN & STATUS
            // =========================================================================
            if (!frame.IsIpChecksumValid || !frame.IsTcpChecksumValid)
            {
                frame.IsValid = false;
                frame.StatusText = "Lỗi Checksum";
                string errDetail = !frame.IsIpChecksumValid && !frame.IsTcpChecksumValid
                    ? "Sai lệch cả IP và TCP Checksum!"
                    : (!frame.IsIpChecksumValid ? "Sai lệch IP Checksum!" : "Sai lệch TCP Checksum!");
                frame.ParsedSummary = $"[CẢNH BÁO] {errDetail} {frame.ParsedSummary}";
            }
            else
            {
                frame.IsValid = true;
                frame.StatusText = "OK (Checksum hợp lệ)";
            }

            frame.InspectorLines = lines;
        }

        private void ParseApplicationLayerMbap(ParsedEthernetFrame frame, byte[] data)
        {
            var lines = new List<string>();

            // Dữ liệu chỉ chứa MBAP + PDU (tầng ứng dụng thuần)
            frame.TransactionId = (ushort)((data[0] << 8) | data[1]);
            frame.ProtocolId = (ushort)((data[2] << 8) | data[3]);
            frame.MbapLength = (ushort)((data[4] << 8) | data[5]);
            frame.UnitId = data[6];

            if (data.Length >= 8)
            {
                frame.FunctionCode = data[7];
                frame.FunctionDescription = ModbusDictionary.GetFunctionDescription(frame.FunctionCode);
                frame.ModbusData = data.Skip(8).ToArray();
            }

            lines.Add("┌── [TẦNG LIÊN KẾT / MẠNG / GIAO VẬN: ETHERNET TCP/IP]");
            lines.Add("│   └─ Chế độ giám sát ứng dụng: Gói tin MBAP thuần (Loopback/Direct Socket)");
            lines.Add("└── [TẦNG ỨNG DỤNG - MBAP HEADER & MODBUS PDU]");
            lines.Add($"    ├─ Transaction ID  : 0x{frame.TransactionId:X4} ({frame.TransactionId})");
            lines.Add($"    ├─ Protocol ID     : 0x{frame.ProtocolId:X4} (Modbus TCP)");
            lines.Add($"    ├─ Length Field    : {frame.MbapLength} Bytes");
            lines.Add($"    ├─ Unit ID         : 0x{frame.UnitId:X2} (PLC / Server)");
            lines.Add($"    ├─ Function Code   : 0x{frame.FunctionCode:X2} -> {frame.FunctionDescription}");
            lines.Add($"    └─ Modbus Data     : {(frame.ModbusData.Length > 0 ? BitConverter.ToString(frame.ModbusData).Replace("-", " ") : "(Không có)")}");

            frame.SourceDestination = "192.168.1.10:502 ⇄ 192.168.1.20:502";
            frame.FrameType = $"Modbus TCP [FC: 0x{frame.FunctionCode:X2}]";
            frame.ParsedSummary = $"[Trans: 0x{frame.TransactionId:X4}] Unit: {frame.UnitId} | {frame.FunctionDescription}";
            frame.IsValid = true;
            frame.StatusText = "OK";
            frame.InspectorLines = lines;
        }

        private static string FormatMacAddress(byte[] data, int offset)
        {
            if (data == null || data.Length < offset + 6) return "00:00:00:00:00:00";
            return $"{data[offset]:X2}:{data[offset + 1]:X2}:{data[offset + 2]:X2}:{data[offset + 3]:X2}:{data[offset + 4]:X2}:{data[offset + 5]:X2}";
        }
    }
}
