# BaseWorks

One launcher for the Works apps: **ClipWorks** (video editor), **RoadWorks** (whiteboard and roadmap), **VoxWorks** (calls
and voice notes to text), **LeafWorks** (documents and PDFs) and **CapWorks** (screen and game recording). It installs,
updates and opens them from their public GitHub Releases. No account, no key, no server of its own.

It's a small native Windows program (Works Connector and the icons included), built with Windows' own C# compiler, so
there's no runtime to install. Open source under the MIT licence (see `LICENSE`).

## Getting it

Download `BaseWorks.zip` from the latest release of this repo, unzip it anywhere you like and run
`BaseWorks\BaseWorks.exe`. `BaseWorks.zip.sha256` beside it holds the zip's SHA-256 if you want to check the download.
The build is not code-signed yet, so Windows SmartScreen may warn on first start: choose **More info**, then **Run anyway**.

## What it does

- **It asks where things go, once.** The first time it opens, you choose where your work goes (default Documents) and
  where the apps go (default `%USERPROFILE%\Works AppData`). BaseWorks makes a **Works** folder with a folder for each app
  and tells each app its folder, so no app asks. Neither folder may sit inside the other, so updating or uninstalling an
  app never touches your work. The choice is kept in `BaseWorks.settings.json` beside `BaseWorks.exe`.
- **Updates go through BaseWorks.** It checks each app's latest GitHub release when it starts, every 30 minutes, when its
  window comes back to the front after 5 minutes, and on CHECK NOW. A check that doesn't get every answer, its own
  included, is tried again after 2, 5, then 10 minutes, then every 30. The apps never update themselves.
- **Every download is checked.** A release offers `<App>.zip` together with `<App>.zip.sha256`; BaseWorks downloads the
  zip, checks it against that SHA-256 and only then installs it. A release without a usable `.sha256` is never installed.
- **Shortcuts open apps through BaseWorks** (`BaseWorks.exe --open <app>`), so every launch checks for an update first.
  With no update waiting, or GitHub unreachable, the app opens straight away. After that, still with no window, BaseWorks
  asks about itself: a newer BaseWorks opens the window showing it, or, when a window of the same `BaseWorks.exe` is
  already open, that one comes forward and checks again.
- An open app is asked to close before an update (never forced), then opened again.
  - RoadWorks and VoxWorks can close to the tray, so their close button only hides them. When a few seconds pass and the
    app still runs with no window, BaseWorks runs `<app> --quit`, which saves and quits without showing anything, and
    waits up to 20 s more. A window that's still showing may be asking about unsaved work, so it's left to you.
  - The stdio bridges an app's own program runs for an AI app set up without BaseWorks (`mcp-stdio.js`,
    `roadworks-mcp.cjs`, `voxworks-mcp.cjs`, `leafworks-mcp.cjs` under `ELECTRON_RUN_AS_NODE`, no window) never count as
    the app being open. An update or uninstall ends them itself; they hold no work, and the AI app connects again.
- **Installing ClipWorks asks about its AI models first.** BaseWorks checks this PC's graphics card (WebGPU, through
  Direct3D 12) and memory, and lists ClipWorks' optional AI models; models this PC can't run are greyed out with the
  reason. **CONFIRM** downloads ClipWorks, then the ticked models, into `%APPDATA%\ClipWorks\models`. The list in
  `src\Hub\Models.cs` copies ClipWorks' `src/models.js`, every file's SHA-256 pinned in both; a download that doesn't match
  is thrown away.
- An app with no release yet shows **Coming soon** and switches to **Install** when its first release is published.
- **BaseWorks updates itself** the same way, from the latest release of `TheRealCongo/BaseWorks`.
- **AI APPS** (title bar) connects Claude Code, Codex, Claude Desktop, Cursor and Hermes to every installed app at once
  (below).
- **A tour the first time, What's new after every update**, from `WELCOME.md` and `CHANGELOG.md`, which are built into
  the program.

## Updates from GitHub Releases

`src\Hub\Core.cs`, `ReleaseClient`:

- **The check.** `GET https://api.github.com/repos/TheRealCongo/<App>/releases/latest` with `Accept:
  application/vnd.github+json` and `User-Agent: BaseWorks/<version>` (GitHub refuses requests without one). The app's repo
  is its Works name: ClipWorks, RoadWorks, VoxWorks, LeafWorks, CapWorks, and BaseWorks for itself. The version is the
  release tag without its leading `v`.
- **The files.** From the release's assets it takes `<App>.zip` and `<App>.zip.sha256`, reads the hex digest from the
  `.sha256` file (sha256sum format: the digest, two spaces, the file name) and downloads the zip, resuming a broken
  download where it stopped (`Range` and `If-Range`).
- **States.** *Available* (a zip and a usable SHA-256), *Not published* (404: no release yet, or a release without the
  zip), *Failed* (no `.sha256`, one without a digest, no version tag, GitHub's limit, any other error answer; each with a
  message in plain words), *Offline* (no answer). 15 s timeout for a check, 5 s when a shortcut opens an app.
- **Rate limit.** Without an account GitHub allows 60 checks an hour from one PC. Each answer is kept with its ETag and
  asked for again with `If-None-Match`; an unchanged answer (304) doesn't count against the limit. A 403 with no checks
  left, or a 429, says that the limit is used up and when it lifts.
- **https only.** Every address, redirects included (GitHub sends a download on to its file servers), must be https;
  plain http is accepted only for a server on this PC (127.0.0.1), which is what the tests use. A redirect elsewhere over
  plain http is refused before anything is asked of it. Redirects are followed one at a time, at most five.

## Where things are

| Path | What |
|---|---|
| `src\Hub\` | BaseWorks: `Program.cs` (start, `--open`, `--ai-apps`), `HubForm.cs` (the window), `Core.cs` (settings, the GitHub Releases client, install, update, uninstall, closing apps, Works Connector, shortcuts, self-update), `AiApps.cs` (connecting AI apps), `Catalog.cs` (the apps), `Models.cs` (ClipWorks' AI models and the hardware check) |
| `src\Connector\Connector.cs` | Works Connector, the AI apps' way in to ClipWorks, RoadWorks, VoxWorks and LeafWorks |
| `src\Shared\Works.cs` | JSON, the test mode, palette and fonts, shared by every program here |
| `src\StandIn\` | The stand-in app the tests publish (test only); `--tray` hides on close and quits on `--quit`, a `.js`/`.cjs` argument makes it an AI bridge |
| `tests\HubTests.cs` | The automated tests |
| `tests\FakeGitHub.cs` | The tests' local stand-in for GitHub's releases API and downloads (test only) |
| `tests\FakeApp.cs` | A fake AI-enabled app for the connector tests (test only): `/health`, `/mcp` and `agent.json`, no window |
| `assets\<app>\` | Each app's icon: `<app>.ico` (the programs), `<app>-256.png` (the window), `<app>.svg` |

BaseWorks reads `BaseWorks.settings.json` beside it: the `SuiteFolder` and `AppsFolder` you chose and the `SeenVersion`
of its last What's new, all written by BaseWorks; and for testing only, `DataRoot` (keeps the default folders, the
shortcuts and the AI apps' settings inside one folder) and `GitHubApi` (another address for the releases API; a copy with
`DataRoot` must name one on this PC). A missing file is fine: it's made the first time a choice is saved. Apps install to
`<AppsFolder>\<App>\`; BaseWorks keeps its record of installed versions, its downloads and Works Connector in
`<AppsFolder>\BaseWorks\`, and makes shortcuts in Start menu > BaseWorks and on the desktop.

Beside each app it writes the one file that app reads, each naming the app's work folder, `<SuiteFolder>\<App>`. Fields
already in the file (an app's own, such as CapWorks' `Hotkey`) are kept.

| App | File | What's in it |
|---|---|---|
| ClipWorks | `install.json` | ClipWorks' installer fields, `managedBy`, `dataFolder`, `connectorPath`, `suitePath`, `aiApps` |
| RoadWorks | `RoadWorks.settings.json` | `ManagedBy`, `DataFolder`, `ConnectorPath`, `SuitePath`, `AiApps` |
| VoxWorks | `VoxWorks.settings.json` | `ManagedBy`, `DataFolder`, `ConnectorPath`, `SuitePath`, `AiApps` |
| LeafWorks | `LeafWorks.settings.json` | `ManagedBy`, `DataFolder`, `ConnectorPath`, `SuitePath`, `AiApps` |
| CapWorks | `CapWorks.settings.json` | `ManagedBy`, `DataFolder` |

`ManagedBy` is `BaseWorks`. `SuitePath` is `BaseWorks.exe` (an app's "Connect in BaseWorks" runs it with `--ai-apps`),
and `AiApps` the names of the AI apps that app is connected to, as BaseWorks last saw them.

## Works Connector

The program AI apps (Claude Code, Codex, Claude Desktop, Cursor, Hermes) run as the stdio MCP server for ClipWorks,
RoadWorks, VoxWorks and LeafWorks, so an app that isn't open has no process at all until you open it or ask an AI to do
something with it. It's built into BaseWorks (`src\Connector\Connector.cs`) and runs no app code.

**Where it goes.** Whenever BaseWorks starts, or installs or updates an app, it writes the connector to
`<AppsFolder>\BaseWorks\WorksConnector.exe` when that copy differs from its own. A copy an AI app is running can't be
replaced, so it stays and the next start or install tries again; it never holds up an install. The path goes into each
installed app's file (`ConnectorPath`, or `connectorPath` in ClipWorks' `install.json`), keeping every other field.

**How it's run.**
`WorksConnector.exe --app <clipworks|roadworks|voxworks|leafworks> --agent-file <abs path of agent.json> --default-tools <abs path of agent-tools.default.json> [--needs-ai-switch] --launch <abs app exe> [launch args...]`.
Everything after `--launch` is the app's program, then its arguments (RoadWorks passes `--hidden`, LeafWorks
`--background`). It's a windows-subsystem program, so it never has a console. It reads newline-delimited JSON-RPC on
stdin and answers on stdout, logs only to stderr (never the token), and exits when stdin closes.

**The app's files.**
- `agent.json` (`{port, token, pid, version, launch?}`) in the app's profile (`%APPDATA%\ClipWorks`, `RoadWorks`,
  `VoxWorks`, `LeafWorks`), written by the app while its AI server runs.
- `agent-tools.json` beside it (`{version, name?, instructions?, tools}`), kept current by the app. VoxWorks deletes it
  while AI access is off.
- `agent-tools.default.json`, shipped with the app (`{version, name, instructions, tools}`).

**Open or closed.** The app is open when `agent.json` exists, its pid is a live process, and
`GET http://127.0.0.1:{port}/health` answers 200 (5 s timeout, one retry). A live pid whose `/health` is slow is a busy
app: a tools/call waits up to 30 s for it, and a second copy is never started. Anything else is closed.

**Open: messages pass through as they are.** Each is POSTed to `http://127.0.0.1:{port}/mcp` with
`Authorization: Bearer {token}`, `Host: 127.0.0.1:{port}`, `Content-Type: application/json`,
`Accept: application/json, text/event-stream` and `X-Works-Client: <clientInfo.name from initialize>`. A JSON answer is
written back; from an event stream, each event's `data:` lines are one message; 202 or an empty body writes nothing.
Requests run side by side and each answer keeps its id.

**Closed: answered here, nothing started.** `initialize` (the client's protocol version if it's 2024-11-05, 2025-03-26,
2025-06-18 or 2025-11-25, else 2025-11-25; name, version and instructions from `agent-tools.json`, falling back to
`agent-tools.default.json`), `ping`, `logging/setLevel`, `tools/list`, empty `prompts/list`, `resources/list`,
`resources/templates/list` and `completion/complete`; anything else is error -32601, a line that isn't JSON -32700.

**tools/call is the only thing that starts the app**, detached, with no handles of the connector's, and it waits up to
30 s for the app to open. Calls that arrive together start it once. `ELECTRON_RUN_AS_NODE` is removed first so the app
starts as it does from its shortcut. Inside an AI app's MSIX package (the Claude desktop app), the app is started through
a short-lived copy of the connector (`WorksConnector.exe --start <app exe> [args...]`) with the desktop app breakaway
policy, so it runs outside the package and keeps its settings in the usual `%APPDATA%` folder.

**`--needs-ai-switch` (VoxWorks).** With no `agent-tools.json`, AI access is off: `tools/list` is empty, and a tools/call
answers "AI access is off in VoxWorks. Turn it on in VoxWorks' Settings, then try again." and starts nothing.

## AI apps

The **AI APPS** page (title bar, or `BaseWorks.exe --ai-apps`) has a row for each AI app with its state and CONNECT,
UPDATE or REMOVE. CONNECT puts an entry for every installed app that AI apps reach through the connector in that AI app's
MCP settings; REMOVE takes them out. `src\Hub\AiApps.cs`:

| AI app | Settings | Entry |
|---|---|---|
| Claude Code | `~/.claude.json` | `mcpServers.<name>` (`"type": "stdio"`), and `projects.<folder>.mcpServers.<name>` |
| Codex | `~/.codex/config.toml` (or `CODEX_HOME`) | `[mcp_servers.<name>]` with `startup_timeout_sec = 30` and `tool_timeout_sec` |
| Claude Desktop | `%APPDATA%\Claude\claude_desktop_config.json` | `mcpServers.<name>` |
| Cursor | `~/.cursor/mcp.json` | `mcpServers.<name>` |
| Hermes | `%LOCALAPPDATA%\hermes\config.yaml` (or `HERMES_HOME`) | `mcp_servers.<name>` with `connect_timeout: 30` and `timeout` |

The names are each app's own MCP name: `clipworks`, `roadworks`, `voxworks` and `leafworks` (CapWorks has none). The tool
timeout is 1800 s for ClipWorks (renders) and 180 s for the others (`Catalog.cs`).

- **Only the Works entries change, and only when you press CONNECT or REMOVE.** Entries under any other name are never
  added, changed or removed, including the `planboard`, `bifrost-studio` and `bifrost-scribe` entries another launcher
  may keep on the same PC; BaseWorks changes nothing at start or install. Each format is edited in its text: a new entry
  is laid out like its neighbours, a changed one like the value it replaces, and every other byte stays, line endings and
  a BOM included. The file as it was is kept as `<name>.works.bak`.
- **Files it leaves alone:** a JSON file that isn't one plain object, a Hermes `mcp_servers` written on one line or as a
  list, a Codex `mcp_servers` written as an inline table or with dotted keys, and any file that isn't UTF-8 text; the row
  says the settings can't be read.
- **Claude Code** owns `~/.claude.json`, so an every-session entry goes through `claude mcp remove/add-json --scope user`
  when `claude.exe` is on PATH (never a `.cmd`, never a shell; no window), else the file is edited. Entries limited to
  project folders are updated or removed where they are.
- **States.** Connected, Needs update (some entries are missing or differ: another path, an `env`, switched off), Not
  connected, Not found on this PC.
- **What each app sees.** After each start, install, CONNECT and REMOVE, every installed app's file gets `AiApps` and
  `SuitePath`. The apps' settings show that list and open this page; they never write AI apps' settings themselves.

## Build

```powershell
.\build.ps1
```

Builds into `build\`: `WorksConnector.exe` (which then goes inside BaseWorks), `BaseWorks.exe`, and for testing
`standins\*.exe`, `FakeApp.exe` and `HubTests.exe`. `-HubVersion 1.1.1` sets the version (default 1.1.0). Works in
Windows PowerShell 5.1 and PowerShell 7.

## Automated tests

```powershell
.\build\HubTests.exe
```

Everything runs on this PC against the tests' own stand-in for GitHub (`tests\FakeGitHub.cs`, 127.0.0.1 only): the
release check (404, a release without its zip, the SHA-256 from the `.sha256` file, 304 answers, the User-Agent),
GitHub's rate limit (403 and 429), a missing or unusable `.sha256`, redirects to plain http, an unreachable GitHub,
damaged, broken-and-resumed and cancelled downloads, choosing the folders, the settings file (none at first, a test copy
that would ask GitHub, an unreadable one), install, update and uninstall with each app's file, shortcuts, `--open`
launches of the real program, the self-update, Works Connector run the way an AI app runs it against `FakeApp.exe`, and
the AI APPS edits in JSON, TOML and YAML with every other byte kept and the Bifrost entries left alone. It paints the
window in its states into `local-test\renders\`.

Every copy of BaseWorks the tests make has a `DataRoot` in `local-test\tests\`, so its apps, shortcuts, ClipWorks models
and AI apps' settings stay there and it asks only the local server. Nothing the tests start shows:
`WORKS_TEST_OFFSCREEN=1` puts every window off the monitors, off the taskbar and out of focus, and a watcher fails the run
if one shows, or if a console window opens. Everything they start is closed at the end.

## Releasing

A `v*` tag runs `.github/workflows/release.yml`: tag `v1.2.3` builds version 1.2.3, runs the tests, needs a `## 1.2.3`
section in `CHANGELOG.md`, and makes a GitHub release with `BaseWorks.zip` (one `BaseWorks` folder holding
`BaseWorks.exe`, `WorksConnector.exe` and `LICENSE`) and `BaseWorks.zip.sha256`. Each Works app's own release workflow
publishes its `<App>.zip` and `<App>.zip.sha256` the same way.

## Licence

MIT, see `LICENSE`. Copyright (c) 2026 TheRealCongo.
