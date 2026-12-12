# Building the Last Chaos 2018 Launcher ecosystem

Two real Windows desktop applications, a shared engine, a test suite, and a local patch server.
Everything below was executed on `windows-latest` in GitHub Actions; the exact commands are the
ones in [`.github/workflows/ci.yml`](.github/workflows/ci.yml).

| Component | Output | Purpose |
|---|---|---|
| `src/LC.Launcher` | **`LcLauncher.exe`** | Player launcher: auto-update, repair, verify, server status, settings, Start Game |
| `src/LC.PatchBuilder` | **`LcPatchBuilder.exe`** | GM console: scan game dir, diff, build patch volumes + upload metadata |
| `src/LC.Core` | `LC.Core.dll` | Engine: scanning, hashing, diffing, packing, deltas, HTTP download, SQLite state, WPF theme |
| `tests/LC.Core.Tests` | — | 125 xUnit tests, including real loopback HTTP integration tests |
| `tools/LC.SampleServer` | `LcSampleServer.exe` | Local patch host for end-to-end testing (Range/HEAD/status/news) |

## 1. Prerequisites

- **Windows 10/11** (WPF requires Windows; the projects target `net10.0-windows`).
- **.NET SDK 10.0.100 or newer.** `global.json` pins `10.0.100` with `rollForward: latestFeature`,
  so any 10.0.1xx/10.0.4xx SDK works. Download: <https://dotnet.microsoft.com/download/dotnet/10.0>
- Nothing else. SQLite is bundled (`Microsoft.Data.Sqlite` + `SQLitePCLRaw`), fonts and art are
  embedded in `LC.Core`, and there is no installer requirement for a development build.

```powershell
dotnet --version      # expect 10.0.x
```

Building on Linux/macOS is not supported for the apps themselves (WPF). `EnableWindowsTargeting`
is set so CI can *restore* on a non-Windows agent, but the binaries must be produced on Windows.

## 2. Build

```powershell
git clone https://github.com/famoh01/Test111.git
cd Test111

dotnet restore LC.Launcher.slnx
dotnet build   LC.Launcher.slnx -c Release
```

> If your machine shares a build server with other work and the build stalls, add
> `--disable-build-servers -p:UseSharedCompilation=false -m:1`. That is what CI does.

## 3. Run the tests

```powershell
dotnet test tests/LC.Core.Tests/LC.Core.Tests.csproj -c Release
```

Expected: **125 passed, 0 failed** (≈2 minutes). The suite starts a real HTTP server on loopback for
the download/resume/retry tests, so a firewall prompt for the test host is normal.

## 4. Produce the two EXEs

Publish each app to its own folder (framework-dependent, self-contained optional):

```powershell
dotnet publish src/LC.Launcher     -c Release -o publish/launcher
dotnet publish src/LC.PatchBuilder -c Release -o publish/builder
```

Result:

```
publish/launcher/LcLauncher.exe        + LC.Core.dll, e_sqlite3.dll, launcher.config.json
publish/builder/LcPatchBuilder.exe     + LC.Core.dll, e_sqlite3.dll, lc-builder.project.json
```

Self-contained single-folder build (no .NET install needed on the player's PC):

```powershell
dotnet publish src/LC.Launcher -c Release -o publish/launcher-standalone `
  -r win-x64 --self-contained true -p:PublishSingleFile=false
```

`PublishSingleFile=true` also works, but WPF's `Themes/Generic.xaml` and the embedded fonts are
loaded through the pack URI, so keep `IncludeAllContentForSelfExtract=true` if you enable it.

## 5. Verify the build without a desktop session

Both apps have headless self-checks. They exercise the real engine and exit non-zero on failure —
this is how CI proves the EXEs work on a build agent with no interactive desktop:

```powershell
publish\launcher\LcLauncher.exe --self-check
publish\builder\LcPatchBuilder.exe --self-check
```

Expected tail: `SELF-CHECK RESULT: OK`.

Render the UI to PNGs (used for the screenshots in `screenshots/`):

```powershell
publish\launcher\LcLauncher.exe --render-screens screenshots
publish\builder\LcPatchBuilder.exe --render-screens screenshots
```

## 6. End-to-end: build a patch and update a client

```powershell
# 1. Start the local patch host (serves whatever is in --root)
dotnet run --project tools/LC.SampleServer -- --root C:\LastChaos\Releases\2018.11.03.0007\upload --port 8080

# 2. Point the launcher at it
#    publish/launcher/launcher.config.json → "update": { "baseUrl": "http://localhost:8080/" }
```

In `LcPatchBuilder.exe`: set **Game directory** to the installed client, **Output directory** to
`C:\LastChaos\Releases`, press **Scan**, then **Build release**. Upload the contents of
`…\upload\` (`release.json`, `manifest.json`, `*.zip`, `checksums.sha256`) to your web host at the
URL configured in `update.baseUrl`.

In `LcLauncher.exe`: press **Start Game**. If the installed version is behind, the launcher
downloads, verifies and applies the patch, then launches the game.

## 7. Configuration files

**`launcher.config.json`** (next to `LcLauncher.exe`) — branding text, `update.baseUrl`, integrity
mode (`full`/`sampled`/`none`), preserve/ignore globs, network retry limits and bandwidth cap.
Every value has a safe default; the file may be omitted entirely.

**`lc-builder.project.json`** — the GM project file written by LC Patch Builder (game directory,
output directory, exclusions, volume size, delta settings, last version/sequence).

Client state lives in the **`data\` folder next to `LcLauncher.exe`**, so a portable install stays
portable: `installed-manifest.json`, `hash-cache.json`, `install-journal.json`, `launcher.db` (SQLite
settings + play history), `staging\`, `backups\` and rolling logs.

By default `launcher.config.json` points at `http://localhost:8080/` so the whole update loop can be
tested on one machine with `LC.SampleServer`. Set `updateBaseUrl`, `statusUrl` and `newsUrl` to your
real patch host before shipping, and change `network.allowInsecureHttp` to `false` when serving over
HTTPS (plain HTTP is refused unless explicitly allowed).

## 8. Repository layout

```
src/LC.Core/
  Build/        BuildEngine (scan → diff → pack → upload metadata), BuilderProject
  Delta/        BinaryDelta: LCD1 block-copy + literal codec with SHA-256 trailer
  Patching/     FileScanner, HashCache, IntegrityVerifier, PatchPackager, PatchApplier
  Networking/   DownloadManager (Range resume, retry, atomic promote), BandwidthLimiter
  Services/     UpdateService, ReleaseService, ServerStatusService, GameLauncher, LauncherViewModel
  State/        ClientState, SettingsRepository (SQLite)
  UI/           WPF theme + custom controls (EmberBackground, FantasyButton, Ornament, …)
  Themes/       Generic.xaml — default templates for the custom controls
src/LC.Launcher/      MainWindow (GAME / SETTINGS / ACTIVITY), SelfCheck, ScreenshotRunner
src/LC.PatchBuilder/  MainWindow (SETUP / CHANGES / RELEASE / UPLOAD), BuilderSelfCheck
tests/LC.Core.Tests/  engine + HTTP integration tests, SamplePatchServer
tools/LC.SampleServer/ local patch host
```

## 9. Troubleshooting

| Symptom | Cause / fix |
|---|---|
| `NETSDK1100` / "Windows is required" | You are not on Windows. WPF cannot build elsewhere. |
| `error NU1201` | A project's TFM is looser than `LC.Core`'s. All projects must be `net10.0-windows`. |
| Build hangs with no output | Shared compilation deadlock. Use `--disable-build-servers -p:UseSharedCompilation=false -m:1`. |
| Self-check: "embedded UI art loads" fails | `Resources\background.png` lost its pack key. Do **not** set `LogicalName` on `<Resource>` items — WPF addresses them by path. |
| Buttons render with no caption | `Themes/Generic.xaml` or `[assembly: ThemeInfo]` missing in `LC.Core`. |
| Launcher reports `Blocked URL scheme 'http'` | Set `network.allowInsecureHttp: true`, or serve the patch host over HTTPS. |
