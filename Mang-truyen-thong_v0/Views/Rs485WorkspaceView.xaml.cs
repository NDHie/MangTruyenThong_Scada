using System;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MangTruyenThong.Models;
using MangTruyenThong.ViewModels;

namespace MangTruyenThong.Views
{
    /// <summary>
    /// Workspace chuẩn công nghiệp (TIA Portal Style) cho Mạng RS-485 Modbus RTU.
    /// Tích hợp DataGrid tổng giám sát khung tin và ScottPlot Oscilloscope & Timing Diagram.
    /// </summary>
    public partial class Rs485WorkspaceView : UserControl
    {
        private Rs485WorkspaceViewModel? WorkspaceVm => DataContext as Rs485WorkspaceViewModel ?? (DataContext as MainViewModel)?.Rs485WorkspaceVM;
        private MainViewModel? ViewModel => DataContext as MainViewModel ?? WorkspaceVm?.MainVm;
        private ScottPlot.WPF.WpfPlot WaveformPlot => RmtWaveformPlot;

        // DispatcherTimer phục vụ hiệu ứng quét điện áp Sweep Animation (~30fps)
        private readonly DispatcherTimer _sweepTimer;
        private double _sweepCurrentX = 0;
        private double _sweepTargetX = 50;
        private double _sweepStepX = 3.0;
        private NetworkFrameItem? _currentRenderedFrame;

        // Timer vẽ đồ thị cố định 30 FPS, tách rời khỏi tốc độ nhận Serial
        private readonly DispatcherTimer _renderTimer;
        private volatile bool hasNewRmtData = false;

        public Rs485WorkspaceView()
        {
            InitializeComponent();

            // Khởi tạo nền tối công nghiệp cho ScottPlot ngay lập tức
            RmtWaveformPlot.Plot.FigureBackground.Color = ScottPlot.Color.FromHex("#181818");
            RmtWaveformPlot.Plot.DataBackground.Color = ScottPlot.Color.FromHex("#141416");

            if (DataContext is Rs485WorkspaceViewModel rs485Vm)
            {
                rs485Vm.SelectedFrameChangedForPlot += OnSelectedFrameChanged;
            }
            else if (DataContext is MainViewModel mainVm)
            {
                mainVm.SelectedFrameChangedForPlot += OnSelectedFrameChanged;
            }

            DataContextChanged += OnWorkspaceDataContextChanged;

            _sweepTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(33)
            };
            _sweepTimer.Tick += OnSweepTimerTick;

            _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(33) // ~30 FPS
            };
            _renderTimer.Tick += RenderTimer_Tick;
        }

        // Timer vẽ đồ thị cố định 30 FPS, tách rời khỏi tốc độ nhận Serial
        private void RenderTimer_Tick(object? sender, EventArgs e)
        {
            if (hasNewRmtData)
            {
                try
                {
                    (RmtWaveformPlot ?? WaveformPlot)?.Refresh(); // Chỉ render lại khi thực sự có dữ liệu mới
                }
                catch { }
                hasNewRmtData = false;
            }
        }

        private void OnWorkspaceDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is Rs485WorkspaceViewModel oldRs485)
            {
                oldRs485.SelectedFrameChangedForPlot -= OnSelectedFrameChanged;
            }
            else if (e.OldValue is MainViewModel oldMain)
            {
                oldMain.SelectedFrameChangedForPlot -= OnSelectedFrameChanged;
            }

            if (e.NewValue is Rs485WorkspaceViewModel newRs485)
            {
                newRs485.SelectedFrameChangedForPlot -= OnSelectedFrameChanged;
                newRs485.SelectedFrameChangedForPlot += OnSelectedFrameChanged;
            }
            else if (e.NewValue is MainViewModel newMain)
            {
                newMain.SelectedFrameChangedForPlot -= OnSelectedFrameChanged;
                newMain.SelectedFrameChangedForPlot += OnSelectedFrameChanged;
            }
        }

        private void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            _renderTimer.Start();

            if (WorkspaceVm != null && WaveformPlot != null)
            {
                WorkspaceVm.Plot = WaveformPlot.Plot;
                WorkspaceVm.RequestPlotRefresh = () => { hasNewRmtData = true; };

                WorkspaceVm.ChannelFrameHistory.CollectionChanged -= OnFramesCollectionChanged;
                WorkspaceVm.ChannelFrameHistory.CollectionChanged += OnFramesCollectionChanged;
                WorkspaceVm.VfdFrameHistory.CollectionChanged -= OnFramesCollectionChanged;
                WorkspaceVm.VfdFrameHistory.CollectionChanged += OnFramesCollectionChanged;

                foreach (var history in new[] { WorkspaceVm.ChannelFrameHistory, WorkspaceVm.VfdFrameHistory })
                {
                    var defaultView = System.Windows.Data.CollectionViewSource.GetDefaultView(history);
                    defaultView.SortDescriptions.Clear();
                }

                WorkspaceVm.SelectedFrameChangedForPlot -= OnSelectedFrameChanged;
                WorkspaceVm.SelectedFrameChangedForPlot += OnSelectedFrameChanged;

                if (WorkspaceVm.IsReviewMode && WorkspaceVm.SelectedFrame != null)
                {
                    OnSelectedFrameChanged(WorkspaceVm.SelectedFrame);
                }
                else
                {
                    WorkspaceVm.RenderLiveMode();
                }
            }
            else if (ViewModel != null && WaveformPlot != null)
            {
                ViewModel.Plot = WaveformPlot.Plot;
                ViewModel.RequestPlotRefresh = () => { hasNewRmtData = true; };

                ViewModel.Frames.CollectionChanged -= OnFramesCollectionChanged;
                ViewModel.Frames.CollectionChanged += OnFramesCollectionChanged;

                ViewModel.SelectedFrameChangedForPlot -= OnSelectedFrameChanged;
                ViewModel.SelectedFrameChangedForPlot += OnSelectedFrameChanged;

                if (ViewModel.SelectedFrame != null)
                {
                    OnSelectedFrameChanged(ViewModel.SelectedFrame);
                }
                else
                {
                    ViewModel.TimingService.RenderTimingDiagram(WaveformPlot.Plot, null);
                    hasNewRmtData = true;
                }
            }

            try
            {
                (RmtWaveformPlot ?? WaveformPlot)?.Refresh();
            }
            catch { }
        }

        private void UserControl_Unloaded(object sender, RoutedEventArgs e)
        {
            _renderTimer.Stop();
            _sweepTimer.Stop();
            if (WorkspaceVm != null)
            {
                WorkspaceVm.RequestPlotRefresh = null;
                WorkspaceVm.ChannelFrameHistory.CollectionChanged -= OnFramesCollectionChanged;
                WorkspaceVm.VfdFrameHistory.CollectionChanged -= OnFramesCollectionChanged;
                WorkspaceVm.SelectedFrameChangedForPlot -= OnSelectedFrameChanged;
            }
            if (ViewModel != null)
            {
                ViewModel.RequestPlotRefresh = null;
                ViewModel.Frames.CollectionChanged -= OnFramesCollectionChanged;
                ViewModel.SelectedFrameChangedForPlot -= OnSelectedFrameChanged;
            }
        }

        private void OnDataGridSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is DataGrid dg)
            {
                if (dg.SelectedItem is ModbusFrameItem modbusFrame)
                {
                    if (WorkspaceVm != null)
                    {
                        WorkspaceVm.SelectedFrame = modbusFrame;
                    }
                    else if (ViewModel != null)
                    {
                        ViewModel.SelectedFrame = modbusFrame;
                        StartSweepAnimation(modbusFrame);
                    }
                }
                else if (dg.SelectedItem is NetworkFrameItem frame)
                {
                    if (WorkspaceVm != null)
                    {
                        WorkspaceVm.SelectedFrame = ModbusFrameItem.FromNetworkFrame(frame);
                    }
                    else if (ViewModel != null)
                    {
                        ViewModel.SelectedFrame = frame;
                        StartSweepAnimation(frame);
                    }
                }
            }
        }

        /// <summary>
        /// Xử lý sự kiện khi gói tin được chọn thay đổi:
        /// Kiểm tra mảng RmtLevels, RmtDurations và vẽ dạng sóng xung thật đo qua RMT của ESP32.
        /// </summary>
        public void OnSelectedFrameChanged(NetworkFrameItem frame)
        {
            // Kiểm tra nếu frame.RmtLevels và frame.RmtDurations bị null hoặc rỗng thì return.
            if (frame == null || frame.RmtLevels == null || frame.RmtDurations == null ||
                frame.RmtLevels.Count == 0 || frame.RmtDurations.Count == 0)
            {
                return;
            }

            void RenderWaveform()
            {
                // Lấy viewModel (Rs485WorkspaceViewModel hoặc MainViewModel tùy kiến trúc)
                var timingService = WorkspaceVm?.TimingService ?? ViewModel?.TimingService;
                if (timingService != null && RmtWaveformPlot != null)
                {
                    // frame.RmtDurations giờ là TICK (Rs485RmtService giải mã trong tick domain).
                    // RenderRmtWaveform coi durations là µs (trục X = µs), nên convert: µs = tick × 0.25.
                    var durationsUs = new List<int>(frame.RmtDurations.Count);
                    for (int i = 0; i < frame.RmtDurations.Count; i++)
                    {
                        durationsUs.Add((int)(frame.RmtDurations[i] * 0.25f));
                    }
                    timingService.RenderRmtWaveform(RmtWaveformPlot, frame.RmtLevels, durationsUs, $"Xung vật lý - {frame.ParsedSummary}");

                    // Làm mới biểu đồ qua RenderTimer (30 FPS Throttling, tách rời khỏi tốc độ nhận Serial)
                    hasNewRmtData = true;
                }

                // Cấu hình UI hiển thị rõ 2 thông số Baudrate (Luận điểm 2 của giảng viên):
                // 'Tốc độ lấy mẫu RMT: 921,600 bps | Baudrate thực tế nội suy: {frame.UartConfigAutoDetected}'
                if (TxtBaudrateNote != null)
                {
                    string baudrateStr = !string.IsNullOrWhiteSpace(frame.UartConfigAutoDetected)
                        ? frame.UartConfigAutoDetected
                        : "9600 bps (Mặc định)";
                    TxtBaudrateNote.Text = $"Tốc độ lấy mẫu RMT: 921,600 bps | Baudrate thực tế nội suy: {baudrateStr}";
                }
            }

            if (Dispatcher != null && !Dispatcher.CheckAccess())
            {
                Dispatcher.InvokeAsync(RenderWaveform, DispatcherPriority.Render);
            }
            else
            {
                RenderWaveform();
            }
        }

        private void OnFramesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            // Chỉ tự cuộn khi collection thay đổi chính là lịch sử của tab đang mở.
            if (WorkspaceVm != null && sender is not null &&
                !ReferenceEquals(sender, WorkspaceVm.ActiveFrameHistory))
            {
                return;
            }

            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null && e.NewItems.Count > 0)
            {
                var newItem = e.NewItems[e.NewItems.Count - 1];

                // Checkbox "Tự Động Cuộn" giờ nằm trong WorkspaceToolbar dùng chung,
                // nên đọc trạng thái trực tiếp từ ViewModel (MainVm.IsAutoScroll).
                bool autoScroll = WorkspaceVm?.IsAutoScroll ?? ViewModel?.IsAutoScroll ?? true;

                if (newItem != null && autoScroll)
                {
                    Dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            PacketDataGrid?.ScrollIntoView(newItem);
                        }
                        catch { }
                    }, DispatcherPriority.Background);
                }
            }
        }

        private void StartSweepAnimation(NetworkFrameItem? frame)
        {
            if (WaveformPlot == null || ViewModel == null) return;

            if (frame != null && ReferenceEquals(_currentRenderedFrame, frame) && !_sweepTimer.IsEnabled)
            {
                return;
            }
            _currentRenderedFrame = frame;

            _sweepTimer.Stop();

            ViewModel.TimingService.RenderTimingDiagram(WaveformPlot.Plot, frame);

            if (frame == null)
            {
                WaveformPlot.Refresh();
                return;
            }

            _sweepTargetX = ViewModel.TimingService.GetTotalXSpan(frame);
            _sweepCurrentX = 2.0;
            _sweepStepX = Math.Max(2.0, _sweepTargetX / 14.0);

            if (frame.RmtDurations != null && frame.RmtDurations.Count > 0)
            {
                WaveformPlot.Plot.Axes.SetLimitsY(-0.5, 4.0);
            }
            else
            {
                WaveformPlot.Plot.Axes.SetLimitsY(-0.35, 1.6);
            }

            WaveformPlot.Plot.Axes.SetLimitsX(-1, _sweepCurrentX);
            WaveformPlot.Refresh();

            _sweepTimer.Start();
        }

        private void OnSweepTimerTick(object? sender, EventArgs e)
        {
            if (WaveformPlot == null)
            {
                _sweepTimer.Stop();
                return;
            }

            _sweepCurrentX += _sweepStepX;

            if (_sweepCurrentX >= _sweepTargetX)
            {
                _sweepCurrentX = _sweepTargetX;
                _sweepTimer.Stop();
            }

            WaveformPlot.Plot.Axes.SetLimitsX(-1, _sweepCurrentX);
            WaveformPlot.Refresh();
        }

        /// <summary>
        /// Nhấp đúp vào một dòng gói tin → mở cửa sổ "Bộ Giải Mã Gói Tin &amp; Đối Chiếu Vật Lý".
        /// Dùng chung PacketInspectorLauncher với tab RS-422 để hai tab hành xử giống nhau.
        /// </summary>
        private void OnPacketDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            PacketInspectorLauncher.OpenFromDataGrid(PacketDataGrid, e);
        }
    }
}
