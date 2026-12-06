using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Mô hình dữ liệu điều hướng (Navigation Model) biểu diễn một nhánh trên TreeView.
    /// Kế thừa ObservableObject (triển khai INotifyPropertyChanged của CommunityToolkit.Mvvm)
    /// để UI tự động cập nhật khi các thuộc tính thay đổi.
    /// Quản lý cấu trúc cây phân cấp các thiết bị/giao thức mạng và liên kết trực tiếp
    /// với ViewModel tương ứng phục vụ cơ chế View Routing.
    /// </summary>
    public class NavigationNode : ObservableObject
    {
        private string _name = string.Empty;
        private string _icon = string.Empty;
        private ObservableCollection<NavigationNode> _children = new();
        private object? _workspaceViewModel;
        private bool _isExpanded = true;
        private bool _isSelected;

        /// <summary>
        /// Tên hiển thị trên cây điều hướng TreeView (Ví dụ: "Hệ thống Truyền thông", "Mạng RS-485 (Modbus)", "Trạm 1 - TK4S")
        /// </summary>
        public string Name
        {
            get => !string.IsNullOrEmpty(_name) ? _name : (_title ?? string.Empty);
            set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(Title));
                }
            }
        }

        /// <summary>
        /// Đường dẫn icon hoặc ký hiệu icon biểu diễn node (ví dụ: glyph "📁", "🖧", hoặc đường dẫn file ảnh)
        /// </summary>
        public string Icon
        {
            get => _icon;
            set
            {
                if (SetProperty(ref _icon, value))
                {
                    OnPropertyChanged(nameof(IconGlyph));
                }
            }
        }

        /// <summary>
        /// Danh sách các thiết bị/nhánh con trực thuộc. Khởi tạo sẵn danh sách rỗng để tránh NullReferenceException.
        /// </summary>
        public ObservableCollection<NavigationNode> Children
        {
            get => _children;
            set => SetProperty(ref _children, value);
        }

        /// <summary>
        /// Lưu trữ thể hiện (instance) của ViewModel tương ứng với màn hình sẽ hiển thị
        /// ở cột không gian làm việc bên phải (ContentControl) khi click vào Node này (View Routing).
        /// </summary>
        public object? WorkspaceViewModel
        {
            get => _workspaceViewModel;
            set => SetProperty(ref _workspaceViewModel, value);
        }

        /// <summary>
        /// Quản lý trạng thái mở rộng/thu gọn nhánh trên TreeView giao diện
        /// </summary>
        public bool IsExpanded
        {
            get => _isExpanded;
            set => SetProperty(ref _isExpanded, value);
        }

        /// <summary>
        /// Quản lý trạng thái được chọn (highlight) của nhánh trên TreeView giao diện
        /// </summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        #region Thuộc tính bổ trợ & Tương thích ngược (Backward Compatibility)

        private string? _title;
        /// <summary>
        /// Bí danh tương thích ngược cho Name (Title)
        /// </summary>
        public string Title
        {
            get => string.IsNullOrEmpty(_title) ? _name : _title;
            set
            {
                if (SetProperty(ref _title, value))
                {
                    if (string.IsNullOrEmpty(_name))
                    {
                        _name = value;
                        OnPropertyChanged(nameof(Name));
                    }
                }
            }
        }

        /// <summary>
        /// Bí danh tương thích ngược cho Icon (IconGlyph)
        /// </summary>
        public string IconGlyph
        {
            get => _icon;
            set => Icon = value;
        }

        private string _nodeKey = string.Empty;
        /// <summary>
        /// Khóa định danh kỹ thuật của Node (ví dụ: "RS485", "RS422", "Ethernet", "FreeProtocol")
        /// </summary>
        public string NodeKey
        {
            get => _nodeKey;
            set => SetProperty(ref _nodeKey, value);
        }

        private string _description = string.Empty;
        /// <summary>
        /// Mô tả chi tiết kỹ thuật hiển thị tại thẻ Details View của TIA Portal
        /// </summary>
        public string Description
        {
            get => _description;
            set => SetProperty(ref _description, value);
        }

        private string _statusText = string.Empty;
        /// <summary>
        /// Chuỗi trạng thái hiển thị ngắn gọn (ví dụ: "Sẵn Sàng", "2 Kênh Tx/Rx")
        /// </summary>
        public string StatusText
        {
            get => _statusText;
            set => SetProperty(ref _statusText, value);
        }

        private NetworkProtocolType _protocolType;
        /// <summary>
        /// Loại giao thức truyền thông tương ứng (nếu có)
        /// </summary>
        public NetworkProtocolType ProtocolType
        {
            get => _protocolType;
            set => SetProperty(ref _protocolType, value);
        }

        #endregion

        #region Constructors & Helpers

        /// <summary>
        /// Khởi tạo mặc định với danh sách con rỗng để tránh NullReference
        /// </summary>
        public NavigationNode()
        {
            _children = new ObservableCollection<NavigationNode>();
        }

        /// <summary>
        /// Khởi tạo với tên, ViewModel giao diện và icon
        /// </summary>
        public NavigationNode(string name, object? workspaceViewModel = null, string icon = "")
        {
            _name = name;
            _workspaceViewModel = workspaceViewModel;
            _icon = icon;
            _children = new ObservableCollection<NavigationNode>();
        }

        /// <summary>
        /// Phương thức hỗ trợ thêm nhanh một nhánh con vào danh sách
        /// </summary>
        public NavigationNode AddChild(NavigationNode child)
        {
            _children.Add(child);
            return this;
        }

        #endregion
    }
}
