using System;
using System.Collections.Generic;
using ScottPlot;
using ScottPlot.Plottables;

namespace MangTruyenThong.Utils
{
    /// <summary>
    /// Các phương thức mở rộng hỗ trợ vẽ biểu đồ cho ScottPlot 5
    /// Cung cấp hàm Plot.Add.ScatterStep() tương thích vẽ dạng sóng bậc thang (Step Waveform)
    /// </summary>
    public static class ScottPlotExtensions
    {
        /// <summary>
        /// Vẽ dạng sóng xung bậc thang vuông (ScatterStep) nối các điểm (X, Y) bằng các đoạn ngang và đứng vuông góc.
        /// </summary>
        public static Scatter ScatterStep(this PlottableAdder adder, double[] xs, double[] ys, Color color)
        {
            if (xs == null || ys == null || xs.Length == 0 || ys.Length == 0)
            {
                var empty = adder.ScatterLine(Array.Empty<double>(), Array.Empty<double>(), color);
                return empty;
            }

            int count = Math.Min(xs.Length, ys.Length);
            var stepXs = new List<double>(count * 2);
            var stepYs = new List<double>(count * 2);

            for (int i = 0; i < count; i++)
            {
                stepXs.Add(xs[i]);
                stepYs.Add(ys[i]);
                if (i < count - 1)
                {
                    stepXs.Add(xs[i + 1]);
                    stepYs.Add(ys[i]);
                }
            }

            var scatter = adder.ScatterLine(stepXs.ToArray(), stepYs.ToArray(), color);
            scatter.LineWidth = 2.0f;
            return scatter;
        }

        /// <summary>
        /// Hỗ trợ gọi plot.Refresh() tương thích
        /// </summary>
        public static void Refresh(this Plot plot)
        {
            try
            {
                plot.RenderInMemory();
            }
            catch { }
        }
    }
}
