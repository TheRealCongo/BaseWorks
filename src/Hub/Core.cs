// BaseWorks' working parts, apart from the window: its settings, the GitHub Releases client, and installing, updating,
// opening and removing apps.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Management;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.VisualBasic.FileIO;

class HubException : Exception {
  public HubException(string message) : base(message) { }
}

// Versions such as 0.1.4, 2.1.0 and 1.0.0-beta.2. A release sorts after its own pre-releases.
static class Versions {
  public static int Compare(string a, string b) {
    if (a == b) return 0;
    if (a == null) return -1;
    if (b == null) return 1;
    string pa, pb;
    long[] na = Numbers(a, out pa), nb = Numbers(b, out pb);
    for (int i = 0; i < Math.Max(na.Length, nb.Length); i++) {
      long x = i < na.Length ? na[i] : 0, y = i < nb.Length ? nb[i] : 0;
      if (x != y) return x < y ? -1 : 1;
    }
    if (pa == pb) return 0;
    if (pa == null) return 1;
    if (pb == null) return -1;
    string[] xa = pa.Split('.'), xb = pb.Split('.');
    for (int i = 0; i < Math.Max(xa.Length, xb.Length); i++) {
      if (i >= xa.Length) return -1;
      if (i >= xb.Length) return 1;
      long x, y;
      int c = long.TryParse(xa[i], out x) && long.TryParse(xb[i], out y) ? x.CompareTo(y) : string.CompareOrdinal(xa[i], xb[i]);
      if (c != 0) return c < 0 ? -1 : 1;
    }
    return 0;
  }

  static long[] Numbers(string v, out string pre) {
    int dash = v.IndexOf('-');
    pre = dash >= 0 ? v.Substring(dash + 1) : null;
    string[] parts = (dash >= 0 ? v.Substring(0, dash) : v).Split('.');
    var n = new long[parts.Length];
    for (int i = 0; i < parts.Length; i++) long.TryParse(parts[i], out n[i]);
    return n;
  }
}

// BaseWorks.settings.json beside the program. A fresh download has none: BaseWorks writes it the first time it opens,
// with the two folders the user chooses:
//   SuiteFolder  "Works", where the user's work goes, with a folder for each app
//   AppsFolder   "Works AppData", where the apps' program files go
// and SeenVersion, the last version whose "What's new" the user has seen. Two fields are for testing only:
//   DataRoot     keeps the default folders, the shortcuts and the AI apps' settings inside one folder
//   GitHubApi    the address asked for releases instead of https://api.github.com; a copy with DataRoot must name one on
//                this PC, so a test never reaches GitHub
class HubSettings {
  public const string FileName = "BaseWorks.settings.json";
  public string Api = ReleaseClient.DefaultApi, DataRoot, SuiteFolder, AppsFolder, SeenVersion, FilePath, Theme;   // Theme: light, dark or high-contrast (null: light)

  public static HubSettings Load(string dir, out string problem) {
    problem = null;
    string file = Path.Combine(dir, FileName);
    var s = new HubSettings { FilePath = file };
    if (!File.Exists(file)) return s;
    try {
      var d = Json.Read(File.ReadAllText(file)) as Dictionary<string, object>;
      if (d == null) throw new FormatException("it isn't a JSON object");
      s.DataRoot = Json.Str(d, "DataRoot");
      string api = (Json.Str(d, "GitHubApi") ?? "").Trim().TrimEnd('/');
      if (api != "") s.Api = api;
      string why = ReleaseClient.UrlProblem(s.Api);
      if (why != null) { problem = FileName + " names a GitHubApi that " + why + " Take that line out, then open BaseWorks again."; return null; }
      if (!string.IsNullOrEmpty(s.DataRoot) && !ReleaseClient.OnThisPC(s.Api)) {
        problem = FileName + " has a DataRoot (a test copy), so its GitHubApi must be a server on this PC.";
        return null;
      }
      if (!string.IsNullOrEmpty(s.DataRoot) && !Path.IsPathRooted(s.DataRoot)) s.DataRoot = Path.GetFullPath(Path.Combine(dir, s.DataRoot));
      s.SuiteFolder = Rooted(Json.Str(d, "SuiteFolder"));
      s.AppsFolder = Rooted(Json.Str(d, "AppsFolder"));
      s.SeenVersion = Json.Str(d, "SeenVersion");
      s.Theme = Json.Str(d, "Theme");
      return s;
    } catch (Exception ex) {
      problem = FileName + " couldn't be read (" + ex.Message + "). Fix it or delete it, then open BaseWorks again.";
      return null;
    }
  }

  // A folder is only taken from the file as a full path; anything else counts as not chosen yet.
  static string Rooted(string path) {
    if (string.IsNullOrEmpty(path)) return null;
    try { return Path.IsPathRooted(path) ? Path.GetFullPath(path) : null; } catch (Exception) { return null; }
  }

  public void SaveFolders(string suite, string apps) {
    Save(delegate(Dictionary<string, object> d) { d["SuiteFolder"] = suite; d["AppsFolder"] = apps; });
    SuiteFolder = suite; AppsFolder = apps;
  }

  public void SaveTheme(string id) {
    Save(delegate(Dictionary<string, object> d) { d["Theme"] = id; });
    Theme = id;
  }

  public void SaveSeen(string version) {
    Save(delegate(Dictionary<string, object> d) { d["SeenVersion"] = version; });
    SeenVersion = version;
  }

  // Changes the settings file in place, keeping everything else in it, or makes it.
  void Save(Action<Dictionary<string, object>> change) {
    var d = File.Exists(FilePath) ? Json.Parse(File.ReadAllText(FilePath)) : new Dictionary<string, object>();
    change(d);
    string tmp = FilePath + ".tmp";
    File.WriteAllText(tmp, Json.Write(d));
    if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
  }
}

// BaseWorks' own CHANGELOG.md, built into the program: "## 1.0.0" headings with "- " lines under them, in plain words
// for its users. Text inside <!-- --> is a note for whoever writes it and never shows.
static class Changelog {
  public class Section { public string Version; public readonly List<string> Lines = new List<string>(); }

  public static List<Section> Parse(string text) {
    var list = new List<Section>();
    foreach (var raw in System.Text.RegularExpressions.Regex.Replace(text ?? "", "<!--.*?-->", "", System.Text.RegularExpressions.RegexOptions.Singleline).Split('\n')) {
      string line = raw.TrimEnd();
      if (line.StartsWith("## ")) list.Add(new Section { Version = line.Substring(3).Trim().TrimStart('v') });
      else if (list.Count > 0 && line.TrimStart().StartsWith("- ")) list[list.Count - 1].Lines.Add(line.TrimStart().Substring(2).Trim());
      else if (list.Count > 0 && line.StartsWith("  ") && line.Trim() != "" && list[list.Count - 1].Lines.Count > 0) {
        var lines = list[list.Count - 1].Lines;
        lines[lines.Count - 1] += " " + line.Trim();   // a bullet carried onto the next line
      }
    }
    return list;
  }

  // The sections after the one last seen, up to the running version, newest first. With nothing seen yet, just the
  // running version's.
  public static List<Section> Since(string text, string seen, string current) {
    return Parse(text).FindAll(delegate(Section s) {
      return Versions.Compare(s.Version, current) <= 0 && (seen == null ? Versions.Compare(s.Version, current) == 0 : Versions.Compare(s.Version, seen) > 0);
    });
  }

  public static string BuiltIn() { return Resource("Changelog.md"); }

  public static string Resource(string name) {
    using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)) {
      if (s == null) return "";
      using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
    }
  }
}

// BaseWorks' WELCOME.md, built into the program: the tour a user gets the first time it opens, instead of a
// changelog. Each "## " heading is a step and the lines under it are its text. <!-- --> notes never show.
static class Welcome {
  public class Step { public string Title, Text = ""; }

  public static List<Step> Parse(string text) {
    var steps = new List<Step>();
    foreach (var raw in System.Text.RegularExpressions.Regex.Replace(text ?? "", "<!--.*?-->", "", System.Text.RegularExpressions.RegexOptions.Singleline).Split('\n')) {
      string line = raw.Trim();
      if (raw.StartsWith("## ")) steps.Add(new Step { Title = line.Substring(3).Trim() });
      else if (steps.Count > 0 && line != "") steps[steps.Count - 1].Text = (steps[steps.Count - 1].Text + " " + line).Trim();
    }
    return steps;
  }

  public static string BuiltIn() { return Changelog.Resource("Welcome.md"); }
}

// SHA-256 as the .sha256 files and the model lists write it: 64 lower-case hex characters.
static class Sha {
  public static string Hex(byte[] hash) { return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant(); }

  public static bool IsHex(string s) {
    if (s == null || s.Length != 64) return false;
    foreach (char c in s) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
    return true;
  }
}

enum ReleaseState { Available, NotPublished, Offline, Failed }

// What GitHub says about an app: its latest release, or why there isn't one to offer.
class Release {
  public ReleaseState State;
  public string Version, Sha256, Published, Message, ZipUrl;
  public long Size;
}

// The latest release of each Works app on GitHub, with no key and no account: GET {api}/repos/TheRealCongo/<repo>/
// releases/latest. A release offers its <App>.zip when <App>.zip.sha256 is beside it; the version is the tag without its
// leading v. Every address must be https (plain http only to this PC, for the tests), and that holds for every redirect
// too: GitHub sends a download on to its file servers, so redirects are followed here, one at a time, at most five.
// Answers to the release check are remembered with their ETag, and asked for again with If-None-Match: GitHub doesn't
// count an unchanged answer (304) against its limit of 60 checks an hour for a PC without an account.
class ReleaseClient {
  public const string DefaultApi = "https://api.github.com";
  readonly string api, agent;
  readonly Dictionary<string, KeyValuePair<string, Release>> known = new Dictionary<string, KeyValuePair<string, Release>>();
  public int Timeout = 15000;

  public ReleaseClient(string api, string version) { this.api = api.TrimEnd('/'); agent = "BaseWorks/" + version; }

  // Why BaseWorks won't use an address, or null when it will.
  public static string UrlProblem(string url) {
    Uri u;
    if (!Uri.TryCreate(url, UriKind.Absolute, out u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp)) return "isn't a web address.";
    if (u.Scheme == Uri.UriSchemeHttp && !u.IsLoopback) return "uses plain http to another computer, so what comes back could be changed on the way.";
    return null;
  }

  public static bool OnThisPC(string url) { Uri u; return Uri.TryCreate(url, UriKind.Absolute, out u) && u.IsLoopback; }

  public string LatestUrl(AppInfo a) { return api + "/repos/" + Catalog.Owner + "/" + a.Repo + "/releases/latest"; }

  static bool Redirect(int code) { return code == 301 || code == 302 || code == 303 || code == 307 || code == 308; }

  // The answer to a GET of url, after any redirects. A status of 400 or more throws its WebException, as usual.
  HttpWebResponse Get(string url, string accept, Action<HttpWebRequest> extra) {
    for (int hop = 0; ; hop++) {
      string why = UrlProblem(url);
      if (why != null) throw new HubException(hop == 0 ? "The address " + url + " " + why : "GitHub sent BaseWorks on to an address that " + why + " So it stopped there.");
      var r = (HttpWebRequest)WebRequest.Create(url);
      r.UserAgent = agent; r.Accept = accept; r.Timeout = Timeout; r.ReadWriteTimeout = 60000; r.AllowAutoRedirect = false; r.KeepAlive = false;
      if (extra != null) extra(r);
      HttpWebResponse res;
      try { res = (HttpWebResponse)r.GetResponse(); }
      catch (WebException ex) {
        res = ex.Response as HttpWebResponse;
        if (res == null || (int)res.StatusCode >= 400) throw;
      }
      if (!Redirect((int)res.StatusCode)) return res;
      string to = res.Headers["Location"];
      res.Close();
      if (string.IsNullOrEmpty(to) || hop >= 5) throw new HubException("GitHub sent BaseWorks on too many times, or nowhere. Try again later.");
      url = new Uri(new Uri(url), to).AbsoluteUri;
    }
  }

  static string ReadText(HttpWebResponse res, int max) {
    using (var s = res.GetResponseStream()) using (var ms = new MemoryStream()) {
      var buf = new byte[8192];
      int n;
      while ((n = s.Read(buf, 0, buf.Length)) > 0) { ms.Write(buf, 0, n); if (ms.Length > max) throw new HubException("GitHub's answer was larger than expected."); }
      return Encoding.UTF8.GetString(ms.ToArray());
    }
  }

  // A release without a usable SHA-256 is Failed here, so no window offers it and no caller has to check.
  public Release Check(AppInfo a) {
    string url = LatestUrl(a);
    KeyValuePair<string, Release> had;
    bool cached;
    lock (known) cached = known.TryGetValue(url, out had);
    try {
      using (var res = Get(url, "application/vnd.github+json", delegate(HttpWebRequest r) {
        r.Headers["X-GitHub-Api-Version"] = "2022-11-28";
        if (cached) r.Headers["If-None-Match"] = had.Key;
      })) {
        if (res.StatusCode == HttpStatusCode.NotModified && cached) return had.Value;
        if (res.StatusCode != HttpStatusCode.OK) return new Release { State = ReleaseState.Failed, Message = "GitHub answered " + (int)res.StatusCode + "." };
        string etag = res.Headers["ETag"];
        var release = Read(a, ReadText(res, 4 << 20));
        lock (known) {
          if (etag != null && release.State != ReleaseState.Failed) known[url] = new KeyValuePair<string, Release>(etag, release);
          else known.Remove(url);
        }
        return release;
      }
    } catch (WebException ex) {
      return FromError(ex);
    } catch (Exception ex) {
      return new Release { State = ReleaseState.Failed, Message = ex.Message };
    }
  }

  // The release JSON: tag_name, published_at and assets (name, size, browser_download_url). The .sha256 file is read
  // here: "<64 hex>  <App>.zip", as sha256sum writes it.
  Release Read(AppInfo a, string text) {
    var d = Json.Read(text) as Dictionary<string, object>;
    if (d == null) return new Release { State = ReleaseState.Failed, Message = "GitHub's answer about " + a.Title + " couldn't be read." };
    string version = (Json.Str(d, "tag_name") ?? "").Trim().TrimStart('v', 'V');
    Dictionary<string, object> zip = null, sum = null;
    object v;
    var assets = d.TryGetValue("assets", out v) ? v as System.Collections.IList : null;
    if (assets != null) foreach (var item in assets) {
      var asset = item as Dictionary<string, object>;
      string name = Json.Str(asset, "name");
      if (name == a.Zip) zip = asset;
      else if (name == a.Zip + ".sha256") sum = asset;
    }
    if (zip == null || Json.Str(zip, "browser_download_url") == null) return new Release { State = ReleaseState.NotPublished };
    if (version == "") return new Release { State = ReleaseState.Failed, Message = "The latest " + a.Title + " release on GitHub has no version tag, so it isn't installed." };
    if (sum == null || Json.Str(sum, "browser_download_url") == null)
      return new Release { State = ReleaseState.Failed, Message = "The latest " + a.Title + " release on GitHub has no " + a.Zip + ".sha256, so its download can't be checked and it isn't installed." };
    string sha;
    using (var res = Get(Json.Str(sum, "browser_download_url"), "application/octet-stream", null)) {
      string[] words = ReadText(res, 4096).Trim().Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries);
      sha = words.Length > 0 ? words[0].ToLowerInvariant() : "";
    }
    if (!Sha.IsHex(sha)) return new Release { State = ReleaseState.Failed, Message = a.Zip + ".sha256 on GitHub doesn't hold a SHA-256, so " + a.Title + " " + version + " isn't installed." };
    return new Release { State = ReleaseState.Available, Version = version, Sha256 = sha, Size = Json.Long(zip, "size"), Published = Json.Str(d, "published_at"),
      ZipUrl = Json.Str(zip, "browser_download_url") };
  }

  // Whether the answer to a resumed request is the rest of the same file: 206 starting at byte `got`, of the same size (taken
  // from Content-Range when the first answer named none). Anything else, 200 above all, means starting over.
  static bool Continues(HttpWebResponse res, long got, ref long total) {
    if (res.StatusCode != HttpStatusCode.PartialContent) return false;
    var m = Regex.Match(res.Headers["Content-Range"] ?? "", @"^bytes (\d+)-\d+/(\d+)$");
    if (!m.Success || long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) != got) return false;
    long size = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
    if (total >= 0 && size != total) return false;
    total = size;
    return true;
  }

  // An error's message with its innermost cause, which is where Windows says what actually went wrong: "The decryption
  // operation failed, see inner exception" alone says little, "The specified data could not be decrypted" is the cause.
  static string Why(Exception ex) {
    string outer = ex.Message.Replace(", see inner exception", "").TrimEnd('.', ' ');
    string inner = ex.GetBaseException().Message.TrimEnd('.', ' ');
    return inner.Length == 0 || outer.Contains(inner) ? outer : outer + ": " + inner;
  }

  // No answer: offline. 404: no release (or no such repo yet). 403 with no checks left, or 429: GitHub's limit for a PC
  // without an account, said plainly with when it lifts.
  static Release FromError(WebException ex) {
    var res = ex.Response as HttpWebResponse;
    if (res == null) return new Release { State = ReleaseState.Offline, Message = Why(ex) };
    int code = (int)res.StatusCode;
    string left = res.Headers["X-RateLimit-Remaining"], reset = res.Headers["X-RateLimit-Reset"], retry = res.Headers["Retry-After"];
    res.Close();
    if (code == 404) return new Release { State = ReleaseState.NotPublished };
    if (code == 429 || (code == 403 && (left == "0" || retry != null))) return new Release { State = ReleaseState.Failed, Message = LimitMessage(reset, retry) };
    if (code == 403) return new Release { State = ReleaseState.Failed, Message = "GitHub refused the update check (403). Try again later." };
    return new Release { State = ReleaseState.Failed, Message = "GitHub answered " + code + "." };
  }

  public static string LimitMessage(string reset, string retry) {
    DateTime when = DateTime.MinValue;
    long n;
    if (reset != null && long.TryParse(reset, out n)) when = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(n).ToLocalTime();
    else if (retry != null && long.TryParse(retry, out n)) when = DateTime.Now.AddSeconds(n);
    return "GitHub's limit on update checks from this PC is used up for now" + (when > DateTime.Now ? " (until " + when.ToString("HH:mm", CultureInfo.InvariantCulture) + ")" : "") + ". BaseWorks checks again later.";
  }

  // How a broken download keeps going (see Download): Retries is how many tries in a row that get no further it makes before
  // giving up, RetryWait the milliseconds it waits before each new try (the tests set 0).
  public int Retries = 5, RetryWait = 2000;

  // Streams the release's zip to a file while hashing it, and returns its SHA-256. When the connection breaks after part of
  // the file has arrived (a dropped line, or something on the PC, such as an antivirus web shield, spoiling the encrypted
  // stream), it asks for the rest from where it stopped and carries on, so a line that breaks every few megabytes still
  // finishes. That request names the file it is resuming (If-Range with the first answer's ETag): if the file changed in
  // between, the whole new file comes instead and the download starts over, so two files are never joined. A body that
  // ends short of the size announced counts as a break. It gives up after Retries tries in a row that get no further, and
  // a download that fails leaves no file behind.
  public string Download(Release release, string file, Action<long, long> progress, Func<bool> cancelled) {
    bool whole = false;
    try {
      using (var dst = File.Create(file))
      using (var sha = SHA256.Create()) {
        long got = 0, total = -1, furthest = 0, last = 0;
        string etag = null;
        int idle = 0;
        var buf = new byte[1 << 16];
        while (true) {
          if (cancelled()) throw new OperationCanceledException();
          string broke = null;
          long from = got;
          string ifRange = etag;
          try {
            using (var res = Get(release.ZipUrl, "application/octet-stream", delegate(HttpWebRequest r) {
              if (from > 0) { r.AddRange(from); if (ifRange != null) r.Headers["If-Range"] = ifRange; }
            }))
            using (var src = res.GetResponseStream()) {
              bool rest = got > 0 && Continues(res, got, ref total);
              if (!rest && got > 0) { dst.SetLength(0); sha.Initialize(); got = 0; last = 0; }   // not the rest: start over
              if (!rest && res.StatusCode == HttpStatusCode.PartialContent) broke = "the wrong part of the file came back";
              else {
                if (!rest) { total = res.ContentLength; etag = res.Headers["ETag"]; }
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0) {
                  if (cancelled()) throw new OperationCanceledException();
                  dst.Write(buf, 0, n); sha.TransformBlock(buf, 0, n, null, 0); got += n;
                  if (got - last >= (1 << 18)) { last = got; progress(got, total); }
                }
                if (total >= 0 && got != total) broke = "the connection closed early";
              }
            }
          } catch (IOException ex) {
            if (got == 0 && furthest == 0) throw;   // nothing arrived yet: fail as before, no waiting
            broke = Why(ex);
          } catch (WebException ex) {
            var answer = ex.Response as HttpWebResponse;
            int code = answer == null ? 0 : (int)answer.StatusCode;
            if ((got == 0 && furthest == 0) || (answer != null && code < 500)) throw;   // offline, refused, gone: say so now
            if (answer != null) answer.Close();
            broke = answer != null ? "GitHub answered " + code : Why(ex);
          }
          if (broke == null) break;
          if (got > furthest) { furthest = got; idle = 0; } else idle++;
          if (idle >= Retries) throw new HubException("The download stopped (" + broke + ", at " + got + " of " + total + " bytes). Try again.");
          for (int waited = 0; waited < RetryWait; waited += 100) { if (cancelled()) throw new OperationCanceledException(); Thread.Sleep(100); }
        }
        sha.TransformFinalBlock(buf, 0, 0);
        progress(got, total);
        whole = true;
        return Sha.Hex(sha.Hash);
      }
    } catch (WebException ex) {
      var r = FromError(ex);
      if (r.State == ReleaseState.Offline) throw new HubException("Couldn't reach GitHub. Check the connection and try again.");
      if (r.State == ReleaseState.NotPublished) throw new HubException("That download isn't on GitHub any more. Check again.");
      throw new HubException("The download stopped (" + (r.Message ?? ex.Message) + "). Try again.");
    } catch (IOException ex) {
      throw new HubException("The download stopped (" + Why(ex) + "). Try again.");
    } finally {
      if (!whole) { try { if (File.Exists(file)) File.Delete(file); } catch (Exception) { } }
    }
  }
}

class InstalledApp {
  public string Version, InstalledAt;
}

class HubCore {
  public const string SuiteName = "Works", AppsName = "Works AppData";
  public readonly HubSettings Settings;
  public readonly ReleaseClient GitHub;
  public readonly string HubExe, HubDir, HubVersion, StartMenuDir, DesktopDir, DefaultSuiteParent, DefaultAppsFolder;
  public readonly bool FirstRun;
  public bool UseRecycleBin = true;   // uninstall sends the folder to the Recycle Bin; the tests delete it outright
  readonly object stateLock = new object();
  readonly Dictionary<string, InstalledApp> installed = new Dictionary<string, InstalledApp>();

  public HubCore(HubSettings settings, string hubExe, string hubVersion) {
    Settings = settings; HubExe = hubExe; HubDir = Path.GetDirectoryName(hubExe); HubVersion = hubVersion;
    bool sandbox = !string.IsNullOrEmpty(settings.DataRoot);
    if (sandbox && !ReleaseClient.OnThisPC(settings.Api)) throw new HubException("A test copy (DataRoot) only asks a server on this PC for releases.");
    GitHub = new ReleaseClient(settings.Api, hubVersion);
    DefaultSuiteParent = sandbox ? Path.Combine(settings.DataRoot, "Documents") : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    DefaultAppsFolder = Path.Combine(sandbox ? settings.DataRoot : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AppsName);
    StartMenuDir = sandbox ? Path.Combine(settings.DataRoot, "Shortcuts", "Start Menu", "BaseWorks") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "BaseWorks");
    DesktopDir = sandbox ? Path.Combine(settings.DataRoot, "Shortcuts", "Desktop") : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    FirstRun = !FoldersChosen;
    LoadState();
  }

  // ---------------------------------------------------------------------------------------------- folders
  // Until the user chooses, the defaults stand in, so the window can say where things will go.
  public bool FoldersChosen { get { return Settings.SuiteFolder != null && Settings.AppsFolder != null; } }
  public string Root { get { return Settings.AppsFolder ?? DefaultAppsFolder; } }
  public string SuiteFolder { get { return Settings.SuiteFolder ?? Path.Combine(DefaultSuiteParent, SuiteName); } }
  public string WorkDir { get { return Path.Combine(Root, Catalog.Hub.Folder); } }
  public string WorkFolder(AppInfo a) { return Path.Combine(SuiteFolder, a.Title); }

  // ClipWorks' models folder (its profile, %APPDATA%\ClipWorks). A test copy keeps it under DataRoot and gets small stand-in
  // model files from its local test server instead of the real ones.
  public string StudioModelsDir {
    get { return Path.Combine(string.IsNullOrEmpty(Settings.DataRoot) ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) : Path.Combine(Settings.DataRoot, "AppData"), "ClipWorks", "models"); }
  }

  public List<string> DownloadStudioModels(IList<AiModel> models, Action<string, long, long> progress, Func<bool> cancelled) {
    bool test = !string.IsNullOrEmpty(Settings.DataRoot);
    return StudioModels.Download(models, StudioModelsDir, delegate(string url, string file) { return test ? Settings.Api + "/models/" + Uri.EscapeDataString(file) : url; },
      !test, "BaseWorks/" + HubVersion, progress, cancelled);
  }

  // A folder the user picks gets the Works name added unless it already has it: Documents -> Documents\Works.
  public static string Named(string chosen, string name) {
    string full = Path.GetFullPath(chosen);
    return string.Equals(Path.GetFileName(full.TrimEnd('\\')), name, StringComparison.OrdinalIgnoreCase) ? full.TrimEnd('\\') : Path.Combine(full, name);
  }

  // The user's answer the first time BaseWorks opens: makes Works with a folder for each app, and the apps folder,
  // then saves both in the settings file. Neither may hold the other, so updating or uninstalling an app never touches work.
  public void ChooseFolders(string suite, string apps) {
    suite = Path.GetFullPath(suite).TrimEnd('\\'); apps = Path.GetFullPath(apps).TrimEnd('\\');
    if (Inside(suite, apps) || Inside(apps, suite)) throw new HubException("Keep your work and the apps in separate folders: neither can be inside the other.");
    try {
      foreach (var a in Catalog.Apps) Directory.CreateDirectory(Path.Combine(suite, a.Title));
      Directory.CreateDirectory(apps);
      Settings.SaveFolders(suite, apps);
    } catch (Exception ex) {
      throw new HubException("BaseWorks couldn't make its folders there (" + ex.Message + "). Choose another place.");
    }
    ReloadState();
  }

  // The first time BaseWorks opens (once the folders are chosen, so nothing has been seen yet): the welcome tour's
  // steps, never a changelog. After that, TakeWhatsNew. Either counts as seen as soon as it's handed out.
  public List<Welcome.Step> TakeWelcome(string welcome) {
    if (!FoldersChosen || Settings.SeenVersion != null) return null;
    try { Settings.SaveSeen(HubVersion); } catch (Exception) { }
    var steps = Welcome.Parse(welcome);
    return steps.Count > 0 ? steps : null;
  }

  // BaseWorks' own "What's new", once: the notes for the versions the user hasn't seen yet (newest first, as the
  // changelog lists them), or null. It counts as seen as soon as it's handed out, so it never comes back.
  public List<Changelog.Section> TakeWhatsNew(string changelog) {
    if (!FoldersChosen || Settings.SeenVersion == null || Versions.Compare(Settings.SeenVersion, HubVersion) >= 0) return null;
    var notes = Changelog.Since(changelog, Settings.SeenVersion, HubVersion);
    try { Settings.SaveSeen(HubVersion); } catch (Exception) { }
    return notes.Count > 0 ? notes : null;
  }

  static bool Inside(string path, string dir) {
    return (path.TrimEnd('\\') + "\\").StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
  }

  string StateFile { get { return Path.Combine(WorkDir, "state.json"); } }
  public string AppDir(AppInfo a) { return Path.Combine(Root, a.Folder); }
  public string ExePath(AppInfo a) { return Path.Combine(AppDir(a), a.Exe); }
  public bool IsInstalled(AppInfo a) { return File.Exists(ExePath(a)); }

  public string InstalledVersion(AppInfo a) {
    lock (stateLock) { InstalledApp i; return installed.TryGetValue(a.Id, out i) ? i.Version : null; }
  }

  // An installed app with no recorded version (a damaged state file) is offered whatever GitHub has.
  public bool UpdateReady(AppInfo a, Release r) {
    if (r == null || r.State != ReleaseState.Available || !IsInstalled(a)) return false;
    string v = InstalledVersion(a);
    return v == null || Versions.Compare(r.Version, v) > 0;
  }

  // ---------------------------------------------------------------------------------------------- state
  // state.json records which version the hub installed of each app. Another hub window may change it, so every change
  // re-reads it under a lock file first.
  void LoadState() {
    installed.Clear();
    try {
      if (!File.Exists(StateFile)) return;
      object apps;
      var d = Json.Parse(File.ReadAllText(StateFile));
      if (!d.TryGetValue("apps", out apps) || !(apps is Dictionary<string, object>)) return;
      foreach (var kv in (Dictionary<string, object>)apps) {
        var a = kv.Value as Dictionary<string, object>;
        if (a != null) installed[kv.Key] = new InstalledApp { Version = Json.Str(a, "version"), InstalledAt = Json.Str(a, "installedAt") };
      }
    } catch (Exception) {
      // A damaged state file reads as no recorded versions; the next install writes a good one.
    }
  }

  public void ReloadState() { lock (stateLock) LoadState(); }

  void ChangeState(Action<Dictionary<string, InstalledApp>> change) {
    Directory.CreateDirectory(WorkDir);
    using (WaitForLock(Path.Combine(WorkDir, "state.lock"), 5000))
    lock (stateLock) {
      LoadState();
      change(installed);
      var apps = new Dictionary<string, object>();
      foreach (var kv in installed) apps[kv.Key] = new Dictionary<string, object> { { "version", kv.Value.Version }, { "installedAt", kv.Value.InstalledAt } };
      string tmp = StateFile + ".tmp";
      File.WriteAllText(tmp, Json.Write(new Dictionary<string, object> { { "apps", apps } }));
      if (File.Exists(StateFile)) File.Replace(tmp, StateFile, null); else File.Move(tmp, StateFile);
    }
  }

  static FileStream WaitForLock(string file, int ms) {
    var until = DateTime.UtcNow.AddMilliseconds(ms);
    while (true) {
      try { return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
      catch (IOException) { if (DateTime.UtcNow > until) throw new HubException("Another BaseWorks window is busy. Try again in a moment."); Thread.Sleep(100); }
    }
  }

  // One install, update or uninstall per app at a time, across hub windows.
  FileStream LockApp(AppInfo a) {
    Directory.CreateDirectory(WorkDir);
    try { return new FileStream(Path.Combine(WorkDir, a.Id + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
    catch (IOException) { throw new HubException("Another BaseWorks window is already working on " + a.Title + "."); }
  }

  // ---------------------------------------------------------------------------------------------- running copies
  // The app's processes: its program, run from its folder. The stdio bridges that same program runs (the app's exe under
  // ELECTRON_RUN_AS_NODE with BridgeScript, e.g. RoadWorks' roadworks-mcp.cjs) don't count as the app being open: they have no window to close and hold no work, so an update or uninstall ends them itself and the AI app
  // connects again. They're told apart by their command line, which Windows gives through WMI.
  class AppProcess { public int Id; public bool Bridge; }

  List<AppProcess> Processes(AppInfo a) {
    var found = new List<AppProcess>();
    string dir = AppDir(a).TrimEnd('\\') + "\\";
    try {
      using (var search = new ManagementObjectSearcher("SELECT ProcessId, ExecutablePath, CommandLine FROM Win32_Process WHERE Name = '" + a.Exe.Replace("'", "\\'") + "'"))
      using (var results = search.Get()) {
        foreach (ManagementObject o in results) {
          using (o) {
            string path = o["ExecutablePath"] as string, cmd = o["CommandLine"] as string ?? "";
            if (path == null || !path.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) continue;
            found.Add(new AppProcess { Id = Convert.ToInt32(o["ProcessId"]), Bridge = a.BridgeScript != null && cmd.IndexOf(a.BridgeScript, StringComparison.OrdinalIgnoreCase) >= 0 });
          }
        }
      }
    } catch (Exception) {
      // No WMI: every copy of the program in the app's folder counts as the app, as before bridges were told apart.
      found.Clear();
      foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(a.Exe)))
        using (p) { try { if (p.MainModule.FileName.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) found.Add(new AppProcess { Id = p.Id }); } catch (Exception) { } }
    }
    return found;
  }

  static List<Process> Handles(List<AppProcess> found, bool bridges) {
    var list = new List<Process>();
    foreach (var f in found) if (f.Bridge == bridges) { try { list.Add(Process.GetProcessById(f.Id)); } catch (ArgumentException) { } }
    return list;
  }

  public List<Process> Running(AppInfo a) { return Handles(Processes(a), false); }

  public bool IsRunning(AppInfo a) {
    var list = Running(a);
    foreach (var p in list) p.Dispose();
    return list.Count > 0;
  }

  public int BridgeCount(AppInfo a) { return Processes(a).FindAll(delegate(AppProcess f) { return f.Bridge; }).Count; }

  // Ends the app's AI bridges and waits for them to go, so its folder can be swapped or removed.
  public void EndBridges(AppInfo a) {
    foreach (var p in Handles(Processes(a), true)) {
      using (p) { try { p.Kill(); p.WaitForExit(5000); } catch (Exception) { } }
    }
  }

  // Ends the AI bridges, then takes the step that needs the app's folder free. An AI app may start a bridge again in
  // between, so a step the folder blocks is tried a few times.
  void WithBridgesEnded(AppInfo a, Action step) {
    for (int i = 0; ; i++) {
      EndBridges(a);
      try { step(); return; }
      catch (IOException) { if (i >= 3) throw; }
      catch (UnauthorizedAccessException) { if (i >= 3) throw; }
      Thread.Sleep(300);
    }
  }

  // Before an update. AI bridges are ended first. Then each running copy is asked to close, as its own close button
  // would; a copy that has only just started may not have its window yet, so each is asked once its window appears, and
  // helper processes without a window close along with the main one. An app whose close button hides it to the tray
  // (RoadWorks, VoxWorks), or that an AI app started hidden, keeps running with no window: once a few seconds have passed and
  // none of its processes shows a window, BaseWorks runs "<app> --quit" (QuitArg), which saves and quits without showing
  // anything, and waits up to 20 s more. A visible window may be asking about unsaved work, so it's left to the user.
  // Nothing is ever forced closed (that could lose work): false means it's still open.
  public bool CloseRunning(AppInfo a, int waitMs) {
    EndBridges(a);
    var list = Running(a);
    var asked = new HashSet<int>();
    DateTime start = DateTime.UtcNow, until = start.AddMilliseconds(waitMs);
    bool quitSent = false;
    try {
      while (true) {
        bool allGone = true, window = false;
        foreach (var p in list) {
          try {
            if (p.HasExited) continue;
            allGone = false;
            p.Refresh();
            if (p.MainWindowHandle == IntPtr.Zero) continue;
            window = true;
            if (!asked.Contains(p.Id) && p.CloseMainWindow()) asked.Add(p.Id);
          } catch (Exception) { }
        }
        if (allGone) return true;
        if (!quitSent && a.QuitArg != null && !window && (DateTime.UtcNow - start).TotalSeconds >= 4) {
          quitSent = true;
          try { list.Add(Process.Start(new ProcessStartInfo(ExePath(a), a.QuitArg) { WorkingDirectory = AppDir(a), UseShellExecute = false })); } catch (Exception) { }
          var later = DateTime.UtcNow.AddSeconds(20);
          if (later > until) until = later;
        }
        if (DateTime.UtcNow > until) return false;
        Thread.Sleep(100);
      }
    } finally {
      foreach (var p in list) p.Dispose();
    }
  }

  // ---------------------------------------------------------------------------------------------- install and update
  // Download, check the SHA-256 (from the release's .sha256 file; a release without it is never installed), unpack beside
  // the app, then swap folders. If anything fails before the swap, the
  // installed copy is untouched. Files only the old copy had move into the new one when the app or the user made them
  // (settings, logs, downloaded models, plugins); a file the old build shipped and the new one dropped stays dropped.
  // Each build's file list is kept in <Works AppData>\BaseWorks\<app>.files for that.
  public string ShippedList(AppInfo a) { return Path.Combine(WorkDir, a.Id + ".files"); }
  public void Install(AppInfo a, Release r, Action<long, long> progress, Func<bool> cancelled) {
    if (r == null || r.State != ReleaseState.Available) throw new HubException(r != null && r.Message != null ? r.Message : a.Title + " has no release on GitHub right now. Check again.");
    if (!HasChecksum(r)) throw new HubException("GitHub gave no checksum for " + a.Title + ", so its download can't be checked. Nothing was changed; check again later.");
    if (!FoldersChosen) throw new HubException("Choose where your work and the apps go first.");
    using (LockApp(a)) {
      try { Directory.CreateDirectory(WorkFolder(a)); }   // made at setup, but the user may have removed it since
      catch (Exception ex) { throw new HubException("BaseWorks couldn't make " + a.Title + "'s folder in " + SuiteName + " (" + ex.Message + ")."); }
      string downloads = Path.Combine(WorkDir, "Downloads");
      Directory.CreateDirectory(downloads);
      string zip = Path.Combine(downloads, a.Id + ".zip");
      try {
        long expected = r.Size;
        string hash = GitHub.Download(r, zip, delegate(long got, long total) { progress(got, total > 0 ? total : expected); }, cancelled);
        if (hash != r.Sha256) throw new HubException("The download of " + a.Title + " was damaged, so nothing was changed. Try again.");
        if (cancelled()) throw new OperationCanceledException();
        if (IsRunning(a)) throw new HubException(a.Title + " is open. Close it, then try again.");

        string target = AppDir(a), staging = target + ".new", old = target + ".old";
        Directory.CreateDirectory(Root);
        DeleteDir(staging);
        DeleteDir(old);   // left by an interrupted run
        Unzip(zip, staging);
        string content = FindContent(staging, a.Exe);
        if (content == null) { DeleteDir(staging); throw new HubException("The download doesn't contain " + a.Exe + ", so nothing was changed."); }
        var shipped = RelativeFiles(content);
        if (Directory.Exists(target)) WithBridgesEnded(a, delegate { Directory.Move(target, old); });   // an old AI bridge holds the folder
        try { Directory.Move(content, target); }
        catch (Exception) { if (!Directory.Exists(target) && Directory.Exists(old)) Directory.Move(old, target); throw; }
        if (Directory.Exists(old)) { MoveUserFiles(old, target, ReadShipped(a)); TryDeleteDir(old); }
        TryDeleteDir(staging);
        File.WriteAllLines(ShippedList(a), shipped);

        if (a.SettingsFile != null) WriteSettingsFile(a);
        if (a.InstalledMarker != null) WriteInstalledMarker(a, r.Version);
        PlaceConnector();
        string version = r.Version;
        ChangeState(delegate(Dictionary<string, InstalledApp> s) { s[a.Id] = new InstalledApp { Version = version, InstalledAt = DateTime.UtcNow.ToString("o") }; });
        WriteShortcuts(a);
      } finally {
        TryDelete(zip);
      }
    }
  }

  // ReleaseClient.Check() already fails a release without a SHA-256; this keeps Install honest for a Release built any
  // other way.
  static bool HasChecksum(Release r) { return Sha.IsHex(r.Sha256); }

  // The zip holds the program either at its top or inside one folder (RoadWorks.zip holds RoadWorks/RoadWorks.exe).
  static string FindContent(string dir, string exe) {
    if (File.Exists(Path.Combine(dir, exe))) return dir;
    string[] dirs = Directory.GetDirectories(dir);
    if (dirs.Length == 1 && Directory.GetFiles(dir).Length == 0 && File.Exists(Path.Combine(dirs[0], exe))) return dirs[0];
    return null;
  }

  // shipped: what the old build's zip held (empty for a copy installed before the hub kept lists: then every file moves).
  static void MoveUserFiles(string oldDir, string newDir, HashSet<string> shipped) {
    string root = oldDir.TrimEnd('\\') + "\\";
    foreach (var f in Directory.GetFiles(oldDir, "*", System.IO.SearchOption.AllDirectories)) {
      string rel = f.Substring(root.Length), dest = Path.Combine(newDir, rel);
      if (shipped.Contains(rel) || File.Exists(dest) || Directory.Exists(dest)) continue;
      try { Directory.CreateDirectory(Path.GetDirectoryName(dest)); File.Move(f, dest); } catch (Exception) { }
    }
  }

  static List<string> RelativeFiles(string dir) {
    string root = dir.TrimEnd('\\') + "\\";
    var list = new List<string>();
    foreach (var f in Directory.GetFiles(dir, "*", System.IO.SearchOption.AllDirectories)) list.Add(f.Substring(root.Length));
    return list;
  }

  HashSet<string> ReadShipped(AppInfo a) {
    var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    try { if (File.Exists(ShippedList(a))) foreach (var l in File.ReadAllLines(ShippedList(a))) if (l.Length > 0) set.Add(l); } catch (Exception) { }
    return set;
  }

  // ManagedBy tells the app BaseWorks updates it; DataFolder is its work folder in Works. Every other field the file has
  // (the app's own, such as CapWorks' Hotkey, and the connector fields below) stays. A file that isn't a JSON object is
  // written new.
  void WriteSettingsFile(AppInfo a) {
    string file = Path.Combine(AppDir(a), a.SettingsFile);
    Dictionary<string, object> d = null;
    try { if (File.Exists(file)) d = Json.Read(File.ReadAllText(file)) as Dictionary<string, object>; } catch (Exception) { }
    if (d == null) d = new Dictionary<string, object>();
    d["ManagedBy"] = "BaseWorks";
    d["DataFolder"] = WorkFolder(a);
    File.WriteAllText(file, Json.Write(d));
  }

  // The same fields ClipWorks' own installer writes to install.json, plus who manages it and its work folder. BaseWorks
  // makes its own shortcuts, so the app's are off.
  void WriteInstalledMarker(AppInfo a, string version) {
    File.WriteAllText(Path.Combine(AppDir(a), a.InstalledMarker), Json.Write(new Dictionary<string, object> {
      { "installed", DateTime.UtcNow.ToString("o") }, { "version", version }, { "desktop", false }, { "startMenu", false }, { "managedBy", "BaseWorks" },
      { "dataFolder", WorkFolder(a) } }));
  }

  // ---------------------------------------------------------------------------------------------- Works Connector
  // The program AI apps run to reach ClipWorks, RoadWorks, VoxWorks and LeafWorks (src\Connector\Connector.cs), built into
  // BaseWorks. Each start and each install or update writes it to <AppsFolder>\BaseWorks\WorksConnector.exe when that copy differs,
  // and records the path in every installed app's file (ConnectorKey in Catalog.cs), keeping the file's other fields. A copy
  // an AI app is running can't be replaced: it stays, and the next start or install tries again.
  public const string ConnectorExe = "WorksConnector.exe";
  public string ConnectorPath { get { return Path.Combine(WorkDir, ConnectorExe); } }

  static byte[] connectorBuild;
  public static byte[] ConnectorBuild() {
    if (connectorBuild == null) {
      using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(ConnectorExe)) {
        if (s == null) return null;
        var ms = new MemoryStream();
        s.CopyTo(ms);
        connectorBuild = ms.ToArray();
      }
    }
    return connectorBuild;
  }

  // True when the connector in place is this build's.
  public bool PlaceConnector() {
    var built = ConnectorBuild();
    if (built == null || !FoldersChosen) return false;
    string file = ConnectorPath, tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
    try {
      if (!SameBytes(file, built)) {
        Directory.CreateDirectory(WorkDir);
        File.WriteAllBytes(tmp, built);
        if (File.Exists(file)) {
          using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }   // throws while an AI app runs it
          File.Replace(tmp, file, null);
        } else {
          File.Move(tmp, file);
        }
      }
    } catch (Exception) {
      // In use, or the folder can't be written: the copy there stays until next time.
    } finally {
      TryDelete(tmp);
    }
    if (!File.Exists(file)) return false;
    RecordApps(null);
    return SameBytes(file, built);
  }

  // Each installed app's file gets the connector's path, BaseWorks' own (the app's "Connect in BaseWorks" runs
  // BaseWorks.exe --ai-apps) and the AI apps it's connected to, as BaseWorks last saw them: rows is a status just
  // read, or null to read it now. ClipWorks' install.json names its fields in camelCase like its connectorPath.
  public void RecordApps(List<AiRow> rows) {
    if (!File.Exists(ConnectorPath)) return;
    if (rows == null) { try { rows = AiApps.Status(this); } catch (Exception) { rows = new List<AiRow>(); } }
    foreach (var a in Catalog.Apps) {
      if (a.ConnectorKey == null || !IsInstalled(a)) continue;
      var names = new List<object>();
      foreach (var r in rows) { AiState s; if (r.Apps.TryGetValue(a.Id, out s) && s == AiState.Connected) names.Add(r.Client.Name); }
      RecordConnector(a, ConnectorPath, names);
    }
  }

  static string Field(AppInfo a, string name) { return char.IsLower(a.ConnectorKey[0]) ? char.ToLowerInvariant(name[0]) + name.Substring(1) : name; }

  // Adds or corrects those fields in the app's file and keeps every other field. A file that isn't a JSON object is left
  // alone; the app's next install writes a good one.
  void RecordConnector(AppInfo a, string path, List<object> aiApps) {
    string file = Path.Combine(AppDir(a), a.SettingsFile ?? a.InstalledMarker), tmp = file + ".tmp";
    try {
      if (!File.Exists(file)) return;
      var d = Json.Read(File.ReadAllText(file)) as Dictionary<string, object>;
      if (d == null) return;
      string suiteKey = Field(a, "SuitePath"), aiKey = Field(a, "AiApps");
      object had;
      var list = d.TryGetValue(aiKey, out had) ? had as System.Collections.IList : null;
      bool sameApps = list != null && list.Count == aiApps.Count;
      for (int i = 0; sameApps && i < aiApps.Count; i++) sameApps = Equals(list[i], aiApps[i]);
      if (Json.Str(d, a.ConnectorKey) == path && Json.Str(d, suiteKey) == HubExe && sameApps) return;
      d[a.ConnectorKey] = path;
      d[suiteKey] = HubExe;
      d[aiKey] = aiApps;
      File.WriteAllText(tmp, Json.Write(d));
      File.Replace(tmp, file, null);
    } catch (Exception) {
      TryDelete(tmp);
    }
  }

  static bool SameBytes(string file, byte[] bytes) {
    try {
      if (!File.Exists(file) || new FileInfo(file).Length != bytes.Length) return false;
      byte[] have = File.ReadAllBytes(file);
      for (int i = 0; i < have.Length; i++) if (have[i] != bytes[i]) return false;
      return true;
    } catch (Exception) {
      return false;
    }
  }

  public void Uninstall(AppInfo a) {
    using (LockApp(a)) {
      if (IsRunning(a)) throw new HubException(a.Title + " is open. Close it, then uninstall.");
      string dir = AppDir(a);
      if (Directory.Exists(dir)) {
        WithBridgesEnded(a, delegate {   // an old AI bridge holds the folder
          if (UseRecycleBin) FileSystem.DeleteDirectory(dir, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
          else if (Directory.Exists(dir)) Directory.Delete(dir, true);
        });
      }
      RemoveShortcuts(a);
      TryDelete(ShippedList(a));
      ChangeState(delegate(Dictionary<string, InstalledApp> s) { s.Remove(a.Id); });
    }
  }

  public Process Open(AppInfo a, string args) {
    if (!IsInstalled(a)) throw new HubException(a.Title + " isn't installed.");
    return Process.Start(new ProcessStartInfo(ExePath(a), args ?? "") { WorkingDirectory = AppDir(a), UseShellExecute = false });
  }

  // A shortcut's launch (BaseWorks.exe --open <app>): open the app at once unless GitHub has a newer version, in which
  // case BaseWorks' window offers it. When GitHub can't be reached the installed version opens.
  public bool QuickOpen(AppInfo a, string args) {
    if (a == null || a == Catalog.Hub || !IsInstalled(a)) return false;
    int saved = GitHub.Timeout;
    GitHub.Timeout = 5000;
    Release r;
    try { r = GitHub.Check(a); } finally { GitHub.Timeout = saved; }
    if (UpdateReady(a, r)) return false;
    try { using (Open(a, args)) { } return true; } catch (Exception) { return false; }
  }

  // After a shortcut's launch has opened its app: the newer BaseWorks GitHub has, or null when there's none or GitHub
  // didn't answer (5 s at most, as for the app).
  public Release SuiteUpdate() {
    int saved = GitHub.Timeout;
    GitHub.Timeout = 5000;
    Release r;
    try { r = GitHub.Check(Catalog.Hub); } finally { GitHub.Timeout = saved; }
    return r.State == ReleaseState.Available && Versions.Compare(r.Version, HubVersion) > 0 ? r : null;
  }

  // ---------------------------------------------------------------------------------------------- shortcuts
  // Each app's shortcuts open it through BaseWorks, so every launch checks for an update first.
  public void WriteShortcuts(AppInfo a) {
    foreach (var dir in new[] { StartMenuDir, DesktopDir }) {
      Directory.CreateDirectory(dir);
      Shortcuts.Write(Path.Combine(dir, a.Title + ".lnk"), HubExe, "--open " + a.Id, HubDir, ExePath(a) + ",0", "Open " + a.Title + " through BaseWorks");
    }
  }

  public void RemoveShortcuts(AppInfo a) {
    foreach (var dir in new[] { StartMenuDir, DesktopDir }) TryDelete(Path.Combine(dir, a.Title + ".lnk"));
  }

  // On each start: point the shortcuts that exist at this BaseWorks (it may have moved), and add its own Start menu
  // shortcut the first time. Shortcuts someone deleted stay deleted.
  public void RefreshShortcuts() {
    string hubLnk = Path.Combine(StartMenuDir, "BaseWorks.lnk");
    if (FirstRun || File.Exists(hubLnk)) {
      Directory.CreateDirectory(StartMenuDir);
      Shortcuts.Write(hubLnk, HubExe, "", HubDir, HubExe + ",0", "Install, update and open the Works apps");
    }
    foreach (var a in Catalog.Apps) {
      if (!IsInstalled(a)) continue;
      foreach (var dir in new[] { StartMenuDir, DesktopDir }) {
        string lnk = Path.Combine(dir, a.Title + ".lnk");
        if (File.Exists(lnk)) Shortcuts.Write(lnk, HubExe, "--open " + a.Id, HubDir, ExePath(a) + ",0", "Open " + a.Title + " through BaseWorks");
      }
    }
  }

  // ---------------------------------------------------------------------------------------------- the hub's own update
  public string DownloadHubUpdate(Release r, Action<long, long> progress, Func<bool> cancelled) {
    if (r == null || r.State != ReleaseState.Available) throw new HubException(r != null && r.Message != null ? r.Message : "There's no BaseWorks update on GitHub right now.");
    if (!HasChecksum(r)) throw new HubException("GitHub gave no checksum for the BaseWorks update, so it can't be checked. Nothing was changed; check again later.");
    string dir = Path.Combine(WorkDir, "Update");
    DeleteDir(dir);
    Directory.CreateDirectory(dir);
    string zip = Path.Combine(dir, Catalog.Hub.Zip);
    string hash = GitHub.Download(r, zip, progress, cancelled);
    if (hash != r.Sha256) throw new HubException("The BaseWorks update was damaged, so nothing was changed. Try again.");
    string staging = Path.Combine(dir, "files");
    Unzip(zip, staging);
    string content = FindContent(staging, Catalog.Hub.Exe);
    if (content == null) throw new HubException("The BaseWorks update doesn't contain " + Catalog.Hub.Exe + ".");
    return content;
  }

  // Windows lets a running program's file be renamed, so BaseWorks steps aside as BaseWorks.exe.old and copies the new
  // files in. Its settings file is never replaced, and a WorksConnector.exe beside it that an AI app is running stays as it
  // is (BaseWorks writes its own copy for AI apps anyway). The next start removes the .old file.
  public static void ApplyHubUpdate(string content, string hubDir) {
    string exe = Path.Combine(hubDir, Catalog.Hub.Exe), old = exe + ".old";
    TryDelete(old);
    File.Move(exe, old);
    try {
      string root = content.TrimEnd('\\') + "\\";
      foreach (var f in Directory.GetFiles(content, "*", System.IO.SearchOption.AllDirectories)) {
        string rel = f.Substring(root.Length);
        if (rel.Equals(HubSettings.FileName, StringComparison.OrdinalIgnoreCase)) continue;
        string dest = Path.Combine(hubDir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(dest));
        try { File.Copy(f, dest, true); }
        catch (IOException) { if (!rel.Equals(ConnectorExe, StringComparison.OrdinalIgnoreCase)) throw; }
      }
    } catch (Exception) {
      if (!File.Exists(exe) && File.Exists(old)) File.Move(old, exe);
      throw;
    }
  }

  // The old program may take a moment to exit after starting the new one, so this keeps trying for a few seconds.
  public static void CleanUpAfterHubUpdate(string hubDir) {
    string old = Path.Combine(hubDir, Catalog.Hub.Exe + ".old");
    for (int i = 0; i < 20 && File.Exists(old); i++) { try { File.Delete(old); } catch (Exception) { Thread.Sleep(250); } }
  }

  // ---------------------------------------------------------------------------------------------- files
  // Unpacks a zip, refusing any entry that would land outside the folder.
  public static void Unzip(string zip, string dir) {
    string full = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
    Directory.CreateDirectory(full);
    using (var z = ZipFile.OpenRead(zip)) {
      foreach (var e in z.Entries) {
        string dest = Path.GetFullPath(Path.Combine(full, e.FullName.Replace('/', '\\')));
        if (!dest.StartsWith(full, StringComparison.OrdinalIgnoreCase)) throw new HubException("The download holds an unsafe path: " + e.FullName);
        if (e.FullName.EndsWith("/")) { Directory.CreateDirectory(dest); continue; }
        Directory.CreateDirectory(Path.GetDirectoryName(dest));
        e.ExtractToFile(dest, true);
      }
    }
  }

  static void DeleteDir(string dir) {
    for (int i = 0; i < 10 && Directory.Exists(dir); i++) {
      try { Directory.Delete(dir, true); } catch (Exception) { if (i == 9) throw; Thread.Sleep(200); }
    }
  }

  static void TryDeleteDir(string dir) { try { DeleteDir(dir); } catch (Exception) { } }
  static void TryDelete(string file) { try { if (File.Exists(file)) File.Delete(file); } catch (Exception) { } }
}

// Windows shortcuts through the WScript.Shell object that ships with Windows, reached by reflection so nothing extra is
// referenced. Call from an STA thread.
static class Shortcuts {
  public static void Write(string lnk, string target, string args, string workDir, string icon, string description) {
    object shell = null, sc = null;
    try {
      shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
      sc = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
      Set(sc, "TargetPath", target); Set(sc, "Arguments", args); Set(sc, "WorkingDirectory", workDir);
      Set(sc, "IconLocation", icon); Set(sc, "Description", description);
      sc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
    } finally {
      if (sc != null) Marshal.FinalReleaseComObject(sc);
      if (shell != null) Marshal.FinalReleaseComObject(shell);
    }
  }

  // Target and arguments of an existing shortcut, or null when there isn't one.
  public static string[] Read(string lnk) {
    if (!File.Exists(lnk)) return null;
    object shell = null, sc = null;
    try {
      shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
      sc = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
      return new[] { Get(sc, "TargetPath"), Get(sc, "Arguments") };
    } finally {
      if (sc != null) Marshal.FinalReleaseComObject(sc);
      if (shell != null) Marshal.FinalReleaseComObject(shell);
    }
  }

  static void Set(object o, string name, string value) { o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new object[] { value }); }
  static string Get(object o, string name) { return (string)o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null); }
}
