using System;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using MangTruyenThong.Services;
using MangTruyenThong.ViewModels;
using MangTruyenThong.Views;

namespace MangTruyenThong
{
    /// <summary>
    /// Điểm khởi nhập và cấu hình Dependency Injection (DI) trung tâm của ứng dụng WPF.
    /// Quản lý vòng đời dịch vụ cho 4 giao thức cốt lõi: Ethernet, RS-232, RS-485, RS-422.
    /// Đã loại bỏ hoàn toàn các đăng ký dư thừa của OPC UA và PROFINET.
    /// </summary>
    public partial class App : Application
    {
        /// <summary>
        /// Bộ cung cấp dịch vụ toàn cục (IoC / DI Container)
        /// </summary>
        public static IServiceProvider Services { get; private set; } = null!;

        public App()
        {
            var serviceCollection = new ServiceCollection();
            ConfigureServices(serviceCollection);
            Services = serviceCollection.BuildServiceProvider();
        }

        /// <summary>
        /// Cấu hình các dịch vụ và ViewModel trong DI Container.
        /// </summary>
        private static void ConfigureServices(IServiceCollection services)
        {
            // 1. CÁC DỊCH VỤ CỐT LÕI (CORE SERVICES)
            services.AddSingleton<IProtocolParserService, ProtocolParserService>();
            services.AddSingleton<ICommunicationManagerService, CommunicationManagerService>();
            services.AddSingleton<ITimingDiagramService, TimingDiagramService>();

            // 2. DỊCH VỤ BÓC TÁCH ETHERNET (MODBUS TCP 4 BLOCKS & CHECKSUM)
            services.AddSingleton<IEthernetParserService, ModbusTcpParserService>();

            // 3. DỊCH VỤ BÓC TÁCH MODBUS RTU (SLIDING WINDOW DE-FRAGMENTATION)
            services.AddSingleton<IModbusRtuParserService, ModbusRtuParserService>();

            // 4. DỊCH VỤ GIẢI MÃ XUNG RMT (ESP32) VÀ SERIAL SNIFFER
            services.AddSingleton<IRmtDecoderService, RmtDecoderService>();
            services.AddSingleton<ISerialSnifferService, SerialSnifferService>();

            // 5. DỊCH VỤ TÁCH KÊNH RS-422 SONG CÔNG (FULL-DUPLEX DEMUX)
            services.AddSingleton<IRs422DemuxService, Rs422DemuxService>();

            // 6. DỊCH VỤ GIẢI MÃ XUNG KHÓA PHA (PHASE-LOCKED PULSE DECODER)
            services.AddSingleton<IPulseDecoderService, PulseDecoderService>();

            // 7. DỊCH VỤ RMT CHO RS-485 BÁN SONG CÔNG & AUTO-BAUDRATE
            services.AddSingleton<IRs485RmtService, Rs485RmtService>();

            // 3. VIEWMODELS
            services.AddTransient<MainViewModel>();

            // 4. VIEWS
            services.AddTransient<MainWindow>();
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            var mainWindow = Services.GetRequiredService<MainWindow>();
            mainWindow.Show();
        }
    }
}
