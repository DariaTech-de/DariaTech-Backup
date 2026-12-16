# Destructive only inside an ephemeral elevated GitHub runner: creates, overwrites and removes virtual test disks.
# Proves on real Windows what cannot be tested elsewhere: a whole GPT disk with an EFI, a reserved, an NTFS and a
# recovery partition is backed up from a shadow copy through the agent, restored onto a second disk whose volume
# is in use, and restored once more through a recovery copy. The restored disk must carry the same partition
# table and identifiers, a clean file system and identical files.
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true'){throw 'The disk image test requires an ephemeral GitHub Actions runner'}
Set-Location (Join-Path $PSScriptRoot '../../..')
# The engine under test is the payload of the private installer, so the test covers what gets installed.
$engine=Join-Path (Get-Location) 'artifacts/windows/engine/Duplicati.Server.exe'
foreach($required in 'Duplicati.Server.exe','Duplicati.Proprietary.DiskImage.dll','Duplicati.Library.WindowsModules.dll'){
 if(!(Test-Path (Join-Path (Split-Path $engine) $required))){throw "Run scripts/build-windows-installer.ps1 -WithDiskImage first: $required is missing"}
}
$work=Join-Path $env:RUNNER_TEMP ('dariatech-image-'+[Guid]::NewGuid());New-Item -ItemType Directory $work|Out-Null
$sourceFile=Join-Path $work 'source.vhdx';$targetFile=Join-Path $work 'target.vhdx'
function Invoke-DiskPart([string[]]$commands) {
 $script=Join-Path $work 'diskpart.txt';$commands|Set-Content $script -Encoding ASCII
 $output=& diskpart.exe /s $script
 if($LASTEXITCODE){throw "diskpart failed: $($commands -join '; ')`n$($output -join "`n")"}
}
function New-TestDisk([string]$file) {
 Invoke-DiskPart @("create vdisk file=`"$file`" maximum=2048 type=expandable","attach vdisk")
 $number=(Get-DiskImage -ImagePath $file).Number
 if($null -eq $number){throw "Attached test disk not found: $file"}
 Set-Disk -Number $number -IsOffline $false -ErrorAction SilentlyContinue;Set-Disk -Number $number -IsReadOnly $false -ErrorAction SilentlyContinue
 Initialize-Disk -Number $number -PartitionStyle GPT
 return $number
}
function Get-Layout([int]$number) {
 Get-Partition -DiskNumber $number|Sort-Object Offset|ForEach-Object{'{0}|{1}|{2}|{3}' -f $_.Offset,$_.Size,$_.GptType,$_.Guid}
}
function Get-Files([string]$root) {
 # Windows keeps its own protected folders on every volume; they are neither readable nor part of the comparison.
 Get-ChildItem $root -Force|Where-Object{$_.Name -notin 'System Volume Information','$RECYCLE.BIN'}|ForEach-Object{if($_.PSIsContainer){Get-ChildItem -LiteralPath $_.FullName -Recurse -File -Force}else{$_}}|
  ForEach-Object{'{0}|{1}' -f $_.FullName.Substring($root.Length),(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}|Sort-Object
}
try {
 # Source: the layout of a Windows system disk (the reserved partition comes with the GPT initialization).
 $source=New-TestDisk $sourceFile
 New-Partition -DiskNumber $source -Size 100MB -GptType '{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}'|Out-Null
 $data=New-Partition -DiskNumber $source -Size 1400MB -AssignDriveLetter
 Format-Volume -Partition $data -FileSystem NTFS -NewFileSystemLabel 'Windows' -Confirm:$false|Out-Null
 $recovery=New-Partition -DiskNumber $source -UseMaximumSize -GptType '{de94bba4-06d1-4d40-a16a-bfd50179d6ac}'
 # Windows gives a recovery partition no volume path; formatting it is a bonus, the partition itself is what counts.
 try{Format-Volume -Partition $recovery -FileSystem NTFS -NewFileSystemLabel 'Recovery' -Confirm:$false|Out-Null}catch{Write-Host 'Recovery partition stays unformatted'}
 $data=Get-Partition -DiskNumber $source -PartitionNumber $data.PartitionNumber;$root="$($data.DriveLetter):\"
 New-Item -ItemType Directory (Join-Path $root 'Users\Test\Documents'),(Join-Path $root 'Windows\System32')|Out-Null
 [IO.File]::WriteAllText((Join-Path $root 'Users\Test\Documents\Brief.txt'),'Wichtige Daten äöü')
 $bytes=New-Object byte[] (24MB);[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
 [IO.File]::WriteAllBytes((Join-Path $root 'Windows\System32\ntoskrnl.exe'),$bytes)
 1..200|ForEach-Object{[IO.File]::WriteAllText((Join-Path $root "Users\Test\Documents\Datei-$_.txt"),"Inhalt $_ "*50)}
 $expectedFiles=Get-Files $root;$expectedLayout=Get-Layout $source;$expectedDisk=(Get-Disk -Number $source).Guid;$dataGuid=$data.Guid
 if($expectedFiles.Count -lt 202 -or $expectedLayout.Count -lt 4){throw 'Source test disk was not prepared as expected'}
 # Target: a disk that was used before, with a mounted volume, as a replacement disk often is.
 $target=New-TestDisk $targetFile
 $old=New-Partition -DiskNumber $target -UseMaximumSize -AssignDriveLetter
 Format-Volume -Partition $old -FileSystem NTFS -NewFileSystemLabel 'Alt' -Confirm:$false|Out-Null
 $old=Get-Partition -DiskNumber $target -PartitionNumber $old.PartitionNumber;[IO.File]::WriteAllText("$($old.DriveLetter):\alt.txt",'alter Inhalt')
 Write-Host "Source disk $source ($root), target disk $target"
 Write-Host ($expectedLayout -join "`n")

 $env:DARIATECH_IMAGE_ENGINE_DLL=$engine
 $env:DARIATECH_IMAGE_SOURCE_DISK="\\.\PHYSICALDRIVE$source";$env:DARIATECH_IMAGE_TARGET_DISK="\\.\PHYSICALDRIVE$target"
 # The engine and the agent start Windows PowerShell; it must not inherit this PowerShell's module path.
 $modulePath=$env:PSModulePath
 try {
  $env:PSModulePath=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\Modules'
  dotnet test DariaTech/Tests/DariaTech.Tests.csproj -c Release --no-build --filter 'Category=DiskImageEngine' --logger 'console;verbosity=detailed'
  $result=$LASTEXITCODE
 } finally { $env:PSModulePath=$modulePath }
 if($result){throw 'Disk image backup and restore through the agent failed'}

 # Only one disk with this identity may be online: detach the source, then read the restored disk.
 Invoke-DiskPart @("select vdisk file=`"$sourceFile`"","detach vdisk")
 Update-HostStorageCache
 $restored=(Get-DiskImage -ImagePath $targetFile).Number
 Set-Disk -Number $restored -IsOffline $false -ErrorAction SilentlyContinue;Set-Disk -Number $restored -IsReadOnly $false -ErrorAction SilentlyContinue
 Update-HostStorageCache
 $disk=Get-Disk -Number $restored
 if($disk.PartitionStyle -ne 'GPT' -or $disk.Guid -ne $expectedDisk){throw "Restored disk identity differs: $($disk.PartitionStyle) $($disk.Guid), expected $expectedDisk"}
 $layout=Get-Layout $restored
 if(Compare-Object $expectedLayout $layout){throw "Restored partition table differs:`n$($layout -join "`n")`nexpected:`n$($expectedLayout -join "`n")"}
 $volume=Get-Partition -DiskNumber $restored|Where-Object{$_.Guid -eq $dataGuid}
 if(!$volume){throw 'Restored Windows partition not found'}
 # A partition without a drive letter reports the character 0.
 if("$($volume.DriveLetter)" -notmatch '^[A-Za-z]$'){$volume|Add-PartitionAccessPath -AssignDriveLetter;$volume=Get-Partition -DiskNumber $restored -PartitionNumber $volume.PartitionNumber}
 if("$($volume.DriveLetter)" -notmatch '^[A-Za-z]$'){throw 'Restored Windows volume could not be mounted'}
 $restoredRoot="$($volume.DriveLetter):\"
 $scan=Repair-Volume -DriveLetter $volume.DriveLetter -Scan
 if("$scan" -ne 'NoErrorsFound'){throw "Restored file system is not clean: $scan"}
 $files=Get-Files $restoredRoot
 if(Compare-Object $expectedFiles $files){throw "Restored files differ: $(@(Compare-Object $expectedFiles $files).Count) differences"}
 if(Test-Path (Join-Path $restoredRoot 'alt.txt')){throw 'Old content of the target disk survived'}
 Write-Host "PASS: shadow-copy image of a GPT disk, restore onto a used disk and through a recovery copy; identical disk and partition identifiers, clean NTFS, $($files.Count) identical files."
} finally {
 foreach($file in $sourceFile,$targetFile){
  if(Test-Path $file){try{Invoke-DiskPart @("select vdisk file=`"$file`"","detach vdisk")}catch{}}
 }
 Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
