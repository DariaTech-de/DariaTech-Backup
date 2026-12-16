using DariaTech.Contracts;
using DariaTech.Console.Api;
using DariaTech.Console.Data;
using DariaTech.Console.Security;
using DariaTech.Console.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
namespace DariaTech.Console.Pages;

[Authorize(Policy="Admin")]
public sealed class BackupEditModel(ManagementDb db,ISecretStore secrets,CommandSigning signer):PageModel
{
 [BindProperty]public Guid DeviceId {get;set;}
 [BindProperty]public Guid? ManagedJobId {get;set;}
 [BindProperty]public long Revision {get;set;}
 [BindProperty]public string Name {get;set;}="";
 [BindProperty]public string Provider {get;set;}="Files";
 [BindProperty]public string? SourceMounts {get;set;}
 [BindProperty]public string? ProxmoxGuestIds {get;set;}
 [BindProperty]public string? ImageDisk {get;set;}
 [BindProperty]public string? Sources {get;set;}="";
 [BindProperty]public string? TargetUrl {get;set;}="";
 [BindProperty]public string? Passphrase {get;set;}
 [BindProperty]public int KeepVersions {get;set;}=30;
 [BindProperty]public int RepeatHours {get;set;}=24;
 [BindProperty]public DayOfWeek[] Days {get;set;}=Enum.GetValues<DayOfWeek>();
 // German local time; converted to UTC with the offset valid on that date.
 [BindProperty]public DateTime? FirstRun {get;set;}
 // Allowed age of the last successful backup in hours; empty: derived from the schedule.
 [BindProperty]public int? MaxBackupAgeHours {get;set;}
 [BindProperty]public string? DirectoryTenant {get;set;}="";
 [BindProperty]public string? ClientId {get;set;}="";
 [BindProperty]public string? ClientSecret {get;set;}
 [BindProperty]public string? RefreshToken {get;set;}
 [BindProperty]public string? ServiceAccountJson {get;set;}
 [BindProperty]public string? AdminEmail {get;set;}="";
 [BindProperty]public string[] RootTypes {get;set;}=[];
 [BindProperty]public string[] UserTypes {get;set;}=[];
 [BindProperty]public string? AuthUsername {get;set;}="";
 [BindProperty]public string? AuthPassword {get;set;}
 [BindProperty]public string? AwsAccessKeyId {get;set;}="";
 [BindProperty]public string? AwsSecretKey {get;set;}
 [BindProperty]public string? S3Server {get;set;}="";
 [BindProperty]public string? S3Region {get;set;}="";
 [BindProperty]public string? SshFingerprint {get;set;}="";
 [BindProperty]public string? Excludes {get;set;}="";
 [BindProperty]public string? DestinationKey {get;set;}
 [BindProperty]public Guid? TemplateId {get;set;}
 [BindProperty]public string? DestinationMode {get;set;}="custom";
 public List<DestinationTemplate> Templates {get;private set;}=[];
 public DestinationForm.Parts Destination {get;private set;}=new("file","","","");
 public Dictionary<string,string> OptionValues {get;private set;}=new(StringComparer.OrdinalIgnoreCase);
 public HashSet<string> StoredSecrets {get;private set;}=new(StringComparer.OrdinalIgnoreCase);
 public Device Device {get;private set;}=null!;
 public string Platform {get;private set;}="";
 public bool IsMac=>Platform.StartsWith("osx",StringComparison.Ordinal)||Device?.OperatingSystem.Contains("Darwin",StringComparison.OrdinalIgnoreCase)==true||Device?.OperatingSystem.Contains("macOS",StringComparison.OrdinalIgnoreCase)==true;
 public bool IsWindows=>Platform.StartsWith("win",StringComparison.Ordinal)||Platform==""&&Device?.OperatingSystem.Contains("Windows",StringComparison.OrdinalIgnoreCase)==true;
 private async Task LoadPlatform()=>Platform=await db.Agents.Where(x=>x.DeviceId==DeviceId&&!x.Revoked).OrderByDescending(x=>x.Registered).Select(x=>x.Platform).FirstOrDefaultAsync()??"";
 public string? Error {get;private set;}
 public async Task<IActionResult> OnGetAsync(Guid deviceId,Guid? id,string provider="Files")
 {
  DeviceId=deviceId;ManagedJobId=id;
  if(await LoadPrevious() is {} previous)
  {
   Name=previous.Name;Sources=string.Join(Environment.NewLine,previous.Sources);TargetUrl=previous.TargetUrl;KeepVersions=previous.KeepVersions;
   FirstRun=previous.Schedule?.Start is {} start?Ui.ToLocal(start):null;
   MaxBackupAgeHours=await db.ManagedJobs.Where(x=>x.Id==ManagedJobId).Select(x=>x.MaxBackupAgeHours).SingleOrDefaultAsync();Days=previous.Schedule?.Days??Enum.GetValues<DayOfWeek>();RepeatHours=previous.Schedule?.RepeatHours??24;
   Provider=previous.DiskImage is not null?"DiskImage":previous.Proxmox is not null?"Proxmox":previous.SourceMounts is not null?"NAS":previous.Saas?.Provider.ToString()??"Files";
   ImageDisk=previous.DiskImage?.Disk;
   ProxmoxGuestIds=previous.Proxmox is {} guests?string.Join(',',guests.GuestIds):null;
   SourceMounts=previous.SourceMounts is {} mounts?string.Join(Environment.NewLine,mounts.Select(m=>m.MountPoint+"|"+m.FileSystemType+"|"+m.RemoteSource)):null;DirectoryTenant=previous.Saas?.DirectoryTenant??"";
   RootTypes=previous.Saas?.RootTypes??[];UserTypes=previous.Saas?.UserTypes??[];
   ClientId=previous.Saas?.Credentials.GetValueOrDefault(Provider=="Microsoft365"?"office365-client-id":"google-client-id")??"";
   AdminEmail=previous.Saas?.Credentials.GetValueOrDefault("google-admin-email")??"";
   AuthUsername=previous.BackendOptions.GetValueOrDefault("auth-username")??"";AwsAccessKeyId=previous.BackendOptions.GetValueOrDefault("aws-access-key-id")??"";
   S3Server=previous.BackendOptions.GetValueOrDefault("s3-server-name")??"";S3Region=previous.BackendOptions.GetValueOrDefault("s3-region")??"";SshFingerprint=previous.BackendOptions.GetValueOrDefault("ssh-fingerprint")??"";
   Excludes=string.Join(Environment.NewLine,previous.Filters.Where(x=>!x.Include).Select(x=>x.Expression));
   ShowDestination(previous);
  }
  else if(id is not null)return NotFound();
  else
  {
   var tenant=await db.Devices.Where(x=>x.Id==DeviceId).Select(x=>(Guid?)x.TenantId).SingleOrDefaultAsync();
   if(tenant is not null)Templates=await DestinationTemplates.For(db.DestinationTemplates,tenant.Value).ToListAsync();
   if(tenant is not null&&DestinationTemplates.Preferred(Templates,tenant.Value) is {} preferred){TemplateId=preferred.Id;DestinationMode="template";}
   Provider=provider;RootTypes=provider=="Microsoft365"?["Users","Groups","Sites"]:["Users","SharedDrives"];
   UserTypes=provider=="Microsoft365"?["Mailbox","Calendar","Contacts"]:["Gmail","Drive","Calendar"];
  }
  Device=await db.Devices.SingleOrDefaultAsync(x=>x.Id==DeviceId&&x.Active)??null!;
  if(Device is null)return NotFound();
  await LoadPlatform();return Page();
 }
 public async Task<IActionResult> OnPostAsync()
 {
  var previous=await LoadPrevious();
  if(ManagedJobId is not null&&previous is null)return NotFound();
  Device=await db.Devices.SingleOrDefaultAsync(x=>x.Id==DeviceId&&x.Active)??null!;if(Device is null)return NotFound();
  await LoadPlatform();
  var validBinding=ModelState.IsValid;
  Dictionary<string,string> storage;
  Templates=await DestinationTemplates.For(db.DestinationTemplates,Device.TenantId).ToListAsync();
  if(previous is null&&DestinationMode=="template")
  {
   // Saved destination: copy URL and options, then give this job its own folder below it.
   var template=Templates.SingleOrDefault(x=>x.Id==TemplateId);
   var customer=await db.Customers.Where(x=>x.TenantId==Device.TenantId).Select(x=>x.Number).SingleOrDefaultAsync()??"kunde";
   storage=template is null?new():DestinationTemplates.Options(secrets,template);
   TargetUrl=template is null?"":DestinationForm.Below(template.TargetUrl,customer,Device.Name,Name+"-"+Guid.NewGuid().ToString("N")[..6])??"";
   if(template is null||TargetUrl.Length==0)validBinding=false;
   DestinationKey=DestinationForm.Parse(TargetUrl).Key;
  }
  else if(!string.IsNullOrEmpty(DestinationKey))
  {
   // Destination picker: the URL and options come from the selected engine destination only.
   if(previous is not null)DestinationKey=DestinationForm.Parse(previous.TargetUrl).Key; // an existing backup chain keeps its destination
   var (url,options)=DestinationForm.Read(Request.Form,DestinationKey,previous?.BackendOptions);
   storage=options;TargetUrl=previous?.TargetUrl??url??"";
   if(DestinationCatalog.Find(DestinationKey) is null||TargetUrl.Length==0)validBinding=false;
  }
  else
  {
   storage=previous is null?new Dictionary<string,string>():new(previous.BackendOptions);
   Set(storage,"auth-username",AuthUsername);Set(storage,"auth-password",AuthPassword);
   Set(storage,"aws-access-key-id",AwsAccessKeyId);Set(storage,"aws-secret-access-key",AwsSecretKey);
   Set(storage,"s3-server-name",S3Server);Set(storage,"s3-region",S3Region);Set(storage,"ssh-fingerprint",SshFingerprint);
   if(Uri.TryCreate(TargetUrl,UriKind.Absolute,out var target)&&target.Scheme is "s3" or "webdav")storage["use-ssl"]="true";
  }
  SaasSource? cloud=null;
  if(Provider is not ("Files" or "NAS" or "Proxmox" or "DiskImage"))
  {
   if(!Enum.TryParse<SaasProvider>(Provider,out var kind)||!Enum.IsDefined(kind))validBinding=false;
   else
   {
    var credentials=previous?.Saas is {} old&&old.Provider==kind?new Dictionary<string,string>(old.Credentials):new();
    if(kind==SaasProvider.Microsoft365){Set(credentials,"office365-client-id",ClientId);Set(credentials,"office365-client-secret",ClientSecret);}
    else
    {
     Set(credentials,"google-admin-email",AdminEmail);
     if(!string.IsNullOrWhiteSpace(ServiceAccountJson)){credentials.Clear();credentials["google-admin-email"]=AdminEmail??"";credentials["google-service-account-json"]=ServiceAccountJson;}
     else if(!credentials.ContainsKey("google-service-account-json")){Set(credentials,"google-client-id",ClientId);Set(credentials,"google-client-secret",ClientSecret);Set(credentials,"google-refresh-token",RefreshToken);}
    }
    cloud=new(kind,DirectoryTenant??"",credentials,RootTypes,UserTypes);
   }
  }
  SourceMountRequirement[]? sourceMounts=null;ProxmoxSource? proxmox=null;
  if(Provider=="NAS")
  {
   var mounts=Lines(SourceMounts).Select(x=>x.Split('|')).ToArray();
   if(mounts.Length==0||mounts.Any(x=>x.Length!=3))validBinding=false;
   else sourceMounts=mounts.Select(x=>new SourceMountRequirement(x[0],x[1],x[2])).ToArray();
  }
  if(Provider=="Proxmox")
  {
   var ids=(ProxmoxGuestIds??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
   if(ids.Length==0||ids.Any(x=>!int.TryParse(x,out _)))validBinding=false;
   else proxmox=new(ids.Select(x=>int.Parse(x,System.Globalization.CultureInfo.InvariantCulture)).ToArray());
  }
  DiskImageSource? image=null;
  if(Provider=="DiskImage")
  {
   ImageDisk=ImageDisk?.Trim();
   if(!DiskImagePolicy.ValidDisk(ImageDisk))validBinding=false;else image=new(ImageDisk!);
  }
  var definition=new ManagedBackupDefinition(Name,cloud is null&&proxmox is null&&Provider!="DiskImage"?Lines(Sources):[],TargetUrl??"",
   string.IsNullOrEmpty(Passphrase)?previous?.Passphrase??"":Passphrase,storage,KeepVersions,
   // A disk image is always the whole disk; filters would leave holes in it.
   Provider=="DiskImage"?[]:(previous?.Filters.Where(x=>x.Include)??[]).Concat(Lines(Excludes).Select(x=>new BackupFilter(false,x))).ToArray(),FirstRun is {} first?new(Ui.FromLocal(first),RepeatHours,Days):null,cloud,sourceMounts,proxmox,DiskImage:image);
  // Remove all posted secret values before redisplaying any validation error.
  Passphrase=ClientSecret=RefreshToken=ServiceAccountJson=AuthPassword=AwsSecretKey=null;ModelState.Clear();
  if(!validBinding||!ConfigurationPolicy.Valid(definition))
  {
   Error=DestinationCatalog.Find(DestinationForm.Parse(definition.TargetUrl).Key) is {} t&&!DestinationCatalog.TransportSecure(DestinationForm.Parse(definition.TargetUrl).Key,storage)
    ?"Das Ziel ist ohne gesicherte Verbindung konfiguriert. Bitte TLS bzw. den Host-Key-Fingerprint angeben."
    :"Bitte Quelle, Ziel, Zugangsdaten, Verschlüsselung und Zeitplan prüfen.";
   ShowDestination(definition with{BackendOptions=storage.Where(x=>DestinationCatalog.Find(DestinationKey)?.Option(x.Key) is {Secret:false}).ToDictionary()});
   if(previous is not null)foreach(var key in previous.BackendOptions.Keys)if(DestinationCatalog.Find(DestinationKey)?.Option(key) is {Secret:true} o)StoredSecrets.Add(o.Name);
   return Page();
  }
  if(MaxBackupAgeHours is <1 or >8760){Error="Das zulässige Backup-Alter muss zwischen 1 und 8760 Stunden liegen (leer = aus dem Zeitplan).";return Page();}
  var result=ManagedJobId is {} id?await ConfigurationApi.Update(id,new(Revision,definition),db,secrets,HttpContext):await ConfigurationApi.Create(DeviceId,new(0,definition),db,secrets,HttpContext);
  if(result is IStatusCodeHttpResult {StatusCode:>=400}){Error="Die Konfiguration wurde abgelehnt. Bei einer geänderten Quelle, einem neuen Ziel oder Passwort bitte einen neuen Backup-Job anlegen.";return Page();}
  if(result is IValueHttpResult {Value:ManagedJob saved}){var job=await db.ManagedJobs.SingleAsync(x=>x.Id==saved.Id);job.MaxBackupAgeHours=MaxBackupAgeHours;await db.SaveChangesAsync();}
  return RedirectToPage("/Device",new{id=DeviceId});
 }
 // Folder browser: asks the agent for the sub-folders of a path (null = drives / root).
 public async Task<IActionResult> OnPostBrowseAsync(Guid deviceId,string? path)
 {
  var (command,error)=await CommandApi.RequestDeviceQuery(deviceId,RemoteAction.BrowseFolders,new CatalogRequest(null,string.IsNullOrWhiteSpace(path)?null:path.Trim()),null,db,signer,secrets,HttpContext);
  return new JsonResult(command is null?new{error}:new{id=command.Id});
 }
 // Disk picker for a whole-disk image: asks the agent which disks the device has.
 public async Task<IActionResult> OnPostDisksAsync(Guid deviceId)
 {
  var (command,error)=await CommandApi.RequestDeviceQuery(deviceId,RemoteAction.ListDisks,null,null,db,signer,secrets,HttpContext);
  return new JsonResult(command is null?new{error}:new{id=command.Id});
 }
 public static string DiskError(string? code)=>code switch
 {
  "DiskImageModuleMissing"=>"Der Agent auf diesem Gerät enthält das Image-Modul nicht. Dafür wird ein Agent-Paket benötigt, das mit Image-Modul gebaut wurde (siehe Dokumentation „Ganzer Datenträger“).",
  "DiskImageNotAllowed"=>"Auf diesem Gerät sind Datenträger-Images nicht möglich (nur Windows und Linux mit verwalteter Engine; nicht auf Geräten, die auf bestimmte Ordner beschränkt sind).",
  "DiskImageRestoreNotAllowed"=>"Die Image-Wiederherstellung ist auf dem Gerät nicht freigegeben. Sie wird bei der Installation des Agenten lokal erlaubt (Windows: /allowimagerestore=1, Linux: --allow-disk-image-restore).",
  "DiskImageEngineBusy"=>"Auf dem Gerät läuft gerade eine andere Sicherung oder Wiederherstellung. Bitte danach erneut starten.",
  "DiskImageTargetMissing"=>"Der gewählte Zieldatenträger ist am Gerät nicht (mehr) vorhanden. Bitte die Datenträger neu laden.",
  "DiskImageTargetInUse"=>"Der gewählte Zieldatenträger wird vom laufenden System verwendet und wird deshalb nicht überschrieben.",
  "DiskImageListFailed"=>"Das Gerät konnte seine Datenträger nicht auflisten.",
  "PolicyRejected"=>"Der Agent hat die Anfrage abgelehnt (lokale Richtlinie oder ältere Agent-Version).",
  _=>"Das Gerät konnte die Anfrage nicht ausführen.",
 };
 // Shows the stored passphrase of an existing job to an administrator; every view is audited.
 public async Task<IActionResult> OnPostPassphraseAsync()
 {
  if(!User.IsInRole("SuperAdmin")&&!User.IsInRole("Administrator"))return new JsonResult(new{error="Keine Berechtigung."});
  var previous=await LoadPrevious();if(previous is null)return NotFound();
  var job=await db.ManagedJobs.SingleAsync(x=>x.Id==ManagedJobId&&x.DeviceId==DeviceId);
  ManagementApi.Audit(db,HttpContext,job.TenantId,"backup.passphrase-viewed",job.Id);await db.SaveChangesAsync();
  Response.Headers.CacheControl="no-store";return new JsonResult(new{passphrase=previous.Passphrase});
 }
 // Connection test with the destination exactly as it would be saved (stored secrets are reused for an existing job).
 public async Task<IActionResult> OnPostTestDestinationAsync(bool createFolder)
 {
  var previous=await LoadPrevious();
  var device=await db.Devices.SingleOrDefaultAsync(x=>x.Id==DeviceId&&x.Active);if(device is null)return NotFound();
  string? url;Dictionary<string,string> options;
  if(previous is null&&DestinationMode=="template")
  {
   var template=await DestinationTemplates.For(db.DestinationTemplates,device.TenantId).SingleOrDefaultAsync(x=>x.Id==TemplateId);if(template is null)return new JsonResult(new{error="Speicherziel nicht gefunden."});
   // Test where the job will actually write: the customer/device folder below the template (the job gets its
   // own sub-folder there). Testing only the template's base folder would not show missing rights below it.
   var customer=await db.Customers.Where(x=>x.TenantId==device.TenantId).Select(x=>x.Number).SingleOrDefaultAsync()??"kunde";
   url=DestinationForm.Below(template.TargetUrl,customer,device.Name);options=DestinationTemplates.Options(secrets,template);
  }
  else
  {
   var key=previous is null?DestinationKey??"":DestinationForm.Parse(previous.TargetUrl).Key;
   (url,options)=DestinationForm.Read(Request.Form,key,previous?.BackendOptions);
   if(previous is not null)url=previous.TargetUrl;
  }
  if(url is null)return new JsonResult(new{error="Bitte das Ziel vollständig angeben."});
  var (command,error)=await CommandApi.RequestDeviceQuery(DeviceId,RemoteAction.TestDestination,null,new DestinationTest(url,options,createFolder),db,signer,secrets,HttpContext);
  return new JsonResult(command is null?new{error}:new{id=command.Id});
 }
 public async Task<IActionResult> OnGetQueryAsync(Guid deviceId,Guid id)
 {
  var c=await db.Commands.SingleOrDefaultAsync(x=>x.Id==id&&x.DeviceId==deviceId&&x.JobId==null);if(c is null)return NotFound();
  if(c.Status=="Pending"&&c.Expires<=DateTimeOffset.UtcNow)return new JsonResult(new{done=true,ok=false,message="Das Gerät hat nicht geantwortet. Ist es online und sind Fernbefehle auf dem Gerät freigegeben?"});
  if(c.Status is "Pending" or "Accepted")return new JsonResult(new{done=false});
  if(c.Action==RemoteAction.BrowseFolders)
  {
   if(c.Status!="Completed"||c.EncryptedCatalog is null)return new JsonResult(new{done=true,ok=false,message="Der Ordner ist auf dem Gerät nicht verfügbar oder geschützt. Auf einem Mac braucht der Agent dafür „Festplattenvollzugriff“ (siehe Geräteseite)."});
   var catalog=System.Text.Json.JsonSerializer.Deserialize<RestoreCatalog>(secrets.Unprotect(c.TenantId,$"catalog:{c.Id}",c.EncryptedCatalog))!;
   ManagementApi.Audit(db,HttpContext,c.TenantId,"device.folders-viewed",c.Id);await db.SaveChangesAsync();
   return new JsonResult(new{done=true,ok=true,folders=catalog.Files.Select(x=>x.Path),truncated=catalog.Truncated});
  }
  if(c.Action==RemoteAction.ListDisks)
  {
   if(c.Status!="Completed"||c.EncryptedCatalog is null)return new JsonResult(new{done=true,ok=false,message=DiskError(c.ErrorCode)});
   var listing=System.Text.Json.JsonSerializer.Deserialize<RestoreCatalog>(secrets.Unprotect(c.TenantId,$"catalog:{c.Id}",c.EncryptedCatalog))!;
   return new JsonResult(new{done=true,ok=true,disks=(listing.Disks??[]).Select(x=>new{path=x.Path,name=x.Name,size=Ui.Size(x.Bytes),inUse=x.InUse})});
  }
  return new JsonResult(new{done=true,ok=c.Status=="Completed",code=c.ErrorCode,detail=c.Detail,message=c.Status=="Completed"?"Verbindung erfolgreich: Der Agent erreicht das Ziel mit diesen Zugangsdaten.":c.ErrorCode switch
  {
   "DestinationFolderMissing"=>"Der Zielordner existiert noch nicht. Sie können ihn beim Test anlegen lassen.",
   "DestinationHostKeyMismatch"=>"Der Server meldet einen anderen Host-Key. Prüfen Sie ihn und tragen Sie ihn als Fingerprint ein, wenn er stimmt.",
   "DestinationCertificateInvalid"=>"Das TLS-Zertifikat des Servers ist ungültig.",
   "PolicyRejected"=>"Der Agent hat den Test abgelehnt (lokale Richtlinie oder ältere Agent-Version).",
   _=>"Das Ziel ist nicht erreichbar oder die Zugangsdaten stimmen nicht.",
  }});
 }
 private async Task<ManagedBackupDefinition?> LoadPrevious()
 {
  if(ManagedJobId is not {} id)return null;
  var job=await db.ManagedJobs.SingleOrDefaultAsync(x=>x.Id==id&&x.DeviceId==DeviceId);if(job is null)return null;
  if(HttpContext.Request.Method=="GET")Revision=job.LatestRevision;
  var revision=await db.ConfigurationRevisions.SingleAsync(x=>x.ManagedJobId==id&&x.Revision==job.LatestRevision);
  return ConfigurationApi.Read(secrets,revision);
 }
 private void ShowDestination(ManagedBackupDefinition d)
 {
  Destination=DestinationForm.Parse(d.TargetUrl);DestinationKey=Destination.Key;
  var type=DestinationCatalog.Find(Destination.Key);
  foreach(var (key,value) in d.BackendOptions)
   if(type?.Option(key) is {} o){if(o.Secret)StoredSecrets.Add(o.Name);else OptionValues[o.Name]=value;}
 }
 private static string[] Lines(string? text)=>(text??"").Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
 private static void Set(Dictionary<string,string> destination,string key,string? value){if(!string.IsNullOrEmpty(value))destination[key]=value;}
}
