// A fake AI-enabled Works app for the Works Connector tests (test only, never shipped). It has no window: an
// HttpListener on 127.0.0.1 with /health and /mcp (the Bearer token required), and agent.json written as the real apps write
// it while their AI server runs.
//   FakeApp.exe --profile <dir> [--sse] [--slow-health <n>] [--lifetime <seconds>]
// Each start adds a line to <dir>\launches.txt, so a test can tell whether the connector started it, and writes
// <dir>\process.json: the arguments it got and the MSIX package it runs inside ("" for none).
//   --sse              answers /mcp as text/event-stream: a progress notification, then the answer over two data: lines
//   --slow-health <n>  the first n /health requests take 6 s, longer than the connector's 5 s timeout: a busy app
//   --start-delay <s>  waits s seconds after starting before it opens its port and writes agent.json: a slow cold start
//   --lifetime <s>     exits by itself after s seconds (default 120), so a run that fails leaves nothing behind
// Tools: echo (what it was given and which AI app asked), slow (answers after 1.5 s), seen (the methods it has been sent).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

static class FakeApp {
  static string token;
  static int port, slowHealth, startDelay;
  static bool sse;
  static readonly List<string> seen = new List<string>();

  static int Main(string[] args) {
    string profile = null;
    int lifetime = 120;
    for (int i = 0; i < args.Length - 1; i++) {
      if (args[i] == "--profile") profile = args[i + 1];
      else if (args[i] == "--slow-health") slowHealth = int.Parse(args[i + 1]);
      else if (args[i] == "--lifetime") lifetime = int.Parse(args[i + 1]);
      else if (args[i] == "--start-delay") startDelay = int.Parse(args[i + 1]);
    }
    sse = Array.IndexOf(args, "--sse") >= 0;
    if (profile == null) return 2;
    new Thread(delegate() { Thread.Sleep(lifetime * 1000); Environment.Exit(0); }) { IsBackground = true }.Start();
    Directory.CreateDirectory(profile);
    int pid = Process.GetCurrentProcess().Id;
    File.AppendAllText(Path.Combine(profile, "launches.txt"), pid + Environment.NewLine);
    File.WriteAllText(Path.Combine(profile, "process.json"), Json.Write(new Dictionary<string, object> { { "args", args }, { "package", Package() } }));
    if (startDelay > 0) Thread.Sleep(startDelay * 1000);   // a slow cold start: running, but nothing answers and agent.json isn't there yet

    var listener = new HttpListener();
    var probe = new TcpListener(IPAddress.Loopback, 0);
    probe.Start();
    port = ((IPEndPoint)probe.LocalEndpoint).Port;
    probe.Stop();
    listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
    listener.Start();
    token = Guid.NewGuid().ToString("N");
    string agent = Path.Combine(profile, "agent.json"), tmp = agent + ".tmp";
    File.WriteAllText(tmp, Json.Write(new Dictionary<string, object> { { "port", port }, { "token", token }, { "pid", pid }, { "version", "9.9.9" } }));
    if (File.Exists(agent)) File.Replace(tmp, agent, null); else File.Move(tmp, agent);

    while (true) {
      var ctx = listener.GetContext();
      new Thread(delegate() {
        try { Serve(ctx); } catch (Exception) { try { ctx.Response.Abort(); } catch (Exception) { } }
      }) { IsBackground = true }.Start();
    }
  }

  static void Serve(HttpListenerContext ctx) {
    var req = ctx.Request;
    var res = ctx.Response;
    string path = req.Url.AbsolutePath;
    if (path == "/health") {
      if (Interlocked.Decrement(ref slowHealth) >= 0) Thread.Sleep(6000);
      Reply(res, 200, "text/plain", "ok");
      return;
    }
    if (path != "/mcp" || req.HttpMethod != "POST") { Reply(res, 404, "text/plain", "not found"); return; }
    if (req.Headers["Authorization"] != "Bearer " + token) { Reply(res, 401, "application/json", "{\"detail\":\"wrong token\"}"); return; }
    string accept = req.Headers["Accept"] ?? "";
    if (!(req.ContentType ?? "").StartsWith("application/json") || accept.IndexOf("application/json") < 0 || accept.IndexOf("text/event-stream") < 0
        || req.Headers["Host"] != "127.0.0.1:" + port) {
      Reply(res, 400, "text/plain", "missing headers");
      return;
    }
    string body;
    using (var r = new StreamReader(req.InputStream, Encoding.UTF8)) body = r.ReadToEnd();
    string client = req.Headers["X-Works-Client"] ?? "nobody";
    object message = Json.Read(body);
    var batch = message as object[];
    var answers = new List<object>();
    foreach (var item in batch ?? new[] { message }) {
      var a = Answer(item as Dictionary<string, object>, client);
      if (a != null) answers.Add(a);
    }
    if (answers.Count == 0) { res.StatusCode = 202; res.Close(); return; }
    string json = batch != null ? Json.Write(answers.ToArray()) : Json.Write(answers[0]);
    if (!sse) { Reply(res, 200, "application/json", json); return; }
    int cut = json.IndexOf(',') + 1;   // just after "jsonrpc":"2.0", where JSON allows a line break
    Reply(res, 200, "text/event-stream",
      "event: message\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\",\"params\":{\"progressToken\":\"fake\",\"progress\":1}}\n\n" +
      "event: message\ndata: " + json.Substring(0, cut) + "\ndata: " + json.Substring(cut) + "\n\n");
  }

  static object Answer(Dictionary<string, object> m, string client) {
    if (m == null) return Error(null, -32600, "Invalid Request");
    string method = Json.Str(m, "method");
    lock (seen) seen.Add(method ?? "(answer)");
    if (method == null || !m.ContainsKey("id")) return null;
    object id = m["id"];
    object p;
    var ps = m.TryGetValue("params", out p) ? p as Dictionary<string, object> : null;
    switch (method) {
      case "initialize":
        return Result(id, new Dictionary<string, object> { { "protocolVersion", Json.Str(ps, "protocolVersion") ?? "2025-06-18" },
          { "capabilities", new Dictionary<string, object> { { "tools", new Dictionary<string, object>() } } },
          { "serverInfo", new Dictionary<string, object> { { "name", "fake-live" }, { "version", "9.9.9" } } } });
      case "ping": return Result(id, new Dictionary<string, object>());
      case "tools/list":
        return Result(id, new Dictionary<string, object> { { "tools", new object[] { new Dictionary<string, object> {
          { "name", "live_tool" }, { "description", "A tool the running app lists" }, { "inputSchema", new Dictionary<string, object> { { "type", "object" } } } } } } });
      case "tools/call":
        string name = Json.Str(ps, "name"), text;
        object args;
        var given = ps != null && ps.TryGetValue("arguments", out args) ? args as Dictionary<string, object> : null;
        if (name == "slow") { Thread.Sleep(1500); text = "live slow"; }
        else if (name == "seen") { lock (seen) text = string.Join(",", seen); }
        else text = "live echo " + (Json.Str(given, "text") ?? "") + " from " + client;
        return Result(id, new Dictionary<string, object> { { "content", new object[] { new Dictionary<string, object> { { "type", "text" }, { "text", text } } } } });
      default:
        return Error(id, -32601, "Method not found");
    }
  }

  [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
  static extern int GetCurrentPackageFullName(ref int length, StringBuilder name);

  static string Package() {
    try { int n = 1024; var sb = new StringBuilder(n); return GetCurrentPackageFullName(ref n, sb) == 0 ? sb.ToString() : ""; } catch (EntryPointNotFoundException) { return ""; }
  }

  static Dictionary<string, object> Result(object id, object result) { return new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id }, { "result", result } }; }

  static Dictionary<string, object> Error(object id, int code, string message) {
    return new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id }, { "error", new Dictionary<string, object> { { "code", code }, { "message", message } } } };
  }

  static void Reply(HttpListenerResponse res, int code, string type, string text) {
    byte[] b = Encoding.UTF8.GetBytes(text);
    res.StatusCode = code; res.ContentType = type; res.ContentLength64 = b.Length;
    res.OutputStream.Write(b, 0, b.Length);
    res.Close();
  }
}
