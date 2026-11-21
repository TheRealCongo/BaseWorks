# BaseWorks changelog

<!-- People see the newest section in a "What's new" box the first time BaseWorks opens after it updates itself, so
     write it for them: plain words, a few short lines, what changed for them, no internal names. Newest version first,
     "## 1.0.1" headings and "- " lines. This note never shows. -->

## 1.1.0
- New name: BaseWorks, the launcher for the Works apps: ClipWorks, RoadWorks, VoxWorks, CapWorks and LeafWorks.
- BaseWorks is now open source, under the MIT licence.
- It installs and updates the Works apps, and itself, from their releases on GitHub. No account or key is needed.
- Every download is checked against the checksum published with its release; a release without one is never installed.
- New icons for BaseWorks and every app.
- A new look: a yellow side strip with the BaseWorks name, a switcher for the Works apps (click one to open it, or to install it if it is not installed yet), and Settings at the bottom.
- The window now has a top bar with the Apps and AI apps pages, a toolbar and a status bar. Three themes: Light (the default), Dark and High contrast, chosen in Settings.
- Check for updates, and the Open, Update, Install, Your work, Program files and Uninstall buttons, moved from the app list and the page into the toolbar. The GitHub connection and BaseWorks version moved from the bottom of the list into the status bar, and BaseWorks' own update shows as Restart to update in the toolbar.
- The Welcome tour and What's new can be opened again from Settings. Labels are now in sentence case (AI apps, not AI APPS).

## 1.0.6
- If your connection drops part way through a download, it now picks up where it stopped instead of starting over, so apps install even on a connection that keeps cutting out.

## 1.0.5
- New AI APPS page: connect Claude Code, Codex, Claude Desktop, Cursor and Hermes to the apps in one click each, and see which ones are connected.
- Hermes can now use the apps too.
- Connecting AI apps has moved here from each app's settings.

## 1.0.3
- The video editor can speak in the voice of a clip (Chatterbox). Its model is now in the list of AI downloads, with a checksum like the others.
- Opening an app from its shortcut still opens it straight away, and now also checks for a newer version of the launcher. If there is one, the launcher's window shows it.
- An app that an AI starts from the Claude desktop app now keeps its settings and work in the usual place, the same as when you open it yourself.
- When an update check fails, the launcher's own included, it now says so instead of showing the connection as fine, and tries again within a few minutes instead of half an hour.

## 1.0.2
- AI apps now connect to the apps through one small connector, so no app runs in the background unless you open it or ask an AI to use it.
- Updating or uninstalling an app no longer gets stuck when an AI app was connected to it, or when an app was closed to the tray.

## 1.0.1
- Updates come only over a secure (https) connection, and a build without a checksum is never installed.
- The video editor's AI models are checked against known checksums as they download. A file that doesn't match is thrown away, and the editor offers it again when a tool needs it.

## 1.0.0
- Install, update and open the apps from one place.
- The first time it opens, it asks where to keep your work and where to install the apps. The apps don't ask.
- Your work goes in one folder, with a folder for each app. Uninstalling an app never touches it.
- Installing the video editor checks your PC first and lets you pick its AI models. Models your PC can't run are greyed out.
- The apps update only through the launcher, and each one shows what's new the first time you open it after an update.
