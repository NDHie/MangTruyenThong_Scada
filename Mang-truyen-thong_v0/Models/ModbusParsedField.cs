using System;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Một dòng trong bảng "PHÂN RÃ GÓI TIN" (Packet Deconstruction).
    /// Đại diện cho một trường Modbus RTU: Slave ID, Function Code, Start Address, Quantity,
    /// Byte Count, Register Data, Exception Code, CRC-16...
    /// </summary>
    public class ModbusParsedField
    {
        /// <summary>
        /// Tên trường (VD: "Slave ID", "Function Code", "Start Address", "Quantity",
        /// "Register #1", "Exception Code", "CRC-16")
        /// </summary>
        public string Field { get; set; } = string.Empty;

        /// <summary>
        /// Nhóm phân loại của trường (VD: "Starting Address", "Quantity", "Byte Count",
        /// "Register Data", "Exception Code", "CRC-16") — dùng để gom nhóm và tô màu.
        /// </summary>
        public string Category { get; set; } = string.Empty;

        /// <summary>
        /// Index byte bắt đầu của trường trong khung tin (0-based)
        /// </summary>
        public int ByteStart { get; set; }

        /// <summary>
        /// Số byte mà trường chiếm (VD: 1 cho Exception Code, 2 cho Start Address)
        /// </summary>
        public int ByteCount { get; set; } = 1;

        /// <summary>
        /// Giá trị Hex của trường, cách nhau bởi dấu cách (VD: "03 E8", "1E")
        /// </summary>
        public string HexValue { get; set; } = string.Empty;

        /// <summary>
        /// Giá trị thập phân đã gộp các byte (VD: 1000 cho 0x03E8). Null nếu không gộp được.
        /// </summary>
        public int? DecValue { get; set; }

        /// <summary>
        /// Giá trị kỹ thuật đã quy đổi theo hệ số thiết bị (VD: "30.0 °C", "50.00 Hz", "ON (0xFF00)")
        /// </summary>
        public string Engineering { get; set; } = string.Empty;

        /// <summary>
        /// Diễn giải chi tiết / cảnh báo cho trường (VD: "PV – Nhiệt độ hiện tại của TK4S")
        /// </summary>
        public string Note { get; set; } = string.Empty;

        /// <summary>
        /// Đánh dấu trường có vấn đề (CRC lỗi, Exception...) -> UI tô đỏ
        /// </summary>
        public bool IsError { get; set; }

        /// <summary>
        /// Nhãn hiển thị vị trí byte (VD: "Byte 2..3")
        /// </summary>
        public string BytesLabel => ByteCount > 1
            ? $"Byte {ByteStart}..{ByteStart + ByteCount - 1}"
            : $"Byte {ByteStart}";

        /// <summary>
        /// Chuỗi hiển thị cột Dec: rỗng nếu không có giá trị thập phân
        /// </summary>
        public string DecLabel => DecValue.HasValue ? DecValue.Value.ToString() : "—";

        /// <summary>
        /// Chuỗi hiển thị giá trị kỹ thuật: nếu không có thì hiển thị dấu gạch
        /// </summary>
        public string EngineeringLabel => string.IsNullOrEmpty(Engineering) ? "—" : Engineering;
    }
}
