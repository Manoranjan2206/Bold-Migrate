using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace BoldReports.Convertor.CrystalReportToSSRS.Snapshots
{
    /// <summary>A minimal Chrome DevTools Protocol client for one page target.</summary>
    internal sealed class Cdp : IDisposable
    {
        readonly ClientWebSocket _socket = new ClientWebSocket();
        readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        readonly Dictionary<string, string> _requests = new Dictionary<string, string>();
        int _id;

        public List<string> Errors { get; } = new List<string>();

        /// <summary>
        /// Scripts and documents the network refused to deliver, as "url: reason". Bold's designer and
        /// viewer scripts come from a CDN, and a blocked, proxied or unreachable CDN cannot be fixed by
        /// loading the page again — so one of these ends the retry loop at once rather than paying the
        /// full page timeout three times over. Requires Network.enable.
        /// </summary>
        public List<string> BlockedLoads { get; } = new List<string>();

        public static Cdp ConnectToPage(int port, TimeSpan timeout)
        {
            DateTime end = DateTime.Now + timeout;
            while (true)
            {
                try
                {
                    using (var web = new WebClient())
                    {
                        var targets = new JavaScriptSerializer().Deserialize<List<Dictionary<string, object>>>(web.DownloadString("http://127.0.0.1:" + port + "/json/list"));
                        var target = targets.FirstOrDefault(t => (string)t["type"] == "page");
                        if (target != null)
                        {
                            var cdp = new Cdp();
                            cdp._socket.ConnectAsync(new Uri((string)target["webSocketDebuggerUrl"]), CancellationToken.None).GetAwaiter().GetResult();
                            return cdp;
                        }
                    }
                }
                catch (Exception) when (DateTime.Now < end)
                {
                    // The browser is still starting.
                }
                if (DateTime.Now >= end)
                {
                    throw new TimeoutException("the browser's debugging port did not answer");
                }
                Thread.Sleep(500);
            }
        }

        public Dictionary<string, object> Send(string method, Dictionary<string, object> parameters = null)
        {
            int id = Post(method, parameters);
            while (true)
            {
                Dictionary<string, object> reply = Receive();
                if (reply.TryGetValue("id", out object replyId) && Convert.ToInt32(replyId) == id)
                {
                    if (reply.TryGetValue("error", out object error))
                    {
                        throw new InvalidOperationException(method + ": " + _json.Serialize(error));
                    }
                    return reply.TryGetValue("result", out object r) && r is Dictionary<string, object> d ? d : new Dictionary<string, object>();
                }
                Observe(reply);
            }
        }

        /// <summary>Sends a command without waiting for its answer; returns its id.</summary>
        int Post(string method, Dictionary<string, object> parameters = null)
        {
            int id = ++_id;
            string message = _json.Serialize(new Dictionary<string, object> { ["id"] = id, ["method"] = method, ["params"] = parameters ?? new Dictionary<string, object>() });
            _socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(message)), WebSocketMessageType.Text, true, CancellationToken.None).GetAwaiter().GetResult();
            return id;
        }

        public void ClearErrors()
        {
            Errors.Clear();
            BlockedLoads.Clear();
            _requests.Clear();
        }

        public int Number(Dictionary<string, object> value, params string[] path)
        {
            object current = value;
            foreach (string key in path)
            {
                current = ((Dictionary<string, object>)current)[key];
            }
            return Convert.ToInt32(current);
        }

        /// <summary>
        /// Keeps the page's exceptions, console errors and dialogs. A dialog (alert, confirm) blocks the page until it is
        /// closed, so it is closed at once; its message is kept as an error.
        /// </summary>
        void Observe(Dictionary<string, object> message)
        {
            if (!message.TryGetValue("method", out object method) || !(message.TryGetValue("params", out object p) && p is Dictionary<string, object> parameters))
            {
                return;
            }
            if ((string)method == "Page.javascriptDialogOpening")
            {
                Errors.Add("dialog: " + First(parameters.TryGetValue("message", out object text) ? Convert.ToString(text) : string.Empty));
                Post("Page.handleJavaScriptDialog", new Dictionary<string, object> { ["accept"] = true });
            }
            else if ((string)method == "Runtime.exceptionThrown" && parameters.TryGetValue("exceptionDetails", out object details) && details is Dictionary<string, object> d)
            {
                string text = d.TryGetValue("exception", out object e) && e is Dictionary<string, object> ex && ex.TryGetValue("description", out object description) ? (string)description : (string)d["text"];
                Errors.Add("script error: " + First(text));
            }
            else if ((string)method == "Runtime.consoleAPICalled" && (string)parameters["type"] == "error" && parameters["args"] is System.Collections.ArrayList args)
            {
                Errors.Add("console error: " + First(string.Join(" ", args.OfType<Dictionary<string, object>>().Select(a => a.TryGetValue("value", out object v) ? Convert.ToString(v) : a.TryGetValue("description", out object desc) ? Convert.ToString(desc) : string.Empty))));
            }
            else if ((string)method == "Network.requestWillBeSent")
            {
                // Only loadingFailed carries the request id, so the url has to be kept from the request.
                if (_requests.Count < 500 &&
                    parameters.TryGetValue("requestId", out object requestId) &&
                    parameters.TryGetValue("request", out object request) && request is Dictionary<string, object> r &&
                    r.TryGetValue("url", out object url))
                {
                    _requests[Convert.ToString(requestId)] = Convert.ToString(url);
                }
            }
            else if ((string)method == "Network.loadingFailed")
            {
                string type = parameters.TryGetValue("type", out object kind) ? Convert.ToString(kind) : string.Empty;
                // A script or the document itself: a stylesheet or an image that does not arrive is cosmetic
                // and must not end a run that would otherwise have produced a usable render.
                if (type == "Script" || type == "Document")
                {
                    string reason = parameters.TryGetValue("errorText", out object error) ? Convert.ToString(error) : "the request failed";
                    // A page that navigates away cancels its own requests; that is not a blocked CDN.
                    if (reason != "net::ERR_ABORTED")
                    {
                        string id = parameters.TryGetValue("requestId", out object failedId) ? Convert.ToString(failedId) : string.Empty;
                        string address = _requests.TryGetValue(id, out string known) ? known : "(unknown url)";
                        if (address.Length > 160)
                        {
                            address = address.Substring(0, 160) + "…";
                        }
                        BlockedLoads.Add(address + ": " + reason);
                    }
                }
            }
        }

        static string First(string text) => (text ?? string.Empty).Split('\n')[0].Trim();

        Dictionary<string, object> Receive()
        {
            var buffer = new byte[1 << 16];
            using (var stream = new MemoryStream())
            {
                WebSocketReceiveResult received;
                do
                {
                    var task = _socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                    if (!task.Wait(TimeSpan.FromSeconds(60)))
                    {
                        throw new TimeoutException("the browser stopped answering");
                    }
                    received = task.Result;
                    stream.Write(buffer, 0, received.Count);
                }
                while (!received.EndOfMessage);
                return _json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(stream.ToArray()));
            }
        }

        public void Dispose() => _socket.Dispose();
    }
}
