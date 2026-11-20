// Shared parts of every BaseWorks program: JSON, the test mode, the palette and the fonts.
// C# 5 for Windows' own compiler (.NET Framework 4.x).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

// The JSON GitHub's answers, the settings files and the hub's state use: plain objects of strings, numbers and booleans.
static class Json {
  public static Dictionary<string, object> Parse(string text) {
    var o = Read(text) as Dictionary<string, object>;
    return o ?? new Dictionary<string, object>();
  }

  // Any JSON value: an object is a Dictionary<string, object>, an array an object[]. Throws on text that isn't JSON.
  public static object Read(string text) { return Serializer().DeserializeObject(text); }

  public static string Write(object o) { return Serializer().Serialize(o); }

  // No 2 MB cap: Works Connector passes on whatever an AI app sends, and tool lists can be long.
  static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 1000 }; }

  public static string Str(Dictionary<string, object> d, string key) {
    object v;
    return d != null && d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;
  }

  public static bool Bool(Dictionary<string, object> d, string key) {
    object v;
    return d != null && d.TryGetValue(key, out v) && v is bool && (bool)v;
  }

  public static long Long(Dictionary<string, object> d, string key) {
    object v;
    if (d == null || !d.TryGetValue(key, out v) || v == null) return 0;
    try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch (Exception) { return 0; }
  }
}

// The automated tests set WORKS_TEST_OFFSCREEN=1 for everything they start: a window then opens off every monitor, with
// no taskbar button, and never takes the focus. Nothing a user runs sets it.
static class TestMode {
  public static readonly bool Offscreen = Environment.GetEnvironmentVariable("WORKS_TEST_OFFSCREEN") == "1";
  // WS_EX_TOOLWINDOW and WS_EX_NOACTIVATE on, and WS_EX_APPWINDOW (which WinForms adds, and which keeps a taskbar button) off.
  public static int Hide(int exStyle) { return (exStyle | 0x80 | 0x08000000) & ~0x40000; }
}

static class Palette {
  public static readonly Color Bg = Hex("#0b0d10"), Surface = Hex("#12161b"), Field = Hex("#0e1216"), Rule = Hex("#252c34"),
    Edge = Hex("#2f3742"), Frame = Hex("#2a313a"), Fg = Hex("#e6edf2"), Soft = Hex("#c3ccd5"), Muted = Hex("#a3afba"), Dim = Hex("#8b97a3"),
    Faint = Hex("#414b57"), Track = Hex("#2b3139"), Accent = Hex("#F5B400"), OnAccent = Hex("#1C2029"), Green = Hex("#3fbf5a"), Red = Hex("#e0463c");

  public static Color Hex(string hex) {
    hex = hex.TrimStart('#');
    return Color.FromArgb(Convert.ToInt32(hex.Substring(0, 2), 16), Convert.ToInt32(hex.Substring(2, 2), 16), Convert.ToInt32(hex.Substring(4, 2), 16));
  }

  public static Color Alpha(Color c, double a) { return Color.FromArgb((int)Math.Round(a * 255), c); }
}

// Windows ships Segoe UI and Cascadia Mono (Consolas before Windows 11), so no font files are bundled: the Spine stacks' fallbacks.
static class Fonts {
  // Field initialisers run in order, so the installed list is filled before the names below are picked.
  static readonly HashSet<string> installed = Installed();
  static readonly Dictionary<string, Font> cache = new Dictionary<string, Font>();

  static HashSet<string> Installed() {
    var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    using (var fc = new InstalledFontCollection()) foreach (var f in fc.Families) set.Add(f.Name);
    return set;
  }

  static string Pick(params string[] names) { foreach (var n in names) if (installed.Contains(n)) return n; return "Segoe UI"; }

  public static readonly string Ui = Pick("Segoe UI"), UiBold = Pick("Segoe UI Semibold", "Segoe UI"),
    Mono = Pick("Cascadia Mono", "Consolas"), CodeFace = Pick("Segoe UI Semibold", "Segoe UI");

  // Sizes are in pixels, already scaled by the caller.
  public static Font Get(string family, float px) { return Get(family, px, FontStyle.Regular); }

  public static Font Get(string family, float px, FontStyle style) {
    string key = family + "|" + px.ToString("0.0") + "|" + (int)style;
    Font f;
    if (!cache.TryGetValue(key, out f)) { f = new Font(family, px, style, GraphicsUnit.Pixel); cache[key] = f; }
    return f;
  }
}
