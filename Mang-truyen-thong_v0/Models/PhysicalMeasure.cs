namespace MangTruyenThong.Models
{
    /// <summary>
    /// Một số đo trong khối "Đối chiếu vật lý" của cửa sổ giải mã gói tin.
    ///
    /// Nguyên tắc trình bày (rất quan trọng về mặt liêm chính khoa học):
    ///   • IsMeasured = true  → con số DO THỰC SỰ đo được từ phần cứng
    ///                          (ngoại vi RMT của ESP32, hoặc do bộ giải mã tính ra
    ///                           từ dữ liệu thô đã đo).
    ///   • IsStandard = true   → con số lấy từ TIÊU CHUẨN / manual (ví dụ công thức
    ///                          khoảng lặng t3.5 của Modbus RTU). KHÔNG phải số đo.
    ///
    /// Tuyệt đối không hiển thị con số nào không thuộc 2 nhóm này.
    /// </summary>
    public sealed class PhysicalMeasure
    {
        /// <summary>Tên thông số (VD: "Thời lượng khung trên bus").</summary>
        public string Label { get; set; } = string.Empty;

        /// <summary>Giá trị kèm đơn vị (VD: "1.75 ms", "9600 bps").</summary>
        public string Value { get; set; } = string.Empty;

        /// <summary>true nếu đây là số đo thực tế từ phần cứng.</summary>
        public bool IsMeasured { get; set; }

        /// <summary>true nếu đây là giá trị lấy từ tiêu chuẩn / manual để đối chiếu.</summary>
        public bool IsStandard { get; set; }

        public PhysicalMeasure() { }

        public PhysicalMeasure(string label, string value, bool isMeasured, bool isStandard = false)
        {
            Label = label;
            Value = value;
            IsMeasured = isMeasured;
            IsStandard = isStandard;
        }
    }
}
