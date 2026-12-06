namespace MangTruyenThong.Models
{
    /// <summary>
    /// Đại diện cho một Node trong cây Project Tree chuẩn công nghiệp (TIA Portal Style).
    /// Kế thừa NavigationNode để tương thích hoàn toàn với hệ thống điều hướng và View Routing.
    /// </summary>
    public class NavigationNodeItem : NavigationNode
    {
        private bool _isConnected;
        public bool IsConnected
        {
            get => _isConnected;
            set
            {
                if (_isConnected != value)
                {
                    _isConnected = value;
                    OnPropertyChanged();
                }
            }
        }

        public NavigationNodeItem() : base() { }

        public NavigationNodeItem(string title, NetworkProtocolType protocolType, string description = "", string nodeKey = "", string iconGlyph = "🖧")
            : base(title, null, iconGlyph)
        {
            ProtocolType = protocolType;
            Description = description;
            NodeKey = string.IsNullOrEmpty(nodeKey) ? protocolType.ToString() : nodeKey;
            StatusText = "Sẵn Sàng";
        }

        public NavigationNodeItem(string title, string nodeKey, string description = "", string iconGlyph = "📁")
            : base(title, null, iconGlyph)
        {
            NodeKey = nodeKey;
            Description = description;
            StatusText = "Sẵn Sàng";
        }
    }
}
