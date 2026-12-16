# Ganzer Datenträger (Image): sichern und wiederherstellen

Ein Image-Job sichert einen kompletten Datenträger Block für Block: Partitionstabelle, Startpartition (EFI),
Windows, Programme, Wiederherstellungspartition und alle Daten. Damit lässt sich ein ganzer PC auf einen neuen
Datenträger zurückspielen. Datei-Jobs bleiben daneben sinnvoll: Sie laufen schneller und holen einzelne Dateien
zurück; ein Image holt immer den ganzen Datenträger zurück.

Unterstützt sind Windows und Linux. Die Anleitung beschreibt Windows; Abweichungen für Linux stehen dabei.

## 1. Was Sie vorher wissen müssen

**Lizenz.** Das Image-Modul liegt unter `proprietary/` und gehört nicht zum MIT-lizenzierten Teil. Laut
`proprietary/LICENSE` sind Ändern, Entwickeln und Testen erlaubt, der produktive Einsatz setzt ein gültiges
Abonnement bei Duplicati Inc voraus, und die Weitergabe ist untersagt. Das gilt unabhängig davon, ob das Repository
privat ist und ob Sie die Software nur für sich nutzen. Die öffentlichen Unterlagen von Duplicati nennen
Datenträger-Images auch für den kostenlosen Client; das passt nicht zum Lizenztext. Klären Sie das mit Duplicati,
bevor Sie sich im Alltag darauf verlassen. Technisch ist deshalb alles ein bewusster Zusatz: Die normalen Pakete
und Releases enthalten das Modul weiterhin nicht.

**Der laufende Systemdatenträger wird nie überschrieben.** Ein PC kann seinen eigenen Windows-Datenträger nicht
im Betrieb zurückspielen. Für die Wiederherstellung des Systems brauchen Sie einen zweiten Weg (Abschnitt 4):
den neuen Datenträger zusätzlich an diesen oder einen anderen PC mit Agent anschließen.

**Testen Sie die Wiederherstellung, bevor Sie sie brauchen.** Was geprüft ist und was nicht, steht in Abschnitt 6.

## 2. Agent mit Image-Modul bauen und installieren

Die veröffentlichten Agent-Pakete enthalten das Modul nicht. Sie bauen ein eigenes Paket:

- **Windows, über GitHub:** Actions → „Disk image“ → „Run workflow“ → Haken bei *build_private_installer*. Der Lauf
  baut den Installer, prüft damit eine echte Image-Sicherung und -Wiederherstellung auf virtuellen Datenträgern und
  legt ihn danach als Artefakt `DariaTechBackupSetup-win-x64-private-image` ab (14 Tage, nur in diesem Repository).
  Die Schaltfläche erscheint, sobald der Workflow im Hauptzweig liegt.
- **Windows, lokal** (.NET SDK 10.0.401, Inno Setup 6): `./scripts/build-windows-installer.ps1 -WithDiskImage`
- **Linux:** `python3 scripts/build-unix-agent.py --rid linux-x64 --with-disk-image`
  (Ergebnis unter `artifacts/unix-image/`, Dateiname endet auf `-private-image.tar.gz`)

Ein solches Paket ist nur für Ihre eigenen Geräte. Die Release-Schritte lehnen es ab (Markerdatei
`PRIVATE-BUILD-WITH-DISK-IMAGE.txt` bzw. der Dateiname).

Der einfachste Weg: Das Gerät zuerst wie gewohnt aus der Console einrichten (Kunde → Gerät hinzufügen; der dort
angezeigte Befehl erlaubt bereits verwaltete Backups und Fernaktionen). Danach das eigene Paket als Administrator
darüber installieren und dabei die Image-Wiederherstellung lokal freigeben, weil sie einen ganzen Datenträger
überschreibt:

```text
Windows:  DariaTechBackupSetup.exe /console=https://<Ihre Console> /allowimagerestore=1
Linux:    sudo ./install.sh --allow-disk-image-restore        (im entpackten Paket)
```

Identität, Schlüssel und bisherige Freigaben des Geräts bleiben erhalten; `/console` muss die bisherige Adresse
nennen. Die Freigabe setzt voraus, dass Fernaktionen auf dem Gerät erlaubt sind. Die Sicherung selbst braucht sie
nicht. Bei einer Erstinstallation direkt mit dem eigenen Paket hängen Sie den Schalter an den Befehl der Console an
(Windows: `/allowimagerestore=1`, Linux: `--allow-disk-image-restore`).

Zwei Hinweise:

- Automatische Agent-Updates (`AllowAgentUpdates`) installieren das veröffentlichte Paket ohne Image-Modul. Lassen
  Sie sie auf Image-Geräten aus und aktualisieren Sie mit einem neuen eigenen Paket. Fehlt das Modul, meldet der
  Job das in der Console („Der Agent auf diesem Gerät enthält das Image-Modul nicht“).
- Geräte, die auf bestimmte Ordner beschränkt sind (`AllowedFileSourceRoots`), sichern keine Images.

## 3. Sichern

1. Console → Gerät → **Backup-Job anlegen** → Art **„Ganzer Datenträger (Image)“**.
2. **„Datenträger des Geräts anzeigen“** und den Datenträger auswählen (Windows: `\\.\PHYSICALDRIVE0`, Linux z. B.
   `/dev/sda` oder `/dev/nvme0n1`). Das Gerät muss online sein.
3. Ziel, Passwort und Zeitplan wie bei jedem Backup. Empfehlung: wöchentlich, nachts.

Verhalten:

- Unter Windows werden eingehängte Laufwerke aus einer Schattenkopie (VSS) gelesen, damit das Abbild des laufenden
  Systems in sich stimmig ist. Gelingt die Schattenkopie nicht, schlägt der Lauf fehl, statt ein unbrauchbares
  Abbild abzulegen. Die dafür nötigen Dateien enthält nur das Paket mit Image-Modul; das normale Agent-Paket bringt
  keine Schattenkopie-Unterstützung mit.
- Jeder Lauf liest den ganzen Datenträger. Hochgeladen wird nur, was sich geändert hat; die Laufzeit hängt aber
  immer von der Datenträgergröße ab.
- Ein Image-Lauf mit Warnungen gilt als **fehlgeschlagen**: Ein Abbild, dem ein Teil fehlt, stellt kein
  lauffähiges System wieder her.
- Die Partitionstabelle wird unverändert mitgesichert und unverändert zurückgeschrieben: Datenträger- und
  Partitionskennungen, Partitionsattribute, Startcode. Deshalb findet die Firmware nach der Wiederherstellung ihren
  Starteintrag wieder.
- Windows vergibt Datenträgernummern beim Start neu. Prüfen Sie nach dem Ein- oder Ausbau von Datenträgern, ob der
  Job noch den richtigen Datenträger nennt (Größe und Name stehen in der Auswahl).

## 4. Wiederherstellen

Console → Backup-Job → **„Datenträger wiederherstellen“**:

1. **Version wählen.**
2. **Zieldatenträger wählen** („Datenträger vom Gerät laden“). Datenträger, die das laufende System braucht, sind
   gesperrt; ebenso der Datenträger, auf dem die Backups selbst liegen.
3. **Überschreiben bestätigen** und starten. Der Zieldatenträger wird vollständig überschrieben.

Das Gerät prüft unmittelbar vor dem Start selbst noch einmal, dass der Zieldatenträger vorhanden und frei ist und
dass gerade nichts anderes läuft. Gibt es zwei Administrator-Konten, muss das zweite die Wiederherstellung
freigeben; mit nur einem Konto startet sie direkt und wird protokolliert.

Welcher Weg passt:

- **Daten- oder Zweitdatenträger:** direkt am selben Gerät wie oben.
- **Systemdatenträger defekt oder getauscht:** Den neuen Datenträger zusätzlich anschließen (zweiter Einbauplatz,
  USB-Gehäuse oder Dock) – an denselben PC, solange er noch läuft, oder an einen anderen PC mit Agent. Am anderen PC
  zuerst auf der Kundenseite **„Auf anderes Gerät wiederherstellen“** wählen; damit bekommt dieser PC eine
  Wiederherstellungs-Verbindung zum Image-Job. Dort das Image auf den angeschlossenen Datenträger zurückspielen,
  danach den Datenträger in den Ziel-PC einbauen.
- **Ohne Console:** Mit Ziel-Adresse, Zugangsdaten und Passwort des Jobs genügt die Kommandozeile einer Engine
  mit Image-Modul (`dotnet publish Executables/Duplicati.CommandLine -c Release -p:DariaTechOssOnly=false`):

  ```text
  Duplicati.CommandLine restore <Ziel-URL> "*" --passphrase=<Passwort> --restore-path=@diskimage://\\.\PhysicalDrive1 --overwrite=true --diskimage-restore-auto-unmount=true
  ```

  Unter Linux lautet das Ziel `@diskimage:///dev/sdX`, der letzte Schalter entfällt.

Nach der Wiederherstellung:

- Windows schaltet den Zieldatenträger für die Wiederherstellung offline und lässt ihn danach offline. Für den
  Einbau in einen anderen PC ist nichts zu tun. Um ihn am selben PC zu lesen: Datenträgerverwaltung → Rechtsklick
  auf den Datenträger → „Online“ (nicht, solange das Original noch angeschlossen ist, siehe unten).
- Der Zieldatenträger muss mindestens so groß sein wie der gesicherte. Auf einem größeren Datenträger bleibt der
  Rest frei; die Partition lässt sich in der Datenträgerverwaltung erweitern.
- Der wiederhergestellte Datenträger trägt dieselbe Kennung wie das Original. Schließen Sie nicht beide gleichzeitig
  an ein laufendes Windows an; Windows schaltet einen der beiden dann offline.
- Ältere Sicherungen (vor dieser Erweiterung) enthalten die Partitionstabelle nicht im Original. Sie lassen sich
  zurückspielen, die Tabelle wird dann neu aufgebaut und die Engine warnt, dass eine Startreparatur nötig sein kann.
  Starten Sie nach dem Update einen neuen Image-Lauf.

**Probelauf ohne Ersatz-Hardware:** In der Windows-Datenträgerverwaltung eine virtuelle Festplatte (VHDX) in
passender Größe erstellen und anfügen. Sie erscheint als weiterer Datenträger und kann als Ziel gewählt werden.
Danach lässt sie sich in Hyper-V (Generation 2 bei GPT/UEFI) starten.

## 5. Grenzen

- Kein Start-Medium: Ein PC ohne laufendes System braucht den Weg über einen zweiten PC (Abschnitt 4).
- Bereiche außerhalb von Partitionen werden nicht gesichert (Lücken zwischen Partitionen). Für Standard-Windows
  ohne Bedeutung; Startlader, die dort Code ablegen (GRUB auf MBR-Datenträgern), brauchen danach eine Reparatur.
- Windows: Laufwerke mit Buchstaben, die keine Schattenkopie unterstützen (FAT32, exFAT), lassen den Lauf
  fehlschlagen. Dynamische Datenträger und Speicherplätze (Storage Spaces) werden nicht als Ziel angeboten.
- Linux: Als Ziel gilt ein Datenträger nur als frei, wenn nichts darauf eingehängt ist und nichts darauf aufbaut
  (LVM, RAID, Verschlüsselung, ZFS). Ein eingehängter Datenträger wird unter Linux im Betrieb gelesen, ohne
  Schattenkopie; für ein stimmiges Abbild die Dateisysteme vorher aushängen.
- Einzelne Dateien lassen sich aus einem Image nicht zurückholen. Dafür zusätzlich einen Datei-Job einrichten.
- Image-Jobs sind von „Gerät ersetzen“ (Übernahme der Backup-Kette) und von gemeinsamen Einstellungen ausgenommen.

## 6. Geprüft und nicht geprüft

Geprüft unter **Windows** (Workflow „Disk image“, Windows Server 2025, virtuelle Datenträger, Stand Dezember 2026):

- Der Installer mit Image-Modul wird gebaut; Sicherung und Wiederherstellung laufen mit genau der Engine, die er
  installiert.
- Sicherung eines GPT-Datenträgers mit EFI-, reservierter, NTFS- und Wiederherstellungspartition über den Agent,
  mit eingehängtem NTFS-Laufwerk und Pflicht-Schattenkopie (VSS).
- Wiederherstellung auf einen zuvor benutzten Datenträger mit eingehängtem Laufwerk, direkt und noch einmal über
  eine Wiederherstellungs-Verbindung ohne lokale Datenbank. Danach: gleiche Datenträger- und Partitionskennungen,
  gleiche Partitionsgrenzen und -typen, NTFS ohne Fehler, alle 202 Testdateien mit gleicher Prüfsumme, alter Inhalt
  des Zieldatenträgers verschwunden.
- Sperren: Systemdatenträger und der Datenträger mit dem Agent werden als belegt gemeldet; ohne lokale Freigabe,
  mit veralteter Konfiguration oder fehlendem Ziel startet nichts.
- Installation als Dienst, Anmeldung an einer Test-Console, Update-Installation mit `/allowimagerestore=1`
  (Freigabe gesetzt, frühere Einstellungen und Identität erhalten), Deinstallation.

Geprüft unter **Linux** (Entwicklungsumgebung, Test-Datenträger):

- Sicherung und Wiederherstellung über Agent und Engine, auch über eine Wiederherstellungs-Verbindung: Der
  Zieldatenträger ist Byte für Byte identisch (GPT wie oben; auch mit 4096-Byte-Sektoren).
- Über die Kommandozeile zusätzlich: MBR-Datenträger mit Startcode, aktiver Partition und logischem Laufwerk
  (identisch), Wiederherstellung auf einen größeren Datenträger, Wiederherstellung einer alten Sicherung mit Warnung.
- Console: Job anlegen, Datenträgerliste, geführte Wiederherstellung mit Bestätigung und Freigabe, gegen PostgreSQL.

Nicht geprüft:

- Ob ein wiederhergestelltes Windows **startet** (echter PC oder virtuelle Maschine). Die Tests arbeiten mit
  Daten-Datenträgern im Aufbau eines Systemdatenträgers, nicht mit einem laufenden Windows auf `C:`.
- Die Sicherung des Systemdatenträgers eines laufenden Windows (Schattenkopie von `C:` unter Last).
- BitLocker-verschlüsselte Systemlaufwerke, Wiederherstellung auf abweichende Hardware.
- Ein unter Windows erstelltes Image unter Linux zurückspielen (oder umgekehrt).
- Windows 10/11 auf einem echten PC; große Datenträger (Laufzeit, Speicherbedarf).

Bitte führen Sie deshalb einmal einen vollständigen Probelauf mit Ihrem eigenen PC durch (Abschnitt 4,
„Probelauf“), bevor Sie sich auf das Image verlassen.

## 7. Für Entwickler

- Vertrag: `ManagedBackupDefinition.DiskImage`, `RemoteAction.ListDisks` / `RestoreDiskImage`,
  `DiskImagePolicy` (`DariaTech/Contracts`).
- Agent: `DariaTech/Agent/DiskImageWorkloads.cs` (Quelle, Engine-Optionen, Belegt-Prüfung, Wiederherstellung).
- Engine-Modul: `proprietary/DiskImage`; die aufgezeichnete Partitionstabelle steht als `RawData` in
  `geometry.json`, das Zurückschreiben in `PartitionTableSynthesizer.BuildFromRawData`.
- Tests: `DariaTech/Tests/DiskImageTests.cs`, `PostgresTests` (Image-Ablauf der Console),
  `Duplicati/UnitTest/DiskImage/UnitTests/RecordedPartitionTableTests.cs` und `WindowsDiskNumberTests.cs`,
  `deploy/windows/tests/DiskImage.ps1`.
- Echter Lauf lokal: Engine mit `-p:DariaTechOssOnly=false` bauen, dann
  `DARIATECH_IMAGE_ENGINE_DLL`, `DARIATECH_IMAGE_SOURCE_DISK` und `DARIATECH_IMAGE_TARGET_DISK` setzen und
  `dotnet test DariaTech/Tests --filter Category=DiskImageEngine` starten. **Der Zieldatenträger wird überschrieben**;
  nur Test-Datenträger angeben, die die Engine als ganze Datenträger auflistet. Unter Windows braucht die Engine
  zusätzlich die Schattenkopie-Unterstützung (`Duplicati.Library.WindowsModules.dll`), die ein einfacher Build des
  Servers nicht erzeugt: dort `artifacts/windows/engine/Duplicati.Server.exe` aus
  `build-windows-installer.ps1 -WithDiskImage` angeben.
- Meldungen des Geräts: `DiskImageNotAllowed`, `DiskImageRestoreNotAllowed`, `DiskImageModuleMissing`,
  `DiskImageListFailed`, `DiskImageEngineBusy`, `DiskImageTargetMissing`, `DiskImageTargetInUse`.
