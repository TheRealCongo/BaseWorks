// The apps BaseWorks knows (WORKS-IDENTITY.md). Id is the app's lowercase Works name: its --open argument, its key in
// state.json and the --app it gives Works Connector. Title is its Works name, which is also its GitHub repo
// (TheRealCongo/<Title>), its release zip (<Title>.zip, with <Title>.zip.sha256 beside it) and its work folder in Works.
// Folder is where it installs in the apps folder; Exe is the program file inside its zip. Beside the program BaseWorks
// writes the one file the app reads, and every one of them carries the app's work folder in Works:
//   SettingsFile     <App>.settings.json: ManagedBy and DataFolder, other fields kept (CapWorks keeps its hotkey there)
//   InstalledMarker  the file the app's own installer leaves to say "this copy is installed" (ClipWorks' install.json)
// ConnectorKey is the field in that file where BaseWorks records Works Connector's path, for an app that AI apps reach
// through it (src\Connector\Connector.cs).
//   BridgeScript  the stdio bridge the app's own program runs (under ELECTRON_RUN_AS_NODE, no window) for an AI app set up
//                 without BaseWorks; an update or uninstall ends those processes itself (HubCore.EndBridges)
//   QuitArg       the argument that makes a running copy save and quit without showing anything, for an app whose close
//                 button can hide it to the tray (HubCore.CloseRunning)
// An app with a ConnectorKey also has an entry in AI apps' MCP settings, which BaseWorks writes (AiApps.cs):
//   McpName       the entry's name there, as the app itself names its server
//   AgentFolder   the app's profile in %APPDATA%, where it keeps agent.json
//   ToolList      the tool list the app ships, for the connector to answer from before the app has ever run
//   LaunchArg     an argument the connector starts the app with; AiSwitch: the app has its own "let AI agents in" switch
//   ToolTimeout   seconds an AI app waits for one tool (Codex and Hermes take it; ClipWorks' renders run long)
// Icon: assets\<id>\<id>-256.png, built into BaseWorks for its window.
using System.Drawing;

class AppInfo {
  public string Id, Title, Folder, Exe, SettingsFile, InstalledMarker, ConnectorKey, BridgeScript, QuitArg, Blurb, Code;
  public string McpName, AgentFolder, ToolList, LaunchArg;
  public bool AiSwitch;
  public int ToolTimeout;
  public bool AiModels;   // ClipWorks: installing asks which of its AI models this PC can run and should download (Models.cs)
  public Color Tile, Accent;
  public string Repo { get { return Title; } }
  public string Zip { get { return Title + ".zip"; } }
}

static class Catalog {
  public const string Owner = "TheRealCongo";

  public static readonly AppInfo Hub = new AppInfo {
    Id = "baseworks", Title = "BaseWorks", Folder = "BaseWorks", Exe = "BaseWorks.exe", Code = "Ba",
    Blurb = "Installs, updates and opens the Works apps", Tile = Palette.Hex("#483C15"), Accent = Palette.Hex("#F5B400") };

  public static readonly AppInfo[] Apps = {
    // A packaged ClipWorks without install.json beside it opens its install window instead of the editor (main.js).
    new AppInfo { Id = "clipworks", Title = "ClipWorks", Folder = "ClipWorks", Exe = "ClipWorks.exe", Code = "Cl",
      InstalledMarker = "install.json", ConnectorKey = "connectorPath", BridgeScript = "mcp-stdio.js", AiModels = true,
      McpName = "clipworks", AgentFolder = "ClipWorks", ToolList = @"resources\app\agent-tools.default.json", ToolTimeout = 1800,
      Blurb = "Video editor with AI tools that run on your PC", Tile = Palette.Hex("#2B2352"), Accent = Palette.Hex("#7C4DFF") },
    new AppInfo { Id = "roadworks", Title = "RoadWorks", Folder = "RoadWorks", Exe = "RoadWorks.exe", Code = "Ro",
      SettingsFile = "RoadWorks.settings.json", ConnectorKey = "ConnectorPath", BridgeScript = "roadworks-mcp.cjs", QuitArg = "--quit",
      McpName = "roadworks", AgentFolder = "RoadWorks", ToolList = @"resources\mcp\agent-tools.default.json", LaunchArg = "--hidden", ToolTimeout = 180,
      Blurb = "Whiteboard, roadmap and release kits", Tile = Palette.Hex("#11383B"), Accent = Palette.Hex("#0FA3A0") },
    new AppInfo { Id = "voxworks", Title = "VoxWorks", Folder = "VoxWorks", Exe = "VoxWorks.exe", Code = "Vo",
      SettingsFile = "VoxWorks.settings.json", ConnectorKey = "ConnectorPath", BridgeScript = "voxworks-mcp.cjs", QuitArg = "--quit",
      McpName = "voxworks", AgentFolder = "VoxWorks", ToolList = @"resources\mcp\agent-tools.default.json", AiSwitch = true, ToolTimeout = 180,
      Blurb = "Calls and voice notes to text, on your own PC", Tile = Palette.Hex("#4B2A19"), Accent = Palette.Hex("#FF6A13") },
    // Reads DataFolder from its settings file (src/Recorder/Core.cs); AI apps don't reach it.
    new AppInfo { Id = "capworks", Title = "CapWorks", Folder = "CapWorks", Exe = "CapWorks.exe", Code = "Ca",
      SettingsFile = "CapWorks.settings.json",
      Blurb = "Screen and game recording, light on your PC", Tile = Palette.Hex("#152F52"), Accent = Palette.Hex("#1F7FFF") },
    // Its build ships resources/mcp inside resources (electron-builder.yml), and the connector starts it hidden with
    // --background (docs/spec/agent-tools.md).
    new AppInfo { Id = "leafworks", Title = "LeafWorks", Folder = "LeafWorks", Exe = "LeafWorks.exe", Code = "Le",
      SettingsFile = "LeafWorks.settings.json", ConnectorKey = "ConnectorPath", BridgeScript = "leafworks-mcp.cjs",
      McpName = "leafworks", AgentFolder = "LeafWorks", ToolList = @"resources\resources\mcp\agent-tools.default.json", LaunchArg = "--background", ToolTimeout = 180,
      Blurb = "Write and edit documents and PDFs, on your own PC", Tile = Palette.Hex("#16382A"), Accent = Palette.Hex("#23A55A") },
  };

  public static AppInfo Find(string id) {
    if (id == Hub.Id) return Hub;
    foreach (var a in Apps) if (a.Id == id) return a;
    return null;
  }
}
