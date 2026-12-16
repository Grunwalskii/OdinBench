# OdinBench

Windows-App für GameNative auf dem Odin. Sie erfasst Bildzeiten und Sensoren. Fehlen Bildzeiten, läuft die Sensoraufzeichnung weiter. Auswertung und Dateien bleiben auf dem PC. FPS und Sensoren benötigen kein Root. Optional liest OdinBench über den bereits eingerichteten OdinRoot-Helfer einmal die aktive Konfiguration und während der Messung den NeuralScale-Status. Kein Upload, keine Änderung von Spieleinstellungen.

## Optionale Gerätebindung

Die normale FPS- und Sensormessung funktioniert ohne Gerätebindung. Für die optionalen gerätespezifischen Funktionen (Container, NeuralScale, Tiefenanalyse) die USB-Seriennummer aus `adb devices` als einzige Zeile in `odin-device.local.txt` **neben der EXE** speichern. Bei lokaler Entwicklung kann die Datei in `App/` liegen: Der Build kopiert sie ins Ausgabeverzeichnis, `dotnet publish` veröffentlicht sie nicht. Ohne gültige Zuordnung bleiben diese Funktionen aus. Seriennummern, Messläufe und Snapshots nicht öffentlich teilen.

Der optionale externe OdinRoot-Helfer ist nicht Bestandteil dieses Repositorys. Nur vertrauenswürdige lokale Installationen verwenden. Für die Standardmessung ist er nicht erforderlich.

## Messen

1. Windows mit .NET 8 Desktop Runtime und `adb.exe` aus den Android Platform-Tools im `PATH` verwenden. Genau einen Odin per USB verbinden, USB-Debugging autorisieren und das Spiel in GameNative im Vordergrund lassen.
2. `OdinBench.exe` öffnen. Für eine laufende Aufnahme **Start** drücken. Beim Öffnen fragt die App das Gerät nicht ab. Den erkannten Spielnamen und die PID prüfen. Die Statuszeile nennt die aktuelle Datenquelle.
3. **Stopp** drücken. OdinBench speichert automatisch. Jeder Lauf erhält einen neuen Ordner in `Dokumente\OdinBench\Runs` (Windows-Dokumente, UTC-Zeit und eindeutige ID). Bei Abbruch bleiben bereits geschriebene Daten erhalten. Nach einem Spiel- oder Layerwechsel neu starten.

## Snapshot · 1 s

**Snapshot · 1 s** in der Kopfzeile misst einmalig die tatsächlich angezeigten FPS und die Systemauslastung von CPU und GPU über eine Sekunde. Das geht vor, während und nach einer Aufnahme. Nur ein Klick löst die Messung aus, nie Start, Stopp, ein Spielwechsel oder ein Timer. Der Knopf bleibt bis zum Abschluss gesperrt. Die Erkennung von Spiel und Anzeige sowie das Lesen des Containers kommen zur Messzeit hinzu.

- Rechts neben dem Knopf stehen Uhrzeit, FPS, CPU, GPU und Spiel. Die Anzeige bleibt auch bei Start und Stopp erhalten. `—` bedeutet nicht verfügbar. Ohne verlässliche Bildzeiten erscheint eine Fehlermeldung statt einer geschätzten FPS-Zahl.
- Für jeden erfolgreichen Messpunkt liest die App die aktive Konfiguration mit derselben Prüfung wie bei **Container bei Start** erneut. Die Containeransicht der laufenden Aufnahme bleibt unverändert. Ohne lesbaren, passenden Container werden nur die Messwerte gespeichert; ein Vergleich entfällt.
- Verglichen wird mit dem letzten passenden Snapshot für dasselbe Gerät, dieselbe Spiel-EXE und denselben Container, auch nach einem Neustart. Klammern zeigen die Differenz in FPS bzw. Prozentpunkten (`Pp.`). Ein geänderter Treiber steht an erster Stelle. Für die vollständige Liste der erkannten Änderungen den Mauszeiger über das Ergebnis halten. Fehlende Werte gelten nicht als Änderung.
- Jeder erfolgreiche Klick schreibt eine eigene lokale JSON-Datei nach `Dokumente\OdinBench\Snapshots`, keinen Lauf unter `Runs`. Beim Schließen wird eine laufende Abfrage abgebrochen.

## Dashboard

Alle Messwerte, FPS-Statistik, Top 20, Container, Upscaling und Stutter-Analyse stehen gleichzeitig im Hauptfenster. OdinBench startet maximiert auf `DISPLAY1`, sofern vorhanden, sonst auf dem Hauptbildschirm. Die Windows-Titelleiste bleibt zum Verschieben und Verkleinern verfügbar. Das Raster ist für 1.880 × 965 nutzbare Pixel (Full HD bei 96 dpi) ausgelegt, passt sich der Fenstergröße an und lässt sich auf sehr kleinen Flächen scrollen.

**Bildausgabe und Bildrhythmus** stehen direkt unter den Bedienelementen. Die Leiste zeigt etwa die letzten zwei Sekunden, nicht den Durchschnitt des Laufs. Bei Stopp bleibt der letzte Stand unter „Zuletzt“ stehen. Start leert die Leiste. Es sind keine zusätzlichen Geräteabfragen nötig. `samples.jsonl` enthält pro Messpunkt `reportedFps`, `presentedFps` und `over50Percent` (bei fehlendem Wert `null`).

- **GameNative** meldet seine eigenen FPS. **Bildausgabe** beruht ausschließlich auf den Zeitabständen zwischen tatsächlich präsentierten Bildern der beobachteten SurfaceFlinger-Ebene. **Differenz** ist Bildausgabe minus GameNative. Sie erscheint ab 3 FPS und gleichzeitig mindestens 10 % des gemeldeten Werts korallrot. Die Messfenster müssen nicht exakt übereinstimmen. Die Differenz ist weder eine Anzahl verlorener Bilder noch ein Maß für Eingabeverzögerung. `—` heißt: kein Wert aus dieser Quelle.
- **Bildabstände**: Jeder Balken entspricht einem Intervall, das neueste steht rechts. Linien markieren 33 und 50 ms; über 50 ms sind die Balken korallrot. Die Höhe ist bei 68 ms gedeckelt. P95 nennt das 95. Perzentil, **Über 50 ms** den Anteil solcher langen Intervalle im aktuellen Fenster. Die Zähler der Ruckleranalyse beziehen sich dagegen auf den ausgewählten Lauf.
- **Bildrhythmus**: Konstante 33,3 ms und abwechselnd 16,7 und 50 ms ergeben beide rund 30 FPS. Im zweiten Fall bleibt aber jedes zweite Bild dreimal so lange stehen. Ab sechs Intervallen gilt der Rhythmus als „Ungleichmäßig“, wenn die Standardabweichung sowohl 5 ms als auch 20 % des mittleren Abstands übersteigt. Damit bleibt etwa der normale Wechsel zwischen 16,7 und 25 ms bei 120 Hz unauffällig, während 25 und 58 ms deutlich ausschlagen. Das ist eine Faustregel für die Gleichmäßigkeit, keine Bewertung der Spielgeschwindigkeit.

- **FPS-Statistik** zeigt während der Messung und nach Stopp oder Spielende die Auswertung seit Messbeginn. Für SurfaceFlinger: Ø FPS, 1 % und 0,1 % Low, P99/P99,9, Maximum und Anzahlen über 50/100/200 ms. Unter 1.000 Intervallen ist die Aussagekraft begrenzt. Die Statistik wird fortlaufend berechnet, ohne bei jedem Update alle bisherigen Bildzeiten zu sortieren.
- **Top 20** zeigt die längsten gemessenen Intervalle mit Dauer in ms und Endzeit in Sekunden relativ zum ersten erfassten Bild nach der Startbasis. Lücken bleiben in der Zeitachse, werden aber nicht als Hänger gezählt.
- **GameNative-Fenster** (z. B. BG3 ohne SurfaceFlinger-Bildzeiten): Links steht das aktuelle Fenster. Unter **FPS-Statistik** stehen Fensteranzahl, Median der Fenster-FPS, größtes gemeldetes Fenstermaximum und P50/P95 des letzten gültigen Fensters, soweit vorhanden. Das sind keine Perzentile der gesamten Messung. Bei Quellenwechsel bleiben bereits gemessene Abschnitte getrennt erhalten. Fehlende Einzelbilder erlauben keine exakten Lows oder Hängerlisten.
- **Container** zeigt die automatisch ermittelten Einstellungen bei Start. Eine neue Messung löscht die vorige Momentaufnahme aus der Anzeige.

- **Upscaling** trennt die Auswahl aus dem aktiven Container (auch `Auto`), die aktuelle Steuerung und das tatsächlich aktive Backend. Nach Stopp oder Spielende bleibt der letzte Messpunkt stehen.

## Stutter-Analyse

Rechts wertet **Stutter-Analyse** die lokalen Messdaten automatisch aus. Vor der ersten Messung erscheint die neueste Aufnahme, bei Start der aktuelle Lauf. Neue Daten werden mit mindestens drei Sekunden Pause zwischen Hintergrundauswertungen nachgerechnet, nach Stopp oder Spielende nochmals sofort angefordert. Das längste Intervall ist vorausgewählt. Die beiden Listen wählen eine frühere Aufnahme (UTC) bzw. ein einzelnes Ereignis aus. Die Auswahl ändert nur den Analysebereich, nicht die laufende Aufzeichnung. Frühere Läufe bleiben unverändert. **Davor**, **Im Messfenster** und **Danach** zeigen zeitliche Zusammenhänge, keine bewiesenen Ursachen. Vollständige Messwerte einschließlich langer Thread-Listen sind darunter scrollbar. Ohne einzelne Präsentationszeiten sind keine exakten Hänger bestimmbar.

**Tiefenanalyse** ist beim Öffnen ausgeschaltet. Vor dem Start bei Bedarf einschalten; während der Aufnahme ist die Auswahl gesperrt. Nur bei echter Aufnahme auf dem lokal freigegebenen Gerät startet nach der Spielerkennung eine zusätzliche Hintergrundmessung. Sie kann mehr Last verursachen. Je nach Verfügbarkeit enthält `deep.jsonl` im neuen Lauf ergänzende Prozess-I/O- und Thread-Messwerte. Fehlende Daten verhindern weder die normale Messung noch die lokale Analyse. Stopp, Spielende und Schließen beenden die Zusatzmessung.

## Upscaling und Display

- **Render intern → Upscaling-Ausgabe** stammt ausschließlich aus NeuralScale. `0x0` bedeutet unbekannt, nicht „nativ“. Containerauflösung und Android-Anzeige stehen separat. Beim Start fragt die bereits an das Gerät gebundene ADB-Shell einmal `dumpsys display` ab: `real` aus `mOverrideDisplayInfo` für Display 0, nicht die physische Grundausrichtung. Spätere Drehungen werden nicht erfasst.
- Nur nach erfolgreicher Zuordnung der EXE zur aktiven `.container` auf dem lokal freigegebenen Gerät liest ein Hintergrundtask die regulären Dateien `ctrl` und `status` in `/data/user/0/app.gamenative/files/neuralscale` sowie die Gerätezeit. Fester OdinRoot-Auftrag, keine Symlinks, höchstens 4 KiB je Datei, 2 s Timeout, danach 2 s Pause, nie parallel oder pro Bild. Stopp und Spielende beenden den Task. Keine Änderung am Gerät, keine Rohdateien im Protokoll.
- `enabled=1` allein belegt keine Aktivität. Für **Aktiv** müssen Layer, Freigabe und `active=1` zusammenpassen. Der Status darf nicht vor dem ersten Gerätezeitstempel der Messung liegen, nicht aus der Zukunft kommen und höchstens 4,5 s alt sein. Alte Werte werden verworfen; **Zuletzt Standby · veraltet** zeigt nur die frühere Meldung mit Alter, keine laufende Verarbeitung. **Aus** setzt eine ausdrückliche Deaktivierung voraus. Fehlende Daten oder ein fehlender Dienst bedeuten **Unbekannt**. Die Dateien sind global, enthalten keine Spiel-PID und belegen allein keine Spielzuordnung.
- **GPU** und **NPU / HTP** zeigen die gemeldeten Zeiten in ms, nicht die gesamte Bildzeit. **Upscaling-Aufrufe** ist der gemeldete Zähler `dispatches`, kein Zuwachs seit Messbeginn und keine garantierte Bildzahl. Die App summiert wiederholte Werte nicht. Präsentierte Frames stammen ausschließlich aus der SurfaceFlinger-Messung.

## FPS-Quellen

- **SurfaceFlinger** hat Vorrang. Beim Start sucht OdinBench den eindeutigen GameNative-SurfaceView (BLAST). Gibt es genau einen direkten `gndrm-scanout#<ID>` mit passender `parentId`, misst OdinBench diesen statt des BLAST-Layers. Bei BG3 kann der Elternlayer nur Nullen liefern, während das Scanout echte Bildzeiten enthält. Ohne Scanout bleibt BLAST die Quelle. Cursor, Hintergrundlayer und die äußere Activity zählen nicht. Die bestehende Shell fragt pro Durchlauf höchstens einmal `--latency` ab, nicht einmal pro Frame. OdinBench prüft die Zuordnung jeweils anhand der Layerliste und verwirft den Ring bei fehlender oder mehrdeutiger Zuordnung. Bei dauerhaft geändertem Layer die Messung neu starten. Angezeigt werden Frames, mittlere FPS und größtes Intervall aus gültigen Präsentationszeiten seit Start, nicht die interne Bildrate der Engine.
- **GameNative (~ Fensterwerte)**: Ist der Ring leer, unverändert oder der Layer nicht eindeutig, kann OdinBench die aktuellen FPS und das Maximum des letzten GameNative-Fensters zeigen. Die vorhandene ADB-Shell liest maximal 4096 Bytes vom Ende der numerisch neuesten `metrics-<Ziffern>.jsonl` in `/sdcard/Android/data/app.gamenative/files/powercontrol`. Nur eine abgeschlossene, gültige letzte Zeile zählt: höchstens 1500 ms alt, bis 500 ms Vorlauf zur Geräteuhr. Nach Start, Dateiwechsel oder Lesefehler muss der Zeitstempel in derselben Datei erst fortschreiten. Keine Schätzung aus der Displayfrequenz.
- **nur Sensoren**: Keine frischen FPS, etwa bei fehlender Berechtigung. `—` ersetzt alte Werte. Auch dann bleiben ThermalStatus, Speicherwerte und Stopp verfügbar. Ein leerer Ring trennt die Messabschnitte; der erste gültige Ring danach ist eine neue Basis. Ein unveränderter Ring mit durchgehendem Überlapp kann dagegen ein echtes langes Frame belegen, sobald der nächste Zeitstempel erscheint.

## Speicher (GiB)

- **RAM inkl. Cache**: systemweit `MemTotal − MemFree` gegenüber `MemTotal`. **GameNative HUD**: `MemTotal − MemFree − Cached`. **MemAvailable** ist die vom System geschätzte verfügbare Menge. `Shmem` wird separat protokolliert, nicht zusätzlich abgezogen.
- **Spiel-RAM (RSS)** und **VmSwap** beziehen sich nur auf den Spielprozess. **GPU (KGSL)** zeigt GPU-Zuweisungen dieses Prozesses, keinen separaten VRAM. Die Werte überschneiden sich und dürfen nicht addiert werden.
- **ZRAM logisch**: belegt / Kapazität für `zram0` aus `/proc/swaps`. **ZRAM physisch**: tatsächlich belegter RAM inklusive Verwaltungsaufwand (drittes Feld von `/sys/block/zram0/mm_stat`, Bytes). `SwapTotal = 0` bedeutet **Aus**, fehlende Angaben `—`.
- Unter dem aktuellen Wert steht das bisherige Maximum, bei `MemAvailable` das Minimum. `summary.json` enthält diese Extremwerte unter `memory`. Einheiten der Rohwerte laut Feldname: KiB bzw. Bytes. Nicht gemessene Werte bleiben `null`.

## Live-Werte und optionale Einstellungen

- **CPU-/GPU-Auslastung** in Prozent gilt für das ganze Gerät, nicht allein für das Spiel. Auch bei SurfaceFlinger liest OdinBench beide Werte aus derselben GameNative-Zeile. Ein wiederholter Wert bleibt bis 1500 ms nach dem Gerätezeitstempel gültig, ohne als neues FPS-Fenster zu zählen. Fehlt ein gültiger Wert (0–100 %), dienen die Differenz der CPU-Zähler aus `/proc/stat` (Idle und I/O-Wartezeit zählen nicht als Last) bzw. KGSL `gpu_busy_percentage` als Ersatz. Die Shell liest beide mit `read` ohne zusätzliche Prozesse. Ohne Messwert erscheint `—`; 0 % ist ein Messwert.
- **CPU · MHz (Gruppentakt)** zeigt die Kerne 0–3 oben und 4–7 darunter. `6: 3200` bedeutet 3200 MHz für die Frequenzgruppe von Kern 6. Die bestehende ADB-Shell liest je Gruppe `scaling_cur_freq` und `affected_cpus` einmal pro Abfrage. Kerne derselben Gruppe zeigen deshalb denselben Takt. Offline oder nicht zuordenbar: `—`.
- **GPU-Takt** in MHz, **CPU-/GPU-Temperatur** und **Skin** in °C. Skin ist die Android-Sensorkategorie für die Gehäusetemperatur; die genaue Position ist nicht bekannt. Die Temperaturwerte werden seltener aktualisiert als die Takte. `—` bedeutet nicht verfügbar, nicht null Grad.
- **ThermalStatus** ist die Android-Wärmestufe, keine Temperatur. Die Kachel zeigt Stufe 2 gelb, Stufe 3 („hoch“) und ab Stufe 4 („kritisch“) rot. Die Kopfzeile bleibt bei **ODINBENCH / GAMENATIVE**. Start, Stopp und Protokollierung funktionieren auf allen Stufen. OdinBench steuert das Spiel nicht und verändert keine Android-Schutzfunktionen.
- **Container bei Start**: Erst nach der Spielerkennung und nur auf dem lokal freigegebenen Gerät versucht die App einmal, `Dokumente\OdinRoot\odin-root.py` über `python` mit festem Leseauftrag und gebundener `ODIN_SERIAL` aufzurufen. Voraussetzung: Python und ADB im PATH, vorhandener Helfer und bereits aktiver Dienst. Kein Start des Dienstes, kein Statuscheck, kein wiederholtes Abfragen. Stopp bricht die Abfrage ab. Timeout: 4 s; Ausgabe maximal 256 KiB. Bei Fehlern bleibt der Container unbekannt; FPS- und Sensormessung laufen unabhängig weiter.
- Das Ziel von `xuser` muss direkt unter `/data/user/0/app.gamenative/files/imagefs_shared/home` liegen: `xuser-` und eine numerische ID, optional mit Präfix `CUSTOM_GAME_`, `STEAM_`, `GOG_` oder `EPIC_`. Nur eine reguläre `.container` ohne Umleitung wird gelesen. Der Dateiname aus `executablePath` muss ohne Beachtung der Großschreibung exakt dem erkannten Prozessnamen entsprechen. Die Zuordnung unterscheidet keine Spiele mit identischen EXE-Namen.
- `summary.json` enthält unter `activeContainer` die ID, Quelle und gefilterten Einstellungen oder `null`. Die Rohkonfiguration wird weder gespeichert noch angezeigt. Das ist eine Momentaufnahme, keine laufende Überwachung.
- Das frühere Feld `containerExport` bleibt aus Kompatibilitätsgründen im Datenformat erhalten und ist bei neuen Messungen `null`.

## Build und Offline-Tests

Im Projektverzeichnis unter Windows mit .NET 8 SDK, ohne externe NuGet-Pakete:

```powershell
dotnet build App/OdinBench.csproj -c Release -p:NuGetAudit=false
dotnet run --project AppTests -c Release -p:NuGetAudit=false
dotnet run --project CaptureTests -c Release -p:NuGetAudit=false
dotnet publish App/OdinBench.csproj -c Release --self-contained false -o publish -p:NuGetAudit=false
```

Den gesamten `publish`-Ordner zusammenhalten. `App/OdinBench.ico` ist als EXE-Symbol und als eingebettete Ressource für Fenster und Taskleiste enthalten. Auch bei einer Single-File-Veröffentlichung ist keine separate ICO-Datei nötig.

Die UI-Tests verwenden ausschließlich synthetische Messwerte und ein unsichtbares Fenster; die Capture-Tests verwenden eine ADB-Attrappe.

Offline-Demo nach den beiden Testläufen (PowerShell im Projektordner):

```powershell
$env:ODIN_FAKE = 'bg3'  # alternativ 'sensors'
dotnet run --project AppTests -c Release --no-build -- --demo
Remove-Item Env:ODIN_FAKE
```

Nur dieser Teststarter beschränkt `PATH` auf die lokale CaptureTests-Attrappe und speichert in einem eigenen Testordner unter `AppTests/bin`. **Start** liefert alle ca. 500 ms synthetische BG3-Werte mit zwei CPU-Gruppen (0–5 und 6–7), Wärmestufe 5 und einem leeren Ring. Mit `--demo-check` statt `--demo` läuft der Test ohne Fenster. Nicht die produktive EXE zum Simulieren starten.

Die Tests starten keinen echten Helfer. Der frühere Hardwareaufruf `--check-bg3` ist gesperrt. Die unsichtbare WinForms-Prüfung in `AppTests` prüft die gleichzeitig sichtbaren Bereiche, Textbreiten bei 96 und 144 dpi, alle 20 Bildzeiten, die 607-ms-Zeitleiste, die Archivauswahl, Live-Werte, Stopp und Neustart mit synthetischen Daten.

## Dateien je Lauf

- Beide Dateien enthalten `displayResolution` bei Start und `upscaling` (in `summary.json` der letzte Messpunkt). Auswahl: `selectedBackend` und `selectedSharpnessPercent` aus `extraData.neuralscaleBackend` und `extraData.neuralscaleSharpness`. Steuerung: `controlBackend`, `controlSharpnessPercent`. Status: `state` (`active`, `standby`, `disabled`, `unknown`), `active`, `enabled`, `stale`, `timestampMs`, `ageMs`, `backend`, `backendTag`, `processor`, `sharpnessPercent`, `renderResolution`, `outputResolution`, `gpuMs`, `htpMs`, `dispatches`. Nur `active: true` bedeutet ein bestätigtes aktives Backend. Fehlende Messwerte sind `null`; 0 bleibt ein Messwert.

- **`samples.jsonl`** – UTF-8, eine sofort geschriebene JSON-Zeile je Abfrage. `hostElapsedMs` zählt Millisekunden ab Messbeginn auf dem PC, `deviceUnixMs` ist die Gerätezeit seit der Unix-Epoche. `game` enthält die PID, `layer` den validierten Android-Layernamen (z. B. `gndrm-scanout#2835`, sonst bei fehlender Zuordnung leer). `presentNs` enthält nur neue, sortierte Präsentationszeitpunkte in monotonen Gerätenanosekunden. Die erste gültige Abfrage (`baseline`) verwirft den bisherigen Ring, auch nach einem Ausfall. Fehlt der letzte Zeitstempel im nächsten Ring, markiert `gap` eine Lücke. Kein Intervall über Start oder Lücke wird gewertet.
- `cpuUsagePercent` und `gpuUsagePercent` stehen unabhängig von der FPS-Quelle in `samples.jsonl`. In `summary.json` stehen Mittel und Spitzenwert je Sensor (`avgCpuUsagePercent`, `maxCpuUsagePercent`, `avgGpuUsagePercent`, `maxGpuUsagePercent`). Jede Abfrage mit gültigem Wert zählt einmal; fehlende Werte zählen nicht. Ohne gültige Werte bleibt die Kennzahl `null`.
- `cpuCoreMHz` enthält acht Werte in MHz, Index = CPU-ID (0–7). Fehlende Kerne bleiben `null`, ohne die übrigen zu verschieben. Fehlt die Zuordnung vollständig, ist das Feld `null`. `cpuMHz` bleibt der höchste gemessene Gruppentakt, auch bei älteren Messwerten ohne Kern-IDs.
- Jede Abfrage enthält Sensoren und `source` (`SurfaceFlinger`, `GameNative` oder `Sensors`). `gameNative` enthält nur bei Verwendung eines neuen Fensters `timestampMs`, `fps` und ggf. `frameTimeMaxMs`, `frameTimeP50Ms` und `frameTimeP95Ms`. Keine komplette Logzeile oder Seriennummer.
- `summary.json` trennt `gameNative` (`approximate`, `windowCount`, `medianFps`, `windowMaxMs`, `lastP50Ms`, `lastP95Ms`) von der SurfaceFlinger-Statistik. Die Fenster überlappen: keine Umrechnung in einzelne Frames, Perzentile, Lows oder Ereigniszahlen. `surfaceFlingerIncomplete` kennzeichnet unvollständige Abdeckung. Die folgenden Frame-Kennzahlen gelten ausschließlich für SurfaceFlinger.
- Speicherwerte in KiB, GPU-Speicher und physischer ZRAM in Bytes, Swap und Refaults in Seiten, gelesene Sektoren von `sda`, Major Faults des Spielprozesses als Anzahl, Speicher- und I/O-Wartezeit in µs. Ereigniszähler und Wartezeiten sind kumulativ, keine Raten. `thermalStatus` ist eine Android-Statusstufe, keine Temperatur. Nicht verfügbare Werte sind `null`.
- **`summary.json`** – Spiel, UTC-Beginn und -Ende, `endReason`, Frame- und Intervallzahl. `incomplete` markiert Fehler, Lücken oder fehlende Intervalle; `smallSample` warnt bei weniger als 1.000 Intervallen. FPS = Anzahl gültiger Intervalle geteilt durch deren Gesamtdauer in Sekunden. `p99Ms`, `p99_9Ms` nach Nearest Rank und Maximum in ms. `low1Fps` und `low0_1Fps` = 1.000 geteilt durch die mittlere Dauer in ms der langsamsten 1 % bzw. 0,1 % (Anzahl aufgerundet). Dazu Anzahlen **über** 50/100/200 ms und die bis zu 20 längsten Intervalle mit Dauer und Endzeit (`endPresentNs`, gleiche Uhr wie `presentNs`; `relativeMs` ab dem ersten erfassten Bild).