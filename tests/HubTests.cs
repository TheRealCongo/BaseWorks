// End-to-end tests of BaseWorks against a local stand-in for GitHub (tests\FakeGitHub.cs), all on this PC: run
// build\HubTests.exe after build.ps1. It starts its release server on a free port of 127.0.0.1, publishes stand-in
// releases, drives BaseWorks' install, open, update, uninstall and self-update code the way the window does, runs Works
// Connector the way an AI app does against a fake app (build\FakeApp.exe), then paints the window in several states into
// local-test\renders\. Everything else it makes goes in local-test\tests\, which it clears first: every copy of BaseWorks
// it makes has a DataRoot there, so its apps, shortcuts and AI apps' settings stay there, and it asks only that server.
// Nothing it starts shows: WORKS_TEST_OFFSCREEN keeps every window off the monitors and the taskbar and out of focus, and
// a watcher checks that through the whole run.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

static class HubTests {
  static int passed, failed;
  static readonly string[] ProgramNames = { "BaseWorks", "ClipWorks", "RoadWorks", "VoxWorks", "LeafWorks", "CapWorks", "WorksConnector", "FakeApp" };

  static void Check(string name, bool ok, string detail = null) {
    if (ok) passed++; else failed++;
    Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name + (!ok && detail != null ? "  [" + detail + "]" : ""));
  }

  [STAThread]
  static int Main() {
    string build = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    string project = Path.GetFullPath(Path.Combine(build, ".."));
    string work = Path.Combine(project, "local-test", "tests"), renders = Path.Combine(project, "local-test", "renders");
    Environment.SetEnvironmentVariable("WORKS_TEST_OFFSCREEN", "1");   // everything started from here inherits it
    WatchSelfCheck(project);
    var watch = new WindowWatch(project);
    CloseUnder(work);
    if (Directory.Exists(work)) Directory.Delete(work, true);
    Directory.CreateDirectory(work);
    Directory.CreateDirectory(renders);
    foreach (var png in Directory.GetFiles(renders, "*.png")) File.Delete(png);   // only this run's pictures count
    var server = new FakeGitHub(Path.Combine(work, "github"), ServerPort());
    server.Start();
    try { Run(build, work, renders, server); }
    catch (Exception ex) { Check("the run finished", false, ex.ToString()); }
    finally { server.Stop(); CloseUnder(work); }
    var shown = watch.Stop();
    Check("no window of this run was on a monitor, on the taskbar or in focus, and no console window opened", shown.Count == 0 && watch.Looks > 10,
      watch.Looks + " looks; " + string.Join("; ", shown));
    Console.WriteLine();
    Console.WriteLine(passed + " passed, " + failed + " failed");
    return failed == 0 ? 0 : 1;
  }

  // The window watch must only blame a window for what the window has. Windows made the way BaseWorks makes its own in
  // test mode (tool window, off the monitors, never focused) are opened and closed back to back while a watch that never
  // pauses looks at them; a window that disappears between two looks has no styles to read and must not be reported.
  static void WatchSelfCheck(string project) {
    Console.WriteLine("-- the window watch");
    var watch = new WindowWatch(project, 0);
    var churn = new Thread(delegate() {
      for (int i = 0; i < 600; i++) {
        using (var f = new HiddenWindow()) { f.Show(); System.Windows.Forms.Application.DoEvents(); }
      }
    });
    churn.SetApartmentState(ApartmentState.STA);
    churn.Start();
    churn.Join();
    var shown = watch.Stop();
    Check("the window watch reports nothing for hidden windows that open and close at once", shown.Count == 0 && watch.Looks > 10,
      watch.Looks + " looks; " + shown.Count + " reported, first: " + (shown.Count > 0 ? shown[0] : "none"));
  }

  static void Run(string build, string work, string renders, FakeGitHub server) {
    string standins = Path.Combine(build, "standins");
    var settings = new HubSettings { Api = server.Url, DataRoot = Path.Combine(work, "user"), FilePath = Path.Combine(work, "settings", HubSettings.FileName) };
    Directory.CreateDirectory(Path.GetDirectoryName(settings.FilePath));
    File.WriteAllText(settings.FilePath, Json.Write(new Dictionary<string, object> { { "GitHubApi", server.Url }, { "DataRoot", settings.DataRoot } }));
    var core = new HubCore(settings, Path.Combine(build, "BaseWorks.exe"), "0.1.0") { UseRecycleBin = false };
    AppInfo cut = Catalog.Find("clipworks"), road = Catalog.Find("roadworks"), vox = Catalog.Find("voxworks"), leaf = Catalog.Find("leafworks"), cap = Catalog.Find("capworks");
    Func<bool> never = delegate { return false; };
    Action<long, long> quiet = delegate { };

    Console.WriteLine("-- versions");
    Check("2.1.0 is newer than 1.0.0-beta.2", Versions.Compare("2.1.0", "1.0.0-beta.2") > 0);
    Check("a release is newer than its own beta", Versions.Compare("1.0.0", "1.0.0-beta.2") > 0);
    Check("beta.10 is newer than beta.2", Versions.Compare("1.0.0-beta.10", "1.0.0-beta.2") > 0);
    Check("0.1.10 is newer than 0.1.9", Versions.Compare("0.1.10", "0.1.9") > 0);
    Check("equal versions compare equal", Versions.Compare("0.1.4", "0.1.4") == 0);

    Console.WriteLine("-- settings and identity");
    string loadProblem;
    string noFileDir = Path.Combine(work, "no-settings");
    Directory.CreateDirectory(noFileDir);
    var noFile = HubSettings.Load(noFileDir, out loadProblem);
    Check("a fresh download has no settings file, and needs none: it asks GitHub itself", noFile != null && loadProblem == null && noFile.Api == "https://api.github.com"
      && noFile.FilePath == Path.Combine(noFileDir, "BaseWorks.settings.json") && !File.Exists(noFile.FilePath), loadProblem);
    noFile.SaveSeen("0.0.1");
    Check("and makes the file the first time it saves a choice", Json.Str(ReadJson(noFile.FilePath), "SeenVersion") == "0.0.1");
    File.WriteAllText(noFile.FilePath, "{\"DataRoot\": \"x\"}");
    Check("a test copy (DataRoot) that would ask GitHub itself is refused", HubSettings.Load(noFileDir, out loadProblem) == null && loadProblem != null && loadProblem.Contains("this PC"), loadProblem);
    bool guarded = false;
    try { new HubCore(new HubSettings { DataRoot = Path.Combine(work, "guard") }, core.HubExe, "0.1.0"); } catch (HubException) { guarded = true; }
    Check("and so is one made in code", guarded);
    File.WriteAllText(noFile.FilePath, "{\"GitHubApi\": \"http://example.com\"}");
    Check("a GitHubApi on plain http to another computer is refused", HubSettings.Load(noFileDir, out loadProblem) == null && loadProblem.Contains("plain http"), loadProblem);
    File.WriteAllText(noFile.FilePath, "{ not json");
    Check("an unreadable settings file says so", HubSettings.Load(noFileDir, out loadProblem) == null && loadProblem.Contains("couldn't be read"), loadProblem);
    Check("the Works names: BaseWorks.exe, WorksConnector.exe, the five apps with their programs, settings files and MCP names",
      Catalog.Hub.Exe == "BaseWorks.exe" && HubCore.ConnectorExe == "WorksConnector.exe" && Catalog.Apps.Length == 5
      && string.Join(",", Array.ConvertAll(Catalog.Apps, a => a.Exe + ":" + (a.SettingsFile ?? a.InstalledMarker) + ":" + (a.McpName ?? "-") + ":" + a.Code))
         == "ClipWorks.exe:install.json:clipworks:Cl,RoadWorks.exe:RoadWorks.settings.json:roadworks:Ro,VoxWorks.exe:VoxWorks.settings.json:voxworks:Vo,CapWorks.exe:CapWorks.settings.json:-:Ca,LeafWorks.exe:LeafWorks.settings.json:leafworks:Le");

    Console.WriteLine("-- talking to GitHub");
    Check("an address without https is refused, except on this PC", ReleaseClient.UrlProblem("http://example.com") != null && ReleaseClient.UrlProblem("https://api.github.com") == null
      && ReleaseClient.UrlProblem(server.Url) == null && ReleaseClient.UrlProblem("not a url") != null && ReleaseClient.UrlProblem("file:///C:/x") != null);
    Check("each app's release is asked for in its own repo with GitHub's REST API", core.GitHub.LatestUrl(cut) == server.Url + "/repos/TheRealCongo/ClipWorks/releases/latest"
      && new ReleaseClient(ReleaseClient.DefaultApi, "1.1.0").LatestUrl(Catalog.Hub) == "https://api.github.com/repos/TheRealCongo/BaseWorks/releases/latest");
    Check("an app with no release reads as not published (404)", core.GitHub.Check(vox).State == ReleaseState.NotPublished);
    server.PublishEmpty(leaf, "0.0.1");
    Check("a release without the app's zip reads as not published", core.GitHub.Check(leaf).State == ReleaseState.NotPublished);
    server.Remove(leaf);
    server.PublishStandIn(standins, cut, "0.1.4", 2);
    server.PublishStandIn(standins, road, "2.1.0", 2);
    var r = core.GitHub.Check(cut);
    Check("a published release is offered with its version (the tag without its v), size, SHA-256 (from ClipWorks.zip.sha256) and download",
      r.State == ReleaseState.Available && r.Version == "0.1.4" && r.Size > 2000000 && r.Sha256 == ShaOf(File.ReadAllBytes(server.ZipPath(cut)))
      && r.ZipUrl == server.Url + "/download/ClipWorks/ClipWorks.zip", r.State + " " + r.Version + " " + r.Message);
    int notModified = server.NotModified;
    var firstAnswer = core.GitHub.Check(cut);
    Check("asked again, GitHub's unchanged answer (304, which its limit doesn't count) gives the same release", server.NotModified == notModified + 1 && firstAnswer.Version == "0.1.4" && firstAnswer.Sha256 == r.Sha256);
    lock (server.Agents) Check("every request names BaseWorks and its version (GitHub needs a User-Agent)", server.Agents.Count > 0 && server.Agents.TrueForAll(a => a == "BaseWorks/0.1.0"), string.Join(", ", server.Agents));
    Check("the hex check behind it", Sha.IsHex(r.Sha256) && !Sha.IsHex(r.Sha256.ToUpperInvariant()) && !Sha.IsHex("") && !Sha.IsHex(null) && !Sha.IsHex(r.Sha256 + "0"));

    Console.WriteLine("-- choosing folders");
    Check("a first start has no folders chosen", !core.FoldersChosen && core.FirstRun);
    Check("the apps default to Works AppData in the user's folder", core.Root == Path.Combine(settings.DataRoot, "Works AppData"), core.Root);
    Check("the work defaults to Works in Documents", core.SuiteFolder == Path.Combine(settings.DataRoot, "Documents", "Works"), core.SuiteFolder);
    Check("a picked folder gets the Works name unless it has it", HubCore.Named(@"D:\Work", "Works") == @"D:\Work\Works"
      && HubCore.Named(@"D:\Work\Works\", "Works") == @"D:\Work\Works" && HubCore.Named(@"D:\", "Works AppData") == @"D:\Works AppData");
    bool blocked = false;
    try { core.Install(cut, r, quiet, never); } catch (HubException) { blocked = true; }
    Check("nothing installs until the folders are chosen", blocked && !core.IsInstalled(cut));
    string suite = Path.Combine(work, "user", "My work", "Works"), apps = Path.Combine(work, "user", "Programs", "Works AppData");
    bool nested = false;
    try { core.ChooseFolders(suite, Path.Combine(suite, "Apps")); } catch (HubException) { nested = true; }
    Check("the apps can't go inside the work folder", nested && !core.FoldersChosen);
    core.ChooseFolders(suite, apps);
    Check("choosing makes Works with a folder for each app, and the apps folder",
      Array.TrueForAll(new[] { "ClipWorks", "RoadWorks", "VoxWorks", "LeafWorks", "CapWorks" }, n => Directory.Exists(Path.Combine(suite, n))) && Directory.Exists(apps));
    var saved = ReadJson(settings.FilePath);
    Check("the choice is saved in BaseWorks.settings.json, keeping its other fields", saved != null && Json.Str(saved, "SuiteFolder") == suite && Json.Str(saved, "AppsFolder") == apps && Json.Str(saved, "GitHubApi") == server.Url);
    var reloaded = HubSettings.Load(Path.GetDirectoryName(settings.FilePath), out loadProblem);
    Check("the next start reads the choice back", reloaded != null && reloaded.SuiteFolder == suite && reloaded.AppsFolder == apps, loadProblem);

    Console.WriteLine("-- what's new");
    string notesText = "# Changelog\n<!-- a note for whoever writes it -->\n## 0.2.0\n- New thing\n  carried on\n- Second\n\n## 0.1.0\n- First\n";
    var since = Changelog.Since(notesText, "0.1.0", "0.2.0");
    Check("after an update, only the newer version's notes", since.Count == 1 && since[0].Version == "0.2.0" && since[0].Lines.Count == 2 && since[0].Lines[0] == "New thing carried on");
    Check("with nothing seen yet, only the running version's notes", Changelog.Since(notesText, null, "0.2.0").Count == 1);
    Check("the note for writers never shows", !Changelog.Parse(notesText).Exists(delegate(Changelog.Section s) { return s.Lines.Exists(delegate(string l) { return l.Contains("note"); }); }));
    Check("the changelog built into the program reads", Changelog.Parse(Changelog.BuiltIn()).Exists(delegate(Changelog.Section s) { return s.Lines.Count > 0; }));
    string welcomeText = "# Welcome\n<!-- a note for whoever writes it -->\n## One\nFirst line\nsecond line\n\n## Two\n- Text\n";
    var tour = Welcome.Parse(welcomeText);
    Check("the welcome tour has a step per section, its lines joined, the writers' note hidden", tour.Count == 2 && tour[0].Title == "One" && tour[0].Text == "First line second line" && tour[1].Text == "- Text");
    Check("the welcome tour built into the program reads", Welcome.Parse(Welcome.BuiltIn()).Count >= 3 && Welcome.Parse(Welcome.BuiltIn()).TrueForAll(delegate(Welcome.Step s) { return s.Text.Length > 0; }));
    Check("a first start shows no changelog and records nothing for it", core.TakeWhatsNew(notesText) == null && settings.SeenVersion == null);
    var welcome = core.TakeWelcome(welcomeText);
    Check("a first start has the welcome tour instead, and records the version", welcome != null && welcome.Count == 2 && Json.Str(ReadJson(settings.FilePath), "SeenVersion") == "0.1.0");
    Check("the tour shows once", core.TakeWelcome(welcomeText) == null && core.TakeWhatsNew(notesText) == null);
    var updated = new HubCore(settings, core.HubExe, "0.2.0");
    Check("after an update there's no tour", updated.TakeWelcome(welcomeText) == null);
    var whatsNew = updated.TakeWhatsNew(notesText);
    Check("the first start after an update has the new notes", whatsNew != null && whatsNew.Count == 1 && whatsNew[0].Version == "0.2.0");
    Check("and never again", updated.TakeWhatsNew(notesText) == null && Json.Str(ReadJson(settings.FilePath), "SeenVersion") == "0.2.0");

    Console.WriteLine("-- ClipWorks' AI models");
    AiModel whisper = Array.Find(StudioModels.All, m => m.Key == "whisper"), sam = Array.Find(StudioModels.All, m => m.Key == "sam"),
            esrgan = Array.Find(StudioModels.All, m => m.Key == "esrgan"), clip = Array.Find(StudioModels.All, m => m.Key == "clip");
    Check("the model list is ClipWorks': 10 models, every need known, every file named with an https source",
      StudioModels.All.Length == 10 && Array.TrueForAll(StudioModels.All, m => StudioModels.Needs.ContainsKey(m.Need) && m.Files.Length > 0 && Array.TrueForAll(m.Files, f => f.Length == 3 && f[0].Length > 0 && f[1].StartsWith("https://") && System.Text.RegularExpressions.Regex.IsMatch(f[2], "^[0-9a-f]{64}$"))));
    var strong = new Hardware { Gpu = "ok", Card = "Test GPU", RamGB = 16 };
    Check("a real graphics card and 16 GB can run every model", Array.TrueForAll(StudioModels.All, m => StudioModels.WhyNot(m, strong) == ""));
    var noWebGpu = new Hardware { Gpu = "none", Card = "Old GPU", RamGB = 16 };
    Check("without WebGPU the graphics-card models can't be picked and say why; the processor ones can",
      StudioModels.WhyNot(sam, noWebGpu).Contains("WebGPU") && StudioModels.WhyNot(clip, noWebGpu) != "" && StudioModels.WhyNot(whisper, noWebGpu) == "");
    Check("software graphics says so", StudioModels.WhyNot(sam, new Hardware { Gpu = "software", RamGB = 16 }).Contains("software graphics"));
    var small = new Hardware { Gpu = "ok", Card = "Test GPU", RamGB = 5.9 };
    Check("5.9 GB runs the 4 GB models but not the 8 GB ones (three quarters counts, as in ClipWorks)",
      StudioModels.WhyNot(whisper, small) == "" && StudioModels.WhyNot(sam, small).Contains("8 GB") && StudioModels.WhyNot(whisper, new Hardware { Gpu = "ok", RamGB = 2.9 }) != "");
    var here = Hardware.Check();
    Check("this PC's check reads its memory and its graphics", here.RamGB > 0 && (here.Gpu == "ok" || here.Gpu == "software" || here.Gpu == "none"), here.Summary());
    string modelsDir = core.StudioModelsDir;
    Check("a test copy keeps ClipWorks' models in its own data folder", modelsDir.StartsWith(settings.DataRoot, StringComparison.OrdinalIgnoreCase) && modelsDir.EndsWith(@"AppData\ClipWorks\models"), modelsDir);
    Action<string, long, long> noProgress = delegate { };
    var failedModels = core.DownloadStudioModels(new List<AiModel> { whisper, esrgan }, noProgress, delegate { return false; });
    Check("the ticked models download whole into ClipWorks' models folder", failedModels.Count == 0 && StudioModels.Here(whisper, modelsDir) && StudioModels.Here(esrgan, modelsDir) && Directory.GetFiles(modelsDir, "*.part").Length == 0);
    var stamp = File.GetLastWriteTimeUtc(Path.Combine(modelsDir, whisper.Files[0][0]));
    core.DownloadStudioModels(new List<AiModel> { whisper }, noProgress, delegate { return false; });
    Check("a model already there isn't downloaded again", File.GetLastWriteTimeUtc(Path.Combine(modelsDir, whisper.Files[0][0])) == stamp);
    bool stopped = false;
    try { core.DownloadStudioModels(new List<AiModel> { clip }, noProgress, delegate { return true; }); } catch (OperationCanceledException) { stopped = true; }
    Check("stopping leaves no part file and no half model", stopped && !StudioModels.Here(clip, modelsDir) && Directory.GetFiles(modelsDir, "*.part").Length == 0);
    var notFetched = StudioModels.Download(new List<AiModel> { sam, clip }, modelsDir, delegate(string url, string file) { return file.StartsWith("sam21t_") ? "http://127.0.0.1:9/nothing" : server.Url + "/models/" + file; },
      false, "test", noProgress, delegate { return false; });
    Check("a model that can't download is named, and the others still arrive", notFetched.Count == 1 && notFetched[0] == sam.Name && StudioModels.Here(clip, modelsDir) && !StudioModels.Here(sam, modelsDir));
    // The checksum check, against the local stand-in: first with a wrong hash, then with the stand-in's own.
    Func<string, string, string> asIs = delegate(string url, string file) { return url; };
    var wrong = new AiModel { Key = "fake", Name = "Fake model", Need = "transcribe", Files = new[] { new[] { "fake.bin", server.Url + "/models/fake.bin", new string('0', 64) } } };
    var rejected = StudioModels.Download(new List<AiModel> { wrong }, modelsDir, asIs, true, "test", noProgress, never);
    Check("a model file that doesn't match its checksum is thrown away and says so", rejected.Count == 1 && rejected[0] == wrong.Name + StudioModels.Changed
      && !File.Exists(Path.Combine(modelsDir, "fake.bin")) && Directory.GetFiles(modelsDir, "*.part").Length == 0, rejected.Count > 0 ? rejected[0] : "");
    string probe = Path.Combine(work, "probe");
    StudioModels.Download(new List<AiModel> { wrong }, probe, asIs, false, "test", noProgress, never);
    string actual;
    using (var fs = File.OpenRead(Path.Combine(probe, "fake.bin"))) using (var h = System.Security.Cryptography.SHA256.Create()) actual = Sha.Hex(h.ComputeHash(fs));
    var right = new AiModel { Key = "fake", Name = "Fake model", Need = "transcribe", Files = new[] { new[] { "fake.bin", server.Url + "/models/fake.bin", actual } } };
    Check("a model file that matches its checksum is kept", StudioModels.Download(new List<AiModel> { right }, modelsDir, asIs, true, "test", noProgress, never).Count == 0 && File.Exists(Path.Combine(modelsDir, "fake.bin")));
    File.Delete(Path.Combine(modelsDir, "fake.bin"));

    Console.WriteLine("-- install");
    long seen = 0;
    core.Install(cut, r, delegate(long got, long total) { seen = got; }, never);
    Check("install puts the program in place", File.Exists(core.ExePath(cut)));
    Check("install records the version", core.InstalledVersion(cut) == "0.1.4", core.InstalledVersion(cut));
    Check("download progress reaches the full size", seen == r.Size, seen + " of " + r.Size);
    Check("the download followed GitHub's redirect to its file server", server.Redirected >= 1);
    Check("the apps and shortcuts stay in the test folder", Under(core.AppDir(cut), work) && Under(core.StartMenuDir, work) && Under(core.DesktopDir, work));
    Check("the app installs in the chosen apps folder", Under(core.AppDir(cut), apps) && Under(core.WorkDir, apps));
    var lnk = Shortcuts.Read(Path.Combine(core.StartMenuDir, cut.Title + ".lnk"));
    Check("the Start menu shortcut opens ClipWorks through BaseWorks", lnk != null && lnk[0].EndsWith("BaseWorks.exe", StringComparison.OrdinalIgnoreCase) && lnk[1] == "--open clipworks"
      && core.StartMenuDir.EndsWith(@"Start Menu\BaseWorks"), lnk == null ? "missing" : lnk[0] + " " + lnk[1]);
    Check("a desktop shortcut is made too", File.Exists(Path.Combine(core.DesktopDir, cut.Title + ".lnk")));
    Check("the app installs as <Works AppData>\\ClipWorks\\ClipWorks.exe", core.ExePath(cut) == Path.Combine(apps, "ClipWorks", "ClipWorks.exe"));
    Check("ClipWorks gets no settings file of the other kind", !File.Exists(Path.Combine(core.AppDir(cut), "ClipWorks.settings.json")));
    var marker = ReadJson(Path.Combine(core.AppDir(cut), "install.json"));
    Check("ClipWorks gets the install.json its program looks for", marker != null && Json.Str(marker, "version") == "0.1.4" && Json.Str(marker, "managedBy") == "BaseWorks");
    Check("ClipWorks' install.json names its work folder in Works", marker != null && Json.Str(marker, "dataFolder") == Path.Combine(suite, "ClipWorks"));
    core.Install(road, core.GitHub.Check(road), quiet, never);
    var key = ReadJson(Path.Combine(core.AppDir(road), road.SettingsFile));
    Check("RoadWorks gets RoadWorks.settings.json, managed by BaseWorks, with no key in it", key != null && Json.Str(key, "ManagedBy") == "BaseWorks"
      && !key.ContainsKey("TeamKey") && !key.ContainsKey("TeamServer") && !key.ContainsKey("TeamMember"));
    Check("RoadWorks' settings file names its work folder in Works", key != null && Json.Str(key, "DataFolder") == Path.Combine(suite, "RoadWorks"));

    Console.WriteLine("-- Works Connector, written by BaseWorks");
    string connector = core.ConnectorPath;
    byte[] connectorBuild = HubCore.ConnectorBuild();
    Check("the connector is built into BaseWorks", connectorBuild != null && connectorBuild.Length > 10000 && connectorBuild[0] == 'M' && connectorBuild[1] == 'Z');
    Check("installing an app writes the connector beside BaseWorks' records", connector == Path.Combine(apps, "BaseWorks", "WorksConnector.exe") && SameFile(connector, connectorBuild), connector);
    marker = ReadJson(Path.Combine(core.AppDir(cut), "install.json"));
    Check("ClipWorks' install.json records connectorPath and keeps its other fields", marker != null && Json.Str(marker, "connectorPath") == connector
      && Json.Str(marker, "version") == "0.1.4" && Json.Str(marker, "managedBy") == "BaseWorks" && Json.Str(marker, "dataFolder") == Path.Combine(suite, "ClipWorks"));
    key = ReadJson(Path.Combine(core.AppDir(road), road.SettingsFile));
    Check("RoadWorks' settings file records ConnectorPath and keeps its other fields", key != null && Json.Str(key, "ConnectorPath") == connector && Json.Str(key, "ManagedBy") == "BaseWorks"
      && Json.Str(key, "DataFolder") == Path.Combine(suite, "RoadWorks"));
    var stampConnector = File.GetLastWriteTimeUtc(connector);
    Thread.Sleep(50);
    Check("a connector that matches isn't written again", core.PlaceConnector() && File.GetLastWriteTimeUtc(connector) == stampConnector);
    File.WriteAllText(connector, "an older connector");
    Check("a connector that differs is replaced", core.PlaceConnector() && SameFile(connector, connectorBuild));
    key.Remove("ConnectorPath");
    key["Extra"] = "kept";
    File.WriteAllText(Path.Combine(core.AppDir(road), road.SettingsFile), Json.Write(key));
    core.PlaceConnector();
    key = ReadJson(Path.Combine(core.AppDir(road), road.SettingsFile));
    Check("a settings file without the path gets it back, and keeps every other field", key != null && Json.Str(key, "ConnectorPath") == connector && Json.Str(key, "Extra") == "kept" && Json.Str(key, "ManagedBy") == "BaseWorks");
    // In use: an AI app is running the copy there (a stand-in program plays it), so it stays until the next try.
    File.Copy(Path.Combine(build, "FakeApp.exe"), connector, true);
    var running = Process.Start(new ProcessStartInfo(connector, "--profile \"" + Path.Combine(work, "connector-in-use") + "\" --lifetime 60") { UseShellExecute = false, CreateNoWindow = true });
    WaitUntil(delegate { return File.Exists(Path.Combine(work, "connector-in-use", "agent.json")); });
    bool placed = core.PlaceConnector();
    Check("a connector an AI app is running is kept, without an error", !placed && SameFile(connector, File.ReadAllBytes(Path.Combine(build, "FakeApp.exe"))) && !running.HasExited);
    string inUse = null;
    try { core.Install(road, core.GitHub.Check(road), quiet, never); } catch (Exception ex) { inUse = ex.Message; }
    Check("and it never holds up an app's install or update", inUse == null && core.InstalledVersion(road) == "2.1.0" && !running.HasExited, inUse);
    running.Kill();
    running.WaitForExit(5000);
    running.Dispose();
    Check("and replaced the next time, once it's free", core.PlaceConnector() && SameFile(connector, connectorBuild));
    Check("no temporary files are left beside it", Directory.GetFiles(core.WorkDir, "*.tmp").Length == 0);

    Console.WriteLine("-- open");
    var p = core.Open(cut, "--quiet");
    Check("opening starts the installed version", WaitForTitle(p, "ClipWorks 0.1.4"), Title(p));
    Check("BaseWorks sees ClipWorks running", core.IsRunning(cut));
    var pp = core.Open(road, "--quiet");
    Check("RoadWorks opens", WaitForTitle(pp, "RoadWorks 2.1.0"), Title(pp));
    Check("RoadWorks closes when BaseWorks asks", core.CloseRunning(road, 10000));

    Console.WriteLine("-- update");
    string notes = Path.Combine(core.AppDir(cut), "user-notes.txt");
    File.WriteAllText(notes, "keep me");
    Check("BaseWorks keeps the list of files each build shipped", File.Exists(core.ShippedList(cut)) && Array.IndexOf(File.ReadAllLines(core.ShippedList(cut)), "standin.json") >= 0);
    string dropped = Path.Combine(core.AppDir(cut), "old-shipped.txt");   // as if 0.1.4 shipped it and 0.1.5 doesn't
    File.WriteAllText(dropped, "0.1.4 only");
    File.AppendAllText(core.ShippedList(cut), "old-shipped.txt" + Environment.NewLine);
    server.PublishStandIn(standins, cut, "0.1.5", 2);
    var r2 = core.GitHub.Check(cut);
    Check("the new version is offered as an update", core.UpdateReady(cut, r2), r2.Version);
    bool refused = false;
    try { core.Install(cut, r2, quiet, never); } catch (HubException) { refused = true; }
    Check("an update waits while the app is open", refused && core.InstalledVersion(cut) == "0.1.4");
    Check("BaseWorks can ask the app to close", core.CloseRunning(cut, 15000));
    core.Install(cut, r2, quiet, never);
    var meta = ReadJson(Path.Combine(core.AppDir(cut), "standin.json"));
    Check("the update installs the new version", core.InstalledVersion(cut) == "0.1.5" && Json.Str(meta, "version") == "0.1.5");
    Check("files the app made survive the update", File.Exists(notes) && File.ReadAllText(notes) == "keep me");
    Check("a file the old build shipped and the new one dropped doesn't come back", !File.Exists(dropped));
    Check("no update is offered once it's installed", !core.UpdateReady(cut, core.GitHub.Check(cut)));
    var p2 = core.Open(cut, "--quiet");
    Check("the updated version opens", WaitForTitle(p2, "ClipWorks 0.1.5"), Title(p2));
    Check("ClipWorks closes when BaseWorks asks", core.CloseRunning(cut, 10000));
    // AI bridges: RoadWorks' own program running roadworks-mcp.cjs, with no window. One from the app's folder, and one of
    // the same program and script outside it, which isn't the app's.
    var bridge = StartBridge(core.ExePath(road), Path.Combine(core.AppDir(road), "resources", "mcp", "roadworks-mcp.cjs"));
    string elsewhere = Path.Combine(work, "elsewhere", road.Exe);
    Directory.CreateDirectory(Path.GetDirectoryName(elsewhere));
    File.Copy(Path.Combine(standins, road.Exe), elsewhere);
    var stranger = StartBridge(elsewhere, "roadworks-mcp.cjs");
    Check("an AI bridge running from the app's folder is found, and doesn't count as the app being open (no close question)",
      WaitUntil(delegate { return core.BridgeCount(road) == 1; }) && !core.IsRunning(road) && !bridge.HasExited);
    server.PublishStandIn(standins, road, "2.1.1", 1);
    core.Install(road, core.GitHub.Check(road), quiet, never);
    var key2 = ReadJson(Path.Combine(core.AppDir(road), road.SettingsFile));
    Check("RoadWorks' settings file keeps its other fields through an update", key2 != null && Json.Str(key2, "Extra") == "kept" && Json.Str(key2, "ManagedBy") == "BaseWorks" && core.InstalledVersion(road) == "2.1.1");
    Check("the update ended the app's AI bridge itself", bridge.WaitForExit(5000) && core.BridgeCount(road) == 0);
    Check("the same program and script outside the app's folder is left alone", !stranger.HasExited);
    End(stranger); bridge.Dispose();

    Console.WriteLine("-- closing an app that hides to the tray");
    var tray = core.Open(road, "--quiet --tray");
    Check("RoadWorks opens with close-to-tray on", WaitForTitle(tray, "RoadWorks 2.1.1"), Title(tray));
    var trayBridge = StartBridge(core.ExePath(road), Path.Combine(core.AppDir(road), "roadworks-mcp.cjs"));
    WaitUntil(delegate { return core.BridgeCount(road) == 1; });
    string quitMark = Path.Combine(core.AppDir(road), "quit-by-request.txt");
    var closing = Stopwatch.StartNew();
    bool trayClosed = core.CloseRunning(road, 20000);
    Check("asked to close, it hides; BaseWorks then runs RoadWorks --quit, and it saves and quits (never forced)", trayClosed && tray.WaitForExit(5000) && tray.ExitCode == 0
      && File.Exists(quitMark) && !core.IsRunning(road), closing.Elapsed.TotalSeconds.ToString("0.0") + " s, " + Title(tray));
    Check("closing for an update ends the AI bridge too", trayBridge.WaitForExit(5000));
    tray.Dispose(); trayBridge.Dispose(); File.Delete(quitMark);
    var stuck = core.Open(cut, "--quiet --tray");
    WaitForTitle(stuck, "ClipWorks");
    Check("ClipWorks has no --quit: a copy that only hides is never forced closed, and BaseWorks says it didn't close",
      !core.CloseRunning(cut, 6000) && !stuck.HasExited && !File.Exists(Path.Combine(core.AppDir(cut), "quit-by-request.txt")), Title(stuck));
    End(stuck);

    Console.WriteLine("-- shortcut launches (--open)");
    server.PublishStandIn(standins, cut, "0.1.6", 1);
    Check("with an update waiting, a shortcut shows BaseWorks instead of opening the app", !core.QuickOpen(cut, "--quiet") && !core.IsRunning(cut));
    Check("with no update waiting, a shortcut opens the app at once", core.QuickOpen(road, "--quiet") && WaitUntil(delegate { return core.IsRunning(road); }));
    Check("an app opened a moment ago still closes when BaseWorks asks", core.CloseRunning(road, 10000));

    Console.WriteLine("-- the real BaseWorks program");
    var log = new List<string>();
    server.Log += delegate(string line) { lock (log) log.Add(line); };
    string realDir = Path.Combine(work, "real-hub"), realExe = Path.Combine(realDir, "BaseWorks.exe");
    Directory.CreateDirectory(realDir);
    File.Copy(Path.Combine(build, "BaseWorks.exe"), realExe);
    File.WriteAllText(Path.Combine(realDir, HubSettings.FileName), Json.Write(new Dictionary<string, object> {
      { "GitHubApi", server.Url }, { "DataRoot", settings.DataRoot }, { "SuiteFolder", suite }, { "AppsFolder", apps } }));
    File.Delete(connector);
    using (var quick = Process.Start(new ProcessStartInfo(realExe, "--open roadworks") { UseShellExecute = false, WorkingDirectory = realDir })) {
      bool exited = quick.WaitForExit(15000);
      Check("BaseWorks.exe --open opens an up-to-date app and exits", exited && quick.ExitCode == 0 && WaitUntil(delegate { return core.IsRunning(road); }));
      int asked;
      lock (log) asked = log.FindIndex(l => l.Contains("/BaseWorks/releases/latest"));
      Check("with no newer BaseWorks, only the app opens: BaseWorks is asked about after the app, and no window shows",
        exited && asked > 0 && log.FindIndex(l => l.Contains("/RoadWorks/releases/latest")) < asked, string.Join(" | ", log));
    }
    Check("BaseWorks writes the connector when it starts", SameFile(connector, connectorBuild));
    Check("that copy of RoadWorks closes when BaseWorks asks", core.CloseRunning(road, 10000));
    lock (log) log.Clear();
    using (var win = Process.Start(new ProcessStartInfo(realExe, "--open clipworks") { UseShellExecute = false, WorkingDirectory = realDir })) {
      Check("with an update waiting, BaseWorks.exe --open shows the BaseWorks window instead", WaitForTitle(win, "BaseWorks") && !core.IsRunning(cut), Title(win));
      Check("the window asks GitHub about every app and BaseWorks", WaitUntil(delegate { lock (log) return log.Exists(l => l.Contains("/BaseWorks/releases/latest")) && log.Exists(l => l.Contains("/CapWorks/releases/latest")); }));
      win.CloseMainWindow();
      Check("the BaseWorks window closes", win.WaitForExit(10000));
    }

    // A newer BaseWorks on GitHub: this build, published as 99.0.0.
    server.PublishHub(realExe);
    server.SetVersion(Catalog.Hub, "99.0.0");
    using (var shortcut = Process.Start(new ProcessStartInfo(realExe, "--open roadworks") { UseShellExecute = false, WorkingDirectory = realDir })) {
      bool shown = WaitForTitle(shortcut, "BaseWorks");
      Check("with a newer BaseWorks waiting, a shortcut opens the app at once, then the BaseWorks window with the update", shown && core.IsRunning(road), Title(shortcut));
      shortcut.CloseMainWindow();
      Check("that window closes", shortcut.WaitForExit(10000));
    }
    Check("that copy of RoadWorks closes when BaseWorks asks", core.CloseRunning(road, 10000));
    var newer = new HubCore(settings, realExe, FileVersionInfo.GetVersionInfo(realExe).ProductVersion).SuiteUpdate();
    Check("the update that window shows is the newer BaseWorks", newer != null && newer.Version == "99.0.0");
    using (var form = new HubForm(core, null, "roadworks", false) { UiScale = 1f, HubRelease = newer }) {
      foreach (var a in Catalog.Apps) form.Releases[a.Id] = core.GitHub.Check(a);
      form.LastCheck = DateTime.Now;
      Render(form, renders, "12-shortcut-baseworks-update");
    }
    lock (log) log.Clear();
    using (var already = Process.Start(new ProcessStartInfo(realExe, "") { UseShellExecute = false, WorkingDirectory = realDir })) {
      WaitForTitle(already, "BaseWorks");
      WaitUntil(delegate { lock (log) return log.Exists(l => l.Contains("/BaseWorks/releases/latest")); });
      Thread.Sleep(1000);   // its first check is in; a check already under way would show the update by itself
      lock (log) log.Clear();
      bool handed;
      using (var shortcut = Process.Start(new ProcessStartInfo(realExe, "--open roadworks") { UseShellExecute = false, WorkingDirectory = realDir }))
        handed = shortcut.WaitForExit(15000) && shortcut.ExitCode == 0;
      Check("with a BaseWorks window already open, a shortcut opens the app and hands the update to that window, which checks again; no second window",
        handed && core.IsRunning(road) && WaitUntil(delegate { lock (log) return log.Exists(l => l.Contains("/CapWorks/releases/latest")); }) && !already.HasExited
        && Array.FindAll(Process.GetProcessesByName("BaseWorks"), q => { using (q) { try { return Under(q.MainModule.FileName, realDir); } catch (Exception) { return false; } } }).Length == 1,
        string.Join(" | ", log));
      already.CloseMainWindow();
      Check("the open window closes", already.WaitForExit(10000));
    }
    Check("that copy of RoadWorks closes when BaseWorks asks", core.CloseRunning(road, 10000));
    server.Stop();
    using (var offline = Process.Start(new ProcessStartInfo(realExe, "--open roadworks") { UseShellExecute = false, WorkingDirectory = realDir })) {
      Check("with GitHub unreachable, a shortcut opens the app and nothing else happens", offline.WaitForExit(15000) && offline.ExitCode == 0
        && WaitUntil(delegate { return core.IsRunning(road); }));
    }
    server.Start();
    Check("that copy of RoadWorks closes when BaseWorks asks", core.CloseRunning(road, 10000));
    server.Remove(Catalog.Hub);

    Console.WriteLine("-- things going wrong");
    server.Damaged = true;
    string msg = null;
    try { core.Install(cut, core.GitHub.Check(cut), quiet, never); } catch (HubException ex) { msg = ex.Message; }
    server.Damaged = false;
    Check("a damaged download is refused", msg != null && msg.Contains("damaged"), msg);
    Check("a damaged download changes nothing", core.InstalledVersion(cut) == "0.1.5" && File.Exists(core.ExePath(cut)) && !Directory.Exists(core.AppDir(cut) + ".new"));
    // The line breaks part way through a download (the server drops each answer after a third of the file): BaseWorks
    // asks for the rest each time and the build arrives whole. (Downloaded, not installed: the tests below need 0.1.5 in place.)
    core.GitHub.RetryWait = 0;
    var breakingRelease = core.GitHub.Check(cut);
    string breakingZip = Path.Combine(work, "breaking.zip"), breakingSha = null;
    server.Breaking = true;
    int resumedBefore = server.Resumed;
    msg = null;
    try { breakingSha = core.GitHub.Download(breakingRelease, breakingZip, quiet, never); } catch (HubException ex) { msg = ex.Message; }
    server.Breaking = false;
    Check("a download whose line keeps breaking resumes where it stopped each time and arrives whole", msg == null && server.Resumed - resumedBefore >= 2
      && breakingSha == breakingRelease.Sha256, msg ?? (server.Resumed - resumedBefore) + " resumed answers, hash " + breakingSha);
    // The same with exact answers from a plain socket server: a body that stops early (the connection closes cleanly after
    // 400000 of the 1000000 bytes announced), then whatever the server says to the request for the rest.
    var full = new byte[1000000];
    new Random(3).NextBytes(full);
    var rebuilt = new byte[800000];
    new Random(4).NextBytes(rebuilt);
    string fullSha = ShaOf(full), etag = "\"build-a\"", partZip = Path.Combine(work, "part.zip"), partMsg;
    var heads = new List<string>();
    string sha = Fetch(new List<Canned> { Whole(full, etag, 400000), Rest(full, 400000, etag) }, partZip, heads, out partMsg);
    Check("a download that stops early asks for the rest of the same build (Range from where it stopped, If-Range with its ETag) and joins it into the right file",
      sha == fullSha && SameFile(partZip, full) && heads.Count == 2 && heads[1].Contains("\r\nRange: bytes=400000-\r\n") && heads[1].Contains("\r\nIf-Range: " + etag + "\r\n"),
      partMsg ?? heads.Count + " requests; second: " + (heads.Count > 1 ? heads[1].Replace("\r\n", " | ") : "none"));
    sha = Fetch(new List<Canned> { Whole(full, etag, 400000), Whole(rebuilt, "\"build-b\"", rebuilt.Length) }, partZip, heads, out partMsg);
    Check("when a new build was published in between (the server sends the whole file, 200), the download starts over and is that build alone",
      sha == ShaOf(rebuilt) && SameFile(partZip, rebuilt), partMsg ?? "hash " + sha);
    sha = Fetch(new List<Canned> { Whole(full, etag, 400000), Rest(full, 0, etag), Whole(full, etag, full.Length) }, partZip, heads, out partMsg);
    Check("an answer for the wrong part of the file is thrown away and the download starts over", sha == fullSha && SameFile(partZip, full) && heads.Count == 3,
      partMsg ?? heads.Count + " requests");
    var sameStop = new List<Canned>();
    for (int i = 0; i <= core.GitHub.Retries; i++) sameStop.Add(Whole(full, etag, 400000));   // a server that ignores Range and always stops at the same place
    sha = Fetch(sameStop, partZip, heads, out partMsg);
    Check("a download that gets no further in " + core.GitHub.Retries + " tries in a row fails as a download error naming where it stopped, before the checksum step, and leaves no partial file",
      sha == null && partMsg != null && Regex.IsMatch(partMsg, @"\b400000 of 1000000 bytes") && !partMsg.Contains("damaged") && !File.Exists(partZip) && heads.Count == core.GitHub.Retries + 1,
      (partMsg ?? "no error (a hash was returned)") + "; " + heads.Count + " requests");
    msg = null;
    try { core.Install(cut, new Release { State = ReleaseState.Available, Version = "0.1.6", Size = 1, Sha256 = "" }, quiet, never); } catch (HubException ex) { msg = ex.Message; }
    Check("a release GitHub gives no checksum for is never installed", msg != null && msg.Contains("checksum") && core.InstalledVersion(cut) == "0.1.5", msg);
    // A release without its .sha256 file, or with one that holds no SHA-256: never offered, never installed.
    server.PublishStandIn(standins, vox, "0.0.9", 1, "");
    var noSum = core.GitHub.Check(vox);
    msg = null;
    try { core.Install(vox, noSum, quiet, never); } catch (HubException ex) { msg = ex.Message; }
    Check("a release without VoxWorks.zip.sha256 is never offered or installed, and says why", noSum.State == ReleaseState.Failed && noSum.Message.Contains("VoxWorks.zip.sha256")
      && msg == noSum.Message && !core.IsInstalled(vox), noSum.State + ": " + noSum.Message);
    server.PublishStandIn(standins, vox, "0.0.9", 1, "not a checksum\n");
    var badSum = core.GitHub.Check(vox);
    Check("a .sha256 file that holds no SHA-256 counts the same", badSum.State == ReleaseState.Failed && badSum.Message.Contains("doesn't hold a SHA-256"), badSum.Message);
    server.Remove(vox);
    // GitHub's limit for a PC without an account: 403 with no checks left, or 429.
    server.Limit = "403";
    var limited = core.GitHub.Check(road);
    server.Limit = "429";
    var limited2 = core.GitHub.Check(road);
    server.Limit = null;
    msg = null;
    try { core.Install(road, limited, quiet, never); } catch (HubException ex) { msg = ex.Message; }
    Check("GitHub's rate limit (403 with no checks left, or 429) is said plainly, with when it lifts, and nothing is installed",
      limited.State == ReleaseState.Failed && limited.Message.Contains("limit") && limited.Message.Contains("until ") && limited2.State == ReleaseState.Failed && limited2.Message.Contains("limit")
      && msg == limited.Message && core.InstalledVersion(road) == "2.1.1", limited.Message + " / " + limited2.Message);
    server.RedirectToHttp = true;
    msg = null;
    try { core.GitHub.Download(core.GitHub.Check(cut), Path.Combine(work, "redirected.zip"), quiet, never); } catch (HubException ex) { msg = ex.Message; }
    server.RedirectToHttp = false;
    Check("a download sent on to a plain http address elsewhere is refused before anything is asked of it, and leaves no file",
      msg != null && msg.Contains("plain http") && !File.Exists(Path.Combine(work, "redirected.zip")), msg);
    var plain = new ReleaseClient("http://example.com", "test").Check(cut);
    Check("a release source on plain http elsewhere is never asked", plain.State == ReleaseState.Failed && plain.Message.Contains("plain http"), plain.Message);
    bool cancelled = false;
    try { core.Install(cut, core.GitHub.Check(cut), quiet, delegate { return true; }); } catch (OperationCanceledException) { cancelled = true; }
    Check("a cancelled download changes nothing", cancelled && core.InstalledVersion(cut) == "0.1.5");
    server.Stop();
    Check("an unreachable GitHub is reported as offline", core.GitHub.Check(cut).State == ReleaseState.Offline);
    Check("installed apps still open while GitHub is unreachable", core.QuickOpen(cut, "--quiet") && WaitUntil(delegate { return core.IsRunning(cut); }));
    Check("ClipWorks closes when BaseWorks asks", core.CloseRunning(cut, 10000));
    using (var retrying = new HubForm(core, null, "clipworks", false)) {
      var waits = new List<string>();
      for (int i = 0; i < 4; i++) { CheckGitHub(retrying, core); waits.Add(DueAfter(retrying)); }
      Check("while GitHub can't be reached, the window checks again after 2, 5 and 10 minutes, then every 30",
        string.Join(",", waits) == "2,5,10,30" && retrying.HubRelease.State == ReleaseState.Offline && retrying.ConnectionText == "GitHub unreachable", string.Join(",", waits));
      server.Start();
      CheckGitHub(retrying, core);
      Check("once it answers again, BaseWorks' own check is answered, the footer says connected, and checks go back to every 30 minutes",
        retrying.HubRelease.State != ReleaseState.Offline && retrying.ConnectionText == "GitHub connected" && DueAfter(retrying) == "30",
        retrying.HubRelease.State + ", " + retrying.ConnectionText + ", next after " + DueAfter(retrying));
      // The apps answer but the answer for BaseWorks itself fails: the footer says why, and the check is tried again after 2 minutes.
      var hubFailed = new Dictionary<string, Release>();
      foreach (var a in Catalog.Apps) hubFailed[a.Id] = core.GitHub.Check(a);
      retrying.Record(hubFailed, new Release { State = ReleaseState.Failed, Message = "GitHub answered 502." });
      Check("when only BaseWorks' own check fails, the footer says why and it's tried again after 2 minutes", DueAfter(retrying) == "2" && retrying.ConnectionText == "GitHub answered 502.",
        DueAfter(retrying) + ", " + retrying.ConnectionText);
      retrying.Record(hubFailed, core.GitHub.Check(Catalog.Hub));
      Check("and once BaseWorks' own check answers again, checks go back to every 30 minutes", DueAfter(retrying) == "30" && retrying.ConnectionText == "GitHub connected",
        DueAfter(retrying) + ", " + retrying.ConnectionText);
    }

    Console.WriteLine("-- Coming soon, then a first release");
    Check("VoxWorks can't be installed before its first release", core.GitHub.Check(vox).State == ReleaseState.NotPublished);
    Check("LeafWorks is Coming soon until its first release", core.GitHub.Check(leaf).State == ReleaseState.NotPublished && !core.IsInstalled(leaf));
    Check("CapWorks is Coming soon until its first release", core.GitHub.Check(cap).State == ReleaseState.NotPublished && !core.IsInstalled(cap));
    // Its first release: CapWorks.settings.json with its work folder, and the user's own fields there (its hotkey) kept.
    server.PublishStandIn(standins, cap, "0.3.0", 1);
    core.Install(cap, core.GitHub.Check(cap), quiet, never);
    string capFile = Path.Combine(core.AppDir(cap), "CapWorks.settings.json");
    var rk = ReadJson(capFile);
    Check("CapWorks installs with its work folder in CapWorks.settings.json, managed by BaseWorks", rk != null && Json.Str(rk, "DataFolder") == Path.Combine(suite, "CapWorks")
      && Json.Str(rk, "ManagedBy") == "BaseWorks" && rk.Count == 2, rk == null ? "missing" : Json.Write(rk));
    rk["Hotkey"] = "Ctrl+Alt+F9";
    File.WriteAllText(capFile, Json.Write(rk));
    server.PublishStandIn(standins, cap, "0.3.1", 1);
    core.Install(cap, core.GitHub.Check(cap), quiet, never);
    rk = ReadJson(capFile);
    Check("and an update keeps the hotkey the user put there", rk != null && Json.Str(rk, "Hotkey") == "Ctrl+Alt+F9" && Json.Str(rk, "DataFolder") == Path.Combine(suite, "CapWorks") && core.InstalledVersion(cap) == "0.3.1");
    core.Uninstall(cap);
    server.Remove(cap);   // back to Coming soon for the window's pictures
    server.PublishStandIn(standins, vox, "0.1.0", 1);
    var rs = core.GitHub.Check(vox);
    Check("VoxWorks becomes installable once its first release is published", rs.State == ReleaseState.Available && rs.Version == "0.1.0");
    core.Install(vox, rs, quiet, never);
    var sf = ReadJson(Path.Combine(core.AppDir(vox), vox.SettingsFile));
    Check("VoxWorks' settings file is VoxWorks.settings.json, names its work folder and carries no key", vox.SettingsFile == "VoxWorks.settings.json" && sf != null
      && Json.Str(sf, "DataFolder") == Path.Combine(suite, "VoxWorks") && Json.Str(sf, "ManagedBy") == "BaseWorks" && !sf.ContainsKey("TeamKey") && !sf.ContainsKey("TeamServer"));
    Check("VoxWorks' settings file records ConnectorPath and SuitePath (BaseWorks.exe)", sf != null && Json.Str(sf, "ConnectorPath") == connector && Json.Str(sf, "SuitePath") == core.HubExe);
    var ps = core.Open(vox, "--quiet");
    Check("VoxWorks installs and opens", WaitForTitle(ps, "VoxWorks 0.1.0"), Title(ps));
    string voxWork = Path.Combine(suite, "VoxWorks", "simulated-work.txt");
    Check("the app saves its work in its Works folder", WaitUntil(delegate { return File.Exists(voxWork); }));
    Check("VoxWorks closes when BaseWorks asks", core.CloseRunning(vox, 10000));

    Console.WriteLine("-- uninstall");
    var voxBridge = StartBridge(core.ExePath(vox), Path.Combine(core.AppDir(vox), "voxworks-mcp.cjs"));
    WaitUntil(delegate { return core.BridgeCount(vox) == 1; });
    core.Uninstall(vox);
    Check("uninstall ends the app's AI bridge itself", voxBridge.WaitForExit(5000));
    voxBridge.Dispose();
    Check("uninstall removes the folder", !Directory.Exists(core.AppDir(vox)));
    Check("uninstall leaves the user's work in Works", File.Exists(voxWork));
    Check("uninstall removes the shortcuts", !File.Exists(Path.Combine(core.StartMenuDir, vox.Title + ".lnk")) && !File.Exists(Path.Combine(core.DesktopDir, vox.Title + ".lnk")));
    Check("uninstall forgets the version", core.InstalledVersion(vox) == null);
    var again = new HubCore(settings, core.HubExe, "0.1.0");
    Check("a new BaseWorks window remembers what's installed", again.InstalledVersion(cut) == "0.1.5" && again.InstalledVersion(road) == "2.1.1" && again.InstalledVersion(vox) == null);

    Console.WriteLine("-- BaseWorks updating itself");
    string hubDir = Path.Combine(work, "user-hub"), hubExe = Path.Combine(hubDir, "BaseWorks.exe"), hubSettings = Path.Combine(hubDir, HubSettings.FileName);
    Directory.CreateDirectory(hubDir);
    File.Copy(Path.Combine(standins, cut.Exe), hubExe);   // a running program stands in for the old BaseWorks
    File.WriteAllText(hubSettings, "{\"SeenVersion\":\"keep\"}");
    var oldHub = Process.Start(new ProcessStartInfo(hubExe, "--quiet") { UseShellExecute = false, WorkingDirectory = hubDir });
    WaitForTitle(oldHub, "(simulated)");
    string hubVersion = server.PublishHub(Path.Combine(build, "BaseWorks.exe"));
    var rh = core.GitHub.Check(Catalog.Hub);
    Check("BaseWorks' own release is on GitHub, as BaseWorks.zip", rh.State == ReleaseState.Available && rh.Version == hubVersion && rh.ZipUrl.EndsWith("/BaseWorks/BaseWorks.zip"), rh.Version);
    HubCore.ApplyHubUpdate(core.DownloadHubUpdate(rh, quiet, never), hubDir);
    Check("the update replaces the program while it's running, and brings WorksConnector.exe beside it", FileVersionInfo.GetVersionInfo(hubExe).ProductVersion == hubVersion && File.Exists(hubExe + ".old")
      && File.Exists(Path.Combine(hubDir, "WorksConnector.exe")));
    Check("the update keeps the settings file", File.ReadAllText(hubSettings) == "{\"SeenVersion\":\"keep\"}");
    oldHub.CloseMainWindow();
    oldHub.WaitForExit(10000);
    HubCore.CleanUpAfterHubUpdate(hubDir);
    Check("the old program file is removed on the next start", !File.Exists(hubExe + ".old"));
    // The copy fails half way through the new program (a range of the downloaded file can't be read): BaseWorks must still start.
    string failHub = Path.Combine(work, "user-hub-fails"), failExe = Path.Combine(failHub, "BaseWorks.exe"), failContent = Path.Combine(work, "hub-update-fails");
    Directory.CreateDirectory(failHub); Directory.CreateDirectory(failContent);
    File.Copy(Path.Combine(standins, cut.Exe), failExe);
    byte[] failOld = File.ReadAllBytes(failExe), failNew = new byte[8 << 20];
    new Random(7).NextBytes(failNew);
    File.WriteAllBytes(Path.Combine(failContent, "BaseWorks.exe"), failNew);
    string failMsg = null;
    using (var locked = new FileStream(Path.Combine(failContent, "BaseWorks.exe"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) {
      locked.Lock(4 << 20, 1 << 20);
      try { HubCore.ApplyHubUpdate(failContent, failHub); } catch (Exception ex) { failMsg = ex.Message; }
      locked.Unlock(4 << 20, 1 << 20);
    }
    Check("an update whose copy fails half way leaves the old program at its path, whole, with no partial file and no .old beside it",
      failMsg != null && SameFile(failExe, failOld) && Directory.GetFiles(failHub).Length == 1, (failMsg ?? "no error") + " / " + string.Join(", ", Array.ConvertAll(Directory.GetFiles(failHub), f => Path.GetFileName(f) + " " + new FileInfo(f).Length)));

    ConnectorTests(build, work, connector);

    server.PublishStandIn(standins, leaf, "0.3.0", 1);
    core.Install(vox, core.GitHub.Check(vox), quiet, never);   // all four apps AI apps reach, for their entries
    core.Install(leaf, core.GitHub.Check(leaf), quiet, never);
    AiAppsTests(core, connector, renders);
    core.Uninstall(vox);
    core.Uninstall(leaf);
    server.Remove(leaf);

    Console.WriteLine("-- the window (pictures in local-test\\renders)");
    server.Remove(vox);
    server.PublishStandIn(standins, Catalog.Find("leafworks"), "0.3.0", 1, "");   // a release BaseWorks won't install: no .sha256
    using (var form = new HubForm(core, null, "clipworks", false) { UiScale = 1f }) {
      foreach (var a in Catalog.Apps) form.Releases[a.Id] = core.GitHub.Check(a);
      form.HubRelease = new Release { State = ReleaseState.Available, Version = "1.1.1", Size = 200000 };
      form.LastCheck = DateTime.Now.AddMinutes(-2);
      Check("with every answer in but one release without a checksum, the footer says why", form.ConnectionText.Contains("LeafWorks.zip.sha256"), form.ConnectionText);
      server.Remove(leaf);
      form.Releases[leaf.Id] = core.GitHub.Check(leaf);
      Check("with every answer in, the footer says GitHub is connected", form.ConnectionText == "GitHub connected", form.ConnectionText);
      Render(form, renders, "1-clipworks-update-ready");
      // The apps' checks answered but BaseWorks' own didn't: no update box, and it must not say GitHub is connected.
      form.HubRelease = new Release { State = ReleaseState.Failed, Message = "GitHub answered 502." };
      Check("when only BaseWorks' own check fails, the footer says why instead of GitHub connected", form.ConnectionText == "GitHub answered 502.", form.ConnectionText);
      form.HubRelease = new Release { State = ReleaseState.Offline };
      Check("and says GitHub is unreachable when BaseWorks' own check got no answer", form.ConnectionText == "GitHub unreachable", form.ConnectionText);
      Render(form, renders, "1b-hub-check-unanswered");
      form.HubRelease = new Release { State = ReleaseState.Available, Version = "1.1.1", Size = 200000 };
      form.Select("roadworks"); Render(form, renders, "2-roadworks-up-to-date");
      form.Select("voxworks"); Render(form, renders, "3-voxworks-coming-soon");
      form.Select("leafworks"); Render(form, renders, "3b-leafworks-coming-soon");
      form.Select("capworks"); Render(form, renders, "3c-capworks-coming-soon");
      form.Releases["capworks"] = new Release { State = ReleaseState.Failed, Message = ReleaseClient.LimitMessage(null, "600") };
      Render(form, renders, "3d-capworks-rate-limited");
      form.Select("clipworks"); form.ShowJob("clipworks", "Downloading", 9200000, 24600000); Render(form, renders, "4-clipworks-downloading");
      form.Select("roadworks"); form.Uninstall(road); Render(form, renders, "5-uninstall-question");
    }
    string freshRoot = Path.Combine(work, "fresh");
    var fresh = new HubCore(new HubSettings { Api = server.Url, DataRoot = freshRoot,
      SuiteFolder = Path.Combine(freshRoot, "Documents", "Works"), AppsFolder = Path.Combine(freshRoot, "Works AppData") }, core.HubExe, "0.1.0");
    using (var form = new HubForm(fresh, null, "roadworks", false) { UiScale = 1f }) {
      foreach (var a in Catalog.Apps) form.Releases[a.Id] = fresh.GitHub.Check(a);
      form.LastCheck = DateTime.Now;
      Render(form, renders, "6-roadworks-not-installed");
    }
    var unchosen = new HubCore(new HubSettings { Api = server.Url, DataRoot = Path.Combine(work, "unchosen") }, core.HubExe, "0.1.0");
    using (var form = new HubForm(unchosen, null, null, false) { UiScale = 1f }) Render(form, renders, "0-choose-folders");
    string seenFile = Path.Combine(work, "seen", HubSettings.FileName);
    Directory.CreateDirectory(Path.GetDirectoryName(seenFile));
    File.WriteAllText(seenFile, "{}");
    var afterUpdate = new HubCore(new HubSettings { Api = server.Url, DataRoot = freshRoot, FilePath = seenFile, SeenVersion = "1.0.6",
      SuiteFolder = Path.Combine(freshRoot, "Documents", "Works"), AppsFolder = Path.Combine(freshRoot, "Works AppData") }, core.HubExe, "1.1.0");
    using (var form = new HubForm(afterUpdate, null, "clipworks", false) { UiScale = 1f }) {
      foreach (var a in Catalog.Apps) form.Releases[a.Id] = afterUpdate.GitHub.Check(a);
      form.LastCheck = DateTime.Now;
      form.ShowWhatsNew(Changelog.BuiltIn());
      Render(form, renders, "9-whats-new");
    }
    string tourFile = Path.Combine(work, "tour", HubSettings.FileName);
    Directory.CreateDirectory(Path.GetDirectoryName(tourFile));
    File.WriteAllText(tourFile, "{}");
    var firstOpen = new HubCore(new HubSettings { Api = server.Url, DataRoot = freshRoot, FilePath = tourFile,
      SuiteFolder = Path.Combine(freshRoot, "Documents", "Works"), AppsFolder = Path.Combine(freshRoot, "Works AppData") }, core.HubExe, "1.1.0");
    using (var form = new HubForm(firstOpen, null, "clipworks", false) { UiScale = 1f }) {
      foreach (var a in Catalog.Apps) form.Releases[a.Id] = firstOpen.GitHub.Check(a);
      form.LastCheck = DateTime.Now;
      form.ShowWelcome(Welcome.BuiltIn());
      Render(form, renders, "10-welcome-tour");
      form.TourStep(Welcome.Parse(Welcome.BuiltIn()).Count - 1);
      Render(form, renders, "10b-welcome-tour-last");
    }
    using (var form = new HubForm(core, null, "clipworks", false) { UiScale = 1f }) {
      foreach (var a in Catalog.Apps) form.Releases[a.Id] = core.GitHub.Check(a);
      form.LastCheck = DateTime.Now;
      form.AskModels(cut, new Hardware { Gpu = "none", Card = "Intel(R) HD Graphics 4000", RamGB = 7.9 });
      Render(form, renders, "11-clipworks-models");
    }
    using (var form = new HubForm(core, null, "clipworks", false) { UiScale = 1f }) {
      foreach (var a in Catalog.Apps) form.Releases[a.Id] = new Release { State = ReleaseState.Offline };
      form.LastCheck = DateTime.Now.AddMinutes(-31);
      Render(form, renders, "7-github-offline");
    }
    string problem;
    HubSettings.Load(noFileDir, out problem);   // its settings file is "{ not json" by now
    using (var form = new HubForm(null, problem, null, false) { UiScale = 1f }) Render(form, renders, "8-unreadable-settings");
    Check("the window paints in every state", Directory.GetFiles(renders, "*.png").Length >= 11 && problem != null);

    Console.WriteLine("-- the Spine frame (pictures in local-test\renders, spine-<theme>-<page>.png at 1440 x 900)");
    Theme.Apply(null);
    using (var form = new HubForm(core, null, "roadworks", false) { UiScale = 1f }) {
      foreach (var a in Catalog.Apps) form.Releases[a.Id] = core.GitHub.Check(a);
      form.LastCheck = DateTime.Now;
      Check("with no theme saved the window is Light, in BaseWorks yellow with dark text on it",
        Theme.Id == Theme.Light && Theme.App == Palette.Hex("#F5B400") && Theme.OnApp == Palette.Hex("#14171B"), Theme.Id);
      Check("the old theme ids load as the new ones (console, midnight and od-green are Dark; paper is Light)",
        Theme.Normalize("console") == Theme.Dark && Theme.Normalize("midnight") == Theme.Dark && Theme.Normalize("od-green") == Theme.Dark &&
        Theme.Normalize("paper") == Theme.Light && Theme.Normalize("high-contrast") == Theme.HighContrast && Theme.Normalize(null) == Theme.Light);
      Check("the switcher marks BaseWorks as the current window", form.SwitcherCurrent == "baseworks" && form.SwitcherLit("baseworks"));
      Check("clicking BaseWorks in the switcher does nothing", form.Switch("baseworks") == "self" && !core.IsRunning(road) && !core.IsRunning(cut));
      bool roadHere = core.IsInstalled(road);
      string opened = form.Switch("roadworks");
      Check("clicking an installed app in the switcher opens it the way Open does (a stand-in app, off screen)",
        roadHere && opened == "opened" && WaitUntil(delegate { return core.IsRunning(road); }), roadHere + ", " + opened);
      Check("that copy closes when BaseWorks asks", core.CloseRunning(road, 10000));
      bool waiting = core.IsInstalled(cut) && core.UpdateReady(cut, form.Releases["clipworks"]);
      string cutSwitch = form.Switch("clipworks");
      Check("clicking an app with an update waiting shows its page (with Update and Open) instead of opening it", waiting && cutSwitch == "page" && !core.IsRunning(cut), waiting + ", " + cutSwitch);
      Check("clicking an app that isn't installed shows its page, and its button is dimmed",
        !core.IsInstalled(vox) && form.Switch("voxworks") == "page" && !form.SwitcherLit("voxworks") && form.SwitcherLit("roadworks"));
      Check("an unknown app does nothing", form.Switch("nothing") == "none");
      form.Select("clipworks");
    }
    using (var form = new HubForm(afterUpdate, null, "clipworks", false) { UiScale = 1f }) {
      form.SetTheme(Theme.Dark);
      var themed = ReadJson(seenFile);
      Check("choosing a theme in Settings saves it in BaseWorks.settings.json and keeps what else is in the file",
        Theme.Id == Theme.Dark && themed != null && Equals(themed["Theme"], "dark") && themed.ContainsKey("SeenVersion"), themed == null ? "none" : Json.Write(themed));
      string theme;
      File.WriteAllText(seenFile, "{ \"Theme\": \"midnight\" }");
      var loaded = HubSettings.Load(Path.GetDirectoryName(seenFile), out theme);
      Check("a settings file with an old theme id loads as Dark", loaded != null && Theme.Normalize(loaded.Theme) == Theme.Dark, theme);
      File.WriteAllText(seenFile, "{}");
    }
    foreach (var themeId in Theme.Ids) {
      Theme.Apply(themeId);
      using (var form = new HubForm(core, null, "clipworks", false) { UiScale = 1f }) {
        foreach (var a in Catalog.Apps) form.Releases[a.Id] = core.GitHub.Check(a);
        form.HubRelease = new Release { State = ReleaseState.Available, Version = "1.1.1", Size = 200000 };
        form.LastCheck = DateTime.Now.AddMinutes(-2);
        RenderSized(form, renders, "spine-" + themeId + "-apps-update", 1440, 900);
        form.Select("roadworks"); RenderSized(form, renders, "spine-" + themeId + "-apps-installed", 1440, 900);
        form.Select("voxworks"); RenderSized(form, renders, "spine-" + themeId + "-apps-not-installed", 1440, 900);
        form.Select("clipworks"); form.ShowJob("clipworks", "Downloading", 9200000, 24600000); RenderSized(form, renders, "spine-" + themeId + "-apps-downloading", 1440, 900);
        form.Select("roadworks"); form.Uninstall(road); RenderSized(form, renders, "spine-" + themeId + "-question", 1440, 900);
      }
      using (var form = new HubForm(core, null, HubForm.AiPage, false) { UiScale = 1f }) {
        foreach (var a in Catalog.Apps) form.Releases[a.Id] = core.GitHub.Check(a);
        form.LastCheck = DateTime.Now;
        form.ShowAiApps(AiApps.Status(core), "Connected ClipWorks, RoadWorks, VoxWorks and LeafWorks to Hermes. Start a new Hermes session (or run /reload-mcp in one) to use them.", false);
        RenderSized(form, renders, "spine-" + themeId + "-ai-apps", 1440, 900);
      }
      using (var form = new HubForm(core, null, "clipworks", false) { UiScale = 1f }) {
        foreach (var a in Catalog.Apps) form.Releases[a.Id] = core.GitHub.Check(a);
        form.LastCheck = DateTime.Now;
        form.ShowSettings();
        Check("the Settings page opens", form.OnSettingsPage);
        RenderSized(form, renders, "spine-" + themeId + "-settings", 1440, 900);
      }
      using (var form = new HubForm(unchosen, null, null, false) { UiScale = 1f }) RenderSized(form, renders, "spine-" + themeId + "-setup", 1440, 900);
    }
    Theme.Apply(null);
    Check("a picture of every page in Light, Dark and High contrast was painted", Directory.GetFiles(renders, "spine-*.png").Length == 3 * 8, Directory.GetFiles(renders, "spine-*.png").Length.ToString());
  }

  // ---------------------------------------------------------------------------------------------- AI apps
  // BaseWorks' entries in each AI app's settings (AiApps.cs): the same ones the apps' own setup shows, every other byte of
  // a file kept. All of it in the test copy's own folder (DataRoot); the claude command never runs here.
  static void AiAppsTests(HubCore core, string connector, string renders) {
    Console.WriteLine("-- AI apps");
    AppInfo cut = Catalog.Find("clipworks"), road = Catalog.Find("roadworks"), vox = Catalog.Find("voxworks"), leaf = Catalog.Find("leafworks");
    AiClient claude = AiApps.Find("claude-code"), codex = AiApps.Find("codex"), desktop = AiApps.Find("claude-desktop"), hermes = AiApps.Find("hermes");
    var homes = AiApps.Homes(core);
    string root = core.Settings.DataRoot;
    Check("a test copy keeps every AI app's settings in its own folder and never runs the claude command",
      !homes.Cli && Array.TrueForAll(AiApps.Clients, c => Under(AiApps.ConfigPath(c, homes), root)));

    var entries = AiApps.Entries(core, homes);
    AiEntry pl = entries.Find(e => e.App == road), sc = entries.Find(e => e.App == vox), st = entries.Find(e => e.App == cut), lf = entries.Find(e => e.App == leaf);
    Check("RoadWorks' entry is the one RoadWorks' setup shows: the connector with --app roadworks, its agent.json, tool list and program, started hidden",
      entries.Count == 4 && pl != null && pl.Command == connector && string.Join("|", pl.Args.ToArray()) == string.Join("|", new[] { "--app", "roadworks", "--agent-file", Path.Combine(root, "AppData", "RoadWorks", "agent.json"),
        "--default-tools", Path.Combine(core.AppDir(road), "resources", "mcp", "agent-tools.default.json"), "--launch", core.ExePath(road), "--hidden" }), pl == null ? "missing" : string.Join(" ", pl.Args.ToArray()));
    Check("VoxWorks' names its AI switch before --launch, and ClipWorks' tool list is in resources\\app",
      sc != null && sc.Args[1] == "voxworks" && string.Join("|", sc.Args.GetRange(6, 3).ToArray()) == "--needs-ai-switch|--launch|" + core.ExePath(vox) && sc.Args[3] == Path.Combine(root, "AppData", "VoxWorks", "agent.json")
      && st != null && st.Args[1] == "clipworks" && st.Args.Count == 8 && st.Args[5] == Path.Combine(core.AppDir(cut), "resources", "app", "agent-tools.default.json") && st.Args[3] == Path.Combine(root, "AppData", "ClipWorks", "agent.json"));
    Check("LeafWorks' entry: --app leafworks, its tool list in resources\\resources\\mcp, started with --background",
      lf != null && string.Join("|", lf.Args.ToArray()) == string.Join("|", new[] { "--app", "leafworks", "--agent-file", Path.Combine(root, "AppData", "LeafWorks", "agent.json"),
        "--default-tools", Path.Combine(core.AppDir(leaf), "resources", "resources", "mcp", "agent-tools.default.json"), "--launch", core.ExePath(leaf), "--background" }), lf == null ? "missing" : string.Join(" ", lf.Args.ToArray()));

    // JSON, as Claude Code writes ~/.claude.json (with CRLF here, to see line endings kept).
    string cc = string.Join("\r\n", new[] { "{", "  \"numStartups\": 52,", "  \"mcpServers\": {", "    \"blender\": {", "      \"type\": \"stdio\",", "      \"command\": \"uvx\",", "      \"args\": [",
      "        \"blender-mcp\"", "      ]", "    }", "  },", "  \"projects\": {", "    \"Z:/Work\": {", "      \"allowedTools\": [],", "      \"mcpServers\": {}", "    }", "  }", "}" }) + "\r\n";
    string added = JsonEdit.Set(cc, "roadworks", AiApps.Value(pl, true));
    Check("a new entry goes in mcpServers laid out like its neighbours, CRLF kept",
      added.Contains(",\r\n    \"roadworks\": {\r\n      \"type\": \"stdio\",\r\n      \"command\": " + JsonEdit.Quote(connector) + ",\r\n      \"args\": [\r\n        \"--app\",") && !Regex.IsMatch(added, "(?<!\r)\n")
      && AiApps.Same(JsonEdit.Read(added, "roadworks")[0], pl) && JsonEdit.ProjectCount(added, "roadworks") == 0);
    Check("and taking it out gives the file back byte for byte", JsonEdit.Remove(added, "roadworks") == cc);
    string older = JsonEdit.Set(cc, "roadworks", new Dictionary<string, object> { { "type", "stdio" }, { "command", "old.exe" }, { "args", new List<string> { "a" } },
      { "env", new Dictionary<string, object> { { "X", "1" } } }, { "timeout", 99 } });
    string updated = JsonEdit.Set(older, "roadworks", AiApps.Value(pl, true));
    Check("an entry already there is rewritten in place: its env gone, its other fields kept",
      JsonEdit.Read(updated, "roadworks").Count == 1 && AiApps.Same(JsonEdit.Read(updated, "roadworks")[0], pl) && Num(Json.Read(updated), "mcpServers", "roadworks", "timeout") == 99
      && Dig(Json.Read(updated), "mcpServers", "roadworks", "env") == null);
    string proj = cc.Replace("\"mcpServers\": {}", "\"mcpServers\": {\r\n        \"roadworks\": {\"command\": \"old.exe\", \"args\": []}\r\n      }");
    string projSet = JsonEdit.Set(proj, "roadworks", AiApps.Value(pl, true));
    Check("with RoadWorks limited to a project folder, that entry is updated where it is (still on one line) and no every-session one is added",
      JsonEdit.ProjectCount(projSet, "roadworks") == 1 && JsonEdit.Read(projSet, "roadworks").Count == 1 && AiApps.Same(JsonEdit.Read(projSet, "roadworks")[0], pl)
      && Dig(Json.Read(projSet), "mcpServers", "roadworks") == null && projSet.Contains("\"roadworks\": {\"type\":\"stdio\",\"command\":"));
    string gone = JsonEdit.Remove(added.Replace("\"mcpServers\": {}", "\"mcpServers\": {\"roadworks\": {\"command\": \"x\"}}"), "roadworks");
    Check("REMOVE takes it out of every session and every project folder, and leaves the rest",
      gone != null && JsonEdit.Read(gone, "roadworks").Count == 0 && Str(Json.Read(gone), "mcpServers", "blender", "command") == "uvx" && gone.Contains("\"mcpServers\": {}"));
    Check("a JSON file on one line takes the entry on that line", JsonEdit.Set("{\"a\":1}", "roadworks", AiApps.Value(pl, false)).StartsWith("{\"a\":1,\"mcpServers\":{\"roadworks\":{\"command\":"));
    Check("a missing file starts as mcpServers with the entry", Str(Json.Read(JsonEdit.Set(null, "roadworks", AiApps.Value(pl, false))), "mcpServers", "roadworks", "command") == connector);
    bool refused = false;
    try { JsonEdit.Check("{ \"mcpServers\": { ,"); } catch (FormatException) { refused = true; }
    Check("a file that isn't plain JSON is refused", refused);

    // TOML, as in Codex's config.toml.
    string toml = "model = 'gpt-5'\r\n\r\n[mcp_servers.blender]\r\ncommand = 'C:\\tools\\uvx.exe'\r\nargs = [\"blender-mcp\"]\r\n\r\n[profiles.fast]\r\nmodel = 'mini'\r\n";
    string tAdded = TomlEdit.Set(toml, "roadworks", TomlEdit.Block("roadworks", pl, 30, 180));
    Check("Codex: a new table goes at the end after one blank line, with its timeouts, CRLF kept",
      tAdded.StartsWith(toml + "\r\n[mcp_servers.roadworks]\r\ncommand = " + JsonEdit.Quote(connector) + "\r\n") && tAdded.EndsWith("startup_timeout_sec = 30\r\ntool_timeout_sec = 180\r\n")
      && AiApps.Same(TomlEdit.Read(tAdded, "roadworks"), pl));
    Check("and taking it out gives the file back byte for byte", TomlEdit.Remove(tAdded, "roadworks") == toml);
    string withEnv = toml + "\r\n[mcp_servers.roadworks]\r\ncommand = \"C:\\\\old\\\\RoadWorks.exe\"\r\nargs = [\"C:\\\\old\\\\roadworks-mcp.cjs\"]\r\n"
      + "startup_timeout_sec = 30\r\n[mcp_servers.roadworks.env]\r\nELECTRON_RUN_AS_NODE = \"1\"\r\n\r\n[after]\r\nx = 1\r\n";
    var oldTable = TomlEdit.Read(withEnv, "roadworks");
    string tReplaced = TomlEdit.Set(withEnv, "roadworks", TomlEdit.Block("roadworks", pl, 30, 180));
    Check("a table with an env sub-table reads (env and all) and is replaced whole on CONNECT, the tables around it kept",
      oldTable != null && oldTable.Env && oldTable.Command == @"C:\old\RoadWorks.exe" && !tReplaced.Contains("ELECTRON_RUN_AS_NODE")
      && tReplaced.StartsWith(toml) && tReplaced.EndsWith("tool_timeout_sec = 180\r\n\r\n[after]\r\nx = 1\r\n") && AiApps.Same(TomlEdit.Read(tReplaced, "roadworks"), pl));
    var literal = new StringBuilder("[mcp_servers.roadworks]\ncommand = '" + connector + "'\nargs = [\n");
    foreach (var a in pl.Args) literal.Append("    '" + a + "',\n");
    literal.Append("]\n");
    Check("one Codex rewrote (literal strings, the args over several lines) reads the same", AiApps.Same(TomlEdit.Read(literal.ToString(), "roadworks"), pl));

    // YAML, as in Hermes' config.yaml.
    string yaml = "model:\n  default: claude-sonnet-5\n  provider: anthropic\ntimezone: EST\n_config_version: 51\n";
    string yAdded = YamlEdit.Set(yaml, "roadworks", pl, 30, 180);
    Check("Hermes: mcp_servers goes at the end with the entry, strings double-quoted, the args a flow list, timeouts set",
      yAdded.StartsWith(yaml + "mcp_servers:\n  roadworks:\n    command: " + JsonEdit.Quote(connector) + "\n    args: [\"--app\", \"roadworks\", ") && yAdded.EndsWith("    connect_timeout: 30\n    timeout: 180\n")
      && AiApps.Same(YamlEdit.Read(yAdded, "roadworks"), pl));
    Check("and the last entry out takes mcp_servers with it, giving the file back byte for byte", YamlEdit.Remove(yAdded, "roadworks") == yaml);
    string withGithub = "mcp_servers:\n  github:\n    command: npx\n    args:\n      - -y\n      - '@modelcontextprotocol/server-github'\n    env:\n      TOKEN: x\ndisplay:\n  skin: default\n";
    string yBeside = YamlEdit.Set(withGithub, "clipworks", st, 30, 1800);
    Check("an entry joins the others at their indent, before the next key",
      yBeside.Contains("      TOKEN: x\n  clipworks:\n    command: ") && yBeside.Contains("    timeout: 1800\ndisplay:\n") && AiApps.Same(YamlEdit.Read(yBeside, "clipworks"), st)
      && YamlEdit.Read(yBeside, "github") != null && YamlEdit.Read(yBeside, "github").Env);
    Check("and comes out again leaving the others as they were", YamlEdit.Remove(yBeside, "clipworks") == withGithub);
    var plain = new StringBuilder("mcp_servers:\n  roadworks:\n    command: " + connector + "\n    args:\n");
    foreach (var a in pl.Args) plain.Append("      - " + a + "\n");
    plain.Append("    connect_timeout: 30  # seconds\n");
    Check("an entry Hermes wrote itself (plain strings, the args one per line) reads the same", AiApps.Same(YamlEdit.Read(plain.ToString(), "roadworks"), pl));
    Check("switched off in Hermes (enabled: false), it needs updating", !AiApps.Same(YamlEdit.Read(plain + "    enabled: false\n", "roadworks"), pl));
    string fromEmpty = YamlEdit.Set("mcp_servers: {}\nx: 1\n", "roadworks", pl, 30, 180);
    Check("mcp_servers: {} takes the entry under it", fromEmpty.StartsWith("mcp_servers:\n  roadworks:\n") && fromEmpty.EndsWith("timeout: 180\nx: 1\n") && AiApps.Same(YamlEdit.Read(fromEmpty, "roadworks"), pl));
    bool oneLine = false;
    try { YamlEdit.Set("mcp_servers: {a: {command: x}}\n", "roadworks", pl, 30, 180); } catch (FormatException) { oneLine = true; }
    Check("mcp_servers written on one line with entries in it is left alone", oneLine);

    // The real thing, in the test copy's folder.
    var rows = AiApps.Status(core);
    Check("at first no AI app has the Works apps, and none is found in an empty folder", rows.Count == 5 && rows.TrueForAll(r => r.State == AiState.NotConnected && !r.Found && !r.Any && r.Problem == null));
    string hermesFile = AiApps.ConfigPath(hermes, homes);
    Directory.CreateDirectory(Path.GetDirectoryName(hermesFile));
    File.WriteAllText(hermesFile, yaml);
    string said = AiApps.Connect(core, hermes);
    var hermesRow = AiApps.Status(core).Find(r => r.Client == hermes);
    Check("CONNECT on Hermes puts all four apps in its config.yaml, keeps a copy of the file as it was (.works.bak), and says what to do next",
      hermesRow.Found && hermesRow.State == AiState.Connected && hermesRow.Apps.Count == 4 && said.Contains("ClipWorks, RoadWorks, VoxWorks and LeafWorks to Hermes") && said.Contains("/reload-mcp")
      && File.ReadAllText(hermesFile).StartsWith(yaml + "mcp_servers:\n") && File.ReadAllText(hermesFile + ".works.bak") == yaml && !File.Exists(hermesFile + ".suite.bak"), said);
    core.RecordApps(null);
    var pk = ReadJson(Path.Combine(core.AppDir(road), road.SettingsFile));
    var sm = ReadJson(Path.Combine(core.AppDir(cut), cut.InstalledMarker));
    var lk = ReadJson(Path.Combine(core.AppDir(leaf), leaf.SettingsFile));
    Check("each app's file says which AI apps it's connected to and where BaseWorks is (camelCase in ClipWorks' install.json)",
      pk != null && Str(pk, "AiApps", 0) == "Hermes" && (pk["AiApps"] as object[]).Length == 1 && Json.Str(pk, "SuitePath") == core.HubExe && Json.Str(pk, "ManagedBy") == "BaseWorks"
      && sm != null && Str(sm, "aiApps", 0) == "Hermes" && Json.Str(sm, "suitePath") == core.HubExe && Json.Str(sm, "connectorPath") == connector
      && lk != null && Json.Str(lk, "ConnectorPath") == connector && Json.Str(lk, "SuitePath") == core.HubExe && Json.Str(lk, "DataFolder") == Path.Combine(core.SuiteFolder, "LeafWorks"));

    string ccFile = AiApps.ConfigPath(claude, homes);
    var ccBytes = new List<byte> { 0xEF, 0xBB, 0xBF };
    ccBytes.AddRange(Encoding.UTF8.GetBytes(proj));
    File.WriteAllBytes(ccFile, ccBytes.ToArray());
    AiApps.Connect(core, claude);
    byte[] ccAfter = File.ReadAllBytes(ccFile);
    string ccText = Encoding.UTF8.GetString(ccAfter, 3, ccAfter.Length - 3);
    Check("Claude Code: the BOM stays, RoadWorks' project-folder entry is updated where it is, the others get every-session ones",
      ccAfter[0] == 0xEF && ccAfter[1] == 0xBB && ccAfter[2] == 0xBF && JsonEdit.ProjectCount(ccText, "roadworks") == 1 && Dig(Json.Read(ccText), "mcpServers", "roadworks") == null
      && AiApps.Same(JsonEdit.Read(ccText, "roadworks")[0], pl) && AiApps.Same(JsonEdit.Read(ccText, "clipworks")[0], st) && Str(Json.Read(ccText), "mcpServers", "voxworks", "type") == "stdio"
      && AiApps.Same(JsonEdit.Read(ccText, "leafworks")[0], lf) && SameFile(ccFile + ".works.bak", ccBytes.ToArray()));
    Check("and it reads as connected", AiApps.Status(core).Find(r => r.Client == claude).State == AiState.Connected);

    string cdFile = AiApps.ConfigPath(desktop, homes);
    Directory.CreateDirectory(Path.GetDirectoryName(cdFile));
    File.WriteAllText(cdFile, "{ \"mcpServers\": { ,");
    string why = null;
    try { AiApps.Connect(core, desktop); } catch (HubException ex) { why = ex.Message; }
    Check("settings that aren't plain JSON are left alone, and the user is told", why != null && why.Contains("left them alone") && File.ReadAllText(cdFile) == "{ \"mcpServers\": { ," && !File.Exists(cdFile + ".works.bak"), why);
    var cdRow = AiApps.Status(core).Find(r => r.Client == desktop);
    Check("and that AI app's row says so instead of a state", cdRow.Problem != null && cdRow.Apps.Count == 0);

    // The entries an installed Bifrost Suite keeps on the same PC (planboard, bifrost-studio, bifrost-scribe), one of them an
    // old-style bridge with its env: BaseWorks never adds, changes or removes them, at a start or on CONNECT and REMOVE.
    string bifrostJson = "{\n  \"mcpServers\": {\n    \"planboard\": {\n      \"command\": \"C:\\\\Other\\\\Planboard.exe\",\n      \"args\": [\"C:\\\\Other\\\\resources\\\\mcp\\\\planboard-mcp.cjs\"],\n"
      + "      \"env\": { \"ELECTRON_RUN_AS_NODE\": \"1\" }\n    },\n    \"bifrost-studio\": { \"command\": \"C:\\\\Other\\\\BifrostConnector.exe\", \"args\": [\"--app\", \"studio\"] },\n"
      + "    \"bifrost-scribe\": { \"command\": \"C:\\\\Other\\\\BifrostConnector.exe\", \"args\": [\"--app\", \"scribe\"] }\n  }\n}\n";
    string bifrostToml = "[mcp_servers.planboard]\ncommand = \"C:\\\\Other\\\\BifrostConnector.exe\"\nargs = [\"--app\", \"planboard\"]\n\n[mcp_servers.bifrost-studio]\ncommand = \"C:\\\\Other\\\\Bifrost Studio.exe\"\n"
      + "args = [\"C:\\\\Other\\\\resources\\\\app\\\\mcp-stdio.js\"]\n[mcp_servers.bifrost-studio.env]\nELECTRON_RUN_AS_NODE = \"1\"\n";
    string codexFile = AiApps.ConfigPath(codex, homes);
    Directory.CreateDirectory(Path.GetDirectoryName(codexFile));
    File.WriteAllText(cdFile, bifrostJson);
    File.WriteAllText(codexFile, bifrostToml);
    core.PlaceConnector();
    core.RecordApps(null);
    Check("a start leaves the Bifrost entries alone, byte for byte, and makes no copy", File.ReadAllText(cdFile) == bifrostJson && File.ReadAllText(codexFile) == bifrostToml
      && !File.Exists(cdFile + ".works.bak") && !File.Exists(codexFile + ".works.bak"));
    var cdBifrost = AiApps.Status(core).Find(r => r.Client == desktop);
    Check("and they don't read as Works entries", !cdBifrost.Any && cdBifrost.State == AiState.NotConnected && cdBifrost.Problem == null);
    AiApps.Connect(core, desktop);
    AiApps.Connect(core, codex);
    string cdConnected = File.ReadAllText(cdFile), cxConnected = File.ReadAllText(codexFile);
    AiApps.Remove(core, desktop);
    AiApps.Remove(core, codex);
    Check("CONNECT adds the Works entries beside them and REMOVE takes only those out: the Bifrost entries never change, and the files come back byte for byte",
      JsonEdit.Read(cdConnected, "roadworks").Count == 1 && AiApps.Same(JsonEdit.Read(cdConnected, "roadworks")[0], pl) && Str(Json.Read(cdConnected), "mcpServers", "planboard", "env", "ELECTRON_RUN_AS_NODE") == "1"
      && Str(Json.Read(cdConnected), "mcpServers", "bifrost-scribe", "args", 1) == "scribe" && TomlEdit.Read(cxConnected, "planboard").Command == @"C:\Other\BifrostConnector.exe"
      && TomlEdit.Read(cxConnected, "bifrost-studio").Env && AiApps.Same(TomlEdit.Read(cxConnected, "clipworks"), st)
      && cxConnected.StartsWith(bifrostToml) && File.ReadAllText(cdFile) == bifrostJson && File.ReadAllText(codexFile) == bifrostToml);

    // Entries Hermes wrote itself (plain strings, the args one per line, its own fields): CONNECT leaves them be.
    var own = new StringBuilder(yaml + "mcp_servers:\n");
    foreach (var e in entries) {
      own.Append("  " + e.App.McpName + ":\n    command: " + e.Command + "\n    args:\n");
      foreach (var a in e.Args) own.Append("      - " + a + "\n");
      own.Append("    connect_timeout: 30.0\n    enabled: true\n");
    }
    File.WriteAllText(hermesFile, own.ToString());
    File.Delete(hermesFile + ".works.bak");
    AiApps.Connect(core, hermes);
    Check("CONNECT leaves entries that are already right as they were written, without touching the file",
      File.ReadAllText(hermesFile) == own.ToString() && !File.Exists(hermesFile + ".works.bak") && AiApps.Status(core).Find(r => r.Client == hermes).State == AiState.Connected);

    string removed = AiApps.Remove(core, hermes);
    Check("REMOVE on Hermes takes every Works entry out, and mcp_servers with the last of them", File.ReadAllText(hermesFile) == yaml && removed.StartsWith("Removed the Works apps from Hermes"), removed);
    Check("a second REMOVE says there was nothing to take out", AiApps.Remove(core, hermes) == "Hermes didn't have the Works apps.");
    core.RecordApps(null);
    pk = ReadJson(Path.Combine(core.AppDir(road), road.SettingsFile));
    var listed = pk == null ? null : pk["AiApps"] as object[];
    Check("then RoadWorks' file lists the AI apps that have it: Claude Code", listed != null && listed.Length == 1 && Equals(listed[0], "Claude Code"),
      listed == null ? "none" : string.Join(", ", Array.ConvertAll(listed, x => Convert.ToString(x))));

    AiApps.Connect(core, hermes);
    using (var form = new HubForm(core, null, HubForm.AiPage, false) { UiScale = 1f }) {
      foreach (var a in Catalog.Apps) form.Releases[a.Id] = core.GitHub.Check(a);
      form.LastCheck = DateTime.Now;
      Check("BaseWorks.exe --ai-apps opens the window on the AI apps page", form.OnAiPage);
      form.ShowAiApps(AiApps.Status(core), "Connected ClipWorks, RoadWorks, VoxWorks and LeafWorks to Hermes. Start a new Hermes session (or run /reload-mcp in one) to use them.", false);
      Render(form, renders, "17-ai-apps");
      File.WriteAllText(cdFile, "{ not json");
      form.ShowAiApps(AiApps.Status(core), why, true);
      Render(form, renders, "17b-ai-apps-unreadable");
      form.Select("roadworks");
      Check("choosing an app leaves the AI apps page", !form.OnAiPage);
    }

    // Settings BaseWorks can't edit without changing what it shouldn't are left alone, byte for byte, and the user is told.
    Func<AiClient, byte[], string> leftAlone = delegate(AiClient c, byte[] bytes) {
      string file = AiApps.ConfigPath(c, homes), folder = Path.GetDirectoryName(file);
      Directory.CreateDirectory(folder);
      foreach (var old in Directory.GetFiles(folder, Path.GetFileName(file) + "*")) File.Delete(old);
      File.WriteAllBytes(file, bytes);
      string told = null;
      try { AiApps.Connect(core, c); } catch (HubException ex) { told = ex.Message; }
      bool same = SameFile(file, bytes) && Directory.GetFiles(folder, Path.GetFileName(file) + "*").Length == 1;
      return told != null && same ? "" : (told ?? "no refusal") + (same ? "" : " (the file or its folder changed)");
    };
    var latin1 = Encoding.GetEncoding(1252);
    var utf16 = new List<byte> { 0xFF, 0xFE };
    utf16.AddRange(Encoding.Unicode.GetBytes("model:" + "\x0d\x0a" + "  default: x" + "\x0d\x0a"));
    string r1 = leftAlone(codex, latin1.GetBytes("# caf\u00e9" + "\x0d\x0a" + "model = 'x'" + "\x0d\x0a"));
    string r2 = leftAlone(desktop, latin1.GetBytes("{\"note\": \"caf\u00e9\", \"mcpServers\": {}}"));
    string r3 = leftAlone(hermes, utf16.ToArray());
    Check("settings that aren't UTF-8 text (a legacy code page, UTF-16 from a PowerShell redirect) are left alone byte for byte, and the user is told",
      r1 == "" && r2 == "" && r3 == "", r1 + " | " + r2 + " | " + r3);
    var odd = AiApps.Status(core).Find(r => r.Client == hermes);
    Check("and that AI app's row says its settings can't be read", odd.Problem != null && odd.Problem.Contains("UTF-8") && odd.Apps.Count == 0, odd.Problem);
    string inline1 = leftAlone(codex, Encoding.UTF8.GetBytes("mcp_servers = { github = { command = \"npx\", args = [\"x\"] } }\nmodel = \"x\"\n"));
    string inline2 = leftAlone(codex, Encoding.UTF8.GetBytes("[mcp_servers]\nroadworks.command = \"old\"\n\n[other]\nx = 1\n"));
    string inline3 = leftAlone(codex, Encoding.UTF8.GetBytes("[mcp_servers]\nroadworks = { command = \"old\", args = [] }\n"));
    Check("Codex: mcp_servers written as an inline table or with dotted keys is left alone (a second [mcp_servers.<name>] table would make Codex's file invalid)",
      inline1 == "" && inline2 == "" && inline3 == "", inline1 + " | " + inline2 + " | " + inline3);
    // Hermes' mcp_servers written as a YAML list (indented, or at the key's own indent) is not a mapping: inserting "name:" entries would make the file invalid.
    string hermesPath = AiApps.ConfigPath(hermes, homes);
    string list1 = leftAlone(hermes, Encoding.UTF8.GetBytes("model: x\nmcp_servers:\n  - name: github\n    command: npx\n    args: [\"-y\"]\ndisplay:\n  skin: default\n"));
    string list1Text = File.ReadAllText(hermesPath).Replace("\n", "\\n");
    string list2 = leftAlone(hermes, Encoding.UTF8.GetBytes("mcp_servers:\n- name: github\n  command: npx\n"));
    string list2Text = File.ReadAllText(hermesPath).Replace("\n", "\\n");
    Check("Hermes: mcp_servers written as a list is left alone, byte for byte, and the user is told",
      list1 == "" && list2 == "", list1 + " -> " + list1Text + " | " + list2 + " -> " + list2Text);
    var listRow = AiApps.Status(core).Find(r => r.Client == hermes);
    Check("and that AI app's row says its settings can't be read, naming the list", listRow.Problem != null && listRow.Problem.Contains("list") && listRow.Apps.Count == 0, listRow.Problem);
    string elsewhere = "[profiles.a]\nmcp_servers = { x = 1 }\n";
    Check("but a key of that name inside another table is none of its business", TomlEdit.Set(elsewhere, "roadworks", TomlEdit.Block("roadworks", pl, 30, 180)).StartsWith(elsewhere + "\n[mcp_servers.roadworks]\n"));

    // Other servers in the same files stay exactly as they were, through CONNECT, a second CONNECT and REMOVE.
    string ghToml = "[mcp_servers.github]\ncommand = \"npx\"\nargs = [\"-y\", \"x\"]\n\n[mcp_servers.github.env]\nTOKEN = \"x\"\n\n[profiles.fast]\nmodel = \"mini\"\n";
    string ghYaml = "model: x\nmcp_servers:\n  github:\n    command: npx\n    args:\n      - -y\n    env:\n      TOKEN: x\ndisplay:\n  skin: default\n";
    string ghJson = "{\n  \"numStartups\": 5,\n  \"mcpServers\": {\n    \"github\": { \"command\": \"npx\", \"args\": [\"-y\"] }\n  }\n}\n";
    // (each one: the file written, CONNECT, CONNECT again, REMOVE)
    foreach (var pair in new[] { new object[] { codex, ghToml }, new object[] { hermes, ghYaml }, new object[] { desktop, ghJson } }) {
      var client = (AiClient)pair[0]; string original = (string)pair[1], file = AiApps.ConfigPath(client, homes);
      foreach (var old in Directory.GetFiles(Path.GetDirectoryName(file), Path.GetFileName(file) + "*")) File.Delete(old);
      File.WriteAllBytes(file, Encoding.UTF8.GetBytes(original));
      AiApps.Connect(core, client);
      string connectedText = File.ReadAllText(file);
      bool github = client == desktop ? Str(Json.Read(connectedText), "mcpServers", "github", "command") == "npx" : client == codex ? TomlEdit.Read(connectedText, "github") != null && TomlEdit.Read(connectedText, "github").Env
        : YamlEdit.Read(connectedText, "github") != null && YamlEdit.Read(connectedText, "github").Env;
      AiApps.Connect(core, client);
      bool again = File.ReadAllText(file) == connectedText && File.ReadAllText(file + ".works.bak") == original;
      AiApps.Remove(core, client);
      bool back = File.ReadAllText(file) == original;
      string problem = (AiApps.Status(core).Find(r => r.Client == client).State == AiState.NotConnected ? "" : "not removed; ") + (github ? "" : "github lost; ") + (again ? "" : "second CONNECT changed it; ") + (back ? "" : "REMOVE didn't restore the file");
      Check(client.Name + ": another server stays as written through CONNECT, a second CONNECT (nothing rewritten, the first copy kept) and REMOVE (the file back byte for byte)", problem == "", problem);
    }
    foreach (var c in new[] { codex, hermes, desktop }) {
      string file = AiApps.ConfigPath(c, homes);
      foreach (var old in Directory.GetFiles(Path.GetDirectoryName(file), Path.GetFileName(file) + "*")) File.Delete(old);
    }
    AiApps.Connect(core, codex); AiApps.Connect(core, hermes); AiApps.Connect(core, desktop);
    Check("with no settings file yet, CONNECT makes one with the four entries and no copy, in the three formats",
      Array.TrueForAll(new[] { codex, hermes, desktop }, c => File.Exists(AiApps.ConfigPath(c, homes)) && !File.Exists(AiApps.ConfigPath(c, homes) + ".works.bak") && AiApps.Status(core).Find(r => r.Client == c).State == AiState.Connected));
  }

  // ---------------------------------------------------------------------------------------------- Works Connector
  // The connector BaseWorks wrote, run the way an AI app runs it, against FakeApp.exe. Each case has its own profile folder
  // (where the app's agent.json and agent-tools.json live); the app's shipped tool list sits beside them.
  const string Initialize = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{},\"clientInfo\":{\"name\":\"test-client\",\"version\":\"1\"}}}";

  static void ConnectorTests(string build, string work, string connector) {
    string dir = Path.Combine(work, "connector"), fake = Path.Combine(dir, "FakeApp.exe"), shipped = Path.Combine(dir, "agent-tools.default.json");
    Directory.CreateDirectory(dir);
    File.Copy(Path.Combine(build, "FakeApp.exe"), fake);
    File.WriteAllText(shipped, Json.Write(new Dictionary<string, object> { { "version", "1.2.3" }, { "name", "works-test" },
      { "instructions", "Shipped instructions" }, { "tools", new object[] { Tool("shipped_tool") } } }));
    Func<string, string, bool, string, string> args = delegate(string app, string profile, bool aiSwitch, string fakeArgs) {
      return "--app " + app + " --agent-file " + Q(Path.Combine(profile, "agent.json")) + " --default-tools " + Q(shipped) + (aiSwitch ? " --needs-ai-switch" : "")
        + " --launch " + Q(fake) + " --profile " + Q(profile) + " --lifetime 120" + (fakeArgs == "" ? "" : " " + fakeArgs);
    };
    Func<string, string> folder = delegate(string name) { string p = Path.Combine(dir, name); Directory.CreateDirectory(p); return p; };

    Console.WriteLine("-- Works Connector: the app closed");
    string closed = folder("closed");
    using (var c = new ConnectorRun(connector, args("clipworks", closed, false, ""))) {
      c.Send(Initialize);
      var init = c.Reply(1);
      Check("initialize is answered here: the client's protocol version, tools, and the shipped name, version and instructions",
        Str(init, "result", "protocolVersion") == "2025-06-18" && Dig(init, "result", "capabilities", "tools") is Dictionary<string, object>
        && Str(init, "result", "serverInfo", "name") == "works-test" && Str(init, "result", "serverInfo", "version") == "1.2.3"
        && Str(init, "result", "instructions") == "Shipped instructions", c.Last);
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2099-01-01\",\"clientInfo\":{\"name\":\"x\"}}}");
      Check("a protocol version it doesn't know gets the newest, 2025-11-25", Str(c.Reply(2), "result", "protocolVersion") == "2025-11-25", c.Last);
      c.Send("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"ping\"}");
      var ping = c.Reply(3);
      Check("ping answers {}", Dig(ping, "result") is Dictionary<string, object> && ((Dictionary<string, object>)Dig(ping, "result")).Count == 0, c.Last);
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":\"four\",\"method\":\"tools/list\"}");
      var list = c.Reply("four");
      Check("tools/list gives the app's shipped list, and a string id comes back as a string", Str(list, "result", "tools", 0, "name") == "shipped_tool"
        && Dig(list, "id") is string, c.Last);
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"prompts/list\"}");
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"resources/list\"}");
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"resources/templates/list\"}");
      Check("prompts, resources and resource templates list nothing", Empty(c.Reply(5), "result", "prompts") && Empty(c.Reply(6), "result", "resources") && Empty(c.Reply(7), "result", "resourceTemplates"), c.Last);
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"logging/setLevel\",\"params\":{\"level\":\"info\"}}");
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"completion/complete\",\"params\":{}}");
      Check("logging/setLevel and completion/complete get empty answers", Dig(c.Reply(8), "result") is Dictionary<string, object> && Empty(c.Reply(9), "result", "completion", "values"), c.Last);
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":10,\"method\":\"works/unknown\"}");
      Check("anything else is -32601, method not found", Num(c.Reply(10), "error", "code") == -32601, c.Last);
      c.Send("[{\"jsonrpc\":\"2.0\",\"id\":20,\"method\":\"ping\"},{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{}},{\"jsonrpc\":\"2.0\",\"id\":21,\"method\":\"tools/list\"},{\"jsonrpc\":\"2.0\",\"id\":22,\"method\":\"nope\"}]");
      var batch = c.Batch(20);
      Check("a batch gets one array answer, in order, with nothing for its notification", batch != null && batch.Length == 3 && ConnectorRun.HasId(batch[0], 20) && ConnectorRun.HasId(batch[1], 21)
        && Str(batch[1], "result", "tools", 0, "name") == "shipped_tool" && ConnectorRun.HasId(batch[2], 22) && Num(batch[2], "error", "code") == -32601, c.Last);
      c.Send("{this isn't json");
      Check("a line that isn't JSON gets a parse error", c.Wait(o => Num(o, "error", "code") == -32700, 10000) != null, c.Last);
      File.WriteAllText(Path.Combine(closed, "agent-tools.json"), Json.Write(new Dictionary<string, object> { { "version", "2.0.0" }, { "tools", new object[] { Tool("saved_tool") } } }));
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":30,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2024-11-05\"}}");
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":31,\"method\":\"tools/list\"}");
      var init2 = c.Reply(30);
      Check("once the app has saved agent-tools.json, it's used: its tools and version, with the shipped name when it has none",
        Str(c.Reply(31), "result", "tools", 0, "name") == "saved_tool" && Str(init2, "result", "serverInfo", "version") == "2.0.0"
        && Str(init2, "result", "serverInfo", "name") == "works-test" && Str(init2, "result", "protocolVersion") == "2024-11-05", c.Last);
      Thread.Sleep(1000);
      Check("notifications get no answer: one line per request, batch or bad line", c.Lines.Count == 14, c.Lines.Count + " lines");
      Check("nothing started the app", Launches(closed) == 0);
      Check("closing stdin ends the connector", c.Close(5000));
    }

    string stale = folder("dead-pid"), donor = folder("dead-pid-donor");
    using (var gone = StartFake(fake, donor, "")) { gone.Kill(); gone.WaitForExit(5000); }
    File.Copy(Path.Combine(donor, "agent.json"), Path.Combine(stale, "agent.json"));
    string deadPort = folder("dead-port");
    File.WriteAllText(Path.Combine(deadPort, "agent.json"), Json.Write(new Dictionary<string, object> { { "port", FreePort() }, { "token", "nobody-listens" },
      { "pid", Process.GetCurrentProcess().Id }, { "version", "1.0.0" } }));
    foreach (var profile in new[] { stale, deadPort }) {
      using (var c = new ConnectorRun(connector, args("clipworks", profile, false, ""))) {
        c.Send(Initialize);
        c.Send("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
        c.Send("[{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"ping\"}]");
        bool answered = Str(c.Reply(1), "result", "serverInfo", "name") == "works-test" && Str(c.Reply(2), "result", "tools", 0, "name") == "shipped_tool" && c.Batch(3) != null;
        Thread.Sleep(1000);
        Check(profile == stale ? "agent.json from an app that has exited (dead pid) counts as closed: answered here, nothing started"
                               : "agent.json with a live pid but nothing on its port counts as closed: answered here, nothing started",
          answered && Launches(profile) == 0 && c.Close(5000), c.Last);
      }
    }

    // Arguments for the app with spaces, quotes, a trailing backslash and an empty one, which must reach it whole.
    string[] odd = { "say \"hi\" there", @"C:\a folder\", "", "x\\\\\"y" };
    string oddLine = string.Join(" ", Array.ConvertAll(odd, Arg));
    Func<string, string[]> given = delegate(string profile) {
      var list = new List<string> { "--profile", profile, "--lifetime", "120" };
      list.AddRange(odd);
      return list.ToArray();
    };

    Console.WriteLine("-- Works Connector: tools/call starts the app");
    string launch = folder("launch");
    using (var c = new ConnectorRun(connector, args("clipworks", launch, false, oddLine))) {
      c.Send(Initialize);
      c.Reply(1);
      c.Send("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{\"text\":\"hi\"}}}");
      Check("a tools/call starts the closed app and passes on its real answer, with the AI app's name", Text(c.Reply(2, 40000)) == "live echo hi from test-client" && Launches(launch) == 1, c.Last);
      Check("the app gets its arguments as given, odd ones whole, and runs in no package", GotArgs(launch, given(launch)) && Str(ReadJson(Path.Combine(launch, "process.json")), "package") == "",
        File.Exists(Path.Combine(launch, "process.json")) ? File.ReadAllText(Path.Combine(launch, "process.json")) : "no process.json");
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/list\"}");
      Check("once the app is open, other messages go to it", Str(c.Reply(3), "result", "tools", 0, "name") == "live_tool", c.Last);
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"slow\",\"arguments\":{}}}");
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{\"text\":\"quick\"}}}");
      var slow = c.Reply(4);
      Check("calls run side by side, and each answer keeps its id", Text(slow) == "live slow" && Text(c.Reply(5)) == "live echo quick from test-client"
        && c.IndexOf(o => ConnectorRun.HasId(o, 5)) < c.IndexOf(o => ConnectorRun.HasId(o, 4)), c.Last);
      int before = c.Lines.Count;
      c.Send("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/roots/list_changed\"}");
      Thread.Sleep(500);
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"tools/call\",\"params\":{\"name\":\"seen\",\"arguments\":{}}}");
      string seen = Text(c.Reply(6));
      Check("a notification goes to the open app, and nothing comes back for it", seen != null && seen.Contains("notifications/roots/list_changed") && c.Lines.Count == before + 1, seen);
      c.Send("[{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/list\"},{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"ping\"}]");
      var relayed = c.Batch(7);
      Check("a batch goes to the open app as it is", relayed != null && relayed.Length == 2 && Str(relayed[0], "result", "tools", 0, "name") == "live_tool" && ConnectorRun.HasId(relayed[1], 8), c.Last);
      Check("only one copy of the app was ever started", Launches(launch) == 1);
      Check("closing stdin ends the connector, and the app it started stays open", c.Close(5000) && FakeAlive(launch));
    }
    var agent = ReadJson(Path.Combine(launch, "agent.json"));
    var tokens = new List<string> { Json.Str(agent, "token") };   // the real ones, to look for in the logs at the end
    agent["token"] = "not-the-token";
    File.WriteAllText(Path.Combine(launch, "agent.json"), Json.Write(agent));
    using (var c = new ConnectorRun(connector, args("clipworks", launch, false, ""))) {
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{}}}");
      var refused = c.Reply(1, 20000);
      Check("an app that refuses the token gives a clear error, and no second copy", Num(refused, "error", "code") == -32000 && (Str(refused, "error", "message") ?? "").Contains("key")
        && Launches(launch) == 1, c.Last);
    }
    string batchLaunch = folder("batch-launch");
    using (var c = new ConnectorRun(connector, args("clipworks", batchLaunch, false, ""))) {
      c.Send("[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"},{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{\"text\":\"batch\"}}}]");
      var b = c.Batch(2, 40000);
      Check("a batch with a tools/call starts the closed app, then goes to it", b != null && b.Length == 2 && ConnectorRun.HasId(b[0], 1)
        && Text(b[1]) == "live echo batch from nobody" && Launches(batchLaunch) == 1, c.Last);
    }

    // Inside an AI app's MSIX package (the Claude desktop app's) the connector starts the app through its --start copy, so
    // the app runs outside the package. WORKS_TEST_PACKAGED takes that path here; on a PC where the tests themselves run
    // inside a package, every case above takes it too.
    Console.WriteLine("-- Works Connector: inside an AI app's package");
    string packaged = folder("packaged");
    using (var c = new ConnectorRun(connector, args("clipworks", packaged, false, oddLine), true)) {
      c.Send(Initialize);
      c.Reply(1);
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{\"text\":\"boxed\"}}}");
      string answer = Text(c.Reply(2, 40000));
      var starter = System.Text.RegularExpressions.Regex.Match(c.Errors, @"started FakeApp\.exe outside .+ \(through process (\d+)\)");
      Check("a tools/call starts the app through the connector's --start copy, outside the package, and passes on its answer",
        answer == "live echo boxed from test-client" && Launches(packaged) == 1 && starter.Success, c.Last);
      Check("the app gets the same arguments that way, odd ones whole, and runs in no package", GotArgs(packaged, given(packaged)) && Str(ReadJson(Path.Combine(packaged, "process.json")), "package") == "",
        File.Exists(Path.Combine(packaged, "process.json")) ? File.ReadAllText(Path.Combine(packaged, "process.json")) : "no process.json");
      Check("the --start copy has already exited", starter.Success && !Running(int.Parse(starter.Groups[1].Value)), c.Errors);
      Check("closing stdin ends the connector, and the app it started stays open", c.Close(5000) && FakeAlive(packaged));
    }
    string missing = Path.Combine(dir, "missing", "NotThere.exe"), missingProfile = folder("missing");
    string missingArgs = "--app clipworks --agent-file " + Q(Path.Combine(missingProfile, "agent.json")) + " --default-tools " + Q(shipped) + " --launch " + Q(missing);
    var refusals = new List<string>();
    foreach (bool inPackage in new[] { false, true }) {
      using (var c = new ConnectorRun(connector, missingArgs, inPackage)) {
        c.Send("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{}}}");
        refusals.Add(Str(c.Reply(1, 20000), "error", "message") ?? c.Last);
      }
    }
    Check("a program that isn't there gives the same error inside a package as outside", refusals[0] == refusals[1] && refusals[0].StartsWith("ClipWorks couldn't be started ("),
      string.Join(" / ", refusals));

    Console.WriteLine("-- Works Connector: an open app");
    string sse = folder("sse");
    using (StartFake(fake, sse, "--sse")) { }
    using (var c = new ConnectorRun(connector, args("clipworks", sse, false, ""))) {
      c.Send(Initialize);
      Check("initialize goes to the open app", Str(c.Reply(1), "result", "serverInfo", "name") == "fake-live", c.Last);
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{\"text\":\"streamed\"}}}");
      var streamed = c.Reply(2);
      int progress = c.IndexOf(o => Str(o, "method") == "notifications/progress"), answer = c.IndexOf(o => ConnectorRun.HasId(o, 2));
      Check("an event-stream answer comes back as one JSON line (its data: lines joined), after the app's progress notification",
        Text(streamed) == "live echo streamed from test-client" && progress >= 0 && progress < answer, c.Last);
      Check("the connector started nothing: the app was already open", Launches(sse) == 1);
    }
    string busy = folder("busy");
    using (StartFake(fake, busy, "--slow-health 2")) { }
    using (var c = new ConnectorRun(connector, args("clipworks", busy, false, ""))) {
      var clock = Stopwatch.StartNew();
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{\"text\":\"busy\"}}}");
      var waited = c.Reply(1, 45000);
      Check("a busy app (live pid, /health slower than 5 s) is waited for, and no second copy starts", Text(waited) == "live echo busy from nobody"
        && clock.Elapsed.TotalSeconds >= 9 && Launches(busy) == 1, clock.Elapsed.TotalSeconds.ToString("0.0") + " s; " + c.Last);
    }
    string slowStart = folder("slow-start");
    using (var c = new ConnectorRun(connector, args("clipworks", slowStart, false, "--start-delay 36"))) {
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{\"text\":\"first\"}}}");
      var gaveUp = c.Reply(1, 60000);
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{\"text\":\"second\"}}}");
      var second = c.Reply(2, 70000);
      Check("a slow cold start: the first call gives up after 30 s, and the next call waits for the app that is still starting instead of starting a second copy",
        Num(gaveUp, "error", "code") == -32000 && (Str(gaveUp, "error", "message") ?? "").Contains("30 seconds") && Text(second) == "live echo second from nobody" && Launches(slowStart) == 1,
        Launches(slowStart) + " starts; " + c.Last);
    }

    Console.WriteLine("-- Works Connector: VoxWorks with AI access off");
    string off = folder("ai-off");
    using (var c = new ConnectorRun(connector, args("voxworks", off, true, ""))) {
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}");
      Check("with no agent-tools.json, tools/list is empty", Dig(c.Reply(1), "result", "tools") is object[] && ((object[])Dig(c.Reply(1), "result", "tools")).Length == 0, c.Last);
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{}}}");
      Check("and a tools/call says AI access is off", Str(c.Reply(2), "error", "message") == "AI access is off in VoxWorks. Turn it on in VoxWorks' Settings, then try again.", c.Last);
      c.Send("[{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\"}},{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"ping\"}]");
      var b = c.Batch(3);
      Check("in a batch too, with its other messages answered", b != null && b.Length == 2 && Num(b[0], "error", "code") == -32000 && Dig(b[1], "result") != null, c.Last);
      Thread.Sleep(1000);
      Check("VoxWorks isn't started while AI access is off", Launches(off) == 0);
      File.WriteAllText(Path.Combine(off, "agent-tools.json"), Json.Write(new Dictionary<string, object> { { "version", "0.6.0" }, { "tools", new object[] { Tool("saved_tool") } } }));
      c.Send("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/list\"}");
      Check("once VoxWorks writes agent-tools.json (AI access on), its tools are listed", Str(c.Reply(5), "result", "tools", 0, "name") == "saved_tool", c.Last);
    }

    Console.WriteLine("-- Works Connector: the program");
    using (var c = new ConnectorRun(connector, args("clipworks", closed, false, ""))) Check("an AI app closing stdin straight away ends it", c.Close(5000));
    using (var c = new ConnectorRun(connector, "--app clipworks")) {
      Check("missing arguments: it says how to call it on stderr and exits", c.P.WaitForExit(5000) && c.P.ExitCode == 2 && WaitUntil(delegate { return c.Errors.Contains("Usage:"); }), c.Errors);
    }
    Check("stdout carries only JSON-RPC messages", ConnectorRun.AllLines.Count > 0 && ConnectorRun.AllLines.TrueForAll(delegate(string l) {
      try { object o = Json.Read(l); var a = o as object[]; return Array.TrueForAll(a ?? new[] { o }, e => e is Dictionary<string, object> && Str(e, "jsonrpc") == "2.0"); } catch (Exception) { return false; }
    }));
    string logs;
    lock (ConnectorRun.AllErrors) logs = ConnectorRun.AllErrors.ToString();
    foreach (var profile in new[] { batchLaunch, sse, busy }) tokens.Add(Json.Str(ReadJson(Path.Combine(profile, "agent.json")), "token"));
    Check("it logs to stderr and never logs a token", logs.Contains("works-connector") && tokens.TrueForAll(t => t != null && t.Length == 32) && !tokens.Exists(t => logs.Contains(t)),
      string.Join(", ", tokens.ConvertAll(t => t == null ? "missing" : t.Length + " chars")));
    Check("the connector is a windows program, so it never has a console", Subsystem(connector) == 2, "subsystem " + Subsystem(connector));
    CloseUnder(dir);
    Check("every fake app has stopped", !Array.Exists(Process.GetProcessesByName("FakeApp"), p => { try { return Under(p.MainModule.FileName, dir); } catch (Exception) { return false; } }));
  }

  // One canned answer of a plain socket server: its status line and headers, then the first `Send` bytes of `Body`, after
  // which the connection closes cleanly (whether or not the whole body was sent).
  class Canned { public string Head; public byte[] Body; public int Send; }

  // The whole file (200), stopping after `send` bytes.
  static Canned Whole(byte[] file, string etag, int send) {
    return new Canned { Head = "HTTP/1.1 200 OK\r\nContent-Type: application/zip\r\nContent-Length: " + file.Length + "\r\nETag: " + etag, Body = file, Send = send };
  }

  // The rest of the file from byte `from` (206), all of it.
  static Canned Rest(byte[] file, int from, string etag) {
    var body = new byte[file.Length - from];
    Array.Copy(file, from, body, 0, body.Length);
    return new Canned { Head = "HTTP/1.1 206 Partial Content\r\nContent-Type: application/zip\r\nContent-Length: " + body.Length
      + "\r\nContent-Range: bytes " + from + "-" + (file.Length - 1) + "/" + file.Length + "\r\nETag: " + etag, Body = body, Send = body.Length };
  }

  // Downloads through a server that gives one canned answer per connection, in order; the request heads it got land in
  // `heads`. Returns the SHA-256 the download returned, or null with the error in `message`.
  static string Fetch(List<Canned> answers, string file, List<string> heads, out string message) {
    heads.Clear();
    message = null;
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    new Thread(delegate() {
      foreach (var a in answers) {
        try {
          using (var client = listener.AcceptTcpClient())
          using (var s = client.GetStream()) {
            var buf = new byte[4096];
            var seen = new StringBuilder();
            while (!seen.ToString().Contains("\r\n\r\n")) { int n = s.Read(buf, 0, buf.Length); if (n <= 0) break; seen.Append(Encoding.ASCII.GetString(buf, 0, n)); }
            lock (heads) heads.Add(seen.ToString());
            var head = Encoding.ASCII.GetBytes(a.Head + "\r\nConnection: close\r\n\r\n");
            s.Write(head, 0, head.Length);
            s.Write(a.Body, 0, Math.Min(a.Send, a.Body.Length));
            s.Flush();
          }
        } catch (Exception) { }
      }
    }) { IsBackground = true }.Start();
    try {
      string at = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
      var client = new ReleaseClient(at, "test") { RetryWait = 0 };
      return client.Download(new Release { ZipUrl = at + "/ClipWorks.zip" }, file, delegate { }, delegate { return false; });
    } catch (HubException ex) {
      message = ex.Message;
      return null;
    } finally {
      listener.Stop();
    }
  }

  static string ShaOf(byte[] bytes) { using (var h = System.Security.Cryptography.SHA256.Create()) return Sha.Hex(h.ComputeHash(bytes)); }

  // The fake app, started by the test itself (as if the user had opened it), once its agent.json is there.
  static Process StartFake(string fake, string profile, string extra) {
    var p = Process.Start(new ProcessStartInfo(fake, "--profile " + Q(profile) + " --lifetime 120 " + extra) { UseShellExecute = false, CreateNoWindow = true });
    WaitUntil(delegate { return File.Exists(Path.Combine(profile, "agent.json")); });
    return p;
  }

  // An AI bridge: the app's own program running a script, with ELECTRON_RUN_AS_NODE, no window (the stand-in
  // just waits, as a bridge with nothing to do does).
  static Process StartBridge(string exe, string script) {
    var psi = new ProcessStartInfo(exe, Q(script)) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe) };
    psi.EnvironmentVariables["ELECTRON_RUN_AS_NODE"] = "1";
    return Process.Start(psi);
  }

  // Ends a program the test started itself, if it's still running.
  static void End(Process p) {
    try { if (!p.HasExited) { p.Kill(); p.WaitForExit(5000); } } catch (Exception) { }
    p.Dispose();
  }

  static int Launches(string profile) {
    string f = Path.Combine(profile, "launches.txt");
    return File.Exists(f) ? Array.FindAll(File.ReadAllLines(f), l => l.Trim() != "").Length : 0;
  }

  static bool FakeAlive(string profile) {
    var d = ReadJson(Path.Combine(profile, "agent.json"));
    try { using (var p = Process.GetProcessById((int)Json.Long(d, "pid"))) return !p.HasExited; } catch (Exception) { return false; }
  }

  // The PE header's subsystem: 2 is a windows program (no console), 3 a console program.
  static int Subsystem(string exe) {
    byte[] b = File.ReadAllBytes(exe);
    int pe = BitConverter.ToInt32(b, 0x3C);
    return BitConverter.ToUInt16(b, pe + 24 + 68);
  }

  static Dictionary<string, object> Tool(string name) {
    return new Dictionary<string, object> { { "name", name }, { "description", "A test tool" }, { "inputSchema", new Dictionary<string, object> { { "type", "object" } } } };
  }

  static string Q(string s) { return "\"" + s + "\""; }

  // One argument on a command line by Windows' rules, so a value with spaces, quotes or backslashes arrives whole.
  static string Arg(string s) {
    if (s.Length > 0 && s.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return s;
    var sb = new StringBuilder("\"");
    int slashes = 0;
    foreach (char ch in s) {
      if (ch == '\\') { slashes++; continue; }
      sb.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes).Append(ch);
      slashes = 0;
    }
    return sb.Append('\\', slashes * 2).Append('"').ToString();
  }

  // The arguments the fake app was started with (its process.json) are exactly these.
  static bool GotArgs(string profile, string[] expected) {
    var got = Dig(ReadJson(Path.Combine(profile, "process.json")), "args") as object[];
    if (got == null || got.Length != expected.Length) return false;
    for (int i = 0; i < got.Length; i++) if (!(got[i] is string) || (string)got[i] != expected[i]) return false;
    return true;
  }

  // One check as the window makes it (every app, then BaseWorks), its answers handed to the window as its own would be.
  static void CheckGitHub(HubForm form, HubCore core) {
    var found = new Dictionary<string, Release>();
    foreach (var a in Catalog.Apps) found[a.Id] = core.GitHub.Check(a);
    form.Record(found, core.GitHub.Check(Catalog.Hub));
  }

  // How many whole minutes after the last check the window checks again ("early" if it would a moment before that).
  static string DueAfter(HubForm form) {
    for (int m = 1; m <= 60; m++)
      if (form.CheckDue(form.LastCheck.AddMinutes(m))) return form.CheckDue(form.LastCheck.AddMinutes(m - 0.01)) ? "early" : m.ToString();
    return "never";
  }

  static bool Running(int pid) {
    try { using (var p = Process.GetProcessById(pid)) return !p.HasExited; } catch (ArgumentException) { return false; }
  }

  // Steps into parsed JSON: a string is an object's key, a number an array's index. Null when the path isn't there.
  static object Dig(object o, params object[] path) {
    foreach (var step in path) {
      if (step is string) { var d = o as Dictionary<string, object>; object v; if (d == null || !d.TryGetValue((string)step, out v)) return null; o = v; }
      else { var a = o as object[]; int i = (int)step; if (a == null || i >= a.Length) return null; o = a[i]; }
    }
    return o;
  }

  static string Str(object o, params object[] path) { object v = Dig(o, path); return v == null ? null : Convert.ToString(v); }
  static long Num(object o, params object[] path) { object v = Dig(o, path); try { return v == null ? 0 : Convert.ToInt64(v); } catch (Exception) { return 0; } }
  static string Text(object reply) { return Str(reply, "result", "content", 0, "text"); }
  static bool Empty(object o, params object[] path) { var a = Dig(o, path) as object[]; return a != null && a.Length == 0; }
  static bool SameFile(string file, byte[] bytes) { try { return Equal(File.ReadAllBytes(file), bytes); } catch (Exception) { return false; } }
  static bool Equal(byte[] a, byte[] b) { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }

  static void RenderSized(HubForm form, string dir, string name, int w, int h) {
    using (var bmp = new Bitmap(w, h)) {
      using (var g = Graphics.FromImage(bmp)) form.RenderTo(g, new SizeF(w, h));
      bmp.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
    }
  }

  static void Render(HubForm form, string dir, string name) {
    using (var bmp = new Bitmap(1040, 640)) {
      using (var g = Graphics.FromImage(bmp)) form.RenderTo(g, new SizeF(1040, 640));
      bmp.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
    }
  }

  static bool WaitForTitle(Process p, string text) {
    return WaitUntil(delegate { p.Refresh(); return !p.HasExited && p.MainWindowTitle.Contains(text); });
  }

  static bool WaitUntil(Func<bool> done) {
    var until = DateTime.UtcNow.AddSeconds(10);
    while (DateTime.UtcNow < until) { if (done()) return true; Thread.Sleep(100); }
    return false;
  }

  static string Title(Process p) { try { p.Refresh(); return p.HasExited ? "exited" : "title: " + p.MainWindowTitle; } catch (Exception ex) { return ex.Message; } }

  static Dictionary<string, object> ReadJson(string file) { try { return Json.Parse(File.ReadAllText(file)); } catch (Exception) { return null; } }

  static bool Under(string path, string dir) { return Path.GetFullPath(path).StartsWith(Path.GetFullPath(dir).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }

  // The test server stops and starts again on the same port ("GitHub unreachable"). A port from Windows' ephemeral range
  // (49152 and up) can be handed to another connection in between, so it uses a free one below that range instead.
  static int ServerPort() {
    for (int port = 47700; port < 48000; port++) {
      try { var l = new TcpListener(IPAddress.Loopback, port); l.Start(); l.Stop(); return port; } catch (SocketException) { }
    }
    return FreePort();
  }

  static int FreePort() {
    var l = new TcpListener(IPAddress.Loopback, 0);
    l.Start();
    int port = ((IPEndPoint)l.LocalEndpoint).Port;
    l.Stop();
    return port;
  }

  // Closes the stand-in programs this run started (only those inside the test folder), forcing them only if they hang.
  static void CloseUnder(string dir) {
    string prefix = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
    foreach (var name in ProgramNames)
      foreach (var p in Process.GetProcessesByName(name))
        using (p) {
          try {
            if (!p.MainModule.FileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!p.CloseMainWindow() || !p.WaitForExit(3000)) p.Kill();   // no window to ask (the connector, the fake app), or it hangs
            p.WaitForExit(3000);
          } catch (Exception) { }
        }
  }
}

// A connector run the way an AI app runs it: stdin and stdout are pipes, stderr is collected, no window. Every line and
// every log line of every run is kept too, for the checks that cover all runs.
class ConnectorRun : IDisposable {
  public static readonly List<string> AllLines = new List<string>();
  public static readonly StringBuilder AllErrors = new StringBuilder();
  public readonly Process P;
  readonly StreamWriter input;
  readonly List<string> lines = new List<string>();
  readonly StringBuilder errors = new StringBuilder();
  readonly Thread reader, errorReader;

  // packaged: the connector acts as it does inside an AI app's MSIX package (WORKS_TEST_PACKAGED=1).
  public ConnectorRun(string exe, string args, bool packaged = false) {
    var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
      RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
    if (packaged) psi.EnvironmentVariables["WORKS_TEST_PACKAGED"] = "1";
    P = Process.Start(psi);
    input = new StreamWriter(P.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
    reader = new Thread(delegate() {
      string l;
      while ((l = P.StandardOutput.ReadLine()) != null) { lock (lines) lines.Add(l); lock (AllLines) AllLines.Add(l); }
    }) { IsBackground = true };
    errorReader = new Thread(delegate() {
      string l;
      while ((l = P.StandardError.ReadLine()) != null) { lock (errors) errors.AppendLine(l); lock (AllErrors) AllErrors.AppendLine(l); }
    }) { IsBackground = true };
    reader.Start();
    errorReader.Start();
  }

  public void Send(string json) { try { input.Write(json + "\n"); } catch (IOException) { } }
  public List<string> Lines { get { lock (lines) return new List<string>(lines); } }
  public string Errors { get { lock (errors) return errors.ToString(); } }
  public string Last { get { var l = Lines; return (l.Count == 0 ? "(nothing on stdout)" : l[l.Count - 1]) + " | stderr: " + Errors.Trim(); } }

  // The first line (as JSON) that matches, waiting up to ms for it; null if none came.
  public object Wait(Func<object, bool> match, int ms) {
    var until = DateTime.UtcNow.AddMilliseconds(ms);
    while (true) {
      foreach (var l in Lines) {
        object o;
        try { o = Json.Read(l); } catch (Exception) { continue; }
        if (match(o)) return o;
      }
      if (DateTime.UtcNow > until) return null;
      Thread.Sleep(25);
    }
  }

  public int IndexOf(Func<object, bool> match) {
    var all = Lines;
    for (int i = 0; i < all.Count; i++) { try { if (match(Json.Read(all[i]))) return i; } catch (Exception) { } }
    return -1;
  }

  public Dictionary<string, object> Reply(object id, int ms = 10000) { return Wait(o => HasId(o, id), ms) as Dictionary<string, object>; }
  public object[] Batch(object id, int ms = 10000) { return Wait(o => { var a = o as object[]; return a != null && Array.Exists(a, e => HasId(e, id)); }, ms) as object[]; }

  public static bool HasId(object o, object id) {
    var d = o as Dictionary<string, object>;
    object v;
    return d != null && d.TryGetValue("id", out v) && v != null && (v is string) == (id is string) && Convert.ToString(v) == Convert.ToString(id);
  }

  // Closes stdin, as an AI app does when it's done, and waits for the connector to exit.
  public bool Close(int ms) { try { input.Close(); } catch (Exception) { } return P.WaitForExit(ms); }

  public void Dispose() {
    try { if (!P.HasExited) P.Kill(); } catch (Exception) { }
    reader.Join(2000);
    errorReader.Join(2000);
    P.Dispose();
  }
}

// A window made the way test mode makes BaseWorks': a tool window off every monitor that never takes the focus.
class HiddenWindow : System.Windows.Forms.Form {
  public HiddenWindow() {
    FormBorderStyle = System.Windows.Forms.FormBorderStyle.None;
    StartPosition = System.Windows.Forms.FormStartPosition.Manual;
    Location = new Point(-32000, -32000);
    Size = new Size(200, 120);
  }
  protected override System.Windows.Forms.CreateParams CreateParams {
    get { var cp = base.CreateParams; cp.ExStyle = TestMode.Hide(cp.ExStyle); return cp; }
  }
  protected override bool ShowWithoutActivation { get { return true; } }
}

// Every top-level window while the tests run. A window of a program this run started (anything under the project folder)
// must never be on a monitor, have a taskbar button or have the focus, and no console window may open. Windows that were
// already there when the run began (the console the tests were started from, say) don't count.
class WindowWatch {
  delegate bool EnumProc(IntPtr hwnd, IntPtr param);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr param);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
  [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
  [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
  [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
  [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder s, ref int n);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  struct Rect { public int Left, Top, Right, Bottom; }

  readonly string root;
  readonly HashSet<IntPtr> before = new HashSet<IntPtr>();
  readonly Dictionary<int, string> programs = new Dictionary<int, string>();
  readonly List<string> problems = new List<string>();
  readonly HashSet<string> reported = new HashSet<string>();
  readonly Rectangle[] screens;
  readonly EnumProc each;   // held here so the collector leaves it alone while Windows calls it
  readonly Thread thread;
  volatile bool stop;
  public int Looks;

  public WindowWatch(string project, int pauseMs = 30) {
    root = Path.GetFullPath(project).TrimEnd('\\') + "\\";
    screens = Array.ConvertAll(System.Windows.Forms.Screen.AllScreens, s => s.Bounds);
    EnumWindows(delegate(IntPtr h, IntPtr p) { before.Add(h); return true; }, IntPtr.Zero);
    each = Look;
    thread = new Thread(delegate() { while (!stop) { EnumWindows(each, IntPtr.Zero); Looks++; Thread.Sleep(pauseMs); } }) { IsBackground = true };
    thread.Start();
  }

  public List<string> Stop() {
    stop = true;
    thread.Join();
    EnumWindows(each, IntPtr.Zero);
    lock (problems) return new List<string>(problems);
  }

  bool Look(IntPtr h, IntPtr param) {
    if (before.Contains(h) || !IsWindowVisible(h)) return true;
    int pid;
    GetWindowThreadProcessId(h, out pid);
    string cls = Get(h, true);
    if (cls == "ConsoleWindowClass" || cls == "CASCADIA_HOSTING_WINDOW_CLASS") Report(h, pid, cls, "a console window opened");
    if (Ours(pid) == null) return true;
    Rect r;
    GetWindowRect(h, out r);
    var rect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    if (Array.Exists(screens, s => s.IntersectsWith(rect))) Report(h, pid, cls, "was on a monitor");
    int ex = GetWindowLong(h, -20);   // GWL_EXSTYLE: WS_EX_APPWINDOW always has a taskbar button, WS_EX_TOOLWINDOW never
    if (ex == 0 && !IsWindow(h)) return true;   // closed since IsWindowVisible: a gone window reads as no styles at all, which isn't what it had
    if ((ex & 0x40000) != 0 || ((ex & 0x80) == 0 && GetWindow(h, 4) == IntPtr.Zero)) Report(h, pid, cls, "had a taskbar button (extended style 0x" + ex.ToString("x") + ")");
    if (GetForegroundWindow() == h) Report(h, pid, cls, "had the focus");
    return true;
  }

  // The program's path when it's one of this project's (under build\ or local-test\), else null.
  string Ours(int pid) {
    string path;
    if (programs.TryGetValue(pid, out path)) return path;
    path = null;
    IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
    if (h != IntPtr.Zero) {
      var sb = new StringBuilder(1024);
      int n = sb.Capacity;
      if (QueryFullProcessImageName(h, 0, sb, ref n) && sb.ToString().StartsWith(root, StringComparison.OrdinalIgnoreCase)) path = sb.ToString();
      CloseHandle(h);
    }
    programs[pid] = path;
    return path;
  }

  void Report(IntPtr h, int pid, string cls, string what) {
    if (!reported.Add(h + what)) return;
    lock (problems) problems.Add("\"" + Get(h, false) + "\" (" + cls + ", " + Path.GetFileName(Ours(pid) ?? "process " + pid) + ") " + what);
  }

  static string Get(IntPtr h, bool className) {
    var sb = new StringBuilder(256);
    if (className) GetClassName(h, sb, sb.Capacity); else GetWindowText(h, sb, sb.Capacity);
    return sb.ToString();
  }
}
