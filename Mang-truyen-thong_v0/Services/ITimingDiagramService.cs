using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Giao diện dịch vụ tái tạo giản đồ thời gian và cấu trúc khung tin công nghiệp (Timing Diagram Reconstruction)
    /// </summary>
    public interface ITimingDiagramService
    {
        /// <summary>
        /// Vẽ giản đồ thời gian hoặc sơ đồ phân rã khung tin tương ứng với frame được chọn lên đồ thị ScottPlot
        /// </summary>
        void RenderTimingDiagram(ScottPlot.Plot plot, NetworkFrameItem? frame);

        /// <summary>
        /// Lấy độ rộng cực đại của trục X phục vụ hiệu ứng quét Sweep Animation
        /// </summary>
        double GetTotalXSpan(NetworkFrameItem? frame);

        /// <summary>
        /// Vẽ dạng sóng vuông (Step/Square Wave) trực tiếp từ List levels và List durations đo được từ ngoại vi RMT của ESP32
        /// </summary>
        void RenderRmtWaveform(ScottPlot.Plot plot, System.Collections.Generic.List<int> levels, System.Collections.Generic.List<int> durations, string? title = null);

        /// <summary>
        /// Vẽ dạng sóng vuông (Step/Square Wave) trực tiếp lên control ScottPlot:WpfPlot từ ngoại vi RMT của ESP32
        /// </summary>
        void RenderRmtWaveform(ScottPlot.WPF.WpfPlot plot, System.Collections.Generic.List<int> levels, System.Collections.Generic.List<int> durations, string? title = null);

        /// <summary>
        /// Khởi tạo cấu hình đa trục (Multi-Axis) cho RS-422 trên đồ thị ScottPlot:
        /// Trục Y bên trái cho "Master (Tx)" (0-1), Trục Y bên phải cho "Slave (Rx)" (0-1).
        /// </summary>
        void SetupRs422MultiAxisPlot(ScottPlot.Plot plot);

        /// <summary>
        /// Vẽ gói xung RawPulsePacket RS-422:
        /// Tính X (cộng dồn Durations) và Y (Levels).
        /// Nếu Channel == 0: vẽ màu Xanh lá (Green).
        /// Nếu Channel == 1: vẽ màu Cam (Orange).
        /// </summary>
        void RenderRs422PulsePacket(ScottPlot.Plot plot, RawPulsePacket packet);

        /// <summary>
        /// Vẽ đồng thời 2 kênh Master (Tx) và Slave (Rx) của RS-422 trên 2 trục Y riêng biệt không đè lên nhau.
        /// <paramref name="droppedOnChannel0"/>/<paramref name="droppedOnChannel1"/> là số khung mà firmware
        /// báo đã bị mất (khung CHANNEL_OVERFLOW 0xFE) trên từng kênh — được vẽ thành dải đỏ cảnh báo
        /// ở cuối trace tương ứng (RS-422 chỉ hiển thị snapshot khung cuối, không có trục thời gian liên tục).
        /// </summary>
        void RenderRs422DualWaveforms(
            ScottPlot.Plot plot,
            RawPulsePacket? masterPacket,
            RawPulsePacket? slavePacket,
            int droppedOnChannel0 = 0,
            int droppedOnChannel1 = 0);

        /// <summary>
        /// Chế độ Review Mode: Vẽ biểu đồ xung vuông (Step Plot) của riêng khung tin RS-485 đó tràn vừa khít lên màn hình (ScaleX),
        /// hiển thị rõ ràng nhãn Start Bit, Data Bits (D0..D7), Parity, Stop Bit và ranh giới các byte để phục vụ chấm điểm thuật toán.
        /// </summary>
        void RenderRs485ReviewMode(ScottPlot.Plot plot, NetworkFrameItem frame);

        /// <summary>
        /// Chế độ Live Mode: Vẽ dòng chảy các xung RMT dạng cuộn tự động (Rolling Window Oscilloscope) theo thời gian thực.
        /// <paramref name="gapTimesUs"/> là các mốc thời gian (µs, cùng gốc với <paramref name="currentT"/>) mà firmware
        /// báo mất khung (0xFE) — mỗi mốc được vẽ thành một dải đỏ và tự cuộn ra khỏi cửa sổ theo thời gian.
        /// </summary>
        void RenderRs485LiveRolling(
            ScottPlot.Plot plot,
            System.Collections.Generic.List<double> rollingXs,
            System.Collections.Generic.List<double> rollingYs,
            double currentT,
            double windowSizeUs,
            int baudRate,
            System.Collections.Generic.IReadOnlyList<double>? gapTimesUs = null);
    }
}
