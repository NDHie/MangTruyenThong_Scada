using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MangTruyenThong.ViewModels;
using ScottPlot;

namespace MangTruyenThong.Views
{
    public partial class TransactionTraceView : UserControl
    {
        public TransactionTraceView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Loaded += (_, _) => RenderLatencyPlot();
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is TransactionTraceViewModel oldVm)
            {
                oldVm.RequestLatencyPlotRefresh = null;
            }
            if (e.NewValue is TransactionTraceViewModel newVm)
            {
                newVm.RequestLatencyPlotRefresh = RenderLatencyPlot;
                RenderLatencyPlot();
            }
        }

        private void RenderLatencyPlot()
        {
            if (LatencyBarPlot == null || DataContext is not TransactionTraceViewModel vm) return;

            var plot = LatencyBarPlot.Plot;
            plot.Clear();
            plot.FigureBackground.Color = Color.FromHex("#111827");
            plot.DataBackground.Color = Color.FromHex("#0B0F19");
            plot.Axes.Color(Color.FromHex("#94A3B8"));
            plot.Grid.MajorLineColor = Color.FromHex("#1E293B");

            var stats = vm.LatencyStats.Where(s => s.SegmentCode != "A->F").ToList();
            if (stats.Count > 0)
            {
                double[] posMed = Enumerable.Range(0, stats.Count).Select(i => i - 0.18).ToArray();
                double[] posP95 = Enumerable.Range(0, stats.Count).Select(i => i + 0.18).ToArray();
                double[] medians = stats.Select(s => s.MedianMs).ToArray();
                double[] p95s = stats.Select(s => s.P95Ms).ToArray();

                var barMed = plot.Add.Bars(posMed, medians);
                barMed.LegendText = "Median / P50 (ms)";
                barMed.Color = Color.FromHex("#10B981");
                foreach (var b in barMed.Bars) b.Size = 0.32;

                var barP95 = plot.Add.Bars(posP95, p95s);
                barP95.LegendText = "P95 (ms)";
                barP95.Color = Color.FromHex("#3B82F6");
                foreach (var b in barP95.Bars) b.Size = 0.32;

                Tick[] ticks = stats
                    .Select((s, idx) => new Tick(idx, s.SegmentCode))
                    .ToArray();
                plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(ticks);
                plot.Axes.Left.Label.Text = "Độ trễ (ms)";
                plot.ShowLegend(Alignment.UpperRight);
                plot.Axes.AutoScale();
            }

            LatencyBarPlot.Refresh();
        }
    }
}
