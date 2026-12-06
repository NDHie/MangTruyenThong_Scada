using System;
using System.IO.Ports;
using System.Threading.Tasks;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Triển khai dịch vụ giao tiếp Serial Port với mạch ESP32 Sniffer qua USB-to-UART
    /// </summary>
    public class SerialSnifferService : ISerialSnifferService
    {
        private SerialPort? _serialPort;
        private readonly object _portLock = new();
        private readonly IRmtDecoderService _rmtDecoder;
        private readonly List<byte> _rxBuffer = new();
        private readonly object _rxBufferLock = new();

        public event EventHandler<SerialDataReceivedEventArgs>? DataReceived;
        public event EventHandler<RmtDecodedFrame>? RmtFrameDecoded;
        public event EventHandler<bool>? ConnectionStateChanged;
        public event EventHandler<string>? ErrorOccurred;

        public bool IsConnected => _serialPort != null && _serialPort.IsOpen;
        public string? CurrentPortName => _serialPort?.PortName;
        public int CurrentBaudRate => _serialPort?.BaudRate ?? 0;

        public SerialSnifferService(IRmtDecoderService? rmtDecoder = null)
        {
            _rmtDecoder = rmtDecoder ?? new RmtDecoderService();
        }

        /// <summary>
        /// Lấy danh sách các cổng COM đang hiện hữu trên hệ điều hành Windows
        /// </summary>
        public string[] GetAvailablePorts()
        {
            try
            {
                return SerialPort.GetPortNames();
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, $"Không thể lấy danh sách cổng COM: {ex.Message}");
                return Array.Empty<string>();
            }
        }

        /// <summary>
        /// Mở cổng COM kết nối tới ESP32 Sniffer với cấu hình mặc định 921600 baud cho ngoại vi RMT
        /// </summary>
        public bool Connect(string portName, int baudRate = 921600, int dataBits = 8, Parity parity = Parity.None, StopBits stopBits = StopBits.One)
        {
            if (string.IsNullOrWhiteSpace(portName))
            {
                ErrorOccurred?.Invoke(this, "Tên cổng COM không được để trống.");
                return false;
            }

            lock (_portLock)
            {
                try
                {
                    // Nếu đang mở cổng khác, ngắt kết nối trước
                    Disconnect();

                    _serialPort = new SerialPort(portName, baudRate, parity, dataBits, stopBits)
                    {
                        ReadTimeout = 500,
                        WriteTimeout = 500,
                        DtrEnable = true, // Kích hoạt DTR để ESP32 UART hoạt động ổn định
                        RtsEnable = true,
                        ReceivedBytesThreshold = 1 // Kích hoạt sự kiện ngay khi có ít nhất 1 byte
                    };

                    _serialPort.DataReceived += OnSerialPortDataReceived;
                    _serialPort.ErrorReceived += OnSerialPortErrorReceived;

                    _serialPort.Open();

                    ConnectionStateChanged?.Invoke(this, true);
                    return true;
                }
                catch (Exception ex)
                {
                    _serialPort?.Dispose();
                    _serialPort = null;
                    ConnectionStateChanged?.Invoke(this, false);
                    ErrorOccurred?.Invoke(this, $"Lỗi mở cổng {portName}: {ex.Message}");
                    return false;
                }
            }
        }

        /// <summary>
        /// Đóng cổng COM và giải phóng tài nguyên an toàn
        /// </summary>
        public void Disconnect()
        {
            lock (_portLock)
            {
                if (_serialPort != null)
                {
                    try
                    {
                        if (_serialPort.IsOpen)
                        {
                            _serialPort.DataReceived -= OnSerialPortDataReceived;
                            _serialPort.ErrorReceived -= OnSerialPortErrorReceived;
                            _serialPort.DiscardInBuffer();
                            _serialPort.DiscardOutBuffer();
                            _serialPort.Close();
                        }
                    }
                    catch (Exception ex)
                    {
                        ErrorOccurred?.Invoke(this, $"Lỗi khi đóng cổng: {ex.Message}");
                    }
                    finally
                    {
                        _serialPort.Dispose();
                        _serialPort = null;
                        lock (_rxBufferLock)
                        {
                            _rxBuffer.Clear();
                        }
                        _rmtDecoder.Reset();
                        ConnectionStateChanged?.Invoke(this, false);
                    }
                }
            }
        }

        /// <summary>
        /// Gửi gói byte lệnh điều khiển xuống ESP32
        /// </summary>
        public void SendCommand(byte[] commandBytes)
        {
            if (!IsConnected || _serialPort == null)
            {
                ErrorOccurred?.Invoke(this, "Không thể gửi dữ liệu: Cổng COM chưa được mở.");
                return;
            }

            try
            {
                _serialPort.Write(commandBytes, 0, commandBytes.Length);
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, $"Lỗi gửi dữ liệu qua COM: {ex.Message}");
            }
        }

        /// <summary>
        /// Xử lý nhận dữ liệu từ SerialPort trên background thread:
        /// Chỉ đọc luồng byte vào một List<byte> chung và kích hoạt RmtDecoderService quét và cắt frame.
        /// </summary>
        private void OnSerialPortDataReceived(object sender, System.IO.Ports.SerialDataReceivedEventArgs e)
        {
            // Thực hiện đọc bất đồng bộ trên luồng phụ để giải phóng buffer của Windows Driver
            Task.Run(() =>
            {
                lock (_portLock)
                {
                    if (_serialPort == null || !_serialPort.IsOpen) return;

                    try
                    {
                        int bytesToRead = _serialPort.BytesToRead;
                        if (bytesToRead <= 0) return;

                        byte[] buffer = new byte[bytesToRead];
                        int bytesRead = _serialPort.Read(buffer, 0, bytesToRead);

                        if (bytesRead > 0)
                        {
                            if (bytesRead < bytesToRead)
                            {
                                Array.Resize(ref buffer, bytesRead);
                            }

                            // 1. Đọc luồng byte vào một List<byte> chung
                            lock (_rxBufferLock)
                            {
                                _rxBuffer.AddRange(buffer);
                            }

                            // 2. Kích hoạt RmtDecoderService quét và cắt frame theo delimiter 0xFF 0xFF 0xFF 0xFF
                            var decodedFrames = _rmtDecoder.ProcessRawBytes(buffer);
                            foreach (var frame in decodedFrames)
                            {
                                RmtFrameDecoded?.Invoke(this, frame);
                            }

                            // 3. Phát sự kiện dữ liệu thô ra ngoài
                            DataReceived?.Invoke(this, new MangTruyenThong.Services.SerialDataReceivedEventArgs(buffer));
                        }
                    }
                    catch (Exception ex)
                    {
                        // Kiểm tra nếu cổng vẫn mở thì mới báo lỗi đọc
                        if (IsConnected)
                        {
                            ErrorOccurred?.Invoke(this, $"Lỗi đọc dữ liệu Serial: {ex.Message}");
                        }
                    }
                }
            });
        }

        private void OnSerialPortErrorReceived(object sender, SerialErrorReceivedEventArgs e)
        {
            ErrorOccurred?.Invoke(this, $"Lỗi phần cứng cổng COM: {e.EventType}");
        }

        public void Dispose()
        {
            Disconnect();
            GC.SuppressFinalize(this);
        }
    }
}
