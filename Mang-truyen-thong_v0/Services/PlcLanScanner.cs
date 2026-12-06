using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Bộ quét LAN tìm PLC FX5U: quét song song subnet /24 tìm thiết bị
    /// mở cổng Modbus TCP (mặc định 502). Trả về danh sách IP tìm thấy.
    /// Dùng khi chưa biết IP PLC — app tự phát hiện trên mạng LAN.
    /// </summary>
    public sealed class PlcLanScanner
    {
        /// <summary>
        /// Quét subnet tìm thiết bị mở cổng <paramref name="port"/>.
        /// Nếu có hintIp (vd IP cấu hình Ethernet) → ưu tiên quét subnet của nó,
        /// không có → lấy subnet từ IPv4 thật của máy tính.
        /// </summary>
        public async Task<List<string>> ScanAsync(
            string? hintIp = null,
            int port = 502,
            int timeoutMs = 250,
            CancellationToken ct = default)
        {
            string? subnet = ResolveSubnet(hintIp);
            if (subnet == null) return new List<string>();

            var found = new List<string>();
            var tasks = new List<Task>();

            for (int host = 1; host <= 254; host++)
            {
                if (ct.IsCancellationRequested) break;
                string ip = $"{subnet}.{host}";
                tasks.Add(Task.Run(() =>
                {
                    if (IsPortOpen(ip, port, timeoutMs))
                    {
                        lock (found) found.Add(ip);
                    }
                }, ct));
            }

            await Task.WhenAll(tasks);
            return found.OrderBy(ip => ip, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Thử kết nối TCP tới ip:port với timeout ngắn → true nếu cổng mở.</summary>
        private static bool IsPortOpen(string ip, int port, int timeoutMs)
        {
            try
            {
                using var client = new TcpClient();
                var ar = client.BeginConnect(ip, port, null, null);
                if (ar.AsyncWaitHandle.WaitOne(timeoutMs))
                {
                    client.EndConnect(ar);
                    return client.Connected;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Xác định subnet /24 để quét:
        /// - Có hintIp hợp lệ (IPv4) → lấy 3 octet đầu.
        /// - Không → lấy từ IPv4 thật của máy (non-loopback).
        /// </summary>
        private static string? ResolveSubnet(string? hintIp)
        {
            if (!string.IsNullOrWhiteSpace(hintIp) &&
                IPAddress.TryParse(hintIp.Trim(), out var hint) &&
                hint.AddressFamily == AddressFamily.InterNetwork)
            {
                var parts = hintIp.Trim().Split('.');
                if (parts.Length == 4) return $"{parts[0]}.{parts[1]}.{parts[2]}";
            }

            try
            {
                var host = Dns.GetHostEntry(Dns.GetHostName());
                foreach (var ip in host.AddressList)
                {
                    if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                    {
                        var parts = ip.ToString().Split('.');
                        return $"{parts[0]}.{parts[1]}.{parts[2]}";
                    }
                }
            }
            catch
            {
                // ignore → trả null
            }
            return null;
        }
    }
}
