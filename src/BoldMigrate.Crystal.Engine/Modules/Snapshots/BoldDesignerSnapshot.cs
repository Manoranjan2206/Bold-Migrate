using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BoldReports.Convertor.CrystalReportToSSRS.Snapshots
{
    internal sealed class DesignerResult
    {
        public bool Captured;
        public string Png;
        public string Problem;
        public List<string> Errors = new List<string>();
        public double Seconds;

        /// <summary>
        /// The network refused a script or the page itself (headless designer only). A damaged profile cache
        /// and a blocked CDN read the same way in the page's own errors; this one says the request never
        /// arrived, which no amount of cache-wiping or retrying can mend.
        /// </summary>
        public bool NetworkBlocked;

        /// <summary>The designer opened the report (headless designer only).</summary>
        public bool Opened;

        /// <summary>Console messages of the designer page that are not errors of the report.</summary>
        public List<string> Notes = new List<string>();

        // The Report Viewer's preview of the report (headless designer only).
        public bool ViewerChecked, ViewerRendered;
        public string ViewerPng, ViewerPages, ViewerText;
        public List<string> ViewerErrors = new List<string>();
    }

    /// <summary>
    /// Opens an RDL in the Bold Reports Report Designer (desktop), waits until it has loaded the report, captures the
    /// designer window and closes it. The designer's log (%LOCALAPPDATA%\ReportDesigner\report_designer_&lt;pid&gt;.log)
    /// gives the errors its designer surface raised for the report (its own license notice is not one of them).
    /// </summary>
    internal static class BoldDesignerSnapshot
    {
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);

        [StructLayout(LayoutKind.Sequential)]
        struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        const uint RenderFullContent = 2;
        const int Maximize = 3;

        public static DesignerResult Capture(string designer, string rdl, string png, int maxSeconds)
        {
            var result = new DesignerResult { Png = png };
            if (string.IsNullOrEmpty(designer) || !File.Exists(designer))
            {
                result.Problem = "Bold Reports Report Designer not found (" + designer + ")";
                return result;
            }
            var clock = Stopwatch.StartNew();
            // The designer's browser engine writes its own log lines to standard output; they are read and dropped.
            var info = new ProcessStartInfo(designer, "\"" + rdl + "\"")
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(designer),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            Process process = Process.Start(info);
            process.OutputDataReceived += (s, e) => { };
            process.ErrorDataReceived += (s, e) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            string log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReportDesigner", "report_designer_" + process.Id + ".log");
            try
            {
                // Loaded: the window is up, the designer's web host has started and its log has been quiet for a while.
                long lastLength = -1;
                double lastChange = 0, started = -1;
                while (clock.Elapsed.TotalSeconds < maxSeconds)
                {
                    Thread.Sleep(1000);
                    if (process.HasExited)
                    {
                        result.Problem = "the designer closed by itself (exit code " + process.ExitCode + ")";
                        return result;
                    }
                    long length = File.Exists(log) ? new FileInfo(log).Length : 0;
                    double now = clock.Elapsed.TotalSeconds;
                    if (length != lastLength)
                    {
                        lastLength = length;
                        lastChange = now;
                    }
                    if (started < 0 && ReadLog(log).Contains("Base Address"))
                    {
                        started = now;
                    }
                    process.Refresh();
                    if (started >= 0 && process.MainWindowHandle != IntPtr.Zero && now - started >= 20 && now - lastChange >= 8)
                    {
                        break;
                    }
                }
                process.Refresh();
                IntPtr window = process.MainWindowHandle;
                if (window == IntPtr.Zero || !IsWindowVisible(window))
                {
                    result.Problem = "the designer window did not appear within " + maxSeconds + " s";
                    return result;
                }
                ShowWindow(window, Maximize);
                SetForegroundWindow(window);
                Thread.Sleep(3000);
                result.Captured = Snap(window, png);
                if (!result.Captured)
                {
                    result.Problem = "the designer window could not be captured";
                }
                result.Errors = Errors(ReadLog(log));
                return result;
            }
            finally
            {
                ProcessRunner.Kill(process.Id);
                result.Seconds = clock.Elapsed.TotalSeconds;
            }
        }

        static string ReadLog(string log)
        {
            try
            {
                using (var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>Script and server errors the designer logged; its own license notice is left out.</summary>
        static List<string> Errors(string log) =>
            log.Split('\n').Select(l => l.Trim())
                .Where(l => (l.Contains("TypeError") || l.Contains("Uncaught") || l.Contains("ERROR") || l.Contains("Exception")) &&
                            !l.Contains("IsLicenseExpire") && !l.Contains("license has expired") && !l.StartsWith("#", StringComparison.Ordinal))
                .Distinct().Take(20).ToList();

        static bool Snap(IntPtr window, string png)
        {
            if (!GetWindowRect(window, out Rect r) || r.Right - r.Left < 50 || r.Bottom - r.Top < 50)
            {
                return false;
            }
            int width = r.Right - r.Left, height = r.Bottom - r.Top;
            using (var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    IntPtr hdc = g.GetHdc();
                    bool printed = PrintWindow(window, hdc, RenderFullContent);
                    g.ReleaseHdc(hdc);
                    if (!printed || Blank(bitmap))
                    {
                        g.CopyFromScreen(r.Left, r.Top, 0, 0, new Size(width, height));
                    }
                }
                if (Blank(bitmap))
                {
                    return false;
                }
                bitmap.Save(png, ImageFormat.Png);
            }
            return true;
        }

        /// <summary>True when a sample of the pixels is all one colour (a window that drew nothing).</summary>
        static bool Blank(Bitmap bitmap)
        {
            var colours = new HashSet<int>();
            for (int y = 0; y < bitmap.Height; y += Math.Max(1, bitmap.Height / 40))
            {
                for (int x = 0; x < bitmap.Width; x += Math.Max(1, bitmap.Width / 40))
                {
                    colours.Add(bitmap.GetPixel(x, y).ToArgb());
                    if (colours.Count > 3)
                    {
                        return false;
                    }
                }
            }
            return true;
        }
    }
}
