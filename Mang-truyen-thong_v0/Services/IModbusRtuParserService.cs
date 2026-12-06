using System;
using System.Collections.Generic;
using System.IO.Ports;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Giao diện dịch vụ phân tích dữ liệu Modbus RTU và mô phỏng dạng sóng vật lý
    /// </summary>
    public interface IModbusRtuParserService
    {
        Parity CurrentParity { get; set; }
        StopBits CurrentStopBits { get; set; }

        event EventHandler<ModbusFrame>? ModbusFrameParsed;
        event EventHandler<IReadOnlyList<WaveformSample>>? WaveformSamplesParsed;

        void PushRawBytes(byte[] incomingData);
        ModbusFrame ParseModbusFrame(byte[] frameBytes);
        List<UartBitItem> DeconstructToUartBits(byte[] frameBytes, Parity parity = Parity.None, StopBits stopBits = StopBits.One);
        PhysicalSignalData GeneratePhysicalSignals(List<UartBitItem> bits, int baudRate, double sampleRate = 100000);
        double CalculateT35Seconds(int baudRate, Parity parity = Parity.None, StopBits stopBits = StopBits.One);
        ErrorInjectionResult InjectBitError(byte[] originalFrame, int byteIndex, int bitIndex);
        List<byte[]> DefragmentFrames(byte[] buffer);
        int GetExpectedLength(byte[] buffer, int startIndex);
        ushort CalculateModbusCrc16(byte[] data, int length);
        bool ValidateCrc(byte[] frameBytes);
        (string SourceDestination, string ParsedSummary) ParseFrameDirectionAndSummary(byte[] frameBytes);
        NetworkFrameItem ParseNetworkFrame(byte[] rawBytes, string direction = "Rx", int sequenceNumber = 1);
        System.Collections.ObjectModel.ObservableCollection<ParsedByteItem> DeconstructModbusBytes(byte[] rawBytes, string direction = "Rx");
        void ResetBuffer();
    }
}
