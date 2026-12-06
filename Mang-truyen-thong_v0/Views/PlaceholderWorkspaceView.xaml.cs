using System.Windows.Controls;

namespace MangTruyenThong.Views
{
    public partial class PlaceholderWorkspaceView : UserControl
    {
        public PlaceholderWorkspaceView()
        {
            InitializeComponent();
        }

        public void Configure(string title, string badge, string description, string icon = "⚙")
        {
            TxtTitle.Text = title;
            TxtBadge.Text = badge;
            TxtDescription.Text = description;
            TxtIcon.Text = icon;
        }
    }
}
