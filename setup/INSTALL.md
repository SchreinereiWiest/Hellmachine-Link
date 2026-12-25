# Hellmachine Link auf Windows testen

Das Paket enthält den WPF-Desktop, den Windows-Agenten und die .NET-Laufzeit. Für die Hellmachine das Paket `win-x64` verwenden. Der Desktop arbeitet in der angemeldeten Sitzung, der Agent läuft als eigener Windows-Dienst.

## Paket erstellen und übertragen

Mit .NET-SDK gemäß `global.json` und PowerShell 7 auf Linux oder Windows aus dem Projektordner bauen.

```sh
pwsh -NoProfile -File setup/Publish-Windows.ps1 -Version 0.6.0
```

Der Build erzeugt `artifacts/Hellmachine-Link-0.6.0-win-x64.zip` und die zugehörige `.sha256`-Datei. Für jede Testversion eine eigene Versionsnummer verwenden und das bisherige ZIP für eine Reparatur aufheben. Unter Windows lässt sich die übertragene Datei mit `Get-FileHash -Algorithm SHA256` gegen die Prüfsumme abgleichen.

## Installation und regelmäßige Updates

Das ZIP in einen separaten Ordner entpacken. Eine 64-Bit-**Windows PowerShell** (`powershell.exe`) als Administrator öffnen und in den entpackten Ordner wechseln.

| Vorgang | Befehl |
| --- | --- |
| Erstinstallation | ` .\Setup.ps1 -Action Install ` |
| Aktualisierung aus einem neueren entpackten Paket | ` .\Setup.ps1 -Action Update ` |
| Paketinhalt und Registrierung neu herstellen | ` .\Setup.ps1 -Action Repair ` |
| Windows-Integration und Programmdateien entfernen | ` .\Setup.ps1 -Action Uninstall ` |

Vor Update, Reparatur und Deinstallation den installierten Desktop in jeder Sitzung über das Tray-Menü **Beenden** schließen. Setup stoppt den Agenten, tauscht die Dateien unter `%ProgramFiles%\Hellmachine Link` aus und prüft Version und Start des neuen Dienstes über die lokale Pipe. Schlägt das Update fehl, versucht Setup, die vorherigen Dateien wiederherzustellen und den vorher laufenden Dienst zu starten. Nach einer Stromunterbrechung kann `Repair` aus einem vollständigen Paket den Sollzustand wiederherstellen. Für den Wechsel auf eine frühere Testversion `Repair` aus deren Paket verwenden. Neuere Konfigurationsschemas bleiben dabei erhalten und lösen bei älteren Builds sichere Standardwerte aus.

Uninstall kann auch über die mitinstallierte `%ProgramFiles%\Hellmachine Link\Current\Setup.ps1` aus einem Arbeitsordner außerhalb des Produktordners gestartet werden. Das Setup entfernt den Dienst und die beiden Verknüpfungen. Einstellungen, DPAPI-Dateien und Logs in ProgramData beziehungsweise LocalAppData bleiben für die nächste Testinstallation erhalten.

## Berechtigungen und Startverhalten

- Setup braucht erhöhte Rechte für Programmdateien, die ACLs für den Datenordner, Dienstkonto und Wiederanlaufregeln, Windows-Ereignisquelle sowie die gemeinsamen Verknüpfungen im Startmenü und Autostart.
- `HellmachineLinkAgent` läuft automatisch unter dem virtuellen Konto `NT SERVICE\HellmachineLinkAgent`. Bei einem Dienstfehler startet Windows den Dienst mit dem hinterlegten Recovery-Plan neu. Beim regulären Stopp bricht der Agent die wartende Pipe-Operation kontrolliert ab.
- Die Startmenü-Verknüpfung öffnet den Desktop mit normalen Benutzerrechten. Pro interaktiver Windows-Sitzung läuft eine Instanz. Über das Tray-Menü lässt sich das Fenster öffnen oder die Anwendung beenden.
- Die gemeinsame Autostart-Verknüpfung beginnt bei Anmeldung mit der Prüfung der lokalen Benutzereinstellung. Bei ausgeschaltetem Autostart beendet sich der Desktop vor dem Öffnen von Fenster und Tray. Damit gilt die Auswahl pro Nutzer und die Deinstallation kann den Einstiegspunkt zentral entfernen.
- Ein normal gestarteter Desktop kann Status und Maschinenrichtlinie lesen sowie den eigenen Autostart ändern. Wer die maschinenweite Richtlinie bewusst ändern will, öffnet den Desktop aus erhöhter Windows-PowerShell und beendet vorher die normale Instanz.

## Version, Zustand und Logs

```powershell
$agent = "$env:ProgramFiles\Hellmachine Link\Current\Agent\Hellmachine.Link.Agent.exe"
& $agent --version
& $agent --health --installed
Get-Service HellmachineLinkAgent
```

Der Healthcheck liefert die laufende Version, `WindowsService` und den Zustand der JSON-Konfiguration. Der Agent speichert `machine.json`, `Credentials\` und `Logs\agent.jsonl` unter `%ProgramData%\Hellmachine Link\Agent`. Der Desktop speichert `user.json` und seine Sitzungslogs unter `%LocalAppData%\Hellmachine Link\Desktop`. Das Windows-Anwendungsprotokoll verwendet die Ereignisquelle `Hellmachine.Link.Agent`. [Windows-Dienste mit .NET](https://learn.microsoft.com/dotnet/core/extensions/windows-service)

## Prüfung auf der Hellmachine

Der Windows-Laufzeittest ist ausstehend. Die nachfolgenden Prüfungen sind für die regelmäßigen Testinstallationen vorgesehen.

1. Paket A installieren. Nach einem Neustart in der Ereignisanzeige prüfen, dass der Agent vor dem Start des Desktops gestartet ist. Dienstkonto, Starttyp und Recovery mit `sc.exe qc HellmachineLinkAgent` und `sc.exe qfailure HellmachineLinkAgent` prüfen.
2. Als Standardnutzer den Desktop öffnen. Agentversion und Status sind sichtbar, die Maschinenrichtlinie ist schreibgeschützt. Den Desktop zweimal starten und prüfen, dass in der Sitzung eine Instanz läuft. Fenster ausblenden, aus dem Tray wieder öffnen und beenden.
3. Den Autostart einschalten, ab- und anmelden und den Desktopstart prüfen. Danach den Autostart ausschalten und den Ablauf wiederholen. Den Agenten über die Dienstverwaltung stoppen und starten. Das offene Fenster soll sich nach dem Neustart des Agenten erneut verbinden.
4. Eine erhöhte Desktop-Instanz öffnen, die Maschinenrichtlinie ändern und den Agenten neu starten. Die Einstellung muss wieder geladen werden. Die geschriebene Richtlinie ist ein Konfigurationswert für die spätere Job-Annahme.
5. Mit Testdaten ein ungültiges oder neueres `machine.json` im gestoppten Dienst hinterlegen. Nach dem Start muss der Desktop den Konfigurationsfehler anzeigen. Die ursprüngliche Datei muss vollständig erhalten bleiben. Die vorhandene Konfiguration anschließend wiederherstellen.
6. Paket B mit `Update` installieren. Neue Version, unveränderte Einstellungen, Startmenü, Dienst und Autostart prüfen. `Repair` mit Paket B wiederholen. Ein Rückwechsel mit `Repair` aus Paket A muss dessen Version wieder starten.
7. `Uninstall` ausführen und neu anmelden. Der normale Windows-Desktop startet. Dienst, Startmenü- und Autostart-Verknüpfung sind entfernt. Maschinen- und Benutzerdateien bleiben erhalten.

M1.1 bis M1.3 im normalen Benutzerkontext prüfen.

1. Bei gestopptem Agenten zwischen allen vier Workspaces wechseln. Bestehende Fenster und Alt+Tab prüfen. Ein Profil und einen App-Eintrag hinzufügen, Namen und Reihenfolge ändern, Link neu starten und das Ergebnis prüfen. Im Editor **Standards wiederherstellen** testen. Nach Agent-Neustart muss das Dashboard die Workspace-Meldung bestätigen.
2. Durch Overview, Workspaces, Compute, Network, Power und Settings navigieren. Bei 100 %, 125 % und gemischter DPI die Topbar auf beiden Monitoren prüfen. Randreservierung einschalten, Monitor wechseln, den Monitor trennen und die Topbar ausblenden. Die Work Area soll freigegeben werden. Link neu starten und erkennbare Reservierung und Position erneut prüfen.
3. Lokale EXE, LNK auf dieselbe EXE, registrierte Paket-App-ID und HTTPS-Testziel konfigurieren. Per Klick starten, Fenster minimieren, erneut aus dem Dock fokussieren und mehrere Fenster öffnen. Fehlenden Pfad, gesperrten Fokus und eine App mit eigenem Dialog prüfen. URLs öffnen im Standardbrowser, laufende Tabs werden nicht ermittelt.
4. Cursor vom Dock wegbewegen und den konfigurierten Timeout prüfen. Den unteren Rand berühren und prüfen, dass das aktive Fenster seinen Fokus behält. Dock per Tray öffnen, in Gaming dauerhaft ausblenden und Link und Explorer neu starten. Das Dock bleibt beim Rand verborgen, bis es über Topbar oder Tray ausdrücklich geöffnet wird. Windows-Taskleiste, Explorer und andere Workspace-Apps auf unverändertes Verhalten prüfen.

M1.4 und M2.1 bis M2.3 auf der Hellmachine prüfen.

1. Im CAD-Profil den lokalen EXE-Pfad für Palette CAD und den Ultrawide-Monitor wählen. Explorer und Palette CAD einzeln über das Dock-Kontextmenü **Öffnen und anordnen** aufrufen. Links und rechts müssen die sichtbaren Fensterrahmen 25 und 75 Prozent der jeweiligen Work Area einnehmen. Bereits offene Fenster, mehrere gleichartige Fenster und einen aktiven Dialog prüfen. Fenster danach manuell verschieben, den Workspace wechseln und prüfen, dass die Position erhalten bleibt.
2. Das CAD-Layout mit gemischter DPI, Taskleiste und reservierter Topbar wiederholen. Einen Monitor trennen und den Fallback prüfen. Ein maximiertes Fenster und ein Fenster mit zu großer Mindestgröße müssen an ihrer Stelle bleiben. Bei aktivem FancyZones ein Fenster anschließend manuell neu zuordnen.
3. CPU, RAM und Laufwerkswerte gegen Task-Manager und Explorer vergleichen. Den gemeldeten Takt und die NVIDIA-Werte mit Task-Manager und `nvidia-smi` vergleichen. RTX 5080, mehrere oder fehlende GPUs und die Anzeige fehlender Werte prüfen. Die CPU-Temperatur bleibt mangels zugeordneter Windows-Quelle unbekannt. Power zeigt Uptime und verfügbare Stromversorgungsdaten. [Windows-Performance-Counter](https://learn.microsoft.com/windows/win32/perfctrs/about-performance-counters) · [NVIDIA-CLI](https://docs.nvidia.com/deploy/nvidia-smi/)
4. Im erhöhten Desktop Management- und Serveradapter getrennt zuordnen und Beispielziele aus der eigenen Umgebung eintragen. Im normalen Desktop Linkrate, Traffic, Adressen und Fehlerzähler prüfen. Einen vorhandenen Adapter trennen oder die Auswahl wechseln. Die erste Stichprobe und der Datenverkehr nach einem Zähler-Reset werden als unbekannt angezeigt. Für eine SMB-Freigabe **SMB als Benutzer prüfen** wählen und beide Ergebnisse samt Zeitpunkten vergleichen. Beide Checks verwenden das Windows-Konto und die reguläre Route ihres Prozesses.
5. Den Agenten anhalten und prüfen, dass Overview und Topbar die letzten Werte als veraltet zeigen und der Desktop bedienbar bleibt. Agent wieder starten. **Logs** neu laden, nach Zeit, Komponente und Level filtern und JSON exportieren. Die Datei enthält feste Ereigniscodes, Zeit, Level und Komponente. Eingetragene Adressen, Freigaben, Identitäten und GPU-UUIDs gehören nicht zum Export.
6. Im Leerlauf bei den Standardintervallen den Agent-CPU-Zuwachs und Working Set über 60 Sekunden erfassen. Im Task-Manager zusätzlich `nvidia-smi.exe` während der Stichproben und die Desktop-Last bei offenem und ausgeblendetem Dashboard beobachten. Messwerte und Anzahl der Adapter/GPU im Abnahmeprotokoll festhalten.

```powershell
$first = Get-Process -Name Hellmachine.Link.Agent
$startCpu = $first.CPU
$elapsed = [Diagnostics.Stopwatch]::StartNew()
Start-Sleep -Seconds 60
$last = Get-Process -Id $first.Id
[pscustomobject]@{
    'CPU % des Systems' = [math]::Round(100 * ($last.CPU - $startCpu) / ($elapsed.Elapsed.TotalSeconds * [Environment]::ProcessorCount), 3)
    'Working Set MiB' = [math]::Round($last.WorkingSet64 / 1MB, 1)
}
```

Windows-Laufzeittests für IPC-ACLs, DPAPI, Appbar, CAD-Layout, mehrere Monitore, DPI und native App-Aktivierung stehen aus. Die Messung des Windows-Overheads, der SMB-Test in beiden Kontokontexten und der Sensorvergleich mit der RTX 5080 sind auf der Hellmachine offen.

M3 auf der Hellmachine abnehmen.

1. Link in normaler Sitzung öffnen. **Compute** zeigt Sitzung, zuletzt gesehen, lokale Kapazität und Policy-Grund. Den Desktop für Änderungen bewusst erhöht erneut öffnen. In **Harness und Compute-Policy** den lokalen Mock mit kurzem Heartbeat wählen. **Neue Compute-Jobs zulassen** aktivieren und Development wählen. Fehlen frische Windows-Sitzungs- oder Ressourcendaten, bleibt die Annahme gesperrt. Für einen von der Hardware unabhängigen Mock-Test im Konsolenmodus mit den vorhandenen VS-Code-Profilen starten.
2. Sobald der Mock verbunden ist, einen Chat-Demo-Job einreihen. Bestätigung, Fortschritt und Abschluss beobachten. Einen weiteren Job einreihen, während des Laufs auswählen und kontrolliert abbrechen. Die Anzeige wechselt über **Abbruch angefragt** zu **Abgebrochen**.
3. Während einer Demo **Drain** oder **Wartung** setzen. Der laufende Mock-Job läuft kontrolliert aus. Neue Offerten werden abgelehnt. **Fortsetzen** wählen, danach Gaming aktivieren und eine erneute Offerte prüfen. Mit gesperrtem Bildschirm, kurzer Idle-Zeit, getrenntem Remote-Desktop und unbekannten Sensoren gegentesten.
4. Während einer Demo den Agenten neu starten. Der Journal-Eintrag bleibt mit **Unterbrochen** sichtbar, bis er aus dem begrenzten Verlauf fällt. Der Mock registriert sich erneut und gleicht den Status ab. Node-ID und Einstellungen bleiben gleich.
5. Für DPAPI im Dienstkonto unter **Produktivvertrag ausstehend** eine Test-URL und einen Platzhalter-Token hinterlegen. Prüfen, dass weder Konfigurationsdateien noch Log-Export den Token enthalten. Eine ausgehende Verbindung zu einer kompatiblen Testgegenstelle erst bei ausdrücklicher Auswahl des HTTPS-Entwurfstests prüfen. Der [Vertragsentwurf](HARNESS-DRAFT.md) beschreibt die Grenzen des vorhandenen AI-Harness.

WTS und DPAPI unter dem Windows-Dienstkonto sowie die produktive API-Abstimmung stehen aus.
