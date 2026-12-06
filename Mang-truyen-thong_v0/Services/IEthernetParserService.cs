using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Giao diện dịch vụ phân tích và bóc tách khung tin Ethernet công nghiệp (Modbus TCP)
    /// Hỗ trợ chia tách thành 4 khối: MAC Header (14 bytes), IP Header (20 bytes), TCP Header (20 bytes), MBAP/Modbus Payload
    /// và kiểm soát lỗi toàn vẹn Checksum.
    /// </summary>
    public interface IEthernetParserService
    {
        /// <summary>
        /// Bóc tách khung tin Ethernet thành 4 khối cấu trúc kỹ thuật và đối soát tính toàn vẹn Checksum.
        /// </summary>
        /// <param name="rawData">Mảng byte dữ liệu thô của gói tin.</param>
        /// <returns>Khung tin Ethernet hoàn chỉnh đã bóc tách (kế thừa NetworkFrameItem).</returns>
        ParsedEthernetFrame ParseFrame(byte[] rawData);
    }
}
