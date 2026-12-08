using System.ComponentModel;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using BoldMigrate.Api.Middleware;
using Microsoft.Web.WebView2.Core;

namespace BoldMigrate.Desktop;

/// <summary>
/// Hosts the migration console in WebView2 and owns the two things a browser tab cannot do:
/// keeping navigation inside the local host, and refusing to close in the middle of a run.
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>Run states where closing the window would abandon work in flight.</summary>
    private static readonly string[] InFlightStatuses = ["Uploading", "Validating", "Converting"];

    private App? _app;
    private bool _closeConfirmed;

    public MainWindow()
    {
        InitializeComponent();
    }

    internal async Task LoadConsoleAsync(App app)
    {
        _app = app;

        if (app.BaseUri == null || app.Paths == null || app.SessionToken == null)
        {
            return;
        }

        startupStatus.Text = "Opening the console...";

        var environment = await CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: app.Paths.BrowserDataFolder);

        await webView.EnsureCoreWebView2Async(environment);

        var core = webView.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.AreDevToolsEnabled = true;
        core.Settings.IsStatusBarEnabled = false;

        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.NavigationCompleted += (_, _) => startupPanel.Visibility = Visibility.Collapsed;

        // The token on this first navigation sets the session cookie; every later request carries it.
        var start = new Uri(app.BaseUri, $"?{SessionTokenMiddleware.QueryName}={app.SessionToken}");
        core.Navigate(start.AbsoluteUri);
    }

    /// <summary>
    /// Keeps the shell on its own host. A link to a destination Bold Reports server or to
    /// documentation belongs in the operator's real browser, not inside the migration console,
    /// where it would run with the session cookie attached.
    /// </summary>
    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (_app?.BaseUri == null) return;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var target)) return;

        if (target.IsLoopback && target.Port == _app.BaseUri.Port) return;

        e.Cancel = true;
        OpenExternally(target);
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var target))
        {
            OpenExternally(target);
        }
    }

    private static void OpenExternally(Uri target)
    {
        if (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps) return;

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = target.AbsoluteUri,
            UseShellExecute = true
        });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_closeConfirmed || _app?.BaseUri == null)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        _ = ConfirmThenCloseAsync();
    }

    private async Task ConfirmThenCloseAsync()
    {
        var active = await GetInFlightRunStatusAsync();

        if (active != null)
        {
            var answer = MessageBox.Show(
                $"A migration run is {active.ToLowerInvariant()} right now.\n\n" +
                "Closing Bold Reports Migrate stops it. Work already uploaded stays on the " +
                "destination server, and the run can be resumed the next time you open the app.\n\n" +
                "Close anyway?",
                "Bold Reports Migrate",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes) return;
        }

        _closeConfirmed = true;
        Close();
    }

    /// <summary>
    /// Returns the run status when a run is actively working, otherwise null. A failure to ask is
    /// treated as "nothing in flight": the shell must never become impossible to close because a
    /// status call failed.
    /// </summary>
    private async Task<string?> GetInFlightRunStatusAsync()
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var tokenQuery = $"?{SessionTokenMiddleware.QueryName}={_app!.SessionToken}";

            var activeUri = new Uri(_app.BaseUri!, "api/migration/active-run" + tokenQuery);
            var activeJson = await client.GetStringAsync(activeUri);
            if (string.IsNullOrWhiteSpace(activeJson)) return null;

            using var run = JsonDocument.Parse(activeJson);
            if (run.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!run.RootElement.TryGetProperty("id", out var idElement)) return null;

            var id = idElement.GetString();
            if (string.IsNullOrWhiteSpace(id)) return null;

            var pollUri = new Uri(_app.BaseUri!, $"api/migration/runs/{id}/poll" + tokenQuery);
            using var poll = JsonDocument.Parse(await client.GetStringAsync(pollUri));

            if (!poll.RootElement.TryGetProperty("status", out var statusElement)) return null;
            var status = statusElement.GetString();

            return InFlightStatuses.Contains(status, StringComparer.OrdinalIgnoreCase) ? status : null;
        }
        catch
        {
            return null;
        }
    }
}
