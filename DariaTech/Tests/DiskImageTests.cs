using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using DariaTech.Agent;
using DariaTech.Contracts;
using NUnit.Framework;
namespace DariaTech.Tests;

public sealed class DiskImageTests
{
 private static ManagedBackupDefinition Image(string disk)=>new("System-Image",[],"file:///backup/","test-only-passphrase",new(),30,[],null,DiskImage:new(disk));
 [Test]public void AnImageJobNamesOneWholeDiskAndNoOtherSource()
 {
  foreach(var disk in new[]{@"\\.\PhysicalDrive0",@"\\.\physicaldrive12","/dev/sda","/dev/nvme0n1","/dev/loop3","/dev/vda"})Assert.That(ConfigurationPolicy.Valid(Image(disk)),Is.True,disk);
  foreach(var disk in new[]{"",@"C:\",@"\\.\PhysicalDrive",@"\\.\PhysicalDrive0\..",@"\\.\PhysicalDrive1234",@"\\?\Volume{1}","/dev/","/dev/../etc/shadow","/dev/mapper/vg-root","/dev/sda;reboot","/dev/sda ","/etc/passwd","sda",@"\\server\share"})
   Assert.That(ConfigurationPolicy.Valid(Image(disk)),Is.False,disk);
  var image=Image("/dev/sda");
  Assert.That(ConfigurationPolicy.Valid(image with{Sources=["/etc"]}),Is.False);
  Assert.That(ConfigurationPolicy.Valid(image with{Filters=[new(false,"*.tmp")]}),Is.False,"a disk is always saved completely");
  Assert.That(ConfigurationPolicy.Valid(image with{Proxmox=new([101])}),Is.False);
  Assert.That(ConfigurationPolicy.Valid(image with{Saas=SaasTests.Office()}),Is.False);
  Assert.That(ConfigurationPolicy.Valid(image with{SourceMounts=[new("/mnt/share","nfs4","nas:/company")]}),Is.False);
  Assert.That(ConfigurationPolicy.Valid(image with{Adopted=true}),Is.False);
  Assert.That(ConfigurationPolicy.Valid(image with{RestoreOnly=true}),Is.True,"a recovery copy restores the image on another device");
 }
 [Test]public void OverwritingADiskNeedsItsOwnConfirmedCommand()
 {
  var now=DateTimeOffset.UtcNow;var selection=new DiskImageRestoreSelection(3,now.AddDays(-1),@"\\.\PhysicalDrive1",true);
  var command=new DeviceCommand(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),"7",RemoteAction.RestoreDiskImage,null,now,now.AddMinutes(10),DiskImageRestore:selection);
  Assert.That(CommandProtocol.Valid(command,command.DeviceId,now),Is.True);
  Assert.That(CommandProtocol.Valid(command with{DiskImageRestore=selection with{ConfirmOverwrite=false}},command.DeviceId,now),Is.False);
  Assert.That(CommandProtocol.Valid(command with{DiskImageRestore=selection with{TargetDisk=@"C:\"}},command.DeviceId,now),Is.False);
  Assert.That(CommandProtocol.Valid(command with{DiskImageRestore=selection with{ConfigurationRevision=0}},command.DeviceId,now),Is.False);
  Assert.That(CommandProtocol.Valid(command with{DiskImageRestore=selection with{Snapshot=now.AddDays(1)}},command.DeviceId,now),Is.False);
  Assert.That(CommandProtocol.Valid(command with{DiskImageRestore=null},command.DeviceId,now),Is.False);
  Assert.That(CommandProtocol.Valid(command with{Restore=new(now.AddDays(-1),["/etc"],"Folder")},command.DeviceId,now),Is.False);
  Assert.That(CommandProtocol.Valid(command with{Action=RemoteAction.RunBackup},command.DeviceId,now),Is.False,"no other action carries a disk target");
  Assert.That(CommandProtocol.Valid(command with{Action=RemoteAction.Restore,Restore=new(now.AddDays(-1),["/etc"],"Folder")},command.DeviceId,now),Is.False);
  var listing=new DeviceCommand(Guid.NewGuid(),Guid.NewGuid(),command.DeviceId,"0",RemoteAction.ListDisks,null,now,now.AddMinutes(5));
  Assert.That(CommandProtocol.Valid(listing,command.DeviceId,now),Is.True);
  Assert.That(CommandProtocol.Valid(listing with{LocalJobId="7"},command.DeviceId,now),Is.False);
  Assert.That(CommandProtocol.Valid(listing with{DiskImageRestore=selection},command.DeviceId,now),Is.False);
  Assert.That(DiskImagePolicy.ValidEntry(new(@"\\.\PhysicalDrive0","Samsung SSD",512110190592,true)),Is.True);
  Assert.That(DiskImagePolicy.ValidEntry(new("/dev/sda","Disk\n<script>",1,false)),Is.False);
  Assert.That(DiskImagePolicy.SameDisk(@"\\.\PHYSICALDRIVE1",@"\\.\PhysicalDrive1"),Is.True);
  Assert.That(DiskImagePolicy.SameDisk("/dev/SDA","/dev/sda"),Is.False);
 }
 [Test]public void ALinuxDiskIsFreeOnlyWhenNothingOnItIsInUse()
 {
  const string listing="""
  {"blockdevices":[
   {"name":"/dev/sda","type":"disk","fstype":null,"mountpoint":null,"children":[
    {"name":"/dev/sda1","type":"part","fstype":"vfat","mountpoint":"/boot/efi"},
    {"name":"/dev/sda2","type":"part","fstype":"ext4","mountpoint":"/"}]},
   {"name":"/dev/sdb","type":"disk","fstype":null,"mountpoint":null,"children":[
    {"name":"/dev/sdb1","type":"part","fstype":"ntfs","mountpoint":null},
    {"name":"/dev/sdb2","type":"part","fstype":null,"mountpoint":null}]},
   {"name":"/dev/sdc","type":"disk","fstype":null,"mountpoint":null,"children":[
    {"name":"/dev/sdc1","type":"part","fstype":"LVM2_member","mountpoint":null,"children":[
     {"name":"/dev/mapper/vg-data","type":"lvm","fstype":"ext4","mountpoint":null}]}]},
   {"name":"/dev/sdd","type":"disk","fstype":null,"mountpoint":null,"children":[
    {"name":"/dev/sdd1","type":"part","fstype":"swap","mountpoint":"[SWAP]"}]},
   {"name":"/dev/sde","type":"disk","fstype":null,"mountpoint":null,"children":[
    {"name":"/dev/sde1","type":"part","fstype":"zfs_member","mountpoint":null}]},
   {"name":"/dev/sdf","type":"disk","fstype":"ext4","mountpoint":"/srv/backup"},
   {"name":"/dev/sdg","type":"disk","fstype":null,"mountpoint":null},
   {"name":"/dev/sdh","type":"disk","fstype":"linux_raid_member","mountpoint":null,"children":[
    {"name":"/dev/md0","type":"raid1","fstype":"ext4","mountpoint":null}]},
   {"name":"/dev/loop7","type":"loop","fstype":null,"mountpoint":null,"ro":false},
   {"name":"/dev/sdi","type":"disk","fstype":null,"mountpoint":null,"ro":true},
   {"name":"/dev/sdj","type":"disk","fstype":null,"mountpoint":null,"ro":"1"},
   {"name":"/dev/sdk","type":"disk","fstype":null,"mountpoint":null,"ro":"0"},
   {"name":"/dev/sr0","type":"rom","fstype":null,"mountpoint":null}]}
  """;
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sda"),Is.False,"running system");
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sdb"),Is.True,"unmounted partitions only");
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sdc"),Is.False,"LVM on top");
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sdd"),Is.False,"swap");
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sde"),Is.False,"ZFS pool member");
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sdf"),Is.False,"mounted without a partition table");
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sdg"),Is.True,"empty disk");
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sdh"),Is.False,"RAID member");
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/loop7"),Is.True);
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sdi"),Is.False,"read-only");
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sdj"),Is.False,"read-only as older lsblk versions print it");
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sdk"),Is.True);
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sdb1"),Is.False,"a partition is not a disk");
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sr0"),Is.False);
  Assert.That(DiskImageWorkloads.LinuxDiskFree(listing,"/dev/sdz"),Is.False,"unknown disks count as in use");
  Assert.That(DiskImageWorkloads.LinuxDiskFree("not json","/dev/sdb"),Is.False);
  Assert.That(DiskImageWorkloads.LinuxDiskFree("{}","/dev/sdb"),Is.False);
 }
 [Test]public void WindowsDisksCountAsInUseUnlessTheQueryProvesOtherwise()
 {
  var check=DiskImageWorkloads.WindowsInUse("disk|0|1\r\ndisk|1|0\r\ndisk|2|0\r\ndisk|3|0\r\nused|0\r\nused|0\r\nbackup|3\r\n",2);
  Assert.That(check,Is.Not.Null);
  Assert.That(check!(@"\\.\PhysicalDrive0"),Is.True,"Windows runs on it");
  Assert.That(check(@"\\.\PHYSICALDRIVE1"),Is.False);
  Assert.That(check(@"\\.\PhysicalDrive2"),Is.False);
  Assert.That(check(@"\\.\PhysicalDrive3"),Is.True,"holds the backups");
  Assert.That(check(@"\\.\PhysicalDrive9"),Is.True,"not reported by Windows");
  Assert.That(check("/dev/sda"),Is.True);
  // The agent's own data lives on another disk than Windows.
  Assert.That(DiskImageWorkloads.WindowsInUse("disk|0|1\ndisk|1|0\nused|0\nused|1\n",2)!(@"\\.\PhysicalDrive1"),Is.True);
  Assert.That(DiskImageWorkloads.WindowsInUse("disk|0|1\ndisk|1|0\nused|0\n",2),Is.Null,"a drive of the agent could not be resolved");
  Assert.That(DiskImageWorkloads.WindowsInUse("disk|0|0\ndisk|1|0\nused|0\n",1),Is.Not.Null);
  Assert.That(DiskImageWorkloads.WindowsInUse("disk|0|0\ndisk|1|0\n",0),Is.Null,"no disk carries the running system");
  Assert.That(DiskImageWorkloads.WindowsInUse("Get-Disk : Access denied\n",1),Is.Null);
  Assert.That(DiskImageWorkloads.WindowsInUse("",1),Is.Null);
 }
 [Test]public void LocalBackupFoldersAreRecognizedAndImagesNeedTheirLocalPermissions()
 {
  Assert.That(DiskImageWorkloads.LocalFolder("s3://bucket/folder"),Is.Null);
  Assert.That(DiskImageWorkloads.LocalFolder(null),Is.Null);
  if(OperatingSystem.IsWindows())
  {
   Assert.That(DiskImageWorkloads.LocalFolder("file:///E:/Backups/PC%201/?option=1"),Is.EqualTo(@"E:\Backups\PC 1\"));
   Assert.That(DiskImageWorkloads.LocalFolder(@"file://E:\Backups"),Is.EqualTo(@"E:\Backups"));
   Assert.That(DiskImageWorkloads.LocalFolder("file://nas/share/folder"),Is.EqualTo(@"nas\share\folder"));
  }
  else Assert.That(DiskImageWorkloads.LocalFolder("file:///mnt/usb/Backups%20PC/?option=1"),Is.EqualTo("/mnt/usb/Backups PC/"));
  if(!(OperatingSystem.IsWindows()||OperatingSystem.IsLinux())){Assert.That(()=>DiskImageWorkloads.Authorize(new AgentOptions{ManageEngine=true}),Throws.InstanceOf<DiskImageRefusedException>());return;}
  Assert.DoesNotThrow(()=>DiskImageWorkloads.Authorize(new AgentOptions{ManageEngine=true}));
  Assert.That(()=>DiskImageWorkloads.Authorize(new AgentOptions()),Throws.InstanceOf<DiskImageRefusedException>().With.Property("Code").EqualTo("DiskImageNotAllowed"));
  Assert.That(()=>DiskImageWorkloads.Authorize(new AgentOptions{ManageEngine=true,AllowedFileSourceRoots=["/srv/customer"]}),Throws.InstanceOf<DiskImageRefusedException>(),"a device limited to folders does not hand out whole disks");
  Assert.That(()=>DiskImageWorkloads.Authorize(new AgentOptions{ManageEngine=true},true),Throws.InstanceOf<DiskImageRefusedException>().With.Property("Code").EqualTo("DiskImageRestoreNotAllowed"));
  Assert.That(()=>DiskImageWorkloads.Authorize(new AgentOptions{ManageEngine=true,AllowDiskImageRestore=true},true),Throws.InstanceOf<DiskImageRefusedException>(),"image restore needs remote actions as well");
  Assert.DoesNotThrow(()=>DiskImageWorkloads.Authorize(new AgentOptions{ManageEngine=true,AllowDiskImageRestore=true,AllowRemoteCommands=true},true));
  Assert.That(()=>new AgentOptions{ManageEngine=true,AllowDiskImageRestore=true,LinuxKeyFile="/protected/agent.key"}.Validate(),Throws.InstanceOf<InvalidOperationException>());
  // The engine shows the disk below a folder name of its own; the job identity keeps two image jobs apart.
  var job=Guid.Parse("11111111-2222-3333-4444-555555555555");
  if(OperatingSystem.IsWindows())Assert.That(DiskImageWorkloads.Source(new AgentOptions(),job,@"\\.\PhysicalDrive0"),Does.Match(@"^@[A-Za-z]:\\DariaTechImage\\11111111-2222-3333-4444-555555555555\|diskimage://\\\\\.\\PhysicalDrive0$"));
  else Assert.That(DiskImageWorkloads.Source(new AgentOptions(),job,"/dev/sda"),Is.EqualTo("@/DariaTechImage/11111111-2222-3333-4444-555555555555|diskimage:///dev/sda"));
 }

 // Real run against an engine built with the disk image module. The target disk is overwritten, so both disks
 // are named explicitly: throw-away test disks only (loop devices, attached virtual disks).
 [Test,Category("DiskImageEngine"),NonParallelizable]
 public async Task AWholeDiskIsBackedUpAndRestoredThroughTheAgent()
 {
  var dll=Environment.GetEnvironmentVariable("DARIATECH_IMAGE_ENGINE_DLL");var sourceDisk=Environment.GetEnvironmentVariable("DARIATECH_IMAGE_SOURCE_DISK");var targetDisk=Environment.GetEnvironmentVariable("DARIATECH_IMAGE_TARGET_DISK");
  if(string.IsNullOrWhiteSpace(dll)||string.IsNullOrWhiteSpace(sourceDisk)||string.IsNullOrWhiteSpace(targetDisk)){Assert.Ignore("Set DARIATECH_IMAGE_ENGINE_DLL (engine built with the disk image module: Duplicati.Server.dll or a published Duplicati.Server executable), DARIATECH_IMAGE_SOURCE_DISK and DARIATECH_IMAGE_TARGET_DISK (a test disk; it is overwritten)");return;}
  var dir=Path.Combine(Path.GetTempPath(),"dariatech-image-"+Guid.NewGuid());Directory.CreateDirectory(dir);
  var destination=Path.Combine(dir,"storage");Directory.CreateDirectory(destination);
  var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
  var password=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));var passphrase=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
  // A build output (.dll) is started through dotnet, a published engine (Duplicati.Server.exe) directly.
  var program=dll!.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)?"dotnet":dll;
  var start=new ProcessStartInfo(program){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false};
  foreach(var a in new[]{program=="dotnet"?dll:null,"--server-datafolder="+Path.Combine(dir,"engine-db"),"--webservice-interface=loopback","--webservice-port="+port,"--webservice-password="+password,"--webservice-api-only=true","--webservice-allowed-hostnames=localhost,127.0.0.1","--disable-update-check=true","--webservice-suppress-welcome-page=true"}.OfType<string>())start.ArgumentList.Add(a);
  start.Environment["DO_NOT_TRACK"]="1";start.Environment["AUTOUPDATER_Duplicati_SKIP_UPDATE"]="1";start.Environment["SETTINGS_ENCRYPTION_KEY"]=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
  using var server=Process.Start(start)!;var started=new TaskCompletionSource();var output=EngineStartWatch.Read(server,port,started);var error=server.StandardError.ReadToEndAsync();
  try
  {
   using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(40));using var client=new HttpClient{BaseAddress=new Uri($"http://127.0.0.1:{port}"),Timeout=TimeSpan.FromSeconds(60)};
   JsonDocument? auth=null;
   for(var i=0;i<300;i++)
   {
    try{using var response=await client.PostAsJsonAsync("/api/v1/auth/login",new{Password=password,RememberMe=false},ct.Token);if(response.IsSuccessStatusCode){auth=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct.Token));break;}}catch(HttpRequestException){}
    if(server.HasExited)Assert.Fail("Engine exited during startup");await Task.Delay(100,ct.Token);
   }
   await Task.WhenAny(started.Task,Task.Delay(TimeSpan.FromSeconds(30),ct.Token));
   Assert.That(auth,Is.Not.Null);using(auth!){client.DefaultRequestHeaders.Authorization=new("Bearer",DuplicatiAdapter.Get(auth!.RootElement,"AccessToken").GetString());}
   var key=Path.Combine(dir,"agent.key");await File.WriteAllTextAsync(key,Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),ct.Token);
   if(!OperatingSystem.IsWindows())File.SetUnixFileMode(key,UnixFileMode.UserRead|UnixFileMode.UserWrite);
   var options=new AgentOptions{EngineUrl=client.BaseAddress!.ToString(),StateDirectory=Path.Combine(dir,"agent"),LinuxKeyFile=key,ManageEngine=true};var state=new ProtectedState(options);state.Write("engine-credential.bin",password);
   // This test starts the engine itself, so the adapter talks to it without the checks that tie an installed
   // agent to the engine process it started. As in the agent's own cycle, reading the jobs signs the adapter in.
   using var adapter=new DuplicatiAdapter(options,state,new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false});Assert.That(await adapter.ReadJobs(ct.Token),Is.Empty);
   var device=Guid.NewGuid();var tenant=Guid.NewGuid();
   DeviceCommand Command(string job,RemoteAction action,DiskImageRestoreSelection? restore=null)=>new(Guid.NewGuid(),tenant,device,job,action,null,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddMinutes(5),DiskImageRestore:restore);

   // Test output only: the engine's own report explains why a finished task counts as failed.
   async Task Completed(long task,string job)
   {
    var receipt=await adapter.TaskReceipt(task,ct.Token);
    if(receipt.Status!="Completed")TestContext.Progress.WriteLine(Redact(await client.GetStringAsync("/api/v1/task/"+task,ct.Token),password,passphrase)+"\n"+await Report(client,job,ct.Token,password,passphrase));
    Assert.That(receipt.Status,Is.EqualTo("Completed"),receipt.ErrorCode);
   }

   // The device reports its disks; the test disks are free, so both can be chosen.
   var disks=(await adapter.ListDisks(Command("0",RemoteAction.ListDisks),ct.Token)).Disks!;
   var listedSource=disks.SingleOrDefault(x=>DiskImagePolicy.SameDisk(x.Path,sourceDisk!));var listedTarget=disks.SingleOrDefault(x=>DiskImagePolicy.SameDisk(x.Path,targetDisk!));
   Assert.That(listedSource,Is.Not.Null,"source disk is listed: "+string.Join(", ",disks.Select(x=>x.Path)));Assert.That(listedTarget,Is.Not.Null,"target disk is listed");
   Assert.That(listedTarget!.InUse,Is.False,"an unused disk can be a restore target");Assert.That(listedTarget.Bytes,Is.GreaterThanOrEqualTo(listedSource!.Bytes));
   TestContext.Progress.WriteLine("Disks: "+string.Join("; ",disks.Select(x=>$"{x.Path} {x.Bytes} inUse={x.InUse}")));

   var assignment=new ConfigurationAssignment(Guid.NewGuid(),1,new ManagedBackupDefinition("System-Image",[],new Uri(destination+Path.DirectorySeparatorChar).AbsoluteUri,passphrase,new(),30,[],null,DiskImage:new(sourceDisk!)));
   var id=await adapter.ApplyConfiguration(assignment,ct.Token);
   Assert.That(await adapter.ApplyConfiguration(assignment,ct.Token),Is.EqualTo(id));
   var backupTask=await adapter.Dispatch(Command(id,RemoteAction.RunBackup),options,ct.Token);await WaitTask(client,backupTask,ct.Token,password,passphrase);
   await Completed(backupTask,id);
   var run=(await adapter.ReadJobs(ct.Token)).Single(x=>x.LocalId==id).LastRun!;
   // Test output only: the engine's own report explains a warning or error (test disks, test passphrase).
   if(run.Status!=RunStatus.Success)TestContext.Progress.WriteLine(await Report(client,id,ct.Token,password,passphrase));
   Assert.That(run.Status,Is.EqualTo(RunStatus.Success),run.ErrorCode);Assert.That(run.Bytes,Is.GreaterThan(0));
   Assert.That(Directory.GetFiles(destination),Is.Not.Empty);Assert.That(Directory.GetFiles(destination).All(x=>x.EndsWith(".aes")),Is.True);
   var points=await adapter.ReadCatalog(Command(id,RemoteAction.ListRestorePoints),ct.Token);Assert.That(points.Points,Is.Not.Empty);
   var selection=new DiskImageRestoreSelection(1,points.Points[0].Time,targetDisk!,true);

   // Overwriting a disk stays off until it is allowed on the device itself.
   Assert.That(async()=>await adapter.Dispatch(Command(id,RemoteAction.RestoreDiskImage,selection),options,ct.Token),Throws.InstanceOf<DiskImageRefusedException>().With.Property("Code").EqualTo("DiskImageRestoreNotAllowed"));
   options.AllowRemoteCommands=true;options.AllowDiskImageRestore=true;
   Assert.That(async()=>await adapter.Dispatch(Command(id,RemoteAction.RestoreDiskImage,selection with{ConfigurationRevision=2}),options,ct.Token),Throws.InstanceOf<InvalidOperationException>(),"outdated configuration");
   Assert.That(async()=>await adapter.Dispatch(Command(id,RemoteAction.RestoreDiskImage,selection with{TargetDisk=OperatingSystem.IsWindows()?@"\\.\PhysicalDrive987":"/dev/dariatech-missing"}),options,ct.Token),
    Throws.InstanceOf<DiskImageRefusedException>().With.Property("Code").EqualTo("DiskImageTargetMissing"));
   Assert.That(async()=>await adapter.Dispatch(new DeviceCommand(Guid.NewGuid(),tenant,device,id,RemoteAction.Restore,new(points.Points[0].Time,["*"],"Folder"),DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddMinutes(5)),options,ct.Token),
    Throws.InstanceOf<InvalidOperationException>(),"an image is never restored as files");

   var restoreTask=await adapter.Dispatch(Command(id,RemoteAction.RestoreDiskImage,selection),options,ct.Token);await WaitTask(client,restoreTask,ct.Token,password,passphrase);
   await Completed(restoreTask,id);
   if(OperatingSystem.IsLinux())Assert.That(await Hash(targetDisk!,listedSource.Bytes,ct.Token),Is.EqualTo(await Hash(sourceDisk!,listedSource.Bytes,ct.Token)),"the restored disk equals the source byte for byte");

   // Disaster recovery: another installation only knows the destination and the passphrase (recovery copy,
   // no local database) and writes the image onto a disk.
   if(OperatingSystem.IsLinux())
   {
    await using(var wipe=new FileStream(targetDisk!,FileMode.Open,FileAccess.Write,FileShare.ReadWrite)){await wipe.WriteAsync(new byte[8<<20],ct.Token);await wipe.FlushAsync(ct.Token);}
    Assert.That(await Hash(targetDisk!,listedSource.Bytes,ct.Token),Is.Not.EqualTo(await Hash(sourceDisk!,listedSource.Bytes,ct.Token)));
   }
   var recovery=new ConfigurationAssignment(Guid.NewGuid(),4,assignment.Definition with{Name="Wiederherstellung",RestoreOnly=true});
   var recoveryId=await adapter.ApplyConfiguration(recovery,ct.Token);Assert.That(recoveryId,Is.Not.EqualTo(id));
   Assert.That(async()=>await adapter.Dispatch(Command(recoveryId,RemoteAction.RunBackup),options,ct.Token),Throws.InstanceOf<InvalidOperationException>(),"a recovery copy never backs up");
   var recoveryPoints=await adapter.ReadCatalog(Command(recoveryId,RemoteAction.ListRestorePoints),ct.Token);Assert.That(recoveryPoints.Points.Length,Is.EqualTo(points.Points.Length));
   var recoveryTask=await adapter.Dispatch(Command(recoveryId,RemoteAction.RestoreDiskImage,selection with{ConfigurationRevision=4,Snapshot=recoveryPoints.Points[0].Time}),options,ct.Token);await WaitTask(client,recoveryTask,ct.Token,password,passphrase);
   await Completed(recoveryTask,recoveryId);
   if(OperatingSystem.IsLinux())Assert.That(await Hash(targetDisk!,listedSource.Bytes,ct.Token),Is.EqualTo(await Hash(sourceDisk!,listedSource.Bytes,ct.Token)),"the recovery copy restores the same disk");
  }
  finally
  {
   if(!server.HasExited)server.Kill(true);await server.WaitForExitAsync();var log=await output;var errors=await error;
   if(TestContext.CurrentContext.Result.Outcome.Status==NUnit.Framework.Interfaces.TestStatus.Failed)TestContext.Progress.WriteLine(Tail(log)+Tail(errors));
   Directory.Delete(dir,true);
  }
  static string Tail(string text)=>text.Length>6000?text[^6000..]:text;
 }
 // Errors and warnings of the job's latest results, as the engine recorded them.
 private static async Task<string> Report(HttpClient client,string job,CancellationToken ct,params string[] secrets)
 {
  using var log=JsonDocument.Parse(await client.GetStringAsync($"/api/v1/backup/{job}/log?pagesize=3",ct));var text=new System.Text.StringBuilder();
  if(log.RootElement.ValueKind!=JsonValueKind.Array)return "";
  foreach(var entry in log.RootElement.EnumerateArray())
  {
   var message=DuplicatiAdapter.Get(entry,"Message").ToString();text.Append(DuplicatiAdapter.Get(entry,"Type")).Append(": ");
   try{using var result=JsonDocument.Parse(message);foreach(var name in new[]{"MainOperation","ParsedResult","Errors","Warnings"})text.Append(name).Append('=').Append(DuplicatiAdapter.Get(result.RootElement,name).ToString()).Append(' ');}
   catch(JsonException){text.Append(message.Length>3000?message[..3000]:message);}
   text.Append('\n');
  }
  return Redact(text.ToString(),secrets);
 }
 private static string Redact(string text,params string[] secrets){foreach(var secret in secrets)text=text.Replace(secret,"[REDACTED]");return text.Length>12000?text[..12000]:text;}
 private static async Task<string> Hash(string disk,long bytes,CancellationToken ct)
 {
  await using var stream=new FileStream(disk,FileMode.Open,FileAccess.Read,FileShare.ReadWrite,1<<20);using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
  var buffer=new byte[1<<20];var left=bytes;
  while(left>0){var read=await stream.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,left)),ct);if(read==0)break;sha.AppendData(buffer,0,read);left-=read;}
  Assert.That(left,Is.Zero,"disk shorter than expected");
  return Convert.ToHexString(sha.GetHashAndReset());
 }
 private static async Task WaitTask(HttpClient client,long id,CancellationToken ct,params string[] secrets)
 {
  while(true)
  {
   using var task=JsonDocument.Parse(await client.GetStringAsync("/api/v1/task/"+id,ct));var status=DuplicatiAdapter.Get(task.RootElement,"Status").GetString();
   if(status=="Completed")return;
   if(status=="Failed"){var detail=DuplicatiAdapter.Get(task.RootElement,"ErrorMessage")+" "+DuplicatiAdapter.Get(task.RootElement,"Exception");foreach(var secret in secrets)detail=detail.Replace(secret,"[REDACTED]");Assert.Fail("Engine task failed: "+detail);}
   await Task.Delay(500,ct);
  }
 }
}
