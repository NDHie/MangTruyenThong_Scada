using System;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Đối tượng ánh xạ bản ghi bảng ModbusTelemetry trong SQLite (AnalyzerLog.db).
    /// Tuyệt đối không lưu mảng xung vật lý (Durations/Levels) để tối ưu dung lượng lưu trữ.
    /// </summary>
    public class ModbusTelemetryRecord
    {
        public long Id { get; set; }
        public DateTime Timestamp { get; set; }
        public string Direction { get; set; } = "TX";
        public int SlaveAddress { get; set; }
        public int FunctionCode { get; set; }
        public string ParsedValue { get; set; } = string.Empty;
        public string CrcStatus { get; set; } = "OK";
    }
}
