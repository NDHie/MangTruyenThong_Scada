using System;
using System.Collections.Generic;
using System.Net;

namespace MangTruyenThong.Models
{
    public enum GwPortType : byte { Rs485 = 1, Ethernet = 2 }

    public enum GwProtocolRole : byte
    {
        ModbusRtuMaster = 1,
        ModbusRtuSlave = 2,
        ModbusTcpClient = 3,
        ModbusTcpServer = 4,
        McClient = 5,
        McServer = 6
    }

    public enum GwAreaType : byte
    {
        Coil = 1,
        DiscreteInput = 2,
        HoldingRegister = 3,
        InputRegister = 4
    }

    [Flags]
    public enum GwAccessFlags : byte
    {
        None = 0x00,
        Read = 0x01,
        Write = 0x02,
        ReadWrite = Read | Write
    }

    public enum GwMappingMode : byte { Direct = 1 }

    public enum GwPollingMode : byte
    {
        Individual = 0,
        Contiguous = 1,
        Adaptive = 2
    }

    [Flags]
    public enum GwPollPolicyFlags : byte
    {
        None = 0x00,
        NoBatch = 0x01,
        InitOnly = 0x02
    }

    public sealed class GwRuntimePolicy
    {
        public GwPollingMode PollingMode { get; set; } = GwPollingMode.Adaptive;
        public byte MaxConsecutiveWrites { get; set; } = 3;
        public ushort MaxReadWaitMs { get; set; } = 200;
        public uint TcpIdleTimeoutMs { get; set; } = 10000;
    }

    public enum GwcpStatus : byte
    {
        Ok = 0,
        BadCommand = 1,
        BadLength = 2,
        BadState = 3,
        BadOffset = 4,
        BadCrc = 5,
        BadImage = 6,
        ConfigInvalid = 7,
        StorageError = 8,
        NotFound = 9,
        InternalError = 10
    }

    public sealed class GwPhysicalPortConfig
    {
        public byte PortId { get; set; }
        public GwPortType Type { get; set; }

        // RS-485
        public uint Baud { get; set; } = 9600;
        public byte DataBits { get; set; } = 8;
        public byte Parity { get; set; } = 0; // Theo ModbusRtuMaster.cpp trên ESP32: 0=None, 1=Even, 2=Odd
        public byte StopBits { get; set; } = 1;

        // Ethernet
        public byte Dhcp { get; set; } = 0;
        public byte[] Mac { get; set; } = new byte[] { 0x02, 0x12, 0x34, 0x56, 0x78, 0x9A };
        public byte[] Ip { get; set; } = new byte[] { 192, 168, 3, 80 };
        public byte[] Subnet { get; set; } = new byte[] { 255, 255, 255, 0 };
        public byte[] Gateway { get; set; } = new byte[] { 192, 168, 3, 1 };

        public string IpString
        {
            get => Ip.Length == 4 ? new IPAddress(Ip).ToString() : "0.0.0.0";
            set { if (IPAddress.TryParse(value, out var ip) && ip.GetAddressBytes().Length == 4) Ip = ip.GetAddressBytes(); }
        }
    }

    public sealed class GwEndpointConfig
    {
        public byte ConfigId { get; set; }
        public GwProtocolRole ProtocolRole { get; set; }
        public byte PortId { get; set; }

        // RTU Master
        public ushort RtuResponseTimeoutMs { get; set; } = 500;
        public byte RtuRetryLimit { get; set; } = 2;

        // RTU Slave
        public byte RtuSlaveId { get; set; } = 1;

        // TCP Server
        public ushort TcpListenPort { get; set; } = 502;
        public byte TcpMaxClients { get; set; } = 2;

        // TCP Client
        public byte[] TcpClientHostIp { get; set; } = new byte[] { 192, 168, 3, 250 };
        public ushort TcpClientPort { get; set; } = 502;
        public ushort TcpClientConnectTimeoutMs { get; set; } = 1500;
    }

    public sealed class GwVirtualDevice
    {
        public byte DeviceId { get; set; }
        public GwProtocolRole ProtocolRole { get; set; }
        public byte PortId { get; set; }
        public byte ConfigId { get; set; }
        public byte MemoryId { get; set; }
    }

    public sealed class GwMemoryArea
    {
        public byte AreaId { get; set; }
        public byte MemoryId { get; set; }
        public GwAreaType Type { get; set; } = GwAreaType.HoldingRegister;
        public ushort LogicalStart { get; set; }
        public ushort Count { get; set; } = 16;
    }

    public sealed class GwRtuSlaveEntry
    {
        public byte EntryId { get; set; }
        public byte RtuMasterDeviceId { get; set; }
        public byte SlaveId { get; set; }
        public byte MemoryId { get; set; }
        public byte Enabled { get; set; } = 1;
    }

    public sealed class GwGatewayRoute
    {
        public byte TcpServerDeviceId { get; set; }
        public byte TcpUnitId { get; set; }
        public byte RtuMasterDeviceId { get; set; }
        public byte RtuSlaveEntryId { get; set; }
    }

    public sealed class GwProtocolAddressMap
    {
        public byte MapId { get; set; }
        public byte MemoryId { get; set; }
        public byte AreaId { get; set; }
        public GwAreaType AreaType { get; set; } = GwAreaType.HoldingRegister;
        public ushort ProtocolStart { get; set; }
        public ushort LogicalStart { get; set; }
        public ushort Count { get; set; }
        public GwAccessFlags AccessFlags { get; set; } = GwAccessFlags.ReadWrite;
    }

    public sealed class GwMappingRule
    {
        public byte RuleId { get; set; }
        public byte SourceMemoryId { get; set; }
        public byte SourceAreaId { get; set; }
        public ushort SourceStart { get; set; }
        public byte TargetMemoryId { get; set; }
        public byte TargetAreaId { get; set; }
        public ushort TargetStart { get; set; }
        public ushort Count { get; set; }
        public GwMappingMode Mode { get; set; } = GwMappingMode.Direct;
    }

    public sealed class GwMappingGroup
    {
        public byte GroupId { get; set; }
        public ushort PeriodMs { get; set; } = 100;
        public ushort FirstRuleIndex { get; set; }
        public ushort RuleCount { get; set; }
    }

    public sealed class GwPollingItem
    {
        public byte ItemId { get; set; }
        public byte RtuMasterDeviceId { get; set; }
        public byte RtuSlaveEntryId { get; set; }
        public byte FunctionCode { get; set; } = 0x03;
        public byte MemoryAreaId { get; set; }
        public ushort DeviceStart { get; set; }
        public ushort LogicalStart { get; set; }
        public ushort Count { get; set; }
        public ushort PeriodMs { get; set; } = 100;
        public byte Enabled { get; set; } = 1;
        public GwPollPolicyFlags PolicyFlags { get; set; } = GwPollPolicyFlags.None;
    }

    public sealed class GwConfigurationDocument
    {
        public const byte PortRs485_1 = 1;
        public const byte PortRs485_2 = 2;
        public const byte PortEth_1 = 3;

        public ushort FormatVersion { get; set; } = 1;
        public GwRuntimePolicy? RuntimePolicy { get; set; }

        public List<GwPhysicalPortConfig> Ports { get; } = new();
        public List<GwEndpointConfig> Endpoints { get; } = new();
        public List<GwVirtualDevice> Devices { get; } = new();
        public List<byte> DescriptorMemoryIds { get; } = new();
        public List<GwMemoryArea> Areas { get; } = new();
        public List<GwRtuSlaveEntry> Slaves { get; } = new();
        public List<GwGatewayRoute> Routes { get; } = new();
        public List<GwProtocolAddressMap> AddressMaps { get; } = new();
        public List<GwMappingRule> Rules { get; } = new();
        public List<GwMappingGroup> Groups { get; } = new();
        public List<GwPollingItem> Polls { get; } = new();

        /// <summary>
        /// Tạo cấu hình mẫu Sa Bàn (W5500 192.168.3.80:502 ↔ RS-485 Slave 2 Delta VFD).
        /// </summary>
        public static GwConfigurationDocument CreateSaBanDefault()
        {
            var doc = new GwConfigurationDocument();

            doc.Ports.Add(new GwPhysicalPortConfig
            {
                PortId = PortEth_1,
                Type = GwPortType.Ethernet,
                Dhcp = 0,
                Mac = new byte[] { 0x02, 0x12, 0x34, 0x56, 0x78, 0x9A },
                Ip = new byte[] { 192, 168, 3, 80 },
                Subnet = new byte[] { 255, 255, 255, 0 },
                Gateway = new byte[] { 192, 168, 3, 1 }
            });
            doc.Ports.Add(new GwPhysicalPortConfig
            {
                PortId = PortRs485_1,
                Type = GwPortType.Rs485,
                Baud = 9600,
                DataBits = 8,
                Parity = 1, // 8E1 (Even) theo ModbusRtuMaster.cpp & biến tần Delta VFD
                StopBits = 1
            });

            doc.Endpoints.Add(new GwEndpointConfig
            {
                ConfigId = 1,
                ProtocolRole = GwProtocolRole.ModbusTcpServer,
                PortId = PortEth_1,
                TcpListenPort = 502,
                TcpMaxClients = 2
            });
            doc.Endpoints.Add(new GwEndpointConfig
            {
                ConfigId = 2,
                ProtocolRole = GwProtocolRole.ModbusRtuMaster,
                PortId = PortRs485_1,
                RtuResponseTimeoutMs = 500,
                RtuRetryLimit = 2
            });

            doc.Devices.Add(new GwVirtualDevice
            {
                DeviceId = 1,
                ProtocolRole = GwProtocolRole.ModbusTcpServer,
                PortId = PortEth_1,
                ConfigId = 1,
                MemoryId = 0
            });
            doc.Devices.Add(new GwVirtualDevice
            {
                DeviceId = 2,
                ProtocolRole = GwProtocolRole.ModbusRtuMaster,
                PortId = PortRs485_1,
                ConfigId = 2,
                MemoryId = 0
            });

            // Memory Descriptor (1: Slave 2 Delta VFD)
            doc.DescriptorMemoryIds.Add(1);

            doc.Areas.Add(new GwMemoryArea { AreaId = 1, MemoryId = 1, Type = GwAreaType.HoldingRegister, LogicalStart = 0, Count = 16 });

            doc.Slaves.Add(new GwRtuSlaveEntry { EntryId = 1, RtuMasterDeviceId = 2, SlaveId = 2, MemoryId = 1, Enabled = 1 });

            doc.Routes.Add(new GwGatewayRoute { TcpServerDeviceId = 1, TcpUnitId = 2, RtuMasterDeviceId = 2, RtuSlaveEntryId = 1 });

            // Delta VFD Monitor (0x2100..0x2104)
            doc.AddressMaps.Add(new GwProtocolAddressMap
            {
                MapId = 1,
                MemoryId = 1,
                AreaId = 1,
                AreaType = GwAreaType.HoldingRegister,
                ProtocolStart = 0x2100,
                LogicalStart = 0,
                Count = 5,
                AccessFlags = GwAccessFlags.Read
            });

            doc.Polls.Add(new GwPollingItem
            {
                ItemId = 1,
                RtuMasterDeviceId = 2,
                RtuSlaveEntryId = 1,
                FunctionCode = 0x03,
                MemoryAreaId = 1,
                DeviceStart = 0x2100,
                LogicalStart = 0,
                Count = 5,
                PeriodMs = 100,
                Enabled = 1
            });

            return doc;
        }

        /// <summary>
        /// Tạo cấu hình chuẩn Sa Bàn (G7.3) cho Biến tần Delta VFD007EL21A (Slave 2):
        /// 0x2000..0x2002 (W), 0x2100..0x2104 (5 thanh ghi Cyclic 100ms),
        /// và 0x0109/0x010A/0x010D/0x010E/0x010F (InitOnly + NoBatch 500ms).
        /// </summary>
        public static GwConfigurationDocument CreateStandardVfdSaBan()
        {
            var doc = new GwConfigurationDocument
            {
                FormatVersion = 2,
                RuntimePolicy = new GwRuntimePolicy
                {
                    PollingMode = GwPollingMode.Adaptive,
                    MaxConsecutiveWrites = 3,
                    MaxReadWaitMs = 200,
                    TcpIdleTimeoutMs = 60000
                }
            };

            doc.Ports.Add(new GwPhysicalPortConfig
            {
                PortId = PortEth_1,
                Type = GwPortType.Ethernet,
                Dhcp = 0,
                Mac = new byte[] { 0x02, 0x12, 0x34, 0x56, 0x78, 0x9A },
                Ip = new byte[] { 192, 168, 3, 80 },
                Subnet = new byte[] { 255, 255, 255, 0 },
                Gateway = new byte[] { 192, 168, 3, 1 }
            });
            doc.Ports.Add(new GwPhysicalPortConfig
            {
                PortId = PortRs485_1,
                Type = GwPortType.Rs485,
                Baud = 9600,
                DataBits = 8,
                Parity = 1, // 8E1 (Even) theo ModbusRtuMaster.cpp & biến tần Delta VFD
                StopBits = 1
            });

            doc.Endpoints.Add(new GwEndpointConfig
            {
                ConfigId = 1,
                ProtocolRole = GwProtocolRole.ModbusTcpServer,
                PortId = PortEth_1,
                TcpListenPort = 502,
                TcpMaxClients = 2
            });
            doc.Endpoints.Add(new GwEndpointConfig
            {
                ConfigId = 2,
                ProtocolRole = GwProtocolRole.ModbusRtuMaster,
                PortId = PortRs485_1,
                RtuResponseTimeoutMs = 500,
                RtuRetryLimit = 2
            });

            doc.Devices.Add(new GwVirtualDevice
            {
                DeviceId = 1,
                ProtocolRole = GwProtocolRole.ModbusTcpServer,
                PortId = PortEth_1,
                ConfigId = 1,
                MemoryId = 0
            });
            doc.Devices.Add(new GwVirtualDevice
            {
                DeviceId = 2,
                ProtocolRole = GwProtocolRole.ModbusRtuMaster,
                PortId = PortRs485_1,
                ConfigId = 2,
                MemoryId = 0
            });

            doc.DescriptorMemoryIds.Add(1);

            // Slave 2 (Delta VFD): đúng 13 word (26 byte), logical_start = 0..12
            doc.Areas.Add(new GwMemoryArea { AreaId = 1, MemoryId = 1, Type = GwAreaType.HoldingRegister, LogicalStart = 0, Count = 13 });

            doc.Slaves.Add(new GwRtuSlaveEntry { EntryId = 1, RtuMasterDeviceId = 2, SlaveId = 2, MemoryId = 1, Enabled = 1 });

            doc.Routes.Add(new GwGatewayRoute { TcpServerDeviceId = 1, TcpUnitId = 2, RtuMasterDeviceId = 2, RtuSlaveEntryId = 1 });

            // Delta VFD maps (khớp profile VFD007EL21A / FX5U)
            byte mapId = 1;
            doc.AddressMaps.Add(new GwProtocolAddressMap
            {
                MapId = mapId++, MemoryId = 1, AreaId = 1, AreaType = GwAreaType.HoldingRegister,
                ProtocolStart = 0x2000, LogicalStart = 0, Count = 3, AccessFlags = GwAccessFlags.Write
            });
            doc.AddressMaps.Add(new GwProtocolAddressMap
            {
                MapId = mapId++, MemoryId = 1, AreaId = 1, AreaType = GwAreaType.HoldingRegister,
                ProtocolStart = 0x0109, LogicalStart = 3, Count = 1, AccessFlags = GwAccessFlags.ReadWrite
            });
            doc.AddressMaps.Add(new GwProtocolAddressMap
            {
                MapId = mapId++, MemoryId = 1, AreaId = 1, AreaType = GwAreaType.HoldingRegister,
                ProtocolStart = 0x010A, LogicalStart = 4, Count = 1, AccessFlags = GwAccessFlags.ReadWrite
            });
            doc.AddressMaps.Add(new GwProtocolAddressMap
            {
                MapId = mapId++, MemoryId = 1, AreaId = 1, AreaType = GwAreaType.HoldingRegister,
                ProtocolStart = 0x2100, LogicalStart = 5, Count = 5, AccessFlags = GwAccessFlags.Read
            });
            doc.AddressMaps.Add(new GwProtocolAddressMap
            {
                MapId = mapId++, MemoryId = 1, AreaId = 1, AreaType = GwAreaType.HoldingRegister,
                ProtocolStart = 0x010D, LogicalStart = 10, Count = 1, AccessFlags = GwAccessFlags.ReadWrite
            });
            doc.AddressMaps.Add(new GwProtocolAddressMap
            {
                MapId = mapId++, MemoryId = 1, AreaId = 1, AreaType = GwAreaType.HoldingRegister,
                ProtocolStart = 0x010E, LogicalStart = 11, Count = 1, AccessFlags = GwAccessFlags.ReadWrite
            });
            doc.AddressMaps.Add(new GwProtocolAddressMap
            {
                MapId = mapId++, MemoryId = 1, AreaId = 1, AreaType = GwAreaType.HoldingRegister,
                ProtocolStart = 0x010F, LogicalStart = 12, Count = 1, AccessFlags = GwAccessFlags.ReadWrite
            });

            // Polls: 0x2100..0x2104 (5 thanh ghi giám sát Cyclic 100ms), 0109..010F (InitOnly + NoBatch)
            doc.Polls.Add(new GwPollingItem
            {
                ItemId = 1, RtuMasterDeviceId = 2, RtuSlaveEntryId = 1, FunctionCode = 0x03,
                MemoryAreaId = 1, DeviceStart = 0x2100, LogicalStart = 5, Count = 5, PeriodMs = 100,
                Enabled = 1, PolicyFlags = GwPollPolicyFlags.None
            });
            var initSpecs = new (ushort Addr, ushort Log)[]
            {
                (0x0109, 3), (0x010A, 4), (0x010D, 10), (0x010E, 11), (0x010F, 12)
            };
            byte pollId = 2;
            foreach (var (addr, log) in initSpecs)
            {
                doc.Polls.Add(new GwPollingItem
                {
                    ItemId = pollId++, RtuMasterDeviceId = 2, RtuSlaveEntryId = 1, FunctionCode = 0x03,
                    MemoryAreaId = 1, DeviceStart = addr, LogicalStart = log, Count = 1, PeriodMs = 500,
                    Enabled = 1, PolicyFlags = GwPollPolicyFlags.InitOnly | GwPollPolicyFlags.NoBatch
                });
            }

            return doc;
        }
    }

    public sealed class GwcpStatusResponse
    {
        public bool Uploading { get; init; }
        public bool Validated { get; init; }
        public ushort ReceivedBytes { get; init; }
        public ushort ExpectedBytes { get; init; }
        public bool RestartRequested { get; init; }
    }

    public sealed class GwcpCommitResult
    {
        public byte Slot { get; init; }
        public uint Generation { get; init; }
    }

    public sealed class GwcpValidationDetail
    {
        public byte CodecIssue { get; init; }
        public byte Section { get; init; }
        public uint Offset { get; init; }
        public byte ConfigSection { get; init; }
        public byte ConfigIssue { get; init; }
        public byte ObjectId { get; init; }

        public override string ToString()
            => $"CodecIssue={CodecIssue}, Section={Section}, Offset={Offset}, ConfigSection={ConfigSection}, ConfigIssue={ConfigIssue}, ObjectId={ObjectId}";
    }
}
