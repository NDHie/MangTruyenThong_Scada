using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using SharpPcap;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Thông tin Card mạng bọc từ SharpPcap ILiveDevice kết hợp NetworkInterface của .NET.
    /// </summary>
    public class EthernetInterfaceItem
    {
        public ILiveDevice Device { get; }
        public string Name { get; }
        public string FriendlyName { get; }
        public string Description { get; }
        public string IpAddress { get; }
        public bool IsUp { get; }
        public bool IsBridge { get; }
        public bool IsUsb { get; }
        public bool IsPhysicalEthernet { get; }

        public string DisplayText
        {
            get
            {
                if (IsBridge)
                {
                    string ip = !string.IsNullOrEmpty(IpAddress) ? $" • IP: {IpAddress}" : "";
                    return $"[Network Bridge - Card ảo] {Description}{ip}";
                }

                if (IsUsb)
                {
                    string ip = !string.IsNullOrEmpty(IpAddress) ? $" • IP: {IpAddress}" : "";
                    return $"[USB-LAN] {FriendlyName}: {Description}{ip}";
                }

                if (IsPhysicalEthernet)
                {
                    string ip = !string.IsNullOrEmpty(IpAddress) ? $" • IP: {IpAddress}" : "";
                    return $"[LAN] {FriendlyName}: {Description}{ip}";
                }

                string tag = !string.IsNullOrEmpty(FriendlyName) ? FriendlyName : "Adapter";
                string fallbackIp = !string.IsNullOrEmpty(IpAddress) ? $" • IP: {IpAddress}" : "";
                string status = IsUp ? "" : " [Ngắt kết nối]";
                return $"{tag}: {Description}{fallbackIp}{status}";
            }
        }

        public EthernetInterfaceItem(ILiveDevice device)
        {
            Device = device;
            Name = device.Name ?? "Unknown";

            NetworkInterface? matchedNi = null;
            try
            {
                matchedNi = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(ni =>
                    !string.IsNullOrEmpty(ni.Id) && Name.Contains(ni.Id, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
            }

            if (matchedNi != null)
            {
                FriendlyName = matchedNi.Name;
                Description = matchedNi.Description;
                IsUp = matchedNi.OperationalStatus == OperationalStatus.Up;

                var ipProp = matchedNi.GetIPProperties()?.UnicastAddresses
                    .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);
                IpAddress = ipProp?.Address.ToString() ?? "";
            }
            else
            {
                FriendlyName = "Adapter";
                string rawDesc = device.Description ?? "Network Adapter";
                if (rawDesc.StartsWith("Network adapter '", StringComparison.OrdinalIgnoreCase))
                {
                    int end = rawDesc.IndexOf("'", 17);
                    Description = (end > 17) ? rawDesc.Substring(17, end - 17) : rawDesc;
                }
                else
                {
                    Description = rawDesc;
                }
                IpAddress = "";
                IsUp = true;
            }

            IsBridge = FriendlyName.Contains("Bridge", StringComparison.OrdinalIgnoreCase) ||
                       FriendlyName.Contains("Cầu nối", StringComparison.OrdinalIgnoreCase) ||
                       Description.Contains("Multiplexor", StringComparison.OrdinalIgnoreCase) ||
                       Description.Contains("Bridge", StringComparison.OrdinalIgnoreCase);

            IsUsb = !IsBridge && (
                FriendlyName.Contains("USB", StringComparison.OrdinalIgnoreCase) ||
                Description.Contains("USB", StringComparison.OrdinalIgnoreCase) ||
                Description.Contains("ASIX", StringComparison.OrdinalIgnoreCase) ||
                Description.Contains("AX88", StringComparison.OrdinalIgnoreCase)
            );

            bool isWifi = FriendlyName.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) ||
                          FriendlyName.Contains("Wireless", StringComparison.OrdinalIgnoreCase) ||
                          Description.Contains("Wireless", StringComparison.OrdinalIgnoreCase) ||
                          Description.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase);

            bool isLoopback = Description.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
                              Name.Contains("Loopback", StringComparison.OrdinalIgnoreCase);

            IsPhysicalEthernet = !IsBridge && !IsUsb && !isWifi && !isLoopback;
        }

        public override string ToString() => DisplayText;
    }

    /// <summary>
    /// Thông tin chi tiết một gói tin Ethernet bắt bởi SharpPcap.
    /// </summary>
    public class CapturedEthernetPacket
    {
        public int Id { get; set; }
        public string Timestamp { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
        public string Destination { get; set; } = string.Empty;
        public string Protocol { get; set; } = string.Empty;
        public int Length { get; set; }
        public string Summary { get; set; } = string.Empty;
        public string PayloadHex { get; set; } = string.Empty;
        public string AsciiPreview { get; set; } = string.Empty;
        public DateTimeOffset CaptureTimestampUtc { get; set; }
        public byte[]? RawPayloadBytes { get; set; }
        public string SourceIp { get; set; } = string.Empty;
        public string DestIp { get; set; } = string.Empty;
        public int SourcePort { get; set; }
        public int DestPort { get; set; }
        public bool IsModbusTcpReadResponse { get; set; }
        public string DecodedDetailText { get; set; } = string.Empty;
        public System.Collections.Generic.List<OsiLayerNode> OsiLayers { get; set; } = new();

        public bool IsRequestPacket =>
            Protocol.Contains("Req", StringComparison.OrdinalIgnoreCase) ||
            Summary.Contains("Request", StringComparison.OrdinalIgnoreCase);

        public bool IsResponsePacket =>
            Protocol.Contains("Resp", StringComparison.OrdinalIgnoreCase) ||
            Summary.Contains("Response", StringComparison.OrdinalIgnoreCase);

        public string FormattedHexDump
        {
            get
            {
                byte[]? bytes = RawPayloadBytes;
                if (bytes == null || bytes.Length == 0)
                {
                    return string.IsNullOrWhiteSpace(PayloadHex) ? "(Không có dữ liệu payload)" : PayloadHex;
                }

                int limit = Math.Min(bytes.Length, 256);
                var sb = new System.Text.StringBuilder();
                for (int offset = 0; offset < limit; offset += 16)
                {
                    int count = Math.Min(16, limit - offset);
                    sb.Append($"{offset:X4}:  ");
                    for (int i = 0; i < 16; i++)
                    {
                        if (i < count) sb.Append($"{bytes[offset + i]:X2} ");
                        else sb.Append("   ");
                        if (i == 7) sb.Append(' ');
                    }
                    sb.Append(" | ");
                    for (int i = 0; i < count; i++)
                    {
                        byte b = bytes[offset + i];
                        sb.Append(b >= 32 && b <= 126 ? (char)b : '.');
                    }
                    if (offset + 16 < limit) sb.AppendLine();
                }
                if (bytes.Length > limit)
                {
                    sb.AppendLine();
                    sb.Append($"... (+{bytes.Length - limit} bytes nữa, tổng {bytes.Length} bytes)");
                }
                return sb.ToString();
            }
        }

        public bool IsSlmpProtocol => Protocol.Contains("SLMP", StringComparison.OrdinalIgnoreCase) ||
                                      Protocol.Contains("MELSOFT", StringComparison.OrdinalIgnoreCase) ||
                                      Protocol.Contains("GOT", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Nút hiển thị một tầng OSI (hoặc thuộc tính con) trong TreeView chi tiết gói tin kiểu Wireshark.
    /// </summary>
    public sealed class OsiLayerNode
    {
        public string Title { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        public bool IsExpanded { get; set; } = true;
        public System.Collections.Generic.List<OsiLayerNode> Children { get; set; } = new();
    }
}
