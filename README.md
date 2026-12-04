# BetterDiscordAutoInstaller

## About

**BetterDiscordAutoInstaller-CS** is a lightweight, high-performance C# rewrite of the original [BetterDiscordAutoInstaller](https://github.com/zwylair/BetterDiscordAutoInstaller/tree/master). Built with .NET 10, it provides a seamless and automated experience for patching and maintaining BetterDiscord across all Discord builds (Stable, PTB, Canary).

It runs on **Windows** and **macOS**. Windows gets the full feature set. macOS support is **experimental**: it injects BetterDiscord into Discord's `discord_desktop_core` module the same way as on Windows, but leaves Discord's own updates to Discord (see [macOS](#macos)).

### Key Features & Enhancements

* **Portable, No Runtime Needed**: Releases are single self-contained executables. No .NET or Python installation required.
* **Auto-Setup for Missing Clients** *(Windows)*: Automatically downloads and installs Discord if it is missing from your system.
* **Smart Non-Intrusive Updates**: Compares the local `betterdiscord.asar` with the latest release by file hash, and checks the Discord version via API. If everything is up to date, it **will not** close your running Discord client.
* **Safe Discord Updates** *(Windows)*: Waits for Discord's own updater to finish before touching anything. When a new Discord version is available, it restores the stock files first, so Discord's delta updater does not fail on the patched files, then re-applies BetterDiscord afterwards.
* **Self-Repairing Downloads**: Downloads are verified and written atomically. A corrupted `betterdiscord.asar` is detected and re-downloaded on the next run.
* **Discord Is Always Left Running**: Any Discord client the tool had to close is relaunched afterwards. *(Windows)* When run with a command-line argument (e.g. from the startup shortcut), if Discord is set to start with Windows (and not disabled in Task Manager) but is not running after the update, the tool starts it with Discord's own startup command, so "Start Minimized" is respected.
* **Startup Integration**: Built-in option to create or remove a Windows startup shortcut, or a macOS login LaunchAgent, that runs the auto-update.
* **Multi-Client Patching** *(Windows)*: Automatically detects and injects `betterdiscord.asar` into Discord, Discord PTB, and Discord Canary.
* **Bilingual Interface**: Automatically detects system locale and presents prompts in English or Traditional Chinese (`zh`).

---

## Interactive Menu & Command-Line Usage

When launched without parameters, the application presents an interactive menu:

```text
==========================================
Please select an option:
1. Enable auto-update on Windows startup
2. Disable auto-update on Windows startup
3. Run auto-update now
==========================================
```

On macOS, options 1 and 2 read "Enable / Disable auto-update at macOS login".

### CLI Arguments for Automation

You can pass arguments directly to execute tasks silently (ideal for Windows Task Scheduler, launchd, or custom scripts):

```bash
# Run auto-update directly (Windows)
BetterDiscordAutoInstaller.exe 3

# Run auto-update directly (macOS)
./BetterDiscordAutoInstaller 3
```

---

## Getting Started

### Prerequisites

* **OS**: Windows 10 / 11 (x64), or macOS 12+ (Apple Silicon or Intel, experimental)
* **Runtime**: None. Release builds are self-contained. Only [building from source](#building) needs the .NET 10 SDK.

### Quick Start (Windows)

1. Download the latest `BetterDiscordAutoInstaller.exe` from the [Releases](https://github.com/rictirse/BetterDiscordAutoInstaller/releases/latest) section.
2. Put it in a folder you can write to and plan to keep (for example `%LocalAppData%\BetterDiscordAutoInstaller`). `settings.json` is stored next to the executable, and the startup shortcut points to this location.
3. Run the executable and choose **Option 1** to enable auto-updates on Windows startup.
4. The app will generate a Windows Startup shortcut configured with parameter `3` to keep BetterDiscord silently updated every time you boot your PC.

The console window closes a few seconds after the startup run. To see what happened, open `%LocalAppData%\BetterDiscordAutoInstaller\logs\BetterDiscordAutoInstaller.log`. Every run appends its output to this file. When the file grows past 1 MB, the old content is renamed to `BetterDiscordAutoInstaller.log.1`.

---

## macOS

### How it differs from Windows

On Windows this tool injects BetterDiscord itself. It also drives Discord's own updates: it restores the stock files first, because Discord's delta updater rejects modified files.

On macOS the tool injects BetterDiscord the same way, but leaves Discord's updates to Discord:

* It adds one line that loads `betterdiscord.asar` to the top of `~/Library/Application Support/discord/app-<version>/modules/discord_desktop_core-*/discord_desktop_core/index.js` (`discordptb` / `discordcanary` for PTB / Canary).
* `<version>` is the version of the installed `Discord.app` (from its `build_info.json`), not the newest `app-*` folder. Discord downloads a new version ahead of time and only switches to it on the next launch.
* It does not touch `Discord.app`. No App Management or Full Disk Access permission is needed.
* It does not check for or install Discord updates. Discord updates itself.
* It keeps `betterdiscord.asar` and the bundled plugin up to date. It closes Discord while it changes files, then reopens it with `open -a`.

**After every Discord update, BetterDiscord disappears until you run the tool again.** Each new Discord version is installed into a new `app-<version>` folder with a stock `index.js`.

When Discord updates itself in the background, the injected `index.js` makes the delta update fail once (`PatchFailed` in Discord's updater log). About an hour later Discord retries with a full download, and the update completes. The tool does not step in.

### Setup

1. Install Discord into `/Applications` (or `~/Applications`) from [discord.com/download](https://discord.com/download) and open it once, so it downloads its modules.
2. Put `BetterDiscordAutoInstaller` in a folder you own, for example `~/Applications/BetterDiscordAutoInstaller/`. `settings.json` is stored next to the binary, so the folder must be writable.
3. Make the binary executable and clear the download quarantine flag:

   ```bash
   chmod +x ~/Applications/BetterDiscordAutoInstaller/BetterDiscordAutoInstaller
   ```

   ```bash
   xattr -d com.apple.quarantine ~/Applications/BetterDiscordAutoInstaller/BetterDiscordAutoInstaller
   ```

4. Run it from Terminal and choose **Option 3**, or run `BetterDiscordAutoInstaller 3` directly. The tool closes Discord, injects BetterDiscord, and reopens Discord.
5. Whenever BetterDiscord is gone after a Discord update, run it again the same way.

Optional: choose **Option 1** to run the tool at login. This writes `~/Library/LaunchAgents/local.BetterDiscordAutoInstaller.plist`, which runs `BetterDiscordAutoInstaller 3` once at every login. It does not run again when Discord updates while you are logged in. Output goes to `~/Library/Logs/BetterDiscordAutoInstaller.log`. macOS may block or turn off background items like this one; check **System Settings → General → Login Items**. Option 2 removes the plist.

### Paths used on macOS

| What | Path |
| --- | --- |
| Discord | `/Applications/Discord.app` (falls back to `~/Applications/Discord.app`) |
| Discord PTB / Canary | set `discord_ptb_installed_path` / `discord_canary_installed_path` in `settings.json`, e.g. `/Applications/Discord PTB.app` |
| Discord data and updater state | `~/Library/Application Support/discord` (`discordptb`, `discordcanary`) |
| Discord modules (injection target) | `~/Library/Application Support/discord/app-<version>/modules/discord_desktop_core-*/discord_desktop_core/index.js` |
| BetterDiscord data and plugins | `~/Library/Application Support/BetterDiscord` |
| Login item | `~/Library/LaunchAgents/local.BetterDiscordAutoInstaller.plist` |

### Limits on macOS

* No automatic Discord install. If Discord is missing, the tool prints the download link and stops.
* No Discord version check or Discord update handling. Discord and ShipIt update themselves.
* Starting Discord when it is set to open at login but is not running is Windows-only. Discord registers its macOS login item through a system API that cannot be read reliably from outside.
* The tool waits for Discord's updater before closing Discord. On macOS it treats Discord as busy in these cases:
  * BetterDiscord's post-update lock (`$TMPDIR/betterdiscord-migrate-<channel>.lock`) exists.
  * An updater log under `~/Library/Application Support/discord/logs` was written in the last few seconds.
  * A new host was staged recently (`app-*` folder or `ShipIt_request.json`).
  * Discord started less than 30 seconds ago.

  The Windows log-text markers are **not** used on macOS, because the macOS log format has not been checked.

### Tested on a real Mac

Verified on an Intel Mac (Discord 0.0.422 and 0.0.423):

* the `discord_desktop_core` injection, and BetterDiscord loading after Discord is fully restarted.

**Not** verified yet:

* Apple Silicon Macs,
* the tool's own launching (`open -a`), quitting (SIGTERM, then force kill after 5 s), relaunching, and process detection by name (`Discord`, `Discord PTB`, `Discord Canary`),
* the LaunchAgent running at login,
* the updater busy detection above (log file name, staging folders, lock path).

Please open an issue with the console output if something does not work.

---

## Building

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). These produce the same self-contained, single-file executables as the releases:

```bash
dotnet publish BetterDiscordAutoInstaller -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
```

```bash
dotnet publish BetterDiscordAutoInstaller -c Release -r osx-arm64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
```

```bash
dotnet publish BetterDiscordAutoInstaller -c Release -r osx-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
```

Use `osx-arm64` for Apple Silicon Macs and `osx-x64` for Intel Macs. The output is in `BetterDiscordAutoInstaller/bin/Release/net10.0/<rid>/publish/`.

### Publishing a release (maintainers)

`scripts/release.ps1` (Windows) and `scripts/release.sh` (macOS / Linux) do the whole release: pull `master`, run the build/test/format checks, publish `win-x64`, `osx-arm64` and `osx-x64`, zip them, push, and create the GitHub release with the zips and your release notes. They need git, the .NET 10 SDK and the [GitHub CLI](https://cli.github.com/) (`gh auth login` first).

```powershell
.\scripts\release.ps1 -NotesFile notes.md      # add -Draft to review it on GitHub first, or use -DryRun to only build the zips
```

```bash
scripts/release.sh --notes notes.md           # --draft / --dry-run work the same way
```

Release builds are versioned automatically as `1.0.<days since 2026-10-01>.<HHmm>` (for example `1.0.45.1401`), which is also used as the release tag. The app shows the first three parts (`v1.0.45`).

The macOS builds can be cross-compiled from Windows. The .NET 10 SDK ad-hoc signs the macOS binary, which Apple Silicon requires. Copying the binary through a zip made on Windows drops the executable bit, so run the `chmod +x` and `xattr` steps above on the Mac. If macOS still refuses to run it, re-sign it ad hoc on the Mac:

```bash
codesign --force --sign - BetterDiscordAutoInstaller
```

---

## Credits & Acknowledgments

This project is a C# port and enhanced rewrite inspired by the original Python tool **[BetterDiscordAutoInstaller](https://github.com/zwylair/BetterDiscordAutoInstaller/tree/master)** created by **[Zwylair](https://github.com/zwylair)**.

Special thanks to Zwylair for the original concept and foundation!

---

## License

Distributed under the [MIT License](https://www.google.com/search?q=./LICENSE).
