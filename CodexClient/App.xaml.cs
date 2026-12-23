using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace CodexClient;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        AppLogger.Info($"Codex Infinity v{AutoUpdater.CurrentVersion} starting.");

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        base.OnStartup(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLogger.Error("Unhandled UI exception", e.Exception);
        AppLogger.Crash("Unhandled UI exception", e.Exception);
        System.Windows.MessageBox.Show(
            $"An unexpected error occurred:\n{e.Exception.Message}\n\nLog saved to:\n{AppLogger.CrashLogFilePath}",
            "Codex Infinity Error",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        AppLogger.Error("Unhandled domain exception", e.ExceptionObject as Exception);
        AppLogger.Crash("Unhandled domain exception", e.ExceptionObject as Exception);
    }

    private static void OnUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLogger.Error("Unobserved task exception", e.Exception);
        AppLogger.Crash("Unobserved task exception", e.Exception);
        e.SetObserved();
    }
}
