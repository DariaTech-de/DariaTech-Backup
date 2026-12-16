namespace DariaTech.Contracts;

// Mount identities contain no credentials; the OS mounts the share under local administrator control.
public sealed record SourceMountRequirement(string MountPoint,string FileSystemType,string RemoteSource);
public sealed record ProxmoxSource(int[] GuestIds);
// A whole physical disk saved block by block with its partition table (system image). One disk per job.
public sealed record DiskImageSource(string Disk);

public static class SourcePolicy
{
 public static bool Valid(ManagedBackupDefinition d)
 {
  if(d.SourceMounts is {} mounts&&(d.Saas is not null||d.Proxmox is not null||mounts.Length is <1 or >100||mounts.Any(x=>!ValidMount(x))||mounts.Select(x=>x.MountPoint).Distinct(StringComparer.Ordinal).Count()!=mounts.Length))return false;
  if(d.Proxmox is {} p&&(d.Saas is not null||d.SourceMounts is not null||d.Sources is not {Length:0}||d.Filters is not {Length:0}||p.GuestIds is not {Length:>0 and <=100}||p.GuestIds.Any(x=>x is <100 or >999999999)||p.GuestIds.Distinct().Count()!=p.GuestIds.Length))return false;
  if(d.DiskImage is {} image&&(d.Saas is not null||d.Proxmox is not null||d.SourceMounts is not null||d.Sources is not {Length:0}||d.Filters is not {Length:0}||!DiskImagePolicy.ValidDisk(image.Disk)))return false;
  return true;
 }
 public static bool ValidMount(SourceMountRequirement? mount)=>mount is not null&&
  mount.MountPoint is not null&&mount.MountPoint.StartsWith('/')&&mount.MountPoint.Length is >1 and <=1000&&!mount.MountPoint.Any(char.IsControl)&&
  mount.FileSystemType is "cifs" or "smbfs" or "nfs" or "nfs4"&&
  !string.IsNullOrWhiteSpace(mount.RemoteSource)&&mount.RemoteSource.Length<=1000&&!mount.RemoteSource.Any(char.IsControl)&&
  (!mount.RemoteSource.Contains('@')||mount.RemoteSource.StartsWith("//",StringComparison.Ordinal)&&!mount.RemoteSource[2..mount.RemoteSource.IndexOf('@')].Contains(':')); // A macOS SMB username is allowed; passwords in user-info are rejected.
}

public sealed record ProxmoxRestoreSelection(long ConfigurationRevision,DateTimeOffset Snapshot,string ArchivePath,int TargetGuestId,string Storage,bool ConfirmImport);
public static class ProxmoxPolicy
{
 public static bool ValidRestore(ProxmoxRestoreSelection? s,DateTimeOffset now)=>s is not null&&s.ConfigurationRevision>0&&s.ConfirmImport&&
  s.Snapshot.Year>=2000&&s.Snapshot<=now.AddMinutes(5)&&s.TargetGuestId is >=100 and <=999999999&&
  !string.IsNullOrWhiteSpace(s.ArchivePath)&&s.ArchivePath.Length<=1000&&!s.ArchivePath.Any(char.IsControl)&&
  !string.IsNullOrWhiteSpace(s.Storage)&&s.Storage.Length<=100&&s.Storage.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_');
}

// A disk as the device reports it. InUse: the running system needs this disk (or that cannot be ruled out), so it
// is never offered as a restore target.
public sealed record DiskEntry(string Path,string Name,long Bytes,bool InUse);
// Overwrites the whole target disk. ConfirmOverwrite is the operator's explicit statement that its content may be lost.
public sealed record DiskImageRestoreSelection(long ConfigurationRevision,DateTimeOffset Snapshot,string TargetDisk,bool ConfirmOverwrite);
public static class DiskImagePolicy
{
 // Whole disks only, as the engine lists them: \\.\PhysicalDrive0 on Windows, /dev/sda or /dev/nvme0n1 on Linux.
 public static bool ValidDisk(string? disk)=>disk is not null&&disk.Length<=100&&
  (System.Text.RegularExpressions.Regex.IsMatch(disk,@"^\\\\\.\\PhysicalDrive[0-9]{1,3}$",System.Text.RegularExpressions.RegexOptions.IgnoreCase)||
   System.Text.RegularExpressions.Regex.IsMatch(disk,@"^/dev/[A-Za-z0-9][A-Za-z0-9_.\-]{0,60}$"));
 public static bool SameDisk(string a,string b)=>string.Equals(a,b,a.StartsWith('/')?StringComparison.Ordinal:StringComparison.OrdinalIgnoreCase);
 public static bool ValidRestore(DiskImageRestoreSelection? s,DateTimeOffset now)=>s is not null&&s.ConfigurationRevision>0&&s.ConfirmOverwrite&&
  s.Snapshot.Year>=2000&&s.Snapshot<=now.AddMinutes(5)&&ValidDisk(s.TargetDisk);
 public static bool ValidEntry(DiskEntry? e)=>e is not null&&ValidDisk(e.Path)&&e.Bytes>=0&&e.Name is not null&&e.Name.Length<=200&&!e.Name.Any(char.IsControl);
}
