# Spec: Intro Skipper für Rivens STRM-Schattenbibliothek

**Repo:** `svenrudolph/intro-skipper` (Fork von `intro-skipper/intro-skipper`), Arbeitsbranch `riven` (neu, auf Basis von `strm`)
**Betroffene Dateien:** `IntroSkipper/Manager/SeasonResolver.cs`, `IntroSkipper/FFmpeg/FFmpegService.cs`, `IntroSkipper/Analyzers/ChromaprintAnalyzer.cs`, `IntroSkipper/ScheduledTasks/BaseItemAnalyzerTask.cs`, Konfiguration, CI-Workflows
**Deployt:** Intro Skipper ist **nicht** installiert. Segmente liefert heute nur das Plugin TheIntroDB 1.3.1 (Jellyfin 12.4.0 in LXC 202, Container `media-jellyfin-1`).
**Upstream:** Stabil ist `12.0/v12.0.8.0` (`721697ae`, 22.11.2026). STRM-Unterstützung gibt es nur als Draft-PR [#1002](https://github.com/intro-skipper/intro-skipper/pull/1002), Branch `strm` (`b906237d`, 23.11.2026, enthält v12.0.8.0, 38 Dateien, +3030/−1854, Konflikte mit `12.0`). Der Maintainer schreibt, dass STRM offiziell nicht unterstützt wird und der PR nur „loosely maintained“ ist (Issue #594).
**Stand:** 09.12.2026
**Aufwand:** ca. 7 bis 11 Personentage (Pflicht), optional 1 bis 2 Tage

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
- **Premiumize Fair Use:** Streaming verbraucht Fair-Use-Kontingent, auch über `directdl` aus dem globalen Cache (nur der Cloud-Speicher bleibt frei). Analyse liest die Datei wie ein Abspielen, kostet also genauso. ffmpeg kann den Ton nicht ohne das umgebende Video laden (Container ist verschachtelt), es zählt die volle Datenmenge des gelesenen Zeitfensters. Stand 09.12.2026 nach der Vermessung oben (195 Folgen × 8 min, grob 40 bis 50 GB) plus einem Fernsehabend: `limit_used` = 0,055 (`/api/account/info`). Ein getrennter Wert für die Vermessung liegt nicht vor.
- **Wo die Titelmusik liegt** (The Office, 156 Folgen): Ende im Median nach 110 s, bei 90 % vor 152 s, Maximum 298 s. Folgenlänge im Median 1326 s. Intro Skippers Standard liest 25 % der Folge (max. 10 min), hier also rund 330 s, plus ein Abspann-Fenster.
- Übergangslösung bis zu diesem Auftrag (zurückzubauen, siehe R8): The-Office-Intros per Skript direkt in Jellyfins `MediaSegments` geschrieben (unter der Provider-ID von TheIntroDB), dazu TheIntroDB `RefreshAfterDays=0`. Dokumentiert in `sven/homelab`, `lxcs/media/README.md` und `lxcs/media/intro-detect/`.

## 3. Ziel

1. Intro Skipper analysiert Rivens STRM-Folgen über den Riven-Stream, ohne dass die Folge vorher abgespielt worden sein muss. Intro und Abspann sitzen dann für genau den Release, den Riven ausliefert.
2. Analysiert wird nur, was gleich geschaut wird (die nächste Folge), und nur so weit gelesen, bis die Titelmusik gefunden ist. Ziel: im Mittel höchstens rund 10 % der Datenmenge einer Folge zusätzlich, und nur für Folgen, die ohnehin geschaut werden. Die übrige Schattenbibliothek (über 20.000 Folgen) wird nie angefasst.
3. Der Fork lässt sich mit wenig Aufwand mit Upstream abgleichen und wird wie der Riven-Fork über ein eigenes Plugin-Repository installiert.

## 4. Anforderungen

### R1: Fork-Infrastruktur (Pflicht)

- Branch `riven` auf Basis von `origin/strm` (enthält v12.0.8.0). Vorher prüfen: Ist `strm` gegen `12.0` lauffähig (Build, Tests grün)? Falls der Branch unbrauchbar ist, eigene, kleinere Umsetzung auf `12.0/v12.0.8.0` (R2 bis R6 gelten dann genauso). Die Entscheidung mit Begründung im PR festhalten.
- Release-Workflow für den Fork: Build, ZIP mit `IntroSkipper.dll`, GitHub-Release, eigene `manifest.json`. Den Signier-Schritt von Upstream (`signing-policy-slug: release-signing`) entfernen. Versionsschema so wählen, dass Jellyfin Upstream-Releases nicht für neuer hält: entweder die Upstream-Version als Basis mit einem eigenen vierten Feld oder ein eigener Plugin-Name. Wie Jellyfin bei gleicher GUID aus zwei Repositories auswählt, prüfen und dokumentieren.
- Upstream-Sync analog zu `svenrudolph/riven-premiumize` (`.github/workflows/upstream-sync.yml`): regelmäßig `12.0` von Upstream holen und einen PR auf `riven` öffnen, keine automatischen Merges.
- In Forks sind GitHub Actions zunächst deaktiviert. Sie müssen eingeschaltet werden.

### R2: STRM-Ziel auflösen und analysieren (Pflicht)

- Für `.strm`-Folgen die Adresse aus der Datei lesen (oder Jellyfins `IsShortcut`/`ShortcutPath`, falls verlässlich gesetzt) und diese an **alle** ffmpeg-/ffprobe-Aufrufe geben: Chromaprint, Silence, Blackframe, Keyframes. Die Adresse enthält Rivens `api_key`. Sie darf in keinem Log, keiner Fehlermeldung, keinem Cache-Schlüssel und keiner Oberfläche im Klartext erscheinen (maskieren).
- Laufzeit fehlt: per `ffprobe` (format duration) bestimmen und für die Analyse verwenden, statt die Folge über `IsProbed` auszuschließen. Ob sie zusätzlich in Jellyfin zurückgeschrieben wird, entscheidet der Entwickler. Ein Vorteil wäre, dass auch TheIntroDB dann mit Laufzeit anfragt.
- Riven antwortet bei nicht gecachten Releases mit `404` (Einstellung `cache_miss_action: skip`). Das ist kein Analysefehler, sondern „später wieder versuchen“. Gleiches gilt für Netzwerkfehler (DNS, Timeout, abgebrochene Datei) und leere Fingerprints. Eine Folge wird nur dann als „kein Intro“ markiert, wenn der Stream vollständig gelesen wurde.
- Jeder ffmpeg-Aufruf löst bei Riven eine Premiumize-Anfrage aus (Cache-Check plus `directdl`). Scans einer Folge möglichst zusammenlegen oder die aufgelöste CDN-Adresse für die Dauer einer Folge wiederverwenden.

### R3: Identität und Neuanalyse (Pflicht)

- Die Stream-Adresse in der `.strm` bleibt gleich, aber Riven kann einen anderen Release ausliefern (anderer Hash, anderer Schnitt). Die CDN-Adresse ändert sich bei jedem Aufruf (Token). Die Identität einer Analyse darf deshalb nicht an der CDN-Adresse hängen.
- Mindestens: Identität = STRM-Pfad + Dateigröße der Zieldatei (`Content-Length` bzw. ffprobe-Dauer). Ändert sich das, neu analysieren. PR #1002 bringt dafür schon eine Migration mit (`AddShortcutAnalysisIdentity`). Prüfen und verwenden.
- Optional (R9): Riven liefert eine stabile Release-Kennung mit.

### R4: Analyse genau dann, wenn eine Folge drankommt (Pflicht)

- Auslöser ist der Wiedergabestart (Jellyfin-Ereignis `PlaybackStart`): Startet Folge N, werden Folge N+1 und N+2 derselben Serie analysiert (über Staffelgrenzen hinweg, also nach dem Finale die erste Folge der nächsten Staffel). Sie sind damit fertig, lange bevor sie laufen. Zusätzlich manuell pro Folge, Staffel oder Serie auslösbar.
- Keine Analyse im Voraus für die Bibliothek: Die geplanten Aufgaben von Intro Skipper, die ganze Bibliotheken durchgehen, sind für STRM-Folgen aus. Folgen, die schon analysiert sind und deren Identität (R3) gleich geblieben ist, werden übersprungen.
- Höchstens eine Analyse gleichzeitig. Normales Abspielen hat Vorrang (Analyse mit niedriger Priorität, bei Fehlern kein schnelles Wiederholen).

### R5: Lesen bis zur Titelmusik, dann aufhören (Pflicht)

- **Staffel-Referenz:** Die ersten zwei analysierten Folgen einer Staffel werden wie bisher miteinander verglichen (Intro Skippers normales Verfahren), mit begrenztem Fenster (Standard 5 min). Der gefundene Fingerprint der Titelmusik wird pro Staffel gespeichert. Gibt es noch keine Referenz der Staffel, darf die der Vorstaffel probiert werden.
- **Jede weitere Folge:** Ton von Anfang an fortlaufend fingerprinten und gegen die Referenz abgleichen. Sobald die Titelmusik vollständig erkannt ist (plus wenige Sekunden Puffer), ffmpeg beenden. Obergrenze konfigurierbar (Standard 5 min). Wird bis dahin nichts gefunden: Folge als „kein Intro gefunden“ markieren, kein Rückfall auf das große Fenster.
- Ob das als neuer Analysemodus in `ChromaprintAnalyzer` oder als eigener Pfad für STRM-Folgen umgesetzt wird, entscheidet der Entwickler. Die Erkennung muss bei Folgen mit Abweichungen in der Tonspur (anderer Mix, Trefferquote um 0,75 in den Messungen) noch greifen.
- **Abspann:** standardmäßig aus, pro Serie einschaltbar. Eingeschaltet nur das Ende der Datei lesen (per `-ss`).

### R6: Fair-Use-Wächter (Pflicht)

- Vor jeder Analyse `limit_used` über die Premiumize-API (`/api/account/info`) lesen, höchstens einmal pro Stunde, Ergebnis zwischenspeichern. Ab einer einstellbaren Schwelle (Standard 0,5) keine neuen Analysen, bis der Wert wieder darunter liegt. Premiumize-Key aus der Plugin-Konfiguration, nicht im Log.
- Gelesene Datenmenge pro Analyse protokollieren (Bytes oder Sekunden), damit der Verbrauch nachvollziehbar ist.

### R7: Tests (Pflicht)

- Unit-Tests für: STRM-Auflösung (Datei lesen, Maskierung des `api_key`), Laufzeit-Ermittlung ohne `RunTimeTicks`, Fehlerklassen (404, Timeout, leerer Fingerprint → Wiederholung, nicht „kein Intro“), Identitätswechsel → Neuanalyse, Auslöser N+1/N+2 inklusive Staffelwechsel, Abbruch nach erkannter Titelmusik, Obergrenze ohne Treffer, Fair-Use-Schwelle.
- Ein Integrationstest mit einem lokalen HTTP-Server, der wie Riven mit `302` auf eine Fixture-Datei weiterleitet (Range-Unterstützung) und die gelesenen Bytes zählt. Damit belegen, dass nach der Titelmusik abgebrochen wird. Vorhandene Seams in `IntroSkipper.Tests/Support/` nutzen (`FfmpegTestHelpers`, `TempJellyfinDb`). Siehe `AGENTS.md`.

### R8: Ablösung von TheIntroDB und der Übergangslösung (Pflicht)

- Mit dem Entwickler abstimmen und dokumentieren: TheIntroDB als Rückfall behalten (wichtig für die allererste Folge einer neuen Serie, die vor dem Abspielen noch nicht analysiert ist) (Reihenfolge der Segment-Provider in den Bibliotheksoptionen) oder ganz abschalten. Ziel: pro Folge höchstens **ein** Intro-Segment, das von Intro Skipper Vorrang hat.
- Danach TheIntroDB `RefreshAfterDays` wieder auf 30 setzen (falls TheIntroDB bleibt). Die per Skript gesetzten The-Office-Segmente werden durch Intro Skipper ersetzt. Das Aufräumen der alten Einträge läuft per Skript mit Dry-Run als Standard und Löschen erst mit `--apply`. Die Freigabe trifft Sven.

### R9: Release-Kennung von Riven (optional)

- Kleine Erweiterung im Riven-Fork, **ohne** die Premiumize-Logik zu ändern: Der Endpunkt `/play/{id}` setzt beim `302` einen Header mit Infohash und Dateinamen (z.B. `X-Riven-Release`). Alternativ die vorhandene Route `/api/v1/premiumize-stream/info/{item_id}` nutzen. Intro Skipper nimmt diese Kennung als Identität (R3). Damit lässt sich auch die Staffel-Referenz (R5) pro Release statt pro Staffel ablegen.

### R10: Upstream-Beitrag (optional)

- Was allgemein nützlich ist (Fehlerklassen, Maskierung, Laufzeit per ffprobe), als PR zu #1002 anbieten. Erst nach Rücksprache mit Sven.

## 5. Nicht im Umfang

- Änderungen an der Premiumize-Anbindung, an der STRM-Erzeugung oder an der Release-Auswahl in Riven (Ausnahme: optionaler Header in R9).
- Umstellung der Jellyfin-Bibliothek auf Rivens VFS statt STRM.
- Analyse der gesamten Schattenbibliothek oder von Serien, die niemand schaut.

## 6. Akzeptanzkriterien

1. Der Fork baut in GitHub Actions. Ein Release erzeugt ZIP und `manifest.json`. Das Repository lässt sich in Jellyfin 12.4 hinzufügen und das Plugin von dort installieren.
2. Start von The Office S05E06 führt dazu, dass S05E07 und S05E08 (Laufzeit vorher leer) innerhalb von 2 Minuten Intro-Segmente haben: S05E07 bei 60 bis 83 s, S05E08 bei 125 bis 148 s (je ±2 s). Für mindestens 20 Folgen (manuell ausgelöst) stimmen die Werte mit dem Anhang überein, Abweichung höchstens 2 s.
3. Mit vorhandener Staffel-Referenz liest die Analyse einer Folge höchstens bis Ende der Titelmusik plus 15 s (Protokoll aus R6). Über 20 Folgen im Mittel höchstens 15 % der Folgenlänge.
4. Nach einem Fernsehabend (Analyse-Läufe sichtbar im Log) wurden nur die Folgen N+1 und N+2 der geschauten Serie analysiert, keine anderen.
5. Bei `limit_used` über der Schwelle startet keine Analyse (per Konfiguration mit niedriger Schwelle prüfen).
6. Ein simulierter Fehler (Riven antwortet 404 oder Verbindungsabbruch) führt zur Wiederholung, nicht zu „kein Intro“.
7. In Jellyfin- und Plugin-Logs taucht kein `api_key` im Klartext auf (`grep` über die Logs eines Analyse-Laufs).
8. Pro Folge gibt es höchstens ein Intro-Segment (Abfrage `/MediaSegments/{itemId}` für 20 Stichproben).
9. Die Wiedergabe läuft während einer Analyse ruckelfrei (manuelle Probe am LG-Fernseher).
10. `limit_used` vor und nach der Analyse einer ganzen Staffel (manuell ausgelöst) wird im PR festgehalten.
11. Alle neuen Tests laufen grün, die bestehenden bleiben grün (`dotnet test`).

## 7. Aufwand

| Teil | Schätzung |
|---|---|
| R1 Fork, Release-Workflow, Manifest, Upstream-Sync | 1 bis 1,5 Tage |
| R2 STRM auflösen, Laufzeit, Fehlerklassen, sparsame Scans (inkl. Bewertung von `strm`) | 2 bis 3 Tage |
| R3 Identität und Neuanalyse | 0,5 bis 1 Tag |
| R4 Auslöser bei Wiedergabestart (N+1, N+2) | 0,5 bis 1 Tag |
| R5 Staffel-Referenz, Lesen bis zur Titelmusik mit Abbruch | 1,5 bis 2,5 Tage |
| R6 Fair-Use-Wächter, Verbrauchsprotokoll | 0,5 Tage |
| R7 Tests (über R2 bis R6 hinaus) | 0,5 bis 1 Tag |
| R8 TheIntroDB-Abstimmung, Rückbau Übergangslösung | 0,5 Tage |
| Deploy und Verifikation | 0,5 Tage |
| **Summe** | **ca. 7 bis 11 Tage** |
| R9 Riven-Header (optional) | 0,5 bis 1 Tag |
| R10 Upstream-Beitrag (optional) | 0,5 bis 1 Tag |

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
