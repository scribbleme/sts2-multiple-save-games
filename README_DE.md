# Multiple Save Games

Eine Mod für Slay the Spire 2 zur Verwaltung mehrerer unabhängiger Spielstände.

[Steam Workshop – Beschreibung, Funktionen und Installation](https://steamcommunity.com/sharedfiles/filedetails/?id=3845525178)

## Über dieses Repository

Dieses Repository dient der Transparenz und ermöglicht die eigenständige Kompilierung, Überprüfung und Weiterentwicklung der Mod.

## Build

### Voraussetzungen

- Windows x64 und PowerShell
- Git
- .NET 9 SDK
- Godot 4.5.1 (.NET)
- Godot.SourceGenerators 4.5.1 (NuGet)
- Lokale Installation von Slay the Spire 2

### Repository klonen

```powershell
git clone https://github.com/scribbleme/sts2-multiple-save-games.git
cd sts2-multiple-save-games
```

### Abhängigkeiten

Folgende Dateien müssen aus der lokalen Spielinstallation in das Verzeichnis `references/` kopiert werden:

- `sts2.dll`
- `GodotSharp.dll`
- `0Harmony.dll`

Die Dateien befinden sich im Unterverzeichnis `references` der Spielinstallation und sind nicht Bestandteil dieses Repositorys.

### DLL kompilieren

Die drei Compile-Referenzen können im Verzeichnis `references/` (Standardpfad) oder an einem beliebigen anderen Ort abgelegt werden.

Der Pfad `$gameRefs` muss entsprechend angepasst werden.

```powershell
$gameRefs = 'D:\STS2_Mod\references'
dotnet restore .\src\MultipleSaveGames.csproj
dotnet build .\src\MultipleSaveGames.csproj -c Release "-p:GameRefs=$gameRefs"
if ($LASTEXITCODE -ne 0) { throw 'Build fehlgeschlagen' }
```

Die erzeugte DLL befindet sich unter `src/bin/Release/net9.0/MultipleSaveGames.dll`.

Falls ein lokaler NuGet-Feed benötigt wird:

```powershell
dotnet restore .\src\MultipleSaveGames.csproj --source 'D:\Pfad\zum\NuGet-Feed\godot.sourcegenerators.4.5.1.nupk'
dotnet build .\src\MultipleSaveGames.csproj -c Release --no-restore "-p:GameRefs=$gameRefs"
```

### Ressourcenpaket und vollständiges Mod-Verzeichnis erstellen

```powershell
$godot = 'C:\Tools\Godot_v4.5.1-stable_mono_win64_console.exe'
$stage = Join-Path (Get-Location) 'dist\MultipleSaveGames'
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item .\src\bin\Release\net9.0\MultipleSaveGames.dll $stage
Copy-Item .\src\MultipleSaveGames.json $stage
& $godot --headless --script .\src\pack.gd -- (Join-Path (Get-Location) 'src') (Join-Path $stage 'MultipleSaveGames.pck')
if ($LASTEXITCODE -ne 0) { throw 'PCK-Build fehlgeschlagen' }
```

Das Ressourcenpaket enthält die Übersetzungen aus `src/localization/`.

### Build-Ergebnis

Die vollständige Mod befindet sich anschließend unter `dist/MultipleSaveGames/`.

```text
dist/
└── MultipleSaveGames/
    ├── MultipleSaveGames.dll
    ├── MultipleSaveGames.pck
    └── MultipleSaveGames.json
```

## Prüfsummen

Die SHA-256-Prüfsummen der veröffentlichten Mod-Dateien werden zusammen mit den jeweiligen [Releases](https://github.com/scribbleme/sts2-multiple-save-games/releases) bereitgestellt.

### Prüfsummen berechnen

Öffne das Steam-Verzeichnis der Mod:\
Drücke Win + R, füge den folgenden Pfad ein und bestätige mit Enter:

`%ProgramFiles(x86)%\Steam\steamapps\workshop\content\2868840\3845525178`

Wenn du einen anderen Speicherort für Steam verwendest, öffne stattdessen das entsprechenden Verzeichnis `steamapps/workshop/content/2868840/3845525178`.

```powershell
Get-FileHash .\MultipleSaveGames.dll -Algorithm SHA256
Get-FileHash .\MultipleSaveGames.pck -Algorithm SHA256
Get-FileHash .\MultipleSaveGames.json -Algorithm SHA256
```

Die ermittelten Prüfsummen können mit den veröffentlichten Referenzwerten verglichen werden.

> [!NOTE]
> Ein eigenständiger Build kann aufgrund unterschiedlicher Compiler-Versionen, Spielassemblies oder Build-Umgebungen abweichende Prüfsummen erzeugen. Byte-identische Builds sind derzeit nicht garantiert.

## KI-Unterstützung

Die Mod wurde mit Unterstützung generativer KI entwickelt.

## Lizenz

Dieses Projekt steht unter der [MIT-Lizenz](LICENSE).

Copyright (c) 2026 scribbleme

Dieses Projekt steht in keiner offiziellen Verbindung zu Mega Crit.
