# Hellmachine Link · Harness-Vertragsentwurf v1

Der lokale AI-Harness-Stand `182cc35` wurde anhand von `apps/backend/src/http/router.ts`, `modules/compute/router.ts`, `modules/compute/monitor.ts` und `modules/inference/router.ts` geprüft. Die Compute-Registry wird über Benutzeranmeldung und Administratorrolle verwaltet. Das Backend fragt dort Ollama und den NVIDIA-Exporter ab. Inference-Jobs gehören zu Benutzersitzungen und werden im Harness-Worker verarbeitet. Für einen ausgehend verbundenen Hellmachine-Agenten mit Maschinen-Token gibt es in diesem Stand keine Registrierungs-, Heartbeat- oder Lease-Schnittstelle. Der Produktivvertrag bleibt bis zur Abstimmung und Freigabe offen.

## Modi und Enrollment

| Modus | Verhalten |
| --- | --- |
| Aus | Lokale Bedienung und Telemetrie. |
| Lokaler Mock | Registrierung und Heartbeats im Agent-Prozess. Demo-Aufträge mit simulierten Adaptern. |
| Produktivvertrag ausstehend | Basis-URL und Token für die spätere Abstimmung lokal vorbereiten. |
| HTTPS-Entwurfstest | Nach ausdrücklicher Auswahl eine separat bereitgestellte, mit diesem Entwurf kompatible Testgegenstelle kontaktieren. Auftragsausführung bleibt im lokalen Mock. |

Über **Settings → Harness und Compute-Policy** lassen sich Modus, HTTPS-Basis-URL und Intervall als erhöhter Benutzer setzen. Die Basis-URL kann ein Präfix enthalten. Zugangsdaten, Query und Fragment gehören nicht in die URL. Den Token im Passwortfeld hinterlegen. Der Agent speichert ihn per Windows-DPAPI im Dienstkonto und bindet ihn an die normalisierte Basis-URL. Die stabile, zufällige Node-ID liegt im geschützten Agent-Datenordner. Der Modus **Aus** ist voreingestellt. Die Dashboard-Verbindungsanzeige unterscheidet Registrierung, Abgleich, Verbindung, Offline, fehlenden oder ungültigen Token, inkompatiblen Vertrag, TLS-Fehler und Wartezeit.

## Entwurfs-Endpunkte

Die Pfade sind ausschließlich Entwurfsnamen für eine separate Testgegenstelle. Der Client verwendet ausgehendes HTTPS mit einem Node-Bearer-Token, Standard-Zertifikatsprüfung, ohne Redirects und ohne Browser-Sitzung. Der Client setzt fünf Sekunden Deadline pro Austausch und 24 KiB je JSON-Nachricht. Erfolgreiche Heartbeats erfolgen frühestens im konfigurierten Intervall von 5 bis 120 Sekunden mit Jitter. Bei Ausfall beginnt der Abgleich erneut mit Registrierung. Lokaler Backoff steigt auf höchstens fünf Minuten. Ein längeres `Retry-After` gilt bis zu einem Tag. Der Dienst verarbeitet jeweils einen Austausch und verwendet den zuletzt verfügbaren Zustand.

| Aufruf relativ zur Basis-URL | Request | Antwort |
| --- | --- | --- |
| `POST link-draft/v1/register` | `version`, `nodeId`, `agentVersion`, `simulatedJobs`, `services`, `capacity` | `version`, `nodeId`, `enrollmentId` |
| `POST link-draft/v1/heartbeat` | `version`, `nodeId`, `enrollmentId`, `capacity`, `policy`, `presence`, `jobs`, `lastAnswer` | `version`, `nodeId`, `enrollmentId`, `reconciled`, `directive` |

Version ist die Zahl 1. IDs sind UUIDs. Die Testgegenstelle muss den Token der Node zuordnen und die Enrollment-ID für Statusabgleich und Heartbeat prüfen. Die Vertragsantwort muss zur registrierten Node und zum Enrollment passen. HTTP 401/403 meldet fehlende Berechtigung, HTTP 404/426 einen inkompatiblen Vertrag. HTTP 429/503 kann `Retry-After` liefern.

`capacity` enthält normalisierte CPU-/GPU-Headroom-Werte in Prozent und freien RAM/VRAM in MiB oder `null`. `policy` enthält Disposition, festen Reason-Code, erlaubte Job-Klassen, Reserven und Parallelitätsgrenze. `presence` ist ein Enum. Der HTTPS-Test sendet keine Benutzer-, Workspace- oder Prozessnamen, Netzadressen, GPU-UUIDs, Dateipfade, Eingaben oder Hostinventare. Mock-Aufträge bleiben lokal. Im HTTPS-Entwurfstest sind die angebotenen Dienste und aktiven Aufträge leer. Eine trotzdem eingegangene Offerte wird abgelehnt.

## Policy und Demo-Vertrag

CAD erlaubt Chat und Embeddings mit Reserven. Office und Development unterstützen auch Bild- und Transcode-Demos mit lokalen Reserven. Gaming sperrt neue Jobs. Jede Workspace-ID oder referenzierte Policy-ID kann in den maschinenweiten Einstellungen bearbeitet werden. Prozesszuordnungen vergleichen ausschließlich lokale Prozessnamen und Sitzung. Der Desktop erneuert seinen Workspace-Hinweis über die authentifizierte lokale Pipe. Der Agent ordnet ihn der Sitzung des Pipe-Clients zu. Win32 WTS liefert Anmelde-, Sperr- und Idle-Status. Bei fehlenden Berechtigungen oder mehreren Sitzungen bleibt der Zustand konservativ.

Unbeaufsichtigte Freigabe ist optional. Sie erfordert eine bestätigte Abmeldung oder eine gesperrte Sitzung mit gemessener Idle-Zeit oberhalb der Schwelle, frische Ressourcen und abgeglichene Aufträge. Ein gesperrter Bildschirm allein reicht dafür nicht aus. Drain, Wartung, Nicht stören und manuelle Sperre betreffen neue Aufträge. Der eingeschränkte Override erhöht Mindestreserven und senkt die Parallelität. Die maschinenweite Freigabe, Gaming, Prozesse und fehlende Sicherheitsdaten bleiben auch beim Override wirksam.

Eine Offer-Direktive enthält `kind: "offer"`, `offer` und `cancel: null`. Die Offer enthält `version`, `jobId`, `leaseId`, `service`, `kind`, `resources`, `leaseUntilUtc` und `timeoutSeconds`. Erlaubte Kombinationen sind Ollama mit Chat/Embedding, ComfyUI mit Image sowie Tdarr mit Transcode. Ressourcen sind fest typisiert. Eine Cancel-Direktive enthält `kind: "cancel"`, `offer: null` und `cancel` mit `jobId` und `leaseId`. Das Protokoll kennt weder Shell-Kommandos noch Dateiziele, Prompts oder frei ausführbare Argumente. Der lokale Mock produziert Fortschritt und einen Ergebnisstatus ohne Kundendaten.

Neue Jobs erfordern eine bestätigte Verbindung, einen Abgleich, eine Lease von höchstens fünf Minuten, passende Ressourcen und die unmittelbar erneut geprüfte lokale Policy. Der Agent bestätigt erst nach atomarer Speicherung. Gleiche Job- und Lease-IDs mit unverändertem Inhalt liefern den gespeicherten Zustand zurück. Wiederverwendete IDs mit anderer Lease oder Änderung werden abgelehnt. Das begrenzte Journal hält Replay-Daten 24 Stunden. Nicht abgeschlossene Mock-Jobs werden nach Agent-Neustart als unterbrochen angezeigt. Der Agent führt sie nicht erneut aus. Ein beschädigtes Journal sperrt die Annahme. Der Abbruch passiert an der nächsten Mock-Fortschrittsgrenze.

Die lokalen Smoke-Tests verwenden ausschließlich Mock, Loopback und einen simulierten HTTPS-Handler. Geräte-Policy, Windows-Dienstkonto und produktive API-Kompatibilität bleiben Gegenstand der Abnahme. [M3.1](https://github.com/SchreinereiWiest/Hellmachine-Link/issues/12) · [M3.2](https://github.com/SchreinereiWiest/Hellmachine-Link/issues/13) · [M3.3](https://github.com/SchreinereiWiest/Hellmachine-Link/issues/14)
