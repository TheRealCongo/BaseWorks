// BaseWorks' colours: the Spine themes (Light, Dark, High contrast) and the app colour, picked once and read by the window's
// painting. The theme is kept in BaseWorks.settings.json ("Theme"); the old ids from before the Spine look still load.
using System;
using System.Drawing;

static class Theme {
  public const string Light = "light", Dark = "dark", HighContrast = "high-contrast";
  public static readonly string[] Ids = { Light, Dark, HighContrast };

  public static Color Bg, Surface, Card, Field, Rule, Fg, Muted, Dim, Faint, On, Off, Call;
  public static readonly Color App = Palette.Hex("#F5B400");   // BaseWorks' Works colour
  public static Color OnApp = OnColor(App);                      // text on it, by contrast
  public static string Id = Light;

  // Saved ids map to the three themes: console, midnight and od-green were dark; paper and anything unknown is light.
  public static string Normalize(string id) {
    switch ((id ?? "").Trim().ToLowerInvariant()) {
      case "dark": case "console": case "midnight": case "od-green": return Dark;
      case "high-contrast": case "highcontrast": case "contrast": return HighContrast;
      default: return Light;
    }
  }

  public static string Label(string id) { return id == Dark ? "Dark" : id == HighContrast ? "High contrast" : "Light"; }

  public static void Apply(string id) {
    Id = Normalize(id);
    Action<string, string, string, string, string, string, string, string, string, string, string, string> set =
      delegate(string bg, string surface, string card, string field, string rule, string fg, string muted, string dim, string faint, string on, string off, string call) {
        Bg = Palette.Hex(bg); Surface = Palette.Hex(surface); Card = Palette.Hex(card); Field = Palette.Hex(field); Rule = Palette.Hex(rule);
        Fg = Palette.Hex(fg); Muted = Palette.Hex(muted); Dim = Palette.Hex(dim); Faint = Palette.Hex(faint);
        On = Palette.Hex(on); Off = Palette.Hex(off); Call = Palette.Hex(call);
      };
    if (Id == Dark) set("#16181B", "#1C1E21", "#24272B", "#1C1E21", "#383C41", "#E5E7E9", "#A8AFB5", "#8A929A", "#5A6168", "#4CC27A", "#F0645A", "#7FB2E5");
    else if (Id == HighContrast) set("#000000", "#000000", "#0D0D0D", "#000000", "#FFFFFF", "#FFFFFF", "#E6E6E6", "#CCCCCC", "#9A9A9A", "#55FF88", "#FF5555", "#7AD0FF");
    else set("#F4F6F8", "#FFFFFF", "#F4F6F8", "#FFFFFF", "#DADFE4", "#14171B", "#555D66", "#666E77", "#A3AAB1", "#24764A", "#C9362B", "#2F6AA3");
  }

  // Dark text or white text on a colour, whichever contrasts more.
  public static Color OnColor(Color c) {
    var dark = Palette.Hex("#14171B");
    return Contrast(c, dark) >= Contrast(c, Color.White) ? dark : Color.White;
  }

  static double Luminance(Color c) {
    Func<int, double> lin = delegate(int v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); };
    return 0.2126 * lin(c.R) + 0.7152 * lin(c.G) + 0.0722 * lin(c.B);
  }

  static double Contrast(Color a, Color b) {
    double x = Luminance(a), y = Luminance(b);
    return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
  }

  public static Color Mix(Color a, Color b, double t) {
    return Color.FromArgb((int)Math.Round(a.R + (b.R - a.R) * t), (int)Math.Round(a.G + (b.G - a.G) * t), (int)Math.Round(a.B + (b.B - a.B) * t));
  }

  static Theme() { Apply(Light); }
}
