using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Media;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Model đại diện cho một khung tin Modbus RTU trên DataGrid và phục vụ tính năng Hovering bóc tách cấu trúc byte.
    /// Kế thừa NetworkFrameItem để tương thích hoàn toàn với ScottPlot, dịch vụ RMT và hệ thống cơ sở.
    /// </summary>
    public class ModbusFrameItem : NetworkFrameItem
    {
        #region Thông tin tóm tắt cho DataGrid

        /// <summary>
        /// Thời gian nhận/gửi khung tin (Định dạng HH:mm:ss.fff)
        /// </summary>
        public string Time => TimeString;

        /// <summary>
        /// Chiều truyền thông: "Tx" (Master gửi) hoặc "Rx" (Slave phản hồi)
        /// </summary>
        public string TxRx => Direction;

        /// <summary>
        /// Đối tượng truyền nhận: resolve thiết bị thật theo Slave ID (byte đầu khung RTU)
        /// qua ModbusDeviceRegistry: 2 → Delta VFD, 0 → Broadcast. Không nhận diện được → hiện "Trạm #N".
        /// </summary>
        public string ChannelStr
        {
            get
            {
                byte slaveId = RawBytes.Length > 0 ? RawBytes[0] : (byte)0;
                string device = slaveId switch
                {
                    0 => "Broadcast",
                    2 => "Delta VFD",
                    _ => ModbusDeviceRegistry.Resolve(slaveId)?.DeviceName ?? $"Trạm #{slaveId}"
                };
                return Direction == "Tx"
                    ? $"FX5U → {device} (Request/Poll)"
                    : $"{device} → FX5U (Response)";
            }
        }

        /// <summary>
        /// Mã hàm Modbus ngắn gọn (VD: "0x03", "0x06", "0x10")
        /// </summary>
        public string Function => FunctionCode;

        /// <summary>
        /// Ý nghĩa dữ liệu sau khi giải mã PDU
        /// </summary>
        public string Payload => ParsedSummary;

        /// <summary>
        /// Trạng thái kiểm tra toàn vẹn CRC-16 ("OK" hoặc "Lỗi CRC")
        /// </summary>
        public string CrcStatus => StatusText;

        #endregion

        public ModbusFrameItem()
        {
            Protocol = NetworkProtocolType.RS485;
        }

        public ModbusFrameItem(byte[] rawBytes, string direction = "Rx", int seqNum = 1) : this()
        {
            SequenceNumber = seqNum;
            Direction = direction;
            RawBytes = rawBytes ?? Array.Empty<byte>();
            RawHexString = RawBytes.Length > 0 ? BitConverter.ToString(RawBytes).Replace("-", " ") : string.Empty;
            Length = RawBytes.Length;
            DeconstructBytes();
        }

        /// <summary>
        /// Thực hiện phân rã mảng RawBytes thành danh sách ParsedByteItem kèm màu sắc và giải nghĩa sư phạm chi tiết.
        /// </summary>
        public void DeconstructBytes()
        {
            ParsedBytes.Clear();
            if (RawBytes == null || RawBytes.Length == 0) return;

            int len = RawBytes.Length;

            // Byte 0: Slave ID (Địa chỉ trạm)
            byte slaveId = RawBytes[0];
            string slaveDesc = slaveId == 2 ? "Địa chỉ của biến tần Delta VFD (Slave ID: 2)" :
                               slaveId == 0 ? "Địa chỉ Broadcast (Toàn mạng)" :
                               $"Địa chỉ Trạm #{slaveId}";

            ParsedBytes.Add(new ParsedByteItem(
                hexValue: slaveId.ToString("X2"),
                meaning: slaveDesc,
                category: "Slave Address",
                backgroundColor: ParsedByteItem.SlaveIdBrush,
                byteIndex: 0,
                tooltipDescription: $"[SLAVE ADDRESS] 0x{slaveId:X2} (Dec: {slaveId}). {slaveDesc}."
            ));

            if (len < 2) return;

            // Byte 1: Function Code (Mã hàm)
            byte funcCode = RawBytes[1];
            string funcDesc = ModbusDictionary.GetFunctionDescription(funcCode);
            ParsedBytes.Add(new ParsedByteItem(
                hexValue: funcCode.ToString("X2"),
                meaning: funcDesc,
                category: "Function Code",
                backgroundColor: ParsedByteItem.FunctionBrush,
                byteIndex: 1,
                tooltipDescription: $"[FUNCTION CODE] 0x{funcCode:X2}. {funcDesc}. " +
                                   $"Quy định hành vi đọc hoặc ghi dữ liệu trên bản đồ bộ nhớ Modbus."
            ));

            // Các Byte ở giữa (từ index 2 đến len - 3): Data Payload / PDU
            // Khung Modbus RTU tiêu chuẩn có tối thiểu 4 byte (Slave + Function + 2 byte CRC)
            if (len >= 4)
            {
                int payloadStart = 2;
                int payloadEnd = len - 3; // index của byte payload cuối cùng

                // Trường hợp đọc thanh ghi (Function 0x03, 0x04) Request: 8 bytes
                // [Slave] [Func] [StartAddr Hi] [StartAddr Lo] [Qty Hi] [Qty Lo] [CRC Lo] [CRC Hi]
                bool isReadQuery = (funcCode == 0x03 || funcCode == 0x04 || funcCode == 0x01 || funcCode == 0x02) && len == 8;

                // Trường hợp đọc thanh ghi Response:
                // [Slave] [Func] [ByteCount] [Data...] [CRC Lo] [CRC Hi]
                bool isReadResponse = (funcCode == 0x03 || funcCode == 0x04 || funcCode == 0x01 || funcCode == 0x02) && len > 4 && !isReadQuery;

                for (int i = payloadStart; i <= payloadEnd; i++)
                {
                    byte b = RawBytes[i];
                    string hex = b.ToString("X2");

                    if (isReadQuery)
                    {
                        if (i == 2)
                        {
                            ushort addr = (ushort)((RawBytes[2] << 8) | RawBytes[3]);
                            ParsedBytes.Add(new ParsedByteItem(hex, $"Địa chỉ bắt đầu (Hi: 0x{hex})", "Starting Address", ParsedByteItem.AddressBrush, i,
                                $"[START ADDRESS HI] Byte cao của địa chỉ thanh ghi: 0x{addr:X4} (Dec: {addr})."));
                        }
                        else if (i == 3)
                        {
                            ushort addr = (ushort)((RawBytes[2] << 8) | RawBytes[3]);
                            ParsedBytes.Add(new ParsedByteItem(hex, $"Địa chỉ bắt đầu (Lo: 0x{hex})", "Starting Address", ParsedByteItem.AddressBrush, i,
                                $"[START ADDRESS LO] Byte thấp của địa chỉ thanh ghi: 0x{addr:X4} (Dec: {addr})."));
                        }
                        else if (i == 4)
                        {
                            ushort qty = (ushort)((RawBytes[4] << 8) | RawBytes[5]);
                            ParsedBytes.Add(new ParsedByteItem(hex, $"Số lượng thanh ghi (Hi: 0x{hex})", "Quantity", ParsedByteItem.QuantityBrush, i,
                                $"[QUANTITY HI] Byte cao của số lượng thanh ghi cần đọc: {qty} Registers."));
                        }
                        else if (i == 5)
                        {
                            ushort qty = (ushort)((RawBytes[4] << 8) | RawBytes[5]);
                            ParsedBytes.Add(new ParsedByteItem(hex, $"Số lượng thanh ghi (Lo: 0x{hex})", "Quantity", ParsedByteItem.QuantityBrush, i,
                                $"[QUANTITY LO] Byte thấp của số lượng thanh ghi cần đọc: {qty} Registers."));
                        }
                    }
                    else if (isReadResponse && i == 2)
                    {
                        ParsedBytes.Add(new ParsedByteItem(hex, $"Số byte dữ liệu ({b} Bytes)", "Byte Count", ParsedByteItem.ByteCountBrush, i,
                            $"[BYTE COUNT] 0x{hex} ({b} bytes). Số byte dữ liệu thực tế được phản hồi từ Slave."));
                    }
                    else
                    {
                        ParsedBytes.Add(new ParsedByteItem(hex, $"Dữ liệu PDU Byte #{i - 2}: 0x{hex}", "Data Payload", ParsedByteItem.PayloadBrush, i,
                            $"[DATA PAYLOAD] Byte #{i - 2} mang giá trị đo hoặc cấu hình: 0x{hex} (Dec: {b})."));
                    }
                }
            }

            // 2 Byte cuối: CRC-16 Checksum (Low byte trước, High byte sau theo chuẩn Modbus)
            if (len >= 4)
            {
                byte crcLow = RawBytes[len - 2];
                byte crcHigh = RawBytes[len - 1];

                ParsedBytes.Add(new ParsedByteItem(
                    hexValue: crcLow.ToString("X2"),
                    meaning: "Mã kiểm tra CRC-16 (Byte thấp LSB)",
                    category: "CRC-16 (Low)",
                    backgroundColor: ParsedByteItem.CrcLowBrush,
                    byteIndex: len - 2,
                    tooltipDescription: $"[CRC-16 LSB] 0x{crcLow:X2}. Byte thấp của mã kiểm tra dư thừa vòng (Đa thức 0xA001)."
                ));

                ParsedBytes.Add(new ParsedByteItem(
                    hexValue: crcHigh.ToString("X2"),
                    meaning: $"Mã kiểm tra CRC-16 (Byte cao MSB) - {StatusText}",
                    category: "CRC-16 (High)",
                    backgroundColor: IsValid ? ParsedByteItem.CrcHighBrush : new SolidColorBrush(Color.FromRgb(239, 68, 68)),
                    byteIndex: len - 1,
                    tooltipDescription: $"[CRC-16 MSB] 0x{crcHigh:X2}. Byte cao của mã kiểm tra CRC-16. Trạng thái: {StatusText}."
                ));
            }
        }

        /// <summary>
        /// Tạo một ModbusFrameItem từ đối tượng NetworkFrameItem có sẵn và tự động bóc tách các byte.
        /// </summary>
        public static ModbusFrameItem FromNetworkFrame(NetworkFrameItem src)
        {
            if (src is ModbusFrameItem existing)
            {
                if (existing.ParsedBytes.Count == 0 && existing.RawBytes.Length > 0)
                {
                    existing.DeconstructBytes();
                }
                return existing;
            }

            var item = new ModbusFrameItem
            {
                SequenceNumber = src.SequenceNumber,
                Timestamp = src.Timestamp,
                Protocol = src.Protocol,
                Direction = src.Direction,
                Channel = src.Channel,
                SourceDestination = src.SourceDestination,
                FrameType = src.FrameType,
                Length = src.Length,
                RawBytes = src.RawBytes ?? Array.Empty<byte>(),
                RawHexString = src.RawHexString,
                ParsedSummary = src.ParsedSummary,
                IsValid = src.IsValid,
                StatusText = src.StatusText,
                BitStream = src.BitStream,
                RmtLevels = new List<int>(src.RmtLevels),
                RmtDurations = new List<int>(src.RmtDurations),
                UartConfigAutoDetected = src.UartConfigAutoDetected,
                InspectorLines = new List<string>(src.InspectorLines),

                // Mang theo kết quả giải mã sâu (Tầng 1 + 2) sang bản hiển thị của RS-485
                CrcDiagnostic = src.CrcDiagnostic,
                ErrorDiagnostic = src.ErrorDiagnostic
            };

            if (src.DecodedFields.Count > 0)
            {
                item.DecodedFields = new System.Collections.ObjectModel.ObservableCollection<ModbusParsedField>(src.DecodedFields);
            }

            item.DeconstructBytes();
            return item;
        }
    }
}
