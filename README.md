<p align="center"><img src="branding/png/matgate-full.png" alt="MatGate" width="420"></p>

# MatGate

**Remote-Verbindungen an einem Ort – für Windows und macOS.** Ordner, Verbindungen (Remote Desktop, VNC, SSH, Dateien über SFTP, FTP,
SMB und WebDAV, Websites, Datenbanken) und gespeicherte Zugangsdaten in einer Bibliothek. Alles öffnet als Tab im Hauptfenster: Remote
Desktop und VNC mit der Engine von [MatGate](https://github.com/Real-TTX/Matgate) (das Bild wird ohne Umweg gezeichnet), SSH im eigenen
Terminal, Dateien und Datenbanken mit MatGates Code, Websites im Browser des Systems.

MatGate ist die **On-Premise-Alternative** zum MatGate-Server und braucht ihn nicht. Wer mag, gleicht die Bibliothek über die **MatCloud**
zwischen seinen Geräten ab (Passwörter nie) und meldet sich bei einem **MatGate-Server** an: dessen Verbindungen erscheinen in MatGate,
verbunden wird über den MatGate-Server.

![Verbindungen](docs/images/main-connections-light.png)

## Funktionen

| | |
|---|---|
| **Bibliothek** | Ordner (auch ineinander), Verbindungen mit Protokoll, Adresse, Port, Benutzer, Notiz, Schlagwörtern und Favoriten. Das **Menü ist die Bibliothek als Baum**: Ordner auf- und zuklappen (ein Klick zeigt ihre Verbindungen), durchsuchen, Doppelklick verbindet, rechte Maustaste für alles Weitere; darunter Zugangsdaten, MatGate-Server und Einstellungen. Dazu die Liste mit Suche, Filter (Protokoll, Ordner, Favoriten), Sortierung und Seiten; in jeder Liste (Verbindungen, Ordner, Zugangsdaten, MatGate-Server) bietet die rechte Maustaste auf einer Zeile ihre Aktionen – Verbinden, Bearbeiten, Duplizieren, Löschen … |
| **Remote Desktop & VNC** | Als **Tab rechts vom Menü** wie in Royal TS (abdocken in ein eigenes Fenster und wieder andocken, oder auf Wunsch immer im eigenen Fenster / Vollbild), mit MatGates Engine (`Mat.Remote`): Bild direkt gezeichnet, Maus, Rad, Tastatur (Scancodes für RDP, Keysyms für VNC), Auflösung folgt dem Fenster, Strg+Alt+Entf, Anmeldung mit NLA. Endet die Sitzung, stehen die Meldung und „Neu verbinden“ wie im MatGate-Server mitten im Bild. Bildqualität wie im MatGate-Server. **Zwischenablage in beide Richtungen** (Text, Bilder und Dateien – kopierte Dateien landen in Explorer / Finder; Strg+V in der Sitzung bringt erst das gerade hier Kopierte hinüber und fügt es dann ein; Text hat Vorrang vor dem Bild, das Excel oder Outlook mitkopieren; bei einer Sitzung auf MatGate-Server Text in beide Richtungen). **Laufwerke:** Ordner oder alle Laufwerke dieses Computers erscheinen im Explorer des Remote-PCs. **Mehrere Monitore:** einer, alle oder ausgewählte – je Verbindung oder als Standard. **Statusleiste wie im MatGate-Server:** Bilder/s, Latenz (grün / gelb / rot) und Datenrate mit der letzten Minute als kleinem Graph, ein Klick zeigt alle Werte und den Graph groß; auf Wunsch die Leistungsanzeige im Bild (klein, mittel, groß mit Graph, in jeder Ecke). **Weg** sichtbar: Direkt, Über MatGate-Server (Durchleitung) oder Auf MatGate-Server; über MatGate-Server steht die Latenz in zwei Teilen da – bis MatGate-Server und von MatGate-Server zum Host („12 + 30 ms“, ab einem MatGate-Server, das die zweite meldet). **Anzeige während der Sitzung:** Größe (an Fenster anpassen, wie am Server, fest), Bildqualität (Flüssig, Mittel, Wenig Daten, Schnellste Reaktion – über MatGate-Server sofort, direkt mit „Jetzt neu verbinden“ für die Farben), **Ton** des Remote-Desktops über die Lautsprecher dieses Computers (ein- und ausschaltbar). **Vollbild** mit einer Verbindungsleiste wie in Microsofts Windows App: bündig am oberen Rand, links ein Menü (Verbindungsinformationen, Anzeige, Ton, Strg+Alt+Entf, Leiste immer zeigen), Name und Weg, rechts Minimieren, Vollbild beenden und Trennen. Sie ist versteckt (ein kleiner Griff oben in der Mitte zeigt, wo) und kommt, wenn der Zeiger kurz am oberen Rand bleibt oder den Griff berührt; sie bleibt, solange der Zeiger auf ihr oder knapp darunter ist (unter macOS auch, während die Menüleiste des Systems über ihr liegt) – oder auf Wunsch immer sichtbar. Import aus .rdp-Dateien mit Monitoren und Laufwerken. |
| **SSH** | Im **eigenen Terminal als Tab** (xterm-256color: Farben, Vollbildprogramme wie vim, htop und mc, Maus, Rückblick mit dem Mausrad, Markieren und Kopieren, Einfügen mit Strg+Umschalt+V / Cmd+V), angemeldet mit Passwort, privatem Schlüssel – als Datei oder direkt eingefügt (OpenSSH, PEM, PuTTY; verschlüsselt mit Passphrase) – oder was der Server fragt. Ein eingefügter Schlüssel bleibt geschützt auf diesem Computer (wie Passwörter) und geht nie in die Cloud oder einen Export. Den Schlüssel eines neuen Servers bestätigst du einmal, ein geänderter Schlüssel warnt. Auf Wunsch weiter im Terminal des Systems (Windows Terminal, Terminal.app, ein eigenes) – das Passwort steht dort nie auf einer Befehlszeile; eine Verbindung mit eingefügtem Schlüssel öffnet dann trotzdem im eigenen Terminal. |
| **Dateien** | **SFTP, FTP, SMB und WebDAV** als Dateimanager im Tab (MatGates Code): Ordner wechseln, Neu (Ordner, Datei), Hochladen (Dateien, ganze Ordner, ein Archiv entpackt; oder aus dem Explorer / Finder hineinziehen), Herunterladen (auch Ordner und als ZIP), Öffnen mit dem Programm des Computers, Umbenennen, Löschen, ZIP erstellen, Entpacken (zip, rar, 7z, tar, gz …), Kopieren / Ausschneiden / Einfügen auch zwischen zwei Datei-Tabs. Ein Startordner hält die Verbindung in ihrem Bereich. |
| **Datenbanken** | **SQL Server, MySQL / MariaDB und PostgreSQL** wie im MatGate-Server, bedient wie das Management Studio: Objekt-Explorer (in der Breite ziehbar; rechte Maustaste auf einer Tabelle: **Oberste 100 Zeilen auswählen** – sofort ausgeführt –, Zeilen bearbeiten, Skript als SELECT / CREATE …; Tabellen, Sichten, Prozeduren, Funktionen; Spalten, Schlüssel, Indizes, Fremdschlüssel), Abfragen mit mehreren Ergebnissen (Strg+Enter / F5, nur die Auswahl), Abbrechen, Plan, Verlauf, Zeilen seitenweise und sortiert, **Zeilen bearbeiten** (mit Vorschau, in einer Transaktion), **Tabellen entwerfen**, CREATE-Skripte, Export als CSV oder JSON. |
| **Websites** | Im **Browser des Systems als Tab** (WebView2 / Edge unter Windows, WebKit unter macOS) mit Zurück, Vor, Neu laden und Adresszeile; Anmeldung wie im MatGate-Server (HTTP Basic mit den Zugangsdaten, Proxmox VE / Backup Server automatisch), selbst ausgestellte Zertifikate auf Wunsch, Anmeldungen bleiben je Verbindung. |
| **Zugangsdaten** | Einmal speichern, in vielen Verbindungen verwenden. Passwörter geschützt auf dem Gerät (Windows DPAPI, macOS Schlüsselbund). |
| **MatCloud** | Ordner, Verbindungen und Zugangsdaten (ohne Passwörter) auf allen Geräten gleich – Anmeldung im Browser oder mit Passwort. Unter „Was abgeglichen wird“ lassen sich „Ordner und Verbindungen“ und „Zugangsdaten“ einzeln abschalten (sie bleiben dann auf diesem Computer, wieder eingeschaltet gleicht alles nach). Nie abgeglichen: Passwörter, eingefügte SSH-Schlüssel, „zuletzt verwendet“, die MatGate-Anmeldung und die Einstellungen. |
| **MatGate-Server** | Optional: MatGate-Server eintragen und **im Browser anmelden** (Passwort, zweiter Faktor, Single Sign-on wie gewohnt, dann „MatGate zulassen“). Seine Remote-Desktops, Terminals, Dateien, Websites und Datenbanken, mit denen du dort arbeiten darfst (ohne Passwörter), stehen **direkt im Baum** – mit MatGates Ordnern, ohne sie zu übernehmen: Doppelklick verbindet, rechte Maustaste bearbeitet sie in MatGate-Server; übernehmen in die eigene Bibliothek geht auf Wunsch weiter. Verbunden wird **über MatGate-Server** (auch durch seine Tunnel), mit ThixGates Engine und den Passwörtern von diesem Computer – oder als **Sitzung auf MatGate-Server**, wenn nur MatGate-Server das Passwort kennt oder du nur ansehen darfst: MatGate-Server meldet sich an, das Bild kommt zu MatGate. Mit den Rechten dazu legst du Verbindungen im MatGate-Server an, änderst und löschst sie (nie mit Passwort). |
| **Import / Export** | `.rdp`-Dateien und die eigene Bibliothek (`*.thixgate.json`, ohne Passwörter). |
| **Desktop** | Infobereich / Menüleiste mit Favoriten und zuletzt verwendeten Verbindungen (mit „Anwendung ins Tray minimieren“), Autostart, Hell/Dunkel, Updates über das Netz (auf Wunsch vollautomatisch; ein Update aus dem Fenster startet MatGate danach mit Fenster wieder, eines im Hintergrund im Infobereich), Setup ohne Administratorrechte (Windows), App-Bundle (macOS). |
| **Desk (Fernwartung)** | Optional: einen **Desk-Server** (MatGate-Server ab 0.66 oder MatDesk – alles, was die Desk-API v1 spricht, erkannt über `/app/api/desk/info`) unter „Desk“ eintragen und im Browser anmelden. Eine Verbindung vom Typ **Desk** ist eine **Desk-ID @ Konto**: ein PC, der seinen Bildschirm freigibt (QuickDesk, MatDesk „Diesen PC freigeben“, ein Agent im Desk-Modus). Sie öffnet im selben Betrachter wie ein Remote-Desktop (Bild, Maus, Tastatur, Strg+Alt+Entf, Vollbild, Statusleiste), mit dem Ablauf der Desk-API wie in MatDesk: Kennwort des anderen PCs (er prüft es, drei Versuche), dann fragt die Person dort „Zulassen?“ – „Warte auf Bestätigung am anderen PC …“, bei Nein „Abgelehnt“. Das Bild kommt als *tiles* (verlustfrei). **Steuern oder nur ansehen** (Desk-API Schritt 10, MatGate-Server ab 0.71, Funktion `viewmode`): die Verbindung hat einen Modus – „Steuern“ (Standard) oder „Nur ansehen“; der andere PC nennt ihn in seiner Nachfrage, und beim Nur-Ansehen kommt nichts von MatGate beim PC an (der PC und der Server halten es zusätzlich durch). In der Sitzung zeigt eine Plakette den Modus („Nur ansehen“ gelb, „Steuern“ grün), daneben steht die Richtung („Sie sehen / Sie steuern <Name>“, auch im Tab und im Fenstertitel); „Steuerung anfordern“ fragt die Person am anderen PC, ihre Antwort (zugelassen, abgelehnt, keine Antwort, zurückgenommen) steht in Worten am unteren Bildrand. Kann der andere PC nur Steuern (älteres Programm), sagt MatGate es und bietet „Stattdessen steuern“ an. Die Desk-ID eines PCs ist bei Servern mit `pcid` fest (der Server vergibt sie pro PC und behält sie 90 Tage ohne Nutzung): eine gespeicherte Verbindung „Desk-ID @ Konto“ bleibt also gültig, solange der PC genutzt wird – MatGate selbst gibt keinen Bildschirm frei und braucht keinen PC-Schlüssel. ![Nur ansehen](docs/images/session-desk-view.png) Zwischenablage, Ton und H.264 kommen später (MatGate `docs/matdesk-plan.md`, Schritt 9). |
| **Richtlinien** | `LockConfiguration`, `DisableCloud`, `DisableUpdates`, `DisableMatgate`, `DisableSavedPasswords` – Windows `HKLM\SOFTWARE\Policies\MatGate`, macOS Profil `info.schmoldt.matgate.desktop`. |

| | |
|---|---|
| ![Verbindung](docs/images/main-connection-form-general-light.png) | ![Sitzung im Tab](docs/images/session-tab.png) |
| ![Remote Desktop mit Statusleiste und Leistungsanzeige](docs/images/session-status.png) | ![Vollbild mit der Verbindungsleiste am oberen Rand](docs/images/session-fullscreen.png) |
| ![SSH im Tab](docs/images/session-ssh.png) | ![Dateien im Tab](docs/images/session-files.png) |
| ![Datenbank im Tab](docs/images/session-database.png) | ![Zugangsdaten](docs/images/main-credentials-dark.png) |
| ![Einstellungen](docs/images/main-settings-cloud-light.png) | |
| ![MatGate-Server-Verbindungen](docs/images/main-matgate-connections-light.png) | ![Verbindung auf dem MatGate-Server](docs/images/main-matgate-connection-form-dark.png) |
| ![Desk-Server](docs/images/main-desk-light.png) | ![Desk-Server bearbeiten](docs/images/main-desk-form-dark.png) |

## Installation

- **Windows:** `MatGateSetup.exe` aus den [Releases](https://github.com/Real-TTX/MatGateDesktop/releases) – installiert für dein Konto, ohne Administratorrechte.
- **macOS:** `MatGate-macOS-arm64.dmg` (Apple Silicon) bzw. `-x64.dmg` (Intel) öffnen und MatGate in „Programme“ ziehen.

Das Setup fragt nach dem Autostart bei der Anmeldung und nach „Anwendung ins Tray minimieren“, beides ist zunächst aus (Einstellungen › Allgemein ändert beides):

- **„Anwendung ins Tray minimieren“ an:** Das Hauptfenster zu schließen versteckt es nur, offene Sitzungen bleiben. MatGate läuft im Infobereich beziehungsweise in der Menüleiste weiter (auf dem Mac ohne Symbol im Dock, solange kein Fenster offen ist), mit Favoriten und zuletzt verwendeten Verbindungen. Der Autostart startet es unsichtbar dort. Ganz beenden geht über „Beenden“ im Symbol.
- **Aus (Standard):** Kein Symbol im Infobereich. Das Hauptfenster zu schließen beendet MatGate mit allen Sitzungen (sind Sitzungen verbunden und ist „Vor dem Schließen fragen“ an, fragt es vorher einmal; „Abbrechen“ lässt alles offen), und jeder Start, auch der Autostart, öffnet das Fenster.

Kanäle: `main` → Release (`0.1.<build>-<datum>`), `dev` → Nightly (`nightly-<build>-<datum>`); installierte Versionen aktualisieren sich selbst.

## Entwicklung

```
git clone --recurse-submodules https://github.com/Real-TTX/MatGateDesktop.git
dotnet build MatGate.slnx
dotnet test MatGate.slnx
```

Aufbau, Regeln und Tests: [CLAUDE.md](CLAUDE.md). Logo: [branding/](branding/README.md).

© Matthias Schmoldt
