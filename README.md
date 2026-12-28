# FileMaster – Professionelles Windows-Systemmanagement

Eine native, ressourcenschonende Windows-Desktop-Anwendung (WPF / .NET 10, `win-x64`) im modernen Dark-Mode-Design zur Verwaltung von Prozessen, Autostart-Einträgen, installierten Programmen, Speicherplatz und Systeminformationen.

## Download

Die fertige, eigenständige Windows-Version (`FileMaster.exe`) findest du im Bereich **[Releases](../../releases)** dieses Repositories. Es ist keine zusätzliche Installation notwendig.

## Funktionen

- **Dashboard (Echtzeit)** – Live-Überwachung von CPU, RAM (inkl. Verlaufsdiagrammen), Speicherplatz, laufenden Prozessen, Autostart-Einträgen und Systemauslastung.
- **Hintergrundprogramme (Kategorien A–D)** – Mehrstufige Klassifizierung anhand von digitaler Signatur, Herausgeber, Dateipfad, Sitzung und Autostart-Abgleich:
  - **Kat. A:** Autostart & Hintergrundprogramme (beenden & Autostart deaktivieren)
  - **Kat. B:** Sicher stoppbare Programme (einzeln & gesammelt beenden)
  - **Kat. C:** Geschützte Windows-Prozesse (zum Systemschutz gesperrt)
  - **Kat. D:** Unbekannte Programme (kein automatisches Beenden)
- **Autostart-Verwaltung** – Liest `HKCU`/`HKLM`/`WOW6432Node` Run-Schlüssel sowie Autostart-Ordner und aktiviert/deaktiviert Einträge über das native Windows-`StartupApproved`-Format.
- **Unbenutzte Programme finden** – Analysiert installierte Programme, filtert Systemkomponenten aus, hebt lange nicht genutzte Einträge hervor und startet die echten Deinstallationsassistenten.
- **Speicherverwaltung** – Abbrechbare Hintergrund-Scans für große Dateien, Duplikate (Größe + Teil-/Voll-SHA-256-Hash), temporäre Dateien und Ordnergrößen-Analyse mit sicherem Löschen in den Papierkorb.
- **Systemübersicht** – CPU-Modell, Kerne/Takt, RAM, GPU, Windows-Version, Build, Architektur, Laufwerke und Live-Auslastung.

## Selbst bauen

```powershell
dotnet publish FileMaster.csproj -c Release -r win-x64 --self-contained true -o dist
```
