# PvP Practice Launcher

A small Windows launcher for the **PVP Practice** modpack. One `PvPPractice.exe`.
No Microsoft account is needed. Players type a username, press **Play**, and the
game starts.

The old Prism Launcher fork was removed from this repo. It is still in old git
commits, but this repo now only holds the new launcher.

## How it works

1. **Self-install:** on the first run, the exe copies itself to
   `%AppData%\PvPPractice\app\PvPPractice.exe`. It also creates a Desktop
   shortcut and a Start Menu shortcut (`PvP Practice`).
2. **Splash window:** a small dark window (420x240). On the first run it asks
   for a Minecraft username (3-16 letters, numbers or `_`). It saves the name
   in `config.json`.
3. **Update check:** it fetches
   `https://pvp-practice.pages.dev/launcher/pc-manifest.json`.
   - If the remote `pack_version` matches `installed_pack_version` and
     `managed_files.json`, it skips the pack download and override extraction.
   - If the site is unreachable and a pack is already installed, it skips the
     update and starts the installed pack.
   - Otherwise it downloads the `.mrpack`, checks `mrpack_sha256` (when set),
     downloads the mods from the Modrinth CDN (max 2 at a time, SHA-512/SHA-1
     checked, up to 5 retries with resume), extracts `overrides/`, and deletes
     stale mod/config files that the previous pack version installed.
   - Mods and the `.mrpack` download to a `.part` file. The file is renamed only
     after it is complete and its hash is correct.
   - `saves/`, `screenshots/`, `options.txt` and `tiers.txt` are **never**
     written, overwritten or deleted.
4. **Minecraft setup:** it uses [CmlLib.Core](https://github.com/CmlLib/CmlLib.Core)
   (MIT license) to install the exact Minecraft version, Fabric Loader, game
   files and the Java 21 runtime. Then it starts the game offline with the
   saved username. When `installed_mc_version` and `installed_fabric_version` in
   `config.json` match the pack and the version profile and Java runtime exist,
   the install step is skipped. Install errors are retried up to 4 times.
5. **RAM:** `ram_mb` in `config.json` is `0` by default (auto = 50% of system
   RAM, clamped to 2048..4096 MB). Set a positive number to override it.
6. If Minecraft closes within 10 seconds with a non-zero exit code, the
   launcher shows an error box that points to the log file.

## Files written by the launcher

All files live in `%AppData%\PvPPractice\`:

| Path | Purpose |
| --- | --- |
| `app\PvPPractice.exe` | Installed launcher |
| `config.json` | `username`, `installed_pack_version`, `ram_mb`, `installed_mc_version`, `installed_fabric_version` |
| `managed_files.json` | Pack version and the files the pack installed (used to clean stale files) |
| `game\` | Minecraft folder (`mods`, `config`, `saves`, `versions`, `assets`, `libraries`, `runtime`) |
| `logs\bootstrapper.log` | Timestamped log |

## Build locally

Needs the .NET 8 SDK on Windows.

```powershell
dotnet publish pc-bootstrapper/PvPPractice.csproj -c Release -r win-x64 --self-contained true -o publish
```

The result is `publish\PvPPractice.exe` (single file, self-contained).

GitHub Actions also builds it: `.github/workflows/build-pc.yml` runs on every
push to `main` that changes `pc-bootstrapper/` and uploads the artifact
`PvPPractice-win-x64` (`PvPPractice.exe`).

## Test locally with a .mrpack file

Use your local pack file before Cloudflare is ready:

```powershell
.\publish\PvPPractice.exe --test-mrpack "C:\Users\lenovo\Downloads\freebuff\PVP-Practice-7.5.4-PC.mrpack"
```

- With `--test-mrpack`, the launcher does not call `pc-manifest.json`. It reads
  the Minecraft and Fabric versions from the `.mrpack` itself and downloads the
  mods from the Modrinth CDN.
- Add `--change-name` to show the username box again:
  `PvPPractice.exe --change-name`.
- Add `--force-sync` to apply the pack again even when the version matches.
- Add `--repair` to re-run the Minecraft, Fabric and Java install.

## Push a pack update (no exe rebuild)

The exe reads `pc-manifest.json` every time it starts. To ship a new pack:

1. Upload the new `.mrpack` to Cloudflare Pages (or R2) at
   `https://pvp-practice.pages.dev/downloads/PVP-Practice-<version>-PC.mrpack`.
2. Edit `manifest/pc-manifest.json`:

   ```json
   {
     "pack_version": "7.5.5",
     "minecraft_version": "1.21.11",
     "fabric_loader_version": "0.20.1",
     "mrpack_url": "https://pvp-practice.pages.dev/downloads/PVP-Practice-7.5.5-PC.mrpack",
     "mrpack_sha256": ""
   }
   ```

   `mrpack_sha256` is optional. To fill it, run
   `Get-FileHash .\PVP-Practice-7.5.5-PC.mrpack -Algorithm SHA256` in PowerShell
   and paste the hash (hex string).
3. Upload it as `launcher/pc-manifest.json` on Cloudflare Pages, so it is served
   at `https://pvp-practice.pages.dev/launcher/pc-manifest.json`.

Players just open the launcher again. It downloads only the changed mods and
removes old managed files. Saved worlds, screenshots, `options.txt` and
`tiers.txt` stay as they are.

## Notes

- Mods are not bundled in the exe. They are downloaded at runtime from their
  official Modrinth CDN URLs. Only the small `.mrpack` (mod index, the
  PVP-Practice jar and config overrides) is hosted on Cloudflare.
- `pc-bootstrapper/Assets/app.ico` is a placeholder icon. Replace it with the
  final `.ico` and rebuild.
- The PVP-Practice mod creates the single-player lobby/world on first join.
