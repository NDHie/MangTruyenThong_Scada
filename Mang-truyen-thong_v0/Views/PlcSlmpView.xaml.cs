using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MangTruyenThong.Models;

namespace MangTruyenThong.Views
{
    /// <summary>
    /// Interaction logic for PlcSlmpView.xaml
    /// </summary>
    public partial class PlcSlmpView : UserControl
    {
        public PlcSlmpView()
        {
            InitializeComponent();
        }

        /// <summary>
        /// Nhấp đúp vào một dòng gói tin SLMP để mở cửa sổ "Bộ Giải Mã Gói Tin & Đối Chiếu Vật Lý".
        /// Cho phép user "mở các mục đọc gói tin" để xem hệ thống đang truyền thông như thế nào.
        /// </summary>
        private void OnPlcFramesListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is not ListBox listBox) return;
            if (listBox.SelectedItem is not NetworkFrameItem frame) return;
            PacketInspectorLauncher.Open(frame, listBox.PointToScreen(e.GetPosition(listBox)));
        }
    }
}
