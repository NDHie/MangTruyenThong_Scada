using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;

namespace MangTruyenThong.Models
{
    public enum GwBootState : byte
    {
        NoConfig = 0,
        ConfigRejected = 1,
        HardwareError = 2,
        Running = 3
    }

    public enum GwResetPhase : byte
    {
        Idle = 0,
        Low = 1,
        Settling = 2,
        RetryWait = 3
    }

    [Flags]
    public enum GwMonitorGroupMask : ushort
    {
        None = 0x0000,
        Polling = 0x0001,
        Batch = 0x0002,
        Arbiter = 0x0004,
        Adaptive = 0x0008,
        RtuTiming = 0x0010,
        WriteThrough = 0x0020,
        TcpCache = 0x0040,
        RtuTrace = 0x0080,
        All = 0x00FF
    }

    public enum GwTraceKind : byte
    {
        Retry = 1,
        Terminal = 2,
        BadCrc = 3,
        BadFrame = 4,
        Slow = 5,
        LongQueue = 6
    }

    public enum GwRtuCacheEventKind : byte
    {
        RtuDispatchFail = 1,
        RtuResultFail = 2,
        CacheUpdateFail = 3,
        TcpCacheNotFresh = 4,
        TcpMemoryReadFail = 5
    }

    public sealed class GwBootInfo
    {
        public byte Schema { get; init; }
        public uint BootId { get; init; }
        public uint UptimeMs { get; init; }
        public byte ResetReason { get; init; }
        public GwBootState BootState { get; init; }
        public bool EthReady { get; init; }
    }

    public sealed class GwEthConfigStatus
    {
        public byte Schema { get; init; }
        public bool Dhcp { get; init; }
        public byte[] Mac { get; init; } = Array.Empty<byte>();
        public byte[] Ip { get; init; } = Array.Empty<byte>();
        public byte[] Subnet { get; init; } = Array.Empty<byte>();
        public byte[] Gateway { get; init; } = Array.Empty<byte>();
        public ushort ConfiguredTcpPort { get; init; }
        public bool EthReady { get; init; }

        public string IpString => Ip.Length == 4 ? new IPAddress(Ip).ToString() : "--";
        public string MacString => Mac.Length == 6 ? BitConverter.ToString(Mac).Replace('-', ':') : "--";
    }

    public sealed class GwW5500SocketSnapshot
    {
        public byte SocketIndex { get; init; }
        public byte Mode { get; init; }
        public byte Command { get; init; }
        public byte Status { get; init; }
        public byte Interrupt { get; init; }
        public ushort Port { get; init; }
        public ushort TxFree { get; init; }
        public ushort RxSize { get; init; }

        public string StatusName => Status switch
        {
            0x00 => "CLOSED",
            0x13 => "INIT",
            0x14 => "LISTEN",
            0x17 => "ESTABLISHED",
            0x1C => "CLOSE_WAIT",
            0x22 => "UDP",
            _ => $"0x{Status:X2}"
        };
    }

    public sealed class GwEthHardwareSnapshot
    {
        public byte Schema { get; init; }
        public uint TimestampMs { get; init; }
        public byte Version { get; init; }
        public byte Mode { get; init; }
        public byte Phy { get; init; }
        public byte CommonInterrupt { get; init; }
        public byte SocketInterrupt { get; init; }
        public ushort RetryTime { get; init; }
        public byte RetryCount { get; init; }
        public byte[] Mac { get; init; } = Array.Empty<byte>();
        public byte[] Ip { get; init; } = Array.Empty<byte>();
        public byte[] Subnet { get; init; } = Array.Empty<byte>();
        public byte[] Gateway { get; init; } = Array.Empty<byte>();
        public List<GwW5500SocketSnapshot> Sockets { get; } = new();

        public bool IsVersionValid => Version == 0x04;
        public bool IsLinkUp => (Phy & 0x01) != 0;
        public string IpString => Ip.Length == 4 ? new IPAddress(Ip).ToString() : "--";
        public string MacString => Mac.Length == 6 ? BitConverter.ToString(Mac).Replace('-', ':') : "--";
    }

    public sealed class GwEthRecoveryStats
    {
        public byte Schema { get; init; }
        public uint ConfigAttempts { get; init; }
        public uint ConfigOk { get; init; }
        public uint ConfigFail { get; init; }
        public uint ListenerAttempts { get; init; }
        public uint ListenerOk { get; init; }
        public uint ListenerFail { get; init; }
        public uint MismatchTotal { get; init; }
        public bool RecoveryPending { get; init; }
        public byte FaultTest { get; init; }
        public byte MismatchStreak { get; init; }
    }

    public sealed class GwEthHardwareResetStats
    {
        public byte Schema { get; init; }
        public uint Attempts { get; init; }
        public uint Ok { get; init; }
        public uint Fail { get; init; }
        public uint LastResetMs { get; init; }
        public GwResetPhase Phase { get; init; }
        public byte InvalidVersionStreak { get; init; }
        public byte Reason { get; init; }
        public byte LastVersion { get; init; }
        public bool HardwareHold { get; init; }
        public byte SoftFailureStreak { get; init; }
        public byte FaultTest { get; init; }
        public bool ResetDefaultsObserved { get; init; }
    }

    public sealed class GwSerialHealthDiag
    {
        public byte Schema { get; init; }
        public uint RxBytes { get; init; }
        public uint RxFramesOk { get; init; }
        public uint RxCrcErrors { get; init; }
        public uint RxHeaderErrors { get; init; }
        public uint RxPartialTimeouts { get; init; }
        public uint TxFrames { get; init; }
        public uint TxBytesAccepted { get; init; }
        public uint TxShortWrites { get; init; }
        public uint TxCrcErrors { get; init; }
        public uint TxQueueDrops { get; init; }
        public uint MaxPollGapUs { get; init; }
        public ushort LastRxSeq { get; init; }
        public byte LastRxCmd { get; init; }
        public byte QueueHigh { get; init; }
        public byte HistoryCount { get; init; }
        public uint Ordinal { get; init; }
    }

    public sealed class GwMonitorState
    {
        public GwMonitorGroupMask EnabledMask { get; init; }
        public byte WatchCount { get; init; }
        public byte TraceMask { get; init; }
        public uint SlowThresholdMs { get; init; }
        public uint QueueThresholdMs { get; init; }
    }

    public readonly record struct GwReportRecord(ushort ObjectId, ushort PropertyId, byte Kind, byte Quality, ulong Bits);

    public sealed class GwTimingStat
    {
        public ulong Count { get; init; }
        public ulong Sum { get; init; }
        public ulong Min { get; init; }
        public ulong Max { get; init; }

        public double Avg => Count > 0 ? (double)Sum / Count : 0.0;
        public string DisplayUs => Count > 0 ? $"{Avg:F1} (min {Min}, max {Max})" : "N/A";
        public string DisplayMs => Count > 0 ? $"{Avg:F1} ms (max {Max})" : "N/A";
    }

    public sealed class GwPollingItemReport
    {
        public ushort ItemId { get; init; }
        public ulong PeriodMs { get; init; }
        public ulong Success { get; init; }
        public ulong Failed { get; init; }
        public ulong Overruns { get; init; }
        public ulong EnqueueLate { get; init; }
        public ulong QueueWaitOver5ms { get; init; }
        public ulong FinishLate { get; init; }
        public ulong DueWhilePending { get; init; }
        public ulong SkippedSlots { get; init; }
        public ulong CacheAgeMaxMs { get; init; }
        public ulong CacheSamples { get; init; }
        public ulong CacheInvalidSamples { get; init; }
        public ulong? TimeSinceLastDoneMs { get; init; }
        public ulong? CacheAgeMs { get; init; }
        public byte CacheAgeQuality { get; init; }
        public ulong FixedNominalDue { get; init; }
        public ulong FixedMissed { get; init; }
        public ulong FixedClaimed { get; init; }
        public bool Queued { get; init; }
        public bool Running { get; init; }
        public bool HasDone { get; init; }
        public GwTimingStat QueueWaitMs { get; init; } = new();
        public GwTimingStat RtuTransactionUs { get; init; } = new();

        public string CacheAgeDisplay => CacheAgeMs.HasValue ? $"{CacheAgeMs.Value} ms" : "N/A";
        public string RtuAvgMsDisplay => RtuTransactionUs.Count > 0 ? $"{RtuTransactionUs.Avg / 1000.0:F2} ms" : "N/A";

        // Bổ sung ngữ cảnh từ cấu hình & 0x4D để hiển thị Slave, địa chỉ Modbus & InitOnly/Cyclic trên UI
        public byte SlaveEntryId { get; set; }
        public ushort StartAddress { get; set; }
        public ushort Quantity { get; set; }
        public string ModeDisplay { get; set; } = "Cyclic";
        public string ModbusAddressDisplay => Quantity > 0 ? $"S{SlaveEntryId} · 0x{StartAddress:X4} ({StartAddress}) ×{Quantity}" : "--";
    }

    public sealed class GwReportSnapshot
    {
        public DateTimeOffset CapturedAtUtc { get; init; } = DateTimeOffset.UtcNow;

        // Group 1: Polling
        public bool PollingBenchEnabled { get; init; }
        public ulong PollingElapsedMs { get; init; }
        public ulong PollingCompleted { get; init; }
        public ulong PollingBusyUs { get; init; }
        public List<GwPollingItemReport> PollingItems { get; } = new();

        // Group 2: Batching
        public ulong BatchTransactions { get; init; }
        public ulong BatchItems { get; init; }
        public ulong BatchFailures { get; init; }
        public GwPollingMode BatchPollingMode { get; init; }
        public bool BatchStatsEnabled { get; init; }
        public Dictionary<int, ulong> BatchSizeHistogram { get; } = new();
        public Dictionary<int, ulong> BatchFcBuckets { get; } = new();

        // Group 3: Arbiter G5.1
        public ulong ReadDispatch { get; init; }
        public ulong WriteDispatch { get; init; }
        public ulong ForcedAge { get; init; }
        public ulong ForcedQuota { get; init; }
        public ulong MaxReadWaitMs { get; init; }
        public ulong MaxWriteQueueWaitMs { get; init; }
        public ulong ConsecutiveWrites { get; init; }
        public ulong ConfigMaxConsecutiveWrites { get; init; }
        public ulong ConfigMaxReadWaitMs { get; init; }
        public ulong BothPending { get; init; }
        public ulong BothChooseRead { get; init; }
        public ulong BothChooseWrite { get; init; }
        public ulong ReadWaitAtContentionSumMs { get; init; }
        public ulong ReadWaitAtContentionMaxMs { get; init; }
        public bool ArbiterStatsEnabled { get; init; }

        // Group 4: Adaptive
        public GwPollingMode AdaptivePollingMode { get; init; }
        public ulong AdaptiveCap { get; init; }
        public ulong AdaptiveLoadPct { get; init; }
        public ulong AdaptiveWindows { get; init; }
        public ulong AdaptiveUpshifts { get; init; }
        public ulong AdaptiveDownshifts { get; init; }
        public ulong[] AdaptiveCapWindowBuckets { get; init; } = new ulong[4];

        // Group 5: RTU Timing (object 1=Read, 2=Write)
        public ulong RtuReadCompleted { get; init; }
        public ulong RtuReadFailed { get; init; }
        public ulong RtuReadExceptions { get; init; }
        public ulong RtuReadAttempts { get; init; }
        public ulong RtuReadRetries { get; init; }
        public ulong RtuReadTimedOut { get; init; }
        public GwTimingStat RtuReadTxUs { get; init; } = new();
        public GwTimingStat RtuReadWaitUs { get; init; } = new();
        public GwTimingStat RtuReadRxUs { get; init; } = new();
        public GwTimingStat RtuReadTotalUs { get; init; } = new();

        public ulong RtuWriteCompleted { get; init; }
        public ulong RtuWriteFailed { get; init; }
        public ulong RtuWriteExceptions { get; init; }
        public ulong RtuWriteAttempts { get; init; }
        public ulong RtuWriteRetries { get; init; }
        public ulong RtuWriteTimedOut { get; init; }
        public GwTimingStat RtuWriteTxUs { get; init; } = new();
        public GwTimingStat RtuWriteWaitUs { get; init; } = new();
        public GwTimingStat RtuWriteRxUs { get; init; } = new();
        public GwTimingStat RtuWriteTotalUs { get; init; } = new();

        // Group 6: Write-Through Timing
        public bool WriteThroughEnabled { get; init; }
        public ulong WriteThroughAccepted { get; init; }
        public ulong WriteThroughMeasured { get; init; }
        public ulong WriteThroughDropped { get; init; }
        public ulong WriteThroughMissingPhase { get; init; }
        public ulong WriteThroughErrorPath { get; init; }
        public GwTimingStat WtTcpRxToRtuTxUs { get; init; } = new();
        public GwTimingStat WtRtuTxToDoneUs { get; init; } = new();
        public GwTimingStat WtRtuDoneToTcpTxUs { get; init; } = new();
        public GwTimingStat WtTotalUs { get; init; } = new();

        // Group 7: TCP Cache Errors
        public ulong StaleCacheCount { get; init; }
        public ulong MemoryReadErrorCount { get; init; }

        public uint? MaxObservedCacheAgeMs
        {
            get
            {
                uint? max = null;
                foreach (var item in PollingItems)
                {
                    if (item.CacheAgeMs.HasValue)
                    {
                        uint v = item.CacheAgeMs.Value > uint.MaxValue ? uint.MaxValue : (uint)item.CacheAgeMs.Value;
                        max = max.HasValue ? Math.Max(max.Value, v) : v;
                    }
                }
                return max;
            }
        }
    }

    public sealed class GwTracePage
    {
        public byte Category { get; init; }
        public ushort TotalCount { get; init; }
        public ushort RequestedOffset { get; init; }
        public uint OldestSeq { get; init; }
        public uint NewestSeq { get; init; }
        public uint Overwritten { get; init; }
        public List<GwTraceEntry> Entries { get; } = new();
    }

    public sealed class GwTraceEntry
    {
        public byte Category { get; init; }
        public uint Sequence { get; init; }
        public uint TimestampMs { get; init; }
        public ushort TransactionId { get; init; }
        public ushort Reason { get; init; }
        public ushort DurationMs { get; init; }
        public GwTraceKind Kind { get; init; }
        public byte PollingId { get; init; }
        public byte Attempt { get; init; }

        public string CategoryText => Category == 0 ? "Lỗi" : "Hiệu năng";
    }

    public sealed class GwRtuCacheSummary
    {
        public uint Total { get; init; }
        public uint Stale { get; init; }
        public uint MemoryErrors { get; init; }
        public byte Capacity { get; init; }
    }

    public sealed class GwRtuCacheDiagEvent
    {
        public uint Ordinal { get; init; }
        public uint TimestampMs { get; init; }
        public uint BatchMask { get; init; }
        public ushort Tid { get; init; }
        public ushort Address { get; init; }
        public ushort Quantity { get; init; }
        public ushort Error { get; init; }
        public GwRtuCacheEventKind Kind { get; init; }
        public byte Fc { get; init; }
        public byte ItemId { get; init; }
        public byte DeviceId { get; init; }
        public byte ExceptionCode { get; init; }
    }

    public sealed class GwRuntimePolicyStatus
    {
        public byte Schema { get; init; }
        public GwPollingMode PollingMode { get; init; }
        public byte MaxConsecutiveWrites { get; init; }
        public ushort MaxReadWaitMs { get; init; }
        public uint TcpIdleTimeoutMs { get; init; }
        public ushort CodecVersion { get; init; }
    }

    public sealed class GwPollPolicyItemStatus
    {
        public byte ItemId { get; init; }
        public GwPollPolicyFlags Flags { get; init; }
        public bool Enabled { get; init; }
        public bool InitDone { get; init; }
        public bool Pending { get; init; }
        public bool InFlight { get; init; }
        public bool Valid { get; init; }
        public uint AgeMs { get; init; }
        public uint Success { get; init; }
        public uint Failed { get; init; }
        public ushort LastStart { get; init; }
        public ushort LastQty { get; init; }
        public bool RangeFresh { get; init; }
    }

    public sealed class ModbusTcpProbeSample
    {
        public int Iteration { get; init; }
        public bool Success { get; init; }
        public byte FunctionCode { get; init; }
        public ushort StartAddress { get; init; }
        public ushort Quantity { get; init; }
        public ushort TransactionId { get; init; }
        public byte ExceptionCode { get; init; }
        public double RttMs { get; init; }
        public ushort[] Registers { get; init; } = Array.Empty<ushort>();
        public string Summary { get; init; } = string.Empty;
    }

    public sealed class ModbusTcpBenchmarkSummary
    {
        public int TotalRequests { get; init; }
        public int SuccessCount { get; init; }
        public int ExceptionCount { get; init; }
        public int TransportErrorCount { get; init; }
        public double MinMs { get; init; }
        public double AvgMs { get; init; }
        public double P95Ms { get; init; }
        public double MaxMs { get; init; }
        public List<ModbusTcpProbeSample> Samples { get; } = new();
    }

    public sealed class GwDiagnosticSnapshotBundle
    {
        public GwBootInfo? BootInfo { get; set; }
        public GwEthConfigStatus? EthConfig { get; set; }
        public GwEthHardwareSnapshot? EthHardware { get; set; }
        public GwEthRecoveryStats? EthRecovery { get; set; }
        public GwEthHardwareResetStats? EthReset { get; set; }
        public GwSerialHealthDiag? SerialHealth { get; set; }
        public GwMonitorState? MonitorState { get; set; }
        public GwReportSnapshot? Reports { get; set; }
        public GwRtuCacheSummary? CacheDiagSummary { get; set; }
        public List<GwRtuCacheDiagEvent> CacheDiagEvents { get; } = new();
        public List<GwTraceEntry> TraceEvents { get; } = new();
        public GwRuntimePolicyStatus? RuntimePolicy { get; set; }
        public bool SupportsG73Policy { get; set; }
        public List<GwPollPolicyItemStatus> PollPolicyStatuses { get; } = new();
    }

    /// <summary>
    /// Bộ giải mã nhị phân thuần (không phụ thuộc SerialPort) cho toàn bộ gói chẩn đoán GWCP
    /// (0x31, 0x33, 0x37 Group 1..7, 0x40, 0x41, 0x43, 0x45, 0x48, 0x4A, 0x4B, 0x4C, 0x4D).
    /// </summary>
    public static class GatewayDiagnosticsCodec
    {
        public static GwBootInfo ParseBootInfo(ReadOnlySpan<byte> b)
        {
            if (b.Length < 12) throw new InvalidDataException("GET_BOOT_INFO thiếu byte.");
            return new GwBootInfo
            {
                Schema = b[0],
                BootId = ReadU32(b, 1),
                UptimeMs = ReadU32(b, 5),
                ResetReason = b[9],
                BootState = (GwBootState)b[10],
                EthReady = b[11] != 0
            };
        }

        public static GwEthConfigStatus ParseEthConfig(ReadOnlySpan<byte> b)
        {
            if (b.Length < 23) throw new InvalidDataException("GET_ETH_CONFIG thiếu byte.");
            return new GwEthConfigStatus
            {
                Schema = b[0],
                Dhcp = b[1] != 0,
                Mac = b.Slice(2, 6).ToArray(),
                Ip = b.Slice(8, 4).ToArray(),
                Subnet = b.Slice(12, 4).ToArray(),
                Gateway = b.Slice(16, 4).ToArray(),
                ConfiguredTcpPort = ReadU16(b, 20),
                EthReady = b[22] != 0
            };
        }

        public static GwEthHardwareSnapshot ParseEthHardware(ReadOnlySpan<byte> b)
        {
            if (b.Length < 111) throw new InvalidDataException("GET_ETH_HW thiếu byte (cần 111 byte).");
            var snap = new GwEthHardwareSnapshot
            {
                Schema = b[0],
                TimestampMs = ReadU32(b, 1),
                Version = b[5],
                Mode = b[6],
                Phy = b[7],
                CommonInterrupt = b[8],
                SocketInterrupt = b[9],
                RetryTime = ReadU16(b, 10),
                RetryCount = b[12],
                Mac = b.Slice(13, 6).ToArray(),
                Ip = b.Slice(19, 4).ToArray(),
                Subnet = b.Slice(23, 4).ToArray(),
                Gateway = b.Slice(27, 4).ToArray()
            };

            for (byte i = 0; i < 8; i++)
            {
                int off = 31 + 10 * i;
                snap.Sockets.Add(new GwW5500SocketSnapshot
                {
                    SocketIndex = i,
                    Mode = b[off],
                    Command = b[off + 1],
                    Status = b[off + 2],
                    Interrupt = b[off + 3],
                    Port = ReadU16(b, off + 4),
                    TxFree = ReadU16(b, off + 6),
                    RxSize = ReadU16(b, off + 8)
                });
            }
            return snap;
        }

        public static GwEthRecoveryStats ParseEthRecovery(ReadOnlySpan<byte> b)
        {
            if (b.Length < 32) throw new InvalidDataException("GET_ETH_STATUS thiếu byte.");
            return new GwEthRecoveryStats
            {
                Schema = b[0],
                ConfigAttempts = ReadU32(b, 1),
                ConfigOk = ReadU32(b, 5),
                ConfigFail = ReadU32(b, 9),
                ListenerAttempts = ReadU32(b, 13),
                ListenerOk = ReadU32(b, 17),
                ListenerFail = ReadU32(b, 21),
                MismatchTotal = ReadU32(b, 25),
                RecoveryPending = b[29] != 0,
                FaultTest = b[30],
                MismatchStreak = b[31]
            };
        }

        public static GwEthHardwareResetStats ParseEthResetStatus(ReadOnlySpan<byte> b)
        {
            if (b.Length < 25) throw new InvalidDataException("GET_ETH_RESET_STATUS thiếu byte.");
            return new GwEthHardwareResetStats
            {
                Schema = b[0],
                Attempts = ReadU32(b, 1),
                Ok = ReadU32(b, 5),
                Fail = ReadU32(b, 9),
                LastResetMs = ReadU32(b, 13),
                Phase = (GwResetPhase)b[17],
                InvalidVersionStreak = b[18],
                Reason = b[19],
                LastVersion = b[20],
                HardwareHold = b[21] != 0,
                SoftFailureStreak = b[22],
                FaultTest = b[23],
                ResetDefaultsObserved = b[24] != 0
            };
        }

        public static GwSerialHealthDiag ParseSerialHealth(ReadOnlySpan<byte> b)
        {
            if (b.Length < 54) throw new InvalidDataException("GET_GWCP_DIAG thiếu byte.");
            return new GwSerialHealthDiag
            {
                Schema = b[0],
                RxBytes = ReadU32(b, 1),
                RxFramesOk = ReadU32(b, 5),
                RxCrcErrors = ReadU32(b, 9),
                RxHeaderErrors = ReadU32(b, 13),
                RxPartialTimeouts = ReadU32(b, 17),
                TxFrames = ReadU32(b, 21),
                TxBytesAccepted = ReadU32(b, 25),
                TxShortWrites = ReadU32(b, 29),
                TxCrcErrors = ReadU32(b, 33),
                TxQueueDrops = ReadU32(b, 37),
                MaxPollGapUs = ReadU32(b, 41),
                LastRxSeq = ReadU16(b, 45),
                LastRxCmd = b[47],
                QueueHigh = b[48],
                HistoryCount = b[49],
                Ordinal = ReadU32(b, 50)
            };
        }

        public static GwMonitorState ParseMonitorState(ReadOnlySpan<byte> b)
        {
            if (b.Length < 12) throw new InvalidDataException("GET_MONITOR thiếu byte.");
            return new GwMonitorState
            {
                EnabledMask = (GwMonitorGroupMask)ReadU16(b, 0),
                WatchCount = b[2],
                TraceMask = b[3],
                SlowThresholdMs = ReadU32(b, 4),
                QueueThresholdMs = ReadU32(b, 8)
            };
        }

        public static GwRtuCacheSummary ParseRtuCacheSummary(ReadOnlySpan<byte> b)
        {
            if (b.Length < 14) throw new InvalidDataException("GET_RTU_CACHE_DIAG summary thiếu byte.");
            return new GwRtuCacheSummary
            {
                Total = ReadU32(b, 1),
                Stale = ReadU32(b, 5),
                MemoryErrors = ReadU32(b, 9),
                Capacity = b[13]
            };
        }

        public static GwRtuCacheDiagEvent ParseRtuCacheEvent(ReadOnlySpan<byte> b)
        {
            if (b.Length < 26) throw new InvalidDataException("GET_RTU_CACHE_DIAG event thiếu byte.");
            return new GwRtuCacheDiagEvent
            {
                Ordinal = ReadU32(b, 1),
                TimestampMs = ReadU32(b, 5),
                BatchMask = ReadU32(b, 9),
                Tid = ReadU16(b, 13),
                Address = ReadU16(b, 15),
                Quantity = ReadU16(b, 17),
                Error = ReadU16(b, 19),
                Kind = (GwRtuCacheEventKind)b[21],
                Fc = b[22],
                ItemId = b[23],
                DeviceId = b[24],
                ExceptionCode = b[25]
            };
        }

        public static GwRuntimePolicyStatus ParseRuntimePolicy(ReadOnlySpan<byte> b)
        {
            if (b.Length < 11) throw new InvalidDataException("GET_RUNTIME_POLICY thiếu byte.");
            return new GwRuntimePolicyStatus
            {
                Schema = b[0],
                PollingMode = (GwPollingMode)b[1],
                MaxConsecutiveWrites = b[2],
                MaxReadWaitMs = ReadU16(b, 3),
                TcpIdleTimeoutMs = ReadU32(b, 5),
                CodecVersion = ReadU16(b, 9)
            };
        }

        public static GwPollPolicyItemStatus ParsePollPolicyStatus(ReadOnlySpan<byte> b)
        {
            if (b.Length < 25) throw new InvalidDataException("GET_POLL_POLICY_STATUS thiếu byte.");
            return new GwPollPolicyItemStatus
            {
                ItemId = b[1],
                Flags = (GwPollPolicyFlags)b[2],
                Enabled = b[3] != 0,
                InitDone = b[4] != 0,
                Pending = b[5] != 0,
                InFlight = b[6] != 0,
                Valid = b[7] != 0,
                AgeMs = ReadU32(b, 8),
                Success = ReadU32(b, 12),
                Failed = ReadU32(b, 16),
                LastStart = ReadU16(b, 20),
                LastQty = ReadU16(b, 22),
                RangeFresh = b[24] != 0
            };
        }

        public static GwTracePage ParseTracePage(ReadOnlySpan<byte> b)
        {
            if (b.Length < 17) throw new InvalidDataException("GET_TRACE header thiếu byte.");
            var page = new GwTracePage
            {
                Category = b[0],
                TotalCount = ReadU16(b, 1),
                RequestedOffset = ReadU16(b, 3),
                OldestSeq = ReadU32(b, 5),
                NewestSeq = ReadU32(b, 9),
                Overwritten = ReadU32(b, 13)
            };

            const int entrySize = 17;
            for (int off = 17; off + entrySize <= b.Length; off += entrySize)
            {
                page.Entries.Add(new GwTraceEntry
                {
                    Category = page.Category,
                    Sequence = ReadU32(b, off),
                    TimestampMs = ReadU32(b, off + 4),
                    TransactionId = ReadU16(b, off + 8),
                    Reason = ReadU16(b, off + 10),
                    DurationMs = ReadU16(b, off + 12),
                    Kind = (GwTraceKind)b[off + 14],
                    PollingId = b[off + 15],
                    Attempt = b[off + 16]
                });
            }
            return page;
        }

        public static List<GwReportRecord> ParseReportPage(ReadOnlySpan<byte> b, out ushort total, out ushort offset, out byte count)
        {
            if (b.Length < 8) throw new InvalidDataException("GET_REPORT header thiếu byte.");
            byte recordSize = b[7];
            if (recordSize != 14) throw new InvalidDataException($"GET_REPORT record_size={recordSize} khác 14.");

            total = ReadU16(b, 2);
            offset = ReadU16(b, 4);
            count = b[6];

            var records = new List<GwReportRecord>(count);
            for (int i = 0; i < count; i++)
            {
                int off = 8 + i * 14;
                if (off + 14 > b.Length) break;
                records.Add(new GwReportRecord(
                    ObjectId: ReadU16(b, off),
                    PropertyId: ReadU16(b, off + 2),
                    Kind: b[off + 4],
                    Quality: b[off + 5],
                    Bits: ReadU64(b, off + 6)));
            }
            return records;
        }

        public static GwReportSnapshot BuildReportSnapshot(IReadOnlyDictionary<byte, List<GwReportRecord>> groupRecords)
        {
            static ulong GetProp(Dictionary<ushort, GwReportRecord> map, ushort prop, ulong def = 0)
                => map.TryGetValue(prop, out var rec) ? rec.Bits : def;

            static GwTimingStat ReadStat(Dictionary<ushort, GwReportRecord> map, ushort baseProp) => new()
            {
                Count = GetProp(map, baseProp),
                Sum = GetProp(map, (ushort)(baseProp + 1)),
                Min = GetProp(map, (ushort)(baseProp + 2)),
                Max = GetProp(map, (ushort)(baseProp + 3))
            };

            static Dictionary<ushort, GwReportRecord> MapByObject(IEnumerable<GwReportRecord> list, ushort objectId)
            {
                var d = new Dictionary<ushort, GwReportRecord>();
                foreach (var r in list)
                {
                    if (r.ObjectId == objectId) d[r.PropertyId] = r;
                }
                return d;
            }

            var g1 = groupRecords.TryGetValue(1, out var r1) ? r1 : new List<GwReportRecord>();
            var g2 = MapByObject(groupRecords.TryGetValue(2, out var r2) ? r2 : Enumerable.Empty<GwReportRecord>(), 0);
            var g3 = MapByObject(groupRecords.TryGetValue(3, out var r3) ? r3 : Enumerable.Empty<GwReportRecord>(), 0);
            var g4 = MapByObject(groupRecords.TryGetValue(4, out var r4) ? r4 : Enumerable.Empty<GwReportRecord>(), 0);
            var g5List = groupRecords.TryGetValue(5, out var r5) ? r5 : new List<GwReportRecord>();
            var g5Read = MapByObject(g5List, 1);
            var g5Write = MapByObject(g5List, 2);
            var g6 = MapByObject(groupRecords.TryGetValue(6, out var r6) ? r6 : Enumerable.Empty<GwReportRecord>(), 0);
            var g7 = MapByObject(groupRecords.TryGetValue(7, out var r7) ? r7 : Enumerable.Empty<GwReportRecord>(), 0);

            var g1Summary = MapByObject(g1, 0);
            var snap = new GwReportSnapshot
            {
                PollingBenchEnabled = GetProp(g1Summary, 1) != 0,
                PollingElapsedMs = GetProp(g1Summary, 2),
                PollingCompleted = GetProp(g1Summary, 3),
                PollingBusyUs = GetProp(g1Summary, 4),

                BatchTransactions = GetProp(g2, 1),
                BatchItems = GetProp(g2, 2),
                BatchFailures = GetProp(g2, 3),
                BatchPollingMode = (GwPollingMode)(byte)GetProp(g2, 4, (ulong)GwPollingMode.Adaptive),
                BatchStatsEnabled = GetProp(g2, 5) != 0,

                ReadDispatch = GetProp(g3, 1),
                WriteDispatch = GetProp(g3, 2),
                ForcedAge = GetProp(g3, 3),
                ForcedQuota = GetProp(g3, 4),
                MaxReadWaitMs = GetProp(g3, 5),
                MaxWriteQueueWaitMs = GetProp(g3, 6),
                ConsecutiveWrites = GetProp(g3, 7),
                ConfigMaxConsecutiveWrites = GetProp(g3, 8),
                ConfigMaxReadWaitMs = GetProp(g3, 9),
                BothPending = GetProp(g3, 10),
                BothChooseRead = GetProp(g3, 13),
                BothChooseWrite = GetProp(g3, 14),
                ReadWaitAtContentionSumMs = GetProp(g3, 20),
                ReadWaitAtContentionMaxMs = GetProp(g3, 21),
                ArbiterStatsEnabled = GetProp(g3, 22) != 0,

                AdaptivePollingMode = (GwPollingMode)(byte)GetProp(g4, 1, (ulong)GwPollingMode.Adaptive),
                AdaptiveCap = GetProp(g4, 2),
                AdaptiveLoadPct = GetProp(g4, 3),
                AdaptiveWindows = GetProp(g4, 4),
                AdaptiveUpshifts = GetProp(g4, 5),
                AdaptiveDownshifts = GetProp(g4, 6),
                AdaptiveCapWindowBuckets = new[] { GetProp(g4, 7), GetProp(g4, 8), GetProp(g4, 9), GetProp(g4, 10) },

                RtuReadCompleted = GetProp(g5Read, 1),
                RtuReadFailed = GetProp(g5Read, 2),
                RtuReadExceptions = GetProp(g5Read, 3),
                RtuReadAttempts = GetProp(g5Read, 4),
                RtuReadRetries = GetProp(g5Read, 5),
                RtuReadTimedOut = GetProp(g5Read, 6),
                RtuReadTxUs = ReadStat(g5Read, 7),
                RtuReadWaitUs = ReadStat(g5Read, 11),
                RtuReadRxUs = ReadStat(g5Read, 15),
                RtuReadTotalUs = ReadStat(g5Read, 19),

                RtuWriteCompleted = GetProp(g5Write, 1),
                RtuWriteFailed = GetProp(g5Write, 2),
                RtuWriteExceptions = GetProp(g5Write, 3),
                RtuWriteAttempts = GetProp(g5Write, 4),
                RtuWriteRetries = GetProp(g5Write, 5),
                RtuWriteTimedOut = GetProp(g5Write, 6),
                RtuWriteTxUs = ReadStat(g5Write, 7),
                RtuWriteWaitUs = ReadStat(g5Write, 11),
                RtuWriteRxUs = ReadStat(g5Write, 15),
                RtuWriteTotalUs = ReadStat(g5Write, 19),

                WriteThroughEnabled = GetProp(g6, 1) != 0,
                WriteThroughAccepted = GetProp(g6, 2),
                WriteThroughMeasured = GetProp(g6, 3),
                WriteThroughDropped = GetProp(g6, 4),
                WriteThroughMissingPhase = GetProp(g6, 5),
                WriteThroughErrorPath = GetProp(g6, 6),
                WtTcpRxToRtuTxUs = ReadStat(g6, 7),
                WtRtuTxToDoneUs = ReadStat(g6, 11),
                WtRtuDoneToTcpTxUs = ReadStat(g6, 15),
                WtTotalUs = ReadStat(g6, 19),

                StaleCacheCount = GetProp(g7, 1),
                MemoryReadErrorCount = GetProp(g7, 2)
            };

            for (int sz = 1; sz <= 32; sz++)
            {
                ulong cnt = GetProp(g2, (ushort)(15 + sz));
                if (cnt > 0) snap.BatchSizeHistogram[sz] = cnt;
            }
            for (int b = 1; b <= 4; b++)
            {
                ulong cnt = GetProp(g2, (ushort)(47 + b));
                if (cnt > 0) snap.BatchFcBuckets[b] = cnt;
            }

            foreach (var objGroup in g1.Where(r => r.ObjectId > 0).GroupBy(r => r.ObjectId).OrderBy(g => g.Key))
            {
                var m = objGroup.ToDictionary(r => r.PropertyId, r => r);
                var ageRec = m.TryGetValue(16, out var ar) ? ar : default;
                var lastDoneRec = m.TryGetValue(15, out var ldr) ? ldr : default;
                snap.PollingItems.Add(new GwPollingItemReport
                {
                    ItemId = objGroup.Key,
                    PeriodMs = GetProp(m, 1),
                    Success = GetProp(m, 2),
                    Failed = GetProp(m, 3),
                    Overruns = GetProp(m, 4),
                    EnqueueLate = GetProp(m, 5),
                    QueueWaitOver5ms = GetProp(m, 6),
                    FinishLate = GetProp(m, 7),
                    DueWhilePending = GetProp(m, 8),
                    SkippedSlots = GetProp(m, 9),
                    CacheAgeMaxMs = GetProp(m, 10),
                    CacheSamples = GetProp(m, 11),
                    CacheInvalidSamples = GetProp(m, 12),
                    TimeSinceLastDoneMs = lastDoneRec.Quality == 0 && m.ContainsKey(15) ? lastDoneRec.Bits : null,
                    CacheAgeMs = ageRec.Quality == 0 && m.ContainsKey(16) ? ageRec.Bits : null,
                    CacheAgeQuality = ageRec.Quality,
                    QueueWaitMs = ReadStat(m, 17),
                    RtuTransactionUs = ReadStat(m, 29),
                    FixedNominalDue = GetProp(m, 49),
                    FixedMissed = GetProp(m, 50),
                    FixedClaimed = GetProp(m, 51),
                    Queued = GetProp(m, 52) != 0,
                    Running = GetProp(m, 53) != 0,
                    HasDone = GetProp(m, 54) != 0
                });
            }

            return snap;
        }

        private static ushort ReadU16(ReadOnlySpan<byte> b, int off) => (ushort)(b[off] | (b[off + 1] << 8));
        private static uint ReadU32(ReadOnlySpan<byte> b, int off) =>
            (uint)(b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24));
        private static ulong ReadU64(ReadOnlySpan<byte> b, int off)
        {
            ulong v = 0;
            for (int i = 0; i < 8; i++) v |= ((ulong)b[off + i]) << (8 * i);
            return v;
        }

        public static GwWatchReadResult ParseWatchRead(ReadOnlySpan<byte> b)
        {
            if (b.Length < 11) throw new InvalidDataException("GET_WATCH thiếu byte (cần 11 byte).");
            return new GwWatchReadResult(
                ReadU16(b, 0),
                b[2],
                ReadU32(b, 3),
                ReadU32(b, 7));
        }

        public static List<GwVirtualMemorySlot> ResolveVirtualMemorySlots(
            GwConfigurationDocument doc,
            byte unitId,
            byte functionCode,
            ushort protocolStart,
            ushort quantity)
        {
            int count = Math.Clamp((int)quantity, 1, 32);
            GwAreaType areaType = functionCode switch
            {
                0x01 => GwAreaType.Coil,
                0x02 => GwAreaType.DiscreteInput,
                0x04 => GwAreaType.InputRegister,
                _ => GwAreaType.HoldingRegister
            };
            bool isBit = areaType == GwAreaType.Coil || areaType == GwAreaType.DiscreteInput;

            var route = doc.Routes.FirstOrDefault(r => r.TcpUnitId == unitId);
            byte slaveEntryId = route?.RtuSlaveEntryId ?? unitId;
            var slave = doc.Slaves.FirstOrDefault(s => s.EntryId == slaveEntryId);
            if (slave == null || slave.Enabled == 0)
            {
                throw new InvalidOperationException($"Unit/Slave {unitId} chưa được bật hoặc chưa có trong cấu hình.");
            }

            var slots = new List<GwVirtualMemorySlot>(count);
            for (int i = 0; i < count; i++)
            {
                ushort protoAddr = (ushort)(protocolStart + i);
                var map = doc.AddressMaps.FirstOrDefault(m =>
                    m.MemoryId == slave.MemoryId &&
                    m.AreaType == areaType &&
                    protoAddr >= m.ProtocolStart &&
                    protoAddr < m.ProtocolStart + m.Count);

                if (map == null)
                {
                    string available = string.Join(", ", doc.AddressMaps
                        .Where(m => m.MemoryId == slave.MemoryId && m.AreaType == areaType)
                        .Select(m => $"0x{m.ProtocolStart:X4}..0x{(ushort)(m.ProtocolStart + m.Count - 1):X4} (Log {m.LogicalStart})"));
                    throw new InvalidOperationException(
                        $"Địa chỉ {protoAddr} (0x{protoAddr:X4}) không thuộc Bảng Ánh Xạ ({areaType}) của Slave {unitId}. " +
                        (string.IsNullOrEmpty(available) ? "Chưa có map nào." : $"Các dải đang map: {available}."));
                }

                ushort logicalAddr = (ushort)(map.LogicalStart + (protoAddr - map.ProtocolStart));
                slots.Add(new GwVirtualMemorySlot(slave.MemoryId, map.AreaId, logicalAddr, isBit));
            }

            return slots;
        }
    }

    public enum GwWatchSource : byte
    {
        Memory = 6
    }

    public enum GwWatchValueType : byte
    {
        Boolean = 1,
        U16 = 3
    }

    public readonly record struct GwVirtualMemorySlot(byte MemoryId, byte AreaId, ushort LogicalAddress, bool IsBit);

    public readonly record struct GwWatchReadResult(ushort Id, byte Quality, uint RawValue, uint TimestampMs);
}
