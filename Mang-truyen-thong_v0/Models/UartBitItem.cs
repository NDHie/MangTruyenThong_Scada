namespace MangTruyenThong.Models
{
    /// <summary>
    /// Loại bit trong một khung ký tự truyền nối tiếp UART
    /// </summary>
    public enum UartBitType
    {
        Idle,
        Start,
        Data,
        Parity,
        Stop
    }

    /// <summary>
    /// Đại diện cho một bit vật lý/logic trong khung UART phân tích từ tín hiệu Sniffer
    /// </summary>
    public class UartBitItem
    {
        /// <summary>
        /// Vị trí thứ tự của bit trong toàn bộ khung tin (0, 1, 2, ...)
        /// </summary>
        public int BitIndex { get; set; }

        /// <summary>
        /// Loại bit: Idle, Start, Data, Parity, Stop
        /// </summary>
        public UartBitType BitType { get; set; }

        /// <summary>
        /// Mức logic nhị phân (true = 1 / Mark / High, false = 0 / Space / Low)
        /// </summary>
        public bool LogicLevel { get; set; }

        /// <summary>
        /// Giá trị điện áp ước tính trên đường truyền vật lý (ví dụ: +3.3V / 0V cho UART TTL hoặc +5V / -5V cho RS232 / RS485 Differential)
        /// </summary>
        public double VoltageEstimate { get; set; }

        /// <summary>
        /// Vị trí byte trong khung tin mà bit này trực thuộc (0 = Slave ID, 1 = Function Code, ...)
        /// </summary>
        public int ByteIndex { get; set; }

        /// <summary>
        /// Vị trí bit trong byte dữ liệu (0 đến 7 đối với Data bit, -1 đối với Start/Parity/Stop)
        /// </summary>
        public int BitInByte { get; set; } = -1;

        /// <summary>
        /// Chuỗi mô tả chi tiết phục vụ hiển thị Tooltip / Popup khi người dùng click vào điểm sóng trên đồ thị
        /// </summary>
        public string Description { get; set; } = string.Empty;

        public UartBitItem() { }

        public UartBitItem(int bitIndex, UartBitType bitType, bool logicLevel, double voltageEstimate, string description, int byteIndex = 0, int bitInByte = -1)
        {
            BitIndex = bitIndex;
            BitType = bitType;
            LogicLevel = logicLevel;
            VoltageEstimate = voltageEstimate;
            Description = description;
            ByteIndex = byteIndex;
            BitInByte = bitInByte;
        }

        public override string ToString()
        {
            return $"Bit {BitIndex}: {BitType} = {(LogicLevel ? "1" : "0")} ({VoltageEstimate:F1}V) - {Description}";
        }
    }
}
