using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace BoldReports.Convertor.CrystalReportToSSRS.Snapshots
{
    /// <summary>
    /// Opens an RDL in Bold Reports' online Report Designer (the public demo, demos.boldreports.com) in a headless
    /// Edge or Chrome and captures the page: for machines without the desktop designer. The RDL is uploaded to that
    /// site through the designer's own "Open > From device" file input. The page's script errors are the designer
    /// errors. Edge is driven through the Chrome DevTools Protocol, so nothing beyond the browser is needed.
    /// </summary>
    internal static class OnlineDesignerSnapshot
    {
        const string FileInput = "#reportdesigner_rdl_upload";

        public static DesignerResult Capture(string browser, string url, string rdl, string png, int maxSeconds)
        {
            var result = new DesignerResult { Png = png };
            browser = browser ?? FindBrowser();
            if (browser == null || !File.Exists(browser))
            {
                result.Problem = "no Edge or Chrome found for the online designer";
                return result;
            }
            var clock = Stopwatch.StartNew();
            int port = FreePort();
            string profile = Path.Combine(Path.GetTempPath(), "RptToRdlStudio-browser-" + port);
            Process process = Process.Start(new ProcessStartInfo(browser,
                "--headless=new --disable-gpu --no-first-run --no-default-browser-check --window-size=1600,900 " +
                "--remote-debugging-port=" + port + " --user-data-dir=\"" + profile + "\" about:blank")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true });
            process.OutputDataReceived += (s, e) => { };
            process.ErrorDataReceived += (s, e) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                using (Cdp page = Cdp.ConnectToPage(port, TimeSpan.FromSeconds(30)))
                {
                    page.Send("Page.enable");
                    page.Send("Runtime.enable");
                    // A headless browser starts small whatever its window size; the designer gets a desktop-sized page.
                    page.Send("Emulation.setDeviceMetricsOverride", new Dictionary<string, object>
                    {
                        ["width"] = 1600, ["height"] = 900, ["deviceScaleFactor"] = 1, ["mobile"] = false,
                    });
                    page.Send("Page.navigate", new Dictionary<string, object> { ["url"] = url });
                    if (!WaitFor(page, "document.querySelector('" + FileInput + "') !== null", maxSeconds, clock))
                    {
                        result.Problem = "the online designer did not load within " + maxSeconds + " s (" + url + ")";
                        return result;
                    }
                    Thread.Sleep(3000);
                    page.ClearErrors();

                    // The designer's own "open from device" input: setting its file opens the report.
                    int root = page.Number(page.Send("DOM.getDocument", new Dictionary<string, object> { ["depth"] = 1 }), "root", "nodeId");
                    int input = page.Number(page.Send("DOM.querySelector", new Dictionary<string, object> { ["nodeId"] = root, ["selector"] = FileInput }), "nodeId");
                    page.Send("DOM.setFileInputFiles", new Dictionary<string, object> { ["nodeId"] = input, ["files"] = new[] { Path.GetFullPath(rdl) } });

                    // Opened: the report name shows in the designer and the page has been quiet for a moment.
                    string name = Path.GetFileNameWithoutExtension(rdl).Replace("'", "\\'");
                    bool opened = WaitFor(page, "document.body.innerText.indexOf('" + name + "') >= 0", Math.Max(10, maxSeconds - (int)clock.Elapsed.TotalSeconds), clock);
                    Thread.Sleep(6000);
                    var shot = page.Send("Page.captureScreenshot", new Dictionary<string, object> { ["format"] = "png" });
                    File.WriteAllBytes(png, Convert.FromBase64String((string)shot["data"]));
                    result.Captured = true;
                    result.Errors = page.Errors.Distinct().Take(20).ToList();
                    if (!opened)
                    {
                        result.Errors.Insert(0, "the online designer did not show the report name after the upload");
                    }
                    try
                    {
                        page.Send("Browser.close");
                    }
                    catch
                    {
                        // The browser may close before it answers.
                    }
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.Problem = "online designer: " + ex.Message;
                return result;
            }
            finally
            {
                ProcessRunner.Kill(process.Id);
                result.Seconds = clock.Elapsed.TotalSeconds;
                try
                {
                    Directory.Delete(profile, true);
                }
                catch
                {
                    // The browser may still hold files for a moment; the temporary profile is left behind then.
                }
            }
        }

        static bool WaitFor(Cdp page, string condition, int seconds, Stopwatch clock)
        {
            DateTime end = DateTime.Now.AddSeconds(seconds);
            while (DateTime.Now < end)
            {
                var value = page.Send("Runtime.evaluate", new Dictionary<string, object> { ["expression"] = "!!(" + condition + ")", ["returnByValue"] = true });
                if (value.TryGetValue("result", out object r) && r is Dictionary<string, object> inner && inner.TryGetValue("value", out object v) && v is bool b && b)
                {
                    return true;
                }
                Thread.Sleep(1000);
            }
            return false;
        }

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
