using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MangTruyenThong.Models;
using MangTruyenThong.Services;
using Microsoft.Win32;

namespace MangTruyenThong.ViewModels
{
    public sealed class GwDecodedRegisterRow
    {
        public string AddressDisplay { get; init; } = string.Empty;
        public string RegisterName { get; init; } = string.Empty;
        public string RawDisplay { get; init; } = string.Empty;
        public string EngineeringDisplay { get; init; } = string.Empty;
    }

    public sealed class GwLatencyBreakdownRow
    {
        public string Pipeline { get; init; } = string.Empty;
        public string Stage { get; init; } = string.Empty;
        public ulong Count { get; init; }
        public double AvgUs { get; init; }
        public double AvgMs => AvgUs / 1000.0;
        public ulong MinUs { get; init; }
        public ulong MaxUs { get; init; }
        public string AvgDisplay => Count > 0 ? $"{AvgMs:F3} ms ({AvgUs:F1} µs)" : "N/A";
    }

    /// <summary>
    /// ViewModel quản lý Sub-tab "Chẩn đoán & Hiệu năng Gateway":
    /// - Kết nối phiên USB GWCP liên tục (57600 8N1)
    /// - Đọc & phân tích 7 nhóm báo cáo hiệu năng (0x37), W5500 HW/Recovery (0x40-0x4B), Trace (0x33/0x4A), Policy (0x4C)
    /// - Kiểm chứng & đo RTT Modbus TCP (:502) đối chiếu trực tiếp với số liệu nội bộ Gateway + xuất CSV cho Chương 5.
    /// </summary>
    public partial class GatewayDiagnosticsViewModel : ObservableObject, IDisposable
    {
        private readonly GatewayConfigViewModel _parent;
        private readonly GatewayConfigTransportService _transport;
        private readonly GatewayDiagnosticsService _diagService;
        private readonly ModbusTcpProbeService _tcpProbe = new();
        private readonly DispatcherTimer _autoPollTimer;

        private bool _isRefreshing;
        private bool _disposed;
        private GwDiagnosticSnapshotBundle? _lastBundle;
        private ModbusTcpBenchmarkSummary? _lastBenchmark;

        public ObservableCollection<GwPollingItemReport> PollingItems { get; } = new();
        public ObservableCollection<GwLatencyBreakdownRow> LatencyBreakdownRows { get; } = new();
        public ObservableCollection<GwW5500SocketSnapshot> W5500Sockets { get; } = new();
        public ObservableCollection<GwTraceEntry> TraceEntries { get; } = new();
        public ObservableCollection<GwRtuCacheDiagEvent> CacheEvents { get; } = new();
        public ObservableCollection<ModbusTcpProbeSample> ProbeSamples { get; } = new();
        public ObservableCollection<GwDecodedRegisterRow> DecodedProbeRegisters { get; } = new();

        public byte[] AvailableProbeFcs { get; } = new byte[] { 0x03, 0x04, 0x06, 0x10 };

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(SessionButtonText))]
        [NotifyCanExecuteChangedFor(nameof(RefreshDiagnosticsCommand))]
        [NotifyCanExecuteChangedFor(nameof(ToggleMonitorCommand))]
        [NotifyCanExecuteChangedFor(nameof(ResetMonitorCountersCommand))]
        private bool _isSessionConnected;

        public string SessionButtonText => IsSessionConnected ? "Ngắt ESP32" : "Kết nối ESP32";

        [ObservableProperty]
        private bool _autoPollEnabled = true;

        [ObservableProperty]
        private int _selectedInnerTabIndex;

        public bool IsPollingTabSelected => SelectedInnerTabIndex == 0;
        public bool IsLatencyTabSelected => SelectedInnerTabIndex == 1;
        public bool IsTraceTabSelected => SelectedInnerTabIndex == 2;

        partial void OnSelectedInnerTabIndexChanged(int value)
        {
            OnPropertyChanged(nameof(IsPollingTabSelected));
            OnPropertyChanged(nameof(IsLatencyTabSelected));
            OnPropertyChanged(nameof(IsTraceTabSelected));
        }

        [RelayCommand] private void SelectInnerTab(string indexText)
        {
            if (int.TryParse(indexText, out int idx)) SelectedInnerTabIndex = idx;
        }

        // ---- KPI Tổng quan ----
        [ObservableProperty] private string _sessionStatusText = "Chưa kết nối ESP32 — chọn cổng COM bên tab Cấu hình hoặc nhấn Kết nối ESP32.";
        [ObservableProperty] private string _firmwareModeText = "Chế độ: --";
        [ObservableProperty] private string _bootStateKpi = "--";
        [ObservableProperty] private string _ethHealthDetailText = "PHY: -- | IP thực: -- | Socket: --";
        [ObservableProperty] private string _ethHealthTooltip = "Chi tiết W5500 Ethernet, phục hồi kết nối và 8 Socket sẽ hiển thị sau khi kết nối ESP32.";
        [ObservableProperty] private string _adaptiveBusKpi = "--";
        [ObservableProperty] private string _adaptiveDetailText = "Cap: -- | Batch Tx/Items: --";
        [ObservableProperty] private string _arbiterKpi = "--";
        [ObservableProperty] private string _arbiterDetailText = "Read/Write: -- | ForcedAge/Quota: --";
        [ObservableProperty] private string _cacheAndWtKpi = "--";
        [ObservableProperty] private string _cacheAndWtDetailText = "Stale: -- | Write-Through Avg: --";
        [ObservableProperty] private string _serialHealthDetailText = "UART0: RxOk=0, BadCRC=0, MaxPollGap=0 µs";
        [ObservableProperty] private string _batchHistogramText = "Phân bố kích thước Batch (1..32): chưa có dữ liệu.";

        // ---- Công tắc Monitor tổng hợp (0x30 SET_MONITOR) ----
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(MonitorToggleButtonText))]
        private bool _isMonitorEnabled = true;

        public string MonitorToggleButtonText => IsMonitorEnabled ? "Đang đo hiệu năng" : "Bật đo hiệu năng";

        // ---- Modbus TCP Probe (:502) — mặc định Biến tần Slave 2 (0x2100..0x2104, 5 thanh ghi) ----
        [ObservableProperty] private string _probeIp = "192.168.3.80";
        [ObservableProperty] private int _probePort = 502;
        [ObservableProperty] private byte _probeUnitId = 2;
        [ObservableProperty] private byte _probeFunctionCode = 0x03;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ProbeAddressHexDisplay))]
        private ushort _probeStartAddress = 8448;

        [ObservableProperty] private ushort _probeQuantityOrValue = 5;
        [ObservableProperty] private int _probeIterations = 20;
        [ObservableProperty] private bool _isProbeBusy;
        [ObservableProperty] private string _probeComparisonText = "Mặc định: Biến tần (Unit 2) · 0x2100..0x2104 (8448..8452, 5 thanh ghi).";

        private bool _hasManualTcpProbeResult;

        public string ProbeAddressHexDisplay => $"0x{ProbeStartAddress:X4}";

        partial void OnProbeUnitIdChanged(byte value)
        {
            _hasManualTcpProbeResult = false;
            PopulateDecodedRegisters(value, ProbeStartAddress, null);
        }

        partial void OnProbeFunctionCodeChanged(byte value)
        {
            _hasManualTcpProbeResult = false;
        }

        partial void OnProbeStartAddressChanged(ushort value)
        {
            _hasManualTcpProbeResult = false;
            PopulateDecodedRegisters(ProbeUnitId, value, null);
        }

        partial void OnProbeQuantityOrValueChanged(ushort value)
        {
            _hasManualTcpProbeResult = false;
            PopulateDecodedRegisters(ProbeUnitId, ProbeStartAddress, null);
        }

        public GatewayDiagnosticsViewModel(GatewayConfigViewModel parent, GatewayConfigTransportService transport)
        {
            _parent = parent ?? throw new ArgumentNullException(nameof(parent));
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _diagService = new GatewayDiagnosticsService(_transport);
            PopulateDecodedRegisters(ProbeUnitId, ProbeStartAddress, null);

            _transport.SessionStateChanged += (open, port) =>
            {
                Application.Current?.Dispatcher.InvokeAsync(() =>
                {
                    IsSessionConnected = open;
                    if (!open)
                    {
                        _autoPollTimer?.Stop();
                        SessionStatusText = "Đã ngắt kết nối ESP32.";
                    }
                    else
                    {
                        SessionStatusText = $"Đang kết nối ESP32 tại {port} ({_transport.ActiveBaudRate} 8N1).";
                        if (AutoPollEnabled) _autoPollTimer?.Start();
                    }
                });
            };

            _autoPollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _autoPollTimer.Tick += async (_, _) =>
            {
                if (IsSessionConnected && AutoPollEnabled && !_isRefreshing)
                {
                    await RefreshDiagnosticsInternalAsync(includeTraceAndCache: IsTraceTabSelected);
                }
            };
        }

        partial void OnAutoPollEnabledChanged(bool value)
        {
            if (value && IsSessionConnected) _autoPollTimer.Start();
            else _autoPollTimer.Stop();
        }

        public (bool Online, uint? MaxCacheAgeMs, ulong StaleCount) GetLiveCacheTelemetry()
        {
            var reports = _lastBundle?.Reports;
            if (!IsSessionConnected || reports == null)
                return (false, null, 0);

            return (true, reports.MaxObservedCacheAgeMs, reports.StaleCacheCount);
        }

        [RelayCommand]
        private async Task ToggleSessionAsync()
        {
            _hasManualTcpProbeResult = false;
            if (IsSessionConnected)
            {
                _autoPollTimer.Stop();
                _transport.CloseSession();
                return;
            }

            string? port = _parent.SelectedPort;
            if (string.IsNullOrWhiteSpace(port))
            {
                SessionStatusText = "Vui lòng chọn cổng COM ESP32 ở tab Cấu hình trước khi kết nối.";
                return;
            }

            try
            {
                ProbeIp = _parent.EthIp;
                ProbePort = _parent.TcpListenPort;
                await _transport.OpenSessionAsync(port, _parent.GwcpBaud);
                await RefreshDiagnosticsInternalAsync(includeTraceAndCache: true);
            }
            catch (Exception ex)
            {
                SessionStatusText = $"Không kết nối được {port}: {ex.Message}";
            }
        }

        private bool CanUseConnectedSession() => IsSessionConnected;

        [RelayCommand(CanExecute = nameof(CanUseConnectedSession))]
        private Task RefreshDiagnosticsAsync() => RefreshDiagnosticsInternalAsync(includeTraceAndCache: true);

        private async Task RefreshDiagnosticsInternalAsync(bool includeTraceAndCache)
        {
            if (_isRefreshing || !IsSessionConnected) return;
            _isRefreshing = true;
            try
            {
                var bundle = await _diagService.CaptureSnapshotAsync(includeTraceAndCache);
                _lastBundle = bundle;
                ApplyBundleToUi(bundle);
                SessionStatusText = $"Cập nhật chẩn đoán lúc {DateTime.Now:HH:mm:ss} ({_transport.ActivePortName} @ {_transport.ActiveBaudRate} bps).";

                if (!_hasManualTcpProbeResult && !IsProbeBusy)
                {
                    await RefreshVirtualMemoryPreviewAsync();
                }
            }
            catch (Exception ex)
            {
                SessionStatusText = $"Lỗi đọc chẩn đoán: {ex.Message}";
            }
            finally
            {
                _isRefreshing = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanUseConnectedSession))]
        private async Task ToggleMonitorAsync()
        {
            bool targetEnable = !IsMonitorEnabled;
            try
            {
                await _diagService.SetMonitorGroupsAsync(
                    GwMonitorGroupMask.All,
                    targetEnable,
                    traceMask: targetEnable ? (byte)0x3F : (byte)0);
                IsMonitorEnabled = targetEnable;
                await RefreshDiagnosticsInternalAsync(includeTraceAndCache: true);
            }
            catch (Exception ex)
            {
                SessionStatusText = $"Lỗi bật/tắt đo hiệu năng: {ex.Message}";
            }
        }

        [RelayCommand(CanExecute = nameof(CanUseConnectedSession))]
        private async Task ResetMonitorCountersAsync()
        {
            var confirm = MessageBox.Show(
                "Xác nhận xóa bộ đếm thống kê Monitor/Trace đang lưu trên ESP32 Gateway? (Chỉ reset số liệu đo, không ảnh hưởng cấu hình NVS.)",
                "Xác nhận Reset Monitor",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                await _diagService.ResetMonitorGroupsAsync(GwMonitorGroupMask.All);
                await RefreshDiagnosticsInternalAsync(includeTraceAndCache: true);
            }
            catch (Exception ex)
            {
                SessionStatusText = $"Lỗi xóa bộ đếm: {ex.Message}";
            }
        }

        [RelayCommand]
        private async Task RunSingleProbeAsync()
        {
            if (IsProbeBusy) return;
            IsProbeBusy = true;
            _hasManualTcpProbeResult = true;
            try
            {
                var sample = await _tcpProbe.ExecuteOnceAsync(
                    ProbeIp, ProbePort, ProbeUnitId, ProbeFunctionCode, ProbeStartAddress, ProbeQuantityOrValue);
                ProbeSamples.Insert(0, sample);
                while (ProbeSamples.Count > 5000) ProbeSamples.RemoveAt(ProbeSamples.Count - 1);
                if (sample.Success && (sample.FunctionCode == 0x03 || sample.FunctionCode == 0x04))
                {
                    PopulateDecodedRegisters(ProbeUnitId, sample.StartAddress, sample.Registers);
                }
                ProbeComparisonText = $"Probe đơn FC{sample.FunctionCode:00}: RTT={sample.RttMs:F2} ms | {sample.Summary}";
            }
            finally
            {
                IsProbeBusy = false;
            }
        }

        private async Task RefreshVirtualMemoryPreviewAsync()
        {
            if (ProbeFunctionCode != 0x01 && ProbeFunctionCode != 0x02 &&
                ProbeFunctionCode != 0x03 && ProbeFunctionCode != 0x04)
            {
                return;
            }

            try
            {
                var doc = _parent.BuildDocumentFromUi();
                var slots = GatewayDiagnosticsCodec.ResolveVirtualMemorySlots(
                    doc, ProbeUnitId, ProbeFunctionCode, ProbeStartAddress, ProbeQuantityOrValue);
                var samples = await _diagService.ReadVirtualMemoryAsync(slots);

                ushort[] regs = samples.Select(s => (ushort)(s.RawValue & 0xFFFF)).ToArray();
                PopulateDecodedRegisters(ProbeUnitId, ProbeStartAddress, regs);

                string logRange = slots.Count == 1
                    ? $"{slots[0].LogicalAddress}"
                    : $"{slots[0].LogicalAddress}..{slots[^1].LogicalAddress}";
                ProbeComparisonText =
                    $"RAM ảo ESP32 (USB {_transport.ActivePortName}) · Mem={slots[0].MemoryId}, Area={slots[0].AreaId}, " +
                    $"Log={logRange}: [{string.Join(", ", regs)}]";
            }
            catch (Exception ex)
            {
                ProbeComparisonText = $"Chưa đọc được RAM ảo qua USB: {ex.Message}";
            }
        }

        [RelayCommand]
        private async Task RunBenchmarkAsync()
        {
            if (IsProbeBusy) return;
            IsProbeBusy = true;
            _hasManualTcpProbeResult = true;
            try
            {
                ProbeComparisonText = $"Đang chạy benchmark {ProbeIterations} vòng Modbus TCP ({ProbeIp}:{ProbePort})...";
                var summary = await _tcpProbe.RunBenchmarkAsync(
                    ProbeIp, ProbePort, ProbeUnitId, ProbeFunctionCode, ProbeStartAddress, ProbeQuantityOrValue, ProbeIterations);
                _lastBenchmark = summary;

                ProbeSamples.Clear();
                foreach (var s in summary.Samples.AsEnumerable().Reverse())
                {
                    ProbeSamples.Add(s);
                }

                var lastOk = summary.Samples.LastOrDefault(s => s.Success && (s.FunctionCode == 0x03 || s.FunctionCode == 0x04));
                if (lastOk != null)
                {
                    PopulateDecodedRegisters(ProbeUnitId, lastOk.StartAddress, lastOk.Registers);
                }

                if (IsSessionConnected)
                {
                    await RefreshDiagnosticsInternalAsync(includeTraceAndCache: true);
                }

                UpdateComparisonText(summary);
            }
            catch (Exception ex)
            {
                ProbeComparisonText = $"Lỗi benchmark Modbus TCP: {ex.Message}";
            }
            finally
            {
                IsProbeBusy = false;
            }
        }

        private void UpdateComparisonText(ModbusTcpBenchmarkSummary b)
        {
            var r = _lastBundle?.Reports;
            string gwPart = r != null
                ? $" | Gateway RTU Read Avg={r.RtuReadTotalUs.Avg / 1000.0:F2} ms, Write-Through Avg={r.WtTotalUs.Avg / 1000.0:F2} ms, BusLoad={r.AdaptiveLoadPct}%, Cap={r.AdaptiveCap}"
                : " | (Chưa kết nối ESP32 để ghép độ trễ nội bộ)";
            ProbeComparisonText =
                $"TCP Benchmark: {b.SuccessCount}/{b.TotalRequests} OK (Ex={b.ExceptionCount}, Err={b.TransportErrorCount}) | " +
                $"SCADA RTT Avg={b.AvgMs:F2} ms (Min={b.MinMs:F2}, P95={b.P95Ms:F2}, Max={b.MaxMs:F2}){gwPart}";
        }

        [RelayCommand]
        private void ExportComparisonCsv()
        {
            var dlg = new SaveFileDialog
            {
                Filter = "CSV File (*.csv)|*.csv",
                FileName = $"gateway_benchmark_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };
            if (dlg.ShowDialog() != true) return;

            var sb = new StringBuilder();
            sb.AppendLine("# GATEWAY DIAGNOSTIC & PROTOCOL COMPARISON EXPORT");
            sb.AppendLine($"ExportedAt,{DateTimeOffset.Now:O}");
            if (_lastBundle?.BootInfo != null)
            {
                sb.AppendLine($"BootId,{_lastBundle.BootInfo.BootId},UptimeMs,{_lastBundle.BootInfo.UptimeMs},BootState,{_lastBundle.BootInfo.BootState},EthReady,{_lastBundle.BootInfo.EthReady}");
            }

            var r = _lastBundle?.Reports;
            if (r != null)
            {
                sb.AppendLine();
                sb.AppendLine("[Gateway_Internal_Summary]");
                sb.AppendLine("PollingMode,AdaptiveCap,AdaptiveLoadPct,BatchTx,BatchItems,BatchFail,ArbiterRead,ArbiterWrite,ForcedAge,ForcedQuota,StaleCache,MemReadErr");
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11}",
                    r.AdaptivePollingMode, r.AdaptiveCap, r.AdaptiveLoadPct,
                    r.BatchTransactions, r.BatchItems, r.BatchFailures,
                    r.ReadDispatch, r.WriteDispatch, r.ForcedAge, r.ForcedQuota,
                    r.StaleCacheCount, r.MemoryReadErrorCount));

                sb.AppendLine();
                sb.AppendLine("[Latency_Breakdown_Us]");
                sb.AppendLine("Pipeline,Stage,Count,AvgUs,AvgMs,MinUs,MaxUs");
                foreach (var row in LatencyBreakdownRows)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3:F2},{4:F3},{5},{6}",
                        row.Pipeline, row.Stage, row.Count, row.AvgUs, row.AvgMs, row.MinUs, row.MaxUs));
                }

                sb.AppendLine();
                sb.AppendLine("[Polling_Items]");
                sb.AppendLine("ItemId,PeriodMs,Success,Failed,Overruns,CacheAgeMs,CacheAgeMaxMs,RtuAvgMs");
                foreach (var item in PollingItems)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3},{4},{5},{6},{7:F3}",
                        item.ItemId, item.PeriodMs, item.Success, item.Failed, item.Overruns,
                        item.CacheAgeMs?.ToString() ?? "N/A", item.CacheAgeMaxMs, item.RtuTransactionUs.Avg / 1000.0));
                }
            }

            if (_lastBenchmark != null)
            {
                sb.AppendLine();
                sb.AppendLine("[SCADA_ModbusTcp_Benchmark]");
                sb.AppendLine("Iteration,Success,FC,StartAddr,QtyOrVal,TID,ExceptionCode,RttMs,Summary");
                foreach (var s in _lastBenchmark.Samples)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3},{4},{5},{6},{7:F3},\"{8}\"",
                        s.Iteration, s.Success, s.FunctionCode, s.StartAddress, s.Quantity, s.TransactionId, s.ExceptionCode, s.RttMs, s.Summary.Replace('"', '\'')));
                }
            }

            File.WriteAllText(dlg.FileName, sb.ToString(), Encoding.UTF8);
            SessionStatusText = $"Đã xuất báo cáo CSV: {dlg.FileName}";
        }

        private void ApplyBundleToUi(GwDiagnosticSnapshotBundle b)
        {
            if (b.BootInfo != null)
            {
                BootStateKpi = $"{b.BootInfo.BootState} (Boot #{b.BootInfo.BootId})";
                FirmwareModeText = b.RuntimePolicy != null
                    ? $"Polling · {b.RuntimePolicy.PollingMode}"
                    : "Gateway Online";
            }

            if (b.MonitorState != null)
            {
                IsMonitorEnabled = b.MonitorState.EnabledMask != GwMonitorGroupMask.None;
            }

            string link = b.EthHardware != null ? (b.EthHardware.IsLinkUp ? "PHY UP" : "PHY DOWN") : "PHY --";
            string hwIp = b.EthHardware != null ? $"{b.EthHardware.IpString} (v0x{b.EthHardware.Version:X2})" : "--";
            string rec = b.EthRecovery != null ? $"R2A={b.EthRecovery.ConfigOk}/{b.EthRecovery.ConfigAttempts} R2B={b.EthRecovery.ListenerOk}/{b.EthRecovery.ListenerAttempts}" : "R2A/B=--";
            string rst = b.EthReset != null ? $"R2C={b.EthReset.Ok}/{b.EthReset.Attempts}" : "R2C=--";

            W5500Sockets.Clear();
            string sockSummary = "Sock --";
            if (b.EthHardware != null)
            {
                foreach (var s in b.EthHardware.Sockets) W5500Sockets.Add(s);
                var activeSockets = b.EthHardware.Sockets.Where(s => s.Status != 0x00).ToList();
                sockSummary = activeSockets.Count > 0
                    ? $"Sock {activeSockets.Count}/8 ({string.Join(", ", activeSockets.Take(2).Select(s => $":{s.Port} {s.StatusName}"))})"
                    : $"Sock 0/{b.EthHardware.Sockets.Count}";
            }

            EthHealthDetailText = $"{link} | {hwIp} | {sockSummary}";
            EthHealthTooltip = $"{link} | W5500={hwIp} | {rec} | {rst}" +
                (W5500Sockets.Count > 0
                    ? "\n" + string.Join("\n", W5500Sockets.Select(s => $"Socket {s.SocketIndex}: {s.StatusName} | Port {s.Port} | Mode 0x{s.Mode:X2} | TxFree={s.TxFree}B Rx={s.RxSize}B"))
                    : string.Empty);

            if (b.SerialHealth != null)
            {
                var sh = b.SerialHealth;
                SerialHealthDetailText = $"UART0: RxOk={sh.RxFramesOk} | BadCRC={sh.RxCrcErrors} | Timeout={sh.RxPartialTimeouts} | Tx={sh.TxFrames} | MaxGap={sh.MaxPollGapUs} µs";
            }

            if (b.Reports != null)
            {
                var r = b.Reports;
                AdaptiveBusKpi = $"{r.AdaptiveLoadPct}% tải · Cap {r.AdaptiveCap}";
                AdaptiveDetailText = $"Mode={r.AdaptivePollingMode} | Batch={r.BatchTransactions} ({r.BatchItems} items, fail={r.BatchFailures})";

                ArbiterKpi = $"R={r.ReadDispatch} / W={r.WriteDispatch}";
                ArbiterDetailText = $"ForcedAge={r.ForcedAge} | Quota={r.ForcedQuota} | MaxWait={r.MaxReadWaitMs} ms";

                string maxAgeStr = r.MaxObservedCacheAgeMs.HasValue ? $"{r.MaxObservedCacheAgeMs.Value} ms" : "N/A";
                CacheAndWtKpi = $"Cache {maxAgeStr} · Stale {r.StaleCacheCount}";
                CacheAndWtDetailText = $"Write-Through: {r.WtTotalUs.Avg / 1000.0:F2} ms ({r.WriteThroughMeasured} mẫu)";

                BatchHistogramText = r.BatchSizeHistogram.Count > 0
                    ? "Histogram kích thước Batch: " + string.Join(" | ", r.BatchSizeHistogram.OrderBy(k => k.Key).Select(k => $"sz={k.Key}: {k.Value}"))
                    : "Chưa ghi nhận mẫu batch.";

                PollingItems.Clear();
                var policyById = b.PollPolicyStatuses.ToDictionary(p => (ushort)p.ItemId);
                var seenIds = new System.Collections.Generic.HashSet<ushort>();

                foreach (var item in r.PollingItems)
                {
                    seenIds.Add(item.ItemId);
                    EnrichPollingReportRow(item, policyById.GetValueOrDefault(item.ItemId));
                    PollingItems.Add(item);
                }

                // Các item InitOnly bị loại khỏi 0x37 Group 1: hiển thị từ dữ liệu 0x4D
                foreach (var pol in b.PollPolicyStatuses.OrderBy(p => p.ItemId))
                {
                    if (seenIds.Contains(pol.ItemId)) continue;
                    bool isInitOnly = (pol.Flags & GwPollPolicyFlags.InitOnly) != 0;
                    var synthetic = new GwPollingItemReport
                    {
                        ItemId = pol.ItemId,
                        PeriodMs = 0,
                        Success = pol.Success,
                        Failed = pol.Failed,
                        CacheAgeMs = pol.Valid ? pol.AgeMs : null,
                        HasDone = pol.InitDone || !isInitOnly,
                        StartAddress = pol.LastStart,
                        Quantity = pol.LastQty
                    };
                    EnrichPollingReportRow(synthetic, pol);
                    PollingItems.Add(synthetic);
                }

                LatencyBreakdownRows.Clear();
                AddStatRow("RTU Read", "TX", r.RtuReadTxUs);
                AddStatRow("RTU Read", "WAIT (Slave)", r.RtuReadWaitUs);
                AddStatRow("RTU Read", "RX", r.RtuReadRxUs);
                AddStatRow("RTU Read", "TOTAL (kèm retry)", r.RtuReadTotalUs);
                AddStatRow("RTU Write", "TX", r.RtuWriteTxUs);
                AddStatRow("RTU Write", "WAIT (Slave)", r.RtuWriteWaitUs);
                AddStatRow("RTU Write", "RX", r.RtuWriteRxUs);
                AddStatRow("RTU Write", "TOTAL (kèm retry)", r.RtuWriteTotalUs);
                AddStatRow("Write-Through", "TCP RX → RTU TX", r.WtTcpRxToRtuTxUs);
                AddStatRow("Write-Through", "RTU TX → DONE", r.WtRtuTxToDoneUs);
                AddStatRow("Write-Through", "RTU DONE → TCP TX", r.WtRtuDoneToTcpTxUs);
                AddStatRow("Write-Through", "END-TO-END GATEWAY", r.WtTotalUs);
            }

            if (b.TraceEvents.Count > 0 || TraceEntries.Count > 0)
            {
                TraceEntries.Clear();
                foreach (var t in b.TraceEvents.OrderByDescending(x => x.Sequence)) TraceEntries.Add(t);
            }

            if (b.CacheDiagEvents.Count > 0 || CacheEvents.Count > 0)
            {
                CacheEvents.Clear();
                foreach (var ce in b.CacheDiagEvents) CacheEvents.Add(ce);
            }

            if (_lastBenchmark != null)
            {
                UpdateComparisonText(_lastBenchmark);
            }
        }

        private void EnrichPollingReportRow(GwPollingItemReport item, GwPollPolicyItemStatus? pol)
        {
            int pollIdx = item.ItemId - 1;
            GatewayPollRow? cfg = (pollIdx >= 0 && pollIdx < _parent.Polls.Count) ? _parent.Polls[pollIdx] : null;
            if (cfg != null)
            {
                item.SlaveEntryId = cfg.SlaveEntryId;
                item.StartAddress = cfg.DeviceStart;
                item.Quantity = cfg.Count;
            }
            else if (pol != null && pol.LastQty > 0)
            {
                item.StartAddress = pol.LastStart;
                item.Quantity = pol.LastQty;
            }

            if (pol != null)
            {
                bool isInit = (pol.Flags & GwPollPolicyFlags.InitOnly) != 0;
                item.ModeDisplay = isInit
                    ? (pol.InitDone ? (pol.Valid ? "Init · Done" : "Init · Stale") : "Init · Chờ")
                    : (pol.RangeFresh ? "Cyclic · Fresh" : "Cyclic · Stale");
            }
            else if (cfg != null)
            {
                item.ModeDisplay = cfg.InitOnly ? "InitOnly" : "Cyclic";
            }
        }

        private void PopulateDecodedRegisters(byte unitId, ushort startAddr, ushort[]? regs)
        {
            DecodedProbeRegisters.Clear();
            if (ProbeFunctionCode != 0x03 && ProbeFunctionCode != 0x04 && regs == null) return;

            int count = regs is { Length: > 0 }
                ? regs.Length
                : Math.Clamp((int)ProbeQuantityOrValue, 1, 32);

            var route = _parent.Routes.FirstOrDefault(r => r.TcpUnitId == unitId);
            byte effectiveSlaveId = route?.RtuSlaveId ?? unitId;
            var profile = ModbusDeviceRegistry.Resolve(effectiveSlaveId);

            for (int i = 0; i < count; i++)
            {
                ushort tcpAddr = (ushort)(startAddr + i);
                ushort modbusAddr = tcpAddr;
                ModbusRegisterInfo? regInfo = profile?.FindRegister(modbusAddr);

                // Nếu user hỏi theo LogicalStart (VD: 0..4), tra ngược qua AddressMaps sang ProtocolStart (0x2100..0x2104)
                if (regInfo == null && profile != null)
                {
                    var map = _parent.AddressMaps.FirstOrDefault(m =>
                        m.SlaveEntryId == effectiveSlaveId &&
                        tcpAddr >= m.LogicalStart &&
                        tcpAddr < m.LogicalStart + m.Count);
                    if (map != null)
                    {
                        modbusAddr = (ushort)(map.ProtocolStart + (tcpAddr - map.LogicalStart));
                        regInfo = profile.FindRegister(modbusAddr);
                    }
                }

                string addrText = tcpAddr == modbusAddr
                    ? $"0x{modbusAddr:X4} ({modbusAddr})"
                    : $"TCP {tcpAddr} → 0x{modbusAddr:X4} ({modbusAddr})";

                string nameText = regInfo != null
                    ? regInfo.Name
                    : $"Thanh ghi #{i + 1}";

                string rawText = "--";
                string engText = "--";
                if (regs != null && i < regs.Length)
                {
                    ushort raw = regs[i];
                    rawText = $"{raw} (0x{raw:X4})";
                    if (regInfo != null)
                    {
                        int signedRaw = ModbusRegisterInfo.DecodeRaw(raw, regInfo.IsSigned);
                        engText = regInfo.FormatEngineering(signedRaw);
                    }
                    else
                    {
                        engText = raw.ToString(CultureInfo.InvariantCulture);
                    }
                }

                DecodedProbeRegisters.Add(new GwDecodedRegisterRow
                {
                    AddressDisplay = addrText,
                    RegisterName = nameText,
                    RawDisplay = rawText,
                    EngineeringDisplay = engText
                });
            }
        }

        private void AddStatRow(string pipeline, string stage, GwTimingStat stat)
        {
            LatencyBreakdownRows.Add(new GwLatencyBreakdownRow
            {
                Pipeline = pipeline,
                Stage = stage,
                Count = stat.Count,
                AvgUs = stat.Avg,
                MinUs = stat.Min,
                MaxUs = stat.Max
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _autoPollTimer.Stop();
        }
    }
}
