# Spec: Intro Skipper für Rivens STRM-Schattenbibliothek

**Repo:** `svenrudolph/intro-skipper` (Fork von `intro-skipper/intro-skipper`), Arbeitsbranch `riven` (neu, auf Basis von `strm`)
**Betroffene Dateien:** `IntroSkipper/Manager/SeasonResolver.cs`, `IntroSkipper/FFmpeg/FFmpegService.cs`, `IntroSkipper/Analyzers/ChromaprintAnalyzer.cs`, `IntroSkipper/ScheduledTasks/BaseItemAnalyzerTask.cs`, Konfiguration, CI-Workflows
**Deployt:** Intro Skipper ist **nicht** installiert. Segmente liefert heute nur das Plugin TheIntroDB 1.3.1 (Jellyfin 12.4.0 in LXC 202, Container `media-jellyfin-1`).
**Upstream:** Stabil ist `12.0/v12.0.8.0` (`721697ae`, 22.11.2026). STRM-Unterstützung gibt es nur als Draft-PR [#1002](https://github.com/intro-skipper/intro-skipper/pull/1002), Branch `strm` (`b906237d`, 23.11.2026, enthält v12.0.8.0, 38 Dateien, +3030/−1854, Konflikte mit `12.0`). Der Maintainer schreibt, dass STRM offiziell nicht unterstützt wird und der PR nur „loosely maintained“ ist (Issue #594).
**Stand:** 09.12.2026
**Aufwand:** ca. 5 bis 9 Personentage (Pflicht), optional 1 bis 2 Tage

---

## 1. Problem

Jellyfin bekommt von Riven nur `.strm`-Dateien. Jede enthält eine Adresse auf Rivens Stream-Endpunkt, zum Beispiel:

```
http://riven:8080/api/v1/premiumize-stream/play/468?api_key=***
```

Riven sucht beim Aufruf einen gecachten Release bei Premiumize (`/transfer/directdl`, ohne Cloud-Speicher) und antwortet mit `302` auf die CDN-Adresse. So soll es bleiben: An der Premiumize-Anbindung wird nichts geändert.

Intro Skipper (stabile Version) kann diese Folgen aus zwei Gründen nicht analysieren:

**a) Folgen ohne Laufzeit werden gar nicht erst eingeplant.** Jellyfin kennt die Laufzeit einer STRM-Folge erst, nachdem sie einmal abgespielt wurde.

```csharp
// IntroSkipper/Manager/SeasonResolver.cs:358 (v12.0.8.0)
internal static bool IsProbed(BaseItem item) => item.RunTimeTicks is > 0;
```

```csharp
// SeasonResolver.cs:320-323: nur "probed" Folgen zählen für die Staffel
.Where(episode => !episode.IsVirtualItem && episode.SeasonId != Guid.Empty && episode.ParentIndexNumber is not null
    && !string.IsNullOrEmpty(episode.Path) && IsProbed(episode))
```

**b) ffmpeg bekommt den Pfad der Textdatei statt der Stream-Adresse.** `QueuedEpisode.Path` ist `episode.Path` (SeasonResolver.cs:495), also `/strm-library/.../S05E08.strm`. Alle Scans übergeben das an ffmpeg:

```csharp
// IntroSkipper/FFmpeg/FFmpegService.cs:220 (Silence), :252 (Blackframes), analog Chromaprint/Keyframes
"-i", episode.Path,
```

ffmpeg liest dann eine Zeile Text und liefert 0 Fingerprint-Punkte (genau so in Issue #594 und PR #624 gemeldet: „Chromaprint returned 0 points“).

## 2. Belege aus dem Betrieb (09.12.2026)

- Bibliothek „Serien“: **20.755 Folgen in 315 Serien, alle als `.strm`**. **20.674 davon (99,6 %) haben keine Laufzeit** (`RunTimeTicks` 0 oder leer). Würden also von Intro Skipper übergangen.
- Segmente kommen heute von TheIntroDB (Community-Zeiten für die TV-Fassung). 11.449 Folgen haben ein Intro-Segment. Riven zieht aber oft Bluray-Packs mit anderem Schnitt, dann sitzt „Intro überspringen“ falsch.
- Stichprobe The Office (Bluray-Pack, 195 Folgen): Die Titelmusik wurde per Chromaprint über den Riven-Stream gesucht. Bei 156 Folgen eindeutig. **TheIntroDB lag dort bei 75 von 128 prüfbaren Folgen daneben, für 28 hatte es keine Daten.** Beispiel S05E08 „Frame Toby“: TheIntroDB 1:02 bis 1:23, tatsächlich 2:05 bis 2:28 (vom Zuschauer bestätigt).
- Machbarkeit über den Riven-Stream ist belegt:
  - Die ersten 8 Minuten Ton einer Folge als Chromaprint dauern rund 8 Sekunden.
  - Ein Sprung an den Abspann (`-ss 1100`, 200 s) dauert 4 Sekunden. HTTP-Range funktioniert über das CDN.
  - Ein Durchlauf über alle 195 Folgen hat am 09.12. keine Probleme bei Premiumize verursacht. Ein einzelner DNS-Aussetzer zum CDN führte zu einer leeren Datei. Das muss als Fehler erkannt und später wiederholt werden, statt als „kein Intro“ zu zählen.
- Übergangslösung bis zu diesem Auftrag (zurückzubauen, siehe R6): The-Office-Intros per Skript direkt in Jellyfins `MediaSegments` geschrieben (unter der Provider-ID von TheIntroDB), dazu TheIntroDB `RefreshAfterDays=0`. Dokumentiert in `sven/homelab`, `lxcs/media/README.md` und `lxcs/media/intro-detect/`.

## 3. Ziel

1. Intro Skipper analysiert Rivens STRM-Folgen über den Riven-Stream, ohne dass die Folge vorher abgespielt worden sein muss. Intro und Abspann sitzen dann für genau den Release, den Riven ausliefert.
2. Die Analyse belastet Premiumize nur für Serien, die tatsächlich geschaut werden, nicht für die ganze Schattenbibliothek mit über 20.000 Folgen.
3. Der Fork lässt sich mit wenig Aufwand mit Upstream abgleichen und wird wie der Riven-Fork über ein eigenes Plugin-Repository installiert.

## 4. Anforderungen

### R1: Fork-Infrastruktur (Pflicht)

- Branch `riven` auf Basis von `origin/strm` (enthält v12.0.8.0). Vorher prüfen: Ist `strm` gegen `12.0` lauffähig (Build, Tests grün)? Falls der Branch unbrauchbar ist, eigene, kleinere Umsetzung auf `12.0/v12.0.8.0` (R2 bis R4 gelten dann genauso). Die Entscheidung mit Begründung im PR festhalten.
- Release-Workflow für den Fork: Build, ZIP mit `IntroSkipper.dll`, GitHub-Release, eigene `manifest.json`. Den Signier-Schritt von Upstream (`signing-policy-slug: release-signing`) entfernen. Versionsschema so wählen, dass Jellyfin Upstream-Releases nicht für neuer hält: entweder die Upstream-Version als Basis mit einem eigenen vierten Feld oder ein eigener Plugin-Name. Wie Jellyfin bei gleicher GUID aus zwei Repositories auswählt, prüfen und dokumentieren.
- Upstream-Sync analog zu `svenrudolph/riven-premiumize` (`.github/workflows/upstream-sync.yml`): regelmäßig `12.0` von Upstream holen und einen PR auf `riven` öffnen, keine automatischen Merges.
- In Forks sind GitHub Actions zunächst deaktiviert. Sie müssen eingeschaltet werden.

### R2: STRM-Ziel auflösen und analysieren (Pflicht)

- Für `.strm`-Folgen die Adresse aus der Datei lesen (oder Jellyfins `IsShortcut`/`ShortcutPath`, falls verlässlich gesetzt) und diese an **alle** ffmpeg-/ffprobe-Aufrufe geben: Chromaprint, Silence, Blackframe, Keyframes. Die Adresse enthält Rivens `api_key`. Sie darf in keinem Log, keiner Fehlermeldung, keinem Cache-Schlüssel und keiner Oberfläche im Klartext erscheinen (maskieren).
- Laufzeit fehlt: per `ffprobe` (format duration) bestimmen und für die Analyse verwenden, statt die Folge über `IsProbed` auszuschließen. Ob sie zusätzlich in Jellyfin zurückgeschrieben wird, entscheidet der Entwickler. Ein Vorteil wäre, dass auch TheIntroDB dann mit Laufzeit anfragt.
- Riven antwortet bei nicht gecachten Releases mit `404` (Einstellung `cache_miss_action: skip`). Das ist kein Analysefehler, sondern „später wieder versuchen“. Gleiches gilt für Netzwerkfehler (DNS, Timeout, abgebrochene Datei) und leere Fingerprints. Eine Folge wird nur dann als „kein Intro“ markiert, wenn der Stream vollständig gelesen wurde.
- Analyse sparsam: nur die nötigen Fenster lesen (Anfang laut `AnalysisPercent`/`AnalysisLengthLimit`, Abspann per `-ss`). Jeder ffmpeg-Aufruf löst bei Riven eine Premiumize-Anfrage aus (Cache-Check plus `directdl`). Scans einer Folge möglichst zusammenlegen oder die aufgelöste CDN-Adresse für die Dauer einer Folge wiederverwenden.

### R3: Identität und Neuanalyse (Pflicht)

- Die Stream-Adresse in der `.strm` bleibt gleich, aber Riven kann einen anderen Release ausliefern (anderer Hash, anderer Schnitt). Die CDN-Adresse ändert sich bei jedem Aufruf (Token). Die Identität einer Analyse darf deshalb nicht an der CDN-Adresse hängen.
- Mindestens: Identität = STRM-Pfad + Dateigröße der Zieldatei (`Content-Length` bzw. ffprobe-Dauer). Ändert sich das, neu analysieren. PR #1002 bringt dafür schon eine Migration mit (`AddShortcutAnalysisIdentity`). Prüfen und verwenden.
- Optional (R7): Riven liefert eine stabile Release-Kennung mit.

### R4: Nur aktive Serien, gedrosselt (Pflicht)

- Analyse nur für Serien, bei denen in den letzten N Tagen (Standard 30) eine Folge angefangen oder geschaut wurde (Jellyfin-Nutzerdaten: „Weiterschauen“/„Als Nächstes“). Pro solcher Serie die aktuelle und die nächste Staffel. Zusätzlich manuell per Serie auslösbar.
- Drosselung: höchstens eine Analyse gleichzeitig, eine konfigurierbare Obergrenze pro Stunde (Standard z.B. 60 Folgen), Pause bei aktiver Wiedergabe optional.
- Neue Folgen einer aktiven Serie werden analysiert, sobald Riven sie anlegt.

### R5: Tests (Pflicht)

- Unit-Tests für: STRM-Auflösung (Datei lesen, Maskierung des `api_key`), Laufzeit-Ermittlung ohne `RunTimeTicks`, Fehlerklassen (404, Timeout, leerer Fingerprint → Wiederholung, nicht „kein Intro“), Identitätswechsel → Neuanalyse, Auswahl aktiver Serien.
- Ein Integrationstest mit einem lokalen HTTP-Server, der wie Riven mit `302` auf eine Fixture-Datei weiterleitet (Range-Unterstützung). Vorhandene Seams in `IntroSkipper.Tests/Support/` nutzen (`FfmpegTestHelpers`, `TempJellyfinDb`). Siehe `AGENTS.md`.

### R6: Ablösung von TheIntroDB und der Übergangslösung (Pflicht)

- Mit dem Entwickler abstimmen und dokumentieren: TheIntroDB als Rückfall behalten (Reihenfolge der Segment-Provider in den Bibliotheksoptionen) oder ganz abschalten. Ziel: pro Folge höchstens **ein** Intro-Segment, das von Intro Skipper Vorrang hat.
- Danach TheIntroDB `RefreshAfterDays` wieder auf 30 setzen (falls TheIntroDB bleibt). Die per Skript gesetzten The-Office-Segmente werden durch Intro Skipper ersetzt. Das Aufräumen der alten Einträge läuft per Skript mit Dry-Run als Standard und Löschen erst mit `--apply`. Die Freigabe trifft Sven.

### R7: Release-Kennung von Riven (optional)

- Kleine Erweiterung im Riven-Fork, **ohne** die Premiumize-Logik zu ändern: Der Endpunkt `/play/{id}` setzt beim `302` einen Header mit Infohash und Dateinamen (z.B. `X-Riven-Release`). Alternativ die vorhandene Route `/api/v1/premiumize-stream/info/{item_id}` nutzen. Intro Skipper nimmt diese Kennung als Identität (R3).

### R8: Upstream-Beitrag (optional)

- Was allgemein nützlich ist (Fehlerklassen, Maskierung, Laufzeit per ffprobe), als PR zu #1002 anbieten. Erst nach Rücksprache mit Sven.

## 5. Nicht im Umfang

- Änderungen an der Premiumize-Anbindung, an der STRM-Erzeugung oder an der Release-Auswahl in Riven (Ausnahme: optionaler Header in R7).
- Umstellung der Jellyfin-Bibliothek auf Rivens VFS statt STRM.
- Analyse der gesamten Schattenbibliothek.

## 6. Akzeptanzkriterien

1. Der Fork baut in GitHub Actions. Ein Release erzeugt ZIP und `manifest.json`. Das Repository lässt sich in Jellyfin 12.4 hinzufügen und das Plugin von dort installieren.
2. The Office S05E08 (noch nicht neu abgespielt, Laufzeit vorher leer) bekommt ohne Wiedergabe ein Intro-Segment bei 125 bis 148 s (±2 s), S05E07 bei 60 bis 83 s (±2 s). Die Werte aus der Übergangslösung (Anhang) dienen als Referenz für mindestens 20 Folgen, Abweichung höchstens 2 s.
3. Eine neu angefangene Serie, die bisher keine Segmente hat, ist innerhalb eines Tages für die laufende Staffel analysiert. Serien ohne Wiedergabe in den letzten 30 Tagen werden nicht angefasst (Log oder Statistik als Beleg).
4. Ein simulierter Fehler (Riven antwortet 404 oder Verbindungsabbruch) führt zur Wiederholung, nicht zu „kein Intro“.
5. In Jellyfin- und Plugin-Logs taucht kein `api_key` im Klartext auf (`grep` über die Logs eines Analyse-Laufs).
6. Pro Folge gibt es höchstens ein Intro-Segment (Abfrage `/MediaSegments/{itemId}` für 20 Stichproben).
7. Die Wiedergabe läuft während einer Analyse ruckelfrei (manuelle Probe am LG-Fernseher).
8. Alle neuen Tests laufen grün, die bestehenden bleiben grün (`dotnet test`).

## 7. Aufwand

| Teil | Schätzung |
|---|---|
| R1 Fork, Release-Workflow, Manifest, Upstream-Sync | 1 bis 1,5 Tage |
| R2 STRM auflösen, Laufzeit, Fehlerklassen, sparsame Scans (inkl. Bewertung von `strm`) | 2 bis 3 Tage |
| R3 Identität und Neuanalyse | 0,5 bis 1 Tag |
| R4 aktive Serien, Drosselung | 1 bis 1,5 Tage |
| R5 Tests (über R2 bis R4 hinaus) | 0,5 bis 1 Tag |
| R6 TheIntroDB-Abstimmung, Rückbau Übergangslösung | 0,5 Tage |
| Deploy und Verifikation | 0,5 Tage |
| **Summe** | **ca. 5 bis 9 Tage** |
| R7 Riven-Header (optional) | 0,5 bis 1 Tag |
| R8 Upstream-Beitrag (optional) | 0,5 bis 1 Tag |

Wenn sich `strm` als unbrauchbar erweist und eine eigene Umsetzung nötig ist, eher am oberen Ende.

## 8. Deployment-Hinweise

- Build: GitHub Actions im Fork (Actions müssen dort erst eingeschaltet werden). Tests brauchen `jellyfin-ffmpeg8` 8.1.3 (siehe `AGENTS.md`).
- Rollout: Plugins sind in Jellyfin App-State, nicht im Homelab-Repo. Plugin-Repository in Jellyfin hinzufügen (*Dashboard → Plugins → Repositories*), installieren, Jellyfin neu starten. Konfiguration und Vorgehen in `sven/homelab`, `lxcs/media/README.md` (Abschnitt „Intro-Überspringen“) per PR dokumentieren.
- Vor der Installation ein Backup von `/opt/media/jellyfin-config/data/jellyfin.db` und `plugins/` anlegen (LXC 202, Jellyfin vorher stoppen).
- Fallstricke:
  - ffmpeg läuft im Jellyfin-Container und erreicht Riven als `riven:8080` (Docker-Netz).
  - DNS-Aussetzer zum CDN kommen vor (`3-cdn2-ovh-fra.energycdn.com`). Siehe auch die Notiz zu DNS in Docker in `lxcs/media/README.md`.
  - TheIntroDB-Nutzungsstatistik (`EnableAnonymousUsageReporting`) bleibt aus, sonst greift die DNS-Ratenbegrenzung von AdGuard für LXC 202.
  - Riven-API-Key nur aus `secrets/media/main.env` (sops), nie in Konfiguration oder Logs.

## Anhang: Referenzwerte aus der Übergangslösung (Chromaprint, 09.12.2026)

Intro-Start und -Ende in Sekunden, Trefferquote gegen die Staffel-Referenz. Vollständige Liste (195 Folgen) in `sven/homelab`, `lxcs/media/intro-detect/the-office-intros-2026-12-09.tsv` (PR #544), erzeugt mit `detect.py` im selben Ordner. Auszug:

| Folge | Start | Ende | Trefferquote |
|---|---|---|---|
| S02E03 | 49,1 | 82,7 | 0,97 |
| S02E12 | 166,9 | 200,5 | 0,96 |
| S03E07 | 45,8 | 80,2 | 1,00 |
| S04E10 | 95,6 | 129,4 | 1,00 |
| S05E02 | 64,8 | 87,4 | 1,00 |
| S05E07 | 60,1 | 82,8 | 0,99 |
| S05E08 | 125,1 | 147,8 | 0,73 |
| S06E03 | 140,2 | 161,1 | 1,00 |
| S07E03 | 115,9 | 136,6 | 1,00 |
| S08E03 | 106,6 | 128,4 | 1,00 |
| S09E07 | 96,5 | 109,6 | 1,00 |
