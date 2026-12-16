# DariaTech agent

Independent .NET Worker in DariaTech/Agent; Duplicati remains a separate local engine process (installer-managed child or manually installed service). Current version 0.1.0.0. The worker performs no backups itself and does not replace the existing scheduler, engine database, encryption, retention or backends.

## Bundled Windows installer

The Windows installer source is in deploy/windows. The Windows installer GitHub Actions workflow builds a self-contained x64 Agent and OSS Duplicati engine into DariaTechBackupSetup.exe. Download the [Windows pilot release](https://github.com/DariaTech-de/DariaTech-Backup/releases/tag/agent-v0.1.0-pilot.3), or its unsigned artifact from a successful workflow run. These are pilot artifacts, not Authenticode-signed production releases. Do not override security policy to deploy unsigned software across customer fleets.

Interactive setup requests the HTTPS Console origin, a site-bound enrollment token and a local engine UI password (14–200 characters). Run as administrator. Setup refuses pre-existing state directories with untrusted ownership, inherited/broad ACLs or reparse points. It returns a nonzero exit code on provisioning failure, including silent installs. Setup creates an automatic LocalSystem service with restart recovery. A Windows Job Object terminates its engine child on service termination. Initial enrollment and DPAPI protection execute inside LocalSystem; no manual SYSTEM shell is needed.

The installer owns a separate loopback engine on port 8210 and stores databases under `%ProgramData%\DariaTechBackup\engine`. It never adopts or modifies an existing Duplicati service/database. Its password and settings encryption key are DPAPI CurrentUser-protected under SYSTEM; secrets are supplied to the child via process environment, not command-line arguments. The packaged engine's `webroot` is replaced by a notice page (`DariaTech/Agent/local-ui`): there is no local Duplicati web interface, and with it no remote-control or update settings on the device. Engine code is unchanged. (`--webservice-api-only` is not used: on a fresh engine database it widens a start-up race in the engine.) Backup jobs, restores and checks are managed from the Console; registration alone does not create a backup job.

For RMM deployment, prefer protected input files:

```text
DariaTechBackupSetup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /console=https://backup.dariatech.de /tokenfile=C:\secure\enrollment.txt /enginepasswordfile=C:\secure\engine-password.txt
```

`/token=...` is supported for compatibility but exposes the token in process arguments; prefer `/tokenfile`. Silent setup can omit enginepasswordfile; the service generates a random local password, so use a protected password file if local UI access is needed. Keep input files ACL-restricted and delete the original files after successful installation; setup only deletes its internal staging copies. Do not enable installer logging with token command-line arguments.

Enrollment requires HTTPS reachable without interactive Cloudflare Access/browser challenges. Failed enrollment/startup returns an installer error and preserves state for diagnosis/retry; it does not display a successful installation. Enrollment tokens can expire/be consumed, so a failed network exchange may require a new token. Upgrades preserve identity and engine credentials/database. Uninstall removes the service and program files but deliberately retains backup databases, protected credentials and identity (for a reinstallation of the same device). A clean removal first decommissions the device in the Console and then deletes the local data as well; the Console's device page and `/AgentRemoval` show the exact commands per platform, and Linux/macOS agents from 0.4 install `sudo /usr/local/sbin/dariatech-agent-uninstall [--purge|--purge-restores]`. DPAPI state cannot simply be copied to a different computer.

Build locally on Windows with .NET SDK 10.0.401 and Inno Setup 6:

```powershell
./scripts/build-windows-installer.ps1
```

The current Windows CI evidence and remaining release gates are documented in IMPLEMENTATION_PLAN.md. VSS, reboot recovery, existing customer environments and signing require validation before production fleet deployment.

## Manual build and provisioning

```sh
dotnet publish DariaTech/Agent/DariaTech.Agent.csproj -c Release -r win-x64 --self-contained true
```

Set Agent:ConsoleUrl (HTTPS origin), Agent:EngineUrl (authenticated loopback origin), Agent:StateDirectory and HeartbeatSeconds. Non-Windows hosts also require Agent:LinuxKeyFile (base64 256-bit key in a protected file). Environment variables use `Agent__...`; appsettings.json has no credentials.

```text
DariaTech.Agent.exe set-engine-credential --credential-file <protected local-engine-password file>
DariaTech.Agent.exe enroll --token-file <protected enrollment-token file>
DariaTech.Agent.exe
```

Run both provisioning commands under the exact Windows service identity (normally LocalSystem via the customer's RMM) because DPAPI CurrentUser cannot decrypt a different account's state. Restrict the state directory to SYSTEM/Administrators before provisioning. Delete input secret files afterwards. Install the published worker as the centrally configured windowsServiceName from branding/product.json with Automatic start and service recovery. The bundled EXE workflow above automates these steps; manual provisioning remains available. `/quiet` is not an Inno Setup switch; use `/VERYSILENT`.

## Engine service profile

Build/publish only the OSS server entrypoint with DariaTechOssOnly=true. Start the existing engine service automatically with a protected local database-encryption key and local API password. Keep webservice-interface=loopback; the packaged webroot only holds the DariaTech notice page. Configure real sources, destinations, schedules, passphrase, filters and retention using the existing Duplicati local APIs/tools. Sources and encryption/storage secrets stay local. Persist both engine and per-job databases and protect their filesystem permissions.

Disable vendor communications in the managed service environment:

```text
DO_NOT_TRACK=1
USAGEREPORTER_Duplicati_LEVEL=none
AUTOUPDATER_Duplicati_SKIP_UPDATE=1
```

Also pass `--disable-update-check=true`. Do not launch the upstream Duplicati.Agent remote-registration program or enroll against api.duplicati.com. Storage-provider/OAuth requests still occur when configured; see ANALYSIS.md. When reusing an existing engine data folder, explicitly unregister vendor remote control and review persisted additional-report/send-http options. DO_NOT_TRACK alone does not disable operator-configured HTTP reporting or a previously registered remote controller.

## Reporting

Agent polls backups, serverstate, local result logs and progressstate. It maps only verified result status/statistics, job IDs/names, scheduled times and allowed error codes into the public DTO. Successful completion is never inferred merely from a finish timestamp. Generic LastErrorDate events may belong to a restore/verify/other operation; they are reported as EngineOperationFailed with unknown timing/statistics, not as a confirmed failed backup. Raw local results are processed on-device and never forwarded.

Encrypted outbox survives restarts and retries failed sends. Console deduplicates runs by job + stable local run ID; completed runs cannot be rewritten by delayed Running messages. Outbox is bounded at 1,440 snapshots; overflow discards oldest with a local warning. The current polling adapter reports the latest completed run per job, not every historical engine run between polls. A polling interval of 60 seconds is default; long offline intervals/multiple jobs may require a future incremental result cursor for complete history. Agent failures are reported as EngineUnavailable/heartbeat status without raw exception text.

Active progress is a separate snapshot, not a fabricated historical BackupRun. Console command execution, remote restore and self-update are absent until their later phase gates pass. Windows service/VSS behavior requires an actual Windows test before release.

## First installation on a Windows test PC

1. Download DariaTechBackupSetup.exe and its SHA-256 file from the pilot release; verify with `Get-FileHash .\DariaTechBackupSetup.exe -Algorithm SHA256`.
2. Generate a fresh enrollment token for the correct customer/site in the Console.
3. Run setup as administrator; enter https://backup.dariatech.de, the token and a strong local engine UI password.
4. Check that the registered device reports a heartbeat in the Console. Installation alone does not create a backup job.
5. In the Console open the device and create its backup jobs (sources, destination, schedule, passphrase, retention).
6. Run a backup and a restore test, then check the transmitted result in the Console. Do not roll the unsigned pilot out across production customers before signing and customer-platform validation.

Branding pilot.2 uses the official DariaTech assets documented in [branding provenance](../branding/README.md). Windows workflow [37693913159](https://github.com/DariaTech-de/DariaTech-Backup/actions/runs/37693913159) passed installation, enrollment, engine authentication, heartbeat, upgrade, restart and uninstall checks for this package.

Pilot.3 includes the German dark-green installer and a separate DariaTech theme for the local ngax UI and OEM login page. [Windows workflow 37700114299](https://github.com/DariaTech-de/DariaTech-Backup/actions/runs/37700114299) passed installer build, service/enrollment, real engine authentication, heartbeat, upgrade, restart and uninstall. Local login and authenticated ngax rendering were also inspected against the real engine at desktop/mobile widths. The theme is maintained in branding/engine.css and branding/login.css; authentication and backup behavior remain upstream components.

## Managed configuration opt-in

Set `Agent:AllowManagedConfiguration=true` in the protected local agent configuration only after reviewing policy and source/destination access. Default false preserves existing local-only deployments. The agent fetches active device-bound assignments over authenticated HTTPS, rejects script/module/keyfile injection, enforces AES encryption and a secure storage connection policy, and uses the engine's backup/schedule endpoints. Local backup jobs are untouched.

Engine tags `DariaTechManaged:<job UUID>` provide stable identity: repeating a create after a crash reconciles the existing job. The DPAPI/AES-protected configuration journal rejects revision rollback or mutation and persists acknowledgements before delivery. Failed engine requests can be retried; Applied receipts are replayed without reapplying the configuration. The Console does not report a job as Applied until it receives the receipt. An HTTP save success proves engine acceptance, not that the target is reachable or a backup has succeeded; telemetry/monitoring provide that evidence.

Central policy initially exposes keep-versions, filters, AES and hourly repeat/day scheduling. More engine capabilities remain available in local job configuration. Never delete an agent journal to force a revision rollback in production. Restore an older desired definition as a new increasing revision instead. Keep the local service configuration and state accessible only to SYSTEM/administrators.

## macOS

The agent runs as a LaunchDaemon (`de.dariatech.dariatechbackupagent`) without a window; it is operated from the
Console. macOS protects Documents, Desktop, Downloads and similar folders even from root: grant **Full Disk
Access** to `/Library/Application Support/DariaTechBackup/agent/DariaTech.Agent` (System Settings → Privacy &
Security → Full Disk Access). The installer prints these steps in German, copies the path to the clipboard and
opens the Finder and the settings pane for the user who ran `sudo`. Without it, backups fail with
`SourceAccessDenied`. macOS may ask again after an agent update, because the binaries are not notarized.

Check the service with `sudo launchctl print system/de.dariatech.dariatechbackupagent`; the log is
`/Library/Application Support/DariaTechBackup/state/agent-service.log`.

## Command polling and error codes

With remote commands enabled the agent asks the Console for commands every 5 seconds, so folder browsing,
connection tests and restores answer promptly; the full telemetry cycle still runs once per heartbeat interval.
A failed engine task is reported with a fixed code derived on the device (`SourceAccessDenied`,
`TargetUnreachable`, `TargetLoginFailed`, `TargetFolderMissing`, `PassphraseInvalid`, `RepairNeeded` or
`EngineTaskFailed`); the engine's error text never leaves the device.

## Remote-operation trust

Generate a private/public ECDSA key pair outside Git with `scripts/generate-command-signing-key.sh /protected/keys`. Mount the private key read-only on the Console and set `Commands__SigningKeyFile`. Distribute **only the public key** over your trusted RMM/local installer administration channel; set Agent:CommandPublicKeyFile and Agent:AllowRemoteCommands=true. Remote commands require ManageEngine=true, default disabled. No automatic trust of a key fetched with a command. Changing the pinned key requires trusted local administration.

Restore additionally requires a pre-existing absolute Agent:RestoreRoot under local administrator control. The agent rejects linked parent directories and any existing destination; overwrite and restoring original permissions are disabled. A destination cannot be an original system/source directory. Two independent Console administrators must request/approve the restore.

The protected write-ahead command journal is flushed before calling the engine. Duplicate deliveries replay receipts; a crash before durable acceptance yields Indeterminate, never blind re-execution. Engine instance UUIDs change on each managed child start so reused task IDs after a restart cannot be mistaken for the previous command. Task history loss remains pending/unknown rather than claiming success. Review an Indeterminate operation before issuing a new UUID. Do not remove journals during upgrades.

## Disk images

Whole-disk image jobs and their restore are described in [DISK_IMAGE.md](DISK_IMAGE.md) (German). They need an agent
package built with the engine's disk image module (`build-windows-installer.ps1 -WithDiskImage`,
`build-unix-agent.py --with-disk-image`); released packages do not contain it. On Windows that package also carries
the engine's shadow copy support (`Duplicati.Library.WindowsModules.dll`), which the released installer does not
contain; an image job requires a shadow copy and fails without one. Backup needs no further opt-in on a
device with managed configuration. Restore overwrites a whole disk and is a separate local opt-in:
`Agent:AllowDiskImageRestore=true` (installer `/allowimagerestore=1`, Unix `--allow-disk-image-restore`), valid only
together with `Agent:AllowRemoteCommands`. The agent decides at restore time, on the device, that the target disk
exists and is neither used by the running system nor holds a local backup destination; it refuses otherwise with a
`DiskImage…` code. A device limited by `AllowedFileSourceRoots` never images a disk.

## Incremental history capture

The agent also pages the engine's local result log by stable record ID. A protected atomic spool holds pagination continuation, parsed allowlisted backup statistics and pending deliveries together. Large backlogs continue across service restarts; the cursor advances only with durable captured statistics, and queued batches are removed only after authenticated Console acceptance. Replayed delivery is idempotent by job/run identity. Raw messages/errors, source/target paths and credentials never leave the agent through this channel. Old runs use the result's own backend statistics; absent historical storage usage remains unknown rather than borrowing today's size.

This captures every parseable Backup result still available in the local engine database, not logs already pruned/deleted before enrollment or failures with no structured Backup result. Such hard errors remain explicit generic EngineOperationFailed incidents from engine metadata. Keep the engine databases until the agent has delivered their history. Deleting a local job/database before capture can destroy its local evidence; management cannot reconstruct it from nonexistent data.

## Protected remote restore root (Windows)

Provision locally as an administrator, outside ordinary user profiles. Remote restore deliberately refuses an exposed root or untrusted ancestry. For example:

```powershell
$restoreRoot = Join-Path $env:ProgramData 'DariaTechBackup\Restores'
New-Item -ItemType Directory -Path $restoreRoot -Force | Out-Null
$restoreAcl = New-Object Security.AccessControl.DirectorySecurity
$restoreAcl.SetAccessRuleProtection($true, $false)
$restoreAcl.SetOwner((New-Object Security.Principal.SecurityIdentifier('S-1-5-32-544')))
foreach ($sid in 'S-1-5-18','S-1-5-32-544') {
    $identity = New-Object Security.Principal.SecurityIdentifier($sid)
    $rule = New-Object Security.AccessControl.FileSystemAccessRule($identity,'FullControl','ContainerInherit,ObjectInherit','None','Allow')
    $restoreAcl.AddAccessRule($rule)
}
Set-Acl -Path $restoreRoot -AclObject $restoreAcl
& "$env:ProgramFiles\DariaTech Backup\DariaTech.Agent.exe" --check-restore-root $restoreRoot
```

Only after the check succeeds, set Agent:RestoreRoot to that path in the protected local configuration. New restore folders inherit restricted permissions. Grant customer access afterwards through a deliberate local administrator action. No existing destination is overwritten.

Managed engine HTTP connections verify the Windows kernel's connection-owner PID and creation time against the protected launched-child identity before transmitting credentials. Task completion with a nonempty upstream ErrorMessage/Exception is reported Failed/EngineTaskFailed; raw text is never forwarded.
