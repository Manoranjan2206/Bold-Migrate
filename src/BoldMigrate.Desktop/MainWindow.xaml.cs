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
            Icon = Icon,
            Owner = this,
            Width = Math.Min(1100, work.Width),
            Height = Math.Min(820, work.Height),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = view
        };

        var hasRenderedContent = false;
        window.Closed += (_, _) => view.Dispose();
        window.Show();

        await view.EnsureCoreWebView2Async(_environment);

        var core = view.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.NavigationCompleted += (_, navArgs) =>
        {
            if (navArgs.IsSuccess)
            {
                hasRenderedContent = true;
                if (!string.IsNullOrWhiteSpace(core.DocumentTitle))
                {
                    window.Title = core.DocumentTitle;
                }
            }
        };
        core.DownloadStarting += (_, dlArgs) =>
        {
            // Keep WebView2's native Save/Download flow, but close blank popup windows opened solely
            // by window.open / target="_blank" export links so no empty window stays stranded.
            if (!hasRenderedContent)
            {
                var dlOp = dlArgs.DownloadOperation;
                dlOp.StateChanged += (_, _) =>
                {
                    if (dlOp.State != CoreWebView2DownloadState.InProgress)
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (window.IsVisible) window.Close();
                        });
                    }
                };
            }
        };
        core.Navigate(target.AbsoluteUri);
    }

    /// <summary>
    /// The console's bridge to the shell: what only the shell can do (the Windows folder dialog)
    /// and what only the console knows (the run state the native status bar and Run menu show).
    ///
    /// Only the console runs in this WebView2, and it is already behind the session token, but the
    /// bridge is deliberately narrow anyway: the one dialog it offers returns a path the operator
    /// chose in a modal, and exposes no way to read, write or enumerate the disk without that choice.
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

        switch (message.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null)
        {
            case "pickFolder":
                // Only a request expecting an answer carries a correlation id.
                if (message.TryGetProperty("id", out var idElement) &&
                    idElement.ValueKind == JsonValueKind.Number &&
                    idElement.TryGetInt32(out var id))
                {
                    PickFolder(id, message);
                }
                break;

            case "status":
                ApplyStatus(message);
                break;

            case "capabilities":
                ApplyCapabilities(message);
                break;
        }
    }

    /// <summary>
    /// Mirrors the console's run state into the native status bar, and enables the Run menu only
    /// when there is a run to step through — a greyed-out menu says "not yet" where a live one that
    /// does nothing would just look broken.
    /// </summary>
    private void ApplyStatus(JsonElement message)
    {
        var text = message.TryGetProperty("text", out var t) ? t.GetString() : null;
        statusText.Text = string.IsNullOrWhiteSpace(text) ? "Ready" : text;

        var activity = message.TryGetProperty("activity", out var a) ? a.GetString() : "ok";
        statusDot.Fill = new System.Windows.Media.SolidColorBrush(activity switch
        {
            "busy" => System.Windows.Media.Color.FromRgb(0x25, 0x63, 0xEB),
            "warn" => System.Windows.Media.Color.FromRgb(0xF5, 0x9E, 0x0B),
            _ => System.Windows.Media.Color.FromRgb(0x10, 0xB9, 0x81)
        });

        var inRun = message.TryGetProperty("inRun", out var r) && r.ValueKind == JsonValueKind.True;
        miRun.IsEnabled = inRun;

        // Resume follows hasRun, not inRun: on the hub the run is offered but not open.
        miResumeRun.IsEnabled = message.TryGetProperty("hasRun", out var h) && h.ValueKind == JsonValueKind.True;

        var activeStep = message.TryGetProperty("activeStep", out var s) ? s.GetString() : null;
        miStep1.IsChecked = activeStep == "connections";
        miStep2.IsChecked = activeStep == "assess";
        miStep3.IsChecked = activeStep == "publish";

        var windowTitle = message.TryGetProperty("windowTitle", out var wt) ? wt.GetString() : null;
        Title = string.IsNullOrWhiteSpace(windowTitle) ? "Bold Reports Migrate" : windowTitle;
    }

    private void ApplyCapabilities(JsonElement message)
    {
        var version = message.TryGetProperty("version", out var v) ? v.GetString() : null;
        statusVersion.Text = string.IsNullOrWhiteSpace(version) ? string.Empty : "v" + version;

        var summary = message.TryGetProperty("summary", out var sumEl) ? sumEl.GetString() : null;
        var crystalRuntimeMissing = message.TryGetProperty("crystalRuntimeMissing", out var crm)
            && crm.ValueKind == JsonValueKind.True;
        var crystalInstalled = message.TryGetProperty("crystalInstalled", out var ci)
            && ci.ValueKind == JsonValueKind.True;

        if (!string.IsNullOrWhiteSpace(summary))
        {
            statusConverters.Text = summary;
            statusConverters.Foreground = new System.Windows.Media.SolidColorBrush(
                crystalRuntimeMissing
                    ? System.Windows.Media.Color.FromRgb(0xD9, 0x77, 0x06)
                    : crystalInstalled
                        ? System.Windows.Media.Color.FromRgb(0x10, 0xB9, 0x81)
                        : System.Windows.Media.Color.FromRgb(0x64, 0x74, 0x8B));
        }
        else if (message.TryGetProperty("installed", out var i) && i.TryGetInt32(out var installed) &&
                 message.TryGetProperty("total", out var n) && n.TryGetInt32(out var total))
        {
            statusConverters.Text = $"{installed} of {total} workflows ready";
        }
    }

    private async void OnStatusConvertersClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (webView.CoreWebView2 == null) return;
        await webView.CoreWebView2.ExecuteScriptAsync(
            "window.BmDesktop && window.BmDesktop.openRuntimeStatus && window.BmDesktop.openRuntimeStatus()");
    }

    // ------------------------------------------------------------------ menu

    /// <summary>
    /// Every menu item that acts on the console carries its command id in Tag and goes through the
    /// console's own BmDesktop.run, so the menu never reimplements what a command does.
    /// </summary>
    private async void OnMenuCommand(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem { Tag: string command } ||
            webView.CoreWebView2 == null)
        {
            return;
        }

        await webView.CoreWebView2.ExecuteScriptAsync(
            $"window.BmDesktop && window.BmDesktop.run({JsonSerializer.Serialize(command)})");
    }

    private void OnOpenDataFolder(object sender, RoutedEventArgs e) => RevealFolder(_app?.Paths?.DataRoot);

    private void OnOpenLogsFolder(object sender, RoutedEventArgs e) => RevealFolder(_app?.Paths?.LogsRoot);

    private static void RevealFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !System.IO.Directory.Exists(path)) return;

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true
        });
    }

    private void OnExit(object sender, RoutedEventArgs e) => Close();

    private void OnReload(object sender, RoutedEventArgs e) => webView.CoreWebView2?.Reload();

    private void OnDevTools(object sender, RoutedEventArgs e) => webView.CoreWebView2?.OpenDevToolsWindow();

    private void OnAbout(object sender, RoutedEventArgs e)
    {
        var version = string.IsNullOrWhiteSpace(statusVersion.Text) ? "" : statusVersion.Text + "\n";

        MessageBox.Show(
            "Bold Reports Migrate\n" +
            version +
            "\nMigrates SSRS and PBIRS report servers, local RDL folders, and converts Crystal " +
            "Reports, Word and PowerPoint documents to RDL for Bold Reports.\n\n" +
            $"Data folder: {_app?.Paths?.DataRoot}",
            "About Bold Reports Migrate",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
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
