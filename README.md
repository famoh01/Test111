# Last Chaos 2018 — Launcher Ecosystem

Production-grade Windows launcher and patch pipeline for a Last Chaos 2018 client. Two real
WPF applications, a shared .NET 10 engine, 125 automated tests, and a local patch host for
end-to-end verification.

<p align="center">
  <img src="docs/screenshots/launcher-play.png" width="820" alt="LC Launcher — play view">
</p>

## What is in the box

| App | EXE | What it does |
|---|---|---|
| **LC Launcher** | `LcLauncher.exe` | Version check, resumable patching, SHA-256 integrity verification, automatic repair, server status, game settings, Start Game integration |
| **LC Patch Builder** | `LcPatchBuilder.exe` | Full-folder scan, SHA-256 manifests, add/modify/delete detection, patch volumes, binary deltas, release metadata ready for upload |

Shared engine (`LC.Core.dll`): scanning, hashing, diffing, packaging, `LCD1` binary deltas,
resumable HTTP downloads with retry/bandwidth limits, SQLite state, and the dark-fantasy WPF theme.

## Download

Prebuilt, self-contained Windows x64 binaries (no .NET runtime required), attached to the
[v1.0.0 release](https://github.com/famoh01/Test111/releases/tag/v1.0.0):

| File | Size | What it is |
|---|---|---|
| [LC-Launcher-Ecosystem-1.0.0-win-x64.zip](https://github.com/famoh01/Test111/releases/download/v1.0.0/LC-Launcher-Ecosystem-1.0.0-win-x64.zip) | 165.5 MiB | **Everything**: launcher, builder, sample patch server, README, BUILDING, LICENSE, per-file hashes |
| [LcLauncher-1.0.0-win-x64.zip](https://github.com/famoh01/Test111/releases/download/v1.0.0/LcLauncher-1.0.0-win-x64.zip) | 65.1 MiB | Player launcher only |
| [LcPatchBuilder-1.0.0-win-x64.zip](https://github.com/famoh01/Test111/releases/download/v1.0.0/LcPatchBuilder-1.0.0-win-x64.zip) | 65.1 MiB | GM patch builder only |
| [SHA256SUMS.txt](https://github.com/famoh01/Test111/releases/download/v1.0.0/SHA256SUMS.txt) | 352 B | Hashes of the three archives above |

Extract, then run `launcher\LcLauncher.exe` or `builder\LcPatchBuilder.exe`.

**Verify before running** (compare against `SHA256SUMS.txt`):

```powershell
Get-FileHash .\LC-Launcher-Ecosystem-1.0.0-win-x64.zip -Algorithm SHA256
```

| Archive | SHA-256 |
|---|---|
| LC-Launcher-Ecosystem-1.0.0-win-x64.zip | `9830f36c97784295117d617041c94a675902963590b67c7e82f1f8226d3044ac` |
| LcLauncher-1.0.0-win-x64.zip | `d78445c6f7402cd07ed970ea580ed27cd16098bae6be0789e4086c307cf9b1ba` |
| LcPatchBuilder-1.0.0-win-x64.zip | `2492772203a6a4160ac33e1d2c729592fa6103c33fb98caeffe3b28a9fec1e2d` |

The EXEs are **unsigned**, so Windows SmartScreen will warn on first launch. Both were
self-checked on Windows Server 2022 as part of the build that produced these archives.

## Screenshots

| | |
|---|---|
| ![Play](docs/screenshots/launcher-play.png) | ![Settings](docs/screenshots/launcher-settings.png) |
| ![Activity](docs/screenshots/launcher-activity.png) | ![Builder — setup](docs/screenshots/builder-setup.png) |
| ![Builder — changes](docs/screenshots/builder-changes.png) | ![Builder — release](docs/screenshots/builder-release.png) |

These are not mock-ups: they are rendered off-screen by the shipped EXEs via
`--render-screens`, through the same visual tree the player sees.

## Quick start

```powershell
dotnet build LC.Launcher.slnx -c Release
dotnet test  tests/LC.Core.Tests/LC.Core.Tests.csproj -c Release
dotnet publish src/LC.Launcher     -c Release -o publish/launcher
dotnet publish src/LC.PatchBuilder -c Release -o publish/builder
```

Full instructions, configuration reference and troubleshooting: **[BUILDING.md](BUILDING.md)**.

## How a patch flows

```
LC Patch Builder            your web host                 LC Launcher
─────────────────           ─────────────                 ───────────
scan game folder   ──►  upload/{release.json,       ──►   GET release.json
SHA-256 manifest        manifest.json, *.zip,             compare sequence
diff vs baseline        checksums.sha256}                download volumes (Range resume)
pack changed files                                      verify SHA-256 per file
optional LCD1 deltas                                    apply to game folder
write release.json                                      verify result, launch game
```

- Manifests are path-sorted and hashed into a single `rootHash` for cheap change detection.
- Every download writes `name.part` and is only promoted to `name` after its SHA-256 matches, so an
  interrupted update can never leave a half-file that looks installed.
- Patch volumes are ordinary `.zip` archives (800 MB default) containing `patch.json` plus files at
  their final relative paths, so a GM can inspect a patch with any zip tool.
- Deltas (`LCD1`) are block-copy + literal streams with a trailing SHA-256 of the target, and are
  produced against a mirrored tree of the previously released build (`builder-state/previous-tree`).

## Honest status

**Verified working** (asserted on every push by CI on `windows-latest`):

- 125/125 engine tests, including real loopback HTTP: resume from `.part`, 206/416 handling,
  retry with backoff, corrupt-hash rejection, bandwidth throttling, cancellation.
- Both published EXEs run `--self-check` and print `SELF-CHECK RESULT: OK`, covering config load,
  embedded art/fonts, data-folder write access, manifest scan, pack build, **patch apply + verify**,
  settings clamping, and a full v1→v2 release/apply/delta cycle.
- All six UI screens render from the real visual tree at 1240×780.

**Not done / deliberately out of scope:**

- **No game assets are generated.** Point `gameDirectory` at your own installed Last Chaos 2018
  client. The launcher never ships or fabricates game content.
- **No code signing.** The EXEs are unsigned; Windows SmartScreen will warn on first run. Sign them
  with your own certificate (`signtool sign /fd sha256 …`) before public distribution.
- **No HTTPS certificate pinning.** HTTPS works, but pinning is not implemented.
- **The patch host is not included for production.** `LC.SampleServer` exists for local/CI testing;
  deploy `upload/` to IIS, nginx or a CDN yourself.
- **Delta generation has a 64 MB per-file default ceiling** (`deltaMaxSourceMb`); larger files ship
  whole. Raise it if your packs allow it.
- **Bandwidth shaping is per-process, not per-socket**, and is a coarse token bucket.

## Requirements

Windows 10/11 · .NET 10 SDK to build (10.0.100+, `rollForward` enabled) · no runtime install needed
if you publish self-contained.

## Licence

Source: MIT. Embedded fonts (Cinzel Decorative, Almendra) are under the SIL Open Font License —
see `src/LC.Core/Resources/Fonts/OFL.txt`. The UI artwork in `src/LC.Core/Resources/` is original
artwork generated for this project and is not derived from Last Chaos game files.
