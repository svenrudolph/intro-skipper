# Riven-Pfad: STRM-Folgen just in time analysieren (Fork)

Dieser Fork (`svenrudolph/intro-skipper`, Branch `riven`) ergänzt Intro Skipper um einen eigenen
Analysepfad für die `.strm`-Folgen, die Riven anlegt. Eine `.strm`-Datei ist nur ein Link
(`http://riven:8080/api/v1/premiumize-stream/play/<id>?api_key=…`), der per 302 auf das
Premiumize-CDN zeigt. Alles andere am Plugin bleibt Upstream. Auftrag: `docs/specs/strm-riven.md`
(Branch `docs/spec-strm-riven`).

## Ablauf

1. **Auslöser.** Startet eine Folge N (`ISessionManager.PlaybackStart`), kommen N+1 und N+2 in die
   Riven-Warteschlange, auch über die Staffelgrenze (Specials, Staffel 0, zählen nicht). Hat die
   Staffel noch keine bestätigte Referenz und ist N selbst nicht analysiert, kommt N zuerst
   dazu: Die Referenz braucht drei Folgen, und so haben N+1 und N+2 schon nach dem ersten
   Auslöser ihr endgültiges Intro. Manuell:
   `POST /IntroSkipper/Riven/Analyze/{id}?force=false` mit einer Folge, Staffel oder Serie.
   Die geplanten Bibliotheks-Scans lesen `.strm` nie (`BaseItemAnalyzerTask.VerifyQueueAsync`
   überspringt sie).
2. **Warteschlange.** Eine Analyse zur Zeit, ffmpeg mit niedriger Priorität. Vor jeder Analyse
   fragt der Fair-Use-Wächter Premiumize (siehe unten).
3. **Auflösen.** Die STRM-Adresse wird mit `Range: bytes=0-0` angefragt und die Weiterleitung
   von Hand verfolgt. Das kostet 1 Byte und liefert die CDN-Adresse und die Dateigröße
   (`Content-Range`).
4. **Identität.** `sha256(STRM-Adresse ohne Schlüssel)[0..6]:size=<Bytes>` (ohne Größe:
   `:duration=<s>`). Gleiche Identität wie beim letzten Ergebnis: fertig, ohne ffprobe und ohne
   ffmpeg. Liefert Riven ein anderes Release (andere Größe), wird neu analysiert.
5. **Dauer.** Immer per `ffprobe` (format duration, bit_rate) vom Stream. `RunTimeTicks` und
   `IsProbed` spielen keine Rolle. Optional (`RivenWriteRuntime`) wird die Laufzeit in Jellyfin
   zurückgeschrieben, wenn dort keine steht.
6. **Intro mit Staffel-Referenz.** ffmpeg liest den Ton ab 0 s (`-vn`, mono, 11025 Hz) in eine
   temporäre PCM-Datei. Alle 5 s wird der ganze bisherige Anfang neu per Chromaprint
   gerechnet und gegen die Referenz der Staffel geschoben (je Punkt höchstens 10 abweichende
   Bits, Anteil passender Punkte mindestens 0,5). ffmpeg wird beendet, sobald die Titelmusik
   vollständig da ist, 5 s Puffer gelesen sind und keine spätere, überlappende Lage mehr
   besser abschneiden kann. Obergrenze 300 s; bis dahin kein Treffer heißt „kein Intro“.
   Liegen zwei Lagen gleichauf (höchstens 0,05 Unterschied, überlappend), gewinnt die, die das
   Ende der Titelmusik besser trifft, denn dort muss der Sprung landen. Das betrifft Folgen
   mit einer längeren Fassung der Titelmusik, in der ein Teil doppelt läuft (The Office S05E08,
   S05E10, S05E12: ein Block von 11 s wiederholt sich, nachgewiesen über die Selbstähnlichkeit
   des Fingerabdrucks).
7. **Ohne bestätigte Referenz.** Die ersten 300 s werden gelesen und mit allen anderen schon
   gelesenen Folgen der Staffel über den normalen Intro-Skipper-Vergleich
   (`ChromaprintAnalyzer.CompareEpisodes`) abgeglichen. Das Paar mit der längsten gemeinsamen
   Titelmusik liefert die Referenz: aus zwei Folgen vorläufig, ab drei bestätigt. Danach
   bekommt jede dieser Folgen ihr Intro über die Referenz. Grund für die drei: Ist eine der
   ersten beiden Folgen eine Sonderfassung (S05E07 mit S05E08 teilen nur 16 s), wäre die
   Referenz zu kurz und läge bei der Sonderfassung falsch; die dritte Folge korrigiert das.
   Kein Partner: der Fingerabdruck wartet (höchstens 4 je Staffel). Hat die Staffel keine
   Referenz, wird zuerst die bestätigte der Vorstaffel versucht; passt sie, wird sie übernommen.
8. **Abspann** (aus, je Serie einschaltbar über `RivenCreditsSeries`): nur das Ende wird mit
   `-ss` gelesen, über den normalen Keyframe-Analyzer.
9. **Schreiben.** Ergebnisse landen über `IntroSkipperDatabase.ReplaceAutoSegmentsAsync` in der
   Segment-DB und werden wie alle anderen Segmente nach Jellyfin gespiegelt.

Fehler sind nie „kein Intro“: 404 von Riven (nicht im Cache), Netzwerkfehler, Zeitüberschreitung,
ein abgebrochener Stream und ein leerer Fingerabdruck führen zu „erneut versuchen“
(nach `RivenRetryMinutes`, dann doppelt so lang, höchstens 3 Versuche bis zum nächsten Auslöser).
Ein früheres Ergebnis bleibt dabei stehen.

Jede Analyse schreibt eine Zeile ins Log mit Sekunden gelesen, Anteil der Folge und geschätzten
MB (Sekunden mal Bitrate). Adressen erscheinen in Logs, Fehlermeldungen und ffmpeg-Argumenten
nur als `https://host/***`; `api_key`, `token` und Ähnliches werden immer maskiert.
`GET /IntroSkipper/Riven/Status` zeigt Warteschlange, letzten `limit_used` und die letzten 50
Analysen; `GET /IntroSkipper/Riven/Episode/{id}` das gespeicherte Ergebnis einer Folge.

Der Zustand (Ergebnisse, Referenzen, wartende Fingerabdrücke) liegt in
`introskipper-riven.json` im Datenordner des Plugins.

## Einstellungen (Reiter „Riven (STRM)“)

| Einstellung | Standard | Bedeutung |
| --- | --- | --- |
| `RivenEnabled` | aus | Schaltet den ganzen Pfad ein. |
| `RivenLookahead` | 2 | So viele Folgen nach der laufenden werden analysiert. |
| `RivenMaximumReadSeconds` | 300 | Obergrenze für die Intro-Suche mit Referenz. |
| `RivenReferenceWindowSeconds` | 300 | Fenster ohne Referenz (Referenzaufbau). |
| `RivenMatchThreshold` | 0,5 | Anteil passender Referenzpunkte. |
| `RivenMaximumBitDifferences` | 10 | Erlaubte abweichende Bits je Punkt. |
| `RivenStopBufferSeconds` | 5 | So weit wird nach dem Ende der Titelmusik noch gelesen. |
| `RivenPremiumizeApiKey` | leer | Schlüssel nur für `/api/account/info`. Leer schaltet den Wächter ab. Erscheint nie im Support-Bundle. |
| `RivenFairUseThreshold` | 0,5 | Ab diesem `limit_used` pausiert die Analyse. |
| `RivenCreditsSeries` | leer | Serien (Name oder Id, kommagetrennt) mit Abspann-Analyse. |
| `RivenRemoveOtherIntroSegments` | an | Entfernt fremde Intro-Segmente, sobald das eigene in Jellyfin ist. |
| `RivenRetryMinutes` | 60 | Wartezeit nach einem Fehler. |
| `RivenWriteRuntime` | aus | Laufzeit nach Jellyfin zurückschreiben, wenn sie fehlt. |

Der **Fair-Use-Wächter** fragt `limit_used` höchstens einmal pro Stunde ab. Ist der Wert nicht
lesbar (Netz, falscher Schlüssel), pausiert die Analyse und fragt nach 10 Minuten erneut
(lieber warten als das Kontingent ohne Sicht verbrauchen).

## TheIntroDB (R8)

Entscheidung: **TheIntroDB bleibt als Rückfall**, Intro Skipper hat Vorrang.

- Jellyfin zeigt die Segmente aller Provider gleichzeitig an; die Reihenfolge der
  Segment-Provider in den Bibliotheksoptionen entscheidet nichts über Doppelte (geprüft im
  Quelltext von Jellyfin 12.4, `MediaSegmentManager`). Deshalb löscht der Riven-Pfad nach dem
  Spiegeln des eigenen Intros die Intro-Segmente anderer Provider dieser Folge
  (`RivenRemoveOtherIntroSegments`, `ForeignIntroSuppressor`). Ergebnis: pro Folge höchstens
  ein Intro, und zwar das von Intro Skipper.
- Folgen, die noch nicht analysiert sind (vor allem die erste Folge einer neuen Serie), behalten
  das Intro von TheIntroDB.
- Aktualisiert TheIntroDB eine Folge später erneut, kommt sein Intro zurück. Beim nächsten
  Abspielen der Vorgängerfolge wird es wieder entfernt (der Auslöser räumt auch die laufende
  und die nächsten Folgen auf, ohne neu zu lesen). Bei `RefreshAfterDays=30` ist das selten.
- Reihenfolge in den Bibliotheksoptionen der Serien-Bibliothek trotzdem: Intro Skipper vor
  TheIntroDB.
- Danach TheIntroDB `RefreshAfterDays` wieder auf 30 (Übergangslösung setzte 0).
  `EnableAnonymousUsageReporting` bleibt aus.

Rückbau der Übergangslösung (The-Office-Intros, per Skript unter TheIntroDBs Provider-ID in
`MediaSegments` geschrieben): `tools/riven/cleanup_interim_office_segments.py`.

```sh
# Jellyfin stoppen, jellyfin.db sichern, dann:
python3 -I tools/riven/cleanup_interim_office_segments.py jellyfin.db plan.tsv            # Dry-Run
python3 -I tools/riven/cleanup_interim_office_segments.py jellyfin.db plan.tsv --apply    # löschen
```

`plan.tsv` ist die Datei, mit der `apply.py` (homelab `lxcs/media/intro-detect/`) lief. Gelöscht
werden nur Intro-Zeilen von TheIntroDB, deren Start und Ende exakt dem Plan entsprechen, und
standardmäßig nur bei Folgen, die schon ein eigenes Intro von Intro Skipper haben.
`--include-unanalyzed` entfernt auch die übrigen. Die Freigabe trifft Sven.

## Versionen, Releases, Manifest

- GUID und Name bleiben die von Upstream (`c83d86bb-…`, „Intro Skipper“). Jellyfin sieht den
  Fork als neuere Version desselben Plugins; Einstellungen und Datenbank bleiben erhalten.
- Version `12.0.8.N`: Upstream veröffentlicht `12.0.8.0`, der Fork zählt die vierte Stelle hoch.
  Wird zusätzlich das Upstream-Repository in Jellyfin eingetragen, bietet Jellyfin dessen
  nächste Version (z. B. `12.0.9.0`) als Update an und ersetzt den Fork. Deshalb nur das
  Fork-Repository eintragen.
- Release: Actions, Workflow „Riven Release“ (`riven-release.yml`), manuell. Standard ist ein
  Dry-Run (Build, Tests, ZIP und `manifest.json` als Artefakt, nichts veröffentlicht). Ohne
  Dry-Run: GitHub-Release `riven/v12.0.8.N` im Fork und `manifest.json` auf dem Branch
  `manifest`. Keine Signatur, kein Dispatch an Upstream.
- Repository-URL für Jellyfin:
  `https://raw.githubusercontent.com/svenrudolph/intro-skipper/manifest/manifest.json`
- Upstream-Sync: `upstream-sync.yml` hält wöchentlich (montags) einen PR von
  `intro-skipper/intro-skipper:12.0` nach `riven` offen. Der PR kommt direkt aus dem
  Upstream-Branch, folgt ihm also von selbst, und nichts wird gepusht. Gemergt wird nie
  automatisch. Zeitpläne laufen nur auf dem Standard-Branch, deshalb ist `riven`
  Standard-Branch des Forks. Damit der Workflow den PR anlegen darf, muss in den
  Repository-Einstellungen unter Actions, General „Allow GitHub Actions to create and approve
  pull requests“ an sein, oder ein Secret `SYNC_TOKEN` (fein granulierter PAT nur für diesen
  Fork, Pull requests: write) gesetzt sein.
- Upstreams `release.yml` (SignPath, Manifest-Dispatch an `intro-skipper/manifest`) ist im Fork
  gelöscht; `build.yml` erstellt keine Prereleases und schickt nichts an Upstream.

## Berührungspunkte mit Upstream-Dateien

Alles Neue liegt in `IntroSkipper/Riven/`, `Controllers/RivenController.cs`,
`Configuration/PluginConfiguration.Riven.cs`, `web/src/tabs/riven.ts`, `tools/riven/` und
`IntroSkipper.Tests/Riven/`. Geändert wurden nur:

- `PluginServiceRegistrator.cs`: eine Zeile `RivenServices.Register(...)`.
- `Configuration/PluginConfiguration.cs`: `partial`.
- `ScheduledTasks/BaseItemAnalyzerTask.cs`: `.strm` in `VerifyQueueAsync` überspringen.
- `FFmpeg/FFmpegProcessRunner.cs`: Adressen in Debug-Logs maskieren.
- `FFmpeg/FFmpegService.cs`: Pfad-Parameter der Log-Methoden als `MaskedPath` (die
  Abspann-Analyse reicht die CDN-Adresse als Pfad durch).
- `Helper/ConfigurationReport.cs`: API-Schlüssel und Serienliste im Support-Bundle verbergen.
- `web/src/config/schema.ts`, `web/src/main.ts`: Felder und Reiter.
- `IntroSkipper.Tests/Helper/TestConfigHasher.cs`, `TestSeasonReanalysis.cs`: neue Einstellungen
  und STRM-Test.
- `.github/workflows/build.yml`, `test.yml` (Branch `riven`), `release.yml` (gelöscht).

## Messung

Am 2026-12-09 über die echten Riven-Streams (Premiumize-CDN, The Office Staffel 5, Bluray-Pack),
mit dem Analysecode dieses Branches in einem Testlauf außerhalb von Jellyfin (gleiche Klassen,
jellyfin-ffmpeg 8.1.3). Reihenfolge wie beim Abspielen von S05E06: E06, E07, E08, danach E09 bis
E20. Bytes sind am Netzwerkinterface gezählt, inklusive Puffer von ffmpeg und TCP.

| Folge | Ergebnis (s) | Anhang der Spec (s) | Abweichung Start/Ende | Gelesen | Netz |
| --- | --- | --- | --- | --- | --- |
| E06 | 88,1 bis 109,4 | 87,8 bis 110,4 | +0,3 / −1,1 | 300 s (Referenzaufbau) | 172 MB |
| E07 | 60,2 bis 81,5 | 60,1 bis 82,8 | +0,0 / −1,3 | 300 s (Referenzaufbau) | 169 MB |
| E08 | 125,0 bis 146,3 | 125,1 bis 147,8 | −0,2 / −1,6 | 300 s (Referenzaufbau) | 170 MB |
| E09 | 91,2 bis 112,5 | 91,3 bis 113,9 | −0,1 / −1,5 | 121 s von 1312 s | 72 MB |
| E10 | 50,9 bis 72,2 | 39,2 bis 61,9 | +11,7 / +10,3 | 80 s | 55 MB |
| E11 | 62,2 bis 83,5 | 61,9 bis 84,5 | +0,3 / −1,1 | 95 s | 63 MB |
| E12 | 95,5 bis 116,8 | 95,5 bis 118,2 | −0,0 / −1,4 | 126 s | 78 MB |
| E13 | 274,2 bis 295,5 | 275,2 bis 297,8 | −1,0 / −2,4 | 300 s (Doppelfolge, Thema spät) | 186 MB |
| E14 | 100,4 bis 121,7 | 100,5 bis 123,1 | −0,0 / −1,4 | 131 s | 79 MB |
| E15 | 56,7 bis 78,0 | 56,5 bis 79,2 | +0,2 / −1,2 | 91 s | 51 MB |
| E16 | 97,7 bis 119,0 | 97,6 bis 120,3 | +0,1 / −1,3 | 131 s | 83 MB |
| E17 | 82,6 bis 103,9 | 82,6 bis 105,2 | +0,0 / −1,3 | 116 s | 75 MB |
| E18 | 107,6 bis 128,9 | 107,6 bis 130,2 | +0,0 / −1,3 | 141 s | 81 MB |
| E19 | 82,1 bis 103,4 | 82,1 bis 104,7 | +0,1 / −1,3 | 116 s | 66 MB |
| E20 | 87,1 bis 108,4 | 86,8 bis 109,5 | +0,3 / −1,1 | 120 s | 83 MB |

- Mit bestätigter Referenz (E09 bis E20 ohne E13): im Mittel 115 s gelesen, 8,8 % der Folge,
  71 MB statt rund 700 MB für die ganze Datei; 4 bis 5 s Laufzeit je Folge.
- E10: Die Folge spielt die längere Fassung mit doppeltem Block (Titelmusik ab 39,5 s bis
  72,2 s). Der Anhang nimmt die erste Lage, der Riven-Pfad die zweite, weil sie dort endet, wo
  die Titelmusik endet. Gleicher Fall wie E08 und E12, wo der Anhang die zweite Lage nennt.
- Das Ende liegt systematisch gut 1 s vor dem Anhang: Die Referenz ist das, was der normale
  Vergleich (`CompareEpisodes`) als gemeinsam erkennt (21,3 s statt 22,7 s).
- S05E01 (Anhang mit Konfidenz 0,36) ergibt „kein Intro“ (bester Anteil 0,37 bis 0,39).
- Davor lief derselbe Test mit dem ersten Stand (Referenz aus nur zwei Folgen, erste Lage
  gewinnt): Das Paar E07/E08 ergab eine 16-s-Referenz, alle Intros lagen am Ende 5 s zu früh,
  E08 und E12 11 s zu früh. Daraus entstanden die drei Folgen für die Referenz und die
  Bevorzugung des Endes.
- Premiumize `limit_used`: 0,0547 vor allen Messungen (11:07), 0,0568 danach (11:55); gelesen
  wurden in beiden Läufen zusammen 25 Analysen, 3835 s Stream, 2,3 GB.

Ohne Netz deckt `TestRivenStreamIntegration` dasselbe ab: lokaler Server mit 302 und
Range-Anfragen, vier erzeugte Folgen mit Titelmusik, die vierte stoppt nach 65 s von 150 s und
lädt 62 % der Bytes (die kleine Testdatei macht die Socket-Puffer groß im Verhältnis).
