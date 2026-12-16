using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DariaTech.Contracts;
namespace DariaTech.Agent;

public sealed record DiskImageJobBinding(Guid JobId,long Revision,string Disk);
// A refusal the operator can act on. Its code reaches the Console instead of the generic policy rejection.
public sealed class DiskImageRefusedException(string code):InvalidOperationException("Disk image request refused: "+code)
{
 public string Code {get;}=code;
}
// Whole-disk images (system images) through the engine's disk image module. Backup reads a disk block by block;
// restore overwrites a whole disk and is therefore a separate local opt-in with its own checks.
public static class DiskImageWorkloads
{
 public const string ModuleKey="diskimage";
 public static void Authorize(AgentOptions options,bool restore=false)
 {
  if(!(OperatingSystem.IsWindows()||OperatingSystem.IsLinux())||!options.ManageEngine)throw new DiskImageRefusedException("DiskImageNotAllowed");
  // A device limited to certain folders must not hand out everything else through an image of the disk.
  if(!restore&&options.AllowedFileSourceRoots.Length>0)throw new DiskImageRefusedException("DiskImageNotAllowed");
  if(restore&&(!options.AllowDiskImageRestore||!options.AllowRemoteCommands))throw new DiskImageRefusedException("DiskImageRestoreNotAllowed");
 }
 // The engine shows the disk below this virtual folder; nothing is created in the file system.
 public static string Source(AgentOptions options,Guid jobId,string disk)=>
  "@"+Path.Combine(Path.GetPathRoot(Path.GetFullPath(options.StateDirectory))!,"DariaTechImage",jobId.ToString("D"))+"|"+ModuleKey+"://"+disk;
 // Windows: mounted volumes are read from a shadow copy; without one the image of a running system would not be
 // consistent, so the backup fails instead. A restore has to take the target disk's volumes offline first.
 public static Dictionary<string,string> EngineOptions()=>OperatingSystem.IsWindows()
  ?new(){["snapshot-policy"]="required",["diskimage-restore-auto-unmount"]="true"}:new();

 // A local folder a job backs up into, or null for every other kind of destination.
 public static string? LocalFolder(string? url)
 {
  if(url is null||!url.StartsWith("file://",StringComparison.OrdinalIgnoreCase))return null;
  var path=url[7..];var query=path.IndexOf('?');if(query>=0)path=path[..query];
  try{path=Uri.UnescapeDataString(path);}catch(UriFormatException){return null;}
  if(!OperatingSystem.IsWindows())return path.Length==0?null:path;
  path=path.Replace('/','\\');
  // file:///C:/Folder carries one more slash in front of the drive.
  if(path.Length>=3&&path[0]=='\\'&&char.IsAsciiLetter(path[1])&&path[2]==':')path=path[1..];
  return path.Length==0?null:path;
 }
 // Which disks the running system needs. Null: this could not be determined, and every disk counts as in use.
 // destinations: local folders that hold backups; the disk below them is never a restore target either.
 public static async Task<Func<string,bool>?> InUseCheck(AgentOptions options,IReadOnlyCollection<string> destinations,CancellationToken ct)
 {
  try
  {
   if(OperatingSystem.IsLinux())
   {
    var listing=await Run(Executable("lsblk"),["-J","-p","-o","NAME,TYPE,FSTYPE,MOUNTPOINT,RO"],ct);
    return listing is null?null:disk=>!LinuxDiskFree(listing,disk);
   }
   if(OperatingSystem.IsWindows())
   {
    var letters=DriveLetters([Environment.SystemDirectory,AppContext.BaseDirectory,options.StateDirectory,options.RestoreRoot]);
    // A backup folder on a drive that is not connected right now, or on a network drive, has no disk to protect.
    var backupLetters=DriveLetters(destinations).Except(letters).ToArray();
    // IsBoot: the disk holds the running Windows. IsSystem: the disk holds the partition the firmware starts from.
    var script="$ErrorActionPreference='Stop';Get-Disk|ForEach-Object{'disk|{0}|{1}' -f $_.Number,[int]($_.IsBoot -or $_.IsSystem)};"+
     string.Concat(letters.Select(x=>$"Get-Partition -DriveLetter '{x}'|ForEach-Object{{'used|{{0}}' -f $_.DiskNumber}};"))+
     string.Concat(backupLetters.Select(x=>$"Get-Partition -DriveLetter '{x}' -ErrorAction SilentlyContinue|ForEach-Object{{'backup|{{0}}' -f $_.DiskNumber}};"));
    var output=await Run(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe"),
     ["-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(script))],ct,true);
    return output is null?null:WindowsInUse(output,letters.Length);
   }
  }
  catch(Exception error)when(error is IOException or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException){}
  return null;
  static char[] DriveLetters(IEnumerable<string?> paths)=>paths.Where(x=>!string.IsNullOrWhiteSpace(x)&&Path.IsPathFullyQualified(x!)).Select(x=>Path.GetPathRoot(Path.GetFullPath(x!)))
   .Where(x=>x is {Length:>=2}&&x[1]==':'&&char.IsAsciiLetter(x[0])).Select(x=>char.ToUpperInvariant(x![0])).Distinct().ToArray();
 }
 // lsblk prints disks with everything stacked on them as children. A disk is free only if it can be written,
 // nothing on it is mounted or used as swap, nothing is built on top of it (LVM, RAID, encryption) and no part of
 // it belongs to storage that is active without showing up as a mount or a stacked device (ZFS pool, Ceph, DRBD).
 public static bool LinuxDiskFree(string lsblkJson,string disk)
 {
  JsonDocument document;
  try{document=JsonDocument.Parse(lsblkJson);}catch(JsonException){return false;}
  using var parsed=document;
  if(DuplicatiAdapter.Get(document.RootElement,"blockdevices") is not {ValueKind:JsonValueKind.Array} devices)return false;
  foreach(var device in devices.EnumerateArray())
  {
   if(DuplicatiAdapter.Get(device,"name").GetString()!=disk)continue;
   // Older lsblk versions print the read-only flag as "1" instead of true.
   var readOnly=DuplicatiAdapter.Get(device,"ro") is var ro&&(ro.ValueKind==JsonValueKind.True||ro.ValueKind==JsonValueKind.String&&ro.GetString()=="1");
   return !readOnly&&DuplicatiAdapter.Get(device,"type").GetString() is "disk" or "loop"&&Unused(device,true);
  }
  return false;
  static bool Unused(JsonElement node,bool root)
  {
   if(!root&&DuplicatiAdapter.Get(node,"type").GetString()!="part")return false;
   if(DuplicatiAdapter.Get(node,"mountpoint").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))return false;
   if(DuplicatiAdapter.Get(node,"fstype").GetString() is "zfs_member" or "ceph_bluestore" or "drbd")return false;
   var children=DuplicatiAdapter.Get(node,"children");
   return children.ValueKind!=JsonValueKind.Array||children.EnumerateArray().All(x=>Unused(x,false));
  }
 }
 // Output of the disk query: "disk|<number>|<1 if Windows starts from or runs on it>" per disk, "used|<number>"
 // for each drive the agent itself lives on and "backup|<number>" for each connected drive that holds backups.
 // A disk that is not listed counts as in use.
 public static Func<string,bool>? WindowsInUse(string output,int expectedDrives)
 {
  var known=new Dictionary<int,bool>();var used=0;
  foreach(var line in output.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
  {
   var parts=line.Split('|');
   if(parts.Length==3&&parts[0]=="disk"&&int.TryParse(parts[1],out var number)&&parts[2] is "0" or "1")known[number]=known.GetValueOrDefault(number)||parts[2]=="1";
   else if(parts.Length==2&&parts[0]=="used"&&int.TryParse(parts[1],out var owner)){known[owner]=true;used++;}
   else if(parts.Length==2&&parts[0]=="backup"&&int.TryParse(parts[1],out var holder))known[holder]=true;
   else return null;
  }
  // Every drive the agent lives on must have been resolved, and at least one disk must carry the running system.
  if(used<expectedDrives||!known.ContainsValue(true))return null;
  return disk=>!(System.Text.RegularExpressions.Regex.Match(disk,@"^\\\\\.\\PhysicalDrive([0-9]{1,3})$",System.Text.RegularExpressions.RegexOptions.IgnoreCase) is {Success:true} match
   &&known.TryGetValue(int.Parse(match.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture),out var inUse)&&!inUse);
 }
 private static string Executable(string name)=>new[]{"/usr/bin","/bin","/usr/sbin","/sbin"}.Select(x=>Path.Combine(x,name)).FirstOrDefault(File.Exists)??throw new IOException("Required system tool is not installed");
 private static async Task<string?> Run(string executable,string[] arguments,CancellationToken ct,bool windowsPowerShell=false)
 {
  var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
  // Windows PowerShell cannot load the modules of a newer PowerShell that started this process (RMM tools, CI).
  if(windowsPowerShell)info.Environment["PSModulePath"]=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","Modules");
  foreach(var argument in arguments)info.ArgumentList.Add(argument);
  using var process=Process.Start(info)??throw new IOException("System tool could not be started");
  using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(60));
  try
  {
   var output=process.StandardOutput.ReadToEndAsync(timeout.Token);var errors=process.StandardError.ReadToEndAsync(timeout.Token);
   await process.WaitForExitAsync(timeout.Token);await errors;
   return process.ExitCode==0?await output:null;
  }
  catch(OperationCanceledException)when(!ct.IsCancellationRequested){try{process.Kill(true);}catch(InvalidOperationException){}return null;}
 }
}
public sealed partial class DuplicatiAdapter
{
 // The disk image module is part of an engine built with it; the bundled open-source engine does not contain it.
 public async Task RequireDiskImageModule(bool restore,CancellationToken ct)
 {
  using var response=await client.GetAsync("/api/v1/systeminfo",ct);response.EnsureSuccessStatusCode();
  using var info=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
  var modules=Get(info.RootElement,restore?"RestoreDestinationProviderModules":"SourceProviderModules");
  if(modules.ValueKind!=JsonValueKind.Array||!modules.EnumerateArray().Any(x=>Get(x,"Key").ToString()==DiskImageWorkloads.ModuleKey))throw new DiskImageRefusedException("DiskImageModuleMissing");
 }
 private void BindDiskImageJob(string id,ConfigurationAssignment assignment)
 {
  var bindings=state.Read<Dictionary<string,DiskImageJobBinding>>("disk-image-jobs.bin")??[];
  if(assignment.Definition.DiskImage is {} image)bindings[id]=new(assignment.JobId,assignment.Revision,image.Disk);
  else if(!bindings.Remove(id))return;
  state.Write("disk-image-jobs.bin",bindings);
 }
 internal bool IsDiskImageJob(string localId)=>(state.Read<Dictionary<string,DiskImageJobBinding>>("disk-image-jobs.bin")??[]).ContainsKey(localId);
 // The disks the engine can read, with the mark for disks the running system needs.
 public async Task<DiskEntry[]> ReadDisks(CancellationToken ct)
 {
  using var response=await client.PostAsJsonAsync("/api/v1/webmodule/"+DiskImageWorkloads.ModuleKey,new Dictionary<string,string>{["operation"]="ListDestination",["path"]="/"},ct);
  if(response.StatusCode==System.Net.HttpStatusCode.NotFound)throw new DiskImageRefusedException("DiskImageModuleMissing");
  response.EnsureSuccessStatusCode();
  using var result=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
  if(Get(result.RootElement,"Status").ToString()!="OK"||Get(result.RootElement,"Result") is not {ValueKind:JsonValueKind.Object} drives)throw new DiskImageRefusedException("DiskImageListFailed");
  // On Linux a mounted backup folder already marks its disk as in use; Windows takes a target disk's volumes
  // offline for the restore, so the drives that hold backups are named explicitly.
  using var jobs=JsonDocument.Parse(await client.GetStringAsync("/api/v1/backups",ct));
  var destinations=jobs.RootElement.ValueKind!=JsonValueKind.Array?[]:jobs.RootElement.EnumerateArray().Select(x=>DiskImageWorkloads.LocalFolder(Get(Get(x,"Backup"),"TargetURL").ToString())).OfType<string>().ToArray();
  var inUse=await DiskImageWorkloads.InUseCheck(agentOptions,destinations,ct);
  var disks=new List<DiskEntry>();
  foreach(var drive in drives.EnumerateObject())
  {
   if(drive.Value.GetString() is not {} text)continue;
   using var metadata=JsonDocument.Parse(text);
   var path=Get(metadata.RootElement,"diskimage:DevicePath").ToString();var name=Get(metadata.RootElement,"diskimage:FriendlyName").ToString();
   name=new string(name.Where(c=>!char.IsControl(c)).ToArray()).Trim();if(name.Length>200)name=name[..200];
   var entry=new DiskEntry(path,name,long.TryParse(Get(metadata.RootElement,"diskimage:Size").ToString(),out var bytes)&&bytes>0?bytes:0,inUse?.Invoke(path)??true);
   if(DiskImagePolicy.ValidEntry(entry)&&disks.Count<100)disks.Add(entry);
  }
  return disks.OrderBy(x=>x.Path,StringComparer.OrdinalIgnoreCase).ToArray();
 }
 public async Task<RestoreCatalog> ListDisks(DeviceCommand command,CancellationToken ct)
 {
  if(command.Action!=RemoteAction.ListDisks)throw new InvalidOperationException("Invalid disk listing command");
  DiskImageWorkloads.Authorize(agentOptions);
  await RequireDiskImageModule(false,ct);
  return new RestoreCatalog([],[],false,await ReadDisks(ct));
 }
 public async Task<long> RestoreDiskImage(DeviceCommand command,CancellationToken ct)
 {
  var selection=command.DiskImageRestore??throw new InvalidOperationException("Disk image restore selection missing");
  var bindings=state.Read<Dictionary<string,DiskImageJobBinding>>("disk-image-jobs.bin")??[];
  if(!bindings.TryGetValue(command.LocalJobId,out var binding)||binding.Revision!=selection.ConfigurationRevision||
     !DiskImagePolicy.ValidRestore(selection,DateTimeOffset.UtcNow))throw new InvalidOperationException("Disk image revision or selection rejected");
  DiskImageWorkloads.Authorize(agentOptions,true);
  await RequireDiskImageModule(true,ct);
  // A running backup may be reading the very disk; a restore never starts next to other engine work.
  if(await HasPendingTasks(ct))throw new DiskImageRefusedException("DiskImageEngineBusy");
  // The target must exist right now and must not be a disk the running system needs. Both are decided on the
  // device at the moment of the restore; the Console's earlier listing is not trusted for this.
  var target=(await ReadDisks(ct)).FirstOrDefault(x=>DiskImagePolicy.SameDisk(x.Path,selection.TargetDisk))??throw new DiskImageRefusedException("DiskImageTargetMissing");
  if(target.InUse)throw new DiskImageRefusedException("DiskImageTargetInUse");
  using var response=await client.PostAsJsonAsync($"/api/v1/backup/{command.LocalJobId}/restore",
   new{paths=new[]{"*"},time=selection.Snapshot.ToUniversalTime().ToString("O"),restore_path="@"+DiskImageWorkloads.ModuleKey+"://"+target.Path,overwrite=true,permissions=false,skip_metadata=false},ct);
  response.EnsureSuccessStatusCode();using var result=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
  if(!long.TryParse(Get(result.RootElement,"ID").ToString(),out var id)||id<1)throw new HttpRequestException("Invalid image restore task receipt");
  return id;
 }
}
