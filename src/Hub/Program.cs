// BaseWorks: installs, updates and opens the Works apps from their GitHub Releases. No account or key: it keeps its
// choices in BaseWorks.settings.json beside it, which it makes the first time it opens.
//   BaseWorks.exe               the window
//   BaseWorks.exe --open <app>  what the app shortcuts run: opens the app straight away unless an update is waiting,
//                               then, with no window, checks for a newer BaseWorks and shows it in the window
//   BaseWorks.exe --ai-apps     the window on its AI apps page: what an app's "Connect in BaseWorks" runs
using System;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows.Forms;

static class Program {
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

  [STAThread]
  static int Main(string[] args) {
    try { SetProcessDPIAware(); } catch (Exception) { }
    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;   // GitHub needs TLS 1.2
    Application.EnableVisualStyles();
    Application.SetCompatibleTextRenderingDefault(false);

    string exe = Application.ExecutablePath, dir = Path.GetDirectoryName(exe);
    HubCore.CleanUpAfterHubUpdate(dir);
    string problem;
    var settings = HubSettings.Load(dir, out problem);
    HubCore core = null;
    if (settings != null) { try { core = new HubCore(settings, exe, Application.ProductVersion); } catch (HubException ex) { problem = ex.Message; } }
    if (core != null) try { core.PlaceConnector(); } catch (Exception) { }   // Works Connector for AI apps, when it differs

    string open = null;
    for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--open") open = args[i + 1];
    if (open != null && core != null && core.QuickOpen(Catalog.Find(open), null)) {
      // The app is open, as it always was. Then BaseWorks asks about itself, still with no window: a newer one shows in
      // the window (a window of this program that's already open comes forward and checks again). No newer one, or no
      // answer, and nothing more happens; the window's own checks deal with a GitHub that didn't answer.
      var update = core.SuiteUpdate();
      if (update == null || HubForm.ShowUpdateInOpenWindow(exe)) return 0;
      Application.Run(new HubForm(core, problem, open, false) { HubRelease = update });
      return 0;
    }

    if (open == null && Array.IndexOf(args, "--ai-apps") >= 0) open = HubForm.AiPage;
    Application.Run(new HubForm(core, problem, open, open != null && open != HubForm.AiPage));
    return 0;
  }
}
