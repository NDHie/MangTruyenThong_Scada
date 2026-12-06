using System;
using System.Collections.Generic;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Từ điển tra cứu ánh xạ chuẩn mã Hex sang định danh ngữ nghĩa kỹ thuật của giao thức Modbus (RTU & TCP).
    /// Hỗ trợ tra cứu Function Code, Exception Code và phân tích trường PDU.
    /// </summary>
    public static class ModbusDictionary
    {
        /// <summary>
        /// Bảng ánh xạ mã Function Code chuẩn Modbus (0x01 đến 0x2B) sang văn bản giải thích ý nghĩa sư phạm.
        /// </summary>
        public static readonly IReadOnlyDictionary<byte, string> FunctionDescriptions = new Dictionary<byte, string>
        {
            [0x01] = "Đọc trạng thái Coils (Read Coils / Ngõ ra số DO)",
            [0x02] = "Đọc ngõ vào rời rạc (Read Discrete Inputs / Ngõ vào số DI)",
            [0x03] = "Đọc thanh ghi giữ (Read Holding Registers / Vùng nhớ 40001+)",
            [0x04] = "Đọc thanh ghi đầu vào (Read Input Registers / Vùng nhớ 30001+)",
            [0x05] = "Ghi một Coil đơn (Write Single Coil / Bật/Tắt 1 ngõ ra)",
            [0x06] = "Ghi một thanh ghi đơn (Write Single Register / Ghi 1 Word)",
            [0x07] = "Đọc trạng thái ngoại lệ (Read Exception Status)",
            [0x08] = "Chẩn đoán đường truyền nối tiếp (Diagnostics / Loopback Sub-function)",
            [0x0B] = "Lấy bộ đếm sự kiện truyền thông (Get Comm Event Counter)",
            [0x0C] = "Lấy nhật ký sự kiện truyền thông (Get Comm Event Log)",
            [0x0F] = "Ghi nhiều Coils liên tiếp (Write Multiple Coils / Cụm DO)",
            [0x10] = "Ghi nhiều thanh ghi liên tiếp (Write Multiple Registers / Cụm AO/Memory)",
            [0x11] = "Báo cáo định danh trạm (Report Slave ID / PLC Model)",
            [0x14] = "Đọc bản ghi tệp (Read File Record)",
            [0x15] = "Ghi bản ghi tệp (Write File Record)",
            [0x16] = "Ghi thanh ghi theo mặt nạ bit (Mask Write Register)",
            [0x17] = "Đọc và Ghi đồng thời thanh ghi (Read/Write Multiple Registers)",
            [0x2B] = "Đọc thông tin nhận diện thiết bị (Encapsulated Interface / Read Device Identification)"
        };

        /// <summary>
        /// Bảng ánh xạ mã Exception Code (Mã lỗi trả về từ thiết bị Modbus Slave / Server)
        /// </summary>
        public static readonly IReadOnlyDictionary<byte, string> ExceptionDescriptions = new Dictionary<byte, string>
        {
            [0x01] = "0x01: Mã hàm không được hỗ trợ (Illegal Function)",
            [0x02] = "0x02: Địa chỉ thanh ghi không hợp lệ hoặc nằm ngoài dải (Illegal Data Address)",
            [0x03] = "0x03: Giá trị dữ liệu trong trường tham số không hợp lệ (Illegal Data Value)",
            [0x04] = "0x04: Lỗi phần cứng không thể phục hồi tại trạm thứ cấp (Slave Device Failure)",
            [0x05] = "0x05: Đã tiếp nhận yêu cầu nhưng xử lý mất nhiều thời gian (Acknowledge)",
            [0x06] = "0x06: Thiết bị thứ cấp đang bận thực thi tác vụ khác (Slave Device Busy)",
            [0x08] = "0x08: Lỗi kiểm tra tính chẵn lẻ vùng nhớ mở rộng (Memory Parity Error)",
            [0x0A] = "0x0A: Đường truyền Gateway không khả dụng (Gateway Path Unavailable)",
            [0x0B] = "0x0B: Thiết bị đích sau Gateway không phản hồi (Gateway Target Device Failed to Respond)"
        };

        /// <summary>
        /// Lấy chuỗi mô tả ý nghĩa ngữ cảnh cho mã hàm Modbus.
        /// Tự động phát hiện phản hồi báo lỗi ngoại lệ (Exception Response: Bit cao nhất = 1, FC >= 0x80).
        /// </summary>
        /// <param name="functionCode">Byte mã hàm (VD: 0x03, 0x10, 0x83).</param>
        /// <returns>Chuỗi mô tả chi tiết tiếng Việt chuẩn hóa.</returns>
        public static string GetFunctionDescription(byte functionCode)
        {
            // Trường hợp phản hồi lỗi (Exception Response): MSB = 1 (FC = BaseFC + 0x80)
            if (functionCode >= 0x80)
            {
                byte baseCode = (byte)(functionCode & 0x7F);
                string baseName = FunctionDescriptions.TryGetValue(baseCode, out var name)
                    ? name
                    : $"Hàm gốc 0x{baseCode:X2}";
                return $"[EXCEPTION RESPONSE] Báo lỗi thực thi cho {baseName}";
            }

            return FunctionDescriptions.TryGetValue(functionCode, out var desc)
                ? desc
                : $"Hàm chức năng chuyên biệt nhà sản xuất (0x{functionCode:X2})";
        }

        /// <summary>
        /// Lấy chuỗi mô tả ý nghĩa mã lỗi ngoại lệ Modbus Exception.
        /// </summary>
        /// <param name="exceptionCode">Byte mã lỗi (VD: 0x01, 0x02, 0x03).</param>
        /// <returns>Chuỗi giải thích nguyên nhân lỗi.</returns>
        public static string GetExceptionDescription(byte exceptionCode)
        {
            return ExceptionDescriptions.TryGetValue(exceptionCode, out var desc)
                ? desc
                : $"Mã ngoại lệ không xác định (0x{exceptionCode:X2})";
        }
    }
}
