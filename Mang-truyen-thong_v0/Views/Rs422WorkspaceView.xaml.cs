using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MangTruyenThong.ViewModels;

namespace MangTruyenThong.Views
{
    public partial class Rs422WorkspaceView : UserControl
    {
        public Rs422WorkspaceViewModel? ViewModel => DataContext as Rs422WorkspaceViewModel;

        // Timer vẽ đồ thị cố định 30 FPS, tách rời khỏi tốc độ nhận Serial
        private readonly DispatcherTimer _renderTimer;
        private volatile bool hasNewRmtData = false;
        private readonly HashSet<ScrollViewer> _hookedScrollViewers = new();

        private const int FlexibleColumnIndex = 4; // Cột "Bóc tách"
        private static readonly (double Min, double Base, double SurplusWeight)[] FrameColumnSpecs =
        {
            (34, 38, 0.00),  // No.
            (62, 68, 0.00),  // Thời gian
            (70, 78, 0.00),  // Loại khung
            (60, 90, 0.25),  // Mã Hex
            (68, 150, 0.75), // Bóc tách
            (34, 48, 0.00),  // Δt
            (66, 74, 0.00),  // Trạng thái
        };

        public Rs422WorkspaceView()
        {
            InitializeComponent();

            // Khởi tạo nền tối công nghiệp cho ScottPlot ngay lập tức, tránh hiện tượng chớp trắng trước khi render
            Rs422PlotControl.Plot.FigureBackground.Color = ScottPlot.Color.FromHex("#181818");
            Rs422PlotControl.Plot.DataBackground.Color = ScottPlot.Color.FromHex("#141416");

            _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(33) // ~30 FPS
            };
            _renderTimer.Tick += RenderTimer_Tick;
        }

        // Timer vẽ đồ thị cố định 30 FPS, tách rời khỏi tốc độ nhận Serial
        private void RenderTimer_Tick(object? sender, EventArgs e)
        {
            if (hasNewRmtData && Rs422PlotControl != null)
            {
                try
                {
                    Rs422PlotControl.Refresh(); // Chỉ render lại khi thực sự có dữ liệu mới
                }
                catch { }
                hasNewRmtData = false;
            }
        }

        private void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null)
            {
                ViewModel.RequestPlotRefresh = () =>
                {
                    hasNewRmtData = true; // Chỉ đánh dấu cờ hiệu khi có dữ liệu mới từ Serial
                };
                ViewModel.SetupPlot(Rs422PlotControl.Plot);
                ViewModel.RenderDualWaveforms();
            }

            try
            {
                Rs422PlotControl.Refresh();
            }
            catch { }

            _renderTimer.Start();

            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                SyncGridColumns(MasterDataGrid);
                SyncGridColumns(SlaveDataGrid);
            }));
        }

        private void UserControl_Unloaded(object sender, RoutedEventArgs e)
        {
            _renderTimer.Stop();
            foreach (var sv in _hookedScrollViewers)
            {
                sv.ScrollChanged -= OnScrollViewer_ScrollChanged;
            }
            _hookedScrollViewers.Clear();
            if (ViewModel != null)
            {
                ViewModel.RequestPlotRefresh = null;
            }
        }

        private void OnDataGrid_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is not DataGrid grid) return;
            EnsureScrollViewerHook(grid);
            SyncGridColumns(grid);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                EnsureScrollViewerHook(grid);
                SyncGridColumns(grid);
            }));
        }

        private void OnDataGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is DataGrid grid && e.WidthChanged)
            {
                EnsureScrollViewerHook(grid);
                SyncGridColumns(grid);
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => SyncGridColumns(grid)));
            }
        }

        private void OnScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (sender is ScrollViewer sv && Math.Abs(e.ViewportWidthChange) > 0.01)
            {
                var grid = FindVisualParent<DataGrid>(sv);
                if (grid != null)
                {
                    SyncGridColumns(grid);
                }
            }
        }

        private void EnsureScrollViewerHook(DataGrid grid)
        {
            var sv = FindVisualChild<ScrollViewer>(grid);
            if (sv != null && _hookedScrollViewers.Add(sv))
            {
                sv.ScrollChanged += OnScrollViewer_ScrollChanged;
            }
        }

        /// <summary>
        /// Phân bổ độ rộng 7 cột trên DataGrid RS-422 theo ScrollViewer.ViewportWidth thực tế,
        /// khắc phục lỗi DataGrid WPF giữ DisplayValue cũ khiến 2 bảng Master/Slave lệch nhau hoặc hở mép phải.
        /// </summary>
        private static void SyncGridColumns(DataGrid? grid)
        {
            if (grid == null || !grid.IsLoaded || grid.Columns.Count != FrameColumnSpecs.Length)
                return;

            var sv = FindVisualChild<ScrollViewer>(grid);
            double viewportWidth = sv != null && sv.ViewportWidth > 0
                ? sv.ViewportWidth
                : grid.ActualWidth - grid.BorderThickness.Left - grid.BorderThickness.Right;

            if (viewportWidth <= 0)
                return;

            // Trừ 0.5px dự phòng làm tròn DPI để không kích hoạt cắt mép phải của cột cuối
            double targetTotal = Math.Max(0, Math.Floor((viewportWidth - 0.5) * 2.0) / 2.0);
            double minSum = 0;
            double baseSum = 0;
            for (int i = 0; i < FrameColumnSpecs.Length; i++)
            {
                minSum += FrameColumnSpecs[i].Min;
                baseSum += FrameColumnSpecs[i].Base;
            }

            if (targetTotal < minSum)
                targetTotal = minSum;

            Span<double> widths = stackalloc double[FrameColumnSpecs.Length];
            double allocated = 0;

            if (targetTotal >= baseSum)
            {
                double surplus = targetTotal - baseSum;
                for (int i = 0; i < FrameColumnSpecs.Length; i++)
                {
                    if (i == FlexibleColumnIndex) continue;
                    widths[i] = Math.Floor(FrameColumnSpecs[i].Base + surplus * FrameColumnSpecs[i].SurplusWeight);
                    allocated += widths[i];
                }
            }
            else
            {
                double ratio = (targetTotal - minSum) / Math.Max(1.0, baseSum - minSum);
                for (int i = 0; i < FrameColumnSpecs.Length; i++)
                {
                    if (i == FlexibleColumnIndex) continue;
                    widths[i] = Math.Floor(FrameColumnSpecs[i].Min + (FrameColumnSpecs[i].Base - FrameColumnSpecs[i].Min) * ratio);
                    allocated += widths[i];
                }
            }

            widths[FlexibleColumnIndex] = Math.Max(FrameColumnSpecs[FlexibleColumnIndex].Min, targetTotal - allocated);

            for (int i = 0; i < FrameColumnSpecs.Length; i++)
            {
                var col = grid.Columns[i];
                if (col.Width.UnitType != DataGridLengthUnitType.Pixel || Math.Abs(col.Width.Value - widths[i]) > 0.2)
                {
                    col.Width = new DataGridLength(widths[i], DataGridLengthUnitType.Pixel);
                }
            }
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typed) return typed;
                var nested = FindVisualChild<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }

        private static T? FindVisualParent<T>(DependencyObject child) where T : DependencyObject
        {
            DependencyObject? current = VisualTreeHelper.GetParent(child);
            while (current != null)
            {
                if (current is T typed) return typed;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        /// <summary>
        /// Nhấp đúp vào một dòng gói tin (bảng Master Tx hoặc Slave Rx) →
        /// mở cửa sổ "Bộ Giải Mã Gói Tin &amp; Đối Chiếu Vật Lý".
        /// Dùng chung PacketInspectorLauncher với tab RS-485 để hai tab hành xử giống nhau.
        /// </summary>
        private void OnFrameDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is DataGrid grid)
            {
                PacketInspectorLauncher.OpenFromDataGrid(grid, e);
            }
        }
    }
}
