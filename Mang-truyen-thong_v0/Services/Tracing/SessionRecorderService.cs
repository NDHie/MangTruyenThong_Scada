using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MangTruyenThong.Models.Tracing;

namespace MangTruyenThong.Services.Tracing
{
    /// <summary>
    /// Dịch vụ ghi phiên thu thập dữ liệu ra thư mục tệp chuẩn (Hướng E4, Mục 2.4 & 2.6):
    ///   Session_<Id>/
    ///     ├── manifest.json
    ///     ├── events.jsonl
    ///     └── images/
    /// Sử dụng hàng đợi giới hạn (BoundedChannel dung lượng 4096) theo mô hình Producer-Consumer
    /// kèm bộ đếm EventsReceived / EventsRecorded / EventsDropped.
    /// </summary>
    public sealed class SessionRecorderService
    {
        private readonly ISessionClock _clock;
        private Channel<UnifiedObservedEvent>? _channel;
        private Task? _consumerTask;
        private CancellationTokenSource? _cts;

        private string _currentSessionDir = string.Empty;
        private string _eventsFilePath = string.Empty;
        private string _imagesDirPath = string.Empty;
        private SessionConfigInfo _config = new();
        private DateTimeOffset _startTimeUtc;
        private int _imageFileCount;

        private long _eventsReceived;
        private long _eventsEnqueued;
        private long _eventsRecorded;
        private long _eventsDropped;
        private long _writeErrorCount;

        public int BoundedQueueCapacity { get; set; } = 4096;
        public bool IsRecording { get; private set; }
        public string CurrentSessionDirectory => _currentSessionDir;

        public long EventsReceived => Interlocked.Read(ref _eventsReceived);
        public long EventsEnqueued => Interlocked.Read(ref _eventsEnqueued);
        public long EventsRecorded => Interlocked.Read(ref _eventsRecorded);
        public long EventsDropped => Interlocked.Read(ref _eventsDropped);
        public long WriteErrorCount => Interlocked.Read(ref _writeErrorCount);
        public bool HasWriteError => WriteErrorCount > 0;
        public string LastWriteErrorMessage { get; private set; } = string.Empty;

        public SessionRecorderService(ISessionClock clock)
        {
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        }

        /// <summary>
        /// Bắt đầu một phiên ghi mới trong thư mục gốc baseDirectory.
        /// </summary>
        public string StartSession(string baseDirectory, SessionConfigInfo? config = null)
        {
            if (IsRecording) return _currentSessionDir;

            _config = config ?? new SessionConfigInfo();
            _startTimeUtc = _clock.UtcNow;
            Interlocked.Exchange(ref _eventsReceived, 0);
            Interlocked.Exchange(ref _eventsEnqueued, 0);
            Interlocked.Exchange(ref _eventsRecorded, 0);
            Interlocked.Exchange(ref _eventsDropped, 0);
            Interlocked.Exchange(ref _writeErrorCount, 0);
            LastWriteErrorMessage = string.Empty;
            _imageFileCount = 0;

            string safeSessionName = $"Session_{_clock.SessionId}_{_startTimeUtc:yyyyMMdd_HHmmss}";
            _currentSessionDir = Path.Combine(baseDirectory, safeSessionName);
            _imagesDirPath = Path.Combine(_currentSessionDir, "images");
            _eventsFilePath = Path.Combine(_currentSessionDir, "events.jsonl");

            Directory.CreateDirectory(_currentSessionDir);
            Directory.CreateDirectory(_imagesDirPath);

            var options = new BoundedChannelOptions(BoundedQueueCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            };
            _channel = Channel.CreateBounded<UnifiedObservedEvent>(options);
            _cts = new CancellationTokenSource();
            IsRecording = true;

            _consumerTask = Task.Run(() => ConsumeLoopAsync(_channel.Reader, _eventsFilePath, _cts.Token));
            return _currentSessionDir;
        }

        /// <summary>
        /// Lưu file ảnh JPEG vào thư mục con images/ của phiên thu và trả về đường dẫn tương đối.
        /// </summary>
        public string SaveTransactionImage(string fileKey, byte[]? jpegBytes)
        {
            if (!IsRecording || jpegBytes == null || jpegBytes.Length == 0 || string.IsNullOrWhiteSpace(_imagesDirPath))
                return string.Empty;

            try
            {
                string safeName = $"{fileKey.Trim()}.jpg";
                string fullPath = Path.Combine(_imagesDirPath, safeName);
                File.WriteAllBytes(fullPath, jpegBytes);
                Interlocked.Increment(ref _imageFileCount);
                return $"images/{safeName}";
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _writeErrorCount);
                LastWriteErrorMessage = $"SaveTransactionImage({fileKey}): {ex.Message}";
                return string.Empty;
            }
        }

        /// <summary>
        /// Đưa sự kiện vào hàng đợi ghi bất đồng bộ. Nếu hàng đợi đầy (4096 phần tử), tăng bộ đếm EventsDropped.
        /// </summary>
        public bool EnqueueEvent(UnifiedObservedEvent? ev)
        {
            if (!IsRecording || ev == null || _channel == null) return false;

            Interlocked.Increment(ref _eventsReceived);
            if (_channel.Writer.TryWrite(ev))
            {
                Interlocked.Increment(ref _eventsEnqueued);
                return true;
            }

            Interlocked.Increment(ref _eventsDropped);
            return false;
        }

        /// <summary>
        /// Dừng phiên thu, xả hết hàng đợi xuống events.jsonl và xuất tệp manifest.json.
        /// </summary>
        public async Task<SessionManifest> StopAndFlushAsync(int totalTransactions = 0, bool isIncomplete = false)
        {
            if (!IsRecording)
            {
                return new SessionManifest { SessionId = _clock.SessionId };
            }

            IsRecording = false;
            try
            {
                _channel?.Writer.TryComplete();
                if (_consumerTask != null)
                {
                    await _consumerTask.ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _writeErrorCount);
                LastWriteErrorMessage = $"StopAndFlushAsync consumer: {ex.Message}";
            }
            finally
            {
                _cts?.Dispose();
                _cts = null;
            }

            var manifest = new SessionManifest
            {
                SessionId = _clock.SessionId,
                StartTimeUtc = _startTimeUtc,
                EndTimeUtc = _clock.UtcNow,
                Configuration = _config,
                EventsReceived = EventsReceived,
                EventsRecorded = EventsRecorded,
                EventsDropped = EventsDropped,
                TotalTransactions = totalTransactions,
                ImageFileCount = _imageFileCount
            };

            if (!string.IsNullOrWhiteSpace(_currentSessionDir) && Directory.Exists(_currentSessionDir))
            {
                try
                {
                    string manifestPath = Path.Combine(_currentSessionDir, "manifest.json");
                    string json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
                    await File.WriteAllTextAsync(manifestPath, json, Encoding.UTF8).ConfigureAwait(false);
                    if (isIncomplete)
                    {
                        await File.WriteAllTextAsync(Path.Combine(_currentSessionDir, "INCOMPLETE.flag"),
                            $"Stopped/Closed while recording at {_clock.UtcNow:O}", Encoding.UTF8).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref _writeErrorCount);
                    LastWriteErrorMessage = $"WriteManifest: {ex.Message}";
                }
            }

            return manifest;
        }

        private async Task ConsumeLoopAsync(ChannelReader<UnifiedObservedEvent> reader, string eventsFilePath, CancellationToken ct)
        {
            var jsonOpts = new JsonSerializerOptions { WriteIndented = false };
            StreamWriter? writer = null;
            try
            {
                var fs = new FileStream(eventsFilePath, FileMode.Append, FileAccess.Write, FileShare.Read, 16384, useAsync: true);
                writer = new StreamWriter(fs, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _writeErrorCount);
                LastWriteErrorMessage = $"OpenEventsFile: {ex.Message}";
                // Drain queued items so StopAndFlushAsync never deadlocks, counting each as write error
                while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    while (reader.TryRead(out _))
                    {
                        Interlocked.Increment(ref _writeErrorCount);
                    }
                }
                return;
            }

            await using (writer.ConfigureAwait(false))
            {
                while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    while (reader.TryRead(out var ev))
                    {
                        try
                        {
                            string line = JsonSerializer.Serialize(ev, jsonOpts);
                            await writer.WriteLineAsync(line).ConfigureAwait(false);
                            Interlocked.Increment(ref _eventsRecorded);
                        }
                        catch (Exception ex)
                        {
                            Interlocked.Increment(ref _writeErrorCount);
                            LastWriteErrorMessage = $"WriteEvent: {ex.Message}";
                        }
                    }
                    try
                    {
                        await writer.FlushAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref _writeErrorCount);
                        LastWriteErrorMessage = $"FlushEvents: {ex.Message}";
                    }
                }
            }
        }
    }

    /// <summary>
    /// Kết quả nạp và phát lại một phiên thu ngoại tuyến.
    /// </summary>
    public sealed class SessionReplayResult
    {
        public bool Success { get; set; }
        public string SessionDirectory { get; set; } = string.Empty;
        public SessionManifest? Manifest { get; set; }
        public int EventsReplayed { get; set; }
        public int TransactionsReconstructed { get; set; }
        public int CorruptedLinesSkipped { get; set; }
        public int MissingImageFilesCount { get; set; }
        public bool HasMissingManifestWarning { get; set; }
        public bool IsIncompleteSessionWarning { get; set; }
        public string ErrorMessage { get; set; } = string.Empty;
    }

    /// <summary>
    /// Adapter nguồn phát lại từ tệp (cài đặt IEventSourceAdapter với IsReplaySource = true).
    /// </summary>
    public sealed class FileReplayEventSourceAdapter : IEventSourceAdapter
    {
        public string SourceName => "FILE_SESSION_REPLAY";
        public bool IsReplaySource => true;
        public bool IsRunning { get; private set; }
        public event EventHandler<UnifiedObservedEvent>? EventObserved;

        public void EmitReplayEvent(UnifiedObservedEvent ev)
        {
            IsRunning = true;
            EventObserved?.Invoke(this, ev);
        }

        public void MarkCompleted() => IsRunning = false;
    }

    /// <summary>
    /// Dịch vụ phát lại ngoại tuyến (Offline Replay) từ thư mục phiên thu (manifest.json + events.jsonl + images/).
    /// Tái dựng toàn bộ giao dịch ScanTransaction, các mốc độ trễ A..F/I, bản tin bối cảnh và cảnh báo chẩn đoán
    /// mà tuyệt đối KHÔNG phát lệnh ghi thật xuống PLC, Camera hay cổng COM.
    /// </summary>
    public sealed class SessionReplayService
    {
        public async Task<SessionReplayResult> LoadAndReplayAsync(
            string sessionDirectory,
            TransactionTraceService targetTraceService,
            CancellationToken ct = default)
        {
            var result = new SessionReplayResult
            {
                SessionDirectory = sessionDirectory
            };

            if (targetTraceService == null) throw new ArgumentNullException(nameof(targetTraceService));
            if (string.IsNullOrWhiteSpace(sessionDirectory) || !Directory.Exists(sessionDirectory))
            {
                result.ErrorMessage = "Thư mục phiên thu không tồn tại.";
                return result;
            }

            string manifestPath = Path.Combine(sessionDirectory, "manifest.json");
            string eventsPath = Path.Combine(sessionDirectory, "events.jsonl");

            if (!File.Exists(eventsPath))
            {
                result.ErrorMessage = "Không tìm thấy tệp events.jsonl trong thư mục phiên thu.";
                return result;
            }

            if (File.Exists(Path.Combine(sessionDirectory, "INCOMPLETE.flag")))
            {
                result.IsIncompleteSessionWarning = true;
            }

            if (File.Exists(manifestPath))
            {
                try
                {
                    string manifestJson = await File.ReadAllTextAsync(manifestPath, Encoding.UTF8, ct).ConfigureAwait(false);
                    result.Manifest = JsonSerializer.Deserialize<SessionManifest>(manifestJson);
                }
                catch
                {
                    result.HasMissingManifestWarning = true;
                }
            }
            else
            {
                result.HasMissingManifestWarning = true;
            }

            targetTraceService.ClearSession();
            targetTraceService.IsReplayMode = true;

            var coord = targetTraceService.Coordinator;

            string[] lines = await File.ReadAllLinesAsync(eventsPath, Encoding.UTF8, ct).ConfigureAwait(false);

            try
            {
                foreach (string rawLine in lines)
                {
                    if (ct.IsCancellationRequested) break;
                    string trimmed = rawLine?.Trim() ?? string.Empty;
                    if (string.IsNullOrEmpty(trimmed)) continue;

                    UnifiedObservedEvent? ev;
                    try
                    {
                        ev = JsonSerializer.Deserialize<UnifiedObservedEvent>(trimmed);
                        if (ev == null)
                        {
                            result.CorruptedLinesSkipped++;
                            continue;
                        }
                    }
                    catch
                    {
                        result.CorruptedLinesSkipped++;
                        continue;
                    }

                    bool imageMissingOnDisk = false;
                    // Kiểm tra sự tồn tại của file ảnh nếu sự kiện có tham chiếu ImageRelativePath
                    if (!string.IsNullOrWhiteSpace(ev.ImageRelativePath))
                    {
                        string fullImgPath = Path.Combine(sessionDirectory, ev.ImageRelativePath.Replace('/', Path.DirectorySeparatorChar));
                        if (!File.Exists(fullImgPath))
                        {
                            imageMissingOnDisk = true;
                            result.MissingImageFilesCount++;
                            ev.Summary += " [CẢNH BÁO REPLAY: Thiếu tệp ảnh gốc trên đĩa]";
                        }
                    }

                    // Đồng bộ đồng hồ phiên thu theo đúng mốc ScadaTimestampUtc & MonotonicUs đã ghi (hoạt động cho cả SessionClock và FakeSessionClock)
                    targetTraceService.Clock.SetReplayTime(ev.ScadaTimestampUtc, ev.MonotonicUs);

                    // Tái dựng máy trạng thái giao dịch hoặc ghi nhận bản tin bối cảnh
                    ReplaySingleEvent(ev, sessionDirectory, imageMissingOnDisk, targetTraceService, coord);
                    result.EventsReplayed++;
                }
            }
            finally
            {
                targetTraceService.Clock.ClearReplayTime();
            }

            result.TransactionsReconstructed = coord.Transactions.Count;
            result.Success = true;
            return result;
        }

        private static void ReplaySingleEvent(
            UnifiedObservedEvent ev,
            string sessionDirectory,
            bool imageMissingOnDisk,
            TransactionTraceService traceService,
            CameraTransactionCoordinator coord)
        {
            switch (ev.EventType)
            {
                case "D751_RISING":
                    coord.TryBeginTransaction(TransactionOrigin.PlcAutoD751, 500, out _);
                    break;

                case "MANUAL_TXN_START":
                {
                    var origin = ev.Summary.Contains("Benchmark", StringComparison.OrdinalIgnoreCase)
                        ? TransactionOrigin.Benchmark
                        : TransactionOrigin.ManualScada;
                    coord.TryBeginTransaction(origin, 500, out _);
                    break;
                }

                case "CAM_TRIGGER_TX":
                    coord.MarkTriggerSent(ev.TransactionId ?? string.Empty);
                    break;

                case "CAM_RESULT_RX":
                {
                    string code = ExtractQuotedCode(ev.Summary);
                    int bType = ev.Summary.Contains("(Type 2)", StringComparison.Ordinal) || ev.Summary.Contains("EAN-13", StringComparison.Ordinal) ? 2 :
                                ev.Summary.Contains("(Type 3)", StringComparison.Ordinal) || ev.Summary.Contains("Code 128", StringComparison.Ordinal) ? 3 :
                                ev.Summary.Contains("(Type 4)", StringComparison.Ordinal) || ev.Summary.Contains("QR Code", StringComparison.Ordinal) ? 4 : 1;
                    coord.OnBarcodePacketObserved(code, bType, bType > 1, ev.RawBytesHex);
                    break;
                }

                case "CAM_BARCODE_TIMEOUT":
                    coord.ForceTimeoutActiveTransaction();
                    break;

                case "LATE_OR_UNSOLICITED_BARCODE":
                {
                    string code = ExtractQuotedCode(ev.Summary);
                    coord.OnBarcodePacketObserved(code, 1, false, ev.RawBytesHex);
                    break;
                }

                case "TRIGGER_REJECTED_BUSY":
                    coord.RecordRejectedBusyFromReplay(ev);
                    break;

                case "CAM_IMAGE_RX":
                case "CAM_IMAGE_AMBIGUOUS":
                case "CAM_IMAGE_UNASSIGNED":
                {
                    byte[]? imgBytes = null;
                    if (!imageMissingOnDisk && !string.IsNullOrWhiteSpace(ev.ImageRelativePath))
                    {
                        string fullImgPath = Path.Combine(sessionDirectory, ev.ImageRelativePath.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(fullImgPath))
                        {
                            try { imgBytes = File.ReadAllBytes(fullImgPath); } catch { }
                        }
                    }

                    if (ev.EventType == "CAM_IMAGE_UNASSIGNED" || imageMissingOnDisk)
                    {
                        ev.CaptureTimestampKind = "ReplayRecorded";
                        traceService.RecordObservedEvent(ev);
                    }
                    else
                    {
                        coord.OnImageFrameObserved(imgBytes, ev.ImageRelativePath);
                    }
                    break;
                }

                case "PLC_RESULT_WRITE_START":
                    coord.MarkPlcWriteStarted(ev.TransactionId ?? string.Empty);
                    break;

                case "PLC_RESULT_WRITE_ACK":
                    coord.MarkPlcWriteAcked(ev.TransactionId ?? string.Empty);
                    break;

                case "D751_FALLING":
                    coord.OnPlcD751Observed(false);
                    break;

                case "PLC_D751_CLEAR_TIMEOUT":
                    coord.CheckTimeouts();
                    break;

                default:
                    // Bản tin bối cảnh (RS-485, RS-422, Ethernet) hoặc cảnh báo
                    ev.CaptureTimestampKind = "ReplayRecorded";
                    byte[]? rawBytes = TryParseHexString(ev.RawBytesHex);
                    if (ev.Source == "SNIFFER_RS485" && rawBytes != null && rawBytes.Length >= 5)
                    {
                        traceService.RecordContextPacket(
                            ev.Source,
                            ev.EventType,
                            ev.MonotonicUs,
                            ev.RawBytesHex,
                            ev.Summary,
                            rawBytes: rawBytes,
                            isModbusRequest: rawBytes.Length == 8,
                            rmtDurations: ev.RmtDurations,
                            rmtLevels: ev.RmtLevels,
                            captureTimestampUtc: ev.CaptureTimestampUtc,
                            captureTimestampKind: "ReplayRecorded");
                    }
                    else
                    {
                        traceService.RecordObservedEvent(ev);
                    }
                    break;
            }
        }

        private static string ExtractQuotedCode(string summary)
        {
            if (string.IsNullOrWhiteSpace(summary)) return string.Empty;
            int firstQuote = summary.IndexOf('\'');
            if (firstQuote >= 0)
            {
                int secondQuote = summary.IndexOf('\'', firstQuote + 1);
                if (secondQuote > firstQuote)
                {
                    return summary.Substring(firstQuote + 1, secondQuote - firstQuote - 1);
                }
            }
            return summary;
        }

        public static byte[]? TryParseHexString(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex) || hex.Contains("...")) return null;
            string[] parts = hex.Split(new[] { ' ', '-', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var list = new List<byte>(parts.Length);
            foreach (string p in parts)
            {
                if (p.Length == 2 && byte.TryParse(p, System.Globalization.NumberStyles.HexNumber, null, out byte b))
                {
                    list.Add(b);
                }
                else
                {
                    return null;
                }
            }
            return list.Count > 0 ? list.ToArray() : null;
        }
    }
}
