using System.Windows.Controls;

namespace MangTruyenThong.Views
{
    /// <summary>
    /// Thanh công cụ dùng chung cho các Workspace (RS-485, RS-422).
    /// Chỉ chứa bố cục XAML thuần — toàn bộ logic điều khiển nằm trong BaseWorkspaceViewModel.
    /// DataContext kế thừa từ View cha (Rs485WorkspaceViewModel hoặc Rs422WorkspaceViewModel).
    /// </summary>
    public partial class WorkspaceToolbar : UserControl
    {
        public WorkspaceToolbar()
        {
            InitializeComponent();
        }
    }
}
