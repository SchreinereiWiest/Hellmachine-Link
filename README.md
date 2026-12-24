# Hellmachine Link

Hellmachine Link ist die lokale Windows-11-Anwendung für die Desktop-Erweiterung und den On-Demand-Compute-Agenten der Hellmachine. Der Windows-Desktop zeigt den Status des eigenständigen Agenten und bearbeitet lokale Einstellungen. Der Agent läuft als Windows-Dienst oder als Konsolenprozess für die Entwicklung. Für die lokale Entwicklung genügen das .NET-SDK und die NuGet-Pakete. [Roadmap](https://github.com/SchreinereiWiest/Hellmachine-Link/issues/1)

## Testinstallation auf der Hellmachine

Für einen Windows-11-x64-Testbuild mit PowerShell 7 auf Linux oder Windows aus dem Projektordner ausführen.

```sh
pwsh -NoProfile -File setup/Publish-Windows.ps1 -Version 0.4.0
```

Das ZIP und seine SHA-256-Prüfsumme liegen in `artifacts/`. Auf der Hellmachine das ZIP entpacken und im entpackten Ordner in erhöhter **Windows PowerShell** starten.

```powershell
.\Setup.ps1 -Action Install
```

Anschließend **Hellmachine Link** über das Startmenü öffnen. Für den nächsten Testbuild eine neue Versionsnummer angeben, den Desktop im Tray beenden und `-Action Update` aus dem neuen Paket verwenden. Die [Installationsanleitung](setup/INSTALL.md) enthält den Ablauf für Update, Reparatur, Deinstallation und Windows-Abnahme. [M0.3](https://github.com/SchreinereiWiest/Hellmachine-Link/issues/4)

## Projektstruktur

| Projekt | Aufgabe und Projektreferenzen |
| --- | --- |
| `Core` | Plattformneutrale Verträge, JSON-Einstellungen, IPC-Protokoll und strukturierte Diagnostik. |
| `Windows` | Windows-Pipe-ACLs, DPAPI-Speicher und Platz für Win32-Adapter. Der aktuelle Sitzungsadapter läuft als Simulation auch unter Linux. |
| `Integrations` | Adapter für externe Anbindungen. Der aktuelle Netzwerkadapter simuliert lokal und referenziert Core. |
| `Desktop` | WPF/XAML mit ViewModel unter `net10.0-windows`. Zeigt den Agentenstatus und verwaltet Benutzereinstellungen. Referenziert Core und Windows. |
| `Agent` | Plattformneutraler .NET-Worker mit Generic Host und Dependency Injection. Referenziert Core, Windows und Integrations. |
| `Tests` | Plattformneutrale xUnit-Tests für die Statusaggregation, simulierte Ergebnisse und Abbruch. Referenziert Core, Windows und Integrations. |

Desktop und Agent teilen sich die Verträge und bleiben als Prozesse unabhängig. Die Adapter nehmen einen `CancellationToken` entgegen und liefern ihren Status über asynchrone Schnittstellen. Die Sensoren und Netzwerkabfragen sind simuliert. Windows-Sitzung, Netzwerk und Telemetrie zeigen deshalb auch beim installierten Dienst `Unknown`.

## VS Code

1. Das in [`global.json`](global.json) festgelegte [.NET-10-SDK](https://dotnet.microsoft.com/download/dotnet/10.0) installieren. `dotnet --version` im Projektordner prüft die Auswahl. Das Repository startet mit SDK `10.0.405` und akzeptiert neuere Patches in der `10.0.4xx`-SDK-Linie.
2. Den Ordner `Hellmachine-Link` in VS Code öffnen und die empfohlene Erweiterung **C# Dev Kit** installieren. Im **Solution Explorer** die Solution `Hellmachine.Link.slnx` öffnen, falls sie nicht automatisch geladen wird.
3. Im **Solution Explorer** beim jeweiligen Startprojekt **Debug → Start New Instance** wählen. Die Projektprofile heißen **Agent (Konsole)** und **Desktop (Windows)**. Für den Desktop ist eine interaktive Windows-Sitzung erforderlich. [Debug-Konfiguration für C# in VS Code](https://code.visualstudio.com/docs/csharp/debugger-settings)

## Build und Tests

Diese Befehle funktionieren aus dem Projektordner unter Windows und Linux.

```sh
dotnet restore Hellmachine.Link.slnx --locked-mode
dotnet build Hellmachine.Link.slnx --no-restore
dotnet test Hellmachine.Link.slnx --no-build
```

`Directory.Build.props` aktiviert Nullable Reference Types, .NET-Analyzer und deterministische Kompilierung. Die `packages.lock.json`-Dateien fixieren die NuGet-Abhängigkeiten. Der Restore benötigt beim ersten Lauf Zugriff auf die Paketquelle.

Unter Linux kompiliert die Solution das WPF-Projekt dank `EnableWindowsTargeting`. Der Restore lädt dafür das Windows-Desktop-Referenzpaket. [Microsoft-Dokumentation zu EnableWindowsTargeting](https://learn.microsoft.com/dotnet/core/tools/sdk-errors/netsdk1100)

Für plattformneutrale Tests ohne Windows-Targeting-Pack das Testprojekt direkt ausführen.

```sh
dotnet restore tests/Hellmachine.Link.Tests/Hellmachine.Link.Tests.csproj --locked-mode
dotnet test tests/Hellmachine.Link.Tests/Hellmachine.Link.Tests.csproj --no-restore
```

## Lokaler Start

Der Agent läuft unter Linux und Windows im Vordergrund. `Strg+C` beendet den Worker. `--health` fragt die laufende Simulation ab und `--version` gibt die Version des aufgerufenen Agenten aus.

```sh
dotnet run --project src/Hellmachine.Link.Agent --launch-profile "Agent (Konsole)"
```

Den Desktop in einer interaktiven Windows-11-Sitzung starten. Der Desktop verbindet sich mit der Simulation desselben Windows-Kontos. Ohne Agent zeigt er den Verbindungszustand und versucht es regelmäßig erneut.

```powershell
dotnet run --project src/Hellmachine.Link.Desktop --launch-profile "Desktop (Windows)"
```

## Konfiguration und lokale IPC

- Der installierte Agent speichert `machine.json` unter `%ProgramData%\Hellmachine Link\Agent`. Der Desktop speichert `user.json` unter `%LocalAppData%\Hellmachine Link\Desktop`. Der Konsolenmodus verwendet einen getrennten benutzerspezifischen Ordner `Hellmachine Link/Development`.
- Fehlende Dateien ergeben typisierte Standardwerte. Schema 0 wird beim Lesen migriert und beim nächsten erfolgreichen Speichern als Schema 1 geschrieben. Beschädigte, unlesbare oder neuere Dateien bleiben erhalten und führen zu sicheren Standardwerten. Zur Wiederherstellung den betroffenen Prozess beenden, die Datei sichern und die korrigierte Datei einsetzen. Beispiele und JSON-Schemas liegen unter [examples](examples).
- Die installierte Pipe beschränkt den Zugriff auf lokale interaktive Konten, erhöhte Administratoren und SYSTEM. Der Client prüft den Besitzer des Endpunkts. Änderungen an der Maschinenrichtlinie erfordern einen erhöhten Administrator-Token oder SYSTEM. Die Entwicklungspipe verwendet das lokale Benutzerkonto. Der Protokollumfang beschränkt sich auf Status samt Einstellungen und eine validierte Änderung der Maschinenrichtlinie.
- Ein Request hat ein Größenlimit von 16 KiB, der Dienst begrenzt seine Bearbeitung auf zwei Sekunden. Der Desktop eröffnet für weitere Abfragen eine neue Verbindung. Einen fehlgeschlagenen Schreibversuch sendet er nicht automatisch erneut.
- Der Dienst speichert geschützte Zugangsdaten bei Bedarf als DPAPI-Ciphertext unter seinem virtuellen Konto. Die Foundation bietet dafür einen Dienstadapter. Eingabe und Verwendung realer Zugangsdaten gehören zu den Integrationen der späteren Meilensteine.
- Dateilogs verwenden JSON-Zeilen und rollieren bei 1 MiB mit zwei Archiven. Der Dienst schreibt ausgewählte feste Ereigniscodes auch ins Windows-Anwendungsprotokoll. Zugangsdaten, IPC-Nutzdaten und Ausnahmetexte gelangen über diese Logger-Schnittstelle nicht in die Logs. [M0.2](https://github.com/SchreinereiWiest/Hellmachine-Link/issues/3)

## Workspaces, Topbar und Dock

- Die Topbar wechselt zwischen CAD, Office, Development und Gaming. Im Dashboard unter **Workspaces** lassen sich Profile, Reihenfolge, Symbole, Monitor, App-Ziele, Dock und Topbar bearbeiten. `workspaces.json` liegt neben `user.json`. Der Desktop stellt den letzten Workspace beim Start wieder her. Fehlt der Agent, bleibt die Auswahl lokal bedienbar und der letzte Wechsel wird bei der nächsten Verbindung gemeldet. Die Meldung ändert keine Maschinenrichtlinie. [M1.1](https://github.com/SchreinereiWiest/Hellmachine-Link/issues/5)
- Die Topbar zeigt Uhrzeit und Agentstatus. Die sechs Dashboard-Seiten sind mit der Tastatur erreichbar. Sensorwerte, Harness und ausstehende Steuerungen sind im UI gekennzeichnet. Die Randreservierung ist pro Profil konfigurierbar und standardmäßig aus. Der Desktop meldet die Reservierung beim Ausblenden oder Beenden ab. [M1.2](https://github.com/SchreinereiWiest/Hellmachine-Link/issues/6) · [Windows-Appbar-API](https://learn.microsoft.com/windows/win32/shell/application-desktop-toolbars)
- Das Dock zeigt die Apps des aktiven Profils. Angeheftete Einträge stehen innerhalb dieses Profils zuerst. Beim unteren Bildschirmrand erscheint das Dock ohne Aktivierung. Über **Dock anzeigen** in der Topbar oder im Tray lässt es sich auch per Tastatur öffnen. **Dock im Workspace dauerhaft ausblenden** sperrt das Einblenden am Rand, bis es ausdrücklich wieder aktiviert wird. [M1.3](https://github.com/SchreinereiWiest/Hellmachine-Link/issues/7)

App-Ziele werden lokal im Profileditor gesetzt. Unterstützt sind absolute lokale EXE- und LNK-Pfade, Paket-App-IDs wie `Paketfamilie!App` und HTTPS-Adressen. EXE-Argumente werden zeilenweise als einzelne Argumente erfasst. Eine LNK wird als lokaler EXE-Start mit ihren gespeicherten Argumenten ausgewertet. Das Dock startet oder fokussiert Apps ausschließlich über eine bewusste Auswahl. HTTPS-Adressen werden im Standardbrowser geöffnet. Die gespeicherten Layoutregeln sind für M1.4 vorgesehen. [M1.4](https://github.com/SchreinereiWiest/Hellmachine-Link/issues/8)

## Prüfstand

Unter Linux mit SDK `10.0.405` bestanden der Restore mit Lock-Dateien, der Solution-Build einschließlich WPF-Ziel ohne Warnungen und alle 35 automatisierten Tests. Zusätzlich bestätigte der laufende Konsolen-Agent eine gültige Workspace-Meldung und lehnte eine ungültige Workspace-ID ab. Das Windows-x64-Updatepaket wurde unter Linux erstellt.

Die Abnahme von Windows-Dienst, IPC-ACL, DPAPI, WPF und Installationsablauf erfolgt auf der Hellmachine. Die [Prüfschritte](setup/INSTALL.md#prüfung-auf-der-hellmachine) enthalten auch den Wechsel zwischen Testversionen.
