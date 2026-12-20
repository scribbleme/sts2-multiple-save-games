# Multiple Save Games

A mod for Slay the Spire 2 that allows you to manage multiple independent save games.

[Steam Workshop – Description, features, and installation](https://steamcommunity.com/sharedfiles/filedetails/?id=3845525178)

## About this repository

This repository provides transparency and enables independent compilation, verification, and further development of the mod.

## Save names (development build)

When starting a new solo or hosted run, choose **Manual** (blank field), **Name suggestion** (editable) or **Automatic** (skip the dialog on future starts). You can edit the first name in all three modes. Start confirms the preference even if you leave character selection later. Cancel leaves it unset. Rename always opens the editor. Random chooses from the current language and run type, preferring unused names.

The first naming dialog creates two local files in `user://MultipleSaveGames/`. On Windows Public Beta the offline test resolved this to `%APPDATA%\SlayTheSpire2\MultipleSaveGames\`. The files survive mod updates and apply across profiles and potentially multiple Steam accounts on the same OS account. The mod does not sync them. Main's physical path is unverified.

Edit `settings.json` between dialogs. Keep `schemaVersion` at 1. Set `namingMode` to `"manual"`, `"suggested"`, `"automatic"` or JSON `null` to repeat setup. Invalid settings stay untouched and use manual entry with default names.

```json
{"schemaVersion":1,"namingMode":null,"namePool":"combined"}
```

`default` uses 216 localized names plus 20 more for hosts. `combined` adds your own. `custom` uses only your list, falling back to defaults if unavailable or empty. Edit `custom_save_names.txt` for all languages and both run types.

```text
# One name per line
Another chance
Last train
```

Use UTF-8 with or without BOM, or UTF-16 LE/BE with BOM. Blank lines and lines starting with # after trimming are ignored. Names must have 1–48 UTF-16 code units after trimming and no control characters. Exact duplicates count once.

**Downgrades** — Older mods cannot discover slots created with names over 24 units and may ignore long rename aliases. Renaming never changes the underlying filename. Existing slots are not migrated.

## Build

### Prerequisites

- Windows x64 and PowerShell
- Git
- .NET 9 SDK
- Godot 4.5.1 (.NET)
- Godot.SourceGenerators 4.5.1 (NuGet)
- Local installation of Slay the Spire 2

### Clone the repository

```powershell
git clone https://github.com/scribbleme/sts2-multiple-save-games.git
cd sts2-multiple-save-games
```

### Dependencies

The following files must be copied from the local game installation into the `references/` directory:

- `sts2.dll`
- `GodotSharp.dll`
- `0Harmony.dll`

These files are located in the `references` subdirectory of the game installation and are not included in this repository.

### Compile the DLL

The three compile-time references can be placed in the `references/` directory (default path) or in any other location.

Adjust the `$gameRefs` path accordingly.

```powershell
$gameRefs = 'D:\STS2_Mod\references'
dotnet restore .\src\MultipleSaveGames.csproj
dotnet build .\src\MultipleSaveGames.csproj -c Release "-p:GameRefs=$gameRefs"
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
```

The resulting DLL is located at `src/bin/Release/net9.0/MultipleSaveGames.dll`.

If a local NuGet feed is required:

```powershell
dotnet restore .\src\MultipleSaveGames.csproj --source 'D:\Pfad\zum\NuGet-Feed\godot.sourcegenerators.4.5.1.nupk'
dotnet build .\src\MultipleSaveGames.csproj -c Release --no-restore "-p:GameRefs=$gameRefs"
```

### Build the resource package and assemble the complete mod directory

```powershell
$godot = 'C:\Tools\Godot_v4.5.1-stable_mono_win64_console.exe'
$stage = Join-Path (Get-Location) 'dist\MultipleSaveGames'
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item .\src\bin\Release\net9.0\MultipleSaveGames.dll $stage
Copy-Item .\src\MultipleSaveGames.json $stage
& $godot --headless --script .\src\pack.gd -- (Join-Path (Get-Location) 'src') (Join-Path $stage 'MultipleSaveGames.pck')
if ($LASTEXITCODE -ne 0) { throw 'PCK build failed' }
```

The resource pack includes the translations from `src/localization/`.

### Build output

The complete mod is now located in `dist/MultipleSaveGames/`.

```text
dist/
└── MultipleSaveGames/
    ├── MultipleSaveGames.dll
    ├── MultipleSaveGames.pck
    └── MultipleSaveGames.json
```

## Checksums

The SHA-256 checksums of the published mod files are provided alongside their respective [releases](https://github.com/scribbleme/sts2-multiple-save-games/releases).

### Calculate checksums

Navigate to your game directory:\
Press Win + R, paste the following path and press Enter:

`%ProgramFiles(x86)%\Steam\steamapps\workshop\content\2868840\3845525178`

If you use a custom Steam library location, navigate to the corresponding steamapps/workshop/content/2868840/3845525178 directory instead.

```powershell
Get-FileHash .\MultipleSaveGames.dll -Algorithm SHA256
Get-FileHash .\MultipleSaveGames.json -Algorithm SHA256
Get-FileHash .\MultipleSaveGames.pck -Algorithm SHA256
```

The calculated checksums can be compared with the published reference values.

> [!NOTE]
> An independent build may produce different checksums due to differences in compiler versions, game assemblies, or build environments. Byte-identical builds are currently not guaranteed.


## The Save Game Naming Menu

When using automatic name assignment for the first time, an in-game menu is displayed.\
These settings can be changed later through the local configuration.

You can also add your own custom names.

The configuration file is located at:

`%APPDATA%\SlayTheSpire2\MultipleSaveGames\settings.json`

Press Win + R, enter `%APPDATA%\SlayTheSpire2\MultipleSaveGames` and open `settings.json` with a text editor. If the directory does not exist yet, start a new run first so that the mod can create the files.

```json
{
  "schemaVersion": 1,
  "namingMode": "suggested",
  "namePool": "combined"
}
```

The `namingMode` key determines how new runs are named:

- "manual" – enter a name for every new run
- "suggested" – receive a random name suggestion that you can edit
- "automatic" – automatically assign a name to new runs and skip the naming dialog
- null – the mod displays the naming mode selection again when starting the next new run

`namePool` determines the source of the names:

- "default" – localized default names
- "combined" – default names and custom names
- "custom" – custom names only. If the custom list is empty or cannot be read, the mod uses the default names.

`schemaVersion` must remain set to 1. Make sure to use valid JSON and enclose string values in quotation marks. `null` must be written without quotation marks.

### Custom Name Lists

To add custom names, enter one name per line in `custom_save_names.txt` in the same directory.\
The file must be saved using UTF-8 encoding. Empty lines and lines starting with # are ignored. Names must not exceed 48 UTF-16 code units after trimming leading and trailing whitespace and must not contain control characters.

## AI assistance

The mod was developed with the assistance of generative AI.

## License

This project is licensed under the [MIT License](LICENSE).

Copyright (c) 2026 scribbleme

This project is not officially affiliated with Mega Crit.
