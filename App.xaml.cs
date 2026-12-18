using System.Windows;
using SamirUninstaller.Services;

namespace SamirUninstaller;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            Logger.Error(args.Exception.ToString());
            MessageBox.Show(args.Exception.Message, Loc.T("UnexpectedError"), MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        UpdateService.CleanupOldVersion();
        base.OnStartup(e);
    }
}
