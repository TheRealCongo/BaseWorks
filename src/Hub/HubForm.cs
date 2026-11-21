// BaseWorks' window: "list and details". The apps run down the left; the chosen app's state and actions fill the right.
// It is painted by hand in the Spine frame (spine, top bar, toolbar, panels, status bar), and the clickable areas are collected while painting.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

class HubForm : Form {
  // The Spine frame: a 64 px spine in the app colour, then a 42 px top bar, a 38 px toolbar, the panels and a 26 px status bar.
  const float SpineW = 64, TopH = 42, ToolH = 38, StatusH = 26, Gap = 8, ListW = 280, RowH = 56;

  enum Look { Primary, Fill, Danger, Outline, Plain, PlainDanger }
  class Hot { public RectangleF R; public string Key; public Action Click; }
  class Job { public volatile string Label; public long Got, Total; public volatile bool Cancel, CanCancel; }
  class Ask { public string Title, Text, Yes, No; public bool Danger; public Action OnYes; public List<Welcome.Step> Tour; public int Step; public List<ModelRow> Models; public Hardware Hw; }
  class ModelRow { public AiModel Model; public string Why; public bool Here, On; }

  readonly HubCore core;
  readonly string problem;
  public readonly Dictionary<string, Release> Releases = new Dictionary<string, Release>();
  readonly Dictionary<string, Job> jobs = new Dictionary<string, Job>();
  readonly Dictionary<string, string> errors = new Dictionary<string, string>();
  readonly List<Hot> hots = new List<Hot>();
  readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
  public Release HubRelease;
  public DateTime LastCheck = DateTime.MinValue;
  AppInfo selected;
  bool aiPage;                                   // the AI apps page instead of the selected app
  bool settingsPage;                             // the Settings page (theme, help) instead of the apps
  readonly Dictionary<string, KeyValuePair<RectangleF, string>> tips = new Dictionary<string, KeyValuePair<RectangleF, string>>();
  List<AiRow> aiRows;                            // the AI apps as last read (null until then)
  string aiBusy, aiMessage;                      // the AI app being changed; what the last change said
  bool aiConnecting, aiBad, aiReading;
  string openAfter, hover, pressed, hubError;
  string setupSuite, setupApps, setupError;   // the folder question's answers so far, until Continue saves them
  Ask ask;
  Action primary;
  bool checking;
  int failedChecks;   // checks in a row that didn't get every answer
  float S = 1f;
  DateTime lastRepaint;

  // focus: the app to show first; openWanted: the window came from a shortcut, so Update also opens the app.
  public HubForm(HubCore core, string problem, string focus, bool openWanted) {
    this.core = core; this.problem = problem;
    selected = Catalog.Find(focus ?? "");
    if (selected == null || selected == Catalog.Hub) selected = Catalog.Apps[0];
    aiPage = focus == AiPage;
    if (openWanted && focus != null) openAfter = selected.Id;
    Text = "BaseWorks";
    if (core != null && core.Settings.Theme != null) Theme.Apply(core.Settings.Theme);   // no saved theme: the one already set (Light at start)
    FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.CenterScreen; KeyPreview = true; BackColor = Theme.Bg;
    if (TestMode.Offscreen) { StartPosition = FormStartPosition.Manual; Location = new Point(-32000, -32000); }
    SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
    using (var g = Graphics.FromHwnd(IntPtr.Zero)) S = g.DpiX / 96f;
    ClientSize = Size.Round(new SizeF(1040 * S, 640 * S));
    MinimumSize = Size.Round(new SizeF(900 * S, 600 * S));
    timer.Interval = 30000;
    timer.Tick += delegate { Invalidate(); if (CheckDue(DateTime.Now)) Check(); };
    if (core != null) { setupSuite = core.SuiteFolder; setupApps = core.Root; }
  }

  public float UiScale { get { return S; } set { S = value; } }

  // For the tests, which paint the window into a picture without showing it.
  public void Select(string id) { var a = Catalog.Find(id); if (a != null && a != Catalog.Hub) { selected = a; aiPage = false; settingsPage = false; } }
  public void ShowAiApps(List<AiRow> rows, string message, bool bad) { aiPage = true; aiRows = rows; aiMessage = message; aiBad = bad; }
  public bool OnAiPage { get { return aiPage; } }
  public void ShowJob(string id, string label, long got, long total) { jobs[id] = new Job { Label = label, Got = got, Total = total, CanCancel = true }; }
  public void ShowError(string id, string message) { errors[id] = message; }
  public string ConnectionText { get { Color dot; return Connection(out dot); } }

  protected override CreateParams CreateParams {
    get {
      var cp = base.CreateParams;
      cp.Style |= 0x00020000 | 0x00010000 | 0x00080000;   // minimise box, maximise box, system menu: the taskbar button and Win+arrow keys work
      cp.ClassStyle |= 0x00020000;                         // a drop shadow
      if (TestMode.Offscreen) cp.ExStyle = TestMode.Hide(cp.ExStyle);   // the tests: no taskbar button, no focus
      return cp;
    }
  }

  protected override bool ShowWithoutActivation { get { return TestMode.Offscreen; } }

  protected override void OnShown(EventArgs e) {
    base.OnShown(e);
    if (core == null) return;
    Background(delegate { try { core.RefreshShortcuts(); } catch (Exception) { } });
    Check();
    if (aiPage) ReadAiApps();
    timer.Start();
    ShowWelcome(Welcome.BuiltIn());
    ShowWhatsNew(Changelog.BuiltIn());
  }

  // The first time BaseWorks opens, right after the folders are chosen: a short tour, step by step, that Skip tour
  // (or Esc) ends at any step. Once only.
  public void ShowWelcome(string welcome) {
    var steps = core.TakeWelcome(welcome);
    if (steps == null) return;
    ask = new Ask { Title = "Welcome to BaseWorks", Tour = steps };
    Invalidate();
  }

  public void TourStep(int step) { if (ask != null && ask.Tour != null) ask.Step = step; }   // for the tests' pictures

  void TourMove(int by) {
    if (ask == null || ask.Tour == null) return;
    int s = ask.Step + by;
    if (s >= ask.Tour.Count) ask = null;
    else if (s >= 0) ask.Step = s;
    Invalidate();
  }

  // BaseWorks' own notes the first time it opens after updating itself, in the window's question box, once.
  public void ShowWhatsNew(string changelog) {
    var notes = core.TakeWhatsNew(changelog);
    if (notes == null) return;
    var lines = new List<string>();
    foreach (var s in notes) foreach (var l in s.Lines) lines.Add("•  " + l);
    ask = new Ask { Title = "What's new in BaseWorks " + core.HubVersion, Text = string.Join("\n", lines), Yes = "Got it", OnYes = delegate { } };
    Invalidate();
  }

  protected override void OnActivated(EventArgs e) {
    base.OnActivated(e);
    if (core != null && LastCheck != DateTime.MinValue && (DateTime.Now - LastCheck).TotalMinutes >= 5) Check();
    if (aiPage) ReadAiApps();   // an AI app may have been installed or changed meanwhile
  }

  protected override void OnFormClosed(FormClosedEventArgs e) { timer.Stop(); base.OnFormClosed(e); }

  // ---------------------------------------------------------------------------------------------- work
  void Background(ThreadStart work) {
    var t = new Thread(delegate() {
      try { work(); } catch (Exception ex) { string m = ex.Message; Ui(delegate { errors[selected.Id] = m; Invalidate(); }); }
    });
    t.IsBackground = true;
    t.SetApartmentState(ApartmentState.STA);   // shortcuts go through a COM object
    t.Start();
  }

  void Ui(MethodInvoker action) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(action); } catch (Exception) { } }

  void Repaint() {
    var now = DateTime.UtcNow;
    if ((now - lastRepaint).TotalMilliseconds < 80) return;
    lastRepaint = now;
    Ui(delegate { Invalidate(); });
  }

  Release ReleaseOf(AppInfo a) { Release r; return Releases.TryGetValue(a.Id, out r) ? r : null; }

  // Asks GitHub about every app and BaseWorks. Once one answer says it can't be reached, the rest say the same.
  public void Check() {
    if (core == null || checking) return;
    checking = true;
    Invalidate();
    Background(delegate {
      var found = new Dictionary<string, Release>();
      Release offline = null, hub = null;
      try {
        foreach (var a in Catalog.Apps) {
          var r = offline ?? core.GitHub.Check(a);
          if (r.State == ReleaseState.Offline) offline = r;
          found[a.Id] = r;
        }
        hub = offline ?? core.GitHub.Check(Catalog.Hub);
        core.ReloadState();
      } finally {
        Ui(delegate { Record(found, hub); });
      }
    });
  }

  // A check's answers (the tests hand it theirs). A check that didn't get every answer (GitHub unreachable, or an
  // error for BaseWorks or an app) is tried again sooner: after 2, 5, then 10 minutes while it keeps failing, then every 30
  // as usual. A check that gets every answer goes back to every 30.
  public void Record(Dictionary<string, Release> found, Release hub) {
    foreach (var kv in found) Releases[kv.Key] = kv.Value;
    if (hub != null) HubRelease = hub;
    bool failed = hub == null || NoAnswer(hub);
    foreach (var r in found.Values) if (NoAnswer(r)) failed = true;
    failedChecks = failed ? failedChecks + 1 : 0;
    LastCheck = DateTime.Now; checking = false;
    Invalidate();
  }

  static bool NoAnswer(Release r) { return r.State == ReleaseState.Offline || r.State == ReleaseState.Failed; }

  static readonly int[] CheckEvery = { 30, 2, 5, 10, 30 };   // minutes, by checks failed in a row

  public bool CheckDue(DateTime now) { return (now - LastCheck).TotalMinutes >= CheckEvery[Math.Min(failedChecks, CheckEvery.Length - 1)]; }

  // Installing ClipWorks first checks this PC and asks which AI models to download with it (the question its own installer
  // asks). Only models this PC can run can be ticked; CONFIRM starts the download.
  void ChooseModels(AppInfo a) {
    jobs[a.Id] = new Job { Label = "Checking this PC" }; errors.Remove(a.Id);
    Invalidate();
    Background(delegate {
      var hw = Hardware.Check();
      Ui(delegate { jobs.Remove(a.Id); AskModels(a, hw); });
    });
  }

  public void AskModels(AppInfo a, Hardware hw) {
    var rows = new List<ModelRow>();
    foreach (var m in StudioModels.All) {
      var row = new ModelRow { Model = m, Why = StudioModels.WhyNot(m, hw), Here = StudioModels.Here(m, core.StudioModelsDir) };
      row.On = row.Why == "" && !row.Here;   // what this PC can run starts ticked, as in ClipWorks' installer
      rows.Add(row);
    }
    ask = new Ask { Title = "AI models for " + a.Title, Models = rows, Hw = hw, Yes = "Confirm", No = "Cancel",
      OnYes = delegate { Install(a, false, rows.FindAll(delegate(ModelRow r) { return r.On; }).ConvertAll<AiModel>(delegate(ModelRow r) { return r.Model; })); } };
    Invalidate();
  }

  void Install(AppInfo a, bool reopen) { Install(a, reopen, null); }

  void Install(AppInfo a, bool reopen, List<AiModel> models) {
    var r = ReleaseOf(a);
    var job = new Job { Label = "Downloading", CanCancel = true };
    jobs[a.Id] = job; errors.Remove(a.Id);
    Invalidate();
    Background(delegate {
      string error = null;
      try {
        core.Install(a, r, delegate(long got, long total) {
          job.Got = got; job.Total = total;
          if (total > 0 && got >= total) { job.Label = "Installing"; job.CanCancel = false; }
          Repaint();
        }, delegate { return job.Cancel; });
      } catch (OperationCanceledException) {
        error = "Cancelled. Nothing was changed.";
      } catch (Exception ex) {
        error = Friendly(a, ex);
      }
      // Then the AI models the user ticked. The app is installed whatever happens here: a model that doesn't arrive is
      // offered again by the app the first time one of its tools needs it.
      if (error == null && models != null && models.Count > 0) {
        job.Label = "AI models"; job.Got = 0; job.Total = 0; job.Cancel = false; job.CanCancel = true;
        Repaint();
        try {
          var failed = core.DownloadStudioModels(models, delegate(string label, long got, long total) {
            job.Label = "AI models · " + label; job.Got = got; job.Total = total; Repaint();
          }, delegate { return job.Cancel; });
          if (failed.Count > 0) error = a.Title + " is installed, but these AI models didn't download: " + string.Join(", ", failed) + ". " + a.Title + " offers each one again the first time a tool needs it.";
        } catch (OperationCanceledException) {
          error = a.Title + " is installed. The AI model downloads were stopped; " + a.Title + " offers each model the first time a tool needs it.";
        } catch (Exception ex) {
          error = a.Title + " is installed, but the AI models didn't download (" + ex.Message + "). " + a.Title + " offers each model the first time a tool needs it.";
        }
      }
      Ui(delegate {
        jobs.Remove(a.Id);
        if (error != null) errors[a.Id] = error; else if (reopen) OpenApp(a);
        Invalidate();
      });
    });
  }

  // An open app is asked to close first (never forced), then updated and opened again.
  void StartUpdate(AppInfo a) {
    var r = ReleaseOf(a);
    if (!core.IsRunning(a)) { Install(a, openAfter == a.Id); return; }
    ask = new Ask {
      Title = "Close " + a.Title + "?",
      Text = a.Title + " is open. BaseWorks asks it to close, updates it to " + r.Version + ", then opens it again. If it asks about unsaved work, answer that first.",
      Yes = "Close and update", No = "Not now",
      OnYes = delegate {
        var job = new Job { Label = "Closing " + a.Title };
        jobs[a.Id] = job; errors.Remove(a.Id);
        Invalidate();
        Background(delegate {
          bool closed = core.CloseRunning(a, 20000);
          Ui(delegate {
            jobs.Remove(a.Id);
            if (closed) Install(a, true);
            else { errors[a.Id] = a.Title + " didn't close. Save your work, close it, then update."; Invalidate(); }
          });
        });
      }
    };
    Invalidate();
  }

  void OpenApp(AppInfo a) {
    try {
      using (core.Open(a, null)) { }
      errors.Remove(a.Id);
      if (openAfter == a.Id) openAfter = null;
    } catch (Exception ex) {
      errors[a.Id] = Friendly(a, ex);
    }
    Invalidate();
  }

  public void Uninstall(AppInfo a) {
    if (core.IsRunning(a)) { errors[a.Id] = a.Title + " is open. Close it, then uninstall."; Invalidate(); return; }
    string v = core.InstalledVersion(a);
    ask = new Ask {
      Title = "Uninstall " + a.Title + "?",
      Text = "This removes " + a.Title + (v != null ? " " + v : "") + " and its shortcuts. Its program files go to the Recycle Bin; your work in " + HubCore.SuiteName + " stays.",
      Yes = "Uninstall", No = "Cancel", Danger = true,
      OnYes = delegate {
        jobs[a.Id] = new Job { Label = "Uninstalling" };
        errors.Remove(a.Id);
        Invalidate();
        Background(delegate {
          string error = null;
          try { core.Uninstall(a); } catch (Exception ex) { error = Friendly(a, ex); }
          Ui(delegate { jobs.Remove(a.Id); if (error != null) errors[a.Id] = error; Invalidate(); });
        });
      }
    };
    Invalidate();
  }

  void ShowFolder(AppInfo a, string dir) {
    try { Directory.CreateDirectory(dir); using (Process.Start("explorer.exe", "\"" + dir + "\"")) { } } catch (Exception ex) { errors[a.Id] = ex.Message; Invalidate(); }
  }

  // The folder question: Windows' own folder picker, then the Works name is added to whatever was chosen.
  void PickFolder(bool work) {
    using (var dlg = new FolderBrowserDialog()) {
      dlg.Description = work ? "Choose where to put the Works folder, which holds your work." : "Choose where to install the Works apps.";
      dlg.ShowNewFolderButton = true;
      string current = work ? setupSuite : setupApps;
      dlg.SelectedPath = Directory.Exists(current) ? current : (Path.GetDirectoryName(current) ?? "");
      if (dlg.ShowDialog(this) != DialogResult.OK) return;
      if (work) setupSuite = HubCore.Named(dlg.SelectedPath, HubCore.SuiteName); else setupApps = HubCore.Named(dlg.SelectedPath, HubCore.AppsName);
      setupError = null;
      Invalidate();
    }
  }

  void SaveFolders() {
    try { core.ChooseFolders(setupSuite, setupApps); setupError = null; ShowWelcome(Welcome.BuiltIn()); }
    catch (Exception ex) { setupError = ex.Message; }
    Invalidate();
  }

  // Downloads the new BaseWorks, puts it in place of this one, starts it, and closes this window.
  void UpdateHub() {
    var r = HubRelease;
    var job = new Job { Label = "Updating BaseWorks", CanCancel = true };
    jobs[Catalog.Hub.Id] = job; hubError = null;
    Invalidate();
    Background(delegate {
      string error = null;
      try {
        string content = core.DownloadHubUpdate(r, delegate(long got, long total) { job.Got = got; job.Total = total > 0 ? total : r.Size; Repaint(); }, delegate { return job.Cancel; });
        HubCore.ApplyHubUpdate(content, core.HubDir);
        using (Process.Start(new ProcessStartInfo(core.HubExe) { WorkingDirectory = core.HubDir, UseShellExecute = false })) { }
        Ui(delegate { Close(); });
        return;
      } catch (OperationCanceledException) {
        error = "Cancelled. BaseWorks wasn't changed.";
      } catch (Exception ex) {
        error = ex is HubException ? ex.Message : "BaseWorks couldn't update itself (" + ex.Message + ").";
      }
      Ui(delegate { jobs.Remove(Catalog.Hub.Id); hubError = error; Invalidate(); });
    });
  }

  void OpenAiApps() { aiPage = true; settingsPage = false; Invalidate(); ReadAiApps(); }

  // Reads every AI app's settings, away from the window's thread.
  void ReadAiApps() {
    if (core == null || aiReading || aiBusy != null) return;
    aiReading = true;
    Background(delegate {
      List<AiRow> rows = null;
      try { rows = AiApps.Status(core); } catch (Exception) { }
      Ui(delegate { aiReading = false; if (rows != null) aiRows = rows; Invalidate(); });
    });
  }

  // Connect / Update or Remove for one AI app, then its state read again and recorded in each app's file.
  void AiChange(AiClient c, bool connect) {
    aiBusy = c.Id; aiConnecting = connect; aiMessage = null;
    Invalidate();
    Background(delegate {
      string message;
      bool bad = false;
      try { message = connect ? AiApps.Connect(core, c) : AiApps.Remove(core, c); }
      catch (Exception ex) { message = ex is HubException ? ex.Message : "BaseWorks couldn't change " + c.Name + "'s settings (" + ex.Message + ")."; bad = true; }
      List<AiRow> rows = null;
      try { rows = AiApps.Status(core); core.RecordApps(rows); } catch (Exception) { }
      Ui(delegate { aiBusy = null; aiMessage = message; aiBad = bad; if (rows != null) aiRows = rows; Invalidate(); });
    });
  }

  static string Friendly(AppInfo a, Exception ex) {
    if (ex is HubException) return ex.Message;
    if (ex is IOException || ex is UnauthorizedAccessException)
      return "Windows wouldn't let BaseWorks change " + a.Title + "'s files (" + ex.Message + "). Close anything using that folder, then try again.";
    return ex.Message;
  }

  // ---------------------------------------------------------------------------------------------- input
  Hot HotAt(Point p) {
    float x = p.X / S, y = p.Y / S;
    for (int i = hots.Count - 1; i >= 0; i--) if (hots[i].R.Contains(x, y)) return hots[i];
    return null;
  }

  protected override void OnMouseMove(MouseEventArgs e) {
    var h = HotAt(e.Location);
    string k = h == null ? null : h.Key;
    Cursor = h != null ? Cursors.Hand : Cursors.Default;
    if (k != hover) { hover = k; Invalidate(); }
    base.OnMouseMove(e);
  }

  protected override void OnMouseLeave(EventArgs e) { if (hover != null) { hover = null; Invalidate(); } base.OnMouseLeave(e); }

  protected override void OnMouseDown(MouseEventArgs e) {
    if (e.Button == MouseButtons.Left) { var h = HotAt(e.Location); pressed = h == null ? null : h.Key; }
    base.OnMouseDown(e);
  }

  protected override void OnMouseUp(MouseEventArgs e) {
    if (e.Button == MouseButtons.Left) {
      var h = HotAt(e.Location);
      if (h != null && h.Key == pressed && h.Click != null) h.Click();
      pressed = null;
      Invalidate();
    }
    base.OnMouseUp(e);
  }

  protected override void OnKeyDown(KeyEventArgs e) {
    if (ask != null && ask.Tour != null) {
      if (e.KeyCode == Keys.Escape) { ask = null; Invalidate(); }
      else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Right) TourMove(1);
      else if (e.KeyCode == Keys.Left) TourMove(-1);
    } else if (ask != null) {
      var current = ask;
      if (e.KeyCode == Keys.Escape) { ask = null; Invalidate(); }
      else if (e.KeyCode == Keys.Enter && !current.Danger) { ask = null; current.OnYes(); Invalidate(); }
    } else if (e.KeyCode == Keys.Escape && settingsPage) {
      settingsPage = false; Invalidate();
    } else if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) {
      int i = Array.IndexOf(Catalog.Apps, selected) + (aiPage ? 0 : e.KeyCode == Keys.Up ? -1 : 1);   // from AI apps: back to the app
      if (i >= 0 && i < Catalog.Apps.Length) { selected = Catalog.Apps[i]; aiPage = false; settingsPage = false; Invalidate(); }
    } else if (e.KeyCode == Keys.Enter && primary != null) {
      primary();
    } else if (e.KeyCode == Keys.F5) {
      Check();
      if (aiPage) ReadAiApps();
    }
    base.OnKeyDown(e);
  }

  [StructLayout(LayoutKind.Sequential)]
  struct MinMaxInfo { public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }

  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
  [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
  static readonly int ShowUpdateMessage = RegisterWindowMessage("BaseWorks.ShowUpdate");

  // A shortcut's launch found a newer BaseWorks while a window of the same program is open: that window comes forward
  // and checks again, so it shows the update, and no second window opens. False when no such window is open.
  public static bool ShowUpdateInOpenWindow(string hubExe) {
    if (ShowUpdateMessage == 0) return false;
    int self = Process.GetCurrentProcess().Id;
    string want = Path.GetFullPath(hubExe);
    foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(hubExe))) {
      using (p) {
        try {
          if (p.Id == self || p.MainWindowHandle == IntPtr.Zero || !string.Equals(Path.GetFullPath(p.MainModule.FileName), want, StringComparison.OrdinalIgnoreCase)) continue;
          AllowSetForegroundWindow(p.Id);   // lets it come to the front, when this launch may
          if (PostMessage(p.MainWindowHandle, ShowUpdateMessage, IntPtr.Zero, IntPtr.Zero)) return true;
        } catch (Exception) { }
      }
    }
    return false;
  }

  protected override void WndProc(ref Message m) {
    if (m.Msg == ShowUpdateMessage && ShowUpdateMessage != 0) {
      if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
      if (!TestMode.Offscreen) Activate();   // the tests' windows never take the focus
      Check();
      return;
    }
    if (m.Msg == 0x24) {   // WM_GETMINMAXINFO: maximise to the screen's working area, not over the taskbar
      var mmi = (MinMaxInfo)Marshal.PtrToStructure(m.LParam, typeof(MinMaxInfo));
      var scr = Screen.FromHandle(Handle);
      mmi.MaxPosition = new Point(scr.WorkingArea.X - scr.Bounds.X, scr.WorkingArea.Y - scr.Bounds.Y);
      mmi.MaxSize = new Point(scr.WorkingArea.Width, scr.WorkingArea.Height);
      mmi.MinTrackSize = new Point(MinimumSize.Width, MinimumSize.Height);
      Marshal.StructureToPtr(mmi, m.LParam, true);
      m.Result = IntPtr.Zero;
      return;
    }
    if (m.Msg == 0x84) {   // WM_NCHITTEST: the edges resize the window, the title bar drags it
      base.WndProc(ref m);
      long lp = m.LParam.ToInt64();
      var p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
      if (WindowState == FormWindowState.Normal) {
        int grip = (int)(6 * S);
        bool l = p.X < grip, r = p.X >= ClientSize.Width - grip, t = p.Y < grip, b = p.Y >= ClientSize.Height - grip;
        int hit = t && l ? 13 : t && r ? 14 : b && l ? 16 : b && r ? 17 : l ? 10 : r ? 11 : t ? 12 : b ? 15 : 0;
        if (hit != 0) { m.Result = (IntPtr)hit; return; }
      }
      if (p.Y < TopH * S && HotAt(p) == null) m.Result = (IntPtr)2;
      return;
    }
    base.WndProc(ref m);
  }

  // ---------------------------------------------------------------------------------------------- the switcher
  // The six Works apps in the order of WORKS-IDENTITY.md; BaseWorks is this window.
  static AppInfo[] SwitcherApps() {
    var list = new List<AppInfo> { Catalog.Hub };
    foreach (var id in new[] { "clipworks", "roadworks", "voxworks", "capworks", "leafworks" }) list.Add(Catalog.Find(id));
    return list.ToArray();
  }

  public string SwitcherCurrent { get { return Catalog.Hub.Id; } }

  // Whether the app's button is lit: BaseWorks itself and the installed apps. An app that isn't installed is dimmed, but its
  // button still works: it shows the app's page, which has Install.
  public bool SwitcherLit(string id) {
    var a = Catalog.Find(id);
    return a != null && (a == Catalog.Hub || (core != null && core.IsInstalled(a)));
  }

  // A switcher button: the app opens the way its own Open does (an app with an update waiting shows its page first, as a
  // shortcut's launch does), and an app that isn't installed shows its page. BaseWorks itself does nothing.
  // Returns "self", "opened", "page" or "none".
  public string Switch(string id) {
    var a = Catalog.Find(id);
    if (a == null || core == null) return "none";
    if (a == Catalog.Hub) return "self";
    selected = a; aiPage = false; settingsPage = false;
    if (core.IsInstalled(a) && !core.UpdateReady(a, ReleaseOf(a))) { OpenApp(a); return "opened"; }
    Invalidate();
    return "page";
  }

  // The Settings page and what it holds, for the tests.
  public void ShowSettings() { settingsPage = true; aiPage = false; }
  public bool OnSettingsPage { get { return settingsPage; } }

  public void SetTheme(string id) {
    Theme.Apply(id);
    if (core != null) { try { core.Settings.SaveTheme(Theme.Id); } catch (Exception) { } }
    Invalidate();
  }

  // ---------------------------------------------------------------------------------------------- painting
  protected override void OnPaint(PaintEventArgs e) { RenderTo(e.Graphics, ClientSize); }

  public void RenderTo(Graphics g, SizeF size) {
    hots.Clear(); tips.Clear();
    primary = null;
    g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; g.PixelOffsetMode = PixelOffsetMode.Half;
    var saved = g.Save();
    g.ScaleTransform(S, S);
    float W = size.Width / S, H = size.Height / S;
    bool ready = core != null && core.FoldersChosen;
    Fill(g, Theme.Bg, 0, 0, W, H);
    Spine(g, H, ready);
    TopBar(g, W, ready);
    if (core == null) Problem(g, W, H);
    else if (!ready) Setup(g, W, H);
    else {
      Toolbar(g, W);
      StatusBar(g, W, H);
      float x0 = SpineW + Gap, py = TopH + ToolH + Gap, ph = H - StatusH - Gap - py;
      if (settingsPage) SettingsPanel(g, new RectangleF(x0, py, W - Gap - x0, ph));
      else {
        AppsPanel(g, new RectangleF(x0, py, ListW, ph));
        var right = new RectangleF(x0 + ListW + Gap, py, W - Gap - (x0 + ListW + Gap), ph);
        if (aiPage) AiAppsPanel(g, right); else DetailPanel(g, right);
      }
    }
    if (ask != null) Dialog(g, W, H);
    DrawTip(g);
    using (var p = new Pen(Theme.Rule, 1f / S)) g.DrawRectangle(p, 0, 0, W - 1f / S, H - 1f / S);
    g.Restore(saved);
  }

  // The spine: the app icon, BaseWorks set upwards, the switcher, then the utilities (Settings).
  void Spine(Graphics g, float H, bool ready) {
    Fill(g, Theme.App, 0, 0, SpineW, H);
    AppIcons.Draw(g, new RectangleF(14, 12, 36, 36), Catalog.Hub);
    var nameFont = Fonts.Get(Fonts.Ui, 26, FontStyle.Bold);
    float tw = Width(g, "BaseWorks", nameFont);
    var state = g.Save();
    g.TextRenderingHint = TextRenderingHint.AntiAlias;
    g.TranslateTransform(SpineW / 2, 62 + tw);
    g.RotateTransform(-90);
    using (var b = new SolidBrush(Theme.OnApp))
    using (var fmt = (StringFormat)Typo.Clone()) {
      fmt.LineAlignment = StringAlignment.Center; fmt.FormatFlags |= StringFormatFlags.NoWrap;
      g.DrawString("BaseWorks", nameFont, b, new RectangleF(0, -22, tw + 12, 44), fmt);
    }
    g.Restore(state);

    float util = H - 14 - 30;
    Fill(g, Palette.Alpha(Theme.OnApp, 0.25), 12, util - 11, SpineW - 24, 1);
    var apps = SwitcherApps();
    float y = util - 11 - 14 - (apps.Length * 26 + (apps.Length - 1) * 6);
    foreach (var a in apps) {
      var app = a;
      var r = new RectangleF(16, y, 32, 26);
      bool self = a == Catalog.Hub, lit = ready && (self || core.IsInstalled(a));
      Color fill = self ? Theme.App : a.Accent;
      RFill(g, lit || !ready ? fill : Palette.Alpha(fill, 0.45), r, 4);
      Line(g, a.Code, Fonts.Get(Fonts.Ui, 12, FontStyle.Bold), lit || !ready ? Theme.OnColor(fill) : Palette.Alpha(Theme.OnColor(fill), 0.7), r, StringAlignment.Center);
      using (var o = Round(new RectangleF(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2), 4)) {
        if (self) using (var p = new Pen(Theme.OnApp, 2f)) g.DrawPath(p, o);
        else if (ready && Hovered("sw:" + a.Id)) using (var p = new Pen(Palette.Alpha(Theme.OnApp, 0.55), 2f)) g.DrawPath(p, o);
      }
      string key = "sw:" + a.Id;
      if (ready) AddHot(r, key, delegate { Switch(app.Id); });
      tips[key] = new KeyValuePair<RectangleF, string>(r, self ? "BaseWorks (this window)" : !ready || lit ? a.Title : a.Title + " (not installed)");
      y += 32;
    }
    if (ready) {
      var r = new RectangleF(16, util, 32, 30);
      if (settingsPage) RFill(g, Palette.Alpha(Theme.OnApp, 0.18), r, 4);
      else if (Hovered("settings")) RFill(g, Palette.Alpha(Theme.OnApp, 0.12), r, 4);
      Gear(g, r.X + 16, r.Y + 15, Theme.OnApp);
      AddHot(r, "settings", delegate { settingsPage = !settingsPage; Invalidate(); });
      tips["settings"] = new KeyValuePair<RectangleF, string>(r, "Settings");
    }
  }

  static void Gear(Graphics g, float cx, float cy, Color c) {
    var pts = new List<PointF>();
    for (int i = 0; i < 8; i++) {
      double a = i * Math.PI / 4;
      foreach (var d in new[] { new[] { -0.24, 6.6 }, new[] { -0.15, 9.0 }, new[] { 0.15, 9.0 }, new[] { 0.24, 6.6 } })
        pts.Add(new PointF(cx + (float)(Math.Cos(a + d[0]) * d[1]), cy + (float)(Math.Sin(a + d[0]) * d[1])));
    }
    using (var p = new Pen(c, 1.6f) { LineJoin = LineJoin.Round }) {
      g.DrawPolygon(p, pts.ToArray());
      g.DrawEllipse(p, cx - 2.8f, cy - 2.8f, 5.6f, 5.6f);
    }
  }

  // The top bar: the pages as tabs, readouts on the right, the window buttons at the far end (this window draws its own frame).
  void TopBar(Graphics g, float W, bool ready) {
    float x0 = SpineW;
    Fill(g, Theme.Surface, x0, 0, W - x0, TopH);
    Fill(g, Theme.Rule, x0, TopH - 1, W - x0, 1);
    float bx = W - 46 * 3;
    if (ready) {
      float x = x0 + 20;
      x = Tab(g, x, "Apps", !aiPage && !settingsPage, "tab:apps", Catalog.Apps.Length.ToString(), delegate { aiPage = false; settingsPage = false; Invalidate(); });
      Tab(g, x + 18, "AI apps", aiPage && !settingsPage, "tab:ai", null, OpenAiApps);
      // Readouts, right to left.
      string when = checking ? "Checking…" : LastCheck == DateTime.MinValue ? "Not yet" : Ago(LastCheck);
      var lab = F(Fonts.Ui, 10); var val = F(Fonts.Mono, 11.5f);
      float rx = bx - 20;
      foreach (var ro in new[] { new[] { "Last check", when }, new[] { "Updates from", "GitHub Releases" } }) {
        float w = Math.Max(Width(g, ro[0], lab), Width(g, ro[1], val)) + 4;
        Line(g, ro[0], lab, Theme.Dim, new RectangleF(rx - w, 5, w, 16), StringAlignment.Far);
        Line(g, ro[1], val, Theme.Fg, new RectangleF(rx - w, 20, w, 16), StringAlignment.Far);
        rx -= w + 26;
      }
    }
    WinButton(g, bx, "win:min", 0, delegate { WindowState = FormWindowState.Minimized; });
    WinButton(g, bx + 46, "win:max", 1, delegate { WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; });
    WinButton(g, bx + 92, "win:close", 2, delegate { Close(); });
  }

  // One tab: 13.5 px semibold, the current one in the text colour with a 2 px app-colour underline; returns where it ends.
  float Tab(Graphics g, float x, string text, bool current, string key, string badge, Action click) {
    var f = F(Fonts.UiBold, 13.5f);
    float w = Width(g, text, f), bw = badge == null ? 0 : Width(g, badge, F(Fonts.Mono, 11)) + 14;
    float total = w + (badge == null ? 0 : 8 + bw);
    var r = new RectangleF(x - 8, 0, total + 16, TopH - 1);
    Line(g, text, f, current ? Theme.Fg : Hovered(key) ? Theme.Muted : Theme.Dim, new RectangleF(x, 0, w + 4, TopH - 1));
    if (badge != null) {
      var br = new RectangleF(x + w + 8, 12, bw, 18);
      RFill(g, Theme.App, br, 3);
      Line(g, badge, F(Fonts.Mono, 11), Theme.OnApp, br, StringAlignment.Center);
    }
    if (current) Fill(g, Theme.App, x - 8, TopH - 3, total + 16, 2);
    AddHot(r, key, click);
    return x + total;
  }

  void WinButton(Graphics g, float x, string key, int kind, Action click) {
    var r = new RectangleF(x, 0, 46, TopH - 1);
    bool hov = Hovered(key);
    if (hov) Fill(g, kind == 2 ? Theme.Off : Palette.Alpha(Theme.Fg, 0.08), r);
    float cx = x + 23, cy = TopH / 2;
    using (var p = new Pen(hov && kind == 2 ? Color.White : Theme.Muted, 1.2f)) {
      if (kind == 0) g.DrawLine(p, cx - 5, cy, cx + 5, cy);
      else if (kind == 1 && WindowState == FormWindowState.Maximized) { g.DrawRectangle(p, cx - 5, cy - 3, 8, 8); g.DrawLines(p, new[] { new PointF(cx - 3, cy - 5), new PointF(cx + 5, cy - 5), new PointF(cx + 5, cy + 3) }); }
      else if (kind == 1) g.DrawRectangle(p, cx - 5, cy - 5, 10, 10);
      else { g.DrawLine(p, cx - 5, cy - 5, cx + 5, cy + 5); g.DrawLine(p, cx + 5, cy - 5, cx - 5, cy + 5); }
    }
    AddHot(r, key, click);
  }

  // The toolbar: check for updates on the left, the chosen app's actions in the middle, BaseWorks' own update on the right.
  void Toolbar(Graphics g, float W) {
    float x0 = SpineW, y = TopH;
    Fill(g, Theme.Card, x0, y, W - x0, ToolH);
    Fill(g, Theme.Rule, x0, y + ToolH - 1, W - x0, 1);
    float x = x0 + 10, by = y + 5;
    if (checking) { Line(g, "Checking…", F(Fonts.UiBold, 12.5f), Theme.Dim, new RectangleF(x + 10, by, 90, 28)); x += 110; }
    else x += Button(g, x, by, 28, "Check for updates", Look.Plain, "check", Check) + 4;
    if (!aiPage && !settingsPage && !jobs.ContainsKey(selected.Id)) {
      var a = selected;
      var r = ReleaseOf(a);
      bool inst = core.IsInstalled(a);
      string v = core.InstalledVersion(a);
      if (inst || (r != null && r.State == ReleaseState.Available)) { Fill(g, Theme.Rule, x + 5, y + 10, 1, 18); x += 11; }
      if (inst) {
        if (core.UpdateReady(a, r)) {
          x += Button(g, x, by, 28, openAfter == a.Id ? "Update and open" : "Update to " + r.Version, Look.Primary, "update", delegate { StartUpdate(a); }, a) + 4;
          x += Button(g, x, by, 28, v != null ? "Open " + v : "Open", Look.Plain, "open", delegate { OpenApp(a); }) + 4;
        } else x += Button(g, x, by, 28, "Open", Look.Primary, "open", delegate { OpenApp(a); }, a) + 4;
        Fill(g, Theme.Rule, x + 5, y + 10, 1, 18); x += 11;
        x += Button(g, x, by, 28, "Your work", Look.Plain, "work", delegate { ShowFolder(a, core.WorkFolder(a)); }) + 2;
        x += Button(g, x, by, 28, "Program files", Look.Plain, "folder", delegate { ShowFolder(a, core.AppDir(a)); }) + 2;
        x += Button(g, x, by, 28, "Uninstall", Look.PlainDanger, "uninstall", delegate { Uninstall(a); }) + 2;
      } else if (r != null && r.State == ReleaseState.Available) {
        x += Button(g, x, by, 28, "Install · " + Mb(r.Size), Look.Primary, "install", delegate { if (a.AiModels) ChooseModels(a); else Install(a, false); }, a) + 4;
      }
    }
    // BaseWorks' own update, from the right.
    Job hj;
    jobs.TryGetValue(Catalog.Hub.Id, out hj);
    float rx = W - 12;
    if (hj != null) Line(g, "Updating BaseWorks · " + Percent(hj) + "%", F(Fonts.UiBold, 12.5f), Theme.Muted, new RectangleF(rx - 220, by, 220, 28), StringAlignment.Far);
    else if (HubUpdateReady) {
      string label = hubError != null ? "Try again" : "Restart to update";
      Button(g, rx - ButtonWidth(g, label), by, 28, label, Look.Fill, "hubupdate", UpdateHub);
    }
  }

  bool HubUpdateReady { get { return core != null && HubRelease != null && HubRelease.State == ReleaseState.Available && Versions.Compare(HubRelease.Version, core.HubVersion) > 0; } }

  // The status bar: GitHub's state and when it was last asked, BaseWorks' own update, the version on the far right.
  void StatusBar(Graphics g, float W, float H) {
    float x0 = SpineW, y = H - StatusH;
    Fill(g, Theme.Card, x0, y, W - x0, StatusH);
    Fill(g, Theme.Rule, x0, y, W - x0, 1);
    var f = F(Fonts.Ui, 11.5f);
    Color dot;
    string conn = Connection(out dot);
    float x = x0 + 12;
    using (var b = new SolidBrush(dot)) g.FillEllipse(b, x, y + 9, 8, 8);
    x += 14;
    float cw = Math.Min(Width(g, conn, f) + 4, 300);
    Line(g, conn, f, dot == Theme.Off ? Theme.Off : Theme.Dim, new RectangleF(x, y + 1, cw, StatusH - 1));
    x += cw + 12;
    string when = checking ? "Checking GitHub…" : LastCheck == DateTime.MinValue ? "Not checked yet" : "Checked " + Ago(LastCheck);
    float ww = Width(g, when, f) + 4;
    Line(g, when, f, Theme.Dim, new RectangleF(x, y + 1, ww, StatusH - 1));
    x += ww + 14;
    Job hj;
    jobs.TryGetValue(Catalog.Hub.Id, out hj);
    if (hj != null) {
      Line(g, "Updating BaseWorks · " + Percent(hj) + "%", f, Theme.Fg, new RectangleF(x, y + 1, 180, StatusH - 1));
      Fill(g, Theme.Rule, x + 184, y + 10, 100, 6);
      if (hj.Total > 0) Fill(g, Theme.App, x + 184, y + 10, 100 * Math.Min(1f, (float)hj.Got / hj.Total), 6);
    } else if (hubError != null) {
      Line(g, hubError, f, Theme.Off, new RectangleF(x, y + 1, Math.Max(60, W - x - 90), StatusH - 1));
    } else if (HubUpdateReady) {
      string chip = "BaseWorks " + HubRelease.Version + " is ready";
      var cf = Fonts.Get(Fonts.Ui, 10.5f, FontStyle.Bold);
      var cr = new RectangleF(x, y + 4, Width(g, chip, cf) + 14, 18);
      RFill(g, Theme.App, cr, 3);
      Line(g, chip, cf, Theme.OnApp, cr, StringAlignment.Center);
    }
    Line(g, "v" + core.HubVersion, F(Fonts.Mono, 11.5f), Theme.Dim, new RectangleF(W - 12 - 90, y + 1, 90, StatusH - 1), StringAlignment.Far);
  }

  // A panel: a 30 px head (title, an optional note on the right) on the card colour, the body on the surface colour.
  RectangleF Panel(Graphics g, RectangleF r, string title, string note) {
    Fill(g, Theme.Surface, r);
    Fill(g, Theme.Card, r.X, r.Y, r.Width, 30);
    Fill(g, Theme.Rule, r.X, r.Y + 29, r.Width, 1);
    Outline(g, Theme.Rule, r, false);
    Line(g, title, F(Fonts.UiBold, 12), Theme.Muted, new RectangleF(r.X + 12, r.Y, r.Width - 24, 30));
    if (note != null) Line(g, note, F(Fonts.Mono, 11), Theme.Dim, new RectangleF(r.X + 12, r.Y, r.Width - 24, 30), StringAlignment.Far);
    return new RectangleF(r.X + 1, r.Y + 30, r.Width - 2, r.Height - 31);
  }

  void AppsPanel(Graphics g, RectangleF r) {
    var body = Panel(g, r, "Apps", Catalog.Apps.Length + " apps");
    float y = body.Y + 4;
    foreach (var a in Catalog.Apps) {
      var app = a;
      var row = new RectangleF(body.X + 4, y, body.Width - 8, RowH - 2);
      string key = "row:" + a.Id;
      if (a == selected && !aiPage && !settingsPage) { RFill(g, Palette.Alpha(a.Accent, 0.17), row, 4); Fill(g, a.Accent, row.X, row.Y + 6, 3, row.Height - 12); }
      else if (Hovered(key)) RFill(g, Theme.Card, row, 4);
      AppIcons.Draw(g, new RectangleF(row.X + 14, row.Y + 9, 36, 36), a);
      Line(g, a.Title, F(Fonts.UiBold, 14), Theme.Fg, new RectangleF(row.X + 62, row.Y + 6, row.Width - 72, 22));
      Color sc;
      string st = StatusOf(a, out sc);
      Line(g, st, F(Fonts.Ui, 12), sc, new RectangleF(row.X + 62, row.Y + 28, row.Width - 72, 18));
      AddHot(row, key, delegate { selected = app; aiPage = false; settingsPage = false; Invalidate(); });
      y += RowH;
    }
  }

  string StatusOf(AppInfo a, out Color c) {
    c = Theme.Dim;
    Job j;
    if (jobs.TryGetValue(a.Id, out j)) {
      c = Theme.Call;
      if (j.Label == "Downloading" && j.Total > 0) return "Downloading " + Percent(j) + "%";
      return j.Label.Split(new[] { " · " }, StringSplitOptions.None)[0] + "…";
    }
    var r = ReleaseOf(a);
    bool inst = core.IsInstalled(a);
    if (inst && core.UpdateReady(a, r)) { c = Theme.Call; return r.Version + " ready"; }
    if (inst) { string v = core.InstalledVersion(a); return "Installed" + (v != null ? " " + v : ""); }
    if (r == null) return checking ? "Checking…" : "Not installed";
    switch (r.State) {
      case ReleaseState.Available: return "Not installed";
      case ReleaseState.NotPublished: return "Coming soon";
      case ReleaseState.Failed: c = Theme.Off; return r.Message ?? "GitHub unreachable";   // a release without a checksum, GitHub's limit
      default: return "GitHub unreachable";
    }
  }

  // The footer's word on GitHub, from the last check's answers. BaseWorks' own answer counts too: when only that one
  // failed, "GitHub connected" with no update box would say BaseWorks is up to date when it couldn't tell.
  string Connection(out Color dot) {
    dot = Theme.Faint;
    if (Releases.Count == 0) return checking ? "Checking" : "Not checked";
    bool off = false;
    string failed = null;   // what GitHub did answer, when it did: a release without a checksum, its limit
    var answers = new List<Release>(Releases.Values);
    if (HubRelease != null) answers.Add(HubRelease);
    foreach (var r in answers) {
      if (r.State == ReleaseState.Offline || r.State == ReleaseState.Failed) off = true;
      if (r.State == ReleaseState.Failed && failed == null && r.Message != null) failed = r.Message;
    }
    if (failed != null) { dot = Theme.Off; return failed; }
    if (off) return "GitHub unreachable";
    dot = Theme.On;
    return "GitHub connected";
  }

  void DetailPanel(Graphics g, RectangleF r) {
    var a = selected;
    var body = Panel(g, r, a.Title, null);
    float x = body.X + 24, y = body.Y + 22, w = body.Width - 48;
    AppIcons.Draw(g, new RectangleF(x, y, 56, 56), a);
    Line(g, a.Title, F(Fonts.UiBold, 22), Theme.Fg, new RectangleF(x + 72, y + 2, w - 72, 30));
    Line(g, a.Blurb, F(Fonts.Ui, 13.5f), Theme.Muted, new RectangleF(x + 72, y + 32, w - 72, 22));
    y += 56 + 22;
    y = Message(g, a, x, y, w);
    string err;
    if (errors.TryGetValue(a.Id, out err)) { y += 10; y += Para(g, err, F(Fonts.Ui, 13.5f), Theme.Off, new RectangleF(x, y, Math.Min(w, 640), 48), StringAlignment.Near); }
    Facts(g, a, x, y + 22, Math.Min(w, 680));
  }

  // What the chosen app's panel says about it: the download's progress, or where it stands. Returns where the next part starts.
  float Message(Graphics g, AppInfo a, float x, float y, float w) {
    Job j;
    if (jobs.TryGetValue(a.Id, out j)) return Progress(g, a, j, x, y, w);
    var r = ReleaseOf(a);
    var note = F(Fonts.Ui, 13.5f);
    string msg; Color mc = Theme.Dim;
    if (core.IsInstalled(a)) {
      msg = "Checking GitHub for updates…";
      if (core.UpdateReady(a, r)) { msg = "Version " + r.Version + " is ready on GitHub."; mc = Theme.Muted; }
      else if (r != null) {
        switch (r.State) {
          case ReleaseState.Available: msg = "Up to date"; break;
          case ReleaseState.NotPublished: msg = "No release on GitHub right now."; break;
          case ReleaseState.Failed: msg = r.Message ?? "GitHub didn't answer, so updates can't be checked right now."; break;
          default: msg = "Can't reach GitHub, so updates can't be checked right now."; break;
        }
      }
    } else if (r == null) msg = "Checking GitHub…";
    else {
      switch (r.State) {
        case ReleaseState.Available: msg = "Your work goes in its folder in " + HubCore.SuiteName + ". Nothing else to set up."; mc = Theme.Muted; break;
        case ReleaseState.NotPublished: {
          var box = new RectangleF(x, y, Math.Min(w, 540), 58);
          Outline(g, Theme.Faint, box, true);
          Para(g, "Nothing published yet. " + a.Title + " turns on here as soon as its first release is on GitHub.", note, Theme.Muted, new RectangleF(box.X + 16, box.Y + 10, box.Width - 32, box.Height - 14), StringAlignment.Near);
          return y + 58;
        }
        case ReleaseState.Failed: msg = r.Message ?? "GitHub didn't answer. Press Check for updates to try again."; mc = Theme.Off; break;
        default: msg = "Can't reach GitHub. Check the connection, then press Check for updates."; mc = Theme.Muted; break;
      }
    }
    return y + Para(g, msg, note, mc, new RectangleF(x, y, Math.Min(w, 640), 60), StringAlignment.Near);
  }

  float Progress(Graphics g, AppInfo a, Job j, float x, float y, float w) {
    float barW = Math.Min(w - 100, 480);
    var f = F(Fonts.Mono, 12);
    Line(g, j.Label, F(Fonts.UiBold, 12.5f), Theme.Fg, new RectangleF(x, y, barW, 18));
    string nums = j.Total > 0 ? Mb(j.Got) + " / " + Mb(j.Total) : j.Got > 0 ? Mb(j.Got) : "";
    Line(g, nums, f, Theme.Muted, new RectangleF(x, y, barW, 18), StringAlignment.Far);
    Fill(g, Theme.Rule, x, y + 26, barW, 6);
    if (j.Total > 0) Fill(g, a.Accent, x, y + 26, barW * Math.Min(1f, (float)j.Got / j.Total), 6);
    if (j.CanCancel) Button(g, x + barW + 14, y + 6, 28, "Cancel", Look.Outline, "cancel", delegate { j.Cancel = true; j.CanCancel = false; j.Label = "Cancelling"; Invalidate(); });
    return y + 48;
  }

  void Facts(Graphics g, AppInfo a, float x, float y, float width) {
    var r = ReleaseOf(a);
    bool inst = core.IsInstalled(a);
    string v = core.InstalledVersion(a);
    var facts = new List<string[]>();
    facts.Add(new[] { "Installed", inst ? (v ?? "Yes, version unknown") : "No" });
    facts.Add(new[] { "On GitHub", ReleaseText(r) });
    if (r != null && r.State == ReleaseState.Available) { facts.Add(new[] { "Download", Mb(r.Size) }); facts.Add(new[] { "Published", When(r.Published) }); }
    if (inst || (r != null && r.State == ReleaseState.Available)) facts.Add(new[] { inst ? "Program files" : "Installs to", core.AppDir(a) });
    facts.Add(new[] { "Your work", core.WorkFolder(a) });
    float colW = (width - 28) / 2;
    for (int i = 0; i < facts.Count; i++) {
      float cx = x + (i % 2) * (colW + 28), cy = y + (i / 2) * 54;
      Fill(g, Theme.Rule, cx, cy, colW, 1);
      Line(g, facts[i][0], F(Fonts.Ui, 12), Theme.Dim, new RectangleF(cx, cy + 6, colW, 18));
      bool path = facts[i][0] == "Program files" || facts[i][0] == "Installs to" || facts[i][0] == "Your work";
      Line(g, facts[i][1], F(Fonts.Mono, 12.5f), Theme.Fg, new RectangleF(cx, cy + 25, colW, 22), StringAlignment.Near, path);
    }
  }

  string ReleaseText(Release r) {
    if (r == null) return "Checking…";
    switch (r.State) {
      case ReleaseState.Available: return r.Version;
      case ReleaseState.NotPublished: return "Nothing published yet";
      case ReleaseState.Failed: return "Can't be installed now";
      default: return "Can't reach GitHub";
    }
  }

  // ---------------------------------------------------------------------------------------------- settings
  // Settings: the theme, and the welcome tour and What's new again.
  void SettingsPanel(Graphics g, RectangleF r) {
    var body = Panel(g, r, "Settings", null);
    float x = body.X + 24, y = body.Y + 22;
    Line(g, "Theme", F(Fonts.UiBold, 14), Theme.Fg, new RectangleF(x, y, 400, 22));
    y += 28;
    foreach (var id in Theme.Ids) {
      var tid = id;
      x += Button(g, x, y, 30, Theme.Label(id), id == Theme.Id ? Look.Fill : Look.Outline, "theme:" + id, delegate { SetTheme(tid); }) + 8;
    }
    x = body.X + 24; y += 40;
    y += Para(g, "The spine, tabs and buttons keep BaseWorks' own colour in every theme.", F(Fonts.Ui, 13), Theme.Muted, new RectangleF(x, y, 560, 40), StringAlignment.Near) + 20;
    Fill(g, Theme.Rule, x, y, body.Width - 48, 1);
    y += 20;
    Line(g, "Help", F(Fonts.UiBold, 14), Theme.Fg, new RectangleF(x, y, 400, 22));
    y += 28;
    x += Button(g, x, y, 30, "Welcome tour", Look.Outline, "help:tour", ShowTour) + 8;
    Button(g, x, y, 30, "What's new", Look.Outline, "help:new", ShowNotes);
  }

  void ShowTour() {
    var steps = Welcome.Parse(Welcome.BuiltIn());
    if (steps.Count == 0) return;
    ask = new Ask { Title = "Welcome to BaseWorks", Tour = steps };
    Invalidate();
  }

  void ShowNotes() {
    var sections = Changelog.Parse(Changelog.BuiltIn());
    if (sections.Count == 0) return;
    var lines = new List<string>();
    foreach (var l in sections[0].Lines) lines.Add("•  " + l);
    ask = new Ask { Title = "What's new in BaseWorks " + sections[0].Version, Text = string.Join("\n", lines), Yes = "Got it", OnYes = delegate { } };
    Invalidate();
  }

  // ---------------------------------------------------------------------------------------------- set-up and trouble
  void Problem(Graphics g, float W, float H) {
    float w = Math.Min(W - SpineW - Gap * 2, 640), x = SpineW + (W - SpineW - w) / 2;
    var body = Panel(g, new RectangleF(x, TopH + Gap * 2, w, 330), "BaseWorks", null);
    AppIcons.Draw(g, new RectangleF(x + w / 2 - 36, body.Y + 28, 72, 72), Catalog.Hub);
    Line(g, "BaseWorks can't read its settings", F(Fonts.UiBold, 22), Theme.Fg, new RectangleF(x + 20, body.Y + 112, w - 40, 32), StringAlignment.Center);
    Para(g, problem ?? "", F(Fonts.Ui, 14), Theme.Muted, new RectangleF(x + 40, body.Y + 154, w - 80, 120), StringAlignment.Center);
  }

  // The first thing a user sees: where their work goes and where the apps go. Nothing installs until it's answered, and
  // after that no app asks.
  void Setup(Graphics g, float W, float H) {
    float w = Math.Min(W - SpineW - Gap * 2, 760), x = SpineW + (W - SpineW - w) / 2, top = TopH + Gap;
    var body = Panel(g, new RectangleF(x, top, w, H - top - Gap), "Set up BaseWorks", null);
    float bx = x + 28, bw = w - 56, y = body.Y + 24;
    AppIcons.Draw(g, new RectangleF(bx, y, 64, 64), Catalog.Hub);
    float tx = bx + 64 + 20;
    Line(g, "Where should BaseWorks keep things?", F(Fonts.UiBold, 24), Theme.Fg, new RectangleF(tx, y + 2, bx + bw - tx, 32));
    Line(g, "Choose once here, and none of the apps will ask.", F(Fonts.Ui, 14), Theme.Muted, new RectangleF(tx, y + 36, bx + bw - tx, 24));
    y += 64 + 26;
    y = FolderChoice(g, "Your work", setupSuite, "Projects, boards, transcripts, documents and recordings. Each app gets its own folder in here: ClipWorks, RoadWorks, VoxWorks, CapWorks and LeafWorks.", "setup:work", delegate { PickFolder(true); }, bx, y, bw);
    y = FolderChoice(g, "The apps", setupApps, "The programs themselves. BaseWorks installs and updates them here and never keeps your work in this folder.", "setup:apps", delegate { PickFolder(false); }, bx, y + 18, bw);
    if (setupError != null) Para(g, setupError, F(Fonts.Ui, 13.5f), Theme.Off, new RectangleF(bx, y + 12, bw, 44), StringAlignment.Near);
    float cw = ButtonWidth(g, "Continue");
    Button(g, bx + bw - cw, body.Bottom - 20 - 32, 32, "Continue", Look.Primary, "setup:go", SaveFolders);
  }

  // One folder in the question: its label, the path in a box with Change beside it, and what goes there.
  float FolderChoice(Graphics g, string label, string path, string text, string key, Action change, float x, float y, float w) {
    Line(g, label, F(Fonts.UiBold, 12.5f), Theme.Muted, new RectangleF(x, y, w, 18));
    y += 24;
    float bw = w - ButtonWidth(g, "Change") - 10;
    var box = new RectangleF(x, y, bw, 32);
    Fill(g, Theme.Field, box);
    Outline(g, Theme.Rule, box, false);
    Line(g, path, F(Fonts.Mono, 12.5f), Theme.Fg, new RectangleF(x + 12, y, bw - 24, 32), StringAlignment.Near, true);
    Button(g, x + bw + 10, y, 32, "Change", Look.Outline, key, change);
    y += 40;
    return y + Para(g, text, F(Fonts.Ui, 13), Theme.Muted, new RectangleF(x, y, w, 44), StringAlignment.Near);
  }

  // ---------------------------------------------------------------------------------------------- AI apps
  // One row per AI app (AiApps.cs): its state and Connect, Update or Remove, each for every installed app at once. An app's
  // own switch for AI access (VoxWorks') still decides whether it answers.
  public const string AiPage = "ai-apps";
  const float AiRowH = 58;

  void AiAppsPanel(Graphics g, RectangleF r) {
    var body = Panel(g, r, "AI apps", null);
    float x = body.X + 24, y = body.Y + 18, bw = body.Width - 48;
    var note = F(Fonts.Ui, 13.5f);
    Line(g, "Let Claude, Codex, Cursor and Hermes use the Works apps on this PC.", note, Theme.Muted, new RectangleF(x, y, bw, 22));
    y += 30;
    var apps = new List<string>();
    foreach (var a in Catalog.Apps) if (a.McpName != null && core.IsInstalled(a)) apps.Add(a.Title);
    if (apps.Count == 0) {
      y += Para(g, "Install ClipWorks, RoadWorks, VoxWorks or LeafWorks first, then connect AI apps to them here.", note, Theme.Muted, new RectangleF(x, y, Math.Min(bw, 640), 44), StringAlignment.Near) + 12;
    } else {
      Line(g, "Connects", F(Fonts.UiBold, 12.5f), Theme.Dim, new RectangleF(x, y, 70, 20));
      Line(g, string.Join("  ·  ", apps.ToArray()), note, Theme.Fg, new RectangleF(x + 76, y, bw - 76, 20));
      y += 32;
    }
    if (aiRows == null) { Line(g, "Looking at this PC's AI apps…", note, Theme.Dim, new RectangleF(x, y, bw, 24)); return; }
    foreach (var row in aiRows) { AiRowView(g, row, x, y, bw, apps.Count > 0); y += AiRowH; }
    Fill(g, Theme.Rule, x, y, bw, 1);
    if (aiMessage != null) Para(g, aiMessage, note, aiBad ? Theme.Off : Theme.Fg, new RectangleF(x, y + 12, Math.Min(bw, 680), Math.Max(24, body.Bottom - y - 24)), StringAlignment.Near);
  }

  void AiRowView(Graphics g, AiRow row, float x, float y, float bw, bool canConnect) {
    var c = row.Client;
    Fill(g, Theme.Rule, x, y, bw, 1);
    Line(g, c.Name, F(Fonts.UiBold, 14), Theme.Fg, new RectangleF(x, y + 8, 170, 22));
    Color sc;
    string st = AiStateText(row, out sc);
    Line(g, st, F(Fonts.UiBold, 12), sc, new RectangleF(x + 170, y + 8, Math.Max(60, bw - 170 - 200), 22));
    bool problem = row.Problem != null;   // the path in red: that's the file to look at
    Line(g, row.Path, F(Fonts.Mono, 11.5f), problem ? Theme.Off : Theme.Dim, new RectangleF(x, y + 32, bw - 210, 18), StringAlignment.Near, true);
    if (aiBusy != null || problem) return;   // one change at a time
    float bx = x + bw;
    if (row.Any) {
      bx -= ButtonWidth(g, "Remove");
      Button(g, bx, y + 13, 28, "Remove", Look.Danger, "ai:remove:" + c.Id, delegate { AiChange(c, false); });
      bx -= 8;
    }
    var state = row.State;
    if (canConnect && state != AiState.Connected) {
      string label = state == AiState.Outdated ? "Update" : "Connect";
      bx -= ButtonWidth(g, label);
      Button(g, bx, y + 13, 28, label, Look.Outline, "ai:connect:" + c.Id, delegate { AiChange(c, true); });
    }
  }

  string AiStateText(AiRow row, out Color c) {
    if (aiBusy == row.Client.Id) { c = Theme.Call; return aiConnecting ? "Connecting…" : "Removing…"; }
    if (row.Problem != null) { c = Theme.Off; return "Can't read its settings"; }
    switch (row.State) {
      case AiState.Connected: c = Theme.On; return "Connected";
      case AiState.Outdated: c = Theme.Call; return "Needs update";
      default: c = row.Found ? Theme.Dim : Theme.Faint; return row.Found ? "Not connected" : "Not found on this PC";
    }
  }

  // ---------------------------------------------------------------------------------------------- dialogs
  // The box every question uses: 10 px corners, a 15 px bold title with a 12 px app-colour square, and a footer on the card
  // colour for the buttons. Returns the footer's top.
  float DialogFrame(Graphics g, RectangleF box, string title, string right) {
    using (var path = Round(box, 10)) {
      using (var b = new SolidBrush(Theme.Surface)) g.FillPath(b, path);
      var state = g.Save();
      g.SetClip(path, CombineMode.Intersect);
      Fill(g, Theme.Card, box.X, box.Bottom - 56, box.Width, 56);
      Fill(g, Theme.Rule, box.X, box.Bottom - 56, box.Width, 1);
      Fill(g, Theme.Rule, box.X, box.Y + 47, box.Width, 1);
      g.Restore(state);
      using (var p = new Pen(Theme.Rule, 1f)) g.DrawPath(p, path);
    }
    RFill(g, Theme.App, new RectangleF(box.X + 20, box.Y + 18, 12, 12), 2);
    var tf = Fonts.Get(Fonts.Ui, 15, FontStyle.Bold);
    Line(g, title, tf, Theme.Fg, new RectangleF(box.X + 40, box.Y, box.Width - 60, 47));
    if (right != null) Line(g, right, F(Fonts.Mono, 12), Theme.Dim, new RectangleF(box.X + 20, box.Y, box.Width - 40, 47), StringAlignment.Far);
    return box.Bottom - 56;
  }

  void Dialog(Graphics g, float W, float H) {
    Fill(g, Color.FromArgb(140, 0, 0, 0), 0, TopH, W, H - TopH);
    if (ask.Tour != null) { TourCard(g, W, H); return; }
    if (ask.Models != null) { ModelCard(g, W, H); return; }
    // A question is 460 wide; notes (one button, no No) get more room. The box grows with its text.
    float dw = ask.No == null ? 540 : 460;
    var tf = F(Fonts.Ui, 13.5f);
    float textH = Math.Max(48, Math.Min(H - TopH - 200, TextHeight(g, ask.Text, tf, dw - 40)));
    float dh = 48 + 16 + textH + 16 + 56, dx = SpineW + (W - SpineW - dw) / 2, dy = TopH + (H - TopH - dh) / 2;
    var box = new RectangleF(dx, dy, dw, dh);
    float foot = DialogFrame(g, box, ask.Title, null);
    Para(g, ask.Text, tf, ask.No == null ? Theme.Fg : Theme.Muted, new RectangleF(dx + 20, dy + 64, dw - 40, textH), StringAlignment.Near);
    float by = foot + 12, yw = ButtonWidth(g, ask.Yes);
    var current = ask;
    Button(g, dx + dw - 20 - yw, by, 32, ask.Yes, ask.Danger ? Look.Danger : Look.Primary, "ask:yes", delegate { ask = null; current.OnYes(); Invalidate(); });
    if (ask.No != null) Button(g, dx + dw - 20 - yw - 8 - ButtonWidth(g, ask.No), by, 32, ask.No, Look.Outline, "ask:no", delegate { ask = null; Invalidate(); });
  }

  // The welcome tour: one step at a time, the same size on every step (the tallest step's), with "2 of 5" in the header.
  void TourCard(Graphics g, float W, float H) {
    float dw = 560, textH = 0;
    var tf = F(Fonts.Ui, 13.5f);
    foreach (var s in ask.Tour) textH = Math.Max(textH, TextHeight(g, s.Text, tf, dw - 40));
    textH = Math.Min(H - TopH - 220, textH);
    float dh = 48 + 14 + 28 + 8 + textH + 16 + 56, dx = SpineW + (W - SpineW - dw) / 2, dy = TopH + (H - TopH - dh) / 2;
    var box = new RectangleF(dx, dy, dw, dh);
    float foot = DialogFrame(g, box, ask.Title, (ask.Step + 1) + " of " + ask.Tour.Count);
    var step = ask.Tour[ask.Step];
    Line(g, step.Title, F(Fonts.UiBold, 16), Theme.Fg, new RectangleF(dx + 20, dy + 60, dw - 40, 28));
    Para(g, step.Text, tf, Theme.Muted, new RectangleF(dx + 20, dy + 96, dw - 40, textH), StringAlignment.Near);
    float by = foot + 12;
    bool last = ask.Step == ask.Tour.Count - 1;
    string next = last ? "Get started" : "Next";
    float nw = ButtonWidth(g, next);
    Button(g, dx + dw - 20 - nw, by, 32, next, Look.Primary, "ask:next", delegate { TourMove(1); });
    if (ask.Step > 0) Button(g, dx + dw - 20 - nw - 8 - ButtonWidth(g, "Back"), by, 32, "Back", Look.Outline, "ask:back", delegate { TourMove(-1); });
    if (!last) Button(g, dx + 12, by, 32, "Skip tour", Look.Plain, "ask:skip", delegate { ask = null; Invalidate(); });
  }

  // The AI model question: this PC's check, then one row per model. A model this PC can't run is greyed, says why in plain
  // words and can't be ticked; one already on this PC stays ticked. The total is what Confirm will download.
  void ModelCard(Graphics g, float W, float H) {
    var rows = ask.Models;
    const float RowH = 40;
    float dw = Math.Min(W - SpineW - 40, 660), dh = 48 + 12 + 24 + 30 + rows.Count * RowH + 12 + 56;
    float dx = SpineW + (W - SpineW - dw) / 2, dy = TopH + Math.Max(8, (H - TopH - dh) / 2);
    var box = new RectangleF(dx, dy, dw, dh);
    float foot = DialogFrame(g, box, ask.Title, null);
    float y = dy + 48 + 12;
    Line(g, "This PC", F(Fonts.UiBold, 12.5f), Theme.Dim, new RectangleF(dx + 20, y, 70, 22));
    Line(g, ask.Hw.Summary(), F(Fonts.Ui, 13.5f), Theme.Fg, new RectangleF(dx + 92, y, dw - 112, 22));
    y += 24;
    Line(g, "Tick the models to download with it. Greyed ones can't run on this PC.", F(Fonts.Ui, 13.5f), Theme.Muted, new RectangleF(dx + 20, y, dw - 40, 22));
    y += 30;
    double mb = 0;
    foreach (var row in rows) {
      var m = row.Model;
      bool can = row.Why == "", locked = !can || row.Here;
      var r = new RectangleF(dx + 10, y, dw - 20, RowH - 2);
      string key = "ask:model:" + m.Key;
      if (!locked && Hovered(key)) RFill(g, Theme.Card, r, 4);
      var cb = new RectangleF(dx + 22, y + 11, 16, 16);
      bool ticked = row.On || (row.Here && can);
      if (ticked) RFill(g, Palette.Alpha(Theme.App, row.Here ? 0.5 : 1.0), cb, 3);
      using (var path = Round(cb, 3)) using (var p = new Pen(can ? Theme.Muted : Theme.Faint, 1f)) g.DrawPath(p, path);
      if (ticked) using (var p = new Pen(Theme.OnApp, 2f)) g.DrawLines(p, new[] { new PointF(cb.X + 3.5f, cb.Y + 8.5f), new PointF(cb.X + 6.5f, cb.Y + 11.5f), new PointF(cb.X + 12.5f, cb.Y + 4.5f) });
      Line(g, m.Name, F(Fonts.UiBold, 13.5f), can ? Theme.Fg : Theme.Dim, new RectangleF(dx + 50, y + 1, dw - 180, 20));
      Line(g, row.Here ? "On this PC" : m.Mb < 1 ? "<1 MB" : m.Mb.ToString("0") + " MB", F(Fonts.Mono, 12), can ? Theme.Muted : Theme.Dim, new RectangleF(dx + 50, y + 1, dw - 72, 20), StringAlignment.Far);
      Line(g, can ? m.Tools : "Can't run on this PC: " + row.Why, F(Fonts.Ui, 12), can ? Theme.Muted : Theme.Off, new RectangleF(dx + 50, y + 20, dw - 72, 18));
      if (!locked) AddHot(r, key, delegate { row.On = !row.On; Invalidate(); });
      if (row.On && !row.Here) mb += m.Mb;
      y += RowH;
    }
    float by = foot + 12;
    Line(g, mb > 0 ? "To download " + (mb >= 1024 ? (mb / 1024).ToString("0.0") + " GB" : mb.ToString("0") + " MB") : "No models ticked", F(Fonts.Mono, 12), Theme.Muted, new RectangleF(dx + 20, by, 200, 32));
    float yw = ButtonWidth(g, ask.Yes);
    var current = ask;
    Button(g, dx + dw - 20 - yw, by, 32, ask.Yes, Look.Primary, "ask:yes", delegate { ask = null; current.OnYes(); Invalidate(); });
    Button(g, dx + dw - 20 - yw - 8 - ButtonWidth(g, ask.No), by, 32, ask.No, Look.Outline, "ask:no", delegate { ask = null; Invalidate(); });
  }

  static float TextHeight(Graphics g, string s, Font f, float width) {
    using (var fmt = (StringFormat)Typo.Clone()) return g.MeasureString(s, f, new SizeF(width, 2000), fmt).Height;
  }

  // ---------------------------------------------------------------------------------------------- drawing helpers
  // While a question is open only its buttons and the window buttons take clicks.
  void AddHot(RectangleF r, string key, Action click) {
    if (ask != null && !key.StartsWith("ask:") && !key.StartsWith("win:")) return;
    hots.Add(new Hot { R = r, Key = key, Click = click });
  }

  bool Hovered(string key) { return hover == key && (ask == null || key.StartsWith("ask:") || key.StartsWith("win:")); }

  // The tooltip of the button under the mouse, to its right.
  void DrawTip(Graphics g) {
    KeyValuePair<RectangleF, string> t;
    if (hover == null || ask != null || !tips.TryGetValue(hover, out t)) return;
    var f = F(Fonts.Ui, 12);
    var r = new RectangleF(t.Key.Right + 8, t.Key.Y + (t.Key.Height - 24) / 2, Width(g, t.Value, f) + 18, 24);
    RFill(g, Theme.Fg, r, 4);
    Line(g, t.Value, f, Theme.Surface, r, StringAlignment.Center);
  }

  float ButtonWidth(Graphics g, string text) { return Width(g, text, F(Fonts.UiBold, 12.5f)) + 24; }

  // 12.5 px semibold on a 5 px radius. Primary and Fill are filled with the app colour (tint: another app's own colour);
  // Outline has a 1 px rule border; Danger is Outline with the "off" text; Plain buttons in the toolbar are borderless until
  // the mouse is over them. Primary also answers the Enter key.
  float Button(Graphics g, float x, float y, float h, string text, Look look, string key, Action click, AppInfo tint = null) {
    var f = F(Fonts.UiBold, 12.5f);
    float w = Width(g, text, f) + 24;
    var r = new RectangleF(x, y, w, h);
    bool hov = Hovered(key);
    Color fg = Theme.Fg;
    switch (look) {
      case Look.Primary: case Look.Fill: {
        Color fill = tint != null ? tint.Accent : Theme.App;
        RFill(g, hov ? Theme.Mix(fill, Theme.OnColor(fill), 0.12) : fill, r, 5);
        fg = Theme.OnColor(fill);
        break;
      }
      case Look.Danger: case Look.Outline:
        if (hov) RFill(g, Theme.Card, r, 5);
        ROutline(g, Theme.Rule, r, 5);
        if (look == Look.Danger) fg = Theme.Off;
        break;
      case Look.PlainDanger: if (hov) RFill(g, Palette.Alpha(Theme.Rule, 0.7), r, 5); fg = Theme.Off; break;
      default: if (hov) RFill(g, Palette.Alpha(Theme.Rule, 0.7), r, 5); break;
    }
    Line(g, text, f, fg, r, StringAlignment.Center);
    AddHot(r, key, click);
    if (look == Look.Primary && primary == null && !key.StartsWith("ask:")) primary = click;
    return w;
  }

  static Font F(string family, float px) { return Fonts.Get(family, px); }

  static void Fill(Graphics g, Color c, float x, float y, float w, float h) { using (var b = new SolidBrush(c)) g.FillRectangle(b, x, y, w, h); }
  static void Fill(Graphics g, Color c, RectangleF r) { Fill(g, c, r.X, r.Y, r.Width, r.Height); }

  static GraphicsPath Round(RectangleF r, float rad) {
    var p = new GraphicsPath();
    float d = rad * 2;
    p.AddArc(r.X, r.Y, d, d, 180, 90);
    p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
    p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
    p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
    p.CloseFigure();
    return p;
  }

  static void RFill(Graphics g, Color c, RectangleF r, float rad) {
    using (var path = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, path);
  }

  static void ROutline(Graphics g, Color c, RectangleF r, float rad) {
    using (var path = Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), rad)) using (var p = new Pen(c, 1f)) g.DrawPath(p, path);
  }

  static void Outline(Graphics g, Color c, RectangleF r, bool dashed) {
    using (var p = new Pen(c, 1f)) {
      if (dashed) p.DashPattern = new float[] { 4, 3 };
      g.DrawRectangle(p, r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
    }
  }

  static readonly StringFormat Typo = MakeFormat();

  static StringFormat MakeFormat() {
    var f = (StringFormat)StringFormat.GenericTypographic.Clone();
    f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
    return f;
  }

  static float Width(Graphics g, string s, Font f) { return g.MeasureString(s, f, PointF.Empty, Typo).Width; }

  // One line, cut with an ellipsis (or in the middle, for a folder path) when it doesn't fit.
  static void Line(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment align = StringAlignment.Near, bool path = false) {
    using (var fmt = (StringFormat)Typo.Clone())
    using (var b = new SolidBrush(c)) {
      fmt.Alignment = align; fmt.LineAlignment = StringAlignment.Center;
      fmt.FormatFlags |= StringFormatFlags.NoWrap;
      fmt.Trimming = path ? StringTrimming.EllipsisPath : StringTrimming.EllipsisCharacter;
      g.DrawString(s, f, b, r, fmt);
    }
  }

  // Wrapped text from the top of the box; returns the height it took.
  static float Para(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment align) {
    using (var fmt = (StringFormat)Typo.Clone())
    using (var b = new SolidBrush(c)) {
      fmt.Alignment = align; fmt.Trimming = StringTrimming.EllipsisWord;
      g.DrawString(s, f, b, r, fmt);
      return Math.Min(r.Height, g.MeasureString(s, f, new SizeF(r.Width, 1000), fmt).Height);
    }
  }

  static int Percent(Job j) { return j.Total > 0 ? (int)Math.Min(100, j.Got * 100 / j.Total) : 0; }

  static string Mb(long bytes) {
    if (bytes <= 0) return "unknown size";
    double mb = bytes / 1000000.0;
    if (mb >= 1000) return (mb / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
    return mb.ToString(mb >= 10 ? "0" : "0.0", CultureInfo.InvariantCulture) + " MB";
  }

  static string When(string iso) {
    DateTime d;
    if (iso != null && DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d))
      return d.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
    return "Unknown";
  }

  static string Ago(DateTime t) {
    var span = DateTime.Now - t;
    if (span.TotalSeconds < 60) return "just now";
    if (span.TotalMinutes < 60) return (int)span.TotalMinutes + " min ago";
    return "at " + t.ToString("HH:mm", CultureInfo.InvariantCulture);
  }
}

// The app icons (assets\<id>\<id>-256.png), built into BaseWorks by build.ps1 as the resources icon-<id>.png. An icon that
// isn't there (a build without them) is drawn as a tile of the app's colour.
static class AppIcons {
  static readonly Dictionary<string, Image> cache = new Dictionary<string, Image>();

  public static void Draw(Graphics g, RectangleF r, AppInfo a) {
    Image img;
    lock (cache) {
      if (!cache.TryGetValue(a.Id, out img)) {
        using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("icon-" + a.Id + ".png"))
          if (s != null) using (var loaded = Image.FromStream(s)) img = new Bitmap(loaded);   // a copy: FromStream needs its stream kept
        cache[a.Id] = img;
      }
    }
    if (img == null) { using (var b = new SolidBrush(a.Accent)) g.FillRectangle(b, r); return; }
    var mode = g.InterpolationMode;
    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
    g.DrawImage(img, r);
    g.InterpolationMode = mode;
  }
}
