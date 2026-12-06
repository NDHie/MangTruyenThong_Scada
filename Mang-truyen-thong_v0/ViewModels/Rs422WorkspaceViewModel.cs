using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MangTruyenThong.Models;
using MangTruyenThong.Services;
using ScottPlot;

namespace MangTruyenThong.ViewModels
{
    /// <summary>
    /// ViewModel quản lý không gian làm việc cho Mạng RS-422 (Song công toàn phần - Full-Duplex):
    /// - Quản lý 2 kênh dữ liệu độc lập: Kênh 0 (Master Tx) và Kênh 1 (Slave Rx)
    /// - Điều khiển hiển thị 2 DataGrid riêng biệt
    /// - Hiển thị đồ thị ScottPlot đa trục (Multi-Axis) 2 kênh sóng đồng thời (Xanh lá & Cam)
    /// - Cơ chế điều khiển Baudrate (Feedback loop: 9600, 19200, 38400, 57600, 115200)
    /// </summary>
    public partial class Rs422WorkspaceViewModel : BaseWorkspaceViewModel, ICaptureSession
    {
        public ObservableCollection<NetworkFrameItem> MasterFrames => MainVm.MasterFrames;
        public ObservableCollection<NetworkFrameItem> SlaveFrames => MainVm.SlaveFrames;

        #region ICaptureSession

        public bool IsCapturing => MainVm.IsProtocolConnected(NetworkProtocolType.RS422);

        public void NotifyCaptureStateChanged() => OnPropertyChanged(nameof(IsCapturing));

        public string CaptureDescription => "RS-422 — Toàn song công (4 dây)";

        public Task StopCaptureAsync()
        {
            MainVm.StopSerialSession(NetworkProtocolType.RS422);
            return Task.CompletedTask;
        }

        #endregion

        // Alias tương thích chuẩn tên MasterDataList
        public ObservableCollection<NetworkFrameItem> MasterDataList => MasterFrames;
        public ObservableCollection<NetworkFrameItem> SlaveDataList => SlaveFrames;

        /// <summary>
        /// View có bộ lọc cho DataGrid Master (Kênh 0 - Tx)
        /// </summary>
        public ICollectionView MasterFramesView { get; }

        /// <summary>
        /// View có bộ lọc cho DataGrid Slave (Kênh 1 - Rx)
        /// </summary>
        public ICollectionView SlaveFramesView { get; }

        public int[] AvailableBaudrates { get; } = new int[] { 9600, 19200, 38400, 57600, 115200 };

        public int SelectedBaudrate
        {
            get => MainVm.SelectedBaudrate;
            set
            {
                if (MainVm.SelectedBaudrate != value)
                {
                    MainVm.SelectedBaudrate = value;
                    OnPropertyChanged();
                }
            }
        }

        public override string SelectedPort
        {
            get => MainVm.Rs422Config.PortName;
            set
            {
                if (MainVm.Rs422Config.PortName != value)
                {
                    MainVm.Rs422Config.PortName = value;
                    OnPropertyChanged();
                }
            }
        }

        public override bool CanConnect => MainVm.CanConnectRs422;

        /// <summary>
        /// Tiêu đề giao thức hiển thị trên thanh công cụ dùng chung
        /// </summary>
        public override string ProtocolTitleText => "Kênh RS-422";

        public override string ProtocolSubtitleText => "MELSOFT / GOT · 4 dây";

        public string DetectedParityText => MainVm.Rs422DetectedParity;
        public string ErrorRateText => MainVm.Rs422ErrorRateText;

        [ObservableProperty]
        private bool _isLive = true;

        [ObservableProperty]
        private NetworkFrameItem? _selectedFrame;

        private RawPulsePacket? _lastMasterPacket;
        private RawPulsePacket? _lastSlavePacket;

        /// <summary>Số khung mà firmware báo đã mất (0xFE) trên kênh 0 (Master Tx) trong phiên hiện tại.</summary>
        public int DroppedChannel0 { get; private set; }

        /// <summary>Số khung mà firmware báo đã mất (0xFE) trên kênh 1 (Slave Rx) trong phiên hiện tại.</summary>
        public int DroppedChannel1 { get; private set; }

        /// <summary>Xoá bộ đếm mất khung khi bắt đầu phiên nhận mới.</summary>
        public void ResetGapCounters()
        {
            DroppedChannel0 = 0;
            DroppedChannel1 = 0;
        }

        /// <summary>
        /// Ghi nhận firmware báo mất một khung trên kênh <paramref name="channel"/> (0 = Master, 1 = Slave).
        /// Chỉ vẽ lại khi đang ở Live Mode — Review Mode là ảnh chụp một khung cố định, không nên bị đè dải cảnh báo.
        /// </summary>
        public void RegisterGap(byte channel)
        {
            if (channel == 0) DroppedChannel0++;
            else DroppedChannel1++;

            if (IsLive)
            {
                RenderDualWaveforms();
            }
        }

        /// <summary>
        /// Làm mới bộ lọc 2 DataGrid ngay khi tick/bỏ tick checkbox "Chỉ hiện lỗi"
        /// </summary>
        protected override void OnFilterErrorOnlyChanged()
        {
            MasterFramesView?.Refresh();
            SlaveFramesView?.Refresh();
        }

        [RelayCommand]
        public void ResumeLive()
        {
            IsLive = true;
            SelectedFrame = null;
            MainVm.SelectedFrame = null;
            RenderDualWaveforms();
        }

        public Rs422WorkspaceViewModel(MainViewModel mainVm, ITimingDiagramService timingService)
            : base(mainVm, timingService)
        {
            // Khởi tạo CollectionView có gắn bộ lọc cho 2 DataGrid
            MasterFramesView = CollectionViewSource.GetDefaultView(MasterFrames);
            MasterFramesView.Filter = FilterFrames;

            SlaveFramesView = CollectionViewSource.GetDefaultView(SlaveFrames);
            SlaveFramesView.Filter = FilterFrames;

            MainVm.Rs422Config.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(Rs422ConfigModel.PortName))
                {
                    OnPropertyChanged(nameof(SelectedPort));
                }
            };
        }

        /// <summary>
        /// Xử lý thêm PropertyChanged của MainViewModel cho các thuộc tính riêng của RS-422
        /// </summary>
        protected override void OnMainVmPropertyChangedExtended(PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.Rs422DetectedParity))
            {
                OnPropertyChanged(nameof(DetectedParityText));
            }
            else if (e.PropertyName == nameof(MainViewModel.Rs422ErrorRateText))
            {
                OnPropertyChanged(nameof(ErrorRateText));
            }
            else if (e.PropertyName == nameof(MainViewModel.SelectedBaudrate))
            {
                OnPropertyChanged(nameof(SelectedBaudrate));
            }
        }

        /// <summary>
        /// Bộ lọc khung tin cho CollectionView:
        /// - Khi bật "Chỉ hiện lỗi": chỉ giữ lại các khung tin KHÔNG hợp lệ
        ///   (StatusText khác "OK" và không chứa "HỢP LỆ").
        /// - Mặc định: hiển thị tất cả.
        /// </summary>
        private bool FilterFrames(object obj)
        {
            if (obj is not NetworkFrameItem frame) return false;
            if (IsFilterErrorOnly)
            {
                string status = frame.StatusText ?? string.Empty;
                return status != "OK" && !status.Contains("HỢP LỆ");
            }
            return true;
        }

        partial void OnSelectedFrameChanged(NetworkFrameItem? value)
        {
            if (value != null)
            {
                IsLive = false;
                if (!ReferenceEquals(MainVm.SelectedFrame, value))
                {
                    MainVm.SelectedFrame = value;
                }
                if (Plot != null)
                {
                    TimingService.RenderTimingDiagram(Plot, value);
                    RequestPlotRefresh?.Invoke();
                }
            }
        }

        /// <summary>
        /// Khởi tạo cấu hình trục đôi (Multi-Axis) cho đồ thị RS-422
        /// </summary>
        public void SetupPlot(Plot plot)
        {
            Plot = plot;
            if (Plot != null)
            {
                TimingService.SetupRs422MultiAxisPlot(Plot);
                RequestPlotRefresh?.Invoke();
            }
        }

        /// <summary>
        /// Xử lý khi nhận được gói xung từ bộ tách kênh Rs422DemuxService
        /// </summary>
        public void OnPacketReceived(RawPulsePacket packet)
        {
            if (packet == null) return;

            if (packet.Channel == 0)
            {
                _lastMasterPacket = packet;
            }
            else
            {
                _lastSlavePacket = packet;
            }

            if (IsLive)
            {
                RenderDualWaveforms();
            }
        }

        /// <summary>
        /// Vẽ cả 2 kênh Master (Tx) và Slave (Rx) đồng thời trên ScottPlot
        /// </summary>
        public void RenderDualWaveforms()
        {
            if (Plot == null) return;

            Action render = () =>
            {
                if (Plot == null) return;
                TimingService.RenderRs422DualWaveforms(
                    Plot, _lastMasterPacket, _lastSlavePacket, DroppedChannel0, DroppedChannel1);
                RequestPlotRefresh?.Invoke();
            };

            if (Application.Current?.Dispatcher != null)
            {
                Application.Current.Dispatcher.InvokeAsync(render);
            }
            else
            {
                render();
            }
        }
    }
}
