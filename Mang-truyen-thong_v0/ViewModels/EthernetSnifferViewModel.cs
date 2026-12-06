using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MangTruyenThong.Models;
using MangTruyenThong.Services;

namespace MangTruyenThong.ViewModels
{
    /// <summary>
    /// ViewModel cho tab Sniffer Ethernet (SharpPcap + PacketDotNet) trong ứng dụng chính.
    /// Hỗ trợ bắt gói Port Mirroring (ES205G) giữa PLC FX5U &amp; HMI GS2107 và đo thông số Head-to-Head.
    /// </summary>
    public partial class EthernetSnifferViewModel : ObservableObject, IDisposable
    {
        private readonly EthernetSnifferService _snifferService = new();
        private readonly DispatcherTimer _metricsTimer;
        private readonly Stopwatch _captureWatch = new();
        private readonly object _metricsLock = new();

        private long _totalCaptured;
        private long _totalBytes;
        private long _lastHmiReqTicks;
        private double _rttSumMs;
        private int _rttSamples;
        private readonly Dictionary<string, string> _lastPayloadByStream = new();

        public ObservableCollection<EthernetInterfaceItem> NetworkDevices { get; } = new();
        public ObservableCollection<CapturedEthernetPacket> CapturedPackets { get; } = new();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsBridgeWarningVisible))]
        [NotifyCanExecuteChangedFor(nameof(StartCaptureCommand))]
        private EthernetInterfaceItem? _selectedDevice;

        public bool IsBridgeWarningVisible => SelectedDevice?.IsBridge == true;

        [ObservableProperty]
        private string _bpfFilter = "host 192.168.3.250";

        [ObservableProperty]
        private bool _onlyMeaningfulPackets = true;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(SnifferStatusText))]
        [NotifyPropertyChangedFor(nameof(SnifferStatusBrush))]
        [NotifyCanExecuteChangedFor(nameof(StartCaptureCommand))]
        [NotifyCanExecuteChangedFor(nameof(StopCaptureCommand))]
        private bool _isCapturing;

        public string SnifferStatusText => IsCapturing ? "ĐANG BẮT GÓI TIN..." : "ĐÃ DỪNG";
        public SolidColorBrush SnifferStatusBrush => IsCapturing
            ? new SolidColorBrush(Color.FromRgb(16, 185, 129))
            : new SolidColorBrush(Color.FromRgb(148, 163, 184));

        [ObservableProperty]
        private CapturedEthernetPacket? _selectedPacket;

        [ObservableProperty]
        private long _packetCount;

        [ObservableProperty]
        private double _packetsPerSecond;

        [ObservableProperty]
        private double _avgRttMs;

        [ObservableProperty]
        private double _avgFrameBytes;

        [ObservableProperty]
        private string _statusLog = "Sẵn sàng. Chọn card mạng (cắm cổng Mirroring ES205G) và nhấn 'BẮT ĐẦU'.";

        public EthernetSnifferViewModel()
        {
            _metricsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _metricsTimer.Tick += (_, _) => RefreshMetrics();
            LoadNetworkDevices();
        }

        partial void OnSelectedDeviceChanged(EthernetInterfaceItem? value)
        {
            if (value == null) return;
            StatusLog = value.IsBridge
                ? "CHÚ Ý: Bạn đang chọn card ảo [Network Bridge]! Vui lòng chọn trực tiếp Card LAN hoặc USB-LAN."
                : $"Đã chọn: {value.DisplayText}";
        }

        [RelayCommand]
        private void RefreshDevices() => LoadNetworkDevices();

        private void LoadNetworkDevices()
        {
            NetworkDevices.Clear();
            var (devices, err) = _snifferService.GetNetworkDevices();

            if (!string.IsNullOrEmpty(err))
            {
                StatusLog = $"[LƯU Ý]: {err}";
                return;
            }

            foreach (var d in devices)
            {
                NetworkDevices.Add(d);
            }

            SelectedDevice = NetworkDevices.FirstOrDefault(d => !d.IsBridge && d.IsPhysicalEthernet && d.IsUp)
                          ?? NetworkDevices.FirstOrDefault(d => !d.IsBridge && d.IsUsb && d.IsUp)
                          ?? NetworkDevices.FirstOrDefault(d => !d.IsBridge && d.IsPhysicalEthernet)
                          ?? NetworkDevices.FirstOrDefault(d => !d.IsBridge && d.IsUsb)
                          ?? NetworkDevices.FirstOrDefault(d => !d.IsBridge && d.IsUp)
                          ?? NetworkDevices.FirstOrDefault(d => !d.IsBridge)
                          ?? NetworkDevices.FirstOrDefault();

            StatusLog = $"Đã tải {NetworkDevices.Count} Card mạng. Sẵn sàng bắt gói tin.";
        }

        [RelayCommand]
        private void SetFilterAll() => BpfFilter = "";

        [RelayCommand]
        private void SetFilterPlcOnly() => BpfFilter = "host 192.168.3.250";

        [RelayCommand]
        private void SetFilterMelsoft() => BpfFilter = "port 5001 or port 5002 or port 5006 or port 5007 or port 5551 or port 5562 or port 49152";

        [RelayCommand]
        private void SetFilterPlcHmi() => BpfFilter = "host 192.168.3.250 or host 192.168.3.10";

        [RelayCommand]
        private void SetFilterSlmp() => BpfFilter = "tcp port 5007 or udp port 5007";

        [RelayCommand]
        private void SetFilterModbusTcp() => BpfFilter = "tcp port 502";

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(StartCaptureCommand))]
        [NotifyCanExecuteChangedFor(nameof(StopCaptureCommand))]
        private bool _isReplayLocked;

        public event Action<CapturedEthernetPacket>? RawPacketObserved;

        private bool CanStartCapture() => !IsCapturing && !IsReplayLocked && SelectedDevice != null;

        [RelayCommand(CanExecute = nameof(CanStartCapture))]
        private void StartCapture()
        {
            if (IsReplayLocked)
            {
                StatusLog = "Đang ở chế độ Offline Replay — không thể bắt gói tin mạng thật.";
                return;
            }
            if (SelectedDevice == null)
            {
                StatusLog = "Vui lòng chọn một Card mạng!";
                return;
            }

            lock (_metricsLock)
            {
                _lastPayloadByStream.Clear();
            }

            bool ok = _snifferService.StartCapture(SelectedDevice.Device, BpfFilter, packet =>
            {
                RawPacketObserved?.Invoke(packet);
                RecordPacketMetrics(packet);
                if (OnlyMeaningfulPackets && !IsMeaningfulPacket(packet))
                {
                    return;
                }
                Application.Current?.Dispatcher.InvokeAsync(() =>
                {
                    CapturedPackets.Insert(0, packet);
                    if (CapturedPackets.Count > 2000)
                    {
                        CapturedPackets.RemoveAt(CapturedPackets.Count - 1);
                    }
                });
            }, out string? errMsg);

            if (ok)
            {
                _captureWatch.Start();
                _metricsTimer.Start();
                IsCapturing = true;
                StatusLog = $"Đang bắt gói tin trên [{SelectedDevice.FriendlyName}] • BPF: '{(string.IsNullOrWhiteSpace(BpfFilter) ? "Bắt tất cả" : BpfFilter)}'";
            }
            else
            {
                IsCapturing = false;
                StatusLog = $"Lỗi: {errMsg}";
            }
        }

        private bool CanStopCapture() => IsCapturing;

        [RelayCommand(CanExecute = nameof(CanStopCapture))]
        private void StopCapture()
        {
            _snifferService.StopCapture();
            _captureWatch.Stop();
            _metricsTimer.Stop();
            RefreshMetrics();
            IsCapturing = false;
            StatusLog = $"Đã dừng bắt gói tin. Tổng số: {PacketCount:N0} gói ({PacketsPerSecond:F1} pkt/s, RTT TB: {AvgRttMs:F2} ms).";
        }

        [RelayCommand]
        private void ClearPackets()
        {
            CapturedPackets.Clear();
            SelectedPacket = null;
            lock (_metricsLock)
            {
                _totalCaptured = 0;
                _totalBytes = 0;
                _lastHmiReqTicks = 0;
                _rttSumMs = 0;
                _rttSamples = 0;
                _lastPayloadByStream.Clear();
            }
            _captureWatch.Reset();
            if (IsCapturing) _captureWatch.Start();
            PacketCount = 0;
            PacketsPerSecond = 0;
            AvgRttMs = 0;
            AvgFrameBytes = 0;
            StatusLog = "Đã xóa toàn bộ danh sách gói tin.";
        }

        private bool IsMeaningfulPacket(CapturedEthernetPacket packet)
        {
            // 1. Bỏ qua các gói TCP ACK thuần không mang dữ liệu (MELSOFT TCP Handshake [16])
            if (packet.Protocol.Contains("Control", StringComparison.OrdinalIgnoreCase) &&
                packet.Summary.Contains("[16]", StringComparison.Ordinal))
            {
                return false;
            }

            // 2. Luôn giữ lại mọi gói Write, Exception
            if (packet.Summary.Contains("Write", StringComparison.OrdinalIgnoreCase) ||
                packet.Summary.Contains("Ghi", StringComparison.OrdinalIgnoreCase) ||
                packet.Summary.Contains("Exception", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string streamKey = $"{packet.Source}->{packet.Destination}|{packet.Protocol}|{packet.Length}";

            // 3. Với MELSOFT / GOT (57 00 / D7 00): HMI poll lặp theo chu kỳ cố định ~480 pkt/s với header sequence đổi liên tục.
            // Chỉ hiển thị lần đầu của mỗi (luồng, độ dài) để loại bỏ poll lặp; mọi lệnh HMI Write có độ dài khác sẽ hiện ngay.
            if (packet.Protocol.Contains("MELSOFT", StringComparison.OrdinalIgnoreCase))
            {
                lock (_metricsLock)
                {
                    if (_lastPayloadByStream.ContainsKey(streamKey))
                    {
                        return false;
                    }
                    _lastPayloadByStream[streamKey] = packet.Length.ToString();
                }
                return true;
            }

            // 4. Với Modbus TCP & SLMP: bỏ qua 2 byte TransactionId (Modbus) khi so sánh nội dung lặp
            string compareSignature = packet.PayloadHex;
            if (packet.RawPayloadBytes is { Length: > 2 })
            {
                int offset = packet.Protocol.Contains("Modbus", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
                compareSignature = Convert.ToHexString(packet.RawPayloadBytes, offset, packet.RawPayloadBytes.Length - offset);
            }

            lock (_metricsLock)
            {
                if (_lastPayloadByStream.TryGetValue(streamKey, out string? prevSig) &&
                    string.Equals(prevSig, compareSignature, StringComparison.Ordinal))
                {
                    return false;
                }
                _lastPayloadByStream[streamKey] = compareSignature;
            }
            return true;
        }

        private void RecordPacketMetrics(CapturedEthernetPacket packet)
        {
            long now = Stopwatch.GetTimestamp();
            lock (_metricsLock)
            {
                _totalCaptured++;
                _totalBytes += packet.Length;

                if (!packet.Protocol.Contains("Control", StringComparison.Ordinal))
                {
                    if (packet.Summary.Contains("[HMI ➔ PLC]", StringComparison.Ordinal))
                    {
                        _lastHmiReqTicks = now;
                    }
                    else if (packet.Summary.Contains("[PLC ➔ HMI]", StringComparison.Ordinal) && _lastHmiReqTicks > 0)
                    {
                        double rttMs = (now - _lastHmiReqTicks) * 1000.0 / Stopwatch.Frequency;
                        if (rttMs >= 0 && rttMs < 1000)
                        {
                            _rttSumMs += rttMs;
                            _rttSamples++;
                        }
                        _lastHmiReqTicks = 0;
                    }
                }
            }
        }

        private void RefreshMetrics()
        {
            long count;
            long bytes;
            double rttSum;
            int rttSamples;

            lock (_metricsLock)
            {
                count = _totalCaptured;
                bytes = _totalBytes;
                rttSum = _rttSumMs;
                rttSamples = _rttSamples;
            }

            PacketCount = count;
            double elapsedSec = _captureWatch.Elapsed.TotalSeconds;
            PacketsPerSecond = elapsedSec > 0.1 ? count / elapsedSec : 0;
            AvgFrameBytes = count > 0 ? (double)bytes / count : 0;
            AvgRttMs = rttSamples > 0 ? rttSum / rttSamples : 0;
        }

        public void Dispose()
        {
            _metricsTimer.Stop();
            _snifferService.Dispose();
        }
    }
}
