using CommunityToolkit.Mvvm.ComponentModel;

namespace MangTruyenThong.Models
{
    /// <summary>
    /// Cấu hình giao thức Ethernet (TCP/IP với PLC hoặc ESP32 W5500 SPI)
    /// </summary>
    public partial class EthernetConfigModel : ObservableObject
    {
        [ObservableProperty]
        private string _targetIp = "192.168.1.10";

        [ObservableProperty]
        private int _targetPort = 502;

        [ObservableProperty]
        private string _localIp = "192.168.1.100";

        [ObservableProperty]
        private string _subnetMask = "255.255.255.0";

        [ObservableProperty]
        private string _gateway = "192.168.1.1";

        [ObservableProperty]
        private string _macAddress = "DE:AD:BE:EF:01:02";

        [ObservableProperty]
        private string _socketMode = "TCP Client"; // TCP Client, TCP Server, UDP

        [ObservableProperty]
        private bool _isConnected;
    }

    /// <summary>
    /// Cấu hình giao thức RS-232 (Điểm - Điểm)
    /// </summary>
    public partial class Rs232ConfigModel : ObservableObject
    {
        [ObservableProperty]
        private string _portName = "COM1";

        [ObservableProperty]
        private int _baudRate = 115200;

        [ObservableProperty]
        private int _dataBits = 8;

        [ObservableProperty]
        private string _parity = "None"; // None, Even, Odd

        [ObservableProperty]
        private string _stopBits = "1"; // 1, 2

        [ObservableProperty]
        private string _flowControl = "None"; // None, RTS/CTS, XON/XOFF

        [ObservableProperty]
        private bool _isConnected;
    }

    /// <summary>
    /// Cấu hình giao thức RS-485 (Bán song công Modbus RTU)
    /// </summary>
    public partial class Rs485ConfigModel : ObservableObject
    {
        [ObservableProperty]
        private string _portName = "COM5";

        [ObservableProperty]
        private int _baudRate = 19200;

        [ObservableProperty]
        private int _slaveAddress = 1;

        [ObservableProperty]
        private string _deReDirection = "Auto Hardware (Tự Động)";

        [ObservableProperty]
        private double _t35DurationMs = 1.75;

        [ObservableProperty]
        private bool _isConnected;
    }

    /// <summary>
    /// Cấu hình giao thức RS-422 (Toàn song công vi sai 4 dây)
    /// </summary>
    public partial class Rs422ConfigModel : ObservableObject
    {
        [ObservableProperty]
        private string _portName = "COM5";

        [ObservableProperty]
        private int _baudRate = 57600;

        [ObservableProperty]
        private string _wiringMode = "Full-Duplex 4-Wire (Tx+/-, Rx+/-)";

        [ObservableProperty]
        private bool _terminationResistor = true; // 120 Ohm

        [ObservableProperty]
        private bool _isConnected;
    }
}
