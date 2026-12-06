using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Dịch vụ đọc &amp; phân trang các lệnh chẩn đoán nội bộ ESP32 Gateway G7.2-C / G7.3 qua GWCP
    /// (0x30–0x37, 0x40–0x4D), sử dụng chung phiên USB với GatewayConfigTransportService.
    /// </summary>
    public sealed class GatewayDiagnosticsService
    {
        private readonly GatewayConfigTransportService _transport;
        private uint? _lastBootId;

        public GatewayDiagnosticsService(GatewayConfigTransportService transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        public bool CheckAndTrackBootChanged(uint currentBootId)
        {
            bool changed = _lastBootId.HasValue && _lastBootId.Value != currentBootId;
            _lastBootId = currentBootId;
            return changed;
        }

        public async Task<GwDiagnosticSnapshotBundle> CaptureSnapshotAsync(bool includeTraceAndCache = true, CancellationToken ct = default)
        {
            var bundle = new GwDiagnosticSnapshotBundle();

            bundle.BootInfo = GatewayDiagnosticsCodec.ParseBootInfo(
                await _transport.ExecuteCommandAsync(GwcpCommand.GetBootInfo, null, ct: ct));
            CheckAndTrackBootChanged(bundle.BootInfo.BootId);

            bundle.SerialHealth = GatewayDiagnosticsCodec.ParseSerialHealth(
                await _transport.ExecuteCommandAsync(GwcpCommand.GetGwcpDiag, null, ct: ct));

            bundle.EthRecovery = GatewayDiagnosticsCodec.ParseEthRecovery(
                await _transport.ExecuteCommandAsync(GwcpCommand.GetEthStatus, null, ct: ct));
            bundle.EthReset = GatewayDiagnosticsCodec.ParseEthResetStatus(
                await _transport.ExecuteCommandAsync(GwcpCommand.GetEthResetStatus, null, ct: ct));

            try
            {
                bundle.EthConfig = GatewayDiagnosticsCodec.ParseEthConfig(
                    await _transport.ExecuteCommandAsync(GwcpCommand.GetEthConfig, null, ct: ct));
            }
            catch (GwcpException) { }

            try
            {
                bundle.EthHardware = GatewayDiagnosticsCodec.ParseEthHardware(
                    await _transport.ExecuteCommandAsync(GwcpCommand.GetEthHw, null, ct: ct));
            }
            catch (GwcpException) { }

            try
            {
                bundle.MonitorState = GatewayDiagnosticsCodec.ParseMonitorState(
                    await _transport.ExecuteCommandAsync(GwcpCommand.GetMonitor, null, ct: ct));
            }
            catch (GwcpException) { }

            try
            {
                var groups = new Dictionary<byte, List<GwReportRecord>>();
                for (byte g = 1; g <= 7; g++)
                {
                    groups[g] = await ReadReportGroupAllAsync(g, ct);
                }
                bundle.Reports = GatewayDiagnosticsCodec.BuildReportSnapshot(groups);
            }
            catch (GwcpException) { }

            try
            {
                byte[] sumBytes = await _transport.ExecuteCommandAsync(GwcpCommand.GetRtuCacheDiag, null, ct: ct);
                bundle.CacheDiagSummary = GatewayDiagnosticsCodec.ParseRtuCacheSummary(sumBytes);
                if (includeTraceAndCache && bundle.CacheDiagSummary.Total > 0)
                {
                    uint total = bundle.CacheDiagSummary.Total;
                    uint cap = Math.Max(1u, bundle.CacheDiagSummary.Capacity);
                    uint oldest = total > cap ? total - cap + 1 : 1;
                    uint start = Math.Max(oldest, total > 15 ? total - 15 : 1);
                    for (uint ord = total; ord >= start; ord--)
                    {
                        try
                        {
                            byte[] req = new byte[4];
                            WriteU32(req, 0, ord);
                            byte[] evBytes = await _transport.ExecuteCommandAsync(GwcpCommand.GetRtuCacheDiag, req, ct: ct);
                            bundle.CacheDiagEvents.Add(GatewayDiagnosticsCodec.ParseRtuCacheEvent(evBytes));
                        }
                        catch (GwcpException)
                        {
                            break;
                        }
                    }
                }
            }
            catch (GwcpException) { }

            if (includeTraceAndCache)
            {
                for (byte cat = 0; cat <= 1; cat++)
                {
                    try
                    {
                        var entries = await ReadTraceAllAsync(cat, ct);
                        bundle.TraceEvents.AddRange(entries);
                    }
                    catch (GwcpException) { }
                }
            }

            try
            {
                byte[] polBytes = await _transport.ExecuteCommandAsync(GwcpCommand.GetRuntimePolicy, null, ct: ct);
                bundle.RuntimePolicy = GatewayDiagnosticsCodec.ParseRuntimePolicy(polBytes);
                bundle.SupportsG73Policy = true;

                // Đọc 0x4D cho từng PollingItem đang cấu hình (gồm cả InitOnly không nằm trong 0x37 Group 1)
                for (byte itemId = 1; itemId <= 32; itemId++)
                {
                    try
                    {
                        byte[] itemBytes = await _transport.ExecuteCommandAsync(
                            GwcpCommand.GetPollPolicyStatus, new byte[] { itemId }, ct: ct);
                        bundle.PollPolicyStatuses.Add(GatewayDiagnosticsCodec.ParsePollPolicyStatus(itemBytes));
                    }
                    catch (GwcpException ex) when (ex.Status == GwcpStatus.NotFound || ex.Status == GwcpStatus.BadCommand || ex.Status == GwcpStatus.BadState)
                    {
                        break;
                    }
                }
            }
            catch (GwcpException ex) when (ex.Status == GwcpStatus.BadCommand || ex.Status == GwcpStatus.BadState)
            {
                bundle.SupportsG73Policy = false;
            }

            return bundle;
        }

        public async Task<GwMonitorState> SetMonitorGroupsAsync(GwMonitorGroupMask mask, bool enabled, byte traceMask = 0, CancellationToken ct = default)
        {
            byte[] req = new byte[4];
            WriteU16(req, 0, (ushort)mask);
            req[2] = (byte)(enabled ? 1 : 0);
            req[3] = traceMask;
            await _transport.ExecuteCommandAsync(GwcpCommand.SetMonitor, req, ct: ct);
            byte[] stateBytes = await _transport.ExecuteCommandAsync(GwcpCommand.GetMonitor, null, ct: ct);
            return GatewayDiagnosticsCodec.ParseMonitorState(stateBytes);
        }

        public async Task ResetMonitorGroupsAsync(GwMonitorGroupMask mask, CancellationToken ct = default)
        {
            byte[] req = new byte[2];
            WriteU16(req, 0, (ushort)mask);
            await _transport.ExecuteCommandAsync(GwcpCommand.ResetMonitor, req, ct: ct);
        }

        /// <summary>
        /// Đọc trực tiếp từng ô địa chỉ ảo (Virtual Memory RAM) trên ESP32 qua USB GWCP
        /// bằng lệnh 0x34 WATCH_SUBSCRIBE (source=6 Memory) + 0x36 GET_WATCH + 0x35 WATCH_UNSUBSCRIBE.
        /// Không cần kết nối Ethernet W5500.
        /// </summary>
        public async Task<IReadOnlyList<GwWatchReadResult>> ReadVirtualMemoryAsync(
            IReadOnlyList<GwVirtualMemorySlot> slots,
            CancellationToken ct = default)
        {
            if (slots == null || slots.Count == 0) return Array.Empty<GwWatchReadResult>();

            const ushort watchId = 0x7F00;
            const uint watchPeriodMs = 10000;
            var results = new List<GwWatchReadResult>(slots.Count);
            byte[] subReq = new byte[14];
            byte[] idReq = new byte[2];
            WriteU16(subReq, 0, watchId);
            WriteU16(idReq, 0, watchId);
            subReq[2] = (byte)GwWatchSource.Memory;
            WriteU32(subReq, 10, watchPeriodMs);

            bool subscribed = false;
            try
            {
                foreach (var slot in slots)
                {
                    subReq[3] = (byte)(slot.IsBit ? GwWatchValueType.Boolean : GwWatchValueType.U16);
                    WriteU16(subReq, 4, slot.MemoryId);
                    WriteU16(subReq, 6, slot.AreaId);
                    WriteU16(subReq, 8, slot.LogicalAddress);

                    byte[] raw;
                    try
                    {
                        await _transport.ExecuteCommandAsync(GwcpCommand.WatchSubscribe, subReq, ct: ct);
                        subscribed = true;
                        raw = await _transport.ExecuteCommandAsync(GwcpCommand.GetWatch, idReq, ct: ct);
                    }
                    catch (TimeoutException)
                    {
                        // Retry 1 lần nếu UART0 57600 bps vừa chen hàng với gói 0x70/0x37.
                        await _transport.ExecuteCommandAsync(GwcpCommand.WatchSubscribe, subReq, ct: ct);
                        subscribed = true;
                        raw = await _transport.ExecuteCommandAsync(GwcpCommand.GetWatch, idReq, ct: ct);
                    }
                    results.Add(GatewayDiagnosticsCodec.ParseWatchRead(raw));
                }
            }
            finally
            {
                if (subscribed)
                {
                    try
                    {
                        await _transport.ExecuteCommandAsync(GwcpCommand.WatchUnsubscribe, idReq, ct: CancellationToken.None);
                    }
                    catch
                    {
                        // Best-effort dọn slot Watch trên ESP32 nếu cổng UART đã đóng hoặc đang reboot.
                    }
                }
            }

            return results;
        }

        private async Task<List<GwReportRecord>> ReadReportGroupAllAsync(byte group, CancellationToken ct)
        {
            var records = new List<GwReportRecord>();
            ushort offset = 0;
            ushort total = ushort.MaxValue;
            const byte maxPerPage = 12;

            while (offset < total)
            {
                byte[] req = new byte[] { group, (byte)(offset & 0xFF), (byte)(offset >> 8), maxPerPage };
                byte[] body = await _transport.ExecuteCommandAsync(GwcpCommand.GetReport, req, ct: ct);
                var page = GatewayDiagnosticsCodec.ParseReportPage(body, out total, out ushort respOffset, out byte count);
                if (respOffset != offset) break;
                records.AddRange(page);
                if (count == 0) break;
                offset = (ushort)(offset + count);
            }

            return records;
        }

        private async Task<List<GwTraceEntry>> ReadTraceAllAsync(byte category, CancellationToken ct)
        {
            var list = new List<GwTraceEntry>();
            ushort offset = 0;
            ushort totalCount = ushort.MaxValue;
            const byte maxPerPage = 10;

            while (offset < totalCount)
            {
                byte[] req = new byte[] { category, (byte)(offset & 0xFF), (byte)(offset >> 8), maxPerPage };
                byte[] body = await _transport.ExecuteCommandAsync(GwcpCommand.GetTrace, req, ct: ct);
                var page = GatewayDiagnosticsCodec.ParseTracePage(body);
                totalCount = page.TotalCount;
                list.AddRange(page.Entries);
                if (page.Entries.Count == 0) break;
                offset = (ushort)(offset + page.Entries.Count);
            }

            return list;
        }

        private static void WriteU16(byte[] b, int off, ushort v)
        {
            b[off] = (byte)(v & 0xFF);
            b[off + 1] = (byte)(v >> 8);
        }

        private static void WriteU32(byte[] b, int off, uint v)
        {
            b[off] = (byte)(v & 0xFF);
            b[off + 1] = (byte)((v >> 8) & 0xFF);
            b[off + 2] = (byte)((v >> 16) & 0xFF);
            b[off + 3] = (byte)((v >> 24) & 0xFF);
        }
    }
}
