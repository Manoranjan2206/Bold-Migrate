using System.Threading;
using System.Windows;
using System.Windows.Threading;
using BoldMigrate.Api.Hosting;
using BoldMigrate.Api.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.Web.WebView2.Core;

namespace BoldMigrate.Desktop;

/// <summary>
/// Windows shell entry point (ADR-009): take the single-instance lock, start the shared in-process
/// server on loopback, then show the WebView2 window.
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// SQLite, the staging root and the singleton MigrationOrchestrator all assume one process per
    /// data directory. A second instance would corrupt a run rather than merely duplicate a window.
    /// </summary>
    private const string SingleInstanceMutexName = @"Local\BoldReportsMigrate.Desktop";

    private Mutex? _singleInstance;

    internal WebApplication? Host { get; private set; }

    internal MigrateAppPaths? Paths { get; private set; }

    internal string? SessionToken { get; private set; }

    internal Uri? BaseUri { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Fail("DSK-003", (args.ExceptionObject as Exception)?.Message ?? "Unhandled error.");
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        _singleInstance = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show(
                "Bold Reports Migrate is already running.\n\n" +
                "Only one copy can run at a time, because a migration run owns its database and " +
                "staging folder exclusively.",
                "Bold Reports Migrate (DSK-002)",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown(2);
            return;
        }

        if (!IsWebView2Available(out var webViewDetail))
        {
            MessageBox.Show(
                "The Microsoft Edge WebView2 Runtime is required and was not found.\n\n" +
                "It ships with Windows 10 and 11; on older builds install the Evergreen runtime from " +
                "https://developer.microsoft.com/microsoft-edge/webview2/\n\n" + webViewDetail,
                "Bold Reports Migrate (DSK-001)",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        try
        {
            Paths = MigrateAppPaths.ForCurrentProcess();
            Paths.EnsureCreated();
            Paths.RemoveStaleInstances(MigrateAppPaths.IsProcessRunning);

            // Lets the capabilities endpoint report which host the console is talking to.
            Environment.SetEnvironmentVariable("BOLDMIGRATE_HOST_MODE", "desktop");

            SessionToken = SessionTokenMiddleware.NewToken();

            Host = await BoldMigrateServer.BuildAsync(new BoldMigrateStartOptions
            {
                Args = [],
                DesktopPaths = Paths,
                SessionToken = SessionToken,
                ListenOnRandomLoopbackPort = true
            });

            BaseUri = await BoldMigrateServer.StartAndResolveAddressAsync(Host);
        }
        catch (Exception ex)
        {
            Fail("DSK-003", ex.Message);
            return;
        }

        await window.LoadConsoleAsync(this);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (Host != null)
        {
            // Stop Kestrel off the UI thread: blocking the dispatcher on async disposal deadlocks.
            var host = Host;
            try
            {
                if (!Task.Run(async () =>
                    {
                        using var drain = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        await host.StopAsync(drain.Token);
                        await host.DisposeAsync();
                    }).Wait(TimeSpan.FromSeconds(15)))
                {
                    // The orchestrator did not drain in time; the process is exiting regardless.
                }
            }
            catch
            {
                // Exiting anyway — a shutdown fault must not block the process from closing.
            }

            // Give the WebView2 browser processes a moment to release the profile folder.
            Thread.Sleep(500);
            Paths?.CleanupInstance();
        }

        _singleInstance?.ReleaseMutex();
        _singleInstance?.Dispose();

        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        MessageBox.Show(e.Exception.Message, "Bold Reports Migrate", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void Fail(string code, string detail)
    {
        MessageBox.Show(
            $"Bold Reports Migrate could not start.\n\n{detail}",
            $"Bold Reports Migrate ({code})",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        Shutdown(1);
    }

    private static bool IsWebView2Available(out string detail)
    {
        try
        {
            var version = CoreWebView2Environment.GetAvailableBrowserVersionString();
            detail = $"Detected WebView2 runtime: {version}";
            return !string.IsNullOrWhiteSpace(version);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            detail = "No WebView2 runtime is registered on this machine.";
            return false;
        }
        catch (Exception ex)
        {
            detail = ex.Message;
            return false;
        }
    }
}
