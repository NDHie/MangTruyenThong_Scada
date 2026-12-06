using System;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Controls;
using MangTruyenThong.Models;
using MangTruyenThong.ViewModels;

namespace MangTruyenThong.Views
{
    /// <summary>
    /// Code-behind cho MainWindow.xaml - Industrial Network Analyzer (TIA Portal Style)
    /// Quản lý vỏ cửa sổ chính, cây dự án Project Tree và định tuyến Workspace
    /// </summary>
    public partial class MainWindow : FluentWindow
    {
        public MainViewModel ViewModel { get; }

        public MainWindow(MainViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel;
            DataContext = ViewModel;
            Closing += MainWindow_Closing;
        }

        private async void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            await ViewModel.TransactionTraceVM.FlushRecordingOnClosingAsync();
            ViewModel.GatewayConfigVM.Dispose();
        }

        /// <summary>
        /// Xử lý sự kiện khi người dùng click chọn Node trên cây Project Tree.
        /// Bất đồng bộ vì có thể phải hỏi + ngắt phiên thu trước khi chuyển tab.
        /// </summary>
        private async void OnProjectTreeViewSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (DataContext is MainViewModel vm && e.NewValue is NavigationNode node)
            {
                await vm.SelectTreeNodeAsync(node);
            }
        }
    }
}
