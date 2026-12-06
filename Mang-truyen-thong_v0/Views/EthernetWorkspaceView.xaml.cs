using System.Windows.Controls;
using System.Windows.Input;
using MangTruyenThong.ViewModels;

namespace MangTruyenThong.Views
{
    public partial class EthernetWorkspaceView : UserControl
    {
        public EthernetWorkspaceViewModel? ViewModel => DataContext as EthernetWorkspaceViewModel;

        public EthernetWorkspaceView()
        {
            InitializeComponent();
        }

        /// <summary>
        /// Nhấp đúp vào một dòng gói tin để mở cửa sổ "Bộ Giải Mã Gói Tin &amp; Đối Chiếu Vật Lý".
        /// </summary>
        private void OnEthernetDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is DataGrid grid)
            {
                PacketInspectorLauncher.OpenFromDataGrid(grid, e);
            }
        }
    }
}
