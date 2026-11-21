// Works Connector: the stdio MCP server that AI apps (Claude Code, Codex, Claude Desktop, Cursor, Hermes) run for ClipWorks,
// RoadWorks, VoxWorks and LeafWorks. BaseWorks carries it inside, writes it to <AppsFolder>\BaseWorks\WorksConnector.exe
// and records that path in each app's settings file, where the app's own settings show it.
//
//   WorksConnector.exe --app <clipworks|roadworks|voxworks|leafworks> --agent-file <the app's agent.json>
//                        --default-tools <the app's shipped agent-tools.default.json> [--needs-ai-switch]
//                        --launch <the app's exe> [its args...]
//
// It passes messages on and runs no app code. A windows-subsystem program, so it never has a console. It reads
// newline-delimited JSON-RPC on stdin, answers on stdout, logs only to stderr (never the token) and exits when stdin closes.
//   The app is open when agent.json ({port, token, pid, version}) exists, its pid is alive and GET /health answers 200 (5 s
//   timeout, one retry). Then each message goes to POST /mcp as it is, and the app's answer comes back.
//   While the app is closed, the connector answers from the app's tool files and starts nothing. Only a tools/call starts
//   the app (detached; the app decides its window), waits up to 30 s for it to open, then passes the call on. An app it
//   started that is still coming up after those 30 s is waited for by the next tools/call, not started a second time.
//   A live pid whose /health is slow is a busy app: a tools/call waits up to 30 s for it and never starts a second copy.
//   --needs-ai-switch (VoxWorks): no agent-tools.json means AI access is off, so no tools and no launch.
//   Inside an AI app's MSIX package (the Claude desktop app's), the app is started outside it, through a short-lived copy
//   of this program (WorksConnector.exe --start <app exe> [args...]); see Launch.
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class Connector {
  static readonly string[] Protocols = { "2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25" };   // oldest to newest
  const int HealthTimeout = 5000, OpenWait = 30000;
  const string Usage = "Usage: WorksConnector.exe --app <clipworks|roadworks|voxworks|leafworks> --agent-file <agent.json> --default-tools <agent-tools.default.json> [--needs-ai-switch] --launch <app exe> [args...]";
  static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
  static readonly object outLock = new object(), logLock = new object(), launchLock = new object();
  static string app, title, agentFile, toolsFile, defaultTools, exe;
  static string[] exeArgs = new string[0];
  static bool needsSwitch;
  static volatile string client;   // clientInfo.name from initialize, sent to the app as X-Works-Client
  static IntPtr started;           // the app this program started itself (outside a package), while it is being waited for
  static TextWriter output, log;

  enum State { Closed, Busy, Open }
  class Agent { public State State; public int Port; public string Token; }

  static int Main(string[] args) {
    if (args.Length >= 2 && args[0] == "--start") return Start(args);
    log = new StreamWriter(Console.OpenStandardError(), Utf8) { AutoFlush = true };
    string problem = ReadArgs(args);
    if (problem != null) { Log(problem + " " + Usage); return 2; }
    // A program with no window still gets Windows' "starting" cursor until it checks for messages once.
    Msg m;
    PeekMessage(out m, IntPtr.Zero, 0, 0, 0);
    output = new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true };
    ServicePointManager.Expect100Continue = false;
    ServicePointManager.UseNagleAlgorithm = false;
    ServicePointManager.DefaultConnectionLimit = 64;   // calls run side by side; .NET's default is two at a time
    // An app started from here must start as it does from its shortcut. Electron-based AI apps can hand their servers this
    // variable, which would make a Works app (an Electron app too) run as plain Node with no window.
    Environment.SetEnvironmentVariable("ELECTRON_RUN_AS_NODE", null);
    Log("serving " + title);

    var input = new StreamReader(Console.OpenStandardInput(), Utf8);
    string line;
    while ((line = input.ReadLine()) != null) {
      if (line.Trim().Length == 0) continue;
      object message;
      try { message = Json.Read(line); } catch (Exception) { Send(Error(null, -32700, "Parse error")); continue; }
      NoteClient(message);   // here, in order, so a call that follows initialize already carries the client's name
      string raw = line;
      new Thread(delegate() { Handle(raw, message); }) { IsBackground = true }.Start();
    }
    Log("stdin closed, exiting");
    return 0;
  }

  // ---------------------------------------------------------------------------------------------- messages
  static void Handle(string raw, object message) {
    try {
      var batch = message as object[];
      if (batch != null) { HandleBatch(raw, batch); return; }
      var m = message as Dictionary<string, object>;
      if (m == null) { Send(Error(null, -32600, "Invalid Request")); return; }
      bool call = Json.Str(m, "method") == "tools/call";
      string why = null;
      Agent a = call ? Ready(out why) : Probe();
      if (a != null && a.State == State.Open) { Relay(a, raw, Ids(m), false); return; }
      if (call) { if (m.ContainsKey("id")) Send(Error(m["id"], -32000, why)); return; }
      var reply = Local(m);
      if (reply != null) Send(reply);
    } catch (Exception ex) {
      Log("couldn't handle a message: " + ex.Message);
      var m = message as Dictionary<string, object>;
      if (m != null && m.ContainsKey("id") && m.ContainsKey("method")) Send(Error(m["id"], -32603, "Internal error"));
    }
  }

  // A batch goes to an open app as it is. With the app closed, each message is answered here, in order; only a tools/call
  // in the batch starts the app, and then the whole batch goes to it.
  static void HandleBatch(string raw, object[] batch) {
    if (batch.Length == 0) { Send(Error(null, -32600, "Invalid Request")); return; }
    bool call = false;
    foreach (var item in batch) { var m = item as Dictionary<string, object>; if (m != null && Json.Str(m, "method") == "tools/call") call = true; }
    string why = null;
    Agent a = call ? Ready(out why) : Probe();
    if (a != null && a.State == State.Open) { Relay(a, raw, Ids(batch), true); return; }
    var replies = new List<object>();
    foreach (var item in batch) {
      var m = item as Dictionary<string, object>;
      if (m == null) replies.Add(Error(null, -32600, "Invalid Request"));
      else if (Json.Str(m, "method") == "tools/call") { if (m.ContainsKey("id")) replies.Add(Error(m["id"], -32000, why)); }
      else { var r = Local(m); if (r != null) replies.Add(r); }
    }
    if (replies.Count > 0) Send(replies.ToArray());
  }

  static void NoteClient(object message) {
    var list = message as object[] ?? new[] { message };
    foreach (var item in list) {
      var m = item as Dictionary<string, object>;
      if (m == null || Json.Str(m, "method") != "initialize") continue;
      string name = Json.Str(Get(Get(m, "params"), "clientInfo"), "name");
      if (name == null) continue;
      var sb = new StringBuilder();
      foreach (char c in name) if (c >= 0x20 && c < 0x7f && sb.Length < 100) sb.Append(c);   // a header value: plain ASCII
      if (sb.ToString().Trim().Length > 0) client = sb.ToString().Trim();
    }
  }

  // The ids of the requests in a message or batch: the ones that need an answer even when passing them on fails.
  static List<object> Ids(object message) {
    var ids = new List<object>();
    foreach (var item in message as object[] ?? new[] { message }) {
      var m = item as Dictionary<string, object>;
      if (m != null && m.ContainsKey("id") && m.ContainsKey("method")) ids.Add(m["id"]);
    }
    return ids;
  }

  // ---------------------------------------------------------------------------------------------- answers while closed
  static object Local(Dictionary<string, object> m) {
    string method = Json.Str(m, "method");
    if (method == null || !m.ContainsKey("id")) return null;   // a notification, or a client's answer: nothing to say
    object id = m["id"];
    switch (method) {
      case "initialize": return Result(id, Initialize(m));
      case "ping": case "logging/setLevel": return Result(id, new Dictionary<string, object>());
      case "tools/list": return Result(id, Obj("tools", Tools()));
      case "prompts/list": return Result(id, Obj("prompts", new object[0]));
      case "resources/list": return Result(id, Obj("resources", new object[0]));
      case "resources/templates/list": return Result(id, Obj("resourceTemplates", new object[0]));
      case "completion/complete": return Result(id, Obj("completion", Obj("values", new object[0])));
      default: return Error(id, -32601, "Method not found: " + method);
    }
  }

  // The client's protocol version when it's one of ours, else the newest. Name, version and instructions come from the
  // app's saved tools file, each falling back to the file the app shipped.
  static Dictionary<string, object> Initialize(Dictionary<string, object> m) {
    string asked = Json.Str(Get(m, "params"), "protocolVersion");
    var saved = ReadFile(toolsFile);
    var shipped = ReadFile(defaultTools);
    var result = new Dictionary<string, object> {
      { "protocolVersion", Array.IndexOf(Protocols, asked) >= 0 ? asked : Protocols[Protocols.Length - 1] },
      { "capabilities", Obj("tools", new Dictionary<string, object>()) },
      { "serverInfo", new Dictionary<string, object> {
        { "name", Json.Str(saved, "name") ?? Json.Str(shipped, "name") ?? title },
        { "version", Json.Str(saved, "version") ?? Json.Str(shipped, "version") ?? "0" } } } };
    string instructions = Json.Str(saved, "instructions") ?? Json.Str(shipped, "instructions");
    if (instructions != null) result["instructions"] = instructions;
    return result;
  }

  // The app keeps agent-tools.json current; until it has written one, its shipped list stands in. With --needs-ai-switch a
  // missing agent-tools.json means AI access is off: no tools.
  static object[] Tools() {
    if (File.Exists(toolsFile)) { var saved = ReadFile(toolsFile); if (saved != null) return List(saved, "tools"); }
    else if (needsSwitch) return new object[0];
    return List(ReadFile(defaultTools), "tools");
  }

  static string AiOff { get { return "AI access is off in " + title + ". Turn it on in " + title + (title.EndsWith("s") ? "'" : "'s") + " Settings, then try again."; } }

  // ---------------------------------------------------------------------------------------------- is the app open?
  static Agent Probe() {
    var a = new Agent { State = State.Closed };
    var d = ReadFile(agentFile);
    if (d == null) return a;
    a.Port = (int)Json.Long(d, "port");
    a.Token = Json.Str(d, "token");
    if (a.Port <= 0 || a.Port > 65535 || string.IsNullOrEmpty(a.Token) || !Alive((int)Json.Long(d, "pid"))) return a;
    for (int attempt = 0; attempt < 2; attempt++) {
      int h = Health(a);
      if (h == 200) { a.State = State.Open; return a; }
      a.State = h == 0 ? State.Closed : State.Busy;   // nothing listening, or something there that's slow or not ready
      if (h == 0 && attempt == 0) Thread.Sleep(200);
    }
    return a;
  }

  // The HTTP status /health answered, -1 when it took longer than 5 s, 0 when nothing answered on the port.
  static int Health(Agent a) {
    try {
      var r = Request(a, "/health", "GET");
      r.Timeout = HealthTimeout; r.ReadWriteTimeout = HealthTimeout;
      using (var res = (HttpWebResponse)r.GetResponse()) return (int)res.StatusCode;
    } catch (WebException ex) {
      var res = ex.Response as HttpWebResponse;
      if (res != null) { int code = (int)res.StatusCode; res.Close(); return code; }
      return ex.Status == WebExceptionStatus.Timeout ? -1 : 0;
    } catch (Exception) {
      return 0;
    }
  }

  // For a tools/call: the open app, starting it first when it's closed. One at a time, so calls that arrive together start
  // it once. Null, with the reason, when it can't be reached. An app this program started that is still coming up (a slow
  // cold start that outlasted the 30 s of an earlier call) is waited for, never started a second time.
  static Agent Ready(out string why) {
    why = null;
    lock (launchLock) {
      var a = Probe();
      if (a.State == State.Open) return a;
      if (a.State == State.Busy) {
        a = WaitForOpen(true);
        if (a.State == State.Open) return a;
        if (a.State == State.Busy) { why = title + " is open but didn't answer within 30 seconds. Try again in a moment."; return null; }
      }
      if (needsSwitch && !File.Exists(toolsFile)) { why = AiOff; return null; }
      if (Starting()) {
        a = WaitForOpen(false);
        if (a.State == State.Open) return a;
        if (Starting()) { why = title + " didn't open within 30 seconds. Open it, then try again."; return null; }
      }
      string failed = Launch();
      if (failed != null) { why = title + " couldn't be started (" + failed + ")."; return null; }
      a = WaitForOpen(false);
      if (a.State == State.Open) return a;
      why = title + " didn't open within 30 seconds. Open it, then try again.";
      return null;
    }
  }

  // The program Launch started is still running (so it may yet open); a handle, so a reused process number can't pass for it.
  static bool Starting() { return started != IntPtr.Zero && WaitForSingleObject(started, 0) == 0x102; }

  // Up to 30 s. whileBusy: stop early if the busy app goes away, so it can be started instead.
  static Agent WaitForOpen(bool whileBusy) {
    var until = DateTime.UtcNow.AddMilliseconds(OpenWait);
    while (true) {
      var a = Probe();
      if (a.State == State.Open || (whileBusy && a.State == State.Closed) || DateTime.UtcNow >= until) return a;
      Thread.Sleep(250);
    }
  }

  // ---------------------------------------------------------------------------------------------- passing messages on
  static HttpWebRequest Request(Agent a, string path, string method) {
    var r = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + a.Port + path);
    r.Method = method; r.Proxy = null; r.KeepAlive = false; r.AllowAutoRedirect = false;
    r.Host = "127.0.0.1:" + a.Port;
    r.Headers[HttpRequestHeader.Authorization] = "Bearer " + a.Token;
    return r;
  }

  static void Relay(Agent a, string raw, List<object> ids, bool batch) {
    string why;
    try {
      var r = Request(a, "/mcp", "POST");
      r.ContentType = "application/json";
      r.Accept = "application/json, text/event-stream";
      string c = client;
      if (c != null) r.Headers["X-Works-Client"] = c;
      r.Timeout = Timeout.Infinite; r.ReadWriteTimeout = Timeout.Infinite;   // a tool may work for a long time; the AI app has its own limit
      byte[] body = Utf8.GetBytes(raw);
      r.ContentLength = body.Length;
      using (var s = r.GetRequestStream()) s.Write(body, 0, body.Length);
      using (var res = (HttpWebResponse)r.GetResponse()) Forward(res);
      return;
    } catch (WebException ex) {
      var res = ex.Response as HttpWebResponse;
      if (res != null) {
        using (res) {
          string text;
          using (var sr = new StreamReader(res.GetResponseStream(), Utf8)) text = sr.ReadToEnd();
          if (IsJsonRpc(text)) { SendRaw(text); return; }   // the app's own JSON-RPC error goes back as it is
          int code = (int)res.StatusCode;
          why = code == 401 || code == 403 ? title + " didn't accept the connector's key. Close " + title + ", open it again, then try again."
                                           : title + " answered HTTP " + code + ".";
        }
      } else {
        why = title + " stopped answering (" + ex.Status + ").";
      }
    } catch (Exception ex) {
      why = title + " couldn't be reached (" + ex.Message + ").";
    }
    Log(why);
    if (ids.Count == 0) return;
    if (!batch) { Send(Error(ids[0], -32000, why)); return; }
    var errors = new List<object>();
    foreach (var id in ids) errors.Add(Error(id, -32000, why));
    Send(errors.ToArray());
  }

  // 202 or an empty body: nothing to send. An event stream: the JSON in each event's data: lines, one message per event.
  static void Forward(HttpWebResponse res) {
    if ((int)res.StatusCode == 202) return;
    using (var reader = new StreamReader(res.GetResponseStream(), Utf8)) {
      if (!(res.ContentType ?? "").StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase)) { SendRaw(reader.ReadToEnd()); return; }
      var data = new StringBuilder();
      bool any = false;
      string line;
      while ((line = reader.ReadLine()) != null) {
        if (line.Length == 0) { if (any) SendRaw(data.ToString()); data.Length = 0; any = false; continue; }
        if (!line.StartsWith("data:")) continue;   // event:, id:, retry: and comments carry no message
        string v = line.Substring(5);
        if (v.StartsWith(" ")) v = v.Substring(1);
        if (any) data.Append('\n');
        data.Append(v);
        any = true;
      }
      if (any) SendRaw(data.ToString());
    }
  }

  static bool IsJsonRpc(string text) {
    try {
      object o = Json.Read(text);
      var list = o as object[] ?? new[] { o };
      if (list.Length == 0) return false;
      foreach (var item in list) { var m = item as Dictionary<string, object>; if (m == null || !m.ContainsKey("jsonrpc")) return false; }
      return true;
    } catch (Exception) {
      return false;
    }
  }

  // ---------------------------------------------------------------------------------------------- starting the app
  // Detached, with no handles of ours: the app must not inherit this program's stdin and stdout (an AI app's pipes), or it
  // could write into the conversation and keep it open. CREATE_NO_WINDOW only matters to a console program, which then gets
  // no visible console; a windowed app decides its own window. CREATE_BREAKAWAY_FROM_JOB lets the app outlive an AI app
  // that ends its servers' job; where the job doesn't allow that, it starts inside it.
  //   An AI app that is a packaged (MSIX) app, such as the Claude desktop app, runs this program inside its package, and
  // what this program starts would run there too: Windows would then keep the app's %APPDATA% writes in the AI app's own
  // folder (%LOCALAPPDATA%\Packages\<AI app>\LocalCache\Roaming), so the app would find other settings and work than when
  // the user opens it. So inside a package a short-lived copy of this program (--start) starts the app, and exits. That
  // copy is created with the desktop app policy PROCESS_CREATION_DESKTOP_APP_BREAKAWAY_ENABLE_PROCESS_TREE, which puts the
  // processes it creates outside the package. Outside a package the app is started directly, as always.
  static string Launch() {
    int pid, error;
    string package = Package();
    if (package != null || TestPackaged) {
      string where = package ?? "the AI app's package";
      var startArgs = new string[exeArgs.Length + 2];
      startArgs[0] = "--start"; startArgs[1] = exe;
      Array.Copy(exeArgs, 0, startArgs, 2, exeArgs.Length);
      IntPtr starter = Create(System.Reflection.Assembly.GetExecutingAssembly().Location, startArgs, EnableProcessTree, out pid, out error);
      if (starter != IntPtr.Zero) {
        uint code;
        try {
          if (WaitForSingleObject(starter, 15000) != 0 || !GetExitCodeProcess(starter, out code)) return "the program that starts it didn't finish";
        } finally {
          CloseHandle(starter);
        }
        if (code != 0) return new Win32Exception((int)code).Message;
        Log("started " + Path.GetFileName(exe) + " outside " + where + " (through process " + pid + ")");
        return null;
      }
      Log("couldn't start " + Path.GetFileName(exe) + " outside " + where + " (" + new Win32Exception(error).Message + "), so it starts inside it");
    }
    IntPtr h = Create(exe, exeArgs, 0, out pid, out error);
    if (h == IntPtr.Zero) return new Win32Exception(error).Message;
    if (started != IntPtr.Zero) CloseHandle(started);
    started = h;   // kept, to tell whether it is still coming up when a later call finds the app not open yet
    Log("started " + Path.GetFileName(exe) + " (process " + pid + ")");
    return null;
  }

  // WorksConnector.exe --start <app exe> [args...], the copy Launch starts inside a package: starts the app and exits
  // with 0, or with Windows' error when it couldn't.
  static int Start(string[] args) {
    var rest = new string[args.Length - 2];
    Array.Copy(args, 2, rest, 0, rest.Length);
    int pid, error;
    IntPtr h = Create(args[1], rest, 0, out pid, out error);
    if (h != IntPtr.Zero) CloseHandle(h);
    return error;
  }

  // The tests set WORKS_TEST_PACKAGED=1 to take the inside-a-package path on a PC where nothing runs packaged. Nothing a
  // user runs sets it.
  static readonly bool TestPackaged = Environment.GetEnvironmentVariable("WORKS_TEST_PACKAGED") == "1";

  // The full name of the MSIX package this program runs inside, or null.
  static string Package() {
    try {
      int length = 0;
      if (GetCurrentPackageFullName(ref length, null) != 122) return null;   // ERROR_INSUFFICIENT_BUFFER: there is one (else APPMODEL_ERROR_NO_PACKAGE)
      var name = new StringBuilder(length);
      return GetCurrentPackageFullName(ref length, name) == 0 ? name.ToString() : null;
    } catch (EntryPointNotFoundException) {
      return null;   // Windows 7: no packages
    }
  }

  const uint NoWindow = 0x08000000, Breakaway = 0x01000000, ExtendedStartupInfo = 0x00080000;
  const int DesktopAppPolicy = 0x00020012, EnableProcessTree = 1;   // PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY, ..._BREAKAWAY_ENABLE_PROCESS_TREE

  // Starts a program detached: no handles of ours (STARTF_USESTDHANDLES, all three empty), CREATE_NO_WINDOW, its own folder
  // as the working directory, and out of the AI app's job where the job allows it. policy: a desktop app policy for the new
  // process, or 0 for none. Returns its process handle for the caller to close, or zero with Windows' error.
  static IntPtr Create(string program, string[] args, int policy, out int pid, out int error) {
    var cmd = new StringBuilder("\"" + program + "\"");
    foreach (var arg in args) cmd.Append(' ').Append(Quote(arg));
    var si = new StartupInfoEx();
    si.StartupInfo.cb = Marshal.SizeOf(typeof(StartupInfo));
    si.StartupInfo.dwFlags = 0x100;
    uint flags = NoWindow | Breakaway;
    IntPtr list = IntPtr.Zero, value = IntPtr.Zero;
    bool listReady = false;
    pid = 0;
    try {
      if (policy != 0) {
        IntPtr size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        list = Marshal.AllocHGlobal(size);
        value = Marshal.AllocHGlobal(4);
        Marshal.WriteInt32(value, policy);
        listReady = InitializeProcThreadAttributeList(list, 1, 0, ref size);
        if (!listReady || !UpdateProcThreadAttribute(list, 0, (IntPtr)DesktopAppPolicy, value, (IntPtr)4, IntPtr.Zero, IntPtr.Zero)) {
          error = Marshal.GetLastWin32Error();
          return IntPtr.Zero;
        }
        si.StartupInfo.cb = Marshal.SizeOf(typeof(StartupInfoEx));
        si.lpAttributeList = list;
        flags |= ExtendedStartupInfo;
      }
      ProcessInformation pi;
      string dir = Path.GetDirectoryName(program);
      bool ok = CreateProcess(program, new StringBuilder(cmd.ToString()), IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, dir, ref si, out pi);
      if (!ok && Marshal.GetLastWin32Error() == 5) ok = CreateProcess(program, new StringBuilder(cmd.ToString()), IntPtr.Zero, IntPtr.Zero, false, flags & ~Breakaway, IntPtr.Zero, dir, ref si, out pi);
      if (!ok) { error = Marshal.GetLastWin32Error(); return IntPtr.Zero; }
      CloseHandle(pi.hThread);
      pid = pi.dwProcessId;
      error = 0;
      return pi.hProcess;
    } finally {
      if (listReady) DeleteProcThreadAttributeList(list);
      if (list != IntPtr.Zero) Marshal.FreeHGlobal(list);
      if (value != IntPtr.Zero) Marshal.FreeHGlobal(value);
    }
  }

  // Windows' rules for one command-line argument.
  static string Quote(string s) {
    if (s.Length > 0 && s.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return s;
    var sb = new StringBuilder("\"");
    for (int i = 0; ; i++) {
      int slashes = 0;
      while (i < s.Length && s[i] == '\\') { slashes++; i++; }
      if (i == s.Length) { sb.Append('\\', slashes * 2); break; }
      if (s[i] == '"') sb.Append('\\', slashes * 2 + 1).Append('"');
      else sb.Append('\\', slashes).Append(s[i]);
    }
    return sb.Append('"').ToString();
  }

  // Alive: the process exists and hasn't exited. One we may not open (another user's, an elevated one) exists too.
  static bool Alive(int pid) {
    if (pid <= 0) return false;
    IntPtr h = OpenProcess(0x00100000, false, pid);   // SYNCHRONIZE
    if (h == IntPtr.Zero) return Marshal.GetLastWin32Error() == 5;
    try { return WaitForSingleObject(h, 0) == 0x102; } finally { CloseHandle(h); }   // WAIT_TIMEOUT: still running
  }

  // ---------------------------------------------------------------------------------------------- small parts
  static string ReadArgs(string[] args) {
    for (int i = 0; i < args.Length; i++) {
      string a = args[i];
      if (a == "--launch") {
        if (i + 1 >= args.Length) return "--launch needs the app's program.";
        exe = args[i + 1];
        exeArgs = new string[args.Length - i - 2];
        Array.Copy(args, i + 2, exeArgs, 0, exeArgs.Length);
        break;
      }
      if (a == "--needs-ai-switch") { needsSwitch = true; continue; }
      if (i + 1 >= args.Length) return a + " needs a value.";
      if (a == "--app") app = args[++i];
      else if (a == "--agent-file") agentFile = args[++i];
      else if (a == "--default-tools") defaultTools = args[++i];
      else return "Unknown argument " + a + ".";
    }
    if (string.IsNullOrEmpty(app) || string.IsNullOrEmpty(agentFile) || string.IsNullOrEmpty(defaultTools) || string.IsNullOrEmpty(exe)) return "Missing arguments.";
    if (!Path.IsPathRooted(agentFile) || !Path.IsPathRooted(defaultTools) || !Path.IsPathRooted(exe)) return "--agent-file, --default-tools and --launch need full paths.";
    title = app == "clipworks" ? "ClipWorks" : app == "roadworks" ? "RoadWorks" : app == "voxworks" ? "VoxWorks" : app == "leafworks" ? "LeafWorks" : app;
    toolsFile = Path.Combine(Path.GetDirectoryName(agentFile), "agent-tools.json");
    return null;
  }

  // A JSON file the app may be rewriting right now: read with its writes allowed, and tried again if it's half written.
  static Dictionary<string, object> ReadFile(string path) {
    for (int i = 0; i < 3; i++) {
      try {
        if (!File.Exists(path)) return null;
        string text;
        using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var r = new StreamReader(s, Utf8)) text = r.ReadToEnd();
        var d = Json.Read(text) as Dictionary<string, object>;
        if (d != null) return d;
      } catch (Exception) { }
      Thread.Sleep(60);
    }
    return null;
  }

  static Dictionary<string, object> Get(Dictionary<string, object> d, string key) {
    object v;
    return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
  }

  static object[] List(Dictionary<string, object> d, string key) {
    object v;
    var list = d != null && d.TryGetValue(key, out v) ? v as IList : null;
    if (list == null) return new object[0];
    var a = new object[list.Count];
    list.CopyTo(a, 0);
    return a;
  }

  static Dictionary<string, object> Obj(string key, object value) { return new Dictionary<string, object> { { key, value } }; }

  static Dictionary<string, object> Result(object id, object result) {
    return new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id }, { "result", result } };
  }

  static Dictionary<string, object> Error(object id, int code, string message) {
    return new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id }, { "error", new Dictionary<string, object> { { "code", code }, { "message", message } } } };
  }

  static void Send(object message) { SendRaw(Json.Write(message)); }

  // One message per line: line breaks inside JSON can only sit between tokens, so they become spaces.
  static void SendRaw(string json) {
    json = json.Replace('\r', ' ').Replace('\n', ' ').Trim();
    if (json.Length == 0) return;
    lock (outLock) {
      try { output.Write(json + "\n"); } catch (IOException) { }
    }
  }

  static void Log(string text) {
    lock (logLock) {
      try { log.WriteLine("works-connector " + (app ?? "") + ": " + text); } catch (IOException) { }
    }
  }

  // ---------------------------------------------------------------------------------------------- Windows
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  struct StartupInfo {
    public int cb;
    public string lpReserved, lpDesktop, lpTitle;
    public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
    public short wShowWindow, cbReserved2;
    public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
  }

  [StructLayout(LayoutKind.Sequential)]
  struct StartupInfoEx { public StartupInfo StartupInfo; public IntPtr lpAttributeList; }

  [StructLayout(LayoutKind.Sequential)]
  struct ProcessInformation { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

  [StructLayout(LayoutKind.Sequential)]
  struct Msg { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

  [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, CharSet = CharSet.Unicode)]
  static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
    bool inheritHandles, uint flags, IntPtr environment, string directory, ref StartupInfoEx startup, out ProcessInformation info);
  [DllImport("kernel32.dll", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
  [DllImport("kernel32.dll", SetLastError = true)]
  static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previousValue, IntPtr returnSize);
  [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr list);
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetCurrentPackageFullName(ref int length, StringBuilder name);
  [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr process, out uint code);
  [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
  [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
  [DllImport("user32.dll")] static extern bool PeekMessage(out Msg msg, IntPtr hwnd, uint min, uint max, uint remove);
}
