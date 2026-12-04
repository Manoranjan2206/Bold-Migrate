using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace BoldReports.Convertor.CrystalReportToSSRS.Snapshots
{
    /// <summary>
    /// Opens a converted RDL in Bold Reports' Report Designer and previews it in the Report Viewer, both served by
    /// BoldDesignerHost (a local ASP.NET Core host over the report's folder) and driven by a headless Edge or Chrome
    /// through the DevTools protocol. Nothing opens on the screen, no desktop designer is needed, and the RDL never
    /// leaves the machine (only Bold's JavaScript is fetched from its CDN). For each report it records whether the
    /// designer opened it and the viewer rendered it, the errors and dialogs raised, a screenshot of each and the
    /// viewer's page text.
    /// </summary>
    internal static class HostedDesigner
    {
        const string Dialogs = "[...document.querySelectorAll('[role=dialog], .e-dialog, .e-dlg-container, .e-reportviewer-errorcontainer')]" +
                               ".filter(e => e.offsetParent !== null && e.innerText.trim()).map(e => e.innerText.trim().replace(/\\s+/g, ' ').slice(0, 300))";

        /// <param name="host">BoldDesignerHost.exe</param>
        /// <param name="browser">Edge or Chrome (null: found automatically)</param>
        /// <param name="licenseFile">the keys file (.env, or the old JSON license file); the key is passed to the host through its environment and never printed</param>
        /// <param name="folder">the folder holding the RDL files the host serves</param>
        /// <param name="report">the main report's file name (in <paramref name="folder"/>)</param>
        public static DesignerResult Capture(string host, string browser, string licenseFile, string folder, string report, string designerPng, string viewerPng, bool viewer, int maxSeconds, string viewerParameters = null)
        {
            // The browser profile used to be keyed on the random debug port and deleted afterwards, so every
            // report started from an empty cache and re-fetched Bold's scripts from the CDN — including the
            // multi-megabyte designer bundle. On a slow, proxied or firewalled network that fetch is the
            // single largest cost of a conversion, and when it fails the retry loops below pay it again.
            // A reused profile keeps the HTTP cache; Chromium will not share one user-data-dir between live
            // processes, so concurrent conversions take different slots.
            using (ProfileLease lease = ProfileLease.Acquire())
            {
                DesignerResult result = CaptureOnce(host, browser, licenseFile, folder, report, designerPng, viewerPng, viewer, maxSeconds, viewerParameters, lease.Path);

                // A cached script that will not parse looks exactly like a CDN outage. If the profile was a
                // reused one, give it one clean run before believing the network is at fault.
                if (lease.Reused && !result.NetworkBlocked && ScriptLoadFailure(result))
                {
                    double spent = result.Seconds;
                    lease.Wipe();
                    result = CaptureOnce(host, browser, licenseFile, folder, report, designerPng, viewerPng, viewer, maxSeconds, viewerParameters, lease.Path);
                    result.Seconds += spent;
                }

                if (!result.NetworkBlocked && ScriptLoadFailure(result))
                {
                    lease.Discard();
                }
                return result;
            }
        }

        /// <summary>The designer or viewer page loaded without Bold's scripts — a cold cache, a blocked CDN, or a damaged profile.</summary>
        static bool ScriptLoadFailure(DesignerResult result) =>
            result != null &&
            result.Errors.Concat(result.ViewerErrors).Any(e =>
                (e ?? string.Empty).IndexOf("is not defined", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (e ?? string.Empty).IndexOf("Failed to load", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (e ?? string.Empty).IndexOf("Unexpected token '<'", StringComparison.Ordinal) >= 0 ||
                (e ?? string.Empty).IndexOf("scripts come from", StringComparison.OrdinalIgnoreCase) >= 0);

        static DesignerResult CaptureOnce(string host, string browser, string licenseFile, string folder, string report, string designerPng, string viewerPng, bool viewer, int maxSeconds, string viewerParameters, string profile)
        {
            var result = new DesignerResult { Png = designerPng, ViewerPng = viewerPng };
            browser = browser ?? FindBrowser();
            if (host == null || !File.Exists(host))
            {
                result.Problem = "BoldDesignerHost not found (" + host + "); build it with Studio\\build.cmd";
                return result;
            }
            if (browser == null || !File.Exists(browser))
            {
                result.Problem = "no Edge or Chrome found for the headless designer";
                return result;
            }
            var clock = Stopwatch.StartNew();
            int hostPort = FreePort(), debugPort = FreePort();
            string baseUrl = "http://127.0.0.1:" + hostPort;
            Process hostProcess = null, browserProcess = null;
            var hostLog = new List<string>();
            try
            {
                var hostInfo = new ProcessStartInfo(host, ProcessRunner.Quote(folder) + " --urls " + baseUrl)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(host),
                };
                SetLicense(hostInfo, licenseFile);
                hostProcess = Process.Start(hostInfo);
                hostProcess.OutputDataReceived += (s, e) => { if (e.Data != null) lock (hostLog) hostLog.Add(e.Data); };
                hostProcess.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (hostLog) hostLog.Add(e.Data); };
                hostProcess.BeginOutputReadLine();
                hostProcess.BeginErrorReadLine();
                if (!WaitForHost(baseUrl, hostProcess, 60))
                {
                    result.Problem = "the designer host did not start: " + (hostLog.LastOrDefault() ?? "no output");
                    return result;
                }

                browserProcess = Process.Start(new ProcessStartInfo(browser,
                    "--headless=new --disable-gpu --no-first-run --no-default-browser-check --window-size=1600,1000 " +
                    "--remote-debugging-port=" + debugPort + " --user-data-dir=\"" + profile + "\" about:blank")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true });
                browserProcess.OutputDataReceived += (s, e) => { };
                browserProcess.ErrorDataReceived += (s, e) => { };
                browserProcess.BeginOutputReadLine();
                browserProcess.BeginErrorReadLine();
                using (Cdp page = Cdp.ConnectToPage(debugPort, TimeSpan.FromSeconds(30)))
                {
                    page.Send("Page.enable");
                    page.Send("Runtime.enable");
                    // Network events are what tell a blocked CDN apart from a slow one. Without them a
                    // firewalled network costs the full page timeout on every one of the attempts below.
                    try
                    {
                        page.Send("Network.enable");
                    }
                    catch (InvalidOperationException)
                    {
                        // An older browser without the domain: the retry loops behave as they always did.
                    }
                    page.Send("Emulation.setDeviceMetricsOverride", new Dictionary<string, object> { ["width"] = 1600, ["height"] = 1000, ["deviceScaleFactor"] = 1, ["mobile"] = false });

                    // 1. The designer opens the report.
                    // Bold's scripts come from a CDN: a page whose scripts did not load is loaded again (up to three times).
                    bool settled = false;
                    Dictionary<string, object> state = null;
                    for (int attempt = 1; attempt <= 3; attempt++)
                    {
                        Navigate(page, baseUrl + "/designer.html?report=" + Uri.EscapeDataString(report));
                        settled = WaitFor(page, "window.__state && (__state.opened || __state.errors.length > 0)", maxSeconds);
                        Settle(page, 2500);
                        state = Evaluate(page, "({opened: __state.opened, errors: __state.errors, dialogs: " + Dialogs + "})");
                        if (Blocked(page, result, result.Errors, "designer"))
                        {
                            break;
                        }
                        if (state == null || !Strings(state, "errors").Any(e => e.Contains("is not defined") || e.Contains("Failed to load") || e.Contains("Unexpected token '<'")))
                        {
                            break;
                        }
                    }
                    result.Captured = true;
                    result.Opened = state != null && Flag(state, "opened");
                    result.Errors.AddRange(Strings(state, "errors"));
                    result.Errors.AddRange(Strings(state, "dialogs"));
                    result.Notes.AddRange(page.Errors.Distinct().Take(10));
                    if (result.Opened && result.Errors.Count == 0)
                    {
                        ScreenshotDesignerPanel(page, designerPng);
                    }
                    else
                    {
                        Screenshot(page, designerPng);
                    }
                    if (state == null)
                    {
                        result.Errors.Add("the designer page did not load (Bold's scripts come from cdn.boldreports.com: is the internet reachable?)");
                    }
                    else if (!result.Opened && result.Errors.Count == 0)
                    {
                        result.Errors.Add(settled ? "the designer did not open the report" : "the designer did not open the report within " + maxSeconds + " s");
                    }

                    // 2. The viewer previews it.
                    if (viewer)
                    {
                        bool rendered = false;
                        Dictionary<string, object> view = null;
                        page.ClearErrors();
                        for (int attempt = 1; attempt <= 3; attempt++)
                        {
                            Navigate(page, baseUrl + "/viewer.html?report=" + Uri.EscapeDataString(report) +
                                (viewerParameters == null ? string.Empty : "&params=" + Uri.EscapeDataString(viewerParameters)));
                            rendered = WaitFor(page, "window.__state && (__state.rendered || __state.errors.length > 0)", 180);
                            Settle(page, 1500);
                            view = Evaluate(page, "({errors: __state.errors})");
                            if (Blocked(page, result, result.ViewerErrors, "viewer"))
                            {
                                break;
                            }
                            if (view == null || !Strings(view, "errors").Any(e => e.Contains("is not defined") || e.Contains("Failed to load")))
                            {
                                break;
                            }
                        }
                        view = Evaluate(page,"({loaded: __state.loaded, rendered: __state.rendered, errors: __state.errors, dialogs: " + Dialogs + ", " +
                            "pages: ((document.querySelector('#viewer')?.innerText || '').match(/\\bof\\s+(\\d+)\\b/) || [])[1] || '', " +
                            "text: (document.querySelector('#viewer_pageviewContainer, [id$=\"_pageviewContainer\"], .e-reportviewer-pageview') || document.body).innerText})");
                        Screenshot(page, viewerPng);
                        result.ViewerChecked = true;
                        result.ViewerRendered = view != null && Flag(view, "rendered");
                        result.ViewerPages = view != null && view.TryGetValue("pages", out object pages) ? Convert.ToString(pages) : string.Empty;
                        result.ViewerErrors.AddRange(Strings(view, "errors"));
                        result.ViewerErrors.AddRange(Strings(view, "dialogs"));
                        // A message box the viewer showed (closed at once, so the page goes on answering).
                        result.ViewerErrors.AddRange(page.Errors.Where(e => e.StartsWith("dialog: ", StringComparison.Ordinal)).Select(e => e.Substring(8)).Distinct());
                        if (view != null && view.TryGetValue("text", out object text))
                        {
                            result.ViewerText = Convert.ToString(text);
                        }
                        if (view == null)
                        {
                            result.ViewerErrors.Add("the viewer page did not load");
                        }
                        else if (!result.ViewerRendered && result.ViewerErrors.Count == 0)
                        {
                            result.ViewerErrors.Add(rendered ? "the viewer did not render the report" : "the viewer did not render the report within 180 s");
                        }
                    }
                    try
                    {
                        page.Send("Browser.close");
                    }
                    catch
                    {
                        // The browser may close before it answers.
                    }
                }
                return result;
            }
            catch (Exception ex)
            {
                // The host's last messages (an exception it logged, or that it stopped) explain most failures.
                string[] tail;
                lock (hostLog)
                {
                    tail = hostLog.Where(l => l.Trim().Length > 0 && !l.StartsWith("info:", StringComparison.Ordinal)).Reverse().Take(3).Reverse().ToArray();
                }
                result.Problem = "headless designer: " + ex.Message + (hostProcess != null && hostProcess.HasExited ? "; the designer host stopped (exit code " + hostProcess.ExitCode + ")" : string.Empty) +
                                 (tail.Length > 0 ? "; host: " + string.Join(" | ", tail.Select(l => l.Trim())) : string.Empty);
                return result;
            }
            finally
            {
                if (browserProcess != null)
                {
                    ProcessRunner.Kill(browserProcess.Id);
                }
                if (hostProcess != null)
                {
                    ProcessRunner.Kill(hostProcess.Id);
                }
                result.Seconds = clock.Elapsed.TotalSeconds;
            }
        }

        /// <summary>
        /// An exclusive claim on one reusable headless-browser profile. Chromium refuses to start against a
        /// user-data-dir another live process holds, so concurrent conversions each take their own numbered
        /// slot; the lock file is what makes "taken" visible across processes, since the worker is one process
        /// per report. Profiles survive the run on purpose — that cached CDN bundle is the whole point.
        /// </summary>
        internal sealed class ProfileLease : IDisposable
        {
            const int MaxSlots = 32;
            const int StaleDays = 7;

            FileStream _claim;
            bool _discard;

            ProfileLease(string path, FileStream claim, bool reused)
            {
                Path = path;
                _claim = claim;
                Reused = reused;
            }

            public string Path { get; }

            /// <summary>True when this slot already held a profile, so its HTTP cache is warm.</summary>
            public bool Reused { get; private set; }

            public static ProfileLease Acquire()
            {
                string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BoldMigrate-browser-profiles");
                try
                {
                    Directory.CreateDirectory(root);
                    PruneStale(root);
                }
                catch (IOException)
                {
                    // Fall through: a slot may still be usable.
                }

                for (int slot = 0; slot < MaxSlots; slot++)
                {
                    string path = System.IO.Path.Combine(root, "slot-" + slot.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    try
                    {
                        bool reused = Directory.Exists(path);
                        Directory.CreateDirectory(path);
                        // Held open for the whole capture: another process trying this slot fails here and moves on.
                        var claim = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                        return new ProfileLease(path, claim, reused);
                    }
                    catch (IOException)
                    {
                        // In use by another conversion.
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // Not ours to take.
                    }
                }

                // Every slot is busy: fall back to a throwaway profile rather than refusing to render.
                string temporary = System.IO.Path.Combine(root, "overflow-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temporary);
                return new ProfileLease(temporary, null, false) { _discard = true };
            }

            /// <summary>Empties this slot now and keeps the lease, so the caller can retry on a clean profile.</summary>
            public void Wipe()
            {
                Delete(Path);
                try
                {
                    Directory.CreateDirectory(Path);
                }
                catch (IOException)
                {
                    // The retry will report its own failure.
                }
                Reused = false;
            }

            /// <summary>Marks the profile as not worth keeping; it is removed when the lease is released.</summary>
            public void Discard() => _discard = true;

            public void Dispose()
            {
                if (_claim != null)
                {
                    try
                    {
                        _claim.Dispose();
                    }
                    catch (IOException)
                    {
                        // Already gone.
                    }
                    _claim = null;
                }
                if (_discard)
                {
                    Delete(Path);
                }
            }

            static void PruneStale(string root)
            {
                DateTime cutoff = DateTime.UtcNow.AddDays(-StaleDays);
                foreach (string path in Directory.GetDirectories(root))
                {
                    try
                    {
                        if (Directory.GetLastWriteTimeUtc(path) >= cutoff)
                        {
                            continue;
                        }
                        // Only remove one nothing else is holding.
                        using (new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                        {
                            Delete(path);
                        }
                    }
                    catch (IOException)
                    {
                        // In use, or already being removed by another conversion.
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // Not ours.
                    }
                }
            }

            static void Delete(string path)
            {
                try
                {
                    if (Directory.Exists(path))
                    {
                        Directory.Delete(path, true);
                    }
                }
                catch (IOException)
                {
                    // The browser can hold a file for a moment after it exits; the next sweep takes it.
                }
                catch (UnauthorizedAccessException)
                {
                    // Likewise.
                }
            }
        }

        /// <summary>
        /// The license key reaches the host through its environment; it is never written to a log or the console. The
        /// studio's own environment holds it (BOLD_LICENSE_KEY), which the host inherits; a license file overrides it.
        /// </summary>
        static void SetLicense(ProcessStartInfo info, string licenseFile)
        {
            if (string.IsNullOrEmpty(licenseFile) || !File.Exists(licenseFile))
            {
                return;
            }
            string text = File.ReadAllText(licenseFile);
            // A .env file (BOLD_LICENSE_KEY, BOLD_LICENSE_OFFLINE) or the old JSON license file (LicenseKey, IsOfflineKey).
            if (EnvFile.Parse(text).Value(EnvFile.LicenseKey) is string envKey)
            {
                info.EnvironmentVariables[EnvFile.LicenseKey] = envKey;
                info.EnvironmentVariables[EnvFile.LicenseOffline] =
                    EnvFile.IsOfflineValidation(EnvFile.Parse(text).Value(EnvFile.LicenseOffline)) ? "1" : "0";
                return;
            }
            Match key = Regex.Match(text, "\"LicenseKey\"\\s*:\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
            if (key.Success && key.Groups[1].Value.Trim().Length > 0)
            {
                info.EnvironmentVariables["BOLD_LICENSE_KEY"] = key.Groups[1].Value.Trim();
                info.EnvironmentVariables["BOLD_LICENSE_OFFLINE"] = Regex.IsMatch(text, "\"IsOfflineKey\"\\s*:\\s*false", RegexOptions.IgnoreCase) ? "0" : "1";
            }
        }

        static bool WaitForHost(string baseUrl, Process host, int seconds)
        {
            DateTime end = DateTime.Now.AddSeconds(seconds);
            while (DateTime.Now < end && !host.HasExited)
            {
                try
                {
                    var request = (HttpWebRequest)WebRequest.Create(baseUrl + "/api/reports");
                    request.Timeout = 3000;
                    using (request.GetResponse())
                    {
                        return true;
                    }
                }
                catch (WebException)
                {
                    Thread.Sleep(500);
                }
            }
            return false;
        }

        static void Navigate(Cdp page, string url)
        {
            page.ClearErrors();
            page.Send("Page.navigate", new Dictionary<string, object> { ["url"] = url });
        }

        /// <summary>
        /// True when the network refused a script or the page itself. Loading the page again cannot reach a
        /// CDN that is blocked, proxied or unreachable, so this ends the attempt loop and says so plainly
        /// rather than letting the operator read "the designer did not open the report" three times over.
        /// </summary>
        static bool Blocked(Cdp page, DesignerResult result, List<string> errors, string what)
        {
            if (page.BlockedLoads.Count == 0)
            {
                return false;
            }
            result.NetworkBlocked = true;
            errors.Add("the " + what + "'s scripts did not load (" + string.Join("; ", page.BlockedLoads.Distinct().Take(3)) +
                       "): Bold's scripts come from cdn.boldreports.com, so check the proxy, firewall or internet connection");
            return true;
        }

        /// <summary>
        /// Waits until the page has stopped changing, for at most <paramref name="capMs"/> milliseconds.
        /// The designer and viewer pages already raise their own "opened" and "rendered" signals; the
        /// fixed sleeps that followed them were paint-settle guesses, paid in full on every report even
        /// when the page had finished in a fraction of the time. This asks the page instead: two
        /// animation frames for the paint it last scheduled, then a DOM that has stopped growing.
        /// The old sleep stays as the ceiling, so this path can only be faster, never slower.
        /// </summary>
        static void Settle(Cdp page, int capMs)
        {
            DateTime end = DateTime.Now.AddMilliseconds(capMs);

            // Two frames: whatever the last script scheduled has been laid out and painted.
            Evaluate(page, "(window.__bmPaint = 0, requestAnimationFrame(() => requestAnimationFrame(() => window.__bmPaint = 1)), {started: true})");
            while (DateTime.Now < end)
            {
                Dictionary<string, object> painted = Evaluate(page, "({done: window.__bmPaint === 1})");
                if (painted == null || Flag(painted, "done"))
                {
                    break;
                }
                Thread.Sleep(60);
            }

            string previous = null;
            int stable = 0;
            while (DateTime.Now < end)
            {
                Thread.Sleep(150);
                Dictionary<string, object> shape = Evaluate(page,
                    "({n: document.getElementsByTagName('*').length, t: ((document.body && document.body.innerText) || '').length})");
                if (shape == null)
                {
                    continue;
                }
                string now = Convert.ToString(shape["n"]) + ":" + Convert.ToString(shape["t"]);
                if (now == previous)
                {
                    // Two readings the same: the page is not still drawing itself.
                    if (++stable >= 2) return;
                }
                else
                {
                    stable = 0;
                    previous = now;
                }
            }
        }

        static bool WaitFor(Cdp page, string condition, int seconds)
        {
            DateTime end = DateTime.Now.AddSeconds(seconds);
            while (DateTime.Now < end)
            {
                // A script that the network refused is never going to arrive: stop waiting for it.
                if (page.BlockedLoads.Count > 0)
                {
                    return false;
                }
                try
                {
                    var value = page.Send("Runtime.evaluate", new Dictionary<string, object> { ["expression"] = "!!(" + condition + ")", ["returnByValue"] = true });
                    if (value.TryGetValue("result", out object r) && r is Dictionary<string, object> inner && inner.TryGetValue("value", out object v) && v is bool b && b)
                    {
                        return true;
                    }
                }
                catch (InvalidOperationException)
                {
                    // The page is navigating.
                }
                Thread.Sleep(500);
            }
            return false;
        }

        /// <summary>The value of a JavaScript expression that gives an object, or null when the page has none (it did not load).</summary>
        static Dictionary<string, object> Evaluate(Cdp page, string expression)
        {
            try
            {
                var reply = page.Send("Runtime.evaluate", new Dictionary<string, object> { ["expression"] = "JSON.stringify(" + expression + ")", ["returnByValue"] = true });
                if (reply.TryGetValue("result", out object r) && r is Dictionary<string, object> inner && inner.TryGetValue("value", out object v) && v is string json)
                {
                    return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(json);
                }
            }
            catch (InvalidOperationException)
            {
                // The page has no state object.
            }
            return null;
        }

        static void Screenshot(Cdp page, string png, Dictionary<string, object> clip = null)
        {
            var parameters = new Dictionary<string, object> { ["format"] = "png" };
            if (clip != null)
            {
                parameters["clip"] = clip;
            }
            var shot = page.Send("Page.captureScreenshot", parameters);
            File.WriteAllBytes(png, Convert.FromBase64String((string)shot["data"]));
        }

        /// <summary>
        /// Captures only the <c>.e-reportdesigner-designPanel</c> design canvas (rulers plus Header/Body/Footer)
        /// without the surrounding Bold Reports toolbox, ribbon toolbar, or groups panel.
        /// Expands the headless viewport temporarily if the report canvas overflows vertically or horizontally,
        /// falling back to a full-page capture when the design panel cannot be located.
        /// </summary>
        static void ScreenshotDesignerPanel(Cdp page, string png)
        {
            const string metricsExpr =
                "(() => {" +
                "  const p = document.querySelector('.e-reportdesigner-designPanel');" +
                "  if (!p) return null;" +
                "  return { cw: p.clientWidth, ch: p.clientHeight, sw: p.scrollWidth, sh: p.scrollHeight, vw: window.innerWidth, vh: window.innerHeight };" +
                "})()";

            const string boundsExpr =
                "(() => {" +
                "  const p = document.querySelector('.e-reportdesigner-designPanel');" +
                "  if (!p) return null;" +
                "  p.scrollTop = 0;" +
                "  p.scrollLeft = 0;" +
                "  const pr = p.getBoundingClientRect();" +
                "  if (pr.width < 20 || pr.height < 20) return null;" +
                "  const outer = p.querySelector('.e-rptdesigner-dpOuterline, .e-reportdesigner-designArea');" +
                "  let right = pr.right, bottom = pr.bottom;" +
                "  if (outer) {" +
                "    const or = outer.getBoundingClientRect();" +
                "    if (or.width > 0) right = Math.min(pr.right, Math.max(or.right + 16, pr.left + 200));" +
                "    if (or.height > 0) bottom = Math.min(pr.bottom, Math.max(or.bottom + 16, pr.top + 120));" +
                "  }" +
                "  return { left: pr.left, top: pr.top, right: right, bottom: bottom };" +
                "})()";

            bool resized = false;
            try
            {
                var metrics = Evaluate(page, metricsExpr);
                if (ComputeExpandedDesignerViewport(metrics, out int targetW, out int targetH))
                {
                    page.Send("Emulation.setDeviceMetricsOverride", new Dictionary<string, object>
                    {
                        ["width"] = targetW,
                        ["height"] = targetH,
                        ["deviceScaleFactor"] = 1,
                        ["mobile"] = false
                    });
                    resized = true;
                    Thread.Sleep(350);
                }

                var clip = BuildDesignerPanelClip(Evaluate(page, boundsExpr));
                Screenshot(page, png, clip);
            }
            catch
            {
                Screenshot(page, png);
            }
            finally
            {
                if (resized)
                {
                    try
                    {
                        page.Send("Emulation.setDeviceMetricsOverride", new Dictionary<string, object>
                        {
                            ["width"] = 1600,
                            ["height"] = 1000,
                            ["deviceScaleFactor"] = 1,
                            ["mobile"] = false
                        });
                    }
                    catch
                    {
                        // Ignore cleanup errors if the target page already closed.
                    }
                }
            }
        }

        internal static bool ComputeExpandedDesignerViewport(Dictionary<string, object> metrics, out int width, out int height)
        {
            width = 1600;
            height = 1000;
            if (metrics == null)
            {
                return false;
            }

            double cw = ReadDouble(metrics, "cw"), ch = ReadDouble(metrics, "ch");
            double sw = ReadDouble(metrics, "sw"), sh = ReadDouble(metrics, "sh");
            double vw = ReadDouble(metrics, "vw", 1600), vh = ReadDouble(metrics, "vh", 1000);
            double extraW = sw > cw + 2 ? Math.Ceiling(sw - cw) + 32 : 0;
            double extraH = sh > ch + 2 ? Math.Ceiling(sh - ch) + 32 : 0;
            if (extraW <= 0 && extraH <= 0)
            {
                return false;
            }

            width = (int)Math.Min(4000, Math.Max(1600, vw + extraW));
            height = (int)Math.Min(6000, Math.Max(1000, vh + extraH));
            return width > 1600 || height > 1000;
        }

        internal static Dictionary<string, object> BuildDesignerPanelClip(Dictionary<string, object> bounds)
        {
            if (bounds == null)
            {
                return null;
            }

            double left = Math.Max(0, Math.Floor(ReadDouble(bounds, "left")));
            double top = Math.Max(0, Math.Floor(ReadDouble(bounds, "top")));
            double right = ReadDouble(bounds, "right");
            double bottom = ReadDouble(bounds, "bottom");
            double width = Math.Ceiling(right - left);
            double height = Math.Ceiling(bottom - top);
            if (width < 20 || height < 20)
            {
                return null;
            }

            return new Dictionary<string, object>
            {
                ["x"] = left,
                ["y"] = top,
                ["width"] = width,
                ["height"] = height,
                ["scale"] = 1.0
            };
        }

        static double ReadDouble(Dictionary<string, object> dict, string key, double fallback = 0)
        {
            if (dict == null || !dict.TryGetValue(key, out object val) || val == null)
            {
                return fallback;
            }
            try
            {
                double d = Convert.ToDouble(val, System.Globalization.CultureInfo.InvariantCulture);
                return double.IsNaN(d) || double.IsInfinity(d) ? fallback : d;
            }
            catch
            {
                return fallback;
            }
        }

        static bool Flag(Dictionary<string, object> state, string key) => state.TryGetValue(key, out object v) && v is bool b && b;

        static IEnumerable<string> Strings(Dictionary<string, object> state, string key) =>
            state != null && state.TryGetValue(key, out object v) && v is System.Collections.IEnumerable list && !(v is string)
                ? list.Cast<object>().Select(Convert.ToString).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().Take(20).ToList()
                : new List<string>();

        public static string FindBrowser() =>
            new[]
            {
                Environment.ExpandEnvironmentVariables(@"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe"),
                Environment.ExpandEnvironmentVariables(@"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe"),
                Environment.ExpandEnvironmentVariables(@"%ProgramFiles%\Google\Chrome\Application\chrome.exe"),
                Environment.ExpandEnvironmentVariables(@"%LocalAppData%\Google\Chrome\Application\chrome.exe"),
            }.FirstOrDefault(File.Exists);

        internal static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }
}
