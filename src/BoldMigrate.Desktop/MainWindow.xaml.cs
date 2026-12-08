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
    private CoreWebView2Environment? _environment;

    public MainWindow()
    {
        InitializeComponent();
        FitToWorkArea();
    }

    /// <summary>
    /// Sizes and places the window inside the monitor's work area before it is shown.
    ///
    /// The XAML's preferred 1440x900 is larger than a 1536x864 laptop screen once the taskbar is
    /// taken out, and WindowStartupLocation="CenterScreen" centres on the screen rather than the
    /// work area: the result is a negative Top, which puts the title bar — and with it the close
    /// button — above the top of the display, leaving no way to close the window by mouse. The
    /// minimums are clamped too, or they would push the height back out on a smaller screen.
    /// </summary>
    private void FitToWorkArea()
    {
        var work = SystemParameters.WorkArea;
        if (work.Width <= 0 || work.Height <= 0)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        MinWidth = Math.Min(MinWidth, work.Width);
        MinHeight = Math.Min(MinHeight, work.Height);

        Width = Math.Max(MinWidth, Math.Min(Width, work.Width));
        Height = Math.Max(MinHeight, Math.Min(Height, work.Height));

        Left = work.Left + Math.Max(0, (work.Width - Width) / 2);
        Top = work.Top + Math.Max(0, (work.Height - Height) / 2);
    }

    internal async Task LoadConsoleAsync(App app)
    {
        _app = app;

        if (app.BaseUri == null || app.Paths == null || app.SessionToken == null)
        {
            return;
        }

        startupStatus.Text = "Opening the console...";

        _environment = await CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: app.Paths.BrowserDataFolder);

        await webView.EnsureCoreWebView2Async(_environment);

        var core = webView.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.AreDevToolsEnabled = true;
        core.Settings.IsStatusBarEnabled = false;

        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.WebMessageReceived += OnWebMessageReceived;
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

        if (IsOwnHost(target)) return;

        e.Cancel = true;
        OpenExternally(target);
    }

    /// <summary>
    /// A page of the console itself — the workflow guide is the one that exists — must not be
    /// handed to the operator's browser: it is served by this process behind the session cookie,
    /// so it would arrive there as a 403. It opens in a window of the app instead, sharing this
    /// WebView2 environment and therefore the cookie. Anything off this host still leaves.
    /// </summary>
    private async void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;

        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var target)) return;

        if (!IsOwnHost(target))
        {
            OpenExternally(target);
            return;
        }

        using var deferral = e.GetDeferral();
        await OpenInAppWindowAsync(target);
    }

    private bool IsOwnHost(Uri target) =>
        _app?.BaseUri != null && target.IsLoopback && target.Port == _app.BaseUri.Port;

    private async Task OpenInAppWindowAsync(Uri target)
    {
        if (_environment == null) return;

        var view = new Microsoft.Web.WebView2.Wpf.WebView2();
        var work = SystemParameters.WorkArea;

        var window = new Window
        {
            Title = "Bold Reports Migrate",
            Owner = this,
            Width = Math.Min(1100, work.Width),
            Height = Math.Min(820, work.Height),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = view
        };

        window.Closed += (_, _) => view.Dispose();
        window.Show();

        await view.EnsureCoreWebView2Async(_environment);

        var core = view.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.Navigate(target.AbsoluteUri);
    }

    /// <summary>
    /// The console's bridge to the things only the shell can do. Today that is one thing: the
    /// Windows folder dialog, which replaces the in-app disk browser the web build has to use.
    ///
    /// Only the console runs in this WebView2, and it is already behind the session token, but the
    /// bridge is deliberately narrow anyway: it returns a path the operator chose in a modal
    /// dialog, and exposes no way to read, write or enumerate the disk without that choice.
    /// </summary>
    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement message;
        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            message = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return;
        }

        if (message.ValueKind != JsonValueKind.Object) return;
        if (!message.TryGetProperty("id", out var idElement) ||
            idElement.ValueKind != JsonValueKind.Number ||
            !idElement.TryGetInt32(out var id))
        {
            return;
        }

        var type = message.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;

        if (type == "pickFolder")
        {
            PickFolder(id, message);
        }
    }

    private void PickFolder(int id, JsonElement message)
    {
        var title = message.TryGetProperty("title", out var t) ? t.GetString() : null;
        var initial = message.TryGetProperty("initial", out var i) ? i.GetString() : null;

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = string.IsNullOrWhiteSpace(title) ? "Select a folder" : title,
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(initial) && System.IO.Directory.Exists(initial))
        {
            dialog.InitialDirectory = initial;
        }

        var chosen = dialog.ShowDialog(this) == true;

        Reply(new { id, ok = chosen, path = chosen ? dialog.FolderName : null });
    }

    private void Reply(object payload)
    {
        webView.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(payload));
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
