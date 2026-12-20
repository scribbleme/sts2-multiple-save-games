# Multiple Save Games

Eine Mod für Slay the Spire 2 zur Verwaltung mehrerer unabhängiger Spielstände.

[Steam Workshop – Beschreibung, Funktionen und Installation](https://steamcommunity.com/sharedfiles/filedetails/?id=3845525178)

## Über dieses Repository

Dieses Repository dient der Transparenz und ermöglicht die eigenständige Kompilierung, Überprüfung und Weiterentwicklung der Mod.

## Spielstandnamen im Entwicklungsstand

Beim ersten neuen Solo- oder Host-Run wählst du **Manuell** (leeres Feld), **Namensvorschlag** (änderbar) oder **Automatisch** (künftig ohne Dialog). Den ersten Namen kannst du immer bearbeiten. Starten speichert die Wahl auch dann, wenn du später die Charakterauswahl verlässt. Abbrechen lässt die Wahl offen. Umbenennen öffnet immer den Dialog. Zufall bevorzugt freie Namen der aktuellen Sprache und Run-Art.

Der erste Namensdialog erstellt zwei lokale Dateien unter `user://MultipleSaveGames/`. Unter Windows entsprach das im Offline-Test der Public Beta `%APPDATA%\SlayTheSpire2\MultipleSaveGames\`. Der physische Main-Pfad ist ungeprüft. Die Dateien bleiben bei Mod-Updates erhalten und gelten profilübergreifend, gegebenenfalls für mehrere Steam-Konten desselben Betriebssystembenutzers. Die Mod synchronisiert sie nicht.

Ändere `settings.json` zwischen zwei Dialogen. Lass `schemaVersion` auf 1. Für `namingMode` sind `"manual"`, `"suggested"`, `"automatic"` und für die erneute Einrichtung `null` ohne Anführungszeichen möglich. Bei ungültigen Einstellungen bleibt die Datei unverändert und die manuelle Eingabe mit Standardnamen verfügbar.

```json
{"schemaVersion":1,"namingMode":null,"namePool":"combined"}
```

`default` nutzt 216 lokalisierte Namen und für Hosts 20 weitere. `combined` ergänzt eigene Namen. `custom` verwendet ausschließlich eigene Namen und bei leerer oder unlesbarer Liste die Standardnamen. Bearbeite `custom_save_names.txt` für alle Sprachen und beide Run-Arten.

```text
# Ein Name pro Zeile
Noch eine Chance
Letzter Zug
```

Speichere die Liste als UTF-8 mit oder ohne BOM oder UTF-16 LE/BE mit BOM. Leerzeilen und Zeilen mit führendem # werden ignoriert. Nach Entfernen äußerer Leerzeichen gelten 1–48 UTF-16-Codeeinheiten ohne Steuerzeichen. Exakte Duplikate zählen einmal.

**Rückkehr zu älteren Modversionen** — Diese erkennen neu angelegte Slots mit mehr als 24 Einheiten im ursprünglichen Namen nicht und können lange Umbenennungen ignorieren. Umbenennen ändert den Dateinamen nicht. Bestehende Slots werden nicht migriert.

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
Get-FileHash .\MultipleSaveGames.json -Algorithm SHA256
Get-FileHash .\MultipleSaveGames.pck -Algorithm SHA256
```

Die ermittelten Prüfsummen können mit den veröffentlichten Referenzwerten verglichen werden.

> [!NOTE]
> Ein eigenständiger Build kann aufgrund unterschiedlicher Compiler-Versionen, Spielassemblies oder Build-Umgebungen abweichende Prüfsummen erzeugen. Byte-identische Builds sind derzeit nicht garantiert.


## Das Menü der Spielstandbenennung

Bei der ersten Nutzung der automatischen Namensbelegung wird ein Menü im Spiel angezeigt.\
Das kann später über die lokale Konfiguration angepasst werden.

Des Weiteren können auch eigene Namen angelegt werden.

Die Konfigurationsdatei liegt unter:

`%APPDATA%\SlayTheSpire2\MultipleSaveGames\settings.json`

Drücke Win + R, gib `%APPDATA%\SlayTheSpire2\MultipleSaveGames` ein und öffne `settings.json` mit einem Texteditor. Falls das Verzeichnis noch fehlt, starte zuerst einen neuen Run, damit die Mod die Dateien erstellt.

```json
{
"schemaVersion": 1,
"namingMode": "suggested",
"namePool": "combined"
}
```

Der Schlüssel `namingMode` legt fest, wie neue Runs benannt werden:

- "manual" – bei jedem neuen Run einen Namen eingeben
- "suggested" – einen zufälligen Vorschlag erhalten, den du bearbeiten kannst
- "automatic" – neuen Runs automatisch einen Namen geben und den Dialog überspringen
- null – die Mod zeigt die Auswahl beim nächsten neuen Run erneut

`namePool` bestimmt die Namensquelle:

- "default" – lokalisierte Standardnamen
- "combined" – Standardnamen und eigene Namen
- "custom" – nur eigene Namen. Ist die eigene Liste leer oder nicht lesbar, verwendet die Mod die Standardnamen.

`schemaVersion` muss auf 1 bleiben. Achte auf gültiges JSON und die Anführungszeichen bei Textwerten. `null` wird ohne Anführungszeichen geschrieben.

### Eigene Namenslisten

Eigene Namen trägst du zeilenweise in `custom_save_names.txt` im selben Ordner ein.\
Die Datei muss als UTF-8 gespeichert werden. Leerzeilen und Zeilen, die mit # beginnen, werden ignoriert. Namen dürfen nach Entfernen äußerer Leerzeichen höchstens 48 UTF-16-Codeeinheiten enthalten und keine Steuerzeichen.


## KI-Unterstützung

Die Mod wurde mit Unterstützung generativer KI entwickelt.

## Lizenz

Dieses Projekt steht unter der [MIT-Lizenz](LICENSE).

Copyright (c) 2026 scribbleme

Dieses Projekt steht in keiner offiziellen Verbindung zu Mega Crit.
