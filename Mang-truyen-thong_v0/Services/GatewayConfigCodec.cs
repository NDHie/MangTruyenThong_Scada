using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Bộ mã hóa / giải mã nhị phân GWCF V1 (11 sections) và V2 (12 sections + RuntimePolicy + Poll policy_flags),
    /// khớp byte-for-byte với ConfigCodec.cpp trên ESP32 Gateway G7.2-C / G7.3.
    /// Header 16 byte: "GWCF" | u16 version (1|2) | u16 flags=0 | u32 payloadLen | u32 crc32(payload).
    /// </summary>
    public static class GatewayConfigCodec
    {
        public const ushort Version1 = 1;
        public const ushort Version2 = 2;
        public const ushort Version = Version1;
        public const int HeaderSize = 16;
        public const int MaxImageBytes = 4096;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("GWCF");

        private enum SectionKind : byte
        {
            Port = 1,
            Endpoint = 2,
            Device = 3,
            Descriptor = 4,
            Area = 5,
            Slave = 6,
            Route = 7,
            Address = 8,
            Rule = 9,
            Group = 10,
            Poll = 11,
            RuntimePolicy = 12
        }

        public static uint ComputeCrc32(ReadOnlySpan<byte> data)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < data.Length; i++)
            {
                crc ^= data[i];
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1);
                }
            }
            return crc ^ 0xFFFFFFFFu;
        }

        public static uint ComputeCrc32(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < header.Length; i++)
            {
                crc ^= header[i];
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1);
                }
            }
            for (int i = 0; i < payload.Length; i++)
            {
                crc ^= payload[i];
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1);
                }
            }
            return crc ^ 0xFFFFFFFFu;
        }

        public static IReadOnlyList<string> ValidateDocument(GwConfigurationDocument doc)
        {
            var errors = new List<string>();
            if (doc == null)
            {
                errors.Add("Tài liệu cấu hình trống.");
                return errors;
            }
            if (doc.FormatVersion != Version1 && doc.FormatVersion != Version2)
                errors.Add($"Phiên bản GWCF không hợp lệ: {doc.FormatVersion} (chỉ hỗ trợ 1 hoặc 2).");

            foreach (var p in doc.Ports)
            {
                if (p.Type == GwPortType.Rs485)
                {
                    if (p.Baud < 1200 || p.Baud > 115200)
                        errors.Add($"RS-485 Port {p.PortId}: baud {p.Baud} ngoài dải 1200–115200.");
                    if (p.Parity > 2)
                        errors.Add($"RS-485 Port {p.PortId}: Parity={p.Parity} không hợp lệ (chỉ 0/1/2).");
                    if (p.StopBits != 1 && p.StopBits != 2)
                        errors.Add($"RS-485 Port {p.PortId}: StopBits={p.StopBits} không hợp lệ (chỉ 1 hoặc 2).");
                }
            }
            foreach (var ep in doc.Endpoints)
            {
                if (ep.ProtocolRole == GwProtocolRole.ModbusTcpServer)
                {
                    if (ep.TcpListenPort == 0)
                        errors.Add($"TCP Server Endpoint {ep.ConfigId}: TcpListenPort phải > 0.");
                    if (ep.TcpMaxClients < 1 || ep.TcpMaxClients > 4)
                        errors.Add($"TCP Server Endpoint {ep.ConfigId}: TcpMaxClients={ep.TcpMaxClients} ngoài dải runtime 1–4.");
                }
                if (ep.ProtocolRole == GwProtocolRole.ModbusRtuMaster)
                {
                    if (ep.RtuResponseTimeoutMs == 0)
                        errors.Add($"RTU Master Endpoint {ep.ConfigId}: Timeout phải > 0 ms.");
                    if (ep.RtuRetryLimit > 10)
                        errors.Add($"RTU Master Endpoint {ep.ConfigId}: RtuRetryLimit={ep.RtuRetryLimit} vượt quá 10.");
                }
            }

            int totalPoolBytes = 0;
            foreach (var a in doc.Areas)
            {
                int bytes = (a.Type == GwAreaType.Coil || a.Type == GwAreaType.DiscreteInput)
                    ? (a.Count + 7) / 8
                    : a.Count * 2;
                totalPoolBytes += bytes;
            }
            if (totalPoolBytes > 4096)
                errors.Add($"Tổng dung lượng Virtual Memory ({totalPoolBytes} byte) vượt giới hạn 4096 byte.");

            foreach (var rt in doc.Routes)
            {
                var slave = doc.Slaves.Find(s => s.EntryId == rt.RtuSlaveEntryId);
                if (slave == null || slave.Enabled == 0)
                    errors.Add($"Route Unit {rt.TcpUnitId}: trỏ vào SlaveEntry {rt.RtuSlaveEntryId} chưa bật hoặc không tồn tại.");
            }

            for (int i = 0; i < doc.Polls.Count; i++)
            {
                var poll = doc.Polls[i];
                if (poll.PeriodMs == 0)
                    errors.Add($"PollingItem {poll.ItemId}: chu kỳ ms phải > 0.");
                var slave = doc.Slaves.Find(s => s.EntryId == poll.RtuSlaveEntryId);
                if (slave == null || slave.Enabled == 0)
                    errors.Add($"PollingItem {poll.ItemId}: SlaveEntry {poll.RtuSlaveEntryId} chưa bật.");
                else
                {
                    GwAreaType expectedType = GatewayConfigJsonStore.AreaTypeFromFc(poll.FunctionCode);
                    bool mapped = doc.AddressMaps.Exists(m =>
                        m.MemoryId == slave.MemoryId &&
                        m.AreaType == expectedType &&
                        (m.AccessFlags & GwAccessFlags.Read) != 0 &&
                        poll.DeviceStart >= m.ProtocolStart &&
                        poll.DeviceStart + poll.Count <= m.ProtocolStart + m.Count &&
                        m.LogicalStart + (poll.DeviceStart - m.ProtocolStart) == poll.LogicalStart);
                    if (!mapped)
                        errors.Add($"PollingItem {poll.ItemId}: thiếu AddressMap có quyền Read khớp dải 0x{poll.DeviceStart:X4} (qty={poll.Count}) -> Logical {poll.LogicalStart}.");
                }

                if (poll.Enabled != 0)
                {
                    for (int j = 0; j < i; j++)
                    {
                        var other = doc.Polls[j];
                        if (other.Enabled != 0 &&
                            other.RtuSlaveEntryId == poll.RtuSlaveEntryId &&
                            other.FunctionCode == poll.FunctionCode &&
                            (poll.PolicyFlags != 0 || other.PolicyFlags != 0) &&
                            poll.DeviceStart < other.DeviceStart + other.Count &&
                            other.DeviceStart < poll.DeviceStart + poll.Count)
                        {
                            errors.Add($"PollingItem {poll.ItemId} và {other.ItemId}: chồng lấn địa chỉ khi có InitOnly/NoBatch.");
                        }
                    }
                }
            }
            if (doc.FormatVersion == Version2)
            {
                var pol = doc.RuntimePolicy ?? new GwRuntimePolicy();
                if (pol.MaxConsecutiveWrites < 1 || pol.MaxConsecutiveWrites > 32)
                    errors.Add($"RuntimePolicy: MaxConsecutiveWrites={pol.MaxConsecutiveWrites} phải trong 1–32.");
                if (pol.MaxReadWaitMs < 1 || pol.MaxReadWaitMs > 60000)
                    errors.Add($"RuntimePolicy: MaxReadWaitMs={pol.MaxReadWaitMs} phải trong 1–60000 ms.");
                if (pol.TcpIdleTimeoutMs < 1000 || pol.TcpIdleTimeoutMs > 600000)
                    errors.Add($"RuntimePolicy: TcpIdleTimeoutMs={pol.TcpIdleTimeoutMs} phải trong 1000–600000 ms.");
                foreach (var poll in doc.Polls)
                {
                    if (((byte)poll.PolicyFlags & ~0x03) != 0)
                        errors.Add($"PollingItem {poll.ItemId}: PolicyFlags có bit dự phòng khác 0 (0x{(byte)poll.PolicyFlags:X2}).");
                }
            }
            return errors;
        }

        public static byte[] Encode(GwConfigurationDocument doc)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            ushort ver = doc.FormatVersion == Version2 ? Version2 : Version1;
            bool isV2 = ver == Version2;

            using var payloadMs = new MemoryStream();
            using var pw = new BinaryWriter(payloadMs, Encoding.ASCII, leaveOpen: true);

            WriteSection(pw, SectionKind.Port, doc.Ports, WritePort);
            WriteSection(pw, SectionKind.Endpoint, doc.Endpoints, WriteEndpoint);
            WriteSection(pw, SectionKind.Device, doc.Devices, WriteDevice);
            WriteSection(pw, SectionKind.Descriptor, doc.DescriptorMemoryIds, (w, id) => w.Write(id));
            WriteSection(pw, SectionKind.Area, doc.Areas, WriteArea);
            WriteSection(pw, SectionKind.Slave, doc.Slaves, WriteSlave);
            WriteSection(pw, SectionKind.Route, doc.Routes, WriteRoute);
            WriteSection(pw, SectionKind.Address, doc.AddressMaps, WriteAddress);
            WriteSection(pw, SectionKind.Rule, doc.Rules, WriteRule);
            WriteSection(pw, SectionKind.Group, doc.Groups, WriteGroup);
            WriteSection(pw, SectionKind.Poll, doc.Polls, (w, p) => WritePoll(w, p, isV2));
            if (isV2)
            {
                var policyList = new[] { doc.RuntimePolicy ?? new GwRuntimePolicy() };
                WriteSection(pw, SectionKind.RuntimePolicy, policyList, WriteRuntimePolicy);
            }

            pw.Flush();
            byte[] payload = payloadMs.ToArray();
            if (HeaderSize + payload.Length > MaxImageBytes)
                throw new InvalidOperationException($"Ảnh GWCF vượt giới hạn {MaxImageBytes} byte ({HeaderSize + payload.Length} byte).");

            uint crc = ComputeCrc32(payload);
            byte[] image = new byte[HeaderSize + payload.Length];
            Buffer.BlockCopy(Magic, 0, image, 0, 4);
            WriteU16LE(image, 4, ver);
            WriteU16LE(image, 6, 0);
            WriteU32LE(image, 8, (uint)payload.Length);
            WriteU32LE(image, 12, crc);
            Buffer.BlockCopy(payload, 0, image, HeaderSize, payload.Length);
            return image;
        }

        public static GwConfigurationDocument Decode(byte[] image)
        {
            if (image == null) throw new ArgumentNullException(nameof(image));
            if (image.Length < HeaderSize) throw new InvalidDataException("Ảnh GWCF quá ngắn.");
            if (image.Length > MaxImageBytes) throw new InvalidDataException("Ảnh GWCF vượt quá 4096 byte.");
            if (image[0] != 'G' || image[1] != 'W' || image[2] != 'C' || image[3] != 'F')
                throw new InvalidDataException("Sai magic GWCF.");

            ushort version = ReadU16LE(image, 4);
            ushort flags = ReadU16LE(image, 6);
            uint payloadLen = ReadU32LE(image, 8);
            uint expectedCrc = ReadU32LE(image, 12);

            if (version != Version1 && version != Version2)
                throw new InvalidDataException($"Không hỗ trợ GWCF version {version}.");
            if (flags != 0) throw new InvalidDataException($"Flags không hợp lệ: 0x{flags:X4}.");
            if (payloadLen != image.Length - HeaderSize) throw new InvalidDataException("Độ dài payload GWCF không khớp.");

            uint actualCrc = ComputeCrc32(image.AsSpan(HeaderSize, (int)payloadLen));
            if (actualCrc != expectedCrc)
                throw new InvalidDataException($"Sai CRC32 GWCF (tính 0x{actualCrc:X8} != 0x{expectedCrc:X8}).");

            bool isV2 = version == Version2;
            byte maxSection = isV2 ? (byte)12 : (byte)11;
            var doc = new GwConfigurationDocument { FormatVersion = version };
            using var ms = new MemoryStream(image, HeaderSize, (int)payloadLen, writable: false);
            using var br = new BinaryReader(ms, Encoding.ASCII);

            byte expectedSection = 1;
            while (ms.Position < ms.Length)
            {
                byte kind = br.ReadByte();
                byte count = br.ReadByte();
                ushort byteLen = br.ReadUInt16();

                if (kind != expectedSection || kind < 1 || kind > maxSection)
                    throw new InvalidDataException($"Thứ tự section GWCF không hợp lệ: nhận {kind}, kỳ vọng {expectedSection}.");
                if (ms.Position + byteLen > ms.Length)
                    throw new InvalidDataException($"Section {kind} vượt quá kích thước payload.");

                if (isV2 && kind == (byte)SectionKind.RuntimePolicy && count != 1)
                    throw new InvalidDataException($"Section 12 (RuntimePolicy) bắt buộc count=1, nhận count={count}.");

                long secEnd = ms.Position + byteLen;
                for (int i = 0; i < count; i++)
                {
                    switch ((SectionKind)kind)
                    {
                        case SectionKind.Port: doc.Ports.Add(ReadPort(br)); break;
                        case SectionKind.Endpoint: doc.Endpoints.Add(ReadEndpoint(br)); break;
                        case SectionKind.Device: doc.Devices.Add(ReadDevice(br)); break;
                        case SectionKind.Descriptor: doc.DescriptorMemoryIds.Add(br.ReadByte()); break;
                        case SectionKind.Area: doc.Areas.Add(ReadArea(br)); break;
                        case SectionKind.Slave: doc.Slaves.Add(ReadSlave(br)); break;
                        case SectionKind.Route: doc.Routes.Add(ReadRoute(br)); break;
                        case SectionKind.Address: doc.AddressMaps.Add(ReadAddress(br)); break;
                        case SectionKind.Rule: doc.Rules.Add(ReadRule(br)); break;
                        case SectionKind.Group: doc.Groups.Add(ReadGroup(br)); break;
                        case SectionKind.Poll: doc.Polls.Add(ReadPoll(br, isV2)); break;
                        case SectionKind.RuntimePolicy: doc.RuntimePolicy = ReadRuntimePolicy(br); break;
                    }
                }
                if (ms.Position != secEnd)
                    throw new InvalidDataException($"Section {kind} dư/thiếu byte (pos={ms.Position}, end={secEnd}).");

                expectedSection++;
            }

            if (expectedSection != maxSection + 1)
                throw new InvalidDataException($"Thiếu section trong ảnh GWCF V{version} (phải đủ {maxSection} section).");

            return doc;
        }

        private static void WriteSection<T>(BinaryWriter parent, SectionKind kind, IReadOnlyList<T> items, Action<BinaryWriter, T> writeItem)
        {
            if (items.Count > byte.MaxValue)
                throw new InvalidOperationException($"Section {kind} vượt quá 255 bản ghi.");

            using var secMs = new MemoryStream();
            using var sw = new BinaryWriter(secMs, Encoding.ASCII, leaveOpen: true);
            foreach (var item in items)
            {
                writeItem(sw, item);
            }
            sw.Flush();
            byte[] secBytes = secMs.ToArray();

            parent.Write((byte)kind);
            parent.Write((byte)items.Count);
            parent.Write((ushort)secBytes.Length);
            parent.Write(secBytes);
        }

        private static void WritePort(BinaryWriter w, GwPhysicalPortConfig p)
        {
            w.Write(p.PortId);
            w.Write((byte)p.Type);
            if (p.Type == GwPortType.Rs485)
            {
                w.Write(p.Baud);
                w.Write(p.DataBits);
                w.Write(p.Parity);
                w.Write(p.StopBits);
            }
            else if (p.Type == GwPortType.Ethernet)
            {
                w.Write(p.Dhcp);
                WriteFixedBytes(w, p.Mac, 6);
                WriteFixedBytes(w, p.Ip, 4);
                WriteFixedBytes(w, p.Subnet, 4);
                WriteFixedBytes(w, p.Gateway, 4);
            }
            else
            {
                throw new InvalidDataException($"PortType không hợp lệ: {p.Type}");
            }
        }

        private static GwPhysicalPortConfig ReadPort(BinaryReader r)
        {
            var p = new GwPhysicalPortConfig
            {
                PortId = r.ReadByte(),
                Type = (GwPortType)r.ReadByte()
            };
            if (p.Type == GwPortType.Rs485)
            {
                p.Baud = r.ReadUInt32();
                p.DataBits = r.ReadByte();
                p.Parity = r.ReadByte();
                p.StopBits = r.ReadByte();
            }
            else if (p.Type == GwPortType.Ethernet)
            {
                p.Dhcp = r.ReadByte();
                p.Mac = r.ReadBytes(6);
                p.Ip = r.ReadBytes(4);
                p.Subnet = r.ReadBytes(4);
                p.Gateway = r.ReadBytes(4);
            }
            else
            {
                throw new InvalidDataException($"PortType không hợp lệ: {p.Type}");
            }
            return p;
        }

        private static void WriteEndpoint(BinaryWriter w, GwEndpointConfig e)
        {
            w.Write(e.ConfigId);
            w.Write((byte)e.ProtocolRole);
            w.Write(e.PortId);
            switch (e.ProtocolRole)
            {
                case GwProtocolRole.ModbusRtuMaster:
                    w.Write(e.RtuResponseTimeoutMs);
                    w.Write(e.RtuRetryLimit);
                    break;
                case GwProtocolRole.ModbusRtuSlave:
                    w.Write(e.RtuSlaveId);
                    break;
                case GwProtocolRole.ModbusTcpServer:
                    w.Write(e.TcpListenPort);
                    w.Write(e.TcpMaxClients);
                    break;
                case GwProtocolRole.ModbusTcpClient:
                    WriteFixedBytes(w, e.TcpClientHostIp, 4);
                    w.Write(e.TcpClientPort);
                    w.Write(e.TcpClientConnectTimeoutMs);
                    break;
                default:
                    throw new InvalidDataException($"ProtocolRole không hỗ trợ: {e.ProtocolRole}");
            }
        }

        private static GwEndpointConfig ReadEndpoint(BinaryReader r)
        {
            var e = new GwEndpointConfig
            {
                ConfigId = r.ReadByte(),
                ProtocolRole = (GwProtocolRole)r.ReadByte(),
                PortId = r.ReadByte()
            };
            switch (e.ProtocolRole)
            {
                case GwProtocolRole.ModbusRtuMaster:
                    e.RtuResponseTimeoutMs = r.ReadUInt16();
                    e.RtuRetryLimit = r.ReadByte();
                    break;
                case GwProtocolRole.ModbusRtuSlave:
                    e.RtuSlaveId = r.ReadByte();
                    break;
                case GwProtocolRole.ModbusTcpServer:
                    e.TcpListenPort = r.ReadUInt16();
                    e.TcpMaxClients = r.ReadByte();
                    break;
                case GwProtocolRole.ModbusTcpClient:
                    e.TcpClientHostIp = r.ReadBytes(4);
                    e.TcpClientPort = r.ReadUInt16();
                    e.TcpClientConnectTimeoutMs = r.ReadUInt16();
                    break;
                default:
                    throw new InvalidDataException($"ProtocolRole không hỗ trợ: {e.ProtocolRole}");
            }
            return e;
        }

        private static void WriteDevice(BinaryWriter w, GwVirtualDevice d)
        {
            w.Write(d.DeviceId);
            w.Write((byte)d.ProtocolRole);
            w.Write(d.PortId);
            w.Write(d.ConfigId);
            w.Write(d.MemoryId);
        }

        private static GwVirtualDevice ReadDevice(BinaryReader r) => new()
        {
            DeviceId = r.ReadByte(),
            ProtocolRole = (GwProtocolRole)r.ReadByte(),
            PortId = r.ReadByte(),
            ConfigId = r.ReadByte(),
            MemoryId = r.ReadByte()
        };

        private static void WriteArea(BinaryWriter w, GwMemoryArea a)
        {
            w.Write(a.AreaId);
            w.Write(a.MemoryId);
            w.Write((byte)a.Type);
            w.Write(a.LogicalStart);
            w.Write(a.Count);
        }

        private static GwMemoryArea ReadArea(BinaryReader r) => new()
        {
            AreaId = r.ReadByte(),
            MemoryId = r.ReadByte(),
            Type = (GwAreaType)r.ReadByte(),
            LogicalStart = r.ReadUInt16(),
            Count = r.ReadUInt16()
        };

        private static void WriteSlave(BinaryWriter w, GwRtuSlaveEntry s)
        {
            w.Write(s.EntryId);
            w.Write(s.RtuMasterDeviceId);
            w.Write(s.SlaveId);
            w.Write(s.MemoryId);
            w.Write(s.Enabled);
        }

        private static GwRtuSlaveEntry ReadSlave(BinaryReader r) => new()
        {
            EntryId = r.ReadByte(),
            RtuMasterDeviceId = r.ReadByte(),
            SlaveId = r.ReadByte(),
            MemoryId = r.ReadByte(),
            Enabled = r.ReadByte()
        };

        private static void WriteRoute(BinaryWriter w, GwGatewayRoute rt)
        {
            w.Write(rt.TcpServerDeviceId);
            w.Write(rt.TcpUnitId);
            w.Write(rt.RtuMasterDeviceId);
            w.Write(rt.RtuSlaveEntryId);
        }

        private static GwGatewayRoute ReadRoute(BinaryReader r) => new()
        {
            TcpServerDeviceId = r.ReadByte(),
            TcpUnitId = r.ReadByte(),
            RtuMasterDeviceId = r.ReadByte(),
            RtuSlaveEntryId = r.ReadByte()
        };

        private static void WriteAddress(BinaryWriter w, GwProtocolAddressMap m)
        {
            w.Write(m.MapId);
            w.Write(m.MemoryId);
            w.Write(m.AreaId);
            w.Write((byte)m.AreaType);
            w.Write(m.ProtocolStart);
            w.Write(m.LogicalStart);
            w.Write(m.Count);
            w.Write((byte)m.AccessFlags);
        }

        private static GwProtocolAddressMap ReadAddress(BinaryReader r) => new()
        {
            MapId = r.ReadByte(),
            MemoryId = r.ReadByte(),
            AreaId = r.ReadByte(),
            AreaType = (GwAreaType)r.ReadByte(),
            ProtocolStart = r.ReadUInt16(),
            LogicalStart = r.ReadUInt16(),
            Count = r.ReadUInt16(),
            AccessFlags = (GwAccessFlags)r.ReadByte()
        };

        private static void WriteRule(BinaryWriter w, GwMappingRule rule)
        {
            w.Write(rule.RuleId);
            w.Write(rule.SourceMemoryId);
            w.Write(rule.SourceAreaId);
            w.Write(rule.SourceStart);
            w.Write(rule.TargetMemoryId);
            w.Write(rule.TargetAreaId);
            w.Write(rule.TargetStart);
            w.Write(rule.Count);
            w.Write((byte)rule.Mode);
        }

        private static GwMappingRule ReadRule(BinaryReader r) => new()
        {
            RuleId = r.ReadByte(),
            SourceMemoryId = r.ReadByte(),
            SourceAreaId = r.ReadByte(),
            SourceStart = r.ReadUInt16(),
            TargetMemoryId = r.ReadByte(),
            TargetAreaId = r.ReadByte(),
            TargetStart = r.ReadUInt16(),
            Count = r.ReadUInt16(),
            Mode = (GwMappingMode)r.ReadByte()
        };

        private static void WriteGroup(BinaryWriter w, GwMappingGroup g)
        {
            w.Write(g.GroupId);
            w.Write(g.PeriodMs);
            w.Write(g.FirstRuleIndex);
            w.Write(g.RuleCount);
        }

        private static GwMappingGroup ReadGroup(BinaryReader r) => new()
        {
            GroupId = r.ReadByte(),
            PeriodMs = r.ReadUInt16(),
            FirstRuleIndex = r.ReadUInt16(),
            RuleCount = r.ReadUInt16()
        };

        private static void WritePoll(BinaryWriter w, GwPollingItem p, bool isV2)
        {
            w.Write(p.ItemId);
            w.Write(p.RtuMasterDeviceId);
            w.Write(p.RtuSlaveEntryId);
            w.Write(p.FunctionCode);
            w.Write(p.MemoryAreaId);
            w.Write(p.DeviceStart);
            w.Write(p.LogicalStart);
            w.Write(p.Count);
            w.Write(p.PeriodMs);
            w.Write(p.Enabled);
            if (isV2)
            {
                w.Write((byte)p.PolicyFlags);
            }
        }

        private static GwPollingItem ReadPoll(BinaryReader r, bool isV2) => new()
        {
            ItemId = r.ReadByte(),
            RtuMasterDeviceId = r.ReadByte(),
            RtuSlaveEntryId = r.ReadByte(),
            FunctionCode = r.ReadByte(),
            MemoryAreaId = r.ReadByte(),
            DeviceStart = r.ReadUInt16(),
            LogicalStart = r.ReadUInt16(),
            Count = r.ReadUInt16(),
            PeriodMs = r.ReadUInt16(),
            Enabled = r.ReadByte(),
            PolicyFlags = isV2 ? (GwPollPolicyFlags)r.ReadByte() : GwPollPolicyFlags.None
        };

        private static void WriteRuntimePolicy(BinaryWriter w, GwRuntimePolicy pol)
        {
            w.Write((byte)pol.PollingMode);
            w.Write(pol.MaxConsecutiveWrites);
            w.Write(pol.MaxReadWaitMs);
            w.Write(pol.TcpIdleTimeoutMs);
        }

        private static GwRuntimePolicy ReadRuntimePolicy(BinaryReader r) => new()
        {
            PollingMode = (GwPollingMode)r.ReadByte(),
            MaxConsecutiveWrites = r.ReadByte(),
            MaxReadWaitMs = r.ReadUInt16(),
            TcpIdleTimeoutMs = r.ReadUInt32()
        };

        private static void WriteFixedBytes(BinaryWriter w, byte[] bytes, int expectedLen)
        {
            for (int i = 0; i < expectedLen; i++)
            {
                w.Write(i < bytes.Length ? bytes[i] : (byte)0);
            }
        }

        private static void WriteU16LE(byte[] buf, int offset, ushort val)
        {
            buf[offset] = (byte)(val & 0xFF);
            buf[offset + 1] = (byte)(val >> 8);
        }

        private static void WriteU32LE(byte[] buf, int offset, uint val)
        {
            buf[offset] = (byte)(val & 0xFF);
            buf[offset + 1] = (byte)((val >> 8) & 0xFF);
            buf[offset + 2] = (byte)((val >> 16) & 0xFF);
            buf[offset + 3] = (byte)((val >> 24) & 0xFF);
        }

        private static ushort ReadU16LE(byte[] buf, int offset) =>
            (ushort)(buf[offset] | (buf[offset + 1] << 8));

        private static uint ReadU32LE(byte[] buf, int offset) =>
            (uint)(buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24));
    }

    /// <summary>
    /// Bộ đóng gói / tách khung truyền tải GWCP V1 (không phụ thuộc SerialPort để dùng chung cho test).
    /// </summary>
    public static class GwcpFrameCodec
    {
        public const int HeaderSize = 16;
        public const int MaxPayloadBytes = 192;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("GWCP");

        public static byte[] BuildFrame(byte command, ushort sequence, ReadOnlySpan<byte> payload, ushort flags = 0)
        {
            if (payload.Length > MaxPayloadBytes)
                throw new ArgumentOutOfRangeException(nameof(payload), $"Payload vượt quá {MaxPayloadBytes} byte.");

            byte[] frame = new byte[HeaderSize + payload.Length];
            Buffer.BlockCopy(Magic, 0, frame, 0, 4);
            frame[4] = 1;
            frame[5] = command;
            frame[6] = (byte)(sequence & 0xFF);
            frame[7] = (byte)(sequence >> 8);
            frame[8] = (byte)(payload.Length & 0xFF);
            frame[9] = (byte)(payload.Length >> 8);
            frame[10] = (byte)(flags & 0xFF);
            frame[11] = (byte)(flags >> 8);

            if (!payload.IsEmpty)
            {
                payload.CopyTo(frame.AsSpan(HeaderSize));
            }

            uint crc = GatewayConfigCodec.ComputeCrc32(frame.AsSpan(0, 12), frame.AsSpan(HeaderSize, payload.Length));
            frame[12] = (byte)(crc & 0xFF);
            frame[13] = (byte)((crc >> 8) & 0xFF);
            frame[14] = (byte)((crc >> 16) & 0xFF);
            frame[15] = (byte)((crc >> 24) & 0xFF);
            return frame;
        }

        public static bool TryExtractFrame(List<byte> buffer, out byte command, out ushort sequence, out byte[] payload)
        {
            command = 0;
            sequence = 0;
            payload = Array.Empty<byte>();

            while (buffer.Count >= HeaderSize)
            {
                int magicIdx = -1;
                for (int i = 0; i <= buffer.Count - 4; i++)
                {
                    if (buffer[i] == (byte)'G' && buffer[i + 1] == (byte)'W' &&
                        buffer[i + 2] == (byte)'C' && buffer[i + 3] == (byte)'P')
                    {
                        magicIdx = i;
                        break;
                    }
                }

                if (magicIdx < 0)
                {
                    if (buffer.Count > 3)
                        buffer.RemoveRange(0, buffer.Count - 3);
                    return false;
                }

                if (magicIdx > 0)
                {
                    buffer.RemoveRange(0, magicIdx);
                }

                if (buffer.Count < HeaderSize)
                    return false;

                byte version = buffer[4];
                byte cmd = buffer[5];
                ushort seq = (ushort)(buffer[6] | (buffer[7] << 8));
                ushort len = (ushort)(buffer[8] | (buffer[9] << 8));

                if (version != 1 || len > MaxPayloadBytes)
                {
                    buffer.RemoveAt(0);
                    continue;
                }

                int totalLen = HeaderSize + len;
                if (buffer.Count < totalLen)
                    return false;

                byte[] candidate = buffer.GetRange(0, totalLen).ToArray();
                uint expectedCrc = (uint)(candidate[12] | (candidate[13] << 8) | (candidate[14] << 16) | (candidate[15] << 24));
                uint actualCrc = GatewayConfigCodec.ComputeCrc32(candidate.AsSpan(0, 12), candidate.AsSpan(HeaderSize, len));

                if (actualCrc != expectedCrc)
                {
                    buffer.RemoveAt(0);
                    continue;
                }

                buffer.RemoveRange(0, totalLen);
                command = cmd;
                sequence = seq;
                payload = new byte[len];
                if (len > 0)
                {
                    Buffer.BlockCopy(candidate, HeaderSize, payload, 0, len);
                }
                return true;
            }

            return false;
        }
    }
}
