[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDir)
$ErrorActionPreference = 'Stop'
if ($OutputDir -notmatch '^(?:[A-Za-z]:[\\/]|\\\\)') { throw 'OutputDir must be absolute.' }
$OutputDir = [IO.Path]::GetFullPath($OutputDir)
$view = Join-Path $OutputDir 'views\Strata'
$cli = Join-Path $OutputDir 'tools\Strata'
$lib = Join-Path $OutputDir 'lib'
function Build-StrataProject([string]$project, [string]$target) {
    dotnet publish (Join-Path $PSScriptRoot $project) -c Release -o $target --nologo
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $project ($LASTEXITCODE)" }
}
Build-StrataProject 'StrataPanel\HubView.Strata.csproj' $view
Build-StrataProject 'StrataCtl\StrataCtl.csproj' $cli
[void][IO.Directory]::CreateDirectory($lib)
$core = Join-Path $view 'StrataOps.Core.dll'
if ((Get-FileHash -LiteralPath $core).Hash -ne (Get-FileHash -LiteralPath (Join-Path $cli 'StrataOps.Core.dll')).Hash) {
    throw 'The view and CLI must share the same version of Core.'
}
Copy-Item -LiteralPath $core -Destination $lib -Force
