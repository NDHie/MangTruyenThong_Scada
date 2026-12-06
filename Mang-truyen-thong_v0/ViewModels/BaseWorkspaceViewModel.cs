using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MangTruyenThong.Models;
using MangTruyenThong.Services;
using ScottPlot;

namespace MangTruyenThong.ViewModels
{
    /// <summary>
    /// Lớp cơ sở (Base) cho các ViewModel không gian làm việc mạng (RS-485, RS-422).
    /// Tập trung các thuộc tính và lệnh DÙNG CHUNG để cả hai tab quản lý dữ liệu
    /// theo cùng một chuẩn logic:
    /// - Trạng thái cổng COM (AvailableComPorts, SelectedPort, ConnectionButtonText, IsConnected)
    /// - Bộ đếm gói tin Tx / Rx / Lỗi
    /// - Bộ lọc (IsFilterDataChange, IsFilterErrorOnly)
    /// - Các lệnh điều khiển (ToggleConnection, ClearFrames, ExportCsv, RefreshComPorts)
    /// </summary>
    public abstract class BaseWorkspaceViewModel : ObservableObject
    {
        /// <summary>
        /// Tham chiếu tới MainViewModel gốc (nguồn dữ liệu chung)
        /// </summary>
        public MainViewModel MainVm { get; }

        /// <summary>
        /// Dịch vụ vẽ Timing Diagram / Waveform dùng chung
        /// </summary>
        public ITimingDiagramService TimingService { get; }

        /// <summary>
        /// Tham chiếu đối tượng Plot ScottPlot hiện tại (mỗi View gán vào khi Loaded)
        /// </summary>
        public Plot? Plot { get; set; }

        /// <summary>
        /// Yêu cầu View làm mới Plot (Render) — mỗi View tự gán vào khi Loaded
        /// </summary>
        public Action? RequestPlotRefresh { get; set; }

        #region Đồng bộ từ MainViewModel (Dùng chung RS-485 & RS-422)

        public ObservableCollection<string> AvailableComPorts => MainVm.AvailableComPorts;

        /// <summary>
        /// Tên cổng COM đang chọn — mỗi lớp con override để trỏ đúng cấu hình riêng (Rs485Config / Rs422Config)
        /// </summary>
        public abstract string SelectedPort { get; set; }

        public string ConnectionButtonText => MainVm.ConnectionButtonText;

        public bool IsConnected => MainVm.IsCurrentProtocolConnected;

        /// <summary>
        /// Tiêu đề giao thức hiển thị trên thanh công cụ dùng chung (lớp con override)
        /// </summary>
        public virtual string ProtocolTitleText => "Không gian giám sát";

        /// <summary>
        /// Phụ đề kỹ thuật ngắn gọn hiển thị cạnh nhãn kênh
        /// </summary>
        public virtual string ProtocolSubtitleText => string.Empty;

        /// <summary>
        /// Cho phép Kết nối COM — mỗi lớp con override để kiểm tra protocol-specific (Rs485 / Rs422)
        /// </summary>
        public virtual bool CanConnect => true;

        public int TotalRxCount => MainVm.TotalRxCount;
        public int TotalTxCount => MainVm.TotalTxCount;
        public int TotalErrorCount => MainVm.TotalErrorCount;

        public bool IsAutoScroll
        {
            get => MainVm.IsAutoScroll;
            set
            {
                if (MainVm.IsAutoScroll != value)
                {
                    MainVm.IsAutoScroll = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsFilterDataChange
        {
            get => MainVm.IsFilterDataChange;
            set
            {
                if (MainVm.IsFilterDataChange != value)
                {
                    MainVm.IsFilterDataChange = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>
        /// Checkbox "Chỉ hiện lỗi" — sau khi thay đổi, gọi OnFilterErrorOnlyChanged() để
        /// lớp con Refresh CollectionView/DataGrid cụ thể của mình (nếu có).
        /// </summary>
        public bool IsFilterErrorOnly
        {
            get => MainVm.IsFilterErrorOnly;
            set
            {
                if (MainVm.IsFilterErrorOnly != value)
                {
                    MainVm.IsFilterErrorOnly = value;
                    OnPropertyChanged();
                    OnFilterErrorOnlyChanged();
                }
            }
        }

        /// <summary>
        /// Hook cho lớp con Refresh bộ lọc DataGrid cục bộ khi IsFilterErrorOnly thay đổi
        /// </summary>
        protected virtual void OnFilterErrorOnlyChanged() { }

        #endregion

        #region Lệnh điều khiển dùng chung (Forward từ MainViewModel)

        public IRelayCommand ToggleConnectionCommand => MainVm.ToggleConnectionCommand;
        public IRelayCommand ClearFramesCommand => MainVm.ClearFramesCommand;
        public IRelayCommand ExportCsvCommand => MainVm.ExportCsvCommand;
        public IRelayCommand RefreshComPortsCommand => MainVm.RefreshComPortsCommand;

        #endregion

        protected BaseWorkspaceViewModel(MainViewModel mainVm, ITimingDiagramService timingService)
        {
            MainVm = mainVm ?? throw new ArgumentNullException(nameof(mainVm));
            TimingService = timingService ?? throw new ArgumentNullException(nameof(timingService));

            // Đăng ký đồng bộ các thuộc tính chung từ MainViewModel
            MainVm.PropertyChanged += OnMainVmPropertyChanged;
        }

        /// <summary>
        /// Xử lý PropertyChanged của MainViewModel — forward các thuộc tính chung
        /// và cho phép lớp con override để xử lý thêm thuộc tính riêng (protocol-specific).
        /// </summary>
        private void OnMainVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.AvailableComPorts):
                    OnPropertyChanged(nameof(AvailableComPorts));
                    OnPropertyChanged(nameof(SelectedPort));
                    break;

                case nameof(MainViewModel.IsCurrentProtocolConnected):
                    OnPropertyChanged(nameof(IsConnected));
                    OnPropertyChanged(nameof(ConnectionButtonText));
                    OnPropertyChanged(nameof(CanConnect));
                    break;

                case nameof(MainViewModel.ConnectionButtonText):
                    OnPropertyChanged(nameof(ConnectionButtonText));
                    break;

                case nameof(MainViewModel.TotalRxCount):
                    OnPropertyChanged(nameof(TotalRxCount));
                    break;

                case nameof(MainViewModel.TotalTxCount):
                    OnPropertyChanged(nameof(TotalTxCount));
                    break;

                case nameof(MainViewModel.TotalErrorCount):
                    OnPropertyChanged(nameof(TotalErrorCount));
                    break;

                case nameof(MainViewModel.IsAutoScroll):
                    OnPropertyChanged(nameof(IsAutoScroll));
                    break;

                case nameof(MainViewModel.IsFilterDataChange):
                    OnPropertyChanged(nameof(IsFilterDataChange));
                    break;

                case nameof(MainViewModel.IsFilterErrorOnly):
                    OnPropertyChanged(nameof(IsFilterErrorOnly));
                    break;

                case nameof(MainViewModel.SelectedFrame):
                    OnMainVmSelectedFrameChanged();
                    break;
            }

            // Cho lớp con xử lý thêm thuộc tính protocol-specific
            OnMainVmPropertyChangedExtended(e);
        }

        /// <summary>
        /// Hook cho lớp con xử lý thêm các PropertyChanged riêng (vd: Rs422DetectedParity, Rs422ErrorRateText, ...)
        /// </summary>
        protected virtual void OnMainVmPropertyChangedExtended(PropertyChangedEventArgs e) { }

        /// <summary>
        /// Hook cho lớp con đồng bộ SelectedFrame khi MainViewModel.SelectedFrame thay đổi
        /// </summary>
        protected virtual void OnMainVmSelectedFrameChanged() { }
    }
}
