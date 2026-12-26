using System;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using MiniGameHub.Services;

namespace MiniGameHub;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += App_DispatcherUnhandledException;

        if (!LicenseService.IsLicensed(out string licStatus))
        {
            var licDlg = new Views.LicenseDialog(licStatus);
            if (licDlg.ShowDialog() != true || !licDlg.IsActivated)
            {
                Shutdown(0);
                return;
            }
        }

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"Đã xảy ra lỗi không mong muốn:\n{e.Exception.Message}",
            "Thông báo lỗi",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        e.Handled = true;
    }
}
