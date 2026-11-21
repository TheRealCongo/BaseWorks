// A stand-in for the part of GitHub BaseWorks uses, on this PC only (test only, never shipped). It answers like GitHub:
//   GET /repos/TheRealCongo/<repo>/releases/latest   {tag_name, published_at, assets: [{name, size, browser_download_url}]},
//                                                    404 {"message": "Not Found"} when the repo has no release; an ETag,
//                                                    and 304 for an If-None-Match that names it
//   GET /download/<repo>/<file>                      302 on to /objects/<repo>/<file>, as github.com sends a download on
//                                                    to its file servers
//   GET /objects/<repo>/<file>                       the file; "Range: bytes=N-" gets 206 with the rest, unless If-Range
//                                                    names another file's ETag (then 200, the whole file)
//   GET /models/<file>                               stand-ins for ClipWorks' AI model files
// Releases live in <root>\<repo>\: release.json (the tag and when it was published) and files\ (its assets). It listens on
// 127.0.0.1 only, so nothing outside this PC can reach it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

class FakeGitHub {
  public readonly string Root;
  public readonly int Port;
  public volatile bool Damaged;          // one flipped byte in every zip sent: its SHA-256 no longer matches
  public volatile bool Breaking;         // each file answer is cut off after a third of the file
  public volatile bool RedirectToHttp;   // a download is sent on to a plain http address on another computer
  public volatile string Limit;          // "403" or "429": every API answer is GitHub's rate limit
  public int Resumed, NotModified, Redirected;   // 206 answers, 304 answers, downloads sent on
  public readonly List<string> Agents = new List<string>();   // every request's User-Agent
  public event Action<string> Log;
  HttpListener listener;

  public FakeGitHub(string root, int port) { Root = root; Port = port; }

  public string Url { get { return "http://127.0.0.1:" + Port; } }

  // ---------------------------------------------------------------------------------------------- publishing
  string RepoDir(AppInfo a) { return Path.Combine(Root, a.Repo); }
  string FilesDir(AppInfo a) { return Path.Combine(RepoDir(a), "files"); }
  public string ZipPath(AppInfo a) { return Path.Combine(FilesDir(a), a.Zip); }

  // A release of a stand-in program (build\standins\<Exe>) with its standin.json, plus padMB of filler so downloads take a
  // moment, in one folder as the real zips are. sha: the .sha256 file's text; "" for none, null for the right one.
  public void PublishStandIn(string standIns, AppInfo a, string version, int padMB, string sha = null) {
    string exe = Path.Combine(standIns, a.Exe);
    if (!File.Exists(exe)) throw new Exception("Run build.ps1 first: " + exe + " is missing.");
    string tmp = TempZip();
    try {
      using (var z = ZipFile.Open(tmp, ZipArchiveMode.Create)) {
        z.CreateEntryFromFile(exe, a.Folder + "/" + a.Exe, CompressionLevel.Optimal);
        var meta = new Dictionary<string, object> {
          { "id", a.Id }, { "title", a.Title }, { "code", a.Code }, { "tile", Hex(a.Tile) }, { "accent", Hex(a.Accent) },
          { "version", version }, { "published", DateTime.UtcNow.ToString("o") }, { "hubFile", a.SettingsFile ?? a.InstalledMarker } };
        using (var s = z.CreateEntry(a.Folder + "/standin.json").Open()) { byte[] b = Encoding.UTF8.GetBytes(Json.Write(meta)); s.Write(b, 0, b.Length); }
        if (padMB > 0) {
          using (var s = z.CreateEntry(a.Folder + "/resources/payload.bin", CompressionLevel.NoCompression).Open()) {
            var rnd = new Random((a.Id + version).GetHashCode());
            var buf = new byte[1 << 20];
            for (int i = 0; i < padMB; i++) { rnd.NextBytes(buf); s.Write(buf, 0, buf.Length); }
          }
        }
      }
      Put(a, tmp, version, sha);
    } finally {
      if (File.Exists(tmp)) File.Delete(tmp);
    }
  }

  // A real BaseWorks build (and the connector beside it, as the release zip holds them); its version is the one compiled in.
  public string PublishHub(string hubExe) {
    string version = FileVersionInfo.GetVersionInfo(hubExe).ProductVersion, connector = Path.Combine(Path.GetDirectoryName(hubExe), HubCore.ConnectorExe);
    string tmp = TempZip();
    try {
      using (var z = ZipFile.Open(tmp, ZipArchiveMode.Create)) {
        z.CreateEntryFromFile(hubExe, Catalog.Hub.Folder + "/" + Catalog.Hub.Exe, CompressionLevel.Optimal);
        if (File.Exists(connector)) z.CreateEntryFromFile(connector, Catalog.Hub.Folder + "/" + HubCore.ConnectorExe, CompressionLevel.Optimal);
      }
      Put(Catalog.Hub, tmp, version, null);
      return version;
    } finally {
      if (File.Exists(tmp)) File.Delete(tmp);
    }
  }

  // A release with no files at all.
  public void PublishEmpty(AppInfo a, string version) {
    Remove(a);
    Directory.CreateDirectory(FilesDir(a));
    WriteRelease(a, version);
  }

  // The latest release gets another tag (its files stay).
  public void SetVersion(AppInfo a, string version) { WriteRelease(a, version); }

  public void Remove(AppInfo a) { if (Directory.Exists(RepoDir(a))) Directory.Delete(RepoDir(a), true); }

  // The files go in before release.json, so a check at that moment never sees a new version with old files.
  void Put(AppInfo a, string zip, string version, string sha) {
    Remove(a);
    Directory.CreateDirectory(FilesDir(a));
    File.Copy(zip, ZipPath(a));
    if (sha == null) sha = ShaOf(ZipPath(a)) + "  " + a.Zip + "\n";
    if (sha != "") File.WriteAllText(ZipPath(a) + ".sha256", sha);
    WriteRelease(a, version);
  }

  void WriteRelease(AppInfo a, string version) {
    File.WriteAllText(Path.Combine(RepoDir(a), "release.json"), Json.Write(new Dictionary<string, object> {
      { "tag", "v" + version }, { "published", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") }, { "stamp", Guid.NewGuid().ToString("N") } }));
  }

  // ---------------------------------------------------------------------------------------------- serving
  public void Start() {
    var l = new HttpListener();
    l.Prefixes.Add(Url + "/");
    l.Start();
    listener = l;
    new Thread(delegate() { Loop(l); }) { IsBackground = true }.Start();
  }

  public void Stop() {
    var l = listener;
    listener = null;
    if (l == null) return;
    try { l.Stop(); l.Close(); } catch (Exception) { }
  }

  void Loop(HttpListener l) {
    while (l.IsListening) {
      HttpListenerContext ctx;
      try { ctx = l.GetContext(); } catch (Exception) { return; }
      ThreadPool.QueueUserWorkItem(delegate { Handle(ctx); });
    }
  }

  void Handle(HttpListenerContext ctx) {
    var req = ctx.Request;
    var res = ctx.Response;
    int status = 200;
    lock (Agents) Agents.Add(req.UserAgent ?? "");
    try {
      string[] parts = req.Url.AbsolutePath.Trim('/').Split('/');
      if (req.HttpMethod != "GET") { status = 404; Send(res, 404, "{\"message\":\"Not Found\"}", null); }
      else if (parts.Length == 2 && parts[0] == "models") {
        var body = new byte[65536];
        new Random(parts[1].GetHashCode()).NextBytes(body);
        res.StatusCode = 200; res.ContentType = "application/octet-stream"; res.ContentLength64 = body.Length;
        res.OutputStream.Write(body, 0, body.Length); res.Close();
      } else if (parts.Length == 5 && parts[0] == "repos" && parts[1] == Catalog.Owner && parts[3] == "releases" && parts[4] == "latest") {
        status = Latest(req, res, parts[2]);
      } else if (parts.Length == 3 && parts[0] == "download") {
        Interlocked.Increment(ref Redirected);
        status = 302;
        res.StatusCode = 302;
        res.AddHeader("Location", RedirectToHttp ? "http://downloads.example.com/" + parts[2] : "/objects/" + parts[1] + "/" + parts[2]);
        res.ContentLength64 = 0; res.Close();
      } else if (parts.Length == 3 && parts[0] == "objects" && File.Exists(Path.Combine(Root, parts[1], "files", parts[2]))) {
        status = SendFile(res, Path.Combine(Root, parts[1], "files", parts[2]), req.Headers["Range"], req.Headers["If-Range"]);
      } else {
        status = 404; Send(res, 404, "{\"message\":\"Not Found\"}", null);
      }
    } catch (Exception ex) {
      status = 500;
      try { Send(res, 500, Json.Write(new Dictionary<string, object> { { "message", ex.Message } }), null); } catch (Exception) { }
    } finally {
      Say(req.HttpMethod + " " + req.Url.PathAndQuery + " -> " + status);
    }
  }

  int Latest(HttpListenerRequest req, HttpListenerResponse res, string repo) {
    string limit = Limit;
    if (limit == "403") {
      res.AddHeader("X-RateLimit-Limit", "60"); res.AddHeader("X-RateLimit-Remaining", "0");
      res.AddHeader("X-RateLimit-Reset", ((long)(DateTime.UtcNow.AddMinutes(20) - new DateTime(1970, 1, 1)).TotalSeconds).ToString());
      Send(res, 403, "{\"message\":\"API rate limit exceeded\"}", null);
      return 403;
    }
    if (limit == "429") { res.AddHeader("Retry-After", "600"); Send(res, 429, "{\"message\":\"Too many requests\"}", null); return 429; }
    string dir = Path.Combine(Root, repo), file = Path.Combine(dir, "release.json");
    if (!File.Exists(file)) { Send(res, 404, "{\"message\":\"Not Found\"}", null); return 404; }
    var rel = Json.Parse(File.ReadAllText(file));
    var assets = new List<object>();
    foreach (var f in Directory.GetFiles(Path.Combine(dir, "files"))) {
      string name = Path.GetFileName(f);
      assets.Add(new Dictionary<string, object> { { "name", name }, { "size", new FileInfo(f).Length }, { "content_type", "application/octet-stream" },
        { "browser_download_url", Url + "/download/" + repo + "/" + name } });
    }
    string json = Json.Write(new Dictionary<string, object> { { "tag_name", Json.Str(rel, "tag") }, { "name", repo + " " + Json.Str(rel, "tag") },
      { "draft", false }, { "prerelease", false }, { "published_at", Json.Str(rel, "published") }, { "assets", assets.ToArray() } });
    string etag = "W/\"" + ShaOf(Encoding.UTF8.GetBytes(json + Json.Str(rel, "stamp"))) + "\"";
    if (req.Headers["If-None-Match"] == etag) {
      Interlocked.Increment(ref NotModified);
      res.StatusCode = 304; res.AddHeader("ETag", etag); res.ContentLength64 = 0; res.Close();
      return 304;
    }
    Send(res, 200, json, etag);
    return 200;
  }

  static void Send(HttpListenerResponse res, int status, string json, string etag) {
    byte[] body = Encoding.UTF8.GetBytes(json);
    res.StatusCode = status; res.ContentType = "application/json; charset=utf-8"; res.ContentLength64 = body.Length;
    if (etag != null) res.AddHeader("ETag", etag);
    res.OutputStream.Write(body, 0, body.Length);
    res.Close();
  }

  // The file, or with "Range: bytes=N-" its rest from byte N (206). The ETag is the file's SHA-256, so an If-Range naming
  // another file gets the whole new one (200). Returns the status sent.
  int SendFile(HttpListenerResponse res, string file, string range, string ifRange) {
    string etag = "\"" + ShaOf(file) + "\"";
    using (var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
      long from = 0, length = src.Length;
      int status = 200;
      var m = System.Text.RegularExpressions.Regex.Match(range ?? "", @"^bytes=(\d+)-$");
      if (m.Success && (ifRange == null || ifRange == etag)) {
        from = long.Parse(m.Groups[1].Value);
        if (from >= length) {
          res.StatusCode = 416; res.AddHeader("Content-Range", "bytes */" + length); res.ContentLength64 = 0; res.Close();
          return 416;
        }
        status = 206; res.AddHeader("Content-Range", "bytes " + from + "-" + (length - 1) + "/" + length);
        Interlocked.Increment(ref Resumed);
      }
      res.StatusCode = status; res.ContentType = "application/octet-stream"; res.ContentLength64 = length - from;
      res.AddHeader("Accept-Ranges", "bytes"); res.AddHeader("ETag", etag);
      src.Position = from;
      bool zip = file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
      long cut = Breaking && zip ? from + length / 3 + 1 : long.MaxValue, sent = from;   // where a breaking line drops this answer
      var buf = new byte[1 << 16];
      int n;
      bool first = true;
      try {
        while ((n = src.Read(buf, 0, (int)Math.Min(buf.Length, Math.Max(1, cut - sent)))) > 0) {
          if (first && from == 0 && Damaged && zip && n > 100) buf[100] ^= 0xFF;
          first = false;
          res.OutputStream.Write(buf, 0, n);
          sent += n;
          if (sent >= cut && sent < length) { res.OutputStream.Flush(); res.Abort(); return status; }
        }
      } catch (Exception) {
        // BaseWorks cancelled or went away
      }
      try { res.Close(); } catch (Exception) { }
      return status;
    }
  }

  static string ShaOf(string file) { using (var s = File.OpenRead(file)) using (var h = SHA256.Create()) return Sha.Hex(h.ComputeHash(s)); }
  static string ShaOf(byte[] bytes) { using (var h = SHA256.Create()) return Sha.Hex(h.ComputeHash(bytes)); }
  string TempZip() { Directory.CreateDirectory(Root); return Path.Combine(Root, "publish-" + Guid.NewGuid().ToString("N") + ".zip"); }
  static string Hex(System.Drawing.Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
  void Say(string text) { var h = Log; if (h != null) h(text); }
}
