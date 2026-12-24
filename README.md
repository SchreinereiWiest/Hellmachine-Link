# Hellmachine Link

Hellmachine Link ist die lokale Windows-11-Anwendung für die Desktop-Erweiterung und den On-Demand-Compute-Agenten der Hellmachine. In M0.1 lassen sich ein minimales WPF-Fenster und ein Konsolen-Worker unabhängig voneinander starten. Beide verwenden simulierte Adapter für Windows-Sitzung und Netzwerk. Für die lokale Entwicklung genügen das .NET-SDK und die NuGet-Pakete. [M0.1](https://github.com/SchreinereiWiest/Hellmachine-Link/issues/2) · [Roadmap](https://github.com/SchreinereiWiest/Hellmachine-Link/issues/1)

## Projektstruktur

| Projekt | Aufgabe und Projektreferenzen |
| --- | --- |
| `Core` | Plattformneutrale Verträge, Modelle und gemeinsame Logik. Der Statusleser führt die beiden Probe-Ergebnisse zusammen. Core hat keine Projekt- oder Paketabhängigkeiten. |
| `Windows` | Platz für Win32-Adapter. Der aktuelle Sitzungsadapter läuft als Simulation auch unter Linux und referenziert Core. |
| `Integrations` | Adapter für externe Anbindungen. Der aktuelle Netzwerkadapter simuliert lokal und referenziert Core. |
| `Desktop` | WPF/XAML mit ViewModel unter `net10.0-windows`. Verdrahtet die Adapter beim Start und zeigt den simulierten Status. Referenziert Core, Windows und Integrations. |
| `Agent` | Plattformneutraler .NET-Worker mit Generic Host und Dependency Injection. Referenziert Core, Windows und Integrations. |
| `Tests` | Plattformneutrale xUnit-Tests für die Statusaggregation, simulierte Ergebnisse und Abbruch. Referenziert Core, Windows und Integrations. |

Desktop und Agent teilen sich die Verträge und bleiben als Prozesse unabhängig. Die Adapter nehmen einen `CancellationToken` entgegen und liefern ihren Status über asynchrone Schnittstellen. Im Entwicklungsmodus bleiben Windows-Sitzung und Netzwerk auf `Unknown`. Die Simulation führt keine Win32- oder Netzwerkabfragen aus.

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

Der Agent läuft unter Linux und Windows im Vordergrund. Er meldet beim Start `Unknown` für Windows-Sitzung und Netzwerk. `Strg+C` beendet den Worker.

```sh
dotnet run --project src/Hellmachine.Link.Agent --launch-profile "Agent (Konsole)"
```

Den Desktop in einer interaktiven Windows-11-Sitzung starten.

```powershell
dotnet run --project src/Hellmachine.Link.Desktop --launch-profile "Desktop (Windows)"
```

## Abnahme M0.1

Unter Linux mit SDK `10.0.405` geprüft. Der Restore mit Lock-Dateien und der Solution-Build inklusive WPF-Ziel waren erfolgreich. Der Build meldete 0 Warnungen und 0 Fehler. Alle 4 Tests bestanden. Der Agent startete über sein Konsolenprofil und beendete sich mit `Strg+C` regulär.

Die manuelle Windows-Abnahme ist offen.

- Desktop bei gestopptem Agenten starten. Das Fenster zeigt `Lokaler Entwicklungsmodus` sowie `Unbekannt` für Windows-Sitzung und Netzwerk. Das Fenster wieder schließen.
- Agent in einer separaten Konsole starten. Desktop öffnen und schließen. Der Agent soll weiterlaufen und sich anschließend mit `Strg+C` beenden lassen.
- Beide Profile in VS Code mit einem Haltepunkt im Einstieg der jeweiligen Anwendung starten.

Prüfungen mit Windows-Hardware stehen aus. Die Adapter in M0.1 liefern simulierte Statuswerte.
