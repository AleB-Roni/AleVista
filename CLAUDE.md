# AleVista – Projektkontext für Claude Code

Windows-Desktop-App für Monitorprofile: Bildschirme (z. B. einen TV neben drei Hauptmonitoren) per Profil, Tray-Menü oder Tastenkürzel an- und abschalten, ohne die Windows-Anzeigeeinstellungen zu öffnen.

## Kommunikation
- Mit dem Nutzer (Roni) **auf Deutsch** sprechen. UI-Texte, Meldungen und Kommentare im Code ebenfalls auf Deutsch.
- Roni entwickelt meist auf einem **Intel-MacBook** → dort kann nicht kompiliert/getestet werden. Gebaut wird über **GitHub Actions** (Windows-Runner).

## Stack
- C# / .NET 8 / WinForms (`net8.0-windows`), `Nullable` + `ImplicitUsings` aktiv
- Keine NuGet-Abhängigkeiten – bitte so lassen, wenn möglich
- Ausgabe: eine einzelne, self-contained `AleVista.exe` (win-x64)

## Struktur
```
src/
  AppInfo.cs            Versionsnummer (aus der Assembly; build.yml setzt -p:Version=1.0.<run_number>)
  Program.cs            Einstieg, Single-Instance (Mutex + EventWaitHandle), CLI (--profile "Name", --tray)
  Native.cs             P/Invoke: CCD-API (QueryDisplayConfig/SetDisplayConfig), Hotkeys, DWM
  DisplayManager.cs     DisplaySnapshot (Pfade+Modi), Layout (Lücken schließen, Hauptmonitor auf 0,0), Apply()
  Edid.cs               Physischer Bildschirm-Schlüssel aus der EDID (gleich auf allen PCs)
  Models.cs             Profile, KnownMonitor, AppSettings, AppData, Store (%APPDATA%\AleVista\data.json)
  AppController.cs      Logik zwischen API, Daten und UI; „Master“-Vorlage, Vorschau-Daten
  UI/Theme.cs           Dunkles Theme, Farben, DPI-Skalierung S(), Btn, Dark-Menü-Renderer
  UI/Controls.cs        LayoutPreview, ProfileCard, AddCard, MonitorRow (alles selbst gezeichnet)
  UI/Dialogs.cs         DarkForm-Basis, InputDialog, ConfirmForm (Countdown), IdentifyForm
  UI/ProfileEditorForm.cs  Profil anlegen/bearbeiten
  UI/MainForm.cs        Hauptfenster mit Reitern, Tray, Hotkeys Strg+Alt+1–9, Autostart (HKCU\...\Run)
  UI/SharePage.cs       Reiter „Maus & Tastatur teilen“ bzw. „Andere PCs“, Schlüssel-Dialog
  UI/FeaturesForm.cs    ⚙ → „Funktionen ein-/ausschalten“
  UI/ShareControls.cs   Toggle, MachineCanvas (Anordnung der PCs, ziehbar), PeerRow, HotkeyCard, TabStrip
  Share/ShareService.cs Maus/Tastatur teilen: Verbindungen, Suche, Kantenwechsel, Weiterleiten/Nachspielen, Zwischenablage
  Share/ShareProtocol.cs Nachrichten, AES-GCM-Kanal (SecureChannel), PeerConnection (Lese-/Schreib-Thread)
  Share/ShareGeometry.cs MachineView/ShareWorld (Anordnung), Einrasten/Andocken
  Share/InputHook.cs    Low-Level-Hooks auf eigenem Thread (Per-Monitor-DPI), ClipboardWatcher
  Share/ShareNative.cs  P/Invoke: Hooks, SendInput, Cursor, EnumDisplayMonitors
.github/workflows/build.yml   Build + automatisches Release bei jedem Push nach main (v1.0.<run_number>)
upload-to-github.command      Doppelklick-Upload für macOS
upload-to-github.bat          Upload für Windows
```

## Wichtige Konzepte
- **Monitor-ID** = `monitorDevicePath` aus `DisplayConfigGetDeviceInfo` (stabil über Neustarts). Fallback: `target:<LUID>:<targetId>`.
- **Umgesteckte Monitore**: an einem anderen Anschluss bekommt ein Monitor eine neue ID. `AppController.MigrateMovedMonitors()` (in `Refresh`) ersetzt eine nicht angeschlossene, referenzierte ID durch die angeschlossene mit gleichem `Edid.PhysicalKey` (nur wenn der Schlüssel auf beiden Seiten eindeutig ist) – in Vorlage, Profilen (`Monitors`, `Primary`, `Fixed`) und `KnownMonitor` (Alias wird übernommen). `AppData.MonitorRenames` merkt sich alt → neu für Aufträge anderer PCs. Fallback, wenn die alte EDID nicht lesbar ist: gleicher, eindeutiger Monitorname (nur für angeschlossene Monitore, die noch nicht in der Vorlage sind). Von Hand: in der Monitorliste bei nicht angeschlossenen Monitoren „Optionen ▾“ → „Derselbe Monitor wie“ (`MergeMonitor`) bzw. „Aus der Liste entfernen“ (`ForgetMonitor`). ⚙ → „Monitor-Diagnose kopieren“ (`Diagnostics()`) für die Fehlersuche.
- **Adapter-LUIDs ändern sich bei jedem Neustart** → `DisplaySnapshot.Adapters` speichert LUID → Adapter-Gerätepfad, `Apply()` mappt auf aktuelle LUIDs um.
- **Master/Vorlage**: Anordnung mit allen Monitoren an. Wird automatisch neu gelernt, wenn die aktive Konfiguration eine Obermenge der bisherigen ist. Profile ohne `Fixed` werden per `Master.Filter()` + `Layout.Normalize()` abgeleitet.
- **Fixed-Profile** („Aktuelle Anordnung speichern“): exakte Pfade/Modi als Base64 der blittable Structs (`MemoryMarshal`). Struct-Layouts in `Native.cs` daher nicht ändern (PATH_INFO = 72 Bytes, MODE_INFO = 64 Bytes).
- `Apply()` versucht zuerst `SDC_USE_SUPPLIED_DISPLAY_CONFIG`, Fallback `SDC_TOPOLOGY_SUPPLIED` ohne Modi.
- Monitore, die Windows beim Umschalten nicht meldet (`targetAvailable = 0`, z. B. DisplayPort im Standby oder auf dem Eingang eines anderen PCs), überspringt `Apply()`. `AppController.ApplyAndWatch()` beobachtet sie danach bis zu 20 s (WinForms-Timer, UI-Thread) und wendet das Profil erneut an, sobald sie auftauchen; `CancelRetry()` beim Zurücksetzen. CLI (`--profile`) wartet synchron bis zu 15 s.
- Nach dem Umschalten 15-s-Bestätigung (`ConfirmForm`), sonst Rücksetzen auf den vorherigen Snapshot.
- In RDP-Sitzungen verweigert Windows `SetDisplayConfig` (Fehler 5) – immer lokal testen.

### Maus & Tastatur teilen
- Alle PCs mit demselben Schlüssel (`AppData.Share.Key`) finden sich per UDP-Broadcast (Port 24861, mit Schlüssel-Fingerabdruck) und verbinden sich per TCP 24860. Sitzungsschlüssel = HMAC(PBKDF2(Schlüssel), Zufall beider Seiten), jede Nachricht AES-GCM.
- Koordinaten immer in **physischen Pixeln** (Hook-Thread läuft mit Per-Monitor-DPI v2, Bildschirme über `EnumDisplayMonitors`).
- „Welt“: jeder PC hat einen Offset (`SharePeer.X/Y`) relativ zu diesem PC. Beim Ziehen wird die Anordnung an alle verteilt (`Arrangement`), jeder rechnet sie in eigene Koordinaten um.
- Der **steuernde** PC rechnet alles: Cursor wird geparkt, Deltas aus dem LL-Hook → virtuelle Position im Ziel-PC → absolute Position wird geschickt. Ziel-PC spielt per `SendInput` nach. Eigene Hooks ignorieren injizierte Ereignisse (`LLMHF_INJECTED`).
- Threads: Einstellungen nur auf dem UI-Thread ändern; Hook/Netz lesen den Schnappschuss `ShareWorld`; Steuerzustand unter `_lock`. Keine `SendInput`-Aufrufe aus dem Hook-Callback (über `InputHook.Post`).
- Doppelte Verbindungen: es bleibt die, die der PC mit der kleineren `MachineId` aufgebaut hat.
- **Gemeinsame Profile**: PCs tauschen ihre Monitore als JSON aus (`Displays`, `RemoteDisplays` in `SharePeer.Displays` gespeichert). `Profile.Remote` = Monitorauswahl je anderem PC, `Profile.KeepLocal` = diesen PC nicht ändern. Aktivieren schickt `ApplyDisplays` (dort `AppController.ApplyMonitors`, ohne Bestätigungsdialog), Zurücksetzen `RevertDisplays`. Vorschau über alle PCs: `CombinedPreview` (Gruppe 0 = dieser PC grün, andere blau).
- Profil-Editor mit verbundenen PCs: „Bildschirme verteilen“ – je physischem Bildschirm eine `ScreenChoiceRow` (PC 1 | PC 2 | Aus). Gleicher Bildschirm an mehreren PCs = gleicher `Edid.PhysicalKey` (Modell + Seriennummer aus der EDID in der Registry); kommt ein Schlüssel an einem PC doppelt vor, wird nicht zusammengefasst (`AppController.ScreenGroups`). Ein PC ohne Bildschirm bleibt unverändert (`KeepLocal` bzw. keine `RemoteSelection`).

### Funktionsschalter
- `AppSettings.Features` (`FeatureSettings`): `MouseKeyboard`, `SharedProfiles`, `ProfileLinks`. Fehlt der Eintrag (alte data.json), belegt der `AppController`-Konstruktor ihn vor: Maus & Tastatur = `Share.Enabled`, Gemeinsame Profile = es gibt schon Profile mit `Remote`/`KeepLocal`, Verknüpfen = aus.
- Die Verbindung zu anderen PCs (`ShareService`) läuft nur, wenn `Share.Enabled` **und** `Features.AnyNetwork`. Ohne `MouseKeyboard` werden kein Hook und kein Zwischenablage-Wächter installiert (`_hook == null`); eingehendes `Enter` wird mit `TakeBack` beantwortet. Der Reiter heißt dann „Andere PCs“ und blendet die Maus-Optionen aus.
- Ohne `SharedProfiles`: `PeersWithDisplays()` liefert nichts (Editor/Vorschau nur dieser PC), `Remote` wird beim Aktivieren ignoriert, eingehende `ApplyDisplays` abgelehnt. Gespeicherte Auswahlen bleiben erhalten.
- **Profile verknüpfen** (`Profile.Links` → `ProfileLink` mit PeerId/ProfileId/ProfileName): PCs tauschen ihre Profillisten aus (`MsgType.Profiles`, `SharePeer.Profiles`). Aktivieren schickt `ActivateProfile`; der andere PC aktiviert sein Profil über `AppController.ApplyLinked` (Id, sonst Name), ohne Bestätigungsdialog und **ohne seine eigenen Verknüpfungen weiterzuleiten** (keine Schleifen). Zurücksetzen über `RevertDisplays` wie bei gemeinsamen Profilen.

## Bauen
- Lokal (Windows, .NET 8 SDK):
  `dotnet publish src/AleVista.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o out`
- Auf dem Mac: nur `dotnet build src/AleVista.csproj` zur Compiler-Prüfung möglich (`EnableWindowsTargeting` ist gesetzt), nicht ausführbar.
- Push nach `main` → GitHub Actions baut und veröffentlicht ein Release mit `AleVista.exe`.

## Konventionen
- Neue Apps von Roni heißen „Ale…“ (Wortspiel). Dieses Projekt: **AleVista**.
- GitHub-Repo: `AleB-Roni/AleVista`
- Commits/Push: Roni nutzt lieber die Doppelklick-Datei `upload-to-github.command` als Git-Befehle.
- UI-Größen immer über `Theme.S(...)` skalieren; Farben nur aus `Theme`.
- Labels mit `UseMnemonic = false`, `TextRenderer` mit `NoPrefix` (Profilnamen können „&“ enthalten).
