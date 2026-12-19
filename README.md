# Multiple Save Games

A mod for Slay the Spire 2 that allows you to manage multiple independent save games.

[Steam Workshop – Description, features, and installation](https://steamcommunity.com/sharedfiles/filedetails/?id=3845525178)

## About this repository

This repository provides transparency and enables independent compilation, verification, and further development of the mod.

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
Get-FileHash .\MultipleSaveGames.pck -Algorithm SHA256
Get-FileHash .\MultipleSaveGames.json -Algorithm SHA256
```

The calculated checksums can be compared with the published reference values.

> [!NOTE]
> An independent build may produce different checksums due to differences in compiler versions, game assemblies, or build environments. Byte-identical builds are currently not guaranteed.

## AI assistance

The mod was developed with the assistance of generative AI.

## License

This project is licensed under the [MIT License](LICENSE).

Copyright (c) 2026 scribbleme

This project is not officially affiliated with Mega Crit.
