param([string]$Compiler="${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",[ValidatePattern('^\d+\.\d+\.\d+$')][string]$VersionOverride,
 # Private builds only: bundles the engine with the subscription-licensed provider modules so whole disks can be
 # backed up and restored as images. Such an installer is for your own devices and must never be published;
 # see docs/DISK_IMAGE.md and proprietary/LICENSE.
 [switch]$WithDiskImage)
$ErrorActionPreference='Stop'
Set-Location (Join-Path $PSScriptRoot '..')
$brand=Get-Content branding/product.json -Raw | ConvertFrom-Json
foreach ($value in $brand.PSObject.Properties.Value) { if ($value -is [string] -and ($value.Contains('"') -or $value.Contains("`n"))) { throw 'Unsafe branding value' } }
# Publish does not remove obsolete files. Recreate only these generated payload directories
# so a prior full/proprietary publish can never leak stale binaries into the OSS installer.
foreach ($generated in 'artifacts/windows/agent','artifacts/windows/engine','artifacts/windows/shadow-copy') {
 if(Test-Path $generated) {
  if((Get-Item $generated).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Generated payload directory cannot be a link'}
  Remove-Item $generated -Recurse -Force
 }
}
$version=([xml](Get-Content DariaTech/Agent/DariaTech.Agent.csproj)).Project.PropertyGroup.Version
if ($VersionOverride) { $version=$VersionOverride }
dotnet publish DariaTech/Agent/DariaTech.Agent.csproj -c Release -r win-x64 --self-contained true -p:Version=$version -o artifacts/windows/agent
if ($LASTEXITCODE) { throw 'Agent publish failed' }
$ossOnly=if($WithDiskImage){'false'}else{'true'}
dotnet publish Executables/Duplicati.Server/Duplicati.Server.csproj -c Release -r win-x64 --self-contained true -p:DariaTechOssOnly=$ossOnly -o artifacts/windows/engine
if ($LASTEXITCODE) { throw 'Engine publish failed' }
# Devices are managed from the Console only: the packaged engine serves a notice instead of the Duplicati web
# interface (with its remote-control and update settings). Only packaged files change, not engine code.
Remove-Item artifacts/windows/engine/webroot -Recurse -Force
Copy-Item DariaTech/Agent/local-ui artifacts/windows/engine/webroot -Recurse
if($WithDiskImage) {
 # A disk image of a running Windows is read from a shadow copy. The engine loads that support from
 # Duplicati.Library.WindowsModules.dll next to the program; publishing the server alone does not produce it.
 # As in the upstream packages, the loader project only carries these files; its own program is left out and
 # no file of the engine is replaced.
 dotnet publish Executables/Duplicati.WindowsModulesLoader/Duplicati.WindowsModulesLoader.csproj -c Release -r win-x64 --self-contained true -o artifacts/windows/shadow-copy
 if ($LASTEXITCODE) { throw 'Shadow copy module publish failed' }
 $modules=(Resolve-Path artifacts/windows/shadow-copy).Path
 foreach($file in Get-ChildItem $modules -Recurse -File | Where-Object { $_.Name -notlike 'Duplicati.WindowsModulesLoader.*' -and $_.Extension -ne '.pdb' }) {
  $target=Join-Path artifacts/windows/engine $file.FullName.Substring($modules.Length+1)
  if(!(Test-Path $target)){New-Item -ItemType Directory (Split-Path $target) -Force | Out-Null;Copy-Item $file.FullName $target}
 }
 foreach($required in 'Duplicati.Library.WindowsModules.dll','Vanara.PInvoke.VssApi.dll','ijwhost.dll'){if(!(Test-Path (Join-Path artifacts/windows/engine $required))){throw "Shadow copy support missing from the engine payload: $required"}}
}
$restricted=Get-ChildItem artifacts/windows/engine -Recurse -File | Where-Object { $_.Name -match '(?i)(Proprietary|Office365|GoogleWorkspace|DiskImage).*\.(dll|exe)$' }
if($WithDiskImage) {
 if(!($restricted | Where-Object { $_.Name -eq 'Duplicati.Proprietary.DiskImage.dll' })){throw 'Disk image module missing from the engine payload'}
 New-Item -ItemType Directory artifacts/windows/agent/legal -Force | Out-Null
 Copy-Item proprietary/LICENSE artifacts/windows/agent/legal/Duplicati-proprietary-LICENSE.txt
} elseif($restricted){throw 'Subscription-restricted binaries found in OSS payload'}
$cache=(dotnet nuget locals global-packages --list) -replace '^global-packages:\s*',''
foreach ($package in 'microsoft.netcore.app.runtime.win-x64','microsoft.aspnetcore.app.runtime.win-x64') {
 $root=Join-Path $cache $package
 $versionDirectory=Get-ChildItem $root -Directory | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
 if (!$versionDirectory) { throw "Runtime package not found: $package" }
 $legal=Join-Path 'artifacts/windows/agent/legal' $package
 New-Item -ItemType Directory $legal -Force | Out-Null
 $notices=Get-ChildItem $versionDirectory.FullName -File | Where-Object { $_.Name -match '^LICENSE\.TXT$|^THIRD-PARTY-NOTICES\.TXT$' }
 if (!$notices) { throw "Runtime license notices not found: $package" }
 $notices | Copy-Item -Destination $legal
}
@"
#define ProductName "$($brand.productName)"
#define CompanyName "$($brand.companyName)"
#define SupportUrl "$($brand.supportUrl)"
#define InstallerName "$($brand.installerName)"
#define InstallerImage "$($brand.installerImage)"
#define ServiceName "$($brand.windowsServiceName)"
#define ProductVersion "$version"
#define BrandBackground "$($brand.palette.sidebar)"
"@ | Set-Content deploy/windows/Branding.iss -Encoding UTF8
if (!(Test-Path $Compiler)) { throw 'Install Inno Setup 6 or supply -Compiler' }
& $Compiler deploy/windows/Setup.iss
if ($LASTEXITCODE) { throw 'Installer compilation failed' }
$file="artifacts/installer/$($brand.installerName).exe"
$info=[Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path $file))
$numericVersion="{0}.{1}.{2}.{3}" -f $info.FileMajorPart,$info.FileMinorPart,$info.FileBuildPart,$info.FilePrivatePart
if ($numericVersion -ne "$version.0") { throw "Installer PE version $numericVersion differs from compiled agent version $version.0" }
(Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant() | Set-Content "$file.sha256" -Encoding ASCII

"$version.0" | Set-Content artifacts/installer/agent-version.txt -Encoding ASCII
# The marker travels with the build output: release steps refuse an installer that carries the image module.
$marker='artifacts/installer/PRIVATE-BUILD-WITH-DISK-IMAGE.txt'
if($WithDiskImage){'Contains subscription-licensed provider modules (proprietary/LICENSE). For your own devices only; do not publish or pass on.' | Set-Content $marker -Encoding ASCII}
elseif(Test-Path $marker){Remove-Item $marker -Force}
