using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MangTruyenThong.Models;

namespace MangTruyenThong.Views
{
    /// <summary>
    /// Điểm khởi chạy chung cho cửa sổ "Bộ Giải Mã Gói Tin".
    ///
    /// Được dùng bởi CẢ HAI tab RS-485 và RS-422 (mỗi tab có nhiều DataGrid)
    /// để hành vi nhấp đúp → mở cửa sổ là nhất quán, không lặp code.
    ///
    /// Giao diện sử dụng: nhấp đúp vào một dòng trên bảng dòng chảy gói tin.
    /// Cửa sổ hiện ở dạng popover neo theo vị trí con trỏ, không che mất danh sách.
    /// </summary>
    public static class PacketInspectorLauncher
    {
        /// <summary>
        /// Xử lý nhấp đúp trên một DataGrid: tìm dòng dưới con trỏ và mở cửa sổ giải mã.
        /// Nếu nhấp đúp vào vùng trống / tiêu đề cột thì không làm gì.
        /// </summary>
        public static void OpenFromDataGrid(DataGrid grid, MouseButtonEventArgs e)
        {
            if (grid == null || e?.OriginalSource is not DependencyObject source) return;

            if (ItemsControl.ContainerFromElement(grid, source) is not DataGridRow row) return;
            if (row.Item is not NetworkFrameItem frame) return;

            // Đồng bộ trạng thái chọn để panel/biểu đồ bên dưới cũng cập nhật theo dòng đang xem
            row.IsSelected = true;
            if (!grid.IsKeyboardFocusWithin)
            {
                grid.Focus();
            }

            Open(frame, grid.PointToScreen(e.GetPosition(grid)));
        }

        /// <summary>
        /// Mở cửa sổ giải mã cho một khung tin, neo tại toạ độ màn hình cho trước.
        /// </summary>
        public static void Open(NetworkFrameItem frame, Point? screenAnchor = null)
        {
            if (frame == null) return;

            var popup = new TelemetryPopupWindow(frame, screenAnchor)
            {
                Owner = Application.Current?.MainWindow
            };

            popup.ShowDialog();
        }
    }
}
