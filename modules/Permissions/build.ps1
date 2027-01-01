param(
    [Parameter(Mandatory=$true)]
    [string]$OutputDir
)
$ErrorActionPreference = 'Stop'
if ($OutputDir -notmatch '^[a-zA-Z]:[\\/]') { throw 'OutputDir must be a local absolute path.' }
$root = [IO.Path]::GetFullPath($OutputDir)
$stage = Join-Path $PSScriptRoot 'obj\smoke\build'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) {throw 'Windows .NET Framework x64 compiler unavailable.'}
[void][IO.Directory]::CreateDirectory($stage)
$sources = @('Inventory.cs','Detectors.cs','Analysis.cs','Access.cs','Shell.cs') | ForEach-Object {
    Join-Path $PSScriptRoot "Monitor\$_"
}
$sources += (Join-Path $PSScriptRoot 'Workspace.cs')
$opts = @('/nologo','/codepage:65001','/platform:x64','/optimize+','/warnaserror+','/r:System.Management.dll','/r:System.Web.Extensions.dll')
$testFile = Join-Path $stage 'MonitorTests.exe'
& $compiler @opts '/main:AgentPermissions.Tests' "/out:$testFile" @sources (Join-Path $PSScriptRoot 'Monitor\tests.cs')
if ($LASTEXITCODE) {throw 'Permissions test compilation failed'}
& $testFile
if ($LASTEXITCODE) {throw 'Permissions tests failed'}
$app = Join-Path $stage 'AgentPermissions.exe'
& $compiler @opts '/main:AgentPermissions.Program' '/target:winexe' '/r:System.Windows.Forms.dll' '/r:System.Drawing.dll' "/out:$app" @sources (Join-Path $PSScriptRoot 'Monitor\Program.cs')
if ($LASTEXITCODE) {throw 'Permissions monitor compilation failed'}
$probe = Join-Path $stage 'HubProbe.Shell.exe'
& $compiler @opts '/main:AgentPermissions.Shell' '/target:winexe' "/out:$probe" @sources
if ($LASTEXITCODE) {throw 'Shell probe compilation failed'}
$view = Join-Path $PSScriptRoot 'View\HubView.Permissions.csproj'
& dotnet.exe build $view -c Release --nologo -o $stage "-p:BaseIntermediateOutputPath=$stage\intermediate/" "-p:BaseOutputPath=$stage\bin/" -p:NuGetAudit=false
if ($LASTEXITCODE) {throw 'Permissions view compilation failed'}
foreach ($target in @('views\Permissions\HubView.Permissions.dll','tools\Permissions\AgentPermissions.exe','modules\HubProbe.Shell.exe')) {
    $dest = Join-Path $root $target
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
    Copy-Item -LiteralPath (Join-Path $stage ([IO.Path]::GetFileName($target))) -Destination $dest
}
