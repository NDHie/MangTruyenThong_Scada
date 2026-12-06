using System;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace MangTruyenThong.Controllers
{
    /// <summary>
    /// SLMP (Seamless Message Protocol) over TCP/IP cho PLC FX5U — khung 3E BINARY.
    /// Port mặc định: 5007. KHÔNG có XOR checksum (SLMP over Ethernet — integrity do TCP đảm bảo).
    ///
    /// QUY TẮC ENDIANNESS (SLMP 3E binary): mọi trường số multi-byte là LITTLE-ENDIAN (LSB trước).
    /// Ngoại lệ: Subheader là bit-pattern chuẩn: request = 50 00, response = D0 00.
    ///
    /// Layout KHUNG CHUẨN (đã kiểm chứng với PLC thật + chuẩn chập pymcprotocol 0.3.0):
    ///
    /// REQUEST  (PC → PLC):
    ///   50 00 | NetNo | PcNo | IO No(LE) | Station | DataLen(LE) | Timer(2) | Cmd(LE) | SubCmd(LE) | HeadDev(3,LE, SỐ TRƯỚC) | DevCode(1) | Count(LE) | Data
    ///
    /// RESPONSE (PLC → PC):
    ///   D0 00 | NetNo | PcNo | IO No    | Station | DataLen(LE) | ENDCODE([9..10], LE) | Data([11..], LE)
    ///   — KHÔNG có cmd echo; khung lỗi có thể dài hơn (PLC đính kèm thông tin module).
    /// </summary>
    public sealed class SlmpTcpIoService : IDisposable
    {
        // ---- SLMP constants ----
        public const ushort SubheaderRequest = 0x5000;   // bit pattern trên dây: 50 00
        public const ushort SubheaderResponse = 0xD000;  // bit pattern trên dây: D0 00

        // Device codes (MELSEC FX5U — binary device code)
        public const byte DevCodeX = 0x9C;   // Input relay
        public const byte DevCodeY = 0x9D;   // Output relay
        public const byte DevCodeM = 0x90;   // Internal relay
        public const byte DevCodeL = 0x92;   // Latch relay
        public const byte DevCodeF = 0x93;   // Annunciator
        public const byte DevCodeB = 0xA0;   // Link relay
        public const byte DevCodeD = 0xA8;   // Data register
        public const byte DevCodeW = 0xB4;   // Link register
        public const byte DevCodeSD = 0xA9;  // Special register
        public const byte DevCodeSM = 0x91;  // Special relay
        public const byte DevCodeTN = 0xC0;  // Timer current value
        public const byte DevCodeTS = 0xC1;  // Timer contact
        public const byte DevCodeTC = 0xC2;  // Timer coil
        public const byte DevCodeCN = 0xC6;  // Counter current value

        // Commands (SLMP command NUMBER; trên dây đóng gói LITTLE-ENDIAN)
        public const ushort CmdBatchRead = 0x0401;
        public const ushort CmdBatchWrite = 0x1401;
        public const ushort SubCmdWord = 0x0000;  // word units (2 byte/điểm)
        public const ushort SubCmdBit = 0x0001;   // bit units  (binary: điểm đầu = BIT 4 của byte)

        public const int DefaultSlmpPort = 5007;

        private readonly string _ip;
        private readonly int _port;
        private readonly int _timeoutMs;

        private TcpClient? _client;
        private readonly object _ioLock = new();
        private bool _disposed;

        /// <summary>IP PLC đang cấu hình.</summary>
        public string PeerIp => _ip;

        public bool IsConnected
        {
            get { lock (_ioLock) { return _client is { Connected: true }; } }
        }

        /// <summary>Thông báo lỗi kết nối TCP chi tiết (null nếu chưa lỗi).</summary>
        public string? LastConnectError { get; private set; }

        /// <summary>End Code từ lần trao đổi SLMP gần nhất của PLC (null nếu chưa trao đổi / không lỗi).</summary>
        public ushort? LastErrorCode { get; private set; }

        /// <summary>Mô tả lỗi SLMP cuối (null nếu OK).</summary>
        public string? LastError { get; private set; }

        public SlmpTcpIoService(string ipAddress, int port = DefaultSlmpPort, int timeoutMs = 2000)
        {
            if (string.IsNullOrWhiteSpace(ipAddress))
                throw new ArgumentException("Phải truyền IP PLC.", nameof(ipAddress));

            _ip = ipAddress;
            _port = port is > 0 and < 65536 ? port : DefaultSlmpPort;
            _timeoutMs = Math.Max(200, timeoutMs);
        }

        // ==================== Connection ====================

        /// <summary>Kết nối TCP tới PLC (không block UI). Trả true nếu thành công.</summary>
        public Task<bool> ConnectAsync() => ConnectAsync(null, CancellationToken.None);

        /// <summary>Kết nối TCP tới PLC với timeout tùy chọn và CancellationToken.</summary>
        public async Task<bool> ConnectAsync(int? connectTimeoutMs, CancellationToken cancellationToken = default)
        {
            TcpClient? client = null;
            try
            {
                lock (_ioLock) DisconnectInternal();

                int effectiveTimeoutMs = Math.Max(200, connectTimeoutMs ?? _timeoutMs);
                client = new TcpClient
                {
                    ReceiveTimeout = _timeoutMs,
                    SendTimeout = _timeoutMs
                };
                using var timeoutCts = new CancellationTokenSource(
                    connectTimeoutMs.HasValue ? effectiveTimeoutMs : Math.Min(effectiveTimeoutMs, 5000));
                using var linkedCts = cancellationToken.CanBeCanceled
                    ? CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, cancellationToken)
                    : null;
                var effectiveToken = linkedCts?.Token ?? timeoutCts.Token;

                await client.ConnectAsync(_ip, _port, effectiveToken);

                lock (_ioLock) _client = client;
                client = null;
                LastConnectError = null;
                return _client.Connected;
            }
            catch (OperationCanceledException)
            {
                int effectiveTimeoutMs = Math.Max(200, connectTimeoutMs ?? _timeoutMs);
                LastConnectError = cancellationToken.IsCancellationRequested
                    ? "Đã hủy kết nối tới PLC."
                    : $"PLC tại {_ip}:{_port} không phản hồi (timeout {effectiveTimeoutMs} ms) — kiểm tra IP / dây LAN.";
                Debug.WriteLine($"[SlmpTcpIoService] ConnectAsync timeout/canceled tới {_ip}:{_port}.");
                try { client?.Dispose(); } catch { }
                lock (_ioLock) DisconnectInternal();
                return false;
            }
            catch (SocketException ex)
            {
                LastConnectError = ex.SocketErrorCode == SocketError.ConnectionRefused
                    ? $"PC tới được PLC nhưng cổng {_port} không mở — kiểm tra SLMP port trong GX Works3."
                    : $"Lỗi kết nối tới {_ip}:{_port} — {ex.SocketErrorCode}.";
                Debug.WriteLine($"[SlmpTcpIoService] ConnectAsync lỗi: {ex.SocketErrorCode}.");
                try { client?.Dispose(); } catch { }
                lock (_ioLock) DisconnectInternal();
                return false;
            }
            catch (Exception ex)
            {
                LastConnectError = $"Lỗi kết nối: {ex.Message}";
                Debug.WriteLine($"[SlmpTcpIoService] ConnectAsync lỗi: {ex.Message}");
                try { client?.Dispose(); } catch { }
                lock (_ioLock) DisconnectInternal();
                return false;
            }
        }

        /// <summary>Ngắt kết nối TCP.</summary>
        public void Disconnect()
        {
            lock (_ioLock) DisconnectInternal();
        }

        private void DisconnectInternal()
        {
            try { _client?.Close(); } catch { /* ignore */ }
            _client = null;
        }

        // ==================== Public I/O ====================

        /// <summary>
        /// SLMP Batch Read (command 0x0401, word units). Đọc <paramref name="count"/> word
        /// từ device <paramref name="deviceCode"/> tại địa chỉ <paramref name="address"/>.
        /// Trả null nếu lỗi / timeout / End Code khác 0.
        /// </summary>
        public ushort[]? BatchRead(byte deviceCode, int address, int count)
        {
            byte[]? response = Exchange(BuildBatchReadRequest(deviceCode, address, count));
            bool ok = ParseReadResponse(response, count, out var values);
            RecordError(ok, response);
            return ok ? values : null;
        }

        /// <summary>
        /// SLMP Batch Read (command 0x0401, BIT units — subcommand 0001H).
        /// Dùng cho bit device M (vd đọc M1000 chọn thiết bị) — không cần căn lề 16 điểm.
        /// Trả null nếu lỗi / timeout / End Code khác 0.
        /// </summary>
        public bool[]? ReadBits(byte deviceCode, int address, int count)
        {
            byte[]? response = Exchange(BuildBitReadRequest(deviceCode, address, count));
            bool ok = ParseBitReadResponse(response, count, out var bits);
            RecordError(ok, response);
            return ok ? bits : null;
        }

        /// <summary>Đọc 1 điểm bit device (thuận tiện cho ép kiểu 1 điểm).</summary>
        public bool? ReadBit(byte deviceCode, int address)
            => ReadBits(deviceCode, address, 1) is { Length: 1 } bits ? bits[0] : null;

        /// <summary>Đọc 1 word (code đơn giản). Trả true nếu PLC xác nhận (End Code = 0).</summary>
        public bool WriteWord(byte deviceCode, int address, ushort value)
            => BatchWrite(deviceCode, address, new[] { value });

        /// <summary>
        /// SLMP Batch Write (command 0x1401, WORD units — subcommand 0000H).
        /// Dành cho device word (D, W…). CHÚ Ý: ghi word-unit lên bit device (M/Y/B…)
        /// yêu cầu địa chỉ đầu chia hết cho 16; bit device không lề → dùng <see cref="WriteBit"/>.
        /// </summary>
        public bool BatchWrite(byte deviceCode, int address, ushort[] values)
        {
            if (values.Length == 0) return false;
            byte[]? response = Exchange(BuildBatchWriteRequest(deviceCode, address, values));
            bool ok = ParseWriteResponse(response);
            RecordError(ok, response);
            return ok;
        }

        /// <summary>
        /// Ghi BIT-unit (command 0x1401, subcommand 0001H — binary).
        /// QUY TẮC ĐÓNG GÓI (chuẩn MELSEC, đối chiếu pymcprotocol): điểm thứ NHẤT nằm ở BIT 4
        /// của byte đầu, điểm thứ HAI ở BIT 0 của cùng byte. 1 điểm ON → byte = 0x10.
        /// Dành cho bit device M (M1000, M2014…) — không cần căn lề 16 điểm.
        /// </summary>
        public bool WriteBit(byte deviceCode, int address, bool on)
        {
            byte[]? response = Exchange(BuildBitWriteRequest(deviceCode, address, on));
            bool ok = ParseWriteResponse(response);
            RecordError(ok, response);
            return ok;
        }

        // ==================== Frame Builders (3E BINARY — LITTLE-ENDIAN) ====================

        /// <summary>Build SLMP Batch Read request (word units). DataLen = 12.</summary>
        public static byte[] BuildBatchReadRequest(byte deviceCode, int address, int count)
        {
            const int dataLen = 12; // Timer(2)+Cmd(2)+Sub(2)+HeadDev(3)+DevCode(1)+Count(2)
            var frame = new byte[9 + dataLen];

            frame[0] = 0x50; frame[1] = 0x00;             // Subheader (bit pattern)
            frame[2] = 0x00;                               // Network No
            frame[3] = 0xFF;                               // PC No
            frame[4] = 0xFF; frame[5] = 0x03;              // Module I/O No 0x03FF → LE
            frame[6] = 0x00;                               // Station No (own station)
            frame[7] = dataLen & 0xFF; frame[8] = (dataLen >> 8) & 0xFF; // DataLen → LE
            // frame[9..10] = Monitoring timer = 00 00 (đã zero-init)
            frame[11] = (byte)(CmdBatchRead & 0xFF); frame[12] = (byte)((CmdBatchRead >> 8) & 0xFF); // 0x0401 → 01 04
            frame[13] = 0x00; frame[14] = 0x00;            // Subcommand 0000H (word)
            frame[15] = (byte)(address & 0xFF);            // Head device SỐ TRƯỚC, 3 byte LE: LSB, MSB, 0x00
            frame[16] = (byte)((address >> 8) & 0xFF);
            frame[17] = 0x00;
            frame[18] = deviceCode;                        // Device code CUỐI (sau số) ← chuẩn MELSEC binary
            frame[19] = (byte)(count & 0xFF); frame[20] = (byte)((count >> 8) & 0xFF); // Count → LE
            return frame;
        }

        /// <summary>Build SLMP Batch Write request (word units). DataLen = 12 + 2*n.</summary>
        public static byte[] BuildBatchWriteRequest(byte deviceCode, int address, ushort[] values)
        {
            int count = values.Length;
            const int headerLen = 12;
            int dataLen = headerLen + count * 2;           // mỗi word 2 byte (LE)
            var frame = new byte[9 + dataLen];

            frame[0] = 0x50; frame[1] = 0x00;
            frame[2] = 0x00;
            frame[3] = 0xFF;
            frame[4] = 0xFF; frame[5] = 0x03;
            frame[6] = 0x00;
            frame[7] = (byte)(dataLen & 0xFF); frame[8] = (byte)((dataLen >> 8) & 0xFF); // LE
            // frame[9..10] = timer 00 00
            frame[11] = (byte)(CmdBatchWrite & 0xFF); frame[12] = (byte)((CmdBatchWrite >> 8) & 0xFF); // 0x1401 → 01 14
            frame[13] = 0x00; frame[14] = 0x00;            // Subcommand 0000H (word)
            frame[15] = (byte)(address & 0xFF);            // Head device số trước (3 LE)
            frame[16] = (byte)((address >> 8) & 0xFF);
            frame[17] = 0x00;
            frame[18] = deviceCode;                        // device code cuối
            frame[19] = (byte)(count & 0xFF); frame[20] = (byte)((count >> 8) & 0xFF); // LE
            for (int i = 0; i < count; i++)
            {
                frame[21 + i * 2]     = (byte)(values[i] & 0xFF);        // LSB trước (LE)
                frame[21 + i * 2 + 1] = (byte)((values[i] >> 8) & 0xFF);
            }
            return frame;
        }

        /// <summary>
        /// Build SLMP Batch Write request (BIT units, subcommand 0001H).
        /// Binary: điểm thứ NHẤT = BIT 4 của byte, điểm thứ HAI = BIT 0 (chuẩn pymcprotocol/MELSEC).
        /// 1 điểm ON → 0x10, OFF → 0x00. DataLen = 12 + 1 = 13.
        /// </summary>
        public static byte[] BuildBitWriteRequest(byte deviceCode, int address, bool on)
        {
            const int dataLen = 13;                        // 12 header + 1 byte bit data
            var frame = new byte[9 + dataLen];

            frame[0] = 0x50; frame[1] = 0x00;
            frame[2] = 0x00;
            frame[3] = 0xFF;
            frame[4] = 0xFF; frame[5] = 0x03;
            frame[6] = 0x00;
            frame[7] = dataLen & 0xFF; frame[8] = (dataLen >> 8) & 0xFF; // 0D 00 (LE)
            // frame[9..10] = timer 00 00
            frame[11] = (byte)(CmdBatchWrite & 0xFF); frame[12] = (byte)((CmdBatchWrite >> 8) & 0xFF); // 01 14
            frame[13] = (byte)(SubCmdBit & 0xFF); frame[14] = (byte)((SubCmdBit >> 8) & 0xFF); // 0x0001 → 01 00
            frame[15] = (byte)(address & 0xFF);            // Head device số trước (3 LE)
            frame[16] = (byte)((address >> 8) & 0xFF);
            frame[17] = 0x00;
            frame[18] = deviceCode;
            frame[19] = 0x01; frame[20] = 0x00;            // Count = 1 → LE
            frame[21] = on ? (byte)0x10 : (byte)0x00;      // ĐIỂM ĐẦU = BIT 4: ON → 0x10
            return frame;
        }

        // ==================== Response Parsers ====================
        // Response: D0 00 [0-1] net[2] pc[3] IO[4-5] station[6] len[7-8 LE] ENDCODE[9-10 LE] data[11+ LE]

        /// <summary>Build SLMP Batch Read request (BIT units, subcommand 0001H). DataLen = 12.</summary>
        public static byte[] BuildBitReadRequest(byte deviceCode, int address, int count)
        {
            const int dataLen = 12; // Timer(2)+Cmd(2)+Sub(2)+HeadDev(3)+DevCode(1)+Count(2)
            var frame = new byte[9 + dataLen];

            frame[0] = 0x50; frame[1] = 0x00;
            frame[2] = 0x00;                              // Network No
            frame[3] = 0xFF;                              // PC No
            frame[4] = 0xFF; frame[5] = 0x03;             // Module I/O No 0x03FF → LE
            frame[6] = 0x00;                              // Station No (own station)
            frame[7] = dataLen & 0xFF; frame[8] = (dataLen >> 8) & 0xFF; // LE
            // frame[9..10] = timer 00 00
            frame[11] = (byte)(CmdBatchRead & 0xFF); frame[12] = (byte)((CmdBatchRead >> 8) & 0xFF); // 01 04
            frame[13] = (byte)(SubCmdBit & 0xFF); frame[14] = (byte)((SubCmdBit >> 8) & 0xFF); // 0x0001 → 01 00
            frame[15] = (byte)(address & 0xFF);           // Head device SỐ TRƯỚC (3 LE)
            frame[16] = (byte)((address >> 8) & 0xFF);
            frame[17] = 0x00;
            frame[18] = deviceCode;                       // Device code CUỐI
            frame[19] = (byte)(count & 0xFF); frame[20] = (byte)((count >> 8) & 0xFF); // LE
            return frame;
        }

        /// <summary>
        /// Parse SLMP Batch Read (bit units) response: EndCode [9,10] LE, data từ [11].
        /// Đóng gói bit (chuẩn MELSEC/pymc): điểm chẵn (index 0,2…) = BIT 4 của byte, điểm lẻ = BIT 0.
        /// </summary>
        public static bool ParseBitReadResponse(byte[]? response, int count, out bool[] values)
        {
            values = Array.Empty<bool>();
            if (response == null || response.Length < 11) return false;
            if (response[0] != 0xD0 || response[1] != 0x00) return false;

            ushort endCode = (ushort)(response[9] | (response[10] << 8)); // LE
            if (endCode != 0) return false;

            var result = new bool[count];
            for (int i = 0; i < count; i++)
            {
                int byteIndex = 11 + i / 2;
                if (byteIndex >= response.Length) { values = result; return false; }
                int bitMask = (i % 2 == 0) ? 0x10 : 0x01; // điểm đầu = bit 4, điểm kế = bit 0
                result[i] = (response[byteIndex] & bitMask) != 0;
            }
            values = result;
            return true;
        }

        /// <summary>Parse SLMP Batch Read response (EndCode [9,10] LE, word LE từ [11]). Trả false nếu lỗi.</summary>
        public static bool ParseReadResponse(byte[]? response, int expectedCount, out ushort[] values)
        {
            values = Array.Empty<ushort>();
            if (response == null || response.Length < 11) return false;
            if (response[0] != 0xD0 || response[1] != 0x00) return false;

            ushort endCode = (ushort)(response[9] | (response[10] << 8)); // LE
            if (endCode != 0) return false;

            const int dataStart = 11;
            int wordCount = Math.Min(expectedCount, (response.Length - dataStart) / 2);
            var result = new ushort[wordCount];
            for (int i = 0; i < wordCount; i++)
            {
                int o = dataStart + i * 2;
                result[i] = (ushort)(response[o] | (response[o + 1] << 8)); // LE
            }
            values = result;
            return true;
        }

        /// <summary>Parse SLMP write response (End Code tại [9..10] LE). Response write tối thiểu 11 byte.</summary>
        public static bool ParseWriteResponse(byte[]? response)
        {
            if (response == null || response.Length < 11) return false;
            if (response[0] != 0xD0 || response[1] != 0x00) return false;

            ushort endCode = (ushort)(response[9] | (response[10] << 8)); // LE
            return endCode == 0;
        }

        // ==================== Error helpers ====================

        private void RecordError(bool ok, byte[]? response)
        {
            if (ok) { LastErrorCode = null; LastError = null; return; }

            if (response != null && response.Length >= 11 && response[0] == 0xD0)
            {
                ushort code = (ushort)(response[9] | (response[10] << 8));
                LastErrorCode = code;
                LastError = DescribeSlmpError(code);
            }
            else
            {
                LastErrorCode = null;
                LastError = "PLC không trả khung SLMP hợp lệ (timeout / mất kết nối).";
            }
            Debug.WriteLine($"[SlmpTcpIoService] {LastError}");
        }

        /// <summary>Mô tả mã lỗi SLMP thường gặp (xem SLMP Reference Manual — End Code).</summary>
        private static string DescribeSlmpError(ushort code)
        {
            switch (code)
            {
                case 0xC059: return "SLMP C059: lệnh/subcommand không hỗ trợ (kiểm tra cmd, subcmd).";
                case 0xC05A: return "SLMP C05A: dữ liệu ghi sai (giá trị ngoài vùng device).";
                case 0xC05B: return "SLMP C05B: device code sai — thứ tự phải là SỐ trước CODE sau.";
                case 0xC05C: return "SLMP C05C: head device ngoài vùng (địa chỉ/định dạng device sai).";
                case 0xC05D: return "SLMP C05D: không thể giám sát khi CPU đang RUN.";
                case 0xC05F: return "SLMP C05F: CPU ở trạng thái không cho phép truy cập.";
                case 0xC064: return "SLMP C064: CPU đang ghi ROM (lệnh bị từ chối tạm thời).";
                default: return $"SLMP End Code 0x{code:X4}.";
            }
        }

        // ==================== TCP Exchange ====================

        /// <summary>Gửi request và đọc response: header 9 byte (DataLen tại [7-8] LE) + body dataLen.</summary>
        private byte[]? Exchange(byte[] request)
        {
            lock (_ioLock)
            {
                if (_client is not { Connected: true }) return null;
                try
                {
                    var stream = _client.GetStream();
                    stream.Write(request, 0, request.Length);

                    var header = new byte[9];
                    if (!ReadExact(stream, header, 9))
                    {
                        DisconnectInternal();
                        return null;
                    }

                    if (header[0] != 0xD0 || header[1] != 0x00)
                    {
                        DisconnectInternal();
                        return null; // Subheader response
                    }

                    int dataLen = header[7] | (header[8] << 8); // LE
                    if (dataLen < 2 || dataLen > 9216)
                    {
                        DisconnectInternal();
                        return null; // write resp: len=2; khung lỗi có thể dài
                    }

                    var body = new byte[dataLen];
                    if (!ReadExact(stream, body, dataLen))
                    {
                        DisconnectInternal();
                        return null;
                    }

                    var response = new byte[9 + dataLen];
                    Array.Copy(header, 0, response, 0, 9);
                    Array.Copy(body, 0, response, 9, dataLen);
                    return response;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[SlmpTcpIoService] Exchange lỗi: {ex.Message}");
                    DisconnectInternal(); // socket hỏng → ngắt, controller sẽ reconnect ở vòng sau
                    return null;
                }
            }
        }

        private static bool ReadExact(NetworkStream stream, byte[] buffer, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = stream.Read(buffer, total, count - total);
                if (read <= 0) return false; // server đóng kết nối
                total += read;
            }
            return true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Disconnect();
        }
    }
}
