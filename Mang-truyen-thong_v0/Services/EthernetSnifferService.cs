using System;
using System.Collections.Generic;
using System.Text;
using MangTruyenThong.Models;
using PacketDotNet;
using SharpPcap;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Service bắt gói tin Ethernet sử dụng SharpPcap và PacketDotNet trên Background Thread.
    /// Hỗ trợ phân tích giao thức Mitsubishi SLMP (3E/4E) / MELSOFT Connection (57 00 / D7 00)
    /// phục vụ bắt gói Port Mirroring giữa PLC FX5U và HMI GS2107.
    /// </summary>
    public class EthernetSnifferService : IDisposable
    {
        private ILiveDevice? _activeDevice;
        private Action<CapturedEthernetPacket>? _packetCallback;
        private int _packetCounter;
        private bool _isCapturing;
        private readonly ModbusTcpPayloadDecoder _modbusTcpDecoder = new();

        public bool IsCapturing => _isCapturing;

        public (List<EthernetInterfaceItem> Devices, string? ErrorMessage) GetNetworkDevices()
        {
            var list = new List<EthernetInterfaceItem>();
            try
            {
                var deviceList = CaptureDeviceList.Instance;
                if (deviceList == null || deviceList.Count == 0)
                {
                    return (list, "Không tìm thấy Card mạng nào! Hãy kiểm tra xem bạn đã cài đặt Npcap (hoặc WinPcap) chưa.");
                }

                foreach (var dev in deviceList)
                {
                    list.Add(new EthernetInterfaceItem(dev));
                }

                return (list, null);
            }
            catch (DllNotFoundException ex)
            {
                return (list, $"Chưa cài đặt thư viện Npcap/WinPcap (wpcap.dll không tìm thấy): {ex.Message}. Vui lòng tải và cài đặt Npcap.");
            }
            catch (Exception ex)
            {
                return (list, $"Lỗi khi tải danh sách Card mạng: {ex.Message}");
            }
        }

        public bool StartCapture(ILiveDevice device, string? bpfFilter, Action<CapturedEthernetPacket> packetCallback, out string? errorMessage)
        {
            errorMessage = null;
            if (_isCapturing)
            {
                errorMessage = "Tiến trình Capture đang chạy!";
                return false;
            }

            try
            {
                _activeDevice = device ?? throw new ArgumentNullException(nameof(device));
                _packetCallback = packetCallback ?? throw new ArgumentNullException(nameof(packetCallback));

                _activeDevice.Open(DeviceModes.Promiscuous, 1000);

                if (!string.IsNullOrWhiteSpace(bpfFilter))
                {
                    try
                    {
                        _activeDevice.Filter = bpfFilter.Trim();
                    }
                    catch (Exception filterEx)
                    {
                        _activeDevice.Close();
                        errorMessage = $"Cú pháp bộ lọc BPF không hợp lệ: {filterEx.Message}";
                        return false;
                    }
                }

                _packetCounter = 0;
                _activeDevice.OnPacketArrival += OnPacketArrivalHandler;
                _activeDevice.StartCapture();
                _isCapturing = true;
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = $"Lỗi khi bắt đầu Capture: {ex.Message}";
                StopCapture();
                return false;
            }
        }

        public void StopCapture()
        {
            try
            {
                if (_activeDevice != null && _isCapturing)
                {
                    _activeDevice.OnPacketArrival -= OnPacketArrivalHandler;
                    _activeDevice.StopCapture();
                    _activeDevice.Close();
                }
            }
            catch
            {
            }
            finally
            {
                _isCapturing = false;
                _activeDevice = null;
                _packetCallback = null;
                _modbusTcpDecoder.ClearPending();
            }
        }

        private void OnPacketArrivalHandler(object sender, PacketCapture e)
        {
            try
            {
                var rawCapture = e.GetPacket();
                if (rawCapture == null || rawCapture.Data == null || rawCapture.Data.Length == 0) return;

                int packetId = System.Threading.Interlocked.Increment(ref _packetCounter);
                string timestamp = rawCapture.Timeval.Date.ToLocalTime().ToString("HH:mm:ss.fff");
                int length = rawCapture.Data.Length;

                string srcMac = length >= 12 ? FormatMac(rawCapture.Data, 6) : "---";
                string dstMac = length >= 6 ? FormatMac(rawCapture.Data, 0) : "---";

                string src = srcMac;
                string dst = dstMac;
                string protocol = "ETHERNET";
                string summary = "";
                string modbusDetailBlock = "";
                byte[]? payloadData = null;
                DateTimeOffset captureUtc = new DateTimeOffset(DateTime.SpecifyKind(rawCapture.Timeval.Date, DateTimeKind.Utc));

                Packet? packet = null;
                try
                {
                    packet = Packet.ParsePacket(rawCapture.LinkLayerType, rawCapture.Data);
                }
                catch
                {
                }

                if (packet != null)
                {
                    var ethPacket = packet.Extract<EthernetPacket>();
                    if (ethPacket != null)
                    {
                        src = ethPacket.SourceHardwareAddress.ToString();
                        dst = ethPacket.DestinationHardwareAddress.ToString();
                        protocol = ethPacket.Type.ToString();
                        summary = $"L2 Frame: {ethPacket.Type}";
                    }

                    var ipPacket = packet.Extract<IPPacket>();
                    if (ipPacket != null)
                    {
                        string srcIp = ipPacket.SourceAddress.ToString();
                        string dstIp = ipPacket.DestinationAddress.ToString();
                        src = srcIp;
                        dst = dstIp;
                        protocol = ipPacket.Protocol.ToString();

                        string dirTag = "";
                        bool isPlcHmiTraffic = false;
                        if (srcIp.EndsWith(".10") && dstIp.EndsWith(".250"))
                        {
                            dirTag = "[HMI ➔ PLC] ";
                            isPlcHmiTraffic = true;
                        }
                        else if (srcIp.EndsWith(".250") && dstIp.EndsWith(".10"))
                        {
                            dirTag = "[PLC ➔ HMI] ";
                            isPlcHmiTraffic = true;
                        }

                        var tcpPacket = packet.Extract<TcpPacket>();
                        if (tcpPacket != null)
                        {
                            src = $"{srcIp}:{tcpPacket.SourcePort}";
                            dst = $"{dstIp}:{tcpPacket.DestinationPort}";
                            protocol = "TCP";
                            payloadData = tcpPacket.PayloadData;

                            bool isMitsubishiPort = IsMitsubishiPort(tcpPacket.SourcePort) ||
                                                    IsMitsubishiPort(tcpPacket.DestinationPort) ||
                                                    isPlcHmiTraffic;

                            if (payloadData != null && payloadData.Length >= 2)
                            {
                                string slmpDetail = ParseSlmpDetail(payloadData);
                                if (!string.IsNullOrEmpty(slmpDetail))
                                {
                                    protocol = payloadData[0] == 0x50 ? "SLMP (Req)" : (payloadData[0] == 0xD0 ? "SLMP (Resp)" : "SLMP");
                                    summary = $"{dirTag}{slmpDetail}";
                                }
                                else if ((tcpPacket.SourcePort == 502 || tcpPacket.DestinationPort == 502) &&
                                         TryAnalyzeModbusTcp(payloadData, tcpPacket.DestinationPort == 502, out string mbSummary, out modbusDetailBlock, captureUtc))
                                {
                                    protocol = tcpPacket.DestinationPort == 502 ? "Modbus TCP (Req)" : "Modbus TCP (Resp)";
                                    summary = $"{dirTag}{mbSummary}";
                                }
                                else if (isMitsubishiPort)
                                {
                                    protocol = "MELSOFT / GOT";
                                    summary = FormatMelsoftSummary(dirTag, payloadData, tcpPacket.SourcePort, tcpPacket.DestinationPort, isUdp: false);
                                }
                                else
                                {
                                    summary = $"{dirTag}[TCP] Flags={tcpPacket.Flags}, Payload={payloadData.Length}B";
                                }
                            }
                            else if (isMitsubishiPort)
                            {
                                protocol = "MELSOFT (Control)";
                                summary = $"{dirTag}MELSOFT TCP Handshake [{tcpPacket.Flags}], Seq={tcpPacket.SequenceNumber}, Ack={tcpPacket.AcknowledgmentNumber}";
                            }
                            else
                            {
                                summary = $"{dirTag}TCP Flags=[{tcpPacket.Flags}], Len={length}B";
                            }
                        }
                        else if (packet.Extract<UdpPacket>() is { } udpPacket)
                        {
                            src = $"{srcIp}:{udpPacket.SourcePort}";
                            dst = $"{dstIp}:{udpPacket.DestinationPort}";
                            protocol = "UDP";
                            payloadData = udpPacket.PayloadData;

                            bool isMitsubishiUdp = IsMitsubishiPort(udpPacket.SourcePort) ||
                                                   IsMitsubishiPort(udpPacket.DestinationPort) ||
                                                   isPlcHmiTraffic;

                            if (payloadData != null && payloadData.Length >= 2)
                            {
                                string slmpDetail = ParseSlmpDetail(payloadData);
                                if (!string.IsNullOrEmpty(slmpDetail))
                                {
                                    protocol = payloadData[0] == 0x50 ? "SLMP (UDP Req)" : (payloadData[0] == 0xD0 ? "SLMP (UDP Resp)" : "SLMP (UDP)");
                                    summary = $"{dirTag}{slmpDetail}";
                                }
                                else if (isMitsubishiUdp)
                                {
                                    protocol = "MELSOFT (UDP)";
                                    summary = FormatMelsoftSummary(dirTag, payloadData, udpPacket.SourcePort, udpPacket.DestinationPort, isUdp: true);
                                }
                                else
                                {
                                    summary = $"{dirTag}[UDP] Len={udpPacket.Length}, Payload={payloadData.Length}B";
                                }
                            }
                            else if (isMitsubishiUdp)
                            {
                                protocol = "MELSOFT (UDP)";
                                summary = $"{dirTag}MELSOFT UDP Port {udpPacket.SourcePort} ➔ {udpPacket.DestinationPort}";
                            }
                            else
                            {
                                summary = $"{dirTag}[UDP] Port {udpPacket.SourcePort} ➔ {udpPacket.DestinationPort}";
                            }
                        }
                        else if (packet.Extract<IcmpV4Packet>() is { } icmp)
                        {
                            protocol = "ICMP";
                            summary = $"{dirTag}ICMP Type={icmp.TypeCode}";
                        }
                    }
                    else if (packet.Extract<ArpPacket>() is { } arpPacket)
                    {
                        protocol = "ARP";
                        src = arpPacket.SenderProtocolAddress?.ToString() ?? arpPacket.SenderHardwareAddress.ToString();
                        dst = arpPacket.TargetProtocolAddress?.ToString() ?? arpPacket.TargetHardwareAddress.ToString();
                        summary = $"ARP: {arpPacket.Operation} (Who has {arpPacket.TargetProtocolAddress}?)";
                    }
                }
                else if (length >= 14)
                {
                    ushort etherType = (ushort)((rawCapture.Data[12] << 8) | rawCapture.Data[13]);
                    if (etherType == 0x88CC)
                    {
                        protocol = "LLDP";
                        summary = "Link Layer Discovery Protocol";
                    }
                    else
                    {
                        protocol = $"0x{etherType:X4}";
                        summary = $"Raw Ethernet Frame ({length} bytes)";
                    }
                }

                byte[] previewBytes = payloadData ?? rawCapture.Data;
                var packetInfo = new CapturedEthernetPacket
                {
                    Id = packetId,
                    Timestamp = timestamp,
                    CaptureTimestampUtc = captureUtc,
                    Source = src,
                    Destination = dst,
                    SourceIp = src.Split(':')[0],
                    DestIp = dst.Split(':')[0],
                    SourcePort = int.TryParse(src.Contains(':') ? src.Split(':').Last() : "", out int sp) ? sp : 0,
                    DestPort = int.TryParse(dst.Contains(':') ? dst.Split(':').Last() : "", out int dp) ? dp : 0,
                    IsModbusTcpReadResponse = protocol == "Modbus TCP (Resp)" && payloadData is { Length: >= 8 } && payloadData[7] is >= 1 and <= 4,
                    Protocol = protocol,
                    Length = length,
                    Summary = summary,
                    DecodedDetailText = BuildDecodedDetail(protocol, src, dst, previewBytes, summary, modbusDetailBlock),
                    OsiLayers = BuildOsiLayers(packet, protocol, previewBytes),
                    RawPayloadBytes = previewBytes,
                    PayloadHex = FormatByteArrayToHex(previewBytes, maxBytes: 64),
                    AsciiPreview = FormatByteArrayToAscii(previewBytes, maxBytes: 64)
                };

                _packetCallback?.Invoke(packetInfo);
            }
            catch
            {
            }
        }

        private static bool IsMitsubishiPort(ushort port) =>
            port == 5007 || port == 5006 || port == 5001 || port == 5002 || port == 5551 || port == 5562 || port == 49152;

        public bool TryAnalyzeModbusTcp(
            byte[] data,
            bool isRequest,
            out string summary,
            out string detailBlock,
            DateTimeOffset? timestampUtc = null) =>
            _modbusTcpDecoder.TryAnalyze(data, isRequest, out summary, out detailBlock, timestampUtc);

        private static System.Collections.Generic.List<OsiLayerNode> BuildOsiLayers(Packet? packet, string protocol, byte[]? payload)
        {
            var layers = new System.Collections.Generic.List<OsiLayerNode>();
            if (packet == null) return layers;

            var eth = packet.Extract<EthernetPacket>();
            if (eth != null)
            {
                var l2 = new OsiLayerNode
                {
                    Title = "Tầng 2 - Ethernet II",
                    Detail = $"{eth.SourceHardwareAddress} ➔ {eth.DestinationHardwareAddress}"
                };
                l2.Children.Add(new OsiLayerNode { Title = "MAC Nguồn:", Detail = eth.SourceHardwareAddress.ToString() });
                l2.Children.Add(new OsiLayerNode { Title = "MAC Đích:", Detail = eth.DestinationHardwareAddress.ToString() });
                l2.Children.Add(new OsiLayerNode { Title = "EtherType:", Detail = eth.Type.ToString() });
                layers.Add(l2);
            }

            var ip = packet.Extract<IPPacket>();
            if (ip != null)
            {
                var l3 = new OsiLayerNode
                {
                    Title = "Tầng 3 - IPv4",
                    Detail = $"{ip.SourceAddress} ➔ {ip.DestinationAddress}"
                };
                l3.Children.Add(new OsiLayerNode { Title = "IP Nguồn:", Detail = ip.SourceAddress.ToString() });
                l3.Children.Add(new OsiLayerNode { Title = "IP Đích:", Detail = ip.DestinationAddress.ToString() });
                l3.Children.Add(new OsiLayerNode { Title = "Protocol:", Detail = $"{ip.Protocol} ({(int)ip.Protocol})" });
                l3.Children.Add(new OsiLayerNode { Title = "TTL:", Detail = ip.TimeToLive.ToString() });
                layers.Add(l3);
            }
            else if (packet.Extract<ArpPacket>() is { } arp)
            {
                var l3Arp = new OsiLayerNode { Title = "Tầng 2/3 - ARP", Detail = arp.Operation.ToString() };
                l3Arp.Children.Add(new OsiLayerNode { Title = "Sender IP:", Detail = arp.SenderProtocolAddress?.ToString() ?? "--" });
                l3Arp.Children.Add(new OsiLayerNode { Title = "Target IP:", Detail = arp.TargetProtocolAddress?.ToString() ?? "--" });
                layers.Add(l3Arp);
            }

            var tcp = packet.Extract<TcpPacket>();
            if (tcp != null)
            {
                var flagList = new System.Collections.Generic.List<string>();
                if (tcp.Synchronize) flagList.Add("SYN");
                if (tcp.Acknowledgment) flagList.Add("ACK");
                if (tcp.Push) flagList.Add("PSH");
                if (tcp.Finished) flagList.Add("FIN");
                if (tcp.Reset) flagList.Add("RST");
                string flagsText = flagList.Count > 0 ? string.Join(", ", flagList) : $"0x{tcp.Flags:X2}";

                var l4 = new OsiLayerNode
                {
                    Title = "Tầng 4 - TCP",
                    Detail = $"Port {tcp.SourcePort} ➔ {tcp.DestinationPort} [{flagsText}]"
                };
                l4.Children.Add(new OsiLayerNode { Title = "Source Port:", Detail = tcp.SourcePort.ToString() });
                l4.Children.Add(new OsiLayerNode { Title = "Destination Port:", Detail = tcp.DestinationPort.ToString() });
                l4.Children.Add(new OsiLayerNode { Title = "Flags:", Detail = flagsText });
                l4.Children.Add(new OsiLayerNode { Title = "Seq / Ack:", Detail = $"{tcp.SequenceNumber} / {tcp.AcknowledgmentNumber}" });
                layers.Add(l4);
            }
            else if (packet.Extract<UdpPacket>() is { } udp)
            {
                var l4Udp = new OsiLayerNode
                {
                    Title = "Tầng 4 - UDP",
                    Detail = $"Port {udp.SourcePort} ➔ {udp.DestinationPort}"
                };
                l4Udp.Children.Add(new OsiLayerNode { Title = "Source Port:", Detail = udp.SourcePort.ToString() });
                l4Udp.Children.Add(new OsiLayerNode { Title = "Destination Port:", Detail = udp.DestinationPort.ToString() });
                l4Udp.Children.Add(new OsiLayerNode { Title = "Length:", Detail = $"{udp.Length} bytes" });
                layers.Add(l4Udp);
            }

            if (payload != null && payload.Length >= 2)
            {
                if ((payload[0] == 0x57 || payload[0] == 0xD7) && payload[1] == 0x00)
                {
                    string kind = payload[0] == 0x57 ? "Request" : "Response";
                    bool hasOp = TryDecodeMelsoftReadWrite(payload, out string opLabel, out string cmdHex);
                    var l7 = new OsiLayerNode
                    {
                        Title = "Tầng Ứng dụng - MELSEC / GOT",
                        Detail = hasOp ? $"{kind} ({opLabel})" : kind
                    };
                    l7.Children.Add(new OsiLayerNode { Title = "Subheader:", Detail = $"{payload[0]:X2} {payload[1]:X2} ({kind})" });
                    if (hasOp)
                    {
                        l7.Children.Add(new OsiLayerNode { Title = "Thao tác:", Detail = $"{opLabel} (Cmd {cmdHex})" });
                    }
                    l7.Children.Add(new OsiLayerNode { Title = "Kích thước Payload:", Detail = $"{payload.Length} bytes" });
                    layers.Add(l7);
                }
                else if ((payload[0] == 0x50 || payload[0] == 0xD0) && payload[1] == 0x00)
                {
                    string kind = payload[0] == 0x50 ? "Request" : "Response";
                    var l7 = new OsiLayerNode { Title = "Tầng Ứng dụng - SLMP 3E", Detail = kind };
                    l7.Children.Add(new OsiLayerNode { Title = "Subheader:", Detail = $"{payload[0]:X2} {payload[1]:X2} ({kind})" });
                    if (payload[0] == 0x50 && payload.Length >= 15)
                    {
                        ushort cmd = (ushort)(payload[11] | (payload[12] << 8));
                        l7.Children.Add(new OsiLayerNode { Title = "Command:", Detail = $"{DecodeSlmpCommand(cmd)} (0x{cmd:X4})" });
                    }
                    else if (payload[0] == 0xD0 && payload.Length >= 11)
                    {
                        ushort endCode = (ushort)(payload[9] | (payload[10] << 8));
                        l7.Children.Add(new OsiLayerNode { Title = "EndCode:", Detail = $"0x{endCode:X4}" });
                    }
                    l7.Children.Add(new OsiLayerNode { Title = "Kích thước Payload:", Detail = $"{payload.Length} bytes" });
                    layers.Add(l7);
                }
                else if (protocol.Contains("Modbus", StringComparison.OrdinalIgnoreCase) && payload.Length >= 8)
                {
                    ushort transId = (ushort)((payload[0] << 8) | payload[1]);
                    byte unitId = payload[6];
                    byte fc = payload[7];
                    var l7 = new OsiLayerNode { Title = "Tầng Ứng dụng - Modbus TCP", Detail = $"FC 0x{fc:X2}" };
                    l7.Children.Add(new OsiLayerNode { Title = "Transaction ID:", Detail = $"#{transId}" });
                    l7.Children.Add(new OsiLayerNode { Title = "Unit ID:", Detail = unitId.ToString() });
                    l7.Children.Add(new OsiLayerNode { Title = "Function Code:", Detail = $"0x{fc:X2}" });
                    l7.Children.Add(new OsiLayerNode { Title = "Kích thước Payload:", Detail = $"{payload.Length} bytes" });
                    layers.Add(l7);
                }
            }

            return layers;
        }

        private static string BuildDecodedDetail(string protocol, string src, string dst, byte[] data, string summary, string? precomputedModbusDetail = null)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"• Luồng: {src}  ➔  {dst}");
            sb.AppendLine($"• Giao thức: {protocol}  |  Payload: {data?.Length ?? 0} bytes");
            sb.AppendLine($"• Tóm tắt: {summary}");

            if (data == null || data.Length < 2) return sb.ToString().TrimEnd();

            if ((data[0] == 0x57 || data[0] == 0xD7) && data[1] == 0x00)
            {
                string kind = data[0] == 0x57 ? "Request (HMI ➔ PLC)" : "Response (PLC ➔ HMI)";
                sb.AppendLine($"• Khung MELSOFT/GOT: {kind} | Subheader: {data[0]:X2} {data[1]:X2}");
                if (data.Length >= 21)
                {
                    int bodyLen = data[17] | (data[18] << 8);
                    ushort seqId = (ushort)(data[19] | (data[20] << 8));
                    sb.AppendLine($"• Header MELSOFT: BodyLen={bodyLen}B | Seq/ID=0x{seqId:X4}");
                }
                if (data.Length >= 23)
                {
                    ushort cmdWord = (ushort)(data[21] | (data[22] << 8));
                    sb.AppendLine($"• Byte lệnh [21..22]: {data[21]:X2} {data[22]:X2} (0x{cmdWord:X4})");
                }
            }
            else if ((data[0] == 0x50 || data[0] == 0xD0) && data[1] == 0x00 && data.Length >= 11)
            {
                int dataLen = data[7] | (data[8] << 8);
                if (data[0] == 0x50 && data.Length >= 15)
                {
                    ushort cmd = (ushort)(data[11] | (data[12] << 8));
                    ushort sub = (ushort)(data[13] | (data[14] << 8));
                    sb.AppendLine($"• SLMP 3E Request: Cmd=0x{cmd:X4} | Sub=0x{sub:X4} | DataLen={dataLen}B");
                }
                else if (data[0] == 0xD0)
                {
                    ushort endCode = (ushort)(data[9] | (data[10] << 8));
                    sb.AppendLine($"• SLMP 3E Response: EndCode=0x{endCode:X4} | DataLen={dataLen}B");
                }
            }
            else if (protocol.Contains("Modbus", StringComparison.OrdinalIgnoreCase) && data.Length >= 8)
            {
                if (!string.IsNullOrEmpty(precomputedModbusDetail))
                {
                    sb.AppendLine(precomputedModbusDetail);
                }
                else
                {
                    ushort transId = (ushort)((data[0] << 8) | data[1]);
                    byte unitId = data[6];
                    byte fc = data[7];
                    sb.AppendLine($"• Modbus TCP: TransID=#{transId} | Unit={unitId} | FC=0x{fc:X2}");
                }
            }

            return sb.ToString().TrimEnd();
        }

        private static bool TryDecodeMelsoftReadWrite(byte[] data, out string opLabel, out string cmdHex)
        {
            opLabel = string.Empty;
            cmdHex = string.Empty;
            if (data == null || data.Length < 47 || data[1] != 0x00) return false;

            int cmdOffset = data[0] == 0x57 ? 45 : (data[0] == 0xD7 ? 47 : -1);
            if (cmdOffset < 0 || data.Length < cmdOffset + 2) return false;

            byte cmdClass = data[cmdOffset];
            byte cmdSub = data[cmdOffset + 1];
            cmdHex = $"{cmdClass:X2} {cmdSub:X2}";

            if (cmdClass == 0x04)
            {
                opLabel = "READ";
                return true;
            }
            if (cmdClass == 0x14)
            {
                opLabel = "WRITE";
                return true;
            }
            return false;
        }

        private static string FormatMelsoftSummary(string dirTag, byte[] payloadData, ushort srcPort, ushort dstPort, bool isUdp)
        {
            string transport = isUdp ? "UDP " : "";
            string opSuffix = TryDecodeMelsoftReadWrite(payloadData, out string opLabel, out string cmdHex)
                ? $" [{opLabel} {cmdHex}]"
                : string.Empty;
            if (payloadData[0] == 0x57 && payloadData[1] == 0x00)
                return $"{dirTag}MELSOFT {transport}Request (57 00){opSuffix}, Payload={payloadData.Length}B";
            if (payloadData[0] == 0xD7 && payloadData[1] == 0x00)
                return $"{dirTag}MELSOFT {transport}Response (D7 00){opSuffix}, Payload={payloadData.Length}B";
            return $"{dirTag}MELSOFT {transport}Data Frame (Port {srcPort} ➔ {dstPort}), Len={payloadData.Length}B";
        }

        private static string ParseSlmpDetail(byte[] data)
        {
            if (data == null || data.Length < 2) return string.Empty;

            if (data[0] == 0x50 && data[1] == 0x00)
            {
                if (data.Length >= 15)
                {
                    ushort cmd = (ushort)(data[11] | (data[12] << 8));
                    ushort subcmd = (ushort)(data[13] | (data[14] << 8));
                    string cmdName = DecodeSlmpCommand(cmd);

                    if (data.Length >= 21)
                    {
                        int headAddress = data[15] | (data[16] << 8) | (data[17] << 16);
                        byte devCode = data[18];
                        int points = data[19] | (data[20] << 8);
                        return $"SLMP 3E Req: {cmdName} ➔ Thiết bị: {DecodeDeviceName(devCode)}{headAddress}, Điểm/Từ: {points}";
                    }

                    return $"SLMP 3E Req: {cmdName} (Sub: 0x{subcmd:X4})";
                }
                return "SLMP 3E Request Frame";
            }

            if (data[0] == 0xD0 && data[1] == 0x00)
            {
                if (data.Length >= 11)
                {
                    ushort endCode = (ushort)(data[9] | (data[10] << 8));
                    string status = endCode == 0 ? "Thành công (OK 0x0000)" : $"Lỗi (0x{endCode:X4})";
                    return $"SLMP 3E Resp: {status}, Payload={Math.Max(0, data.Length - 11)} Bytes";
                }
                return "SLMP 3E Response Frame";
            }

            if (data[0] == 0x54 && data[1] == 0x00)
            {
                if (data.Length >= 19)
                {
                    ushort cmd = (ushort)(data[15] | (data[16] << 8));
                    string cmdName = DecodeSlmpCommand(cmd);

                    if (data.Length >= 25)
                    {
                        int headAddress = data[19] | (data[20] << 8) | (data[21] << 16);
                        byte devCode = data[22];
                        int points = data[23] | (data[24] << 8);
                        return $"SLMP 4E Req: {cmdName} ➔ Thiết bị: {DecodeDeviceName(devCode)}{headAddress}, Điểm/Từ: {points}";
                    }
                    return $"SLMP 4E Req: {cmdName}";
                }
                return "SLMP 4E Request Frame";
            }

            if (data[0] == 0xD4 && data[1] == 0x00)
            {
                if (data.Length >= 13)
                {
                    ushort endCode = (ushort)(data[11] | (data[12] << 8));
                    string status = endCode == 0 ? "Thành công (OK 0x0000)" : $"Lỗi (0x{endCode:X4})";
                    return $"SLMP 4E Resp: {status}, Payload={Math.Max(0, data.Length - 13)} Bytes";
                }
                return "SLMP 4E Response Frame";
            }

            if (data.Length >= 4 && data[0] == 0x35 && data[1] == 0x30 && data[2] == 0x30 && data[3] == 0x30)
                return $"SLMP ASCII 3E Request Frame, Len={data.Length}B";

            if (data.Length >= 4 && (data[0] == 0x44 || data[0] == 0x64) && data[1] == 0x30 && data[2] == 0x30 && data[3] == 0x30)
                return $"SLMP ASCII 3E Response Frame, Len={data.Length}B";

            return string.Empty;
        }

        private static string DecodeSlmpCommand(ushort cmd) => cmd switch
        {
            0x0401 => "Batch Read (Đọc hàng loạt)",
            0x1401 => "Batch Write (Ghi hàng loạt)",
            0x0403 => "Random Read (Đọc ngẫu nhiên)",
            0x1402 => "Random Write (Ghi ngẫu nhiên)",
            0x0406 => "Block Read",
            0x1406 => "Block Write",
            _ => $"Cmd 0x{cmd:X4}"
        };

        private static string DecodeDeviceName(byte devCode) => devCode switch
        {
            0xA8 => "D",
            0x90 => "M",
            0x9C => "X",
            0x9D => "Y",
            0xB4 => "W",
            0x92 => "L",
            0xAF => "R",
            0xC2 => "TN",
            0xC5 => "CN",
            _ => $"[0x{devCode:X2}]"
        };

        private static string FormatMac(byte[] data, int offset)
        {
            if (data == null || data.Length < offset + 6) return "---";
            return $"{data[offset]:X2}:{data[offset + 1]:X2}:{data[offset + 2]:X2}:{data[offset + 3]:X2}:{data[offset + 4]:X2}:{data[offset + 5]:X2}";
        }

        private static string FormatByteArrayToHex(byte[] data, int maxBytes)
        {
            if (data == null || data.Length == 0) return "(Trống)";
            int count = Math.Min(data.Length, maxBytes);
            var sb = new StringBuilder(count * 3);
            for (int i = 0; i < count; i++)
            {
                sb.Append(data[i].ToString("X2"));
                if (i < count - 1) sb.Append(' ');
            }
            if (data.Length > maxBytes) sb.Append($" ... (+{data.Length - maxBytes} bytes)");
            return sb.ToString();
        }

        private static string FormatByteArrayToAscii(byte[] data, int maxBytes)
        {
            if (data == null || data.Length == 0) return string.Empty;
            int count = Math.Min(data.Length, maxBytes);
            var sb = new StringBuilder(count);
            for (int i = 0; i < count; i++)
            {
                byte b = data[i];
                sb.Append(b >= 32 && b <= 126 ? (char)b : '.');
            }
            return sb.ToString();
        }

        public void Dispose()
        {
            StopCapture();
        }
    }
}
