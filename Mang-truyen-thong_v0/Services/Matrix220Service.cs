using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Implementation dịch vụ Matrix 220 Barcode Reader.
    /// - Control channel: TCP Client connect to reader:51236, send 'T', receive STX+payload+CR LF frames.
    /// - Image channel: TCP Server listen on :1000, accept reader connections, receive JPEG frames terminated by "IMG_END_220".
    /// - Transaction state machine: Idle -> Waiting -> Success/Failure/Timeout.
    /// - Cross-thread safety: all events fired on captured SynchronizationContext (UI thread).
    /// </summary>
    public sealed class Matrix220Service : IMatrix220Service
    {
        // ===== Constants =====
        private const string ImageTerminator = "IMG_END_220";
        private const int MaxImageBufferBytes = 20 * 1024 * 1024; // 20 MB
        private const int ControlReceiveBufferSize = 4096;
        private const int ImageReceiveBufferSize = 8192;
        private const int ResponseTimeoutMs = 3000;
        private const byte TriggerByte = 0x54; // ASCII 'T'
        private const byte StxByte = 0x02;
        private const byte CrByte = 0x0D;
        private const byte LfByte = 0x0A;

        private static readonly byte[] TerminatorBytes = Encoding.ASCII.GetBytes(ImageTerminator);
        private static readonly Regex BarcodeRegex = new(
            @"^\s*(\S+)\s+(\S+)\s+\[((?:\s*\(\s*-?\d+\s*,\s*-?\d+\s*\)\s*){4})\]\s*$",
            RegexOptions.Compiled);
        private static readonly Regex PointRegex = new(
            @"\(\s*(-?\d+)\s*,\s*(-?\d+)\s*\)",
            RegexOptions.Compiled);

        // ===== State =====
        private readonly SynchronizationContext _uiContext;
        private readonly object _controlLock = new();
        private readonly object _imageLock = new();
        private CancellationTokenSource? _controlCts;
        private CancellationTokenSource? _imageServerCts;
        private readonly List<byte> _controlRxBuffer = new();
        private TcpClient? _controlClient;
        private NetworkStream? _controlStream;
        private TcpListener? _imageListener;
        private readonly HashSet<TcpClient> _imageClients = new();
        private long _transactionCounter = 0;
        private long _activeTransactionId = 0;
        private TransactionState _state = TransactionState.Disconnected;
        private Timer? _responseTimer;
        private bool _disposed = false;

        private string _currentIp = string.Empty;
        private int _controlPort = 51236;
        private int _imagePort = 1000;
        private string _lastBarcode = string.Empty;
        private string _lastSymbology = string.Empty;
        private readonly List<System.Windows.Point> _lastCorners = new();
        private long _triggerStartTicks = 0;
        private double _lastLatencyMs = 0;
        private WriteableBitmap? _latestImage;
        private string _saveFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "Matrix220");

        // ===== Events =====
        public event Action<bool>? ConnectionStatusChanged;
        public event Action<bool>? ImageClientConnectionChanged;
        public event Action<byte[]>? TxFrameEmitted;
        public event Action<byte[], string, string, IReadOnlyList<System.Windows.Point>>? RawControlReceived;
        public event Action<DateTimeOffset, string, string, byte[]>? RawBarcodeCaptured;
        public event Action<string, string, IReadOnlyList<System.Windows.Point>>? BarcodeReceived;
        public event Action<DateTimeOffset, byte[]>? RawImageCaptured;
        public event Action<byte[], string, IReadOnlyList<System.Windows.Point>>? ImageReceived;
        public event Action<string>? LogEmitted;
        public event Action<string>? ErrorOccurred;

        // ===== Properties =====
        public bool IsConnected
        {
            get
            {
                lock (_controlLock)
                {
                    return _controlClient != null && _controlClient.Connected && _state != TransactionState.Disconnected;
                }
            }
        }

        public string CurrentIp => _currentIp;
        public int ControlPort => _controlPort;
        public int ImagePort => _imagePort;
        public bool IsImageClientConnected
        {
            get { lock (_imageLock) return _imageClients.Count > 0; }
        }
        public string LastBarcode => _lastBarcode;
        public string LastSymbology => _lastSymbology;
        public IReadOnlyList<System.Windows.Point> LastCorners => _lastCorners.AsReadOnly();
        public double LastLatencyMs => _lastLatencyMs;
        public WriteableBitmap? LatestImage => _latestImage;

        public string SaveFolder
        {
            get => _saveFolder;
            set
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    _saveFolder = value;
                    try { Directory.CreateDirectory(_saveFolder); } catch { }
                }
            }
        }

        // ===== Constructor =====
        public Matrix220Service()
        {
            _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();
            _responseTimer = new Timer(OnResponseTimeout, null, Timeout.Infinite, Timeout.Infinite);
            Directory.CreateDirectory(_saveFolder);
        }

        // ===== Public Methods =====
        public async Task<bool> ConnectAsync(string ip, int controlPort = 51236, int imagePort = 1000)
        {
            if (string.IsNullOrWhiteSpace(ip))
            {
                EmitError("IP không hợp lệ.");
                return false;
            }

            lock (_controlLock)
            {
                if (_controlClient != null && _controlClient.Connected)
                {
                    EmitLog("Đã kết nối, ngắt kết nối cũ trước.");
                    DisconnectInternal();
                }
            }

            _currentIp = ip.Trim();
            _controlPort = controlPort;
            _imagePort = imagePort;

            EmitLog($"[TCP] Đang kết nối đến {_currentIp}:{_controlPort} (control) + lắng nghe :{_imagePort} (image)...");

            // 1. Connect control channel
            var controlClient = new TcpClient { ReceiveTimeout = 5000, SendTimeout = 5000 };
            try
            {
                await controlClient.ConnectAsync(_currentIp, _controlPort);
            }
            catch (Exception ex)
            {
                controlClient.Close();
                EmitError($"Kết nối control channel thất bại: {ex.Message}");
                SetState(TransactionState.Disconnected);
                return false;
            }

            // 2. Start image TCP server (giữ nguyên nếu đang lắng nghe đúng cổng)
            bool imageServerStarted = StartImageServer(_imagePort);

            lock (_controlLock)
            {
                _controlClient = controlClient;
                _controlStream = controlClient.GetStream();
                _controlRxBuffer.Clear();
                _controlCts?.Cancel();
                _controlCts?.Dispose();
                _controlCts = new CancellationTokenSource();
                _ = ReceiveControlLoopAsync(_controlStream, _controlCts.Token);
            }

            SetState(TransactionState.Idle);
            EmitLog($"[TCP] Đã kết nối {_currentIp}:{_controlPort} | Image server: {(imageServerStarted ? "OK" : "FAIL")}");
            FireConnectionStatusChanged(true);
            return true;
        }

        public bool StartImageServer(int imagePort = 1000)
        {
            lock (_imageLock)
            {
                if (_imageListener != null &&
                    _imagePort == imagePort &&
                    _imageServerCts != null &&
                    !_imageServerCts.IsCancellationRequested)
                {
                    return true;
                }

                StopImageServerLocked();
                _imagePort = imagePort;

                try
                {
                    _imageServerCts = new CancellationTokenSource();
                    _imageListener = new TcpListener(IPAddress.Any, _imagePort);
                    _imageListener.ExclusiveAddressUse = false;
                    _imageListener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    _imageListener.Start();
                    _ = AcceptImageClientsAsync(_imageListener, _imageServerCts.Token);
                    EmitLog($"[IMAGE TCP] Server lắng nghe tại 0.0.0.0:{_imagePort}");
                    return true;
                }
                catch (Exception ex)
                {
                    EmitError($"Khởi động image server thất bại: {ex.Message}");
                    StopImageServerLocked();
                    return false;
                }
            }
        }

        private void StopImageServerLocked()
        {
            bool hadClients = _imageClients.Count > 0;
            _imageServerCts?.Cancel();
            _imageServerCts?.Dispose();
            _imageServerCts = null;

            if (_imageListener != null)
            {
                try { _imageListener.Stop(); } catch { }
                _imageListener = null;
            }

            if (hadClients)
            {
                var clientsToClose = new List<TcpClient>(_imageClients);
                _imageClients.Clear();
                foreach (var c in clientsToClose)
                {
                    try { c.Close(); } catch { }
                }
                FireImageClientConnectionChanged(false);
            }
        }

        public void Disconnect()
        {
            DisconnectInternal();
            FireConnectionStatusChanged(false);
        }

        public async Task<bool> TriggerAsync()
        {
            lock (_controlLock)
            {
                if (_controlStream == null || _controlClient == null || !_controlClient.Connected)
                {
                    EmitError("Chưa kết nối control channel.");
                    return false;
                }

                if (_state == TransactionState.Waiting)
                {
                    EmitLog("[REJECT] Giao dịch trước vẫn đang chờ.");
                    return false;
                }

                if (_state == TransactionState.Timeout)
                {
                    SetState(TransactionState.Idle);
                }

                _transactionCounter++;
                _activeTransactionId = _transactionCounter;
                _lastCorners.Clear();
                _lastBarcode = string.Empty;
                _lastSymbology = string.Empty;
                _lastLatencyMs = 0;
                _triggerStartTicks = Stopwatch.GetTimestamp();
                ClearLatestImage();

                SetState(TransactionState.Waiting);
                _responseTimer?.Change(ResponseTimeoutMs, Timeout.Infinite);

                EmitLog($"");
                EmitLog($"========== TXN {_activeTransactionId} BEGIN ==========");
                EmitLog($"[TXN {_activeTransactionId}] State: WAITING");
                EmitLog($"[TXN {_activeTransactionId}] Send ASCII T (0x54)");
            }

            try
            {
                byte[] cmd = new byte[] { TriggerByte };
                await _controlStream!.WriteAsync(cmd, 0, cmd.Length);
                EmitLog($"[TXN {_activeTransactionId}] [TX HEX] 54");
                bool hasImageClient;
                lock (_imageLock) hasImageClient = _imageClients.Count > 0;
                if (!hasImageClient)
                {
                    EmitLog($"[IMAGE TCP] Cảnh báo: Chưa có kết nối từ camera vào cổng :{_imagePort} — sẽ chỉ nhận mã vạch, chưa có ảnh.");
                }
                FireTxFrameEmitted(cmd);
                return true;
            }
            catch (Exception ex)
            {
                _responseTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                _triggerStartTicks = 0;
                _lastLatencyMs = 0;
                EmitLog($"[TXN {_activeTransactionId}] [ERROR] Send failed: {ex.Message}");
                HandleControlError($"Gửi trigger thất bại: {ex.Message}");
                return false;
            }
        }

        public void Clear()
        {
            _lastCorners.Clear();
            _lastBarcode = string.Empty;
            _lastSymbology = string.Empty;
            ClearLatestImage();
            EmitLog("[CLEAR] Đã xóa barcode/ảnh hiện tại.");
        }

        // ===== IDisposable =====
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            DisconnectInternal();

            _responseTimer?.Dispose();
            lock (_controlLock)
            {
                _controlCts?.Cancel();
                _controlCts?.Dispose();
                _controlCts = null;
            }
            lock (_imageLock)
            {
                StopImageServerLocked();
            }

            if (_latestImage != null)
            {
                // WriteableBitmap không implement IDisposable, nhưng BitmapSource có thể
                _latestImage = null;
            }
        }

        // ===== Internal: Control Channel =====
        private async Task ReceiveControlLoopAsync(NetworkStream stream, CancellationToken token)
        {
            byte[] buffer = new byte[ControlReceiveBufferSize];

            try
            {
                while (!token.IsCancellationRequested && !_disposed)
                {
                    int count;
                    try
                    {
                        count = await stream.ReadAsync(buffer, 0, buffer.Length, token);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (ObjectDisposedException) { break; }
                    catch (Exception ex) when (!_disposed)
                    {
                        HandleControlError($"Lỗi đọc control: {ex.Message}");
                        break;
                    }

                    if (count == 0)
                    {
                        HandleControlError("Reader đóng kết nối TCP (count=0).");
                        break;
                    }

                    byte[] received = new byte[count];
                    Array.Copy(buffer, received, count);

                    _uiContext.Post(_ => ProcessControlBytes(received), null);
                }
            }
            catch (Exception ex) when (!_disposed)
            {
                HandleControlError($"ReceiveLoop exception: {ex.Message}");
            }
        }

        private void ProcessControlBytes(byte[] bytes)
        {
            if (_disposed) return;

            foreach (byte b in bytes)
                _controlRxBuffer.Add(b);

            while (true)
            {
                int endIndex = -1;
                for (int i = 1; i < _controlRxBuffer.Count; i++)
                {
                    if (_controlRxBuffer[i - 1] == CrByte && _controlRxBuffer[i] == LfByte)
                    {
                        endIndex = i;
                        break;
                    }
                }

                if (endIndex < 0) break;

                byte[] frame = _controlRxBuffer.GetRange(0, endIndex + 1).ToArray();
                _controlRxBuffer.RemoveRange(0, endIndex + 1);

                HandleControlFrame(frame);
            }
        }

        private void HandleControlFrame(byte[] frame)
        {
            if (_disposed) return;

            // Log raw hex
            EmitLog($"[RX HEX] {BitConverter.ToString(frame)}");

            // Validate frame: Tối thiểu 2 bytes CR LF
            if (frame.Length < 2 || frame[frame.Length - 2] != CrByte || frame[frame.Length - 1] != LfByte)
            {
                EmitLog("[FRAME ERROR] Frame không kết thúc bằng CR LF.");
                return;
            }

            int start = (frame.Length > 2 && frame[0] == StxByte) ? 1 : 0;
            int payloadLength = frame.Length - 2 - start; // Bỏ CR LF và STX nếu có
            if (payloadLength <= 0) return;

            string payload = Encoding.ASCII.GetString(frame, start, payloadLength).Trim();
            EmitLog($"[RX TEXT] {payload}");

            bool isWaiting = (_state == TransactionState.Waiting);
            if (isWaiting)
            {
                _responseTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                _lastLatencyMs = _triggerStartTicks > 0
                    ? Stopwatch.GetElapsedTime(_triggerStartTicks).TotalMilliseconds
                    : 0;
            }
            else
            {
                _lastLatencyMs = 0;
                EmitLog($"[PLC/EXTERNAL TRIGGER] Frame nhận tự động khi không có lệnh chờ từ GUI (state={_state}).");
            }
            _triggerStartTicks = 0;

            long completedId = _activeTransactionId;

            if (string.IsNullOrEmpty(payload))
            {
                if (isWaiting) SetState(TransactionState.CommunicationError);
                EmitLog($"[TXN {completedId}] PROTOCOL ERROR - payload rỗng.");
                FireErrorOccurred("Phản hồi rỗng từ reader.");
                return;
            }

            if (payload == "READ_NG" || payload.Equals("NO_READ", StringComparison.OrdinalIgnoreCase))
            {
                SetState(TransactionState.Idle);
                _lastBarcode = "READ_NG";
                _lastSymbology = "NONE";
                _lastCorners.Clear();
                EmitLog($"[TXN {completedId}] KẾT QUẢ - READ_NG");
                RawBarcodeCaptured?.Invoke(DateTimeOffset.UtcNow, _lastBarcode, _lastSymbology, frame);
                FireBarcodeReceived(_lastBarcode, _lastSymbology, _lastCorners.AsReadOnly());
                FireRawControlReceived(frame, _lastBarcode, _lastSymbology, _lastCorners.AsReadOnly());
                return;
            }

            // Parse barcode + symbology + corners
            ParseBarcodeAndCorners(payload);

            if (string.IsNullOrEmpty(_lastBarcode))
            {
                SetState(TransactionState.Idle);
                _lastCorners.Clear();
                EmitLog($"[TXN {completedId}] PARSE ERROR - không trích xuất được barcode.");
                FireErrorOccurred("Không parse được payload barcode.");
                return;
            }

            SetState(TransactionState.Idle);
            EmitLog($"[TXN {completedId}] THÀNH CÔNG - Barcode: {_lastBarcode} ({_lastSymbology})");
            if (_lastCorners.Count > 0)
            {
                EmitLog($"[TXN {completedId}] Corners: {string.Join(" ", _lastCorners)}");
            }

            DateTimeOffset rxUtc = DateTimeOffset.UtcNow;
            RawBarcodeCaptured?.Invoke(rxUtc, _lastBarcode, _lastSymbology, frame);

            FireBarcodeReceived(_lastBarcode, _lastSymbology, _lastCorners.AsReadOnly());
            FireRawControlReceived(frame, _lastBarcode, _lastSymbology, _lastCorners.AsReadOnly());
        }

        private void ParseBarcodeAndCorners(string payload)
        {
            _lastCorners.Clear();
            _lastBarcode = string.Empty;
            _lastSymbology = string.Empty;

            if (string.IsNullOrWhiteSpace(payload)) return;

            string trimmed = payload.Trim();
            var match = BarcodeRegex.Match(trimmed);
            if (match.Success)
            {
                _lastBarcode = match.Groups[1].Value;
                string symbologyCode = match.Groups[2].Value;
                _lastSymbology = GetSymbologyName(symbologyCode);

                string cornersText = match.Groups[3].Value;
                var pointMatches = PointRegex.Matches(cornersText);

                if (pointMatches.Count == 4)
                {
                    for (int i = 0; i < pointMatches.Count; i++)
                    {
                        if (int.TryParse(pointMatches[i].Groups[1].Value, out int x) &&
                            int.TryParse(pointMatches[i].Groups[2].Value, out int y))
                        {
                            _lastCorners.Add(new System.Windows.Point(x, y));
                        }
                    }
                }

                EmitLog($"[PARSE OK] Barcode: {_lastBarcode}");
                EmitLog($"[PARSE OK] Symbology: {symbologyCode} -> {_lastSymbology}");
                return;
            }

            // Fallback: Payload không chứa định dạng tọa độ [...]
            // Ví dụ: "8935001234567 ]E0" hoặc chỉ có "8935001234567"
            string[] tokens = trimmed.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 2)
            {
                _lastBarcode = tokens[0];
                _lastSymbology = GetSymbologyName(tokens[1]);
            }
            else if (tokens.Length == 1)
            {
                _lastBarcode = tokens[0];
                _lastSymbology = InferSymbology(_lastBarcode);
            }

            EmitLog($"[PARSE FALLBACK] Barcode: {_lastBarcode}, Symbology: {_lastSymbology}");
        }

        private static string InferSymbology(string code)
        {
            if (string.IsNullOrEmpty(code)) return "UNKNOWN";
            if (code.Length == 13 && long.TryParse(code, out _)) return "EAN13";
            if (code.Length == 8 && int.TryParse(code, out _)) return "EAN8";
            if (code.StartsWith("QR", StringComparison.OrdinalIgnoreCase)) return "QR CODE";
            return "CODE128";
        }

        private static string GetSymbologyName(string symbology)
        {
            return (symbology ?? string.Empty).Trim().ToUpperInvariant() switch
            {
                "]E0" => "EAN13",
                "]E4" => "EAN8",
                "]C0" or "]C1" or "]C2" => "CODE128",
                "]A0" => "CODE39",
                "]Q1" or "]Q2" or "]Q3" => "QR CODE",
                "]D2" => "DATAMATRIX",
                "" => "UNKNOWN",
                var s => s
            };
        }

        private void OnResponseTimeout(object? state)
        {
            if (_disposed) return;

            _uiContext.Post(_ =>
            {
                if (_state != TransactionState.Waiting) return;

                _triggerStartTicks = 0;
                _lastLatencyMs = 0;
                SetState(TransactionState.Idle);
                EmitLog($"[TXN {_activeTransactionId}] TIMEOUT sau {ResponseTimeoutMs} ms. Đặt lại trạng thái Idle.");
                FireBarcodeReceived("NO_READ", "NONE", Array.Empty<System.Windows.Point>());
            }, null);
        }

        private void HandleControlError(string reason)
        {
            if (_disposed) return;

            lock (_controlLock)
            {
                if (_state == TransactionState.Waiting)
                {
                    EmitLog($"[TXN {_activeTransactionId}] DISCONNECTED - {reason}");
                }
                DisconnectInternal();
            }
            FireConnectionStatusChanged(false);
        }

        // ===== Internal: Image Channel =====
        private async Task AcceptImageClientsAsync(TcpListener listener, CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested && !_disposed)
                {
                    TcpClient imageClient;
                    try
                    {
                        imageClient = await listener.AcceptTcpClientAsync();
                    }
                    catch (ObjectDisposedException) { break; }
                    catch (SocketException) when (token.IsCancellationRequested) { break; }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        EmitLog($"[IMAGE TCP ERROR] Accept: {ex.Message}");
                        break;
                    }

                    bool accepted = false;
                    bool becameConnected = false;
                    lock (_imageLock)
                    {
                        if (!token.IsCancellationRequested && !_disposed && ReferenceEquals(_imageListener, listener))
                        {
                            _imageClients.Add(imageClient);
                            accepted = true;
                            becameConnected = (_imageClients.Count == 1);
                        }
                    }

                    if (!accepted)
                    {
                        imageClient.Close();
                        break;
                    }

                    try
                    {
                        imageClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                    }
                    catch { }

                    string remote = imageClient.Client.RemoteEndPoint?.ToString() ?? "unknown";
                    EmitLog($"[IMAGE TCP] Client kết nối: {remote}");
                    if (becameConnected) FireImageClientConnectionChanged(true);
                    _ = ReceiveImageLoopAsync(imageClient, token);
                }
            }
            catch (Exception ex) when (!_disposed && !token.IsCancellationRequested)
            {
                EmitLog($"[IMAGE TCP ERROR] Accept loop: {ex.Message}");
            }
        }

        private async Task ReceiveImageLoopAsync(TcpClient imageClient, CancellationToken token)
        {
            var bufferList = new List<byte>();
            byte[] readBuffer = new byte[ImageReceiveBufferSize];

            try
            {
                using (imageClient)
                using (var imageStream = imageClient.GetStream())
                {
                    while (!token.IsCancellationRequested && !_disposed)
                    {
                        int count;
                        try
                        {
                            count = await imageStream.ReadAsync(readBuffer, 0, readBuffer.Length, token);
                        }
                        catch (OperationCanceledException) { break; }
                        catch (ObjectDisposedException) { break; }
                        catch (SocketException) { break; }
                        catch (Exception ex)
                        {
                            if (!_disposed) EmitLog($"[IMAGE TCP ERROR] Read: {ex.Message}");
                            break;
                        }

                        if (count == 0)
                        {
                            // Client đã đóng kết nối - kiểm tra buffer còn dữ liệu ảnh không
                            if (bufferList.Count > 0)
                            {
                                ProcessImageFrame(bufferList.ToArray());
                                bufferList.Clear();
                            }
                            break;
                        }

                        for (int i = 0; i < count; i++)
                            bufferList.Add(readBuffer[i]);

                        // 1. Kiểm tra nếu có custom terminator (IMG_END_220)
                        while (true)
                        {
                            int end = IndexOfBytes(bufferList, TerminatorBytes);
                            if (end < 0) break;

                            byte[] frame = bufferList.GetRange(0, end).ToArray();
                            bufferList.RemoveRange(0, end + TerminatorBytes.Length);

                            if (frame.Length > 0)
                            {
                                ProcessImageFrame(frame);
                            }
                        }

                        // 2. Nếu không có (hoặc chưa tới) custom terminator, chỉ cắt frame khi đã đủ JPEG hoàn chỉnh
                        // (duyệt marker qua SOS FF DA để không cắt nhầm vào FF D9 của EXIF thumbnail)
                        while (TryFindCompleteJpegFrame(bufferList, out int soi, out int eoi))
                        {
                            int jpegLen = eoi - soi + 1;
                            byte[] jpegFrame = bufferList.GetRange(soi, jpegLen).ToArray();
                            bufferList.RemoveRange(0, eoi + 1);
                            ProcessImageFrame(jpegFrame);
                        }

                        // Prevent unbounded buffer growth
                        if (bufferList.Count > MaxImageBufferBytes)
                        {
                            EmitLog($"[IMAGE ERROR] Buffer vượt {MaxImageBufferBytes / 1024 / 1024} MB chưa thấy terminator. Xóa buffer.");
                            bufferList.Clear();
                        }
                    }
                }
            }
            catch (Exception ex) when (!_disposed && !token.IsCancellationRequested)
            {
                EmitLog($"[IMAGE TCP ERROR] Receive loop: {ex.Message}");
            }
            finally
            {
                bool becameDisconnected = false;
                lock (_imageLock)
                {
                    if (_imageClients.Remove(imageClient) && _imageClients.Count == 0)
                    {
                        becameDisconnected = true;
                    }
                }

                if (becameDisconnected) FireImageClientConnectionChanged(false);
                if (!_disposed && !token.IsCancellationRequested)
                    EmitLog("[IMAGE TCP] Client ảnh ngắt kết nối.");
            }
        }

        private static int IndexOfBytes(List<byte> source, byte[] pattern)
        {
            if (source == null || pattern == null || pattern.Length == 0 || source.Count < pattern.Length)
                return -1;

            for (int i = 0; i <= source.Count - pattern.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < pattern.Length; j++)
                {
                    if (source[i + j] != pattern[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match) return i;
            }
            return -1;
        }

        /// <summary>
        /// Tìm frame JPEG hoàn chỉnh (SOI 0xFF 0xD8 đến EOI 0xFF 0xD9) trong buffer TCP bằng cách
        /// duyệt các marker độ dài biến đổi qua Start-Of-Scan (0xFF 0xDA), tránh cắt nhầm vào
        /// 0xFF 0xD9 bên trong EXIF thumbnail khi ảnh đến qua nhiều TCP chunk.
        /// </summary>
        public static bool TryFindCompleteJpegFrame(IReadOnlyList<byte> buffer, out int soi, out int eoi)
            => JpegFrameExtractor.TryFindCompleteJpegFrame(buffer, out soi, out eoi);

        private void ProcessImageFrame(byte[] frame)
        {
            if (frame == null || frame.Length == 0)
            {
                return;
            }

            // Find JPEG SOI (FF D8)
            int jpegStart = -1;
            for (int i = 0; i < frame.Length - 1; i++)
            {
                if (frame[i] == 0xFF && frame[i + 1] == 0xD8)
                {
                    jpegStart = i;
                    break;
                }
            }

            if (jpegStart < 0)
            {
                EmitLog($"[IMAGE ERROR] Không tìm thấy JPEG SOI (FF D8). Frame={frame.Length} bytes.");
                return;
            }

            // Find JPEG EOI (FF D9) from end
            int jpegEnd = -1;
            for (int i = frame.Length - 2; i >= jpegStart; i--)
            {
                if (frame[i] == 0xFF && frame[i + 1] == 0xD9)
                {
                    jpegEnd = i + 1;
                    break;
                }
            }

            if (jpegEnd < 0 || jpegEnd <= jpegStart)
            {
                EmitLog($"[IMAGE ERROR] Không tìm thấy JPEG EOI (FF D9). Frame={frame.Length} bytes.");
                return;
            }

            int jpegLength = jpegEnd - jpegStart + 1;
            byte[] jpegBytes = new byte[jpegLength];
            Array.Copy(frame, jpegStart, jpegBytes, 0, jpegLength);

            // Ghi nhận mốc thời gian nhận ảnh thô ngay trên luồng socket (trước PostToUi, decode BitmapImage & AutoSaveJpeg)
            DateTimeOffset imgRxUtc = DateTimeOffset.UtcNow;
            RawImageCaptured?.Invoke(imgRxUtc, jpegBytes);

            // Decode JPEG to WriteableBitmap on UI thread
            PostToUi(() =>
            {
                try
                {
                    using (var ms = new MemoryStream(jpegBytes))
                    {
                        var bitmap = new BitmapImage();
                        bitmap.BeginInit();
                        bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = ms;
                        bitmap.EndInit();
                        bitmap.Freeze(); // Freeze for cross-thread access

                        var wb = new WriteableBitmap(bitmap);
                        wb.Freeze();

                        // Update latest image
                        _latestImage = wb;

                        // Auto-save JPEG
                        AutoSaveJpeg(jpegBytes);

                        // Fire events synchronously on UI thread right after updating _latestImage
                        EmitLog($"[IMAGE OK] JPEG={jpegLength:N0} bytes; prefix={jpegStart} bytes; image={bitmap.PixelWidth}x{bitmap.PixelHeight}.");
                        ImageReceived?.Invoke(jpegBytes, _lastBarcode, _lastCorners.AsReadOnly());
                    }
                }
                catch (Exception ex)
                {
                    EmitLog($"[IMAGE ERROR] Không decode JPEG: {ex.Message}");
                }
            });
        }

        private void AutoSaveJpeg(byte[] jpegBytes)
        {
            try
            {
                if (string.IsNullOrEmpty(_lastBarcode))
                {
                    // Save with timestamp only
                    string fileName = $"IMG_{DateTime.Now:yyyyMMdd_HHmmss_fff}.jpg";
                    string path = Path.Combine(_saveFolder, fileName);
                    File.WriteAllBytes(path, jpegBytes);
                    EmitLog($"[SAVE] Đã lưu ảnh: {path}");
                }
                else
                {
                    // Sanitize barcode for filename (kèm fff mili-giây để không ghi đè khi quét nhiều lần trong 1 giây)
                    string safeBarcode = string.Concat(_lastBarcode.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
                    string fileName = $"{DateTime.Now:yyyyMMdd_HHmmss_fff}_{safeBarcode}.jpg";
                    string path = Path.Combine(_saveFolder, fileName);
                    File.WriteAllBytes(path, jpegBytes);
                    EmitLog($"[SAVE] Đã lưu ảnh: {path}");
                }
            }
            catch (Exception ex)
            {
                EmitLog($"[SAVE ERROR] {ex.Message}");
            }
        }

        private void ClearLatestImage()
        {
            _latestImage = null;
        }

        private void DisconnectInternal()
        {
            _responseTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            _triggerStartTicks = 0;

            // Chỉ ngắt kênh điều khiển; giữ nguyên image server (:1000) để camera không bị mất phiên ảnh khi reconnect kênh lệnh
            lock (_controlLock)
            {
                try { _controlStream?.Dispose(); } catch { }
                _controlStream = null;

                try { _controlClient?.Close(); } catch { }
                _controlClient = null;

                _controlCts?.Cancel();
                _controlCts?.Dispose();
                _controlCts = null;
                _controlRxBuffer.Clear();
            }

            SetState(TransactionState.Disconnected);
            EmitLog("[TCP] Đã ngắt kết nối hoàn toàn.");
        }

        // ===== Helpers =====
        private void SetState(TransactionState newState)
        {
            _state = newState;
        }

        private void PostToUi(Action action)
        {
            if (_disposed) return;

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            {
                if (dispatcher.CheckAccess())
                    action();
                else
                    dispatcher.BeginInvoke(action);
                return;
            }

            _uiContext.Post(_ => action(), null);
        }

        private void FireConnectionStatusChanged(bool connected)
        {
            PostToUi(() => ConnectionStatusChanged?.Invoke(connected));
        }

        private void FireImageClientConnectionChanged(bool connected)
        {
            PostToUi(() => ImageClientConnectionChanged?.Invoke(connected));
        }

        private void FireTxFrameEmitted(byte[] cmd)
        {
            PostToUi(() => TxFrameEmitted?.Invoke(cmd));
        }

        private void FireRawControlReceived(byte[] frame, string barcode, string symbology, IReadOnlyList<System.Windows.Point> corners)
        {
            PostToUi(() => RawControlReceived?.Invoke(frame, barcode, symbology, corners));
        }

        private void FireBarcodeReceived(string barcode, string symbology, IReadOnlyList<System.Windows.Point> corners)
        {
            PostToUi(() => BarcodeReceived?.Invoke(barcode, symbology, corners));
        }

        private void FireImageReceived(byte[] jpegBytes, string barcode, IReadOnlyList<System.Windows.Point> corners)
        {
            PostToUi(() => ImageReceived?.Invoke(jpegBytes, barcode, corners));
        }

        private void EmitLog(string message)
        {
            if (_disposed) return;
            PostToUi(() => LogEmitted?.Invoke($"[{DateTime.Now:HH:mm:ss.fff}] {message}"));
        }

        private void EmitError(string message)
        {
            if (_disposed) return;
            PostToUi(() => ErrorOccurred?.Invoke(message));
            PostToUi(() => LogEmitted?.Invoke($"[{DateTime.Now:HH:mm:ss.fff}] [ERROR] {message}"));
        }

        private void FireErrorOccurred(string message)
        {
            PostToUi(() => ErrorOccurred?.Invoke(message));
        }

        // ===== Transaction State Enum =====
        private enum TransactionState
        {
            Disconnected,
            Idle,
            Waiting,
            Success,
            Failure,
            Timeout,
            CommunicationError
        }
    }
}