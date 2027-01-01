param([Parameter(Mandatory)][string]$OutputDir)
$ErrorActionPreference='Stop'
$folder=Join-Path $OutputDir 'tools\Review'
$generated=Join-Path $PSScriptRoot '..\Host\obj'
foreach($dir in $folder,$generated){ [void][IO.Directory]::CreateDirectory($dir) }
$target=Join-Path $folder 'HubReview.exe'
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$permissions=Join-Path $PSScriptRoot '..\..\modules\Permissions'
$chat=Join-Path $PSScriptRoot '..\..\modules\ChatGPT'
$files=@("$PSScriptRoot\Contract.cs","$PSScriptRoot\ReviewWorker.cs","$permissions\Workspace.cs","$chat\ReadOnlyCheck.cs")
foreach($part in 'Access','Analysis','Detectors','Inventory','Shell'){ $files+="$permissions\Monitor\$part.cs" }
foreach($part in 'Model','PackageLocator','PackageActivation','ProcessInspector','UacPolicy'){ $files+="$chat\launcher\$part.cs" }
& $compiler /nologo /langversion:5 /target:winexe /main:ReviewWorker /platform:x64 /codepage:65001 /optimize+ /debug- /warnaserror+ /define:HUB_READONLY,HUB_ELEVATED_CHECK /r:System.Management.dll /r:System.Web.Extensions.dll /r:System.Xml.dll "/win32icon:$PSScriptRoot\..\..\assets\hub.ico" "/out:$target" @files
if($LASTEXITCODE){ throw 'Read-only review worker build failed' }
$digest=(Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
[IO.File]::WriteAllText((Join-Path $generated 'ReviewDigest.g.cs'),('internal static class ReviewDigest { internal const string Value="'+$digest+'"; }'),[Text.UTF8Encoding]::new($false))
