using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    public sealed class GatewayJsonRoute
    {
        public byte TcpUnitId { get; set; } = 1;
        public byte RtuSlaveId { get; set; } = 1;
        public bool Enabled { get; set; } = true;
    }

    public sealed class GatewayJsonAddressMap
    {
        public byte SlaveEntryId { get; set; } = 1;
        public GwAreaType AreaType { get; set; } = GwAreaType.HoldingRegister;
        public ushort ProtocolStart { get; set; }
        public ushort LogicalStart { get; set; }
        public ushort Count { get; set; } = 4;
        public GwAccessFlags AccessFlags { get; set; } = GwAccessFlags.ReadWrite;
    }

    public sealed class GatewayJsonPoll
    {
        public byte SlaveEntryId { get; set; } = 1;
        public byte FunctionCode { get; set; } = 0x03;
        public ushort DeviceStart { get; set; }
        public ushort LogicalStart { get; set; }
        public ushort Count { get; set; } = 5;
        public ushort PeriodMs { get; set; } = 100;
        public bool AllowBatch { get; set; } = true;
        public bool InitOnly { get; set; }
        public bool Enabled { get; set; } = true;
    }

    /// <summary>
    /// Hồ sơ cấu hình Gateway đọc/ghi dưới dạng JSON dễ đọc &amp; chỉnh sửa động trên PC,
    /// tách biệt với định dạng nhị phân GWCF dùng khi nạp xuống ESP32.
    /// </summary>
    public sealed class GatewayConfigJsonProfile
    {
        public string? Uart0Port { get; set; }
        public int Uart0Baud { get; set; } = 57600;

        public string EthIp { get; set; } = "192.168.3.80";
        public string EthSubnet { get; set; } = "255.255.255.0";
        public string EthGateway { get; set; } = "192.168.3.1";
        public ushort TcpListenPort { get; set; } = 502;
        public byte TcpMaxClients { get; set; } = 2;

        public uint Rs485Baud { get; set; } = 9600;
        public string Rs485Parity { get; set; } = "None";
        public byte Rs485StopBits { get; set; } = 1;
        public ushort RtuTimeoutMs { get; set; } = 500;
        public byte RtuRetryLimit { get; set; } = 2;

        public GwPollingMode PollingMode { get; set; } = GwPollingMode.Adaptive;
        public byte MaxConsecutiveWrites { get; set; } = 3;
        public ushort MaxReadWaitMs { get; set; } = 200;
        public uint TcpIdleTimeoutMs { get; set; } = 10000;

        public List<GatewayJsonRoute> Routes { get; set; } = new();
        public List<GatewayJsonAddressMap> AddressMaps { get; set; } = new();
        public List<GatewayJsonPoll> Polls { get; set; } = new();
    }

    /// <summary>
    /// Lưu/nạp cấu hình Gateway động qua file JSON (%LOCALAPPDATA%\MangTruyenThong\gateway_config.json)
    /// và chuyển đổi hai chiều với <see cref="GwConfigurationDocument"/>.
    /// </summary>
    public static class GatewayConfigJsonStore
    {
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public static string GetDefaultFilePath() => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MangTruyenThong",
            "gateway_config.json");

        // Quy ước firmware ESP32 (ModbusRtuMaster.cpp): 0=None, 1=Even, 2=Odd
        public static string FormatParity(byte parity) => parity switch
        {
            1 => "Even",
            2 => "Odd",
            _ => "None"
        };

        public static byte ParseParity(string? parityText)
        {
            if (string.IsNullOrWhiteSpace(parityText)) return 0;
            string norm = parityText.Trim();
            if (norm.Equals("Even", StringComparison.OrdinalIgnoreCase) || norm == "1") return 1;
            if (norm.Equals("Odd", StringComparison.OrdinalIgnoreCase) || norm == "2") return 2;
            return 0;
        }

        public static GwAreaType AreaTypeFromFc(byte fc) => fc switch
        {
            0x01 or 0x05 or 0x0F => GwAreaType.Coil,
            0x02 => GwAreaType.DiscreteInput,
            0x04 => GwAreaType.InputRegister,
            _ => GwAreaType.HoldingRegister
        };

        public static GatewayConfigJsonProfile FromDocument(
            GwConfigurationDocument doc,
            string? uart0Port = null,
            int uart0Baud = 57600)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            var profile = new GatewayConfigJsonProfile
            {
                Uart0Port = uart0Port,
                Uart0Baud = uart0Baud > 0 ? uart0Baud : 57600
            };

            var eth = doc.Ports.FirstOrDefault(p => p.Type == GwPortType.Ethernet);
            if (eth != null)
            {
                profile.EthIp = eth.IpString;
                profile.EthSubnet = eth.Subnet.Length == 4 ? new IPAddress(eth.Subnet).ToString() : "255.255.255.0";
                profile.EthGateway = eth.Gateway.Length == 4 ? new IPAddress(eth.Gateway).ToString() : "192.168.3.1";
            }

            var rs = doc.Ports.FirstOrDefault(p => p.Type == GwPortType.Rs485);
            if (rs != null)
            {
                profile.Rs485Baud = rs.Baud > 0 ? rs.Baud : 9600;
                profile.Rs485Parity = FormatParity(rs.Parity);
                profile.Rs485StopBits = (byte)(rs.StopBits == 2 ? 2 : 1);
            }

            var tcpEp = doc.Endpoints.FirstOrDefault(e => e.ProtocolRole == GwProtocolRole.ModbusTcpServer);
            if (tcpEp != null)
            {
                profile.TcpListenPort = tcpEp.TcpListenPort;
                profile.TcpMaxClients = Math.Clamp(tcpEp.TcpMaxClients, (byte)1, (byte)4);
            }

            var rtuEp = doc.Endpoints.FirstOrDefault(e => e.ProtocolRole == GwProtocolRole.ModbusRtuMaster);
            if (rtuEp != null)
            {
                profile.RtuTimeoutMs = rtuEp.RtuResponseTimeoutMs;
                profile.RtuRetryLimit = rtuEp.RtuRetryLimit;
            }

            if (doc.RuntimePolicy != null)
            {
                profile.PollingMode = doc.RuntimePolicy.PollingMode;
                profile.MaxConsecutiveWrites = Math.Clamp(doc.RuntimePolicy.MaxConsecutiveWrites, (byte)1, (byte)32);
                profile.MaxReadWaitMs = Math.Clamp(doc.RuntimePolicy.MaxReadWaitMs, (ushort)1, (ushort)60000);
                profile.TcpIdleTimeoutMs = Math.Clamp(doc.RuntimePolicy.TcpIdleTimeoutMs, 1000u, 600000u);
            }

            foreach (var rt in doc.Routes)
            {
                var slave = doc.Slaves.FirstOrDefault(s => s.EntryId == rt.RtuSlaveEntryId);
                profile.Routes.Add(new GatewayJsonRoute
                {
                    TcpUnitId = rt.TcpUnitId,
                    RtuSlaveId = slave?.SlaveId ?? rt.TcpUnitId,
                    Enabled = slave == null || slave.Enabled != 0
                });
            }

            foreach (var m in doc.AddressMaps)
            {
                profile.AddressMaps.Add(new GatewayJsonAddressMap
                {
                    SlaveEntryId = m.MemoryId,
                    AreaType = m.AreaType,
                    ProtocolStart = m.ProtocolStart,
                    LogicalStart = m.LogicalStart,
                    Count = m.Count,
                    AccessFlags = m.AccessFlags
                });
            }

            foreach (var p in doc.Polls)
            {
                profile.Polls.Add(new GatewayJsonPoll
                {
                    SlaveEntryId = p.RtuSlaveEntryId,
                    FunctionCode = p.FunctionCode,
                    DeviceStart = p.DeviceStart,
                    LogicalStart = p.LogicalStart,
                    Count = p.Count,
                    PeriodMs = p.PeriodMs,
                    AllowBatch = (p.PolicyFlags & GwPollPolicyFlags.NoBatch) == 0,
                    InitOnly = (p.PolicyFlags & GwPollPolicyFlags.InitOnly) != 0,
                    Enabled = p.Enabled != 0
                });
            }

            return profile;
        }

        public static GwConfigurationDocument ToDocument(GatewayConfigJsonProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));

            byte clampedClients = Math.Clamp(profile.TcpMaxClients, (byte)1, (byte)4);
            var doc = new GwConfigurationDocument
            {
                FormatVersion = GatewayConfigCodec.Version2,
                RuntimePolicy = new GwRuntimePolicy
                {
                    PollingMode = profile.PollingMode,
                    MaxConsecutiveWrites = Math.Clamp(profile.MaxConsecutiveWrites, (byte)1, (byte)32),
                    MaxReadWaitMs = Math.Clamp(profile.MaxReadWaitMs, (ushort)1, (ushort)60000),
                    TcpIdleTimeoutMs = Math.Clamp(profile.TcpIdleTimeoutMs, 1000u, 600000u)
                }
            };

            doc.Ports.Add(new GwPhysicalPortConfig
            {
                PortId = GwConfigurationDocument.PortEth_1,
                Type = GwPortType.Ethernet,
                Dhcp = 0,
                Mac = new byte[] { 0x02, 0x12, 0x34, 0x56, 0x78, 0x9A },
                Ip = ParseIpv4(profile.EthIp, new byte[] { 192, 168, 3, 80 }),
                Subnet = ParseIpv4(profile.EthSubnet, new byte[] { 255, 255, 255, 0 }),
                Gateway = ParseIpv4(profile.EthGateway, new byte[] { 192, 168, 3, 1 })
            });

            doc.Ports.Add(new GwPhysicalPortConfig
            {
                PortId = GwConfigurationDocument.PortRs485_1,
                Type = GwPortType.Rs485,
                Baud = profile.Rs485Baud > 0 ? profile.Rs485Baud : 9600,
                DataBits = 8,
                Parity = ParseParity(profile.Rs485Parity),
                StopBits = (byte)(profile.Rs485StopBits == 2 ? 2 : 1)
            });

            doc.Endpoints.Add(new GwEndpointConfig
            {
                ConfigId = 1,
                ProtocolRole = GwProtocolRole.ModbusTcpServer,
                PortId = GwConfigurationDocument.PortEth_1,
                TcpListenPort = profile.TcpListenPort,
                TcpMaxClients = clampedClients
            });

            doc.Endpoints.Add(new GwEndpointConfig
            {
                ConfigId = 2,
                ProtocolRole = GwProtocolRole.ModbusRtuMaster,
                PortId = GwConfigurationDocument.PortRs485_1,
                RtuResponseTimeoutMs = profile.RtuTimeoutMs,
                RtuRetryLimit = profile.RtuRetryLimit
            });

            doc.Devices.Add(new GwVirtualDevice
            {
                DeviceId = 1,
                ProtocolRole = GwProtocolRole.ModbusTcpServer,
                PortId = GwConfigurationDocument.PortEth_1,
                ConfigId = 1,
                MemoryId = 0
            });

            doc.Devices.Add(new GwVirtualDevice
            {
                DeviceId = 2,
                ProtocolRole = GwProtocolRole.ModbusRtuMaster,
                PortId = GwConfigurationDocument.PortRs485_1,
                ConfigId = 2,
                MemoryId = 0
            });

            var routes = profile.Routes ?? new List<GatewayJsonRoute>();
            var maps = profile.AddressMaps ?? new List<GatewayJsonAddressMap>();
            var polls = profile.Polls ?? new List<GatewayJsonPoll>();

            var areaLookup = new Dictionary<(byte MemoryId, GwAreaType Type), byte>();
            var nextAreaIdByMemory = new Dictionary<byte, byte>();

            var enabledEntryIds = new HashSet<byte>();
            for (int i = 0; i < routes.Count; i++)
            {
                byte entryId = (byte)(i + 1);
                var r = routes[i];

                doc.DescriptorMemoryIds.Add(entryId);
                doc.Slaves.Add(new GwRtuSlaveEntry
                {
                    EntryId = entryId,
                    RtuMasterDeviceId = 2,
                    SlaveId = r.RtuSlaveId,
                    MemoryId = entryId,
                    Enabled = (byte)(r.Enabled ? 1 : 0)
                });
                // Firmware ConfigManager từ chối Route/Poll trỏ vào SlaveEntry bị disable
                if (r.Enabled)
                {
                    enabledEntryIds.Add(entryId);
                    doc.Routes.Add(new GwGatewayRoute
                    {
                        TcpServerDeviceId = 1,
                        TcpUnitId = r.TcpUnitId,
                        RtuMasterDeviceId = 2,
                        RtuSlaveEntryId = entryId
                    });
                }
            }

            var spanByKey = new Dictionary<(byte MemoryId, GwAreaType Type), (ushort MinStart, ushort MaxEnd)>();
            static void AccumulateSpan(
                Dictionary<(byte MemoryId, GwAreaType Type), (ushort MinStart, ushort MaxEnd)> dict,
                byte memId, GwAreaType areaType, ushort start, ushort count)
            {
                if (count == 0) count = 1;
                ushort end = (ushort)Math.Min(ushort.MaxValue, start + count);
                var key = (memId, areaType);
                if (dict.TryGetValue(key, out var cur))
                    dict[key] = (Math.Min(cur.MinStart, start), Math.Max(cur.MaxEnd, end));
                else
                    dict[key] = (start, end);
            }

            foreach (var m in maps)
            {
                byte memId = m.SlaveEntryId > 0 ? m.SlaveEntryId : (byte)1;
                AccumulateSpan(spanByKey, memId, m.AreaType, m.LogicalStart, m.Count);
            }
            foreach (var p in polls)
            {
                byte memId = p.SlaveEntryId > 0 ? p.SlaveEntryId : (byte)1;
                if (!enabledEntryIds.Contains(memId)) continue;
                AccumulateSpan(spanByKey, memId, AreaTypeFromFc(p.FunctionCode), p.LogicalStart, p.Count);
            }
            for (int i = 0; i < routes.Count; i++)
            {
                byte entryId = (byte)(i + 1);
                if (!spanByKey.Keys.Any(k => k.MemoryId == entryId))
                    spanByKey[(entryId, GwAreaType.HoldingRegister)] = (0, 32);
            }

            foreach (var kv in spanByKey.OrderBy(k => k.Key.MemoryId).ThenBy(k => k.Key.Type))
            {
                byte memId = kv.Key.MemoryId;
                byte areaId = nextAreaIdByMemory.TryGetValue(memId, out byte prev) ? (byte)(prev + 1) : (byte)1;
                nextAreaIdByMemory[memId] = areaId;
                areaLookup[kv.Key] = areaId;

                ushort minStart = kv.Value.MinStart;
                ushort count = (ushort)Math.Max(1, kv.Value.MaxEnd - minStart);
                doc.Areas.Add(new GwMemoryArea
                {
                    AreaId = areaId,
                    MemoryId = memId,
                    Type = kv.Key.Type,
                    LogicalStart = minStart,
                    Count = count
                });
            }

            byte mapId = 1;
            foreach (var m in maps)
            {
                byte memId = m.SlaveEntryId > 0 ? m.SlaveEntryId : (byte)1;
                byte areaId = areaLookup[(memId, m.AreaType)];
                doc.AddressMaps.Add(new GwProtocolAddressMap
                {
                    MapId = mapId++,
                    MemoryId = memId,
                    AreaId = areaId,
                    AreaType = m.AreaType,
                    ProtocolStart = m.ProtocolStart,
                    LogicalStart = m.LogicalStart,
                    Count = m.Count,
                    AccessFlags = m.AccessFlags
                });
            }

            byte pollId = 1;
            foreach (var p in polls)
            {
                byte entryId = p.SlaveEntryId > 0 ? p.SlaveEntryId : (byte)1;
                if (!enabledEntryIds.Contains(entryId)) continue;
                GwAreaType areaType = AreaTypeFromFc(p.FunctionCode);
                byte areaId = areaLookup[(entryId, areaType)];
                GwPollPolicyFlags flags = GwPollPolicyFlags.None;
                if (!p.AllowBatch) flags |= GwPollPolicyFlags.NoBatch;
                if (p.InitOnly) flags |= GwPollPolicyFlags.InitOnly;

                doc.Polls.Add(new GwPollingItem
                {
                    ItemId = pollId++,
                    RtuMasterDeviceId = 2,
                    RtuSlaveEntryId = entryId,
                    FunctionCode = p.FunctionCode,
                    MemoryAreaId = areaId,
                    DeviceStart = p.DeviceStart,
                    LogicalStart = p.LogicalStart,
                    Count = p.Count,
                    PeriodMs = p.PeriodMs,
                    Enabled = (byte)(p.Enabled ? 1 : 0),
                    PolicyFlags = flags
                });
            }

            return doc;
        }

        public static GatewayConfigJsonProfile LoadOrCreateDefault(
            string filePath,
            out bool loadedFromFile,
            out string? errorMessage)
        {
            loadedFromFile = false;
            errorMessage = null;

            if (File.Exists(filePath))
            {
                try
                {
                    string json = File.ReadAllText(filePath, Encoding.UTF8);
                    var loaded = JsonSerializer.Deserialize<GatewayConfigJsonProfile>(json, JsonOpts);
                    if (loaded != null)
                    {
                        loadedFromFile = true;
                        return loaded;
                    }
                    errorMessage = "Nội dung JSON rỗng.";
                }
                catch (Exception ex)
                {
                    errorMessage = ex.Message;
                }

                return FromDocument(GwConfigurationDocument.CreateStandardVfdSaBan());
            }

            var def = FromDocument(GwConfigurationDocument.CreateStandardVfdSaBan());
            try
            {
                Save(filePath, def);
            }
            catch
            {
                // Non-fatal nếu thư mục chỉ đọc
            }
            return def;
        }

        public static void Save(string filePath, GatewayConfigJsonProfile profile)
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("Đường dẫn tệp trống.", nameof(filePath));
            if (profile == null) throw new ArgumentNullException(nameof(profile));

            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string json = JsonSerializer.Serialize(profile, JsonOpts);
            File.WriteAllText(filePath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        private static byte[] ParseIpv4(string? text, byte[] fallback)
        {
            if (!string.IsNullOrWhiteSpace(text) &&
                IPAddress.TryParse(text.Trim(), out var ip) &&
                ip.GetAddressBytes().Length == 4)
            {
                return ip.GetAddressBytes();
            }
            return fallback;
        }
    }
}
