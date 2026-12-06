using System;

namespace MangTruyenThong.Utils
{
    /// <summary>
    /// Tiện ích tính toán và kiểm tra Checksum bù 1 (One's Complement Sum)
    /// cho tầng mạng IPv4 (RFC 791) và tầng giao vận TCP (RFC 793) trong khung tin Ethernet công nghiệp (Modbus TCP).
    /// </summary>
    public static class TcpChecksumUtility
    {
        /// <summary>
        /// Tính toán trường Header Checksum của gói tin IPv4 (RFC 791).
        /// Thuật toán: Cộng bù 1 (1's complement sum) tất cả các từ 16-bit trong Header IP (với trường Checksum coi như = 0).
        /// </summary>
        /// <param name="packet">Mảng byte chứa gói tin.</param>
        /// <param name="ipOffset">Vị trí bắt đầu của IPv4 Header (thường là byte 14 sau Ethernet Header).</param>
        /// <param name="ipLength">Độ dài của IPv4 Header (thường là 20 bytes cho header không có Options).</param>
        /// <returns>Mã Checksum IPv4 16-bit (ushort) theo thứ tự mạng Network Byte Order (Big Endian).</returns>
        public static ushort CalculateIPv4Checksum(byte[] packet, int ipOffset = 0, int ipLength = 20)
        {
            if (packet == null) throw new ArgumentNullException(nameof(packet));
            if (ipOffset < 0 || ipLength < 20 || ipOffset + ipLength > packet.Length)
                throw new ArgumentOutOfRangeException(nameof(ipLength), "Header IPv4 không hợp lệ hoặc nằm ngoài mảng dữ liệu.");

            uint sum = 0;

            // Header Checksum nằm ở byte thứ 10 và 11 của IPv4 Header (ipOffset + 10, ipOffset + 11)
            for (int i = 0; i < ipLength; i += 2)
            {
                if (i == 10)
                {
                    // Bỏ qua trường Checksum hiện tại (coi như 0x0000)
                    continue;
                }

                ushort word16 = (ushort)((packet[ipOffset + i] << 8) | packet[ipOffset + i + 1]);
                sum += word16;
            }

            // Gấp các bit tràn (Carry bits) vào 16-bit thấp
            while ((sum >> 16) != 0)
            {
                sum = (sum & 0xFFFF) + (sum >> 16);
            }

            // Lấy phần bù 1 (Bitwise NOT)
            return (ushort)~sum;
        }

        /// <summary>
        /// Xác thực tính toàn vẹn của Header IPv4.
        /// Tổng bù 1 của toàn bộ 20 bytes IPv4 Header (kể cả giá trị checksum đã ghi sẵn) phải bằng 0xFFFF (hoặc 0x0000).
        /// </summary>
        /// <param name="packet">Mảng byte chứa gói tin.</param>
        /// <param name="ipOffset">Vị trí bắt đầu của IPv4 Header.</param>
        /// <param name="ipLength">Độ dài của IPv4 Header (mặc định 20 bytes).</param>
        /// <returns>True nếu Checksum IPv4 hợp lệ; False nếu phát hiện sai lệch bit.</returns>
        public static bool VerifyIPv4Checksum(byte[] packet, int ipOffset = 0, int ipLength = 20)
        {
            if (packet == null || packet.Length < ipOffset + ipLength || ipLength < 20)
                return false;

            ushort receivedChecksum = (ushort)((packet[ipOffset + 10] << 8) | packet[ipOffset + 11]);
            ushort calculatedChecksum = CalculateIPv4Checksum(packet, ipOffset, ipLength);

            return receivedChecksum == calculatedChecksum;
        }

        /// <summary>
        /// Tính toán mã kiểm tra TCP Checksum (RFC 793).
        /// TCP Checksum bao quát 3 phần:
        /// 1. Pseudo Header 12 bytes (Src IP [4], Dst IP [4], Zero [1], Protocol=6 [1], TCP Length [2]).
        /// 2. TCP Header 20 bytes (với trường Checksum tại byte 16-17 được coi là 0x0000).
        /// 3. TCP Data/Payload (MBAP Header + Modbus PDU). Nếu số byte lẻ, tự động đệm byte 0 vào cuối.
        /// </summary>
        /// <param name="packet">Mảng byte chứa toàn bộ khung Ethernet hoặc chuỗi IP/TCP.</param>
        /// <param name="ipOffset">Vị trí bắt đầu của IPv4 Header.</param>
        /// <param name="tcpOffset">Vị trí bắt đầu của TCP Segment.</param>
        /// <param name="tcpLength">Tổng chiều dài TCP (bao gồm TCP Header + Payload).</param>
        /// <returns>Giá trị TCP Checksum 16-bit.</returns>
        public static ushort CalculateTcpChecksum(byte[] packet, int ipOffset, int tcpOffset, int tcpLength)
        {
            if (packet == null) throw new ArgumentNullException(nameof(packet));
            if (ipOffset < 0 || tcpOffset < 0 || tcpLength < 20 || tcpOffset + tcpLength > packet.Length)
                throw new ArgumentOutOfRangeException(nameof(tcpLength), "Phân đoạn TCP không hợp lệ.");

            uint sum = 0;

            // -------------------------------------------------------------
            // 1. PSEUDO HEADER (12 Bytes)
            // -------------------------------------------------------------
            // Source IP (4 bytes: ipOffset + 12 .. 15)
            sum += (ushort)((packet[ipOffset + 12] << 8) | packet[ipOffset + 13]);
            sum += (ushort)((packet[ipOffset + 14] << 8) | packet[ipOffset + 15]);

            // Destination IP (4 bytes: ipOffset + 16 .. 19)
            sum += (ushort)((packet[ipOffset + 16] << 8) | packet[ipOffset + 17]);
            sum += (ushort)((packet[ipOffset + 18] << 8) | packet[ipOffset + 19]);

            // Reserved (0x00) + Protocol (0x06: TCP) -> 0x0006
            byte protocol = packet[ipOffset + 9]; // Protocol byte in IP header
            sum += (ushort)protocol;

            // TCP Length (2 bytes)
            sum += (ushort)tcpLength;

            // -------------------------------------------------------------
            // 2. TCP HEADER & PAYLOAD
            // -------------------------------------------------------------
            // TCP Checksum nằm ở byte thứ 16-17 của TCP Header (tcpOffset + 16, tcpOffset + 17)
            int i = 0;
            while (i < tcpLength - 1)
            {
                if (i == 16)
                {
                    // Bỏ qua trường TCP Checksum hiện tại (coi như 0x0000)
                    i += 2;
                    continue;
                }

                ushort word16 = (ushort)((packet[tcpOffset + i] << 8) | packet[tcpOffset + i + 1]);
                sum += word16;
                i += 2;
            }

            // Nếu độ dài TCP là số lẻ (lẻ 1 byte payload cuối), đệm 0 vào byte thấp
            if (i < tcpLength)
            {
                ushort oddByteWord = (ushort)(packet[tcpOffset + i] << 8);
                sum += oddByteWord;
            }

            // Gấp các bit tràn vào 16-bit
            while ((sum >> 16) != 0)
            {
                sum = (sum & 0xFFFF) + (sum >> 16);
            }

            return (ushort)~sum;
        }

        /// <summary>
        /// Xác thực trường Checksum trong TCP Segment đối chiếu với Pseudo-Header và Payload.
        /// </summary>
        /// <param name="packet">Mảng byte chứa gói tin.</param>
        /// <param name="ipOffset">Vị trí bắt đầu của IPv4 Header.</param>
        /// <param name="tcpOffset">Vị trí bắt đầu của TCP Segment.</param>
        /// <param name="tcpLength">Tổng chiều dài TCP.</param>
        /// <returns>True nếu Checksum TCP trùng khớp; False nếu bị sai lệch dữ liệu.</returns>
        public static bool VerifyTcpChecksum(byte[] packet, int ipOffset, int tcpOffset, int tcpLength)
        {
            if (packet == null || packet.Length < tcpOffset + tcpLength || tcpLength < 20)
                return false;

            ushort receivedChecksum = (ushort)((packet[tcpOffset + 16] << 8) | packet[tcpOffset + 17]);
            ushort calculatedChecksum = CalculateTcpChecksum(packet, ipOffset, tcpOffset, tcpLength);

            return receivedChecksum == calculatedChecksum;
        }
    }
}
