using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO.Ports;
using MangTruyenThong.Models;
using MangTruyenThong.Utils;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Triển khai dịch vụ phân tích dữ liệu Modbus RTU, tính toán tín hiệu vật lý đa kênh và bẫy lỗi sư phạm
    /// </summary>
    public class ModbusRtuParserService : IModbusRtuParserService
    {
        private readonly List<byte> _rxBuffer = new();
        private readonly object _bufferLock = new();

        public Parity CurrentParity { get; set; } = Parity.None;
        public StopBits CurrentStopBits { get; set; } = StopBits.One;

        public event EventHandler<ModbusFrame>? ModbusFrameParsed;
        public event EventHandler<IReadOnlyList<WaveformSample>>? WaveformSamplesParsed;

        public void RaiseWaveformSamplesParsed(IReadOnlyList<WaveformSample> samples)
        {
            WaveformSamplesParsed?.Invoke(this, samples);
        }

        #region IProtocolParserService Implementation

        public void PushRawBytes(byte[] incomingData)
        {
            if (incomingData == null || incomingData.Length == 0) return;

            lock (_bufferLock)
            {
                _rxBuffer.AddRange(incomingData);

                while (_rxBuffer.Count >= 4)
                {
                    bool frameFound = false;

                    for (int frameLen = 4; frameLen <= _rxBuffer.Count; frameLen++)
                    {
                        byte[] candidate = new byte[frameLen];
                        _rxBuffer.CopyTo(0, candidate, 0, frameLen);

                        byte slaveId = candidate[0];
                        if (slaveId > 247) break;

                        if (ValidateCrc(candidate))
                        {
                            var parsedFrame = ParseModbusFrame(candidate);
                            _rxBuffer.RemoveRange(0, frameLen);
                            frameFound = true;

                            ModbusFrameParsed?.Invoke(this, parsedFrame);
                            break;
                        }
                    }

                    if (!frameFound)
                    {
                        if (_rxBuffer.Count > 512)
                        {
                            _rxBuffer.RemoveAt(0);
                        }
                        else
                        {
                            break;
                        }
                    }
                }
            }
        }

        public ModbusFrame ParseModbusFrame(byte[] frameBytes)
        {
            var frame = new ModbusFrame
            {
                Timestamp = DateTime.Now,
                RawBytes = (byte[])frameBytes.Clone()
            };

            if (frameBytes == null || frameBytes.Length < 4)
            {
                frame.FunctionName = "Khung tin không hợp lệ / Chưa đủ độ dài";
                frame.IsCrcValid = false;
                return frame;
            }

            frame.SlaveAddress = frameBytes[0];
            frame.FunctionCode = frameBytes[1];
            frame.FunctionName = GetFunctionName(frame.FunctionCode);

            int payloadLength = frameBytes.Length - 4;
            if (payloadLength > 0)
            {
                frame.DataPayload = new byte[payloadLength];
                Array.Copy(frameBytes, 2, frame.DataPayload, 0, payloadLength);
            }
            else
            {
                frame.DataPayload = Array.Empty<byte>();
            }

            frame.ChecksumCrc = (ushort)(frameBytes[frameBytes.Length - 2] | (frameBytes[frameBytes.Length - 1] << 8));
            frame.CalculatedCrc = CalculateModbusCrc16(frameBytes, frameBytes.Length - 2);
            frame.IsCrcValid = Crc16Utility.VerifyCrc16Flexible(frameBytes);

            var (sourceDest, summary) = ParseFrameDirectionAndSummary(frameBytes);
            frame.SourceDestination = sourceDest;
            frame.ParsedSummary = summary;
            frame.Bits = DeconstructToUartBits(frameBytes, CurrentParity, CurrentStopBits);
            frame.ParsedBytes = DeconstructModbusBytes(frameBytes, sourceDest.StartsWith("Master") ? "Tx" : "Rx");

            return frame;
        }

        /// <summary>
        /// Hàm bóc tách gói tin chính (nơi trả về NetworkFrameItem) tự động sinh ra danh sách ParsedByteItem
        /// cho tính năng UI Hovering bóc tách cấu trúc từng byte Modbus RTU.
        /// </summary>
        public NetworkFrameItem ParseNetworkFrame(byte[] rawBytes, string direction = "Rx", int sequenceNumber = 1)
        {
            // Trong hàm bóc tách gói tin chính (nơi trả về NetworkFrameItem), khởi tạo ObservableCollection<ParsedByteItem> parsedBytes = new();
            var parsedBytes = new ObservableCollection<ParsedByteItem>();

            var item = new NetworkFrameItem
            {
                SequenceNumber = sequenceNumber,
                Timestamp = DateTime.Now,
                Protocol = NetworkProtocolType.RS485,
                Direction = direction,
                Length = rawBytes?.Length ?? 0,
                RawBytes = rawBytes ?? Array.Empty<byte>(),
                RawHexString = rawBytes != null && rawBytes.Length > 0 ? BitConverter.ToString(rawBytes).Replace("-", " ") : string.Empty
            };

            if (rawBytes == null || rawBytes.Length < 4)
            {
                item.FrameType = "Mảnh dữ liệu (Fragment)";
                item.SourceDestination = "RS-485 Bus";
                item.ParsedSummary = "Độ dài nhỏ hơn kích thước tối thiểu Modbus RTU (4 bytes)";
                item.IsValid = false;
                item.StatusText = "NGẮN";
                item.ParsedBytes = parsedBytes;
                return item;
            }

            int len = rawBytes.Length;
            byte slaveId = rawBytes[0];
            byte fc = rawBytes[1];

            // Xác định hướng truyền thông và tóm tắt ý nghĩa
            var (sourceDest, summary) = ParseFrameDirectionAndSummary(rawBytes);
            item.SourceDestination = sourceDest;
            item.ParsedSummary = summary;

            // Kiểm tra mã kiểm tra CRC-16 (linh hoạt: chấp nhận cả thứ tự đảo byte của TK4S)
            bool isCrcOk = Crc16Utility.VerifyCrc16Flexible(rawBytes);
            item.IsValid = isCrcOk;
            item.StatusText = isCrcOk ? "OK (CRC hợp lệ)" : "LỖI CRC";
            item.FrameType = $"Modbus RTU ({GetFunctionName(fc)})";

            // =========================================================================
            // BÓC TÁCH MẢNG BYTE[] RAWBYTES CHO TÍNH NĂNG UI HOVERING
            // =========================================================================

            // Byte 0 (Slave ID): Thêm vào list với Category="Địa chỉ trạm (Slave ID)", Meaning=$"Trạm số {rawBytes[0]}", Color=#3B82F6 (Blue)
            parsedBytes.Add(new ParsedByteItem
            {
                HexValue = slaveId.ToString("X2"),
                Category = "Địa chỉ trạm (Slave ID)",
                Meaning = $"Trạm số {slaveId}",
                BackgroundColor = ParsedByteItem.BlueBrush,
                ColorHex = "#3B82F6",
                ByteIndex = 0
            });

            // Byte 1 (Function Code): Thêm vào list với Category="Mã lệnh (Function)", Meaning=(dùng switch-case để dịch mã, vd: 03 -> "Đọc thanh ghi Holding", 06 -> "Ghi 1 thanh ghi"), Color=#10B981 (Green)
            string fcMeaning = fc switch
            {
                0x01 => "Đọc cuộn Coil",
                0x02 => "Đọc ngõ vào rời rạc (Discrete Inputs)",
                0x03 => "Đọc thanh ghi Holding",
                0x04 => "Đọc thanh ghi ngõ vào (Input Registers)",
                0x05 => "Ghi 1 cuộn Coil",
                0x06 => "Ghi 1 thanh ghi",
                0x0F => "Ghi nhiều cuộn Coil",
                0x10 => "Ghi nhiều thanh ghi Holding",
                _ when (fc & 0x80) != 0 => $"Báo lỗi ngoại lệ Exception (0x{fc:X2})",
                _ => $"Mã lệnh 0x{fc:X2}"
            };

            parsedBytes.Add(new ParsedByteItem
            {
                HexValue = fc.ToString("X2"),
                Category = "Mã lệnh (Function)",
                Meaning = fcMeaning,
                BackgroundColor = ParsedByteItem.GreenBrush,
                ColorHex = "#10B981",
                ByteIndex = 1
            });

            // Phần Data ở giữa: Dùng vòng lặp for chạy từ byte 2 đến byte (Length - 3). Tùy thuộc vào việc đó là Lệnh (Request) hay Phản hồi (Response) để gán Label phù hợp (Ví dụ: "Start Address", "Data Value", "Byte Count"). Gán Color=#F59E0B (Orange).
            if (len > 4)
            {
                bool isRequest = direction.Equals("Tx", StringComparison.OrdinalIgnoreCase) ||
                                 sourceDest.StartsWith("Master", StringComparison.OrdinalIgnoreCase) ||
                                 (len == 8 && (fc == 0x01 || fc == 0x02 || fc == 0x03 || fc == 0x04) && rawBytes[2] != 3);

                for (int i = 2; i <= len - 3; i++)
                {
                    string label = "Data Value";
                    string meaning = $"Giá trị dữ liệu: 0x{rawBytes[i]:X2}";

                    if (fc == 0x01 || fc == 0x02 || fc == 0x03 || fc == 0x04)
                    {
                        if (isRequest)
                        {
                            if (i == 2)
                            {
                                label = "Start Address";
                                meaning = $"Địa chỉ bắt đầu (Byte cao): 0x{rawBytes[i]:X2}";
                            }
                            else if (i == 3)
                            {
                                label = "Start Address";
                                ushort addr = (ushort)((rawBytes[2] << 8) | rawBytes[3]);
                                meaning = $"Địa chỉ bắt đầu (Byte thấp): 0x{rawBytes[i]:X2} (Dec: {addr})";
                            }
                            else if (i == 4)
                            {
                                label = "Quantity";
                                meaning = $"Số lượng cần đọc (Byte cao): 0x{rawBytes[i]:X2}";
                            }
                            else if (i == 5)
                            {
                                label = "Quantity";
                                ushort qty = (ushort)((rawBytes[4] << 8) | rawBytes[5]);
                                meaning = $"Số lượng cần đọc (Byte thấp): 0x{rawBytes[i]:X2} ({qty} thanh ghi)";
                            }
                        }
                        else // Response
                        {
                            if (i == 2)
                            {
                                label = "Byte Count";
                                meaning = $"Số byte dữ liệu phản hồi: {rawBytes[i]} bytes";
                            }
                            else
                            {
                                int byteOffset = i - 3;
                                int regIndex = byteOffset / 2;
                                label = "Data Value";
                                meaning = $"Dữ liệu thanh ghi #{regIndex + 1}: 0x{rawBytes[i]:X2}";
                            }
                        }
                    }
                    else if (fc == 0x05 || fc == 0x06)
                    {
                        if (i == 2 || i == 3)
                        {
                            label = "Start Address";
                            meaning = $"Địa chỉ thanh ghi: 0x{rawBytes[i]:X2}";
                        }
                        else
                        {
                            label = "Data Value";
                            meaning = $"Giá trị ghi: 0x{rawBytes[i]:X2}";
                        }
                    }
                    else if (fc == 0x0F || fc == 0x10)
                    {
                        if (isRequest)
                        {
                            if (i == 2 || i == 3) label = "Start Address";
                            else if (i == 4 || i == 5) label = "Quantity";
                            else if (i == 6)
                            {
                                label = "Byte Count";
                                meaning = $"Số byte ghi: {rawBytes[i]} bytes";
                            }
                            else label = "Data Value";
                        }
                        else
                        {
                            if (i == 2 || i == 3) label = "Start Address";
                            else if (i == 4 || i == 5) label = "Quantity";
                        }
                    }
                    else if ((fc & 0x80) != 0 && i == 2)
                    {
                        label = "Exception Code";
                        meaning = GetExceptionMeaning(rawBytes[i]);
                    }

                    parsedBytes.Add(new ParsedByteItem
                    {
                        HexValue = rawBytes[i].ToString("X2"),
                        Category = label,
                        Meaning = meaning,
                        BackgroundColor = ParsedByteItem.OrangeBrush,
                        ColorHex = "#F59E0B",
                        ByteIndex = i
                    });
                }
            }

            // 2 Byte cuối (CRC): Cắt 2 byte cuối cùng. Thêm vào list với Category="Mã kiểm tra CRC-16",
            // Meaning=(Tính CRC xem đúng hay sai, nếu đúng ghi "Hợp lệ", sai ghi "Lỗi CRC"), Color=#8B5CF6 (Purple).
            string crcMeaning = isCrcOk ? "Hợp lệ" : "Lỗi CRC";

            parsedBytes.Add(new ParsedByteItem
            {
                HexValue = rawBytes[len - 2].ToString("X2"),
                Category = "Mã kiểm tra CRC-16",
                Meaning = crcMeaning,
                BackgroundColor = ParsedByteItem.PurpleBrush,
                ColorHex = "#8B5CF6",
                ByteIndex = len - 2
            });

            parsedBytes.Add(new ParsedByteItem
            {
                HexValue = rawBytes[len - 1].ToString("X2"),
                Category = "Mã kiểm tra CRC-16",
                Meaning = crcMeaning,
                BackgroundColor = ParsedByteItem.PurpleBrush,
                ColorHex = "#8B5CF6",
                ByteIndex = len - 1
            });

            // Gán mảng parsedBytes vừa tạo vào thuộc tính ParsedBytes của NetworkFrameItem
            item.ParsedBytes = parsedBytes;

            return item;
        }

        /// <summary>
        /// Bí danh cho ParseNetworkFrame để tương thích mọi lệnh gọi
        /// </summary>
        public NetworkFrameItem ParseToNetworkFrame(byte[] rawBytes, string direction = "Rx", int sequenceNumber = 1)
            => ParseNetworkFrame(rawBytes, direction, sequenceNumber);

        /// <summary>
        /// Trích xuất danh sách ParsedByteItem từ mảng byte thô phục vụ UI Hovering
        /// </summary>
        public ObservableCollection<ParsedByteItem> DeconstructModbusBytes(byte[] rawBytes, string direction = "Rx")
        {
            var frame = ParseNetworkFrame(rawBytes, direction);
            return frame.ParsedBytes;
        }

        public List<UartBitItem> DeconstructToUartBits(byte[] frameBytes, Parity parity = Parity.None, StopBits stopBits = StopBits.One)
        {
            var bitList = new List<UartBitItem>();
            if (frameBytes == null || frameBytes.Length == 0) return bitList;

            int globalBitIndex = 0;
            const double HighVoltage = 3.3;
            const double LowVoltage = 0.0;

            for (int byteIdx = 0; byteIdx < frameBytes.Length; byteIdx++)
            {
                byte currentByte = frameBytes[byteIdx];
                string byteRole = GetByteRoleDescription(byteIdx, currentByte, frameBytes);

                // 1. START BIT (Logic 0 / SPACE / 0.0V)
                bitList.Add(new UartBitItem(
                    bitIndex: globalBitIndex++,
                    bitType: UartBitType.Start,
                    logicLevel: false,
                    voltageEstimate: LowVoltage,
                    description: $"Byte {byteIdx} ({byteRole}) -> START BIT [Logic 0 / 0.0V]",
                    byteIndex: byteIdx,
                    bitInByte: -1
                ));

                // 2. 8 DATA BITS (LSB-First: bit 0 đến bit 7)
                int onesCount = 0;
                for (int bitPos = 0; bitPos < 8; bitPos++)
                {
                    bool isBitHigh = ((currentByte >> bitPos) & 0x01) == 1;
                    if (isBitHigh) onesCount++;

                    double bitVoltage = isBitHigh ? HighVoltage : LowVoltage;
                    string bitDesc = $"Byte {byteIdx} ({byteRole}) -> DATA BIT {bitPos} (LSB+{bitPos}): Giá trị = {(isBitHigh ? "1" : "0")} ({bitVoltage:F1}V)";

                    bitList.Add(new UartBitItem(
                        bitIndex: globalBitIndex++,
                        bitType: UartBitType.Data,
                        logicLevel: isBitHigh,
                        voltageEstimate: bitVoltage,
                        description: bitDesc,
                        byteIndex: byteIdx,
                        bitInByte: bitPos
                    ));
                }

                // 3. PARITY BIT
                if (parity != Parity.None)
                {
                    bool parityBitVal = parity switch
                    {
                        Parity.Even => (onesCount % 2 != 0),
                        Parity.Odd => (onesCount % 2 == 0),
                        Parity.Mark => true,
                        Parity.Space => false,
                        _ => false
                    };

                    double parityVoltage = parityBitVal ? HighVoltage : LowVoltage;
                    bitList.Add(new UartBitItem(
                        bitIndex: globalBitIndex++,
                        bitType: UartBitType.Parity,
                        logicLevel: parityBitVal,
                        voltageEstimate: parityVoltage,
                        description: $"Byte {byteIdx} ({byteRole}) -> PARITY BIT ({parity}): Giá trị = {(parityBitVal ? "1" : "0")} ({parityVoltage:F1}V)",
                        byteIndex: byteIdx,
                        bitInByte: -1
                    ));
                }

                // 4. STOP BIT(S) (Logic 1 / MARK / 3.3V)
                int stopBitCount = (stopBits == StopBits.Two) ? 2 : 1;
                for (int stopIdx = 1; stopIdx <= stopBitCount; stopIdx++)
                {
                    string stopDesc = (stopBitCount == 1)
                        ? $"Byte {byteIdx} ({byteRole}) -> STOP BIT [Logic 1 / 3.3V]"
                        : $"Byte {byteIdx} ({byteRole}) -> STOP BIT {stopIdx} [Logic 1 / 3.3V]";

                    bitList.Add(new UartBitItem(
                        bitIndex: globalBitIndex++,
                        bitType: UartBitType.Stop,
                        logicLevel: true,
                        voltageEstimate: HighVoltage,
                        description: stopDesc,
                        byteIndex: byteIdx,
                        bitInByte: -1
                    ));
                }
            }

            return bitList;
        }

        /// <summary>
        /// Sinh mảng tín hiệu vật lý đa kênh thời gian thực: TTL (0/3.3V), RS-232 (+12V/-12V), RS-485 Kênh A/B và Vi sai V_AB
        /// </summary>
        public PhysicalSignalData GeneratePhysicalSignals(List<UartBitItem> bits, int baudRate, double sampleRate = 100000)
        {
            var result = new PhysicalSignalData();
            if (bits == null || bits.Count == 0 || baudRate <= 0) return result;

            double bitPeriod = 1.0 / baudRate;
            result.BitPeriod = bitPeriod;
            result.T35DurationSeconds = CalculateT35Seconds(baudRate, CurrentParity, CurrentStopBits);

            var tList = new List<double>();
            var ttlList = new List<double>();
            var rs232List = new List<double>();
            var rs485AList = new List<double>();
            var rs485BList = new List<double>();
            var rs485DiffList = new List<double>();

            double currentTime = 0.0;

            // 1. Khoảng nghỉ IDLE ban đầu trước khung tin (1 bit period)
            AddSignalPoint(currentTime, 3.3, -12.0, 2.0, 3.0, -1.0);
            currentTime += bitPeriod;
            AddSignalPoint(currentTime, 3.3, -12.0, 2.0, 3.0, -1.0);

            // 2. Từng bit trong khung tin
            for (int i = 0; i < bits.Count; i++)
            {
                var bit = bits[i];
                result.BitTransitionTimes.Add(currentTime);

                // Tính toán mức điện áp theo định nghĩa chuẩn:
                // TTL: 0 -> 0.0V, 1 -> +3.3V
                double vTtl = bit.LogicLevel ? 3.3 : 0.0;

                // RS-232: 0 -> +12.0V (SPACE/START), 1 -> -12.0V (MARK/IDLE)
                double vRs232 = bit.LogicLevel ? -12.0 : +12.0;

                // RS-485 Kênh A: 1 -> 2.0V, 0 -> 3.5V
                double vA = bit.LogicLevel ? 2.0 : 3.5;

                // RS-485 Kênh B: 1 -> 3.0V, 0 -> 1.5V
                double vB = bit.LogicLevel ? 3.0 : 1.5;

                // RS-485 Vi Sai V_AB = V_A - V_B: 1 -> -1.0V (Mark), 0 -> +2.0V (Space)
                double vDiff = vA - vB;

                // Cạnh đứng chuyển tiếp
                AddSignalPoint(currentTime, vTtl, vRs232, vA, vB, vDiff);

                // Cạnh ngang duy trì trong chu kỳ bit
                double nextTime = currentTime + bitPeriod;
                AddSignalPoint(nextTime, vTtl, vRs232, vA, vB, vDiff);

                // Ghi nhận nhãn bit
                string label = bit.BitType switch
                {
                    UartBitType.Start => "START",
                    UartBitType.Data => $"D{bit.BitInByte}",
                    UartBitType.Parity => "PARITY",
                    UartBitType.Stop => "STOP",
                    _ => "IDLE"
                };
                result.BitLabels.Add((currentTime + bitPeriod / 2.0, label, bit.BitType, bit.ByteIndex));

                currentTime = nextTime;
            }

            result.BitTransitionTimes.Add(currentTime);

            // 3. Khoảng nghỉ t3.5 kết thúc khung truyền
            double idleEnd = currentTime + Math.Max(bitPeriod * 2, result.T35DurationSeconds);
            AddSignalPoint(currentTime, 3.3, -12.0, 2.0, 3.0, -1.0);
            AddSignalPoint(idleEnd, 3.3, -12.0, 2.0, 3.0, -1.0);

            result.TimeArray = tList.ToArray();
            result.VoltageTTL = ttlList.ToArray();
            result.VoltageRS232 = rs232List.ToArray();
            result.VoltageRS485_A = rs485AList.ToArray();
            result.VoltageRS485_B = rs485BList.ToArray();
            result.VoltageRS485_Diff = rs485DiffList.ToArray();

            return result;

            void AddSignalPoint(double t, double ttl, double rs232, double va, double vb, double vdiff)
            {
                tList.Add(t);
                ttlList.Add(ttl);
                rs232List.Add(rs232);
                rs485AList.Add(va);
                rs485BList.Add(vb);
                rs485DiffList.Add(vdiff);
            }
        }

        /// <summary>
        /// Tính toán khoảng thời gian khoảng lặng t3.5 tiêu chuẩn giữa 2 khung Modbus: >= 3.5 ký tự (3.5 * 11 * T_bit)
        /// </summary>
        public double CalculateT35Seconds(int baudRate, Parity parity = Parity.None, StopBits stopBits = StopBits.One)
        {
            if (baudRate <= 0) return 0.00175; // 1.75 ms mặc định

            int bitsPerChar = 1 + 8 + (parity != Parity.None ? 1 : 0) + (stopBits == StopBits.Two ? 2 : 1);
            double tBit = 1.0 / baudRate;
            double t35Calculated = 3.5 * bitsPerChar * tBit;

            // Theo tiêu chuẩn Modbus RTU: Với baudrate > 19200 bps, t3.5 cố định là 1.75 ms (1750 us)
            if (baudRate > 19200)
            {
                return 0.001750;
            }

            return t35Calculated;
        }

        /// <summary>
        /// Bẫy lỗi sư phạm: Đảo 1 bit bất kỳ trong khung Modbus gốc và phân tích cơ chế bắt lỗi của thuật toán CRC-16
        /// </summary>
        public ErrorInjectionResult InjectBitError(byte[] originalFrame, int byteIndex, int bitIndex)
        {
            var result = new ErrorInjectionResult
            {
                OriginalFrame = originalFrame != null ? (byte[])originalFrame.Clone() : Array.Empty<byte>(),
                InjectedByteIndex = byteIndex,
                InjectedBitIndex = bitIndex
            };

            if (originalFrame == null || originalFrame.Length < 4)
            {
                result.DiagnosticExplanation = "[LỖI] Khung tin rỗng hoặc không đủ độ dài tối thiểu 4 bytes để chèn lỗi.";
                return result;
            }

            // Giới hạn chỉ số byte và bit an toàn
            int safeByteIdx = Math.Clamp(byteIndex, 0, originalFrame.Length - 1);
            int safeBitIdx = Math.Clamp(bitIndex, 0, 7);

            byte[] corrupted = (byte[])originalFrame.Clone();
            result.OriginalByteValue = originalFrame[safeByteIdx];

            // Thực hiện đảo bit tại vị trí chỉ định
            corrupted[safeByteIdx] ^= (byte)(1 << safeBitIdx);
            result.CorruptedByteValue = corrupted[safeByteIdx];
            result.CorruptedFrame = corrupted;

            // 2 byte CRC gốc nhận được từ phía Master
            result.OriginalCrc = (ushort)(originalFrame[originalFrame.Length - 2] | (originalFrame[originalFrame.Length - 1] << 8));
            result.ReceivedCrcInCorruptedFrame = (ushort)(corrupted[corrupted.Length - 2] | (corrupted[corrupted.Length - 1] << 8));

            // Tính toán lại CRC-16 trên mảng byte đã bị lỗi
            result.RecalculatedCrc = CalculateModbusCrc16(corrupted, corrupted.Length - 2);
            result.IsCrcValid = (result.ReceivedCrcInCorruptedFrame == result.RecalculatedCrc);

            result.CorruptedModbusFrame = ParseModbusFrame(corrupted);

            // Sinh chuỗi phân tích sư phạm chuyên sâu
            string byteRole = GetByteRoleDescription(safeByteIdx, result.OriginalByteValue, originalFrame);
            result.DiagnosticExplanation =
                $"[MINH HỌA SƯ PHẠM BẪY LỖI TRUYỀN DẪN CRC-16]\n" +
                $"------------------------------------------------------------\n" +
                $"- Vị trí chèn lỗi: Byte [{safeByteIdx}] ({byteRole}), Bit thứ [{safeBitIdx}]\n" +
                $"- Giá trị Byte ban đầu: 0x{result.OriginalByteValue:X2} (Nhị phân: {Convert.ToString(result.OriginalByteValue, 2).PadLeft(8, '0')})\n" +
                $"- Giá trị Byte sau khi bị đảo: 0x{result.CorruptedByteValue:X2} (Nhị phân: {Convert.ToString(result.CorruptedByteValue, 2).PadLeft(8, '0')})\n" +
                $"- Mã CRC-16 ban đầu của khung: 0x{result.OriginalCrc:X4}\n" +
                $"- Mã CRC-16 tính toán lại trên dữ liệu lỗi: 0x{result.RecalculatedCrc:X4}\n" +
                $"- Kết quả kiểm tra toàn vẹn: {(result.IsCrcValid ? "HỢP LỆ" : "PHÁT HIỆN LỖI (CRC MISMATCH)")}\n" +
                $"- Nguyên lý: Đa thức sinh 0xA001 của thuật toán Modbus CRC-16 nhạy cảm với mọi lỗi đảo bit đơn lẻ (Single-bit error) và lỗi chùm (Burst errors <= 16 bits), giúp Slave/Master từ chối ngay lập tức khung tin bị can nhiễu vật lý trên cáp RS-485.";

            return result;
        }

        #region Sliding Window De-fragmentation

        /// <summary>
        /// Thuật toán Sliding Window De-fragmentation:
        /// Nhận buffer thô (có thể chứa nhiều gói tin dính chùm do đọc nhanh hoặc lẫn rác),
        /// trượt cửa sổ và dùng kiểm tra CRC-16 để tách rời từng gói tin Modbus RTU hợp lệ.
        /// </summary>
        /// <param name="buffer">Mảng byte nhận được từ cổng nối tiếp (COM).</param>
        /// <returns>Danh sách các mảng byte đại diện cho từng khung tin đã được tách rời độc lập.</returns>
        public List<byte[]> DefragmentFrames(byte[] buffer)
        {
            var validFrames = new List<byte[]>();
            if (buffer == null || buffer.Length < 5) return validFrames;

            int i = 0;

            // Khung tin Modbus RTU ngắn nhất là 5 bytes (Ví dụ: Gói báo lỗi Exception: SlaveID, FC, ErrCode, CRC_L, CRC_H)
            while (i <= buffer.Length - 5)
            {
                byte slaveId = buffer[i];
                // Địa chỉ Slave hợp lệ: 0 (Broadcast) hoặc 1..247 (Unicast trạm)
                if (slaveId > 247)
                {
                    i++;
                    continue;
                }

                int expectedLength = GetExpectedLength(buffer, i);

                // Nếu dự đoán được chiều dài và không bị tràn mảng
                if (expectedLength >= 5 && (i + expectedLength) <= buffer.Length)
                {
                    byte[] tempFrame = new byte[expectedLength];
                    Array.Copy(buffer, i, tempFrame, 0, expectedLength);

                    // Dùng VerifyCrc16Flexible để chấp nhận cả khung đảo byte TK4S
                    if (Crc16Utility.VerifyCrc16Flexible(tempFrame))
                    {
                        validFrames.Add(tempFrame);
                        i += expectedLength; // Nhảy vọt qua gói tin vừa tìm thấy
                        continue;
                    }
                }

                // Dự phòng: Với các hàm đọc (FC 0x01..0x04) hoặc ghi nhiều (FC 0x0F..0x10),
                // nếu chiều dài dự kiến ban đầu không khớp CRC, thử phương án đối ứng (Request 8 bytes)
                byte fc = buffer[i + 1];
                if ((fc == 0x01 || fc == 0x02 || fc == 0x03 || fc == 0x04 || fc == 0x0F || fc == 0x10) && expectedLength != 8 && (i + 8) <= buffer.Length)
                {
                    byte[] tempFrame = new byte[8];
                    Array.Copy(buffer, i, tempFrame, 0, 8);
                    if (Crc16Utility.VerifyCrc16Flexible(tempFrame))
                    {
                        validFrames.Add(tempFrame);
                        i += 8;
                        continue;
                    }
                }

                // Nếu CRC sai hoặc không đoán được, trượt cửa sổ đi 1 byte để dò tìm Header tiếp theo
                i++;
            }

            return validFrames;
        }

        /// <summary>
        /// Hàm dự đoán chiều dài khung tin dựa trên luật của giao thức Modbus RTU.
        /// </summary>
        /// <param name="buffer">Mảng byte dữ liệu.</param>
        /// <param name="startIndex">Vị trí bắt đầu của khung tin.</param>
        /// <returns>Chiều dài dự kiến (bytes); trả về 0 nếu không nhận diện được.</returns>
        public int GetExpectedLength(byte[] buffer, int startIndex)
        {
            if (buffer == null || startIndex + 1 >= buffer.Length) return 0;

            byte functionCode = buffer[startIndex + 1];

            // 1. Phản hồi lỗi (Exception: FC >= 0x80)
            if (functionCode >= 0x80) return 5;

            // 2. Nhóm lệnh Đọc (H01, H02, H03, H04)
            if (functionCode == 0x01 || functionCode == 0x02 || functionCode == 0x03 || functionCode == 0x04)
            {
                // Yêu cầu (Request) luôn có 8 bytes: [SlaveID(1)] + [FC(1)] + [StartAddr(2)] + [Count(2)] + [CRC(2)]
                // Phản hồi (Response) = 3 bytes header + [Byte báo độ dài] + 2 bytes CRC = 5 + ByteCount
                if (startIndex + 2 < buffer.Length)
                {
                    int byteCount = buffer[startIndex + 2];
                    int responseLength = 5 + byteCount;

                    // Thử cắt theo Response trước nếu kích thước hợp lý (1..250 bytes)
                    if (byteCount > 0 && byteCount <= 250 && (startIndex + responseLength) <= buffer.Length)
                    {
                        byte[] temp = new byte[responseLength];
                        Array.Copy(buffer, startIndex, temp, 0, responseLength);
                        if (Crc16Utility.VerifyCrc16Flexible(temp))
                        {
                            return responseLength;
                        }
                    }
                }

                return 8; // Mặc định thử nghiệm Request
            }

            // 3. Nhóm lệnh Ghi đơn (H05 Write Single Coil, H06 Write Single Register)
            if (functionCode == 0x05 || functionCode == 0x06) return 8;

            // 4. Nhóm lệnh Ghi nhiều (H0F Write Multiple Coils, H10 Write Multiple Registers)
            if (functionCode == 0x0F || functionCode == 0x10)
            {
                if (startIndex + 6 < buffer.Length)
                {
                    int byteCount = buffer[startIndex + 6];
                    int requestLength = 9 + byteCount;
                    if (byteCount > 0 && byteCount <= 250 && (startIndex + requestLength) <= buffer.Length)
                    {
                        byte[] temp = new byte[requestLength];
                        Array.Copy(buffer, startIndex, temp, 0, requestLength);
                        if (Crc16Utility.VerifyCrc16Flexible(temp))
                        {
                            return requestLength;
                        }
                    }
                }

                return 8; // Mặc định Response 8 bytes
            }

            return 0; // Không nhận diện được
        }

        #endregion

        public ushort CalculateModbusCrc16(byte[] data, int length)
        {
            return Crc16Utility.CalculateCRC16(data, 0, length);
        }

        public bool ValidateCrc(byte[] frameBytes)
        {
            return Crc16Utility.VerifyCrc16Flexible(frameBytes);
        }

        /// <summary>
        /// Xác định hướng truyền (Nguồn -> Đích) và chuỗi ý nghĩa bóc tách dựa trên cấu trúc khung tin Modbus RTU.
        /// Đọc byte Function Code (byte 2). Nếu là 0x03 hoặc 0x04:
        /// - frameLength == 8: Lệnh Request -> Đặt hướng "Master → Trạm #[ID]", ý nghĩa "Hỏi đọc thanh ghi..."
        /// - frameLength != 8 (hoặc byte 3 là số byte dữ liệu): Lệnh Response -> Đặt hướng "Trạm #[ID] → Master", ý nghĩa "Phản hồi dữ liệu..."
        /// </summary>
        public (string SourceDestination, string ParsedSummary) ParseFrameDirectionAndSummary(byte[] frameBytes)
        {
            if (frameBytes == null || frameBytes.Length < 4)
            {
                return ("RS-485 Bus", "Khung tin không hợp lệ / Chưa đủ độ dài tối thiểu Modbus RTU (4 bytes)");
            }

            byte slaveId = frameBytes[0];
            byte fc = frameBytes[1];
            int frameLength = frameBytes.Length;

            // 1. Phản hồi báo lỗi Exception từ trạm Slave (FC >= 0x80)
            if ((fc & 0x80) != 0)
            {
                byte errCode = frameLength >= 3 ? frameBytes[2] : (byte)0;
                string errDesc = GetExceptionMeaning(errCode);
                return ($"Trạm #{slaveId} → Master", $"Phản hồi lỗi ngoại lệ từ trạm #{slaveId}: Mã 0x{errCode:X2} ({errDesc})");
            }

            // 2. Nhóm hàm đọc thanh ghi: 0x03 (Read Holding Registers) hoặc 0x04 (Read Input Registers)
            if (fc == 0x03 || fc == 0x04)
            {
                string fcName = fc == 0x03 ? "Holding Registers" : "Input Registers";

                // Nếu frameLength == 8: Đây chắc chắn là lệnh Request từ Master
                if (frameLength == 8)
                {
                    ushort startAddr = (ushort)((frameBytes[2] << 8) | frameBytes[3]);
                    ushort regCount = (ushort)((frameBytes[4] << 8) | frameBytes[5]);
                    string srcDest = $"Master → Trạm #{slaveId}";
                    string summary = $"Hỏi đọc thanh ghi ({fcName}): {regCount} thanh ghi từ địa chỉ 0x{startAddr:X4} (Dec {startAddr})";
                    return (srcDest, summary);
                }
                // Nếu frameLength != 8 (hoặc byte thứ 3 chính là số lượng byte dữ liệu trả về): Đây là lệnh Response từ Slave
                else
                {
                    byte byteCount = frameLength >= 3 ? frameBytes[2] : (byte)0;
                    string srcDest = $"Trạm #{slaveId} → Master";
                    int regCount = byteCount / 2;
                    string summary;

                    if (byteCount >= 4 && frameBytes.Length >= 3 + byteCount)
                    {
                        ushort reg0 = (ushort)((frameBytes[3] << 8) | frameBytes[4]);
                        ushort reg1 = (ushort)((frameBytes[5] << 8) | frameBytes[6]);
                        double tempVal = Math.Round(reg1 / 10.0, 1);
                        summary = $"Phản hồi ({fcName}): {byteCount} bytes [Tốc độ: {reg0} RPM, Nhiệt độ: {tempVal:F1} °C]";
                    }
                    else if (byteCount == 2 && frameBytes.Length >= 5)
                    {
                        ushort reg0 = (ushort)((frameBytes[3] << 8) | frameBytes[4]);
                        if (reg0 >= 100 && reg0 <= 1500)
                        {
                            double tempVal = Math.Round(reg0 / 10.0, 1);
                            summary = $"Phản hồi ({fcName}): 2 bytes [Nhiệt độ: {tempVal:F1} °C]";
                        }
                        else
                        {
                            summary = $"Phản hồi ({fcName}): 2 bytes [Giá trị: {reg0}]";
                        }
                    }
                    else
                    {
                        summary = $"Phản hồi dữ liệu ({fcName}): {byteCount} bytes ({regCount} thanh ghi)";
                    }

                    return (srcDest, summary);
                }
            }

            // 3. Nhóm hàm đọc bit: 0x01 (Read Coils) hoặc 0x02 (Read Discrete Inputs)
            if (fc == 0x01 || fc == 0x02)
            {
                string fcName = fc == 0x01 ? "Coils" : "Discrete Inputs";
                if (frameLength == 8)
                {
                    ushort startAddr = (ushort)((frameBytes[2] << 8) | frameBytes[3]);
                    ushort bitCount = (ushort)((frameBytes[4] << 8) | frameBytes[5]);
                    return ($"Master → Trạm #{slaveId}", $"Hỏi đọc {fcName}: {bitCount} điểm từ địa chỉ 0x{startAddr:X4} (Dec {startAddr})");
                }
                else
                {
                    byte byteCount = frameLength >= 3 ? frameBytes[2] : (byte)0;
                    return ($"Trạm #{slaveId} → Master", $"Phản hồi dữ liệu ({fcName}): {byteCount} bytes bit states");
                }
            }

            // 4. Nhóm hàm ghi đơn: 0x05 (Write Single Coil), 0x06 (Write Single Register)
            // Khung 8 byte Master gửi Query và bản sao Echo của Slave có dạng giống hệt nhau.
            // Mặc định coi frameLength == 8 là LỆNH GHI từ Master (giống reference/demo),
            // frameLength != 8 mới là Echo trả về từ Slave.
            if (fc == 0x06 && frameLength >= 6)
            {
                bool isMasterWrite = (frameLength == 8);
                ushort regAddr = (ushort)((frameBytes[2] << 8) | frameBytes[3]);
                ushort regVal = (ushort)((frameBytes[4] << 8) | frameBytes[5]);
                string extra = (regAddr == 1 || (regVal >= 100 && regVal <= 1500))
                    ? $" (Nhiệt độ: {(regVal / 10.0):0.0} °C)"
                    : "";
                return isMasterWrite
                    ? ($"Master → Trạm #{slaveId}", $"Ghi thanh ghi đơn (0x06): Địa chỉ 0x{regAddr:X4} = {regVal}{extra} (Dec {regVal})")
                    : ($"Trạm #{slaveId} → Master", $"Xác nhận ghi (0x06) Echo: Địa chỉ 0x{regAddr:X4} = {regVal}{extra}");
            }
            if (fc == 0x05 && frameLength >= 6)
            {
                bool isMasterWrite = (frameLength == 8);
                ushort coilAddr = (ushort)((frameBytes[2] << 8) | frameBytes[3]);
                ushort coilVal = (ushort)((frameBytes[4] << 8) | frameBytes[5]);
                string state = (coilVal == 0xFF00) ? "ON (0xFF00)" : ((coilVal == 0x0000) ? "OFF (0x0000)" : $"0x{coilVal:X4}");
                return isMasterWrite
                    ? ($"Master → Trạm #{slaveId}", $"Ghi Coil đơn (0x05): Địa chỉ 0x{coilAddr:X4} = {state}")
                    : ($"Trạm #{slaveId} → Master", $"Xác nhận ghi (0x05) Echo: Địa chỉ 0x{coilAddr:X4} = {state}");
            }

            // 5. Nhóm hàm ghi nhiều: 0x0F (Write Multiple Coils), 0x10 (Write Multiple Registers)
            if (fc == 0x0F || fc == 0x10)
            {
                string targetType = fc == 0x0F ? "Coils" : "Holding Registers";
                if (frameLength > 8)
                {
                    ushort startAddr = (ushort)((frameBytes[2] << 8) | frameBytes[3]);
                    ushort qty = (ushort)((frameBytes[4] << 8) | frameBytes[5]);
                    byte byteCount = frameLength >= 7 ? frameBytes[6] : (byte)0;
                    return ($"Master → Trạm #{slaveId}", $"Ghi nhiều {targetType}: {qty} đối tượng từ địa chỉ 0x{startAddr:X4} ({byteCount} bytes payload)");
                }
                else
                {
                    ushort startAddr = frameLength >= 4 ? (ushort)((frameBytes[2] << 8) | frameBytes[3]) : (ushort)0;
                    ushort qty = frameLength >= 6 ? (ushort)((frameBytes[4] << 8) | frameBytes[5]) : (ushort)0;
                    return ($"Trạm #{slaveId} → Master", $"Xác nhận ghi {qty} {targetType} từ địa chỉ 0x{startAddr:X4}");
                }
            }

            // Mặc định
            return ($"Trạm #{slaveId} ⇄ Master", $"Trạm #{slaveId}, {GetFunctionName(fc)}, Độ dài {frameLength} bytes");
        }

        public static string GetExceptionMeaning(byte exceptionCode)
        {
            return exceptionCode switch
            {
                0x01 => "Illegal Function (0x01)",
                0x02 => "Illegal Data Address (0x02)",
                0x03 => "Illegal Data Value (0x03)",
                0x04 => "Slave Device Failure (0x04)",
                0x05 => "Acknowledge (0x05)",
                0x06 => "Slave Device Busy (0x06)",
                0x08 => "Memory Parity Error (0x08)",
                0x0A => "Gateway Path Unavailable (0x0A)",
                0x0B => "Gateway Target Device Failed to Respond (0x0B)",
                _ => $"Unknown Exception (0x{exceptionCode:X2})"
            };
        }

        public void ResetBuffer()
        {
            lock (_bufferLock)
            {
                _rxBuffer.Clear();
            }
        }

        #endregion

        #region Helper Methods

        private static string GetFunctionName(byte functionCode)
        {
            return functionCode switch
            {
                0x01 => "Read Coils (0x01)",
                0x02 => "Read Discrete Inputs (0x02)",
                0x03 => "Read Holding Registers (0x03)",
                0x04 => "Read Input Registers (0x04)",
                0x05 => "Write Single Coil (0x05)",
                0x06 => "Write Single Register (0x06)",
                0x07 => "Read Exception Status (0x07)",
                0x0F => "Write Multiple Coils (0x0F / 15)",
                0x10 => "Write Multiple Registers (0x10 / 16)",
                0x11 => "Report Server ID (0x11 / 17)",
                0x16 => "Mask Write Register (0x16 / 22)",
                0x17 => "Read/Write Multiple Registers (0x17 / 23)",
                _ when (functionCode & 0x80) != 0 => $"Exception Response (0x{functionCode:X2})",
                _ => $"Unknown Function (0x{functionCode:X2})"
            };
        }

        private static string GetByteRoleDescription(int byteIdx, byte byteVal, byte[] frame)
        {
            if (byteIdx == 0) return $"Slave ID: 0x{byteVal:X2}";
            if (byteIdx == 1) return $"Function Code: 0x{byteVal:X2}";
            if (byteIdx == frame.Length - 2) return $"CRC-16 Low Byte: 0x{byteVal:X2}";
            if (byteIdx == frame.Length - 1) return $"CRC-16 High Byte: 0x{byteVal:X2}";

            return $"Data Payload [{byteIdx - 2}]: 0x{byteVal:X2}";
        }

        private static string GeneratePayloadSummary(byte functionCode, byte[] payload)
        {
            if (payload == null || payload.Length == 0) return "No Payload";

            if ((functionCode & 0x80) != 0)
            {
                byte exceptionCode = payload[0];
                string exDesc = exceptionCode switch
                {
                    0x01 => "01 (Illegal Function)",
                    0x02 => "02 (Illegal Data Address)",
                    0x03 => "03 (Illegal Data Value)",
                    0x04 => "04 (Slave Device Failure)",
                    0x05 => "05 (Acknowledge)",
                    0x06 => "06 (Slave Device Busy)",
                    0x08 => "08 (Memory Parity Error)",
                    0x0A => "0A (Gateway Path Unavailable)",
                    0x0B => "0B (Gateway Target Device Failed to Respond)",
                    _ => $"0x{exceptionCode:X2} (Unknown Exception)"
                };
                return $"Exception Code: {exDesc}";
            }

            try
            {
                switch (functionCode)
                {
                    case 0x01:
                    case 0x02:
                    case 0x03:
                    case 0x04:
                        if (payload.Length == 4)
                        {
                            ushort startAddr = (ushort)((payload[0] << 8) | payload[1]);
                            ushort quantity = (ushort)((payload[2] << 8) | payload[3]);
                            return $"Request -> Start Address: {startAddr} (0x{startAddr:X4}), Quantity: {quantity}";
                        }
                        else if (payload.Length >= 1 && payload[0] == payload.Length - 1)
                        {
                            byte byteCount = payload[0];
                            return $"Response -> Byte Count: {byteCount}, Raw Hex: {BitConverter.ToString(payload, 1).Replace("-", " ")}";
                        }
                        break;

                    case 0x05:
                        if (payload.Length == 4)
                        {
                            ushort outputAddr = (ushort)((payload[0] << 8) | payload[1]);
                            ushort outputVal = (ushort)((payload[2] << 8) | payload[3]);
                            string state = (outputVal == 0xFF00) ? "ON (0xFF00)" : (outputVal == 0x0000 ? "OFF (0x0000)" : $"0x{outputVal:X4}");
                            return $"Output Address: {outputAddr} (0x{outputAddr:X4}), State: {state}";
                        }
                        break;

                    case 0x06:
                        if (payload.Length == 4)
                        {
                            ushort regAddr = (ushort)((payload[0] << 8) | payload[1]);
                            ushort regVal = (ushort)((payload[2] << 8) | payload[3]);
                            return $"Register Address: {regAddr} (0x{regAddr:X4}), Value: {regVal} (0x{regVal:X4})";
                        }
                        break;

                    case 0x0F:
                    case 0x10:
                        if (payload.Length >= 4)
                        {
                            ushort startAddr = (ushort)((payload[0] << 8) | payload[1]);
                            ushort quantity = (ushort)((payload[2] << 8) | payload[3]);
                            if (payload.Length >= 5)
                            {
                                byte byteCount = payload[4];
                                return $"Start Address: {startAddr}, Quantity: {quantity}, Byte Count: {byteCount}";
                            }
                            return $"Start Address: {startAddr}, Quantity: {quantity}";
                        }
                        break;
                }
            }
            catch
            {
            }

            return $"Payload ({payload.Length} bytes): {BitConverter.ToString(payload).Replace("-", " ")}";
        }

        #endregion
    }
}
