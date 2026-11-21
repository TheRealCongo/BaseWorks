// A stand-in for a Works app, for testing BaseWorks on this PC (test only, never shipped). The tests' local release server
// publishes it as ClipWorks.exe, RoadWorks.exe and so on with a standin.json beside it, so the window shows which app it
// is, the version it was published as, where it's installed, the file BaseWorks wrote beside it and the work folder that
// file names. Like a real app it saves into that work folder: simulated-work.txt, rewritten on each start.
// --quiet (or WORKS_TEST_OFFSCREEN=1, which the automated tests set) opens it off every monitor, with no taskbar button
// and without taking the focus; the window still exists, so BaseWorks can ask it to close.
// --tray: like RoadWorks and VoxWorks with "close to tray" on, its close button only hides it. --quit, run from the same
// folder, makes that copy save and quit (it leaves quit-by-request.txt beside it) and shows nothing itself.
// <script>.js or <script>.cjs: a stdio AI bridge, as the apps' own programs run them under ELECTRON_RUN_AS_NODE: no
// window, nothing to close; it runs until it's ended, two minutes at most.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

static class StandIn {
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

  [STAThread]
  static void Main(string[] args) {
    if (args.Length > 0 && (args[0].EndsWith(".js", StringComparison.OrdinalIgnoreCase) || args[0].EndsWith(".cjs", StringComparison.OrdinalIgnoreCase))) {
      Thread.Sleep(120000);
      return;
    }
    if (Array.IndexOf(args, "--quit") >= 0) {
      try { using (var quit = EventWaitHandle.OpenExisting(QuitEvent)) quit.Set(); } catch (Exception) { }   // nothing running: nothing to do
      return;
    }
    try { SetProcessDPIAware(); } catch (Exception) { }
    Application.EnableVisualStyles();
    Application.Run(new StandInForm(Array.IndexOf(args, "--quiet") >= 0, Array.IndexOf(args, "--tray") >= 0));
  }

  // One per program file, so --quit reaches the copy running from the same folder.
  public static string QuitEvent { get { return "WorksStandInQuit:" + Application.ExecutablePath.ToLowerInvariant().Replace('\\', '/'); } }
}

class StandInForm : Form {
  readonly string title = "Works app", code = "", version = "unknown", folder, hubState, work = "None given", started;
  readonly Color tile = Palette.Surface, accent = Palette.Accent;
  readonly float S = 1f;
  readonly bool hidden = TestMode.Offscreen, tray;
  bool quitting;

  public StandInForm(bool quiet, bool tray) {
    hidden |= quiet;
    this.tray = tray;
    folder = Path.GetDirectoryName(Application.ExecutablePath);
    started = DateTime.Now.ToString("HH:mm:ss");
    try {
      var d = Json.Parse(File.ReadAllText(Path.Combine(folder, "standin.json")));
      title = Json.Str(d, "title") ?? title; code = Json.Str(d, "code") ?? ""; version = Json.Str(d, "version") ?? version;
      tile = Palette.Hex(Json.Str(d, "tile") ?? "#12161b"); accent = Palette.Hex(Json.Str(d, "accent") ?? "#F5B400");
      string hubFile = Json.Str(d, "hubFile");
      hubState = hubFile == null ? "None" : HubState(Path.Combine(folder, hubFile), ref work);
    } catch (Exception ex) {
      hubState = "standin.json couldn't be read (" + ex.Message + ")";
    }
    if (Path.IsPathRooted(work)) {
      try { File.WriteAllText(Path.Combine(work, "simulated-work.txt"), title + " " + version + " saved this at " + started + ".\r\n"); }
      catch (Exception ex) { work += " (couldn't save: " + ex.Message + ")"; }
    }
    Text = title + " " + version + " (simulated)";
    FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
    BackColor = Palette.Bg; DoubleBuffered = true;
    try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
    using (var g = Graphics.FromHwnd(IntPtr.Zero)) S = g.DpiX / 96f;
    ClientSize = Size.Round(new SizeF(600 * S, 372 * S));
    if (hidden) { StartPosition = FormStartPosition.Manual; Location = new Point(-32000, -32000); }
    if (tray) {
      var quit = new EventWaitHandle(false, EventResetMode.AutoReset, StandIn.QuitEvent);
      new Thread(delegate() {
        quit.WaitOne();
        try { File.WriteAllText(Path.Combine(folder, "quit-by-request.txt"), title + " " + version + " saved and quit at " + DateTime.Now.ToString("HH:mm:ss") + ".\r\n"); } catch (Exception) { }
        BeginInvoke((MethodInvoker)delegate { quitting = true; Close(); });
      }) { IsBackground = true }.Start();
    }
  }

  protected override void OnFormClosing(FormClosingEventArgs e) {
    if (tray && !quitting && e.CloseReason != CloseReason.WindowsShutDown) { e.Cancel = true; Hide(); return; }   // to the tray (WM_CLOSE reads as None)
    base.OnFormClosing(e);
  }

  protected override CreateParams CreateParams {
    get {
      var cp = base.CreateParams;
      if (hidden) cp.ExStyle = TestMode.Hide(cp.ExStyle);
      return cp;
    }
  }

  protected override bool ShowWithoutActivation { get { return hidden; } }

  // The file's name and who manages the app; its DataFolder (dataFolder in ClipWorks' install.json) is the app's work
  // folder.
  static string HubState(string file, ref string work) {
    if (!File.Exists(file)) return "Missing: " + Path.GetFileName(file);
    try {
      var d = Json.Parse(File.ReadAllText(file));
      work = Json.Str(d, "DataFolder") ?? Json.Str(d, "dataFolder") ?? work;
      return Path.GetFileName(file) + " · managed by " + (Json.Str(d, "ManagedBy") ?? Json.Str(d, "managedBy") ?? "nobody");
    } catch (Exception ex) {
      return "Unreadable: " + ex.Message;
    }
  }

  protected override void OnPaint(PaintEventArgs e) {
    var g = e.Graphics;
    g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    g.ScaleTransform(S, S);
    float W = ClientSize.Width / S;
    using (var b = new SolidBrush(tile)) g.FillRectangle(b, 0, 0, W, 116);
    using (var b = new SolidBrush(accent)) g.FillRectangle(b, 24, 18, 80, 80);
    using (var b = new SolidBrush(Palette.OnAccent)) using (var f = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
      g.DrawString(code, Fonts.Get(Fonts.UiBold, 34), b, new RectangleF(24, 18, 80, 80), f);
    using (var b = new SolidBrush(Palette.Fg)) g.DrawString(title, Fonts.Get(Fonts.UiBold, 30), b, 124, 26);
    var badge = new RectangleF(126, 70, 128, 22);
    using (var p = new Pen(Palette.Alpha(Palette.Accent, 0.55))) g.DrawRectangle(p, badge.X, badge.Y, badge.Width, badge.Height);
    using (var b = new SolidBrush(Palette.Accent)) using (var f = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
      g.DrawString("SIMULATED APP", Fonts.Get(Fonts.Mono, 11), b, badge, f);

    float y = 136;
    Row(g, "VERSION", version, Fonts.Get(Fonts.Mono, 22), Palette.Accent, ref y, W);
    Row(g, "FOLDER", folder, Fonts.Get(Fonts.Mono, 13), Palette.Fg, ref y, W);
    Row(g, "FROM BASEWORKS", hubState, Fonts.Get(Fonts.Mono, 13), Palette.Fg, ref y, W);
    Row(g, "WORK FOLDER", work, Fonts.Get(Fonts.Mono, 13), Palette.Fg, ref y, W);
    Row(g, "STARTED", started + " · process " + Process.GetCurrentProcess().Id, Fonts.Get(Fonts.Mono, 13), Palette.Fg, ref y, W);
  }

  static void Row(Graphics g, string label, string value, Font f, Color c, ref float y, float W) {
    using (var b = new SolidBrush(Palette.Dim)) g.DrawString(label, Fonts.Get(Fonts.Mono, 11), b, 24, y);
    using (var b = new SolidBrush(c)) using (var fmt = new StringFormat { Trimming = StringTrimming.EllipsisPath, FormatFlags = StringFormatFlags.NoWrap })
      g.DrawString(value, f, b, new RectangleF(24, y + 16, W - 48, f.Size + 10), fmt);
    y += f.Size > 20 ? 52 : 40;
  }
}
