// AI apps: BaseWorks connects them to the Works apps. For each installed app that AI apps reach through Works Connector
// (Catalog.cs: McpName and the fields after it), it puts an entry in each AI app's MCP settings, and takes it out:
//   Claude Code     ~/.claude.json: mcpServers (every session) and projects.<folder>.mcpServers (that folder only)
//   Codex           ~/.codex/config.toml (or CODEX_HOME): [mcp_servers.<name>]
//   Claude Desktop  %APPDATA%\Claude\claude_desktop_config.json: mcpServers
//   Cursor          ~/.cursor/mcp.json: mcpServers
//   Hermes          %LOCALAPPDATA%\hermes\config.yaml (or HERMES_HOME): mcp_servers.<name>
// Only the text of entries under the Works names (roadworks, voxworks, clipworks, leafworks) changes, and only when the
// user presses CONNECT or REMOVE: every other entry and every other byte of a file stays as it was, line endings and a
// BOM included, so the entries an installed Bifrost Suite keeps (planboard, bifrost-scribe, bifrost-studio) are never
// touched. The file as it was is kept beside it as <name>.works.bak, and a file that can't be read as its format is left
// alone.
// Claude Code owns ~/.claude.json, so an every-session entry goes through its own command (claude mcp) when that is a real
// program; entries the user limited to project folders are changed where they are, and no every-session entry is added
// beside them. An entry is found by its table or key, never by a comment, since Codex and Hermes write their files too.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

enum AiState { NotConnected, Outdated, Connected }

class AiClient {
  public string Id, Name, After;   // After: what the user does once its settings changed
  public char Format;              // 'j' JSON, 't' TOML (Codex), 'y' YAML (Hermes)
}

// What an AI app runs to reach one Works app: Works Connector, told where that app's files are.
class AiEntry {
  public AppInfo App;
  public string Command;
  public List<string> Args;
}

// An entry as an AI app's settings hold it, read back to compare.
class AiFound {
  public string Type, Command;
  public List<string> Args = new List<string>();
  public bool Env, Off;   // Env: it sets environment variables; Off: it's switched off (enabled: false)
}

// One AI app on this PC.
class AiRow {
  public AiClient Client;
  public string Path, Problem;
  public bool Found, Any;   // Found: the AI app seems to be on this PC; Any: its settings hold a Works entry
  public readonly Dictionary<string, AiState> Apps = new Dictionary<string, AiState>();   // each installed app's, by id
  public AiState State {
    get {
      bool all = Apps.Count > 0, none = true;
      foreach (var s in Apps.Values) { if (s != AiState.Connected) all = false; if (s != AiState.NotConnected) none = false; }
      return all ? AiState.Connected : none ? AiState.NotConnected : AiState.Outdated;
    }
  }
}

// Where the AI apps keep their settings. A test copy of BaseWorks (DataRoot) keeps them all in its own folder, never reads
// CODEX_HOME or HERMES_HOME and never runs the claude command.
class AiHomes {
  public string Home, AppData, LocalAppData, CodexHome, HermesHome;
  public bool Cli;
}

static class AiApps {
  public static readonly AiClient[] Clients = {
    new AiClient { Id = "claude-code", Name = "Claude Code", Format = 'j', After = "Start a new Claude Code session" },
    new AiClient { Id = "codex", Name = "Codex", Format = 't', After = "Restart Codex" },
    new AiClient { Id = "claude-desktop", Name = "Claude Desktop", Format = 'j', After = "Restart Claude Desktop" },
    new AiClient { Id = "cursor", Name = "Cursor", Format = 'j', After = "Restart Cursor" },
    new AiClient { Id = "hermes", Name = "Hermes", Format = 'y', After = "Start a new Hermes session (or run /reload-mcp in one)" },
  };
  // Seconds Codex and Hermes wait for the connector's first answer. It answers in moments, from the app's tool list.
  public const int StartTimeout = 30;

  public static AiClient Find(string id) { foreach (var c in Clients) if (c.Id == id) return c; return null; }

  public static AiHomes Homes(HubCore core) {
    string root = core.Settings.DataRoot;
    if (!string.IsNullOrEmpty(root)) return new AiHomes { Home = root, AppData = Path.Combine(root, "AppData"), LocalAppData = Path.Combine(root, "LocalAppData") };
    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    return new AiHomes { Home = home, AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
      LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
      CodexHome = EnvFolder("CODEX_HOME", home), HermesHome = EnvFolder("HERMES_HOME", home), Cli = true };
  }

  static string EnvFolder(string name, string home) {
    string v = Environment.ExpandEnvironmentVariables((Environment.GetEnvironmentVariable(name) ?? "").Trim());
    if (v == "") return null;
    return v == "~" || v.StartsWith("~/") || v.StartsWith("~\\") ? home + v.Substring(1) : v;
  }

  public static string ConfigPath(AiClient c, AiHomes h) {
    switch (c.Id) {
      case "claude-code": return Path.Combine(h.Home, ".claude.json");
      case "codex": return Path.Combine(h.CodexHome ?? Path.Combine(h.Home, ".codex"), "config.toml");
      case "claude-desktop": return Path.Combine(h.AppData, "Claude", "claude_desktop_config.json");
      case "cursor": return Path.Combine(h.Home, ".cursor", "mcp.json");
      default: return Path.Combine(h.HermesHome ?? Path.Combine(h.LocalAppData, "hermes"), "config.yaml");
    }
  }

  static bool Found(AiClient c, string path, AiHomes h) {
    if (File.Exists(path)) return true;
    if (c.Id == "claude-code") return ClaudeExe(h) != null;
    return Directory.Exists(Path.GetDirectoryName(path));
  }

  // ---------------------------------------------------------------------------------------------- entries
  // Each installed app's entry, the same one the app's own copy-paste setup shows when BaseWorks installed it: its
  // agent.json in its profile, the tool list it ships, then the program to start (and how).
  public static List<AiEntry> Entries(HubCore core, AiHomes h) {
    var list = new List<AiEntry>();
    foreach (var a in Catalog.Apps) {
      if (a.McpName == null || !core.IsInstalled(a)) continue;
      var args = new List<string> { "--app", a.Id, "--agent-file", Path.Combine(h.AppData, a.AgentFolder, "agent.json"), "--default-tools", Path.Combine(core.AppDir(a), a.ToolList) };
      if (a.AiSwitch) args.Add("--needs-ai-switch");
      args.Add("--launch");
      args.Add(core.ExePath(a));
      if (a.LaunchArg != null) args.Add(a.LaunchArg);
      list.Add(new AiEntry { App = a, Command = core.ConnectorPath, Args = args });
    }
    return list;
  }

  // How a JSON config holds an entry. Claude Code's name their transport.
  public static Dictionary<string, object> Value(AiEntry e, bool typed) {
    var d = new Dictionary<string, object>();
    if (typed) d["type"] = "stdio";
    d["command"] = e.Command;
    d["args"] = new List<string>(e.Args);
    return d;
  }

  public static bool Same(AiFound f, AiEntry e) {
    if (f == null || f.Env || f.Off || (f.Type != null && f.Type != "stdio") || f.Command != e.Command || f.Args.Count != e.Args.Count) return false;
    for (int i = 0; i < f.Args.Count; i++) if (f.Args[i] != e.Args[i]) return false;
    return true;
  }

  // The entries named name in an AI app's settings (Claude Code can have several: every session and project folders).
  // Throws FormatException when the text can't be read as the AI app's format.
  public static List<AiFound> Read(AiClient c, string text, string name) {
    var list = new List<AiFound>();
    if (string.IsNullOrWhiteSpace(text)) return list;
    if (c.Format == 'j') return JsonEdit.Read(text, name);
    var f = c.Format == 't' ? TomlEdit.Read(text, name) : YamlEdit.Read(text, name);
    if (f != null) list.Add(f);
    return list;
  }

  static string Set(AiClient c, string text, AiEntry e) {
    if (c.Format == 'j') return JsonEdit.Set(text, e.App.McpName, Value(e, c.Id == "claude-code"));
    if (c.Format == 't') return TomlEdit.Set(text, e.App.McpName, TomlEdit.Block(e.App.McpName, e, StartTimeout, e.App.ToolTimeout));
    return YamlEdit.Set(text, e.App.McpName, e, StartTimeout, e.App.ToolTimeout);
  }

  static string Remove(AiClient c, string text, string name) {
    if (c.Format == 'j') return JsonEdit.Remove(text, name);
    return c.Format == 't' ? TomlEdit.Remove(text, name) : YamlEdit.Remove(text, name);
  }

  // ---------------------------------------------------------------------------------------------- status
  // Every AI app: where its settings are and each installed app's state there.
  public static List<AiRow> Status(HubCore core) {
    var h = Homes(core);
    var entries = Entries(core, h);
    var rows = new List<AiRow>();
    foreach (var c in Clients) {
      var row = new AiRow { Client = c, Path = ConfigPath(c, h) };
      row.Found = Found(c, row.Path, h);
      try {
        string text = Load(row.Path).Text;
        if (c.Format == 'j') JsonEdit.Check(text);
        foreach (var a in Catalog.Apps) {
          if (a.McpName == null) continue;
          var have = Read(c, text, a.McpName);
          if (have.Count > 0) row.Any = true;
          var e = entries.Find(delegate(AiEntry x) { return x.App == a; });
          if (e != null) row.Apps[a.Id] = have.Count == 0 ? AiState.NotConnected : have.TrueForAll(delegate(AiFound f) { return Same(f, e); }) ? AiState.Connected : AiState.Outdated;
        }
      } catch (Exception ex) {
        row.Problem = ex is FormatException ? "Its settings can't be read (" + ex.Message + "), so BaseWorks leaves them alone." : "Its settings can't be opened (" + ex.Message + ").";
        row.Apps.Clear();
      }
      rows.Add(row);
    }
    return rows;
  }

  // ---------------------------------------------------------------------------------------------- connect and remove
  // Puts every installed app's entry in the AI app's settings, or brings the ones there up to date. Returns what to tell
  // the user; throws HubException when it can't.
  public static string Connect(HubCore core, AiClient c) {
    var h = Homes(core);
    var entries = Entries(core, h);
    if (entries.Count == 0) throw new HubException("Install ClipWorks, RoadWorks, VoxWorks or LeafWorks first: AI apps reach them through Works Connector.");
    if (!File.Exists(core.ConnectorPath)) throw new HubException("Works Connector isn't in place yet. Close BaseWorks, open it again, then connect.");
    string path = ConfigPath(c, h);
    bool kept = false;
    Change(c, path, delegate {
      if (c.Id == "claude-code") {
        foreach (var e in entries) {
          string name = e.App.McpName;
          var cfg = Load(path);
          JsonEdit.Check(cfg.Text);
          if (Current(c, cfg.Text, e)) continue;
          // Only an every-session entry goes through the claude command: it would add one beside project-folder entries.
          if (h.Cli && JsonEdit.ProjectCount(cfg.Text, name) == 0 && ClaudeExe(h) != null) {
            Keep(cfg, ref kept);
            Claude(h, "mcp", "remove", "--scope", "user", name);   // fails harmlessly when there's none
            if (Claude(h, "mcp", "add-json", "--scope", "user", name, JsonEdit.Compact(Value(e, true)))) continue;
            cfg = Load(path);
            JsonEdit.Check(cfg.Text);
          }
          string after = JsonEdit.Set(cfg.Text, name, Value(e, true));
          if (after != cfg.Text) Save(cfg, after, ref kept);
        }
        return;
      }
      var file = Load(path);
      if (c.Format == 'j') JsonEdit.Check(file.Text);
      string text = file.Text ?? "";
      foreach (var e in entries) if (!Current(c, text, e)) text = Set(c, text, e);
      if (text != (file.Text ?? "")) Save(file, text, ref kept);
    });
    return "Connected " + Titles(entries) + " to " + c.Name + ". " + c.After + " to use them.";
  }

  // The AI app already runs this entry wherever it has one, so it stays as written (Hermes' or Codex's own layout too).
  static bool Current(AiClient c, string text, AiEntry e) {
    var have = Read(c, text, e.App.McpName);
    return have.Count > 0 && have.TrueForAll(delegate(AiFound f) { return Same(f, e); });
  }

  // Takes every Works app's entry out of the AI app's settings, installed or not. Entries under other names stay.
  public static string Remove(HubCore core, AiClient c) {
    var h = Homes(core);
    string path = ConfigPath(c, h);
    bool kept = false;
    int removed = 0;
    Change(c, path, delegate {
      if (c.Id == "claude-code") {
        foreach (var a in Catalog.Apps) {
          if (a.McpName == null) continue;
          var cfg = Load(path);
          JsonEdit.Check(cfg.Text);
          if (JsonEdit.Read(cfg.Text, a.McpName).Count == 0) continue;
          removed++;
          if (h.Cli && JsonEdit.ProjectCount(cfg.Text, a.McpName) == 0 && ClaudeExe(h) != null) {
            Keep(cfg, ref kept);
            if (Claude(h, "mcp", "remove", "--scope", "user", a.McpName)) continue;
            cfg = Load(path);
            JsonEdit.Check(cfg.Text);
          }
          string after = JsonEdit.Remove(cfg.Text, a.McpName);
          if (after != null) Save(cfg, after, ref kept);
        }
        return;
      }
      var file = Load(path);
      if (file.Text == null) return;
      if (c.Format == 'j') JsonEdit.Check(file.Text);
      string text = file.Text;
      foreach (var a in Catalog.Apps) {
        if (a.McpName == null) continue;
        string next = Remove(c, text, a.McpName);
        if (next != null) { text = next; removed++; }
      }
      if (removed > 0) Save(file, text, ref kept);
    });
    return removed == 0 ? c.Name + " didn't have the Works apps." : "Removed the Works apps from " + c.Name + ". " + c.After + " to finish.";
  }

  // A change to one AI app's settings, with what goes wrong said in plain words.
  static void Change(AiClient c, string path, Action change) {
    try { change(); }
    catch (FormatException ex) { throw new HubException(c.Name + "'s settings (" + path + ") can't be read (" + ex.Message + "), so BaseWorks left them alone."); }
    catch (IOException ex) { throw new HubException("BaseWorks couldn't change " + path + " (" + ex.Message + ")."); }
    catch (UnauthorizedAccessException ex) { throw new HubException("Windows wouldn't let BaseWorks change " + path + " (" + ex.Message + ")."); }
  }

  static string Titles(List<AiEntry> entries) {
    var names = entries.ConvertAll(delegate(AiEntry e) { return e.App.Title; });
    return names.Count == 1 ? names[0] : string.Join(", ", names.GetRange(0, names.Count - 1).ToArray()) + " and " + names[names.Count - 1];
  }

  // ---------------------------------------------------------------------------------------------- files
  // A settings file as it is on disk: its text (null when there's no file) and whether it starts with a BOM.
  class Config { public string Where, Text; public byte[] Bytes; public bool Bom; }

  static readonly UTF8Encoding Strict = new UTF8Encoding(false, true);

  // Throws FormatException unless the file is UTF-8 text: any other bytes (UTF-16 from a Windows PowerShell redirect, a
  // legacy code page) would come back changed from a rewrite, so such a file stays as it is.
  static Config Load(string path) {
    var c = new Config { Where = path };
    if (!File.Exists(path)) return c;
    c.Bytes = File.ReadAllBytes(path);
    c.Bom = c.Bytes.Length >= 3 && c.Bytes[0] == 0xEF && c.Bytes[1] == 0xBB && c.Bytes[2] == 0xBF;
    int skip = c.Bom ? 3 : 0;
    try { c.Text = Strict.GetString(c.Bytes, skip, c.Bytes.Length - skip); }
    catch (ArgumentException) { throw new FormatException("it isn't UTF-8 text"); }
    return c;
  }

  // The file as it was, beside it as <name>.works.bak: once per change, before the first write (or claude command).
  static void Keep(Config c, ref bool kept) {
    if (kept || c.Bytes == null) return;
    File.WriteAllBytes(c.Where + ".works.bak", c.Bytes);
    kept = true;
  }

  // Writes beside the file, then swaps it in, so a reader never sees half of it.
  static void Save(Config c, string text, ref bool kept) {
    Directory.CreateDirectory(Path.GetDirectoryName(c.Where));
    Keep(c, ref kept);
    string tmp = c.Where + "." + Guid.NewGuid().ToString("N") + ".tmp";
    try {
      using (var fs = File.Create(tmp)) {
        if (c.Bom) fs.Write(new byte[] { 0xEF, 0xBB, 0xBF }, 0, 3);
        byte[] b = new UTF8Encoding(false).GetBytes(text);
        fs.Write(b, 0, b.Length);
      }
      if (File.Exists(c.Where)) File.Replace(tmp, c.Where, null); else File.Move(tmp, c.Where);
    } finally {
      try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
    }
  }

  // ---------------------------------------------------------------------------------------------- the claude command
  // Claude Code's own program, when it's a real .exe on PATH (a .cmd would need a shell, which BaseWorks never starts).
  static string ClaudeExe(AiHomes h) {
    if (!h.Cli) return null;
    foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')) {
      string d = dir.Trim().Trim('"');
      if (d.Length == 0) continue;
      try { string f = Path.Combine(d, "claude.exe"); if (File.Exists(f)) return f; } catch (Exception) { }
    }
    return null;
  }

  // Runs it with no window and waits up to 20 s; false when it can't be used or doesn't succeed.
  static bool Claude(AiHomes h, params string[] args) {
    string exe = ClaudeExe(h);
    if (exe == null) return false;
    var psi = new ProcessStartInfo(exe, string.Join(" ", Array.ConvertAll(args, Arg))) {
      UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
    try {
      using (var p = Process.Start(psi)) {
        p.OutputDataReceived += delegate { };
        p.ErrorDataReceived += delegate { };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.StandardInput.Close();
        if (!p.WaitForExit(20000)) { try { p.Kill(); } catch (Exception) { } return false; }
        return p.ExitCode == 0;
      }
    } catch (Exception) {
      return false;
    }
  }

  // One argument on a Windows command line, quoted the way programs read it back (backslashes before a quote doubled).
  public static string Arg(string a) {
    if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
    var b = new StringBuilder("\"");
    for (int i = 0; i < a.Length; i++) {
      int n = 0;
      while (i < a.Length && a[i] == '\\') { n++; i++; }
      if (i == a.Length) { b.Append('\\', n * 2); break; }
      if (a[i] == '"') b.Append('\\', n * 2 + 1).Append('"');
      else b.Append('\\', n).Append(a[i]);
    }
    return b.Append('"').ToString();
  }
}

// ------------------------------------------------------------------------------------------------ JSON
// Works entries in a JSON settings file, changed in its text. A value that changes keeps the old one's layout (one line,
// or its indentation); a new one follows the object it goes in.
static class JsonEdit {
  class Member { public string Key; public int K0, V0, V1; }
  class Obj { public int Open, Close; public List<Member> Members = new List<Member>(); }
  class Place { public Obj Servers; public int Index; public bool Top; public Member M { get { return Servers.Members[Index]; } } }

  // Throws FormatException unless the text is one JSON object, for both BaseWorks' JSON reader and this scanner.
  public static void Check(string text) {
    if (string.IsNullOrWhiteSpace(text)) return;
    object o;
    try { o = Json.Read(text); } catch (Exception) { throw new FormatException("it isn't plain JSON"); }
    if (!(o is Dictionary<string, object>)) throw new FormatException("it isn't a JSON object");
    Scan(() => { Root(text); return 0; });
  }

  public static List<AiFound> Read(string text, string name) {
    var list = new List<AiFound>();
    if (string.IsNullOrWhiteSpace(text)) return list;
    foreach (var p in Scan(() => Places(text, name))) list.Add(Found(ValueAt(text, p.M)));
    return list;
  }

  // Entries limited to Claude Code project folders.
  public static int ProjectCount(string text, string name) {
    if (string.IsNullOrWhiteSpace(text)) return 0;
    return Scan(() => Places(text, name)).FindAll(delegate(Place p) { return !p.Top; }).Count;
  }

  // The text with the entry set: the ones there (every session and project folders) rewritten where they are, keeping their
  // other fields, or else a new every-session one.
  public static string Set(string text, string name, Dictionary<string, object> value) {
    if (string.IsNullOrWhiteSpace(text))
      return Write(new Dictionary<string, object> { { "mcpServers", new Dictionary<string, object> { { name, value } } } }, "", "  ", "\n") + "\n";
    return Scan(() => {
      var places = Places(text, name);
      if (places.Count > 0) {
        string output = text;
        foreach (var p in places) output = output.Substring(0, p.M.V0) + Like(text, p.M, Next(ValueAt(text, p.M), value)) + output.Substring(p.M.V1);
        return output;
      }
      var root = Root(text);
      Member servers = null;
      foreach (var m in root.Members) if (m.Key == "mcpServers") servers = m;   // the last, as JSON readers take it
      var add = new Dictionary<string, object> { { name, value } };
      if (servers == null) return Insert(text, root, "mcpServers", add);
      if (text[servers.V0] == '{') return Insert(text, Object(text, servers.V0), name, value);
      return text.Substring(0, servers.V0) + Like(text, servers, add) + text.Substring(servers.V1);   // mcpServers: null
    });
  }

  // The text without any entry of that name, or null when there's none.
  public static string Remove(string text, string name) {
    if (string.IsNullOrWhiteSpace(text)) return null;
    return Scan(() => {
      bool any = false;
      while (true) {
        var places = Places(text, name);
        if (places.Count == 0) return any ? text : null;
        var o = places[0].Servers;
        int i = places[0].Index;
        var m = o.Members[i];
        if (o.Members.Count == 1) text = text.Substring(0, o.Open + 1) + text.Substring(o.Close);
        else if (i < o.Members.Count - 1) text = text.Substring(0, m.K0) + text.Substring(o.Members[i + 1].K0);
        else text = text.Substring(0, o.Members[i - 1].V1) + text.Substring(m.V1);
        any = true;
      }
    });
  }

  public static string Compact(object value) { return Write(value, "", null, ""); }

  // A JSON string, escaped as JSON.stringify does it (also a TOML basic string and a YAML double-quoted one).
  public static string Quote(string s) {
    var b = new StringBuilder("\"");
    foreach (char c in s) {
      switch (c) {
        case '"': b.Append("\\\""); break;
        case '\\': b.Append("\\\\"); break;
        case '\n': b.Append("\\n"); break;
        case '\r': b.Append("\\r"); break;
        case '\t': b.Append("\\t"); break;
        default: if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4")); else b.Append(c); break;
      }
    }
    return b.Append('"').ToString();
  }

  // ---------- reading the text
  static T Scan<T>(Func<T> read) { return Lines.Safe(read); }

  static int Ws(string s, int i) { while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++; return i; }

  static int StringEnd(string s, int i) {
    for (i++; i < s.Length; i++) { if (s[i] == '\\') i++; else if (s[i] == '"') return i + 1; }
    throw new FormatException("an unfinished string");
  }

  static int ValueEnd(string s, int i) {
    if (i >= s.Length) throw new FormatException("a missing value");
    char c = s[i];
    if (c == '"') return StringEnd(s, i);
    if (c == '{' || c == '[') {
      for (int depth = 0; i < s.Length; i++) {
        c = s[i];
        if (c == '"') i = StringEnd(s, i) - 1;
        else if (c == '{' || c == '[') depth++;
        else if ((c == '}' || c == ']') && --depth == 0) return i + 1;
      }
      throw new FormatException("an unfinished value");
    }
    int start = i;
    while (i < s.Length && ",}] \t\r\n".IndexOf(s[i]) < 0) i++;
    if (i == start) throw new FormatException("a missing value");
    return i;
  }

  // The object whose { is at open: its users and where its } is. Null when there's no object there.
  static Obj Object(string s, int open) {
    if (open >= s.Length || s[open] != '{') return null;
    var o = new Obj { Open = open };
    int i = Ws(s, open + 1);
    while (i < s.Length && s[i] == '"') {
      int k0 = i;
      i = StringEnd(s, i);
      string key = Unquote(s.Substring(k0, i - k0));
      i = Ws(s, i);
      if (i >= s.Length || s[i] != ':') throw new FormatException("a key without a value");
      i = Ws(s, i + 1);
      int v0 = i;
      i = ValueEnd(s, i);
      o.Members.Add(new Member { Key = key, K0 = k0, V0 = v0, V1 = i });
      i = Ws(s, i);
      if (i < s.Length && s[i] == ',') i = Ws(s, i + 1);
    }
    if (i >= s.Length || s[i] != '}') throw new FormatException("it isn't a JSON object");
    o.Close = i;
    return o;
  }

  static Obj Root(string s) {
    var o = Object(s, Ws(s, 0));
    if (o == null || Ws(s, o.Close + 1) != s.Length) throw new FormatException("it isn't one JSON object");
    return o;
  }

  // Every entry of that name: in mcpServers, and in each Claude Code project folder's. Last first, so changing one leaves
  // the places of the ones before it as they were.
  static List<Place> Places(string s, string name) {
    var list = new List<Place>();
    foreach (var m in Root(s).Members) {
      if (m.Key == "mcpServers") AddPlaces(list, s, m.V0, name, true);
      else if (m.Key == "projects" && s[m.V0] == '{') {
        foreach (var p in Object(s, m.V0).Members) {
          var folder = Object(s, p.V0);
          if (folder != null) foreach (var x in folder.Members) if (x.Key == "mcpServers") AddPlaces(list, s, x.V0, name, false);
        }
      }
    }
    list.Sort(delegate(Place a, Place b) { return b.M.K0.CompareTo(a.M.K0); });
    return list;
  }

  static void AddPlaces(List<Place> list, string s, int at, string name, bool top) {
    var o = Object(s, at);
    if (o != null) for (int i = 0; i < o.Members.Count; i++) if (o.Members[i].Key == name) list.Add(new Place { Servers = o, Index = i, Top = top });
  }

  static object ValueAt(string s, Member m) {
    try { return Json.Read(s.Substring(m.V0, m.V1 - m.V0)); } catch (Exception ex) { throw new FormatException(ex.Message); }
  }

  static AiFound Found(object v) {
    var f = new AiFound();
    var d = v as Dictionary<string, object>;
    if (d == null) return f;   // not an object: an entry that needs updating
    object x;
    if (d.TryGetValue("type", out x)) f.Type = x as string ?? "";
    if (d.TryGetValue("command", out x)) f.Command = x as string;
    if (d.TryGetValue("args", out x) && x is IList) foreach (var a in (IList)x) f.Args.Add(a as string ?? Convert.ToString(a, CultureInfo.InvariantCulture));
    if (d.TryGetValue("env", out x)) { var env = x as Dictionary<string, object>; f.Env = env == null ? x != null : env.Count > 0; }
    return f;
  }

  static string Unquote(string q) {
    var b = new StringBuilder();
    for (int i = 1; i < q.Length - 1; i++) {
      char c = q[i];
      if (c != '\\') { b.Append(c); continue; }
      char n = q[++i];
      switch (n) {
        case 'n': b.Append('\n'); break;
        case 't': b.Append('\t'); break;
        case 'r': b.Append('\r'); break;
        case 'b': b.Append('\b'); break;
        case 'f': b.Append('\f'); break;
        case 'u': b.Append((char)Convert.ToInt32(q.Substring(i + 1, 4), 16)); i += 4; break;
        default: b.Append(n); break;
      }
    }
    return b.ToString();
  }

  // ---------- writing
  // value in place of the entry old: old's other fields (timeouts, a description) stay, in front, as they were.
  static Dictionary<string, object> Next(object old, Dictionary<string, object> value) {
    var next = new Dictionary<string, object>();
    var d = old as Dictionary<string, object>;
    if (d != null) foreach (var kv in d) if (kv.Key != "command" && kv.Key != "args" && kv.Key != "env" && kv.Key != "url" && kv.Key != "type") next[kv.Key] = kv.Value;
    foreach (var kv in value) next[kv.Key] = kv.Value;
    return next;
  }

  // next laid out as the value it replaces was: on one line, or indented the same way.
  static string Like(string s, Member m, object next) {
    string was = s.Substring(m.V0, m.V1 - m.V0);
    if (was.IndexOf('\n') < 0) return Compact(next);
    string indent = LineIndent(s, m.K0);
    var inner = Regex.Match(was, @"\n([ \t]*)\S");
    string inside = inner.Success ? inner.Groups[1].Value : "";
    string step = inside.Length > indent.Length && inside.StartsWith(indent) ? inside.Substring(indent.Length) : Step(s);
    return Write(next, indent, step, Eol(s));
  }

  // A new member at the end of the object, laid out like the members already there (or, in an empty object, like the file).
  static string Insert(string s, Obj o, string key, object value) {
    string eol = Eol(s);
    if (o.Members.Count > 0) {
      var first = o.Members[0];
      var last = o.Members[o.Members.Count - 1];
      if (s.IndexOf('\n', o.Open, first.K0 - o.Open) < 0) return s.Substring(0, last.V1) + "," + Quote(key) + ":" + Compact(value) + s.Substring(last.V1);
      string indent = LineIndent(s, first.K0), outer = LineIndent(s, o.Open);
      string step = indent.Length > outer.Length && indent.StartsWith(outer) ? indent.Substring(outer.Length) : Step(s);
      return s.Substring(0, last.V1) + "," + eol + indent + Quote(key) + ": " + Write(value, indent, step, eol) + s.Substring(last.V1);
    }
    if (s.IndexOf('\n') < 0) return s.Substring(0, o.Open + 1) + Quote(key) + ":" + Compact(value) + s.Substring(o.Close);
    string around = LineIndent(s, o.Open), inner = around + Step(s);
    return s.Substring(0, o.Open + 1) + eol + inner + Quote(key) + ": " + Write(value, inner, Step(s), eol) + eol + around + s.Substring(o.Close);
  }

  static string Eol(string s) { return s.Contains("\r\n") ? "\r\n" : "\n"; }

  // The leading spaces of the line pos is on.
  static string LineIndent(string s, int pos) {
    int start = pos > 0 ? s.LastIndexOf('\n', pos - 1) + 1 : 0, i = start;
    while (i < s.Length && (s[i] == ' ' || s[i] == '\t')) i++;
    return s.Substring(start, i - start);
  }

  // The file's indent step: its first indented line's indent, else two spaces.
  static string Step(string s) {
    var m = Regex.Match(s, @"\n([ \t]+)\S");
    return m.Success ? m.Groups[1].Value : "  ";
  }

  // JSON for a value; step null writes it on one line, else one member or item per line as JSON.stringify does.
  static string Write(object v, string indent, string step, string eol) {
    var b = new StringBuilder();
    WriteTo(b, v, indent, step, eol);
    return b.ToString();
  }

  static void WriteTo(StringBuilder b, object v, string indent, string step, string eol) {
    var s = v as string;
    if (s != null) { b.Append(Quote(s)); return; }
    if (v == null) { b.Append("null"); return; }
    if (v is bool) { b.Append((bool)v ? "true" : "false"); return; }
    var d = v as IDictionary<string, object>;
    if (d != null || v is IList) {
      bool obj = d != null;
      int count = obj ? d.Count : ((IList)v).Count;
      if (count == 0) { b.Append(obj ? "{}" : "[]"); return; }
      b.Append(obj ? '{' : '[');
      bool first = true;
      IEnumerable items = obj ? (IEnumerable)d : (IList)v;
      foreach (var item in items) {
        if (!first) b.Append(',');
        first = false;
        if (step != null) b.Append(eol).Append(indent).Append(step);
        if (obj) { var kv = (KeyValuePair<string, object>)item; b.Append(Quote(kv.Key)).Append(step != null ? ": " : ":"); WriteTo(b, kv.Value, indent + step, step, eol); }
        else WriteTo(b, item, indent + step, step, eol);
      }
      if (step != null) b.Append(eol).Append(indent);
      b.Append(obj ? '}' : ']');
      return;
    }
    b.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
  }
}

// ------------------------------------------------------------------------------------------------ TOML (Codex)
// Works tables in Codex's config.toml, changed line by line; every other line stays as it was, its line ending included.
// A table is found by its header ([mcp_servers.<name>] and its sub-tables).
static class TomlEdit {
  public static string[] Block(string name, AiEntry e, int start, int tool) {
    return new[] {
      "[mcp_servers." + name + "]",
      "command = " + JsonEdit.Quote(e.Command),
      "args = [" + string.Join(", ", e.Args.ConvertAll(JsonEdit.Quote).ToArray()) + "]",
      "startup_timeout_sec = " + start,
      "tool_timeout_sec = " + tool };
  }

  public static AiFound Read(string text, string name) { return Lines.Safe(() => ReadText(text, name)); }
  public static string Set(string text, string name, string[] block) { return Lines.Safe(() => SetText(text, name, block)); }
  public static string Remove(string text, string name) { return Lines.Safe(() => RemoveText(text, name)); }

  static AiFound ReadText(string text, string name) {
    if (string.IsNullOrEmpty(text)) return null;
    var lines = Lines.Bare(Lines.Parts(text));
    var span = Span(lines, name);
    if (span == null) return null;
    var f = new AiFound();
    string table = "";
    for (int i = span[0]; i < span[1]; i++) {
      string l = lines[i].Trim();
      if (l == "" || l.StartsWith("#")) continue;
      var t = Table(l, name);
      if (t.Success) { table = t.Groups[3].Value; continue; }
      var kv = Regex.Match(l, @"^(""[^""]*""|'[^']*'|[A-Za-z0-9_-]+)\s*=\s*(.*)$");
      if (!kv.Success) continue;
      string key = kv.Groups[1].Value.Trim('"', '\''), val = kv.Groups[2].Value;
      if (table == "env") { f.Env = true; continue; }
      if (table != "") continue;
      if (key == "command") { int at = 0; f.Command = val.Trim() == "" ? "" : Scalar(val.Trim(), ref at); }
      else if (key == "args") {
        // A list can go on over the next lines.
        string all = val;
        bool closed;
        int j = i;
        var got = List(all, out closed);
        while (!closed && j + 1 < span[1]) { all += "\n" + lines[++j]; got = List(all, out closed); }
        f.Args = got;
        i = j;
      }
      else if (key == "env") f.Env = !Regex.IsMatch(val, @"^\{\s*\}");
      else if (key == "enabled") f.Off = val.Trim().StartsWith("false");
    }
    return f;
  }

  static string SetText(string text, string name, string[] block) {
    text = text ?? "";
    var parts = Lines.Parts(text);
    var lines = Lines.Bare(parts);
    var span = Span(lines, name);
    string eol = text.Contains("\r\n") ? "\r\n" : "\n";
    if (span != null) return Lines.Splice(parts, span[0], span[1], new List<string>(block), eol);
    Editable(lines, name);
    // A new table goes at the end, after one blank line.
    string t = text;
    if (t.Length > 0 && !t.EndsWith("\n")) t += eol;
    if (t.Trim().Length > 0 && !t.EndsWith("\n\n") && !t.EndsWith("\r\n\r\n")) t += eol;
    return t + string.Join(eol, block) + eol;
  }

  static string RemoveText(string text, string name) {
    if (string.IsNullOrEmpty(text)) return null;
    var parts = Lines.Parts(text);
    var span = Span(Lines.Bare(parts), name);
    if (span == null) return null;
    parts.RemoveRange(span[0], span[1] - span[0]);
    int at = span[0];
    bool blankBefore = at > 0 && Lines.Bare(parts[at - 1]).Trim() == "";
    if (blankBefore && (at == parts.Count || Lines.Bare(parts[at]).Trim() == "")) parts.RemoveAt(at - 1);   // one blank line, not two
    return string.Concat(parts.ToArray());
  }

  // [start, end) of the lines: the table and its sub-tables without the blank lines and comments that lead into the next
  // table.
  static int[] Span(List<string> lines, string name) {
    int s = lines.FindIndex(delegate(string l) { var m = Table(l, name); return m.Success && m.Groups[3].Value == ""; });
    if (s < 0) return null;
    int end = s + 1;
    while (end < lines.Count && !(Header(lines[end]) && !Table(lines[end], name).Success)) end++;
    while (end > s + 1 && (lines[end - 1].Trim() == "" || lines[end - 1].Trim().StartsWith("#"))) end--;
    return new[] { s, end };
  }

  static readonly Regex HeaderRe = new Regex(@"^\s*\[\[?\s*[^\[\]=]+\]\]?\s*(#.*)?$");
  static bool Header(string line) { return HeaderRe.IsMatch(line); }

  // A new [mcp_servers.<name>] table can't go beside the same name or mcp_servers itself written another way: TOML
  // doesn't let one table be defined twice, so Codex would no longer read its file. Throws FormatException for
  // mcp_servers = { ... } at the top, mcp_servers.<name>... at the top, and <name> = / <name>.x = under [mcp_servers].
  static void Editable(List<string> lines, string name) {
    string n = Regex.Escape(name);
    var top = new Regex(@"^\s*(mcp_servers|""mcp_servers""|'mcp_servers')\s*(=|\.\s*(""?)" + n + @"\3\s*[=.])");
    var member = new Regex(@"^\s*(""?)" + n + @"\1\s*[=.]");
    bool root = true, servers = false;
    foreach (var l in lines) {
      if (Header(l)) { root = false; servers = Regex.IsMatch(l, @"^\s*\[\s*mcp_servers\s*\]"); continue; }
      if (root && top.IsMatch(l)) throw new FormatException("its mcp_servers is written inline");
      if (servers && member.IsMatch(l)) throw new FormatException("its mcp_servers." + name + " is written inline");
    }
  }

  // [mcp_servers.<name>] (group 3 empty) or one of its sub-tables, [mcp_servers.<name>.env] (group 3 "env").
  static Match Table(string line, string name) {
    return Regex.Match(line, @"^\s*\[\s*mcp_servers\s*\.\s*(""?)" + Regex.Escape(name) + @"\1\s*(\.\s*([^\]]+?)\s*)?\]\s*(#.*)?$");
  }

  // A TOML string at s[i] (basic "..." or literal '...'), or a bare value up to a comma, bracket or comment.
  static string Scalar(string s, ref int i) {
    char q = s[i];
    if (q == '\'') {
      int e = s.IndexOf('\'', i + 1);
      if (e < 0) throw new FormatException("an unfinished string");
      string r = s.Substring(i + 1, e - i - 1);
      i = e + 1;
      return r;
    }
    if (q == '"') {
      var b = new StringBuilder();
      for (i++; i < s.Length; i++) {
        char c = s[i];
        if (c == '"') { i++; return b.ToString(); }
        if (c != '\\') { b.Append(c); continue; }
        char n = s[++i];
        switch (n) {
          case 'n': b.Append('\n'); break;
          case 't': b.Append('\t'); break;
          case 'r': b.Append('\r'); break;
          case 'b': b.Append('\b'); break;
          case 'f': b.Append('\f'); break;
          case 'u': b.Append(char.ConvertFromUtf32(Convert.ToInt32(s.Substring(i + 1, 4), 16))); i += 4; break;
          case 'U': b.Append(char.ConvertFromUtf32(Convert.ToInt32(s.Substring(i + 1, 8), 16))); i += 8; break;
          default: b.Append(n); break;
        }
      }
      throw new FormatException("an unfinished string");
    }
    int st = i;
    while (i < s.Length && ",]#".IndexOf(s[i]) < 0 && !char.IsWhiteSpace(s[i])) i++;
    return s.Substring(st, i - st);
  }

  // The strings of a TOML list; closed says whether its ] was there.
  static List<string> List(string v, out bool closed) {
    var list = new List<string>();
    closed = false;
    int i = v.IndexOf('[');
    if (i < 0) return list;
    try {
      for (i++; i < v.Length; ) {
        char c = v[i];
        if (char.IsWhiteSpace(c) || c == ',') { i++; continue; }
        if (c == '#') { while (i < v.Length && v[i] != '\n') i++; continue; }
        if (c == ']') { closed = true; break; }
        list.Add(Scalar(v, ref i));
      }
    } catch (FormatException) {
      // A string that goes on over the next line: not closed yet.
    }
    return list;
  }
}

// ------------------------------------------------------------------------------------------------ YAML (Hermes)
// Works entries in Hermes' config.yaml (mcp_servers.<name>), changed line by line; every other line stays as it was.
// BaseWorks writes an entry in a form every YAML reader takes (double-quoted strings, the args as a flow list) and Hermes
// keeps it as written; one Hermes wrote itself (plain or quoted strings, the args one per line) reads the same.
static class YamlEdit {
  static readonly Regex TopRe = new Regex(@"^(mcp_servers|""mcp_servers""|'mcp_servers')\s*:(.*)$");

  // The mcp_servers key: its line, the end of its block, and what follows its colon.
  class Spot { public int Key = -1, End; public string Rest; public bool List; }

  public static AiFound Read(string text, string name) { return Lines.Safe(() => ReadText(text, name)); }
  public static string Set(string text, string name, AiEntry e, int start, int tool) { return Lines.Safe(() => SetText(text, name, e, start, tool)); }
  public static string Remove(string text, string name) { return Lines.Safe(() => RemoveText(text, name)); }

  static AiFound ReadText(string text, string name) {
    if (string.IsNullOrEmpty(text)) return null;
    var lines = Lines.Bare(Lines.Parts(text));
    var s = Servers(lines);
    if (s.Key < 0) return null;
    Editable(s);
    int child;
    var span = Entry(lines, s, name, out child);
    if (span == null) return null;
    var f = new AiFound();
    int prop = -1;
    for (int i = span[0] + 1; i < span[1]; i++) {
      string l = lines[i];
      if (Empty(l)) continue;
      if (prop < 0) prop = Indent(l);
      if (Indent(l) != prop) continue;
      var kv = Regex.Match(l.Trim(), @"^([A-Za-z0-9_-]+|""[^""]*""|'[^']*')\s*:(.*)$");
      if (!kv.Success) continue;
      string key = kv.Groups[1].Value.Trim('"', '\''), val = kv.Groups[2].Value.Trim();
      if (key == "command") f.Command = Scalar(val);
      else if (key == "args") {
        f.Args = new List<string>();
        if (val.StartsWith("[")) {
          // A flow list, which can go on over the next lines.
          string all = val;
          bool closed;
          int j = i;
          var got = Flow(all, out closed);
          while (!closed && j + 1 < span[1]) { all += " " + lines[++j].Trim(); got = Flow(all, out closed); }
          f.Args = got;
          i = j;
        } else {
          // A block list: "- item" lines at this indent or deeper.
          int j = i + 1;
          for (; j < span[1] && (Empty(lines[j]) || (Indent(lines[j]) >= prop && lines[j].Trim().StartsWith("-"))); j++)
            if (!Empty(lines[j])) f.Args.Add(Scalar(lines[j].Trim().Substring(1).Trim()));
          i = j - 1;
        }
      }
      else if (key == "env") f.Env = val == "" || val.StartsWith("#") ? Deeper(lines, i, span[1], prop) : !Regex.IsMatch(Uncomment(val), @"^(\{\s*\}|null|~)$");
      else if (key == "enabled") f.Off = Regex.IsMatch(Uncomment(val), @"^(false|False|FALSE|no|No|NO|off|Off|OFF|0)$");
    }
    return f;
  }

  static string SetText(string text, string name, AiEntry e, int start, int tool) {
    text = text ?? "";
    var parts = Lines.Parts(text);
    var lines = Lines.Bare(parts);
    string eol = text.Contains("\r\n") ? "\r\n" : "\n";
    int step = Step(lines);
    var s = Servers(lines);
    if (s.Key < 0) {
      // No mcp_servers yet: it goes at the end of the file.
      var add = new List<string> { "mcp_servers:" };
      add.AddRange(EntryLines(name, e, start, tool, step, step));
      return Lines.Splice(parts, parts.Count, parts.Count, add, eol);
    }
    Editable(s);
    int child;
    var span = Entry(lines, s, name, out child);
    if (child <= 0) child = step;
    var entry = EntryLines(name, e, start, tool, child, step);
    if (span != null) return Lines.Splice(parts, span[0], span[1], entry, eol);
    if (s.Rest != "") {
      // mcp_servers: {} (or null): the key gets the entry under it.
      var list = new List<string> { "mcp_servers:" };
      list.AddRange(entry);
      return Lines.Splice(parts, s.Key, s.Key + 1, list, eol);
    }
    return Lines.Splice(parts, s.End, s.End, entry, eol);
  }

  static string RemoveText(string text, string name) {
    if (string.IsNullOrEmpty(text)) return null;
    var parts = Lines.Parts(text);
    var lines = Lines.Bare(parts);
    var s = Servers(lines);
    if (s.Key < 0) return null;
    Editable(s);
    int child;
    var span = Entry(lines, s, name, out child);
    if (span == null) return null;
    bool others = false;
    for (int i = s.Key + 1; i < s.End; i++) if ((i < span[0] || i >= span[1]) && !Empty(lines[i])) others = true;
    // The last entry out takes mcp_servers with it, as Hermes does.
    return others ? Lines.Splice(parts, span[0], span[1], new List<string>(), "\n") : Lines.Splice(parts, s.Key, s.End, new List<string>(), "\n");
  }

  static List<string> EntryLines(string name, AiEntry e, int start, int tool, int indent, int step) {
    string pad = new string(' ', indent), inner = new string(' ', indent + step);
    return new List<string> {
      pad + (Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_-]*$") ? name : JsonEdit.Quote(name)) + ":",
      inner + "command: " + JsonEdit.Quote(e.Command),
      inner + "args: [" + string.Join(", ", e.Args.ConvertAll(JsonEdit.Quote).ToArray()) + "]",
      inner + "connect_timeout: " + start,
      inner + "timeout: " + tool };
  }

  static int Indent(string line) { int i = 0; while (i < line.Length && line[i] == ' ') i++; return i; }
  static bool Empty(string line) { string t = line.Trim(); return t == "" || t.StartsWith("#"); }

  // The file's indent step: its first indented line's indent, else two spaces.
  static int Step(List<string> lines) {
    foreach (var l in lines) if (!Empty(l) && Indent(l) > 0) return Indent(l);
    return 2;
  }

  // The last top-level mcp_servers key (as YAML readers take a key written twice) and the lines of its block, without the
  // blank lines and comments that lead into the next key.
  static Spot Servers(List<string> lines) {
    var s = new Spot();
    for (int i = 0; i < lines.Count; i++) {
      var m = TopRe.Match(lines[i]);
      if (m.Success) { s.Key = i; s.Rest = Uncomment(m.Groups[2].Value).Trim(); }
    }
    if (s.Key < 0) return s;
    int e = s.Key + 1;
    while (e < lines.Count && (Empty(lines[e]) || Indent(lines[e]) > 0)) e++;
    while (e > s.Key + 1 && Empty(lines[e - 1])) e--;
    s.End = e;
    // A list under the key (items "- ..." at the key's indent or deeper) is not a mapping to put entries in.
    for (int j = s.Key + 1; j < lines.Count; j++) {
      if (Empty(lines[j])) continue;
      s.List = lines[j].Trim() == "-" || lines[j].TrimStart().StartsWith("- ");
      break;
    }
    return s;
  }

  // mcp_servers written on one line with entries in it ({roadworks: {...}}) is beyond a line-by-line change, and so is a
  // list ("- name: ..." items): entries put among list items would make the file invalid.
  static void Editable(Spot s) {
    if (s.Rest != "" && s.Rest != "{}" && s.Rest != "null" && s.Rest != "~") throw new FormatException("its mcp_servers is written on one line");
    if (s.List) throw new FormatException("its mcp_servers is a list, not a mapping of names");
  }

  // The entry's lines [start, end), or null; child: the indent the block's entries have.
  static int[] Entry(List<string> lines, Spot s, string name, out int child) {
    child = -1;
    for (int i = s.Key + 1; i < s.End; i++) if (!Empty(lines[i])) { child = Indent(lines[i]); break; }
    if (child <= 0) return null;
    string n = Regex.Escape(name);
    var keyRe = new Regex("^ {" + child + "}(" + n + "|\"" + n + "\"|'" + n + "')\\s*:(.*)$");
    int found = -1;
    for (int i = s.Key + 1; i < s.End; i++) if (keyRe.IsMatch(lines[i])) found = i;
    if (found < 0) return null;
    int e = found + 1;
    while (e < s.End && (Empty(lines[e]) || Indent(lines[e]) > child)) e++;
    while (e > found + 1 && Empty(lines[e - 1])) e--;
    return new[] { found, e };
  }

  // Whether the key on line i has lines under it (a block value).
  static bool Deeper(List<string> lines, int i, int end, int indent) {
    for (int j = i + 1; j < end; j++) { if (Empty(lines[j])) continue; return Indent(lines[j]) > indent; }
    return false;
  }

  // The text without a trailing comment (a # after a space, outside quotes).
  static string Uncomment(string v) {
    char q = '\0';
    for (int i = 0; i < v.Length; i++) {
      char c = v[i];
      if (q != '\0') { if (c == q) q = '\0'; else if (c == '\\' && q == '"') i++; continue; }
      if (c == '"' || c == '\'') q = c;
      else if (c == '#' && (i == 0 || v[i - 1] == ' ' || v[i - 1] == '\t')) return v.Substring(0, i).TrimEnd();
    }
    return v.Trim();
  }

  // One YAML scalar: "double-quoted", 'single-quoted' or plain.
  static string Scalar(string v) {
    v = v.Trim();
    if (v.StartsWith("\"")) { int i = 0; return Double(v, ref i); }
    if (v.StartsWith("'")) { int i = 0; return Single(v, ref i); }
    return Uncomment(v);
  }

  static string Double(string s, ref int i) {
    var b = new StringBuilder();
    for (i++; i < s.Length; i++) {
      char c = s[i];
      if (c == '"') { i++; return b.ToString(); }
      if (c != '\\') { b.Append(c); continue; }
      char n = s[++i];
      switch (n) {
        case 'n': b.Append('\n'); break;
        case 't': b.Append('\t'); break;
        case 'r': b.Append('\r'); break;
        case 'b': b.Append('\b'); break;
        case 'f': b.Append('\f'); break;
        case '0': b.Append('\0'); break;
        case 'x': b.Append((char)Convert.ToInt32(s.Substring(i + 1, 2), 16)); i += 2; break;
        case 'u': b.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; break;
        case 'U': b.Append(char.ConvertFromUtf32(Convert.ToInt32(s.Substring(i + 1, 8), 16))); i += 8; break;
        default: b.Append(n); break;
      }
    }
    throw new FormatException("an unfinished string");
  }

  static string Single(string s, ref int i) {
    var b = new StringBuilder();
    for (i++; i < s.Length; i++) {
      if (s[i] != '\'') { b.Append(s[i]); continue; }
      if (i + 1 < s.Length && s[i + 1] == '\'') { b.Append('\''); i++; continue; }
      i++;
      return b.ToString();
    }
    throw new FormatException("an unfinished string");
  }

  // The items of a flow list [a, "b", 'c']; closed says whether its ] was there.
  static List<string> Flow(string v, out bool closed) {
    var list = new List<string>();
    closed = false;
    int i = v.IndexOf('[');
    if (i < 0) return list;
    try {
      for (i++; i < v.Length; ) {
        char c = v[i];
        if (char.IsWhiteSpace(c) || c == ',') { i++; continue; }
        if (c == ']') { closed = true; break; }
        if (c == '"') { list.Add(Double(v, ref i)); continue; }
        if (c == '\'') { list.Add(Single(v, ref i)); continue; }
        int st = i;
        while (i < v.Length && v[i] != ',' && v[i] != ']') i++;
        list.Add(v.Substring(st, i - st).Trim());
      }
    } catch (FormatException) {
      // A string that goes on over the next line: not closed yet.
    }
    return list;
  }
}

// ------------------------------------------------------------------------------------------------ lines
// A text as its lines, each with its own line ending, so a change to some lines leaves the others byte for byte.
static class Lines {
  // A reader's own slips (an index past the end, a bad escape) count as text it can't read.
  public static T Safe<T>(Func<T> read) {
    try { return read(); }
    catch (FormatException) { throw; }
    catch (Exception ex) { throw new FormatException(ex.Message); }
  }

  public static List<string> Parts(string text) {
    var parts = new List<string>();
    for (int i = 0; i < text.Length; ) {
      int n = text.IndexOf('\n', i);
      if (n < 0) { parts.Add(text.Substring(i)); break; }
      parts.Add(text.Substring(i, n + 1 - i));
      i = n + 1;
    }
    return parts;
  }

  public static string Bare(string part) { return part.TrimEnd('\r', '\n'); }
  public static List<string> Bare(List<string> parts) { return parts.ConvertAll(delegate(string p) { return Bare(p); }); }

  // Lines [from, to) replaced by the new ones, each ended with eol. A last line without an ending gets one when lines
  // come after it.
  public static string Splice(List<string> parts, int from, int to, List<string> lines, string eol) {
    var b = new StringBuilder();
    for (int i = 0; i < from; i++) b.Append(parts[i]);
    if (from > 0 && lines.Count > 0 && !parts[from - 1].EndsWith("\n")) b.Append(eol);
    foreach (var l in lines) b.Append(l).Append(eol);
    for (int i = to; i < parts.Count; i++) b.Append(parts[i]);
    return b.ToString();
  }
}
