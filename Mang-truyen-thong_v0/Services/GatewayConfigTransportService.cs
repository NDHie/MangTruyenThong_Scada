using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    public enum GwcpCommand : byte
    {
        Ping = 0x01,
        GetStatus = 0x02,
        BeginUpload = 0x10,
        UploadChunk = 0x11,
        Validate = 0x12,
        Commit = 0x13,
        Abort = 0x14,
        ReadConfig = 0x20,

        SetMonitor = 0x30,
        GetMonitor = 0x31,
        ResetMonitor = 0x32,
        GetTrace = 0x33,
        WatchSubscribe = 0x34,
        WatchUnsubscribe = 0x35,
        GetWatch = 0x36,
        GetReport = 0x37,

        GetEthConfig = 0x40,
        GetEthHw = 0x41,
        GetEthStatus = 0x43,
        GetBootInfo = 0x45,
        EthTestFault = 0x47,
        GetGwcpDiag = 0x48,
        GetGwcpTxHistory = 0x49,
        GetRtuCacheDiag = 0x4A,
        GetEthResetStatus = 0x4B,
        GetRuntimePolicy = 0x4C,
        GetPollPolicyStatus = 0x4D,

        WatchData = 0x70
    }

    public sealed class GwcpException : Exception
    {
        public GwcpStatus Status { get; }
        public GwcpValidationDetail? ValidationDetail { get; }

        public GwcpException(GwcpStatus status, string message, GwcpValidationDetail? detail = null)
            : base(message)
        {
            Status = status;
            ValidationDetail = detail;
        }
    }

    public readonly record struct GwcpWatchSample(ushort Id, byte Quality, uint RawValue, uint TimestampMs);

    /// <summary>
    /// Giao thức truyền cấu hình &amp; chẩn đoán GWCP V1 qua ESP32 UART0 (57600 8N1, stop-and-wait, CRC32).
    /// Hỗ trợ 1 owner COM duy nhất giữ kết nối liên tục (demux frame bất đồng bộ 0x70 WATCH_DATA riêng khỏi response).
    /// </summary>
    public sealed class GatewayConfigTransportService : IDisposable
    {
        public const int DefaultBaudRate = 57600;
        public const int BaudRate = DefaultBaudRate;
        public const int HeaderSize = GwcpFrameCodec.HeaderSize;
        public const int MaxPayloadBytes = GwcpFrameCodec.MaxPayloadBytes;
        public const int MaxChunkDataBytes = 190;
        public const int DefaultTimeoutMs = 1500;

        private readonly SemaphoreSlim _cmdLock = new(1, 1);
        private readonly object _rxSync = new();
        private readonly List<byte> _rxBuffer = new();

        private SerialPort? _sessionPort;
        private CancellationTokenSource? _rxCts;
        private Task? _rxTask;
        private ushort _seq;
        private bool _disposed;

        private PendingRequest? _pending;

        private sealed class PendingRequest
        {
            public required byte ExpectedResponseCmd { get; init; }
            public required ushort Sequence { get; init; }
            public TaskCompletionSource<byte[]> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public bool IsSessionOpen => _sessionPort is { IsOpen: true };
        public string? ActivePortName => _sessionPort?.IsOpen == true ? _sessionPort.PortName : null;
        public int ActiveBaudRate { get; private set; } = DefaultBaudRate;

        public event Action<GwcpWatchSample>? WatchDataReceived;
        public event Action<bool, string?>? SessionStateChanged;

        public static byte[] BuildFrame(byte command, ushort sequence, ReadOnlySpan<byte> payload, ushort flags = 0)
            => GwcpFrameCodec.BuildFrame(command, sequence, payload, flags);

        public static bool TryExtractFrame(List<byte> buffer, out byte command, out ushort sequence, out byte[] payload)
            => GwcpFrameCodec.TryExtractFrame(buffer, out command, out sequence, out payload);

        public async Task OpenSessionAsync(string portName, int baudRate = DefaultBaudRate, CancellationToken ct = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(GatewayConfigTransportService));
            if (string.IsNullOrWhiteSpace(portName)) throw new ArgumentException("Tên cổng COM trống.", nameof(portName));

            await _cmdLock.WaitAsync(ct);
            try
            {
                CloseSessionInternal(notify: false);

                var port = OpenPort(portName, baudRate);
                _sessionPort = port;
                ActiveBaudRate = baudRate;
                lock (_rxSync) { _rxBuffer.Clear(); }

                _rxCts = new CancellationTokenSource();
                _rxTask = Task.Run(() => RxReaderLoopAsync(port, _rxCts.Token));
            }
            finally
            {
                _cmdLock.Release();
            }

            SessionStateChanged?.Invoke(true, portName);
        }

        public void CloseSession()
        {
            _cmdLock.Wait();
            try
            {
                CloseSessionInternal(notify: true);
            }
            finally
            {
                _cmdLock.Release();
            }
        }

        private void CloseSessionInternal(bool notify)
        {
            var cts = _rxCts;
            _rxCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }

            var port = _sessionPort;
            _sessionPort = null;
            if (port != null)
            {
                try { if (port.IsOpen) port.Close(); } catch { }
                try { port.Dispose(); } catch { }
            }

            lock (_rxSync)
            {
                _rxBuffer.Clear();
                _pending?.Completion.TrySetCanceled();
                _pending = null;
            }

            try { cts?.Dispose(); } catch { }
            _rxTask = null;

            if (notify)
            {
                SessionStateChanged?.Invoke(false, null);
            }
        }

        private async Task RxReaderLoopAsync(SerialPort port, CancellationToken ct)
        {
            var tmp = new byte[512];
            while (!ct.IsCancellationRequested && port.IsOpen)
            {
                try
                {
                    int avail = port.BytesToRead;
                    if (avail > 0)
                    {
                        int read = port.Read(tmp, 0, Math.Min(avail, tmp.Length));
                        if (read > 0)
                        {
                            ProcessIncomingBytes(tmp.AsSpan(0, read));
                        }
                    }
                    else
                    {
                        await Task.Delay(5, ct);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
                {
                    lock (_rxSync)
                    {
                        _pending?.Completion.TrySetException(ex);
                        _pending = null;
                    }

                    // B5: lỗi I/O → dọn phiên + báo UI (không chỉ break im lặng).
                    try { SessionStateChanged?.Invoke(false, null); } catch { }
                    break;
                }
            }
        }

        private void ProcessIncomingBytes(ReadOnlySpan<byte> chunk)
        {
            List<GwcpWatchSample>? watches = null;

            lock (_rxSync)
            {
                for (int i = 0; i < chunk.Length; i++)
                {
                    _rxBuffer.Add(chunk[i]);
                }

                while (TryExtractFrame(_rxBuffer, out byte cmd, out ushort seq, out byte[] payload))
                {
                    if (cmd == (byte)GwcpCommand.WatchData)
                    {
                        if (payload.Length >= 11)
                        {
                            ushort id = (ushort)(payload[0] | (payload[1] << 8));
                            byte q = payload[2];
                            uint raw = (uint)(payload[3] | (payload[4] << 8) | (payload[5] << 16) | (payload[6] << 24));
                            uint ts = (uint)(payload[7] | (payload[8] << 8) | (payload[9] << 16) | (payload[10] << 24));
                            watches ??= new List<GwcpWatchSample>();
                            watches.Add(new GwcpWatchSample(id, q, raw, ts));
                        }
                        continue;
                    }

                    if (_pending != null && cmd == _pending.ExpectedResponseCmd && seq == _pending.Sequence)
                    {
                        var target = _pending;
                        _pending = null;
                        target.Completion.TrySetResult(payload);
                    }
                }
            }

            if (watches != null)
            {
                foreach (var w in watches)
                {
                    WatchDataReceived?.Invoke(w);
                }
            }
        }

        public async Task<byte[]> ExecuteCommandAsync(
            GwcpCommand cmd,
            byte[]? requestPayload = null,
            int timeoutMs = DefaultTimeoutMs,
            CancellationToken ct = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(GatewayConfigTransportService));

            await _cmdLock.WaitAsync(ct);
            try
            {
                var port = _sessionPort;
                if (port == null || !port.IsOpen)
                    throw new InvalidOperationException("Chưa mở phiên kết nối GWCP UART0.");

                return await SendOverOpenSessionAsync(port, cmd, requestPayload, timeoutMs, ct);
            }
            finally
            {
                _cmdLock.Release();
            }
        }

        private async Task<byte[]> SendOverOpenSessionAsync(
            SerialPort port,
            GwcpCommand cmd,
            byte[]? requestPayload,
            int timeoutMs,
            CancellationToken ct)
        {
            ushort seq = NextSequence();
            byte[] tx = BuildFrame((byte)cmd, seq, requestPayload ?? Array.Empty<byte>());
            var pending = new PendingRequest
            {
                ExpectedResponseCmd = (byte)((byte)cmd | 0x80),
                Sequence = seq
            };

            lock (_rxSync)
            {
                _pending = pending;
            }

            try
            {
                port.Write(tx, 0, tx.Length);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(timeoutMs);

                using var reg = timeoutCts.Token.Register(() =>
                {
                    if (ct.IsCancellationRequested)
                        pending.Completion.TrySetCanceled(ct);
                    else
                        pending.Completion.TrySetException(new TimeoutException($"Timeout {timeoutMs} ms khi chờ phản hồi GWCP cho lệnh {cmd}."));
                });

                byte[] respPayload = await pending.Completion.Task;
                return ParseResponsePayload(cmd, respPayload);
            }
            finally
            {
                lock (_rxSync)
                {
                    if (ReferenceEquals(_pending, pending))
                        _pending = null;
                }
            }
        }

        private ushort NextSequence()
        {
            ushort next = unchecked(++_seq);
            if (next == 0) next = ++_seq; // Sequence request theo đặc tả: 1..65535
            return next;
        }

        private static byte[] ParseResponsePayload(GwcpCommand cmd, byte[] respPayload)
        {
            if (respPayload.Length < 1)
                throw new InvalidDataException($"Phản hồi GWCP cho {cmd} thiếu byte Status.");

            var status = (GwcpStatus)respPayload[0];
            if (status != GwcpStatus.Ok)
            {
                GwcpValidationDetail? detail = null;
                if (status == GwcpStatus.ConfigInvalid && respPayload.Length >= 10)
                {
                    detail = new GwcpValidationDetail
                    {
                        CodecIssue = respPayload[1],
                        Section = respPayload[2],
                        Offset = (uint)(respPayload[3] | (respPayload[4] << 8) | (respPayload[5] << 16) | (respPayload[6] << 24)),
                        ConfigSection = respPayload[7],
                        ConfigIssue = respPayload[8],
                        ObjectId = respPayload[9]
                    };
                }
                string extra = detail != null ? $" ({detail})" : "";
                throw new GwcpException(status, $"ESP32 Gateway trả lỗi {status} cho lệnh {cmd}{extra}.", detail);
            }

            byte[] body = new byte[respPayload.Length - 1];
            if (body.Length > 0) Buffer.BlockCopy(respPayload, 1, body, 0, body.Length);
            return body;
        }

        private async Task<T> RunWithPortAsync<T>(string portName, int baudRate, Func<Func<GwcpCommand, byte[]?, Task<byte[]>>, Task<T>> action, CancellationToken ct)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(GatewayConfigTransportService));
            await _cmdLock.WaitAsync(ct);
            try
            {
                if (_sessionPort is { IsOpen: true } openPort &&
                    string.Equals(openPort.PortName, portName, StringComparison.OrdinalIgnoreCase) &&
                    ActiveBaudRate == baudRate)
                {
                    return await action((cmd, payload) => SendOverOpenSessionAsync(openPort, cmd, payload, DefaultTimeoutMs, ct));
                }

                if (_sessionPort is { IsOpen: true })
                    throw new InvalidOperationException($"Cổng {_sessionPort.PortName} đang mở phiên giám sát; hãy ngắt phiên hoặc chọn đúng cổng đang kết nối.");

                using var transient = OpenPort(portName, baudRate);
                return await action((cmd, payload) => SendTransientAsync(transient, cmd, payload, ct));
            }
            finally
            {
                _cmdLock.Release();
            }
        }

        private async Task<byte[]> SendTransientAsync(SerialPort port, GwcpCommand cmd, byte[]? requestPayload, CancellationToken ct)
        {
            ushort seq = NextSequence();
            byte[] tx = BuildFrame((byte)cmd, seq, requestPayload ?? Array.Empty<byte>());

            port.DiscardInBuffer();
            port.Write(tx, 0, tx.Length);

            var rxList = new List<byte>();
            var tmp = new byte[256];
            var sw = Stopwatch.StartNew();

            while (sw.ElapsedMilliseconds < DefaultTimeoutMs)
            {
                ct.ThrowIfCancellationRequested();

                int avail = port.BytesToRead;
                if (avail > 0)
                {
                    int read = port.Read(tmp, 0, Math.Min(avail, tmp.Length));
                    for (int i = 0; i < read; i++) rxList.Add(tmp[i]);

                    while (TryExtractFrame(rxList, out byte respCmd, out ushort respSeq, out byte[] respPayload))
                    {
                        if (respCmd == (byte)GwcpCommand.WatchData)
                            continue;
                        if (respCmd != (byte)((byte)cmd | 0x80) || respSeq != seq)
                            continue;

                        return ParseResponsePayload(cmd, respPayload);
                    }
                }
                else
                {
                    await Task.Delay(10, ct);
                }
            }

            throw new TimeoutException($"Timeout {DefaultTimeoutMs} ms khi chờ phản hồi GWCP cho lệnh {cmd}.");
        }

        private static SerialPort OpenPort(string portName, int baudRate)
        {
            var port = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 500,
                WriteTimeout = 500,
                DtrEnable = false,
                RtsEnable = false
            };
            port.Open();
            return port;
        }

        public Task PingAsync(string portName, int baudRate = DefaultBaudRate, CancellationToken ct = default)
            => RunWithPortAsync(portName, baudRate, async send =>
            {
                await send(GwcpCommand.Ping, null);
                return true;
            }, ct);

        public Task<GwcpStatusResponse> GetStatusAsync(string portName, int baudRate = DefaultBaudRate, CancellationToken ct = default)
            => RunWithPortAsync(portName, baudRate, async send =>
            {
                byte[] body = await send(GwcpCommand.GetStatus, null);
                return ParseStatusResponse(body);
            }, ct);

        public static GwcpStatusResponse ParseStatusResponse(byte[] body)
        {
            if (body == null || body.Length < 7) throw new InvalidDataException("GET_STATUS payload quá ngắn.");
            return new GwcpStatusResponse
            {
                Uploading = body[0] != 0,
                Validated = body[1] != 0,
                ReceivedBytes = (ushort)(body[2] | (body[3] << 8)),
                ExpectedBytes = (ushort)(body[4] | (body[5] << 8)),
                RestartRequested = body[6] != 0
            };
        }

        public Task<GwcpCommitResult> UploadAndCommitAsync(
            string portName,
            byte[] gwcfImage,
            IProgress<int>? progress = null,
            Action<string>? log = null,
            int baudRate = DefaultBaudRate,
            CancellationToken ct = default)
        {
            if (gwcfImage == null || gwcfImage.Length < GatewayConfigCodec.HeaderSize || gwcfImage.Length > GatewayConfigCodec.MaxImageBytes)
                throw new ArgumentException("Ảnh GWCF không hợp lệ.", nameof(gwcfImage));

            return RunWithPortAsync(portName, baudRate, async send =>
            {
                log?.Invoke($"[GWCP] PING {portName} ({baudRate} 8N1)...");
                await send(GwcpCommand.Ping, null);

                uint imageCrc = GatewayConfigCodec.ComputeCrc32(gwcfImage);
                byte[] beginPayload = new byte[6];
                beginPayload[0] = (byte)(gwcfImage.Length & 0xFF);
                beginPayload[1] = (byte)(gwcfImage.Length >> 8);
                beginPayload[2] = (byte)(imageCrc & 0xFF);
                beginPayload[3] = (byte)((imageCrc >> 8) & 0xFF);
                beginPayload[4] = (byte)((imageCrc >> 16) & 0xFF);
                beginPayload[5] = (byte)((imageCrc >> 24) & 0xFF);

                log?.Invoke($"[GWCP] BEGIN_UPLOAD: {gwcfImage.Length} bytes, CRC32=0x{imageCrc:X8}");
                await send(GwcpCommand.BeginUpload, beginPayload);

                try
                {
                    int offset = 0;
                    while (offset < gwcfImage.Length)
                    {
                        int chunkLen = Math.Min(MaxChunkDataBytes, gwcfImage.Length - offset);
                        byte[] chunkPayload = new byte[2 + chunkLen];
                        chunkPayload[0] = (byte)(offset & 0xFF);
                        chunkPayload[1] = (byte)(offset >> 8);
                        Buffer.BlockCopy(gwcfImage, offset, chunkPayload, 2, chunkLen);

                        await send(GwcpCommand.UploadChunk, chunkPayload);
                        offset += chunkLen;
                        progress?.Report((int)Math.Round(offset * 100.0 / gwcfImage.Length));
                    }

                    log?.Invoke("[GWCP] VALIDATE ảnh cấu hình trên ESP32...");
                    await send(GwcpCommand.Validate, null);

                    log?.Invoke("[GWCP] COMMIT vào NVS dual-bank A/B...");
                    byte[] commitBody = await send(GwcpCommand.Commit, null);
                    byte slot = commitBody.Length >= 1 ? commitBody[0] : (byte)0;
                    uint gen = commitBody.Length >= 5
                        ? (uint)(commitBody[1] | (commitBody[2] << 8) | (commitBody[3] << 16) | (commitBody[4] << 24))
                        : 0;

                    log?.Invoke($"[GWCP] COMMIT OK! Slot={slot}, Generation={gen}. ESP32 đang reboot để áp dụng.");
                    return new GwcpCommitResult { Slot = slot, Generation = gen };
                }
                catch
                {
                    try { await send(GwcpCommand.Abort, null); } catch { }
                    throw;
                }
            }, ct);
        }

        public Task<byte[]> ReadConfigImageAsync(
            string portName,
            Action<string>? log = null,
            int baudRate = DefaultBaudRate,
            CancellationToken ct = default)
            => RunWithPortAsync(portName, baudRate, async send =>
            {
                log?.Invoke($"[GWCP] PING & READ_CONFIG từ {portName} ({baudRate} 8N1)...");
                await send(GwcpCommand.Ping, null);

                var image = new List<byte>();
                ushort offset = 0;
                ushort totalLen = ushort.MaxValue;

                while (offset < totalLen)
                {
                    byte[] req = new byte[] { (byte)(offset & 0xFF), (byte)(offset >> 8) };
                    byte[] body = await send(GwcpCommand.ReadConfig, req);
                    if (body.Length < 4)
                        throw new InvalidDataException("READ_CONFIG phản hồi không đủ 4 byte header.");

                    totalLen = (ushort)(body[0] | (body[1] << 8));
                    ushort respOffset = (ushort)(body[2] | (body[3] << 8));
                    if (respOffset != offset)
                        throw new InvalidDataException($"Offset READ_CONFIG lệch: kỳ vọng {offset}, nhận {respOffset}.");

                    int dataLen = body.Length - 4;
                    if (dataLen == 0) break;

                    for (int i = 4; i < body.Length; i++) image.Add(body[i]);
                    offset = (ushort)image.Count;
                }

                log?.Invoke($"[GWCP] Đọc xong {image.Count} byte ảnh GWCF từ NVS.");
                return image.ToArray();
            }, ct);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CloseSessionInternal(notify: false);
            _cmdLock.Dispose();
        }
    }
}
