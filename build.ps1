[CmdletBinding()]
param([string]$OutputDir=(Join-Path $PSScriptRoot 'out\dev'),[switch]$Test)
$ErrorActionPreference='Stop'
if (-not [Environment]::Is64BitOperatingSystem -or $env:OS -ne 'Windows_NT'){throw 'Windows x64 is required.'}
$root=[IO.Path]::GetFullPath($OutputDir)
$app=Join-Path $root 'app'
[void][IO.Directory]::CreateDirectory($app)
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /target:winexe /platform:x64 /codepage:65001 /optimize+ /warnaserror+ /r:System.Windows.Forms.dll "/win32icon:$PSScriptRoot\assets\hub.ico" "/out:$root\AgentAccessHub.exe" "$PSScriptRoot\src\Start.cs"
if($LASTEXITCODE){throw 'Launcher build failed'}
foreach($module in 'ChatGPT','Permissions','Strata'){
    $options=@{}
    if($module -eq 'ChatGPT' -and $Test){$options.Test=$true}
    & (Join-Path $PSScriptRoot "modules\$module\build.ps1") -OutputDir $app @options
}
& "$PSScriptRoot\src\Review\build.ps1" -OutputDir $app
$core=Join-Path $app 'lib\StrataOps.Core.dll'
foreach($key in 'Pi','Claude','Dsh','Agy','Cua','Orca','Permissions','ChatGPT','Strata','Omp','Comfy'){
    dotnet publish "$PSScriptRoot\src\Probes\Adapter.csproj" -c Release "-p:Module=$key" "-p:CorePath=$core" -o "$app\modules" -v quiet --nologo
    if($LASTEXITCODE){throw "Adapter build failed ($key)"}
    Write-Host "Built HubProbe.$key"
}
dotnet publish "$PSScriptRoot\src\Host\AgentHub.csproj" -c Release -o $app -v quiet --nologo
if($LASTEXITCODE){throw 'Host build failed'}
if($Test){
    & "$PSScriptRoot\modules\Agents\test.ps1" -Modules "$app\modules"
    dotnet run --project "$PSScriptRoot\modules\Strata\OfflineChecks\OfflineChecks.csproj" -c Release
    if($LASTEXITCODE){throw 'Service compatibility checks failed'}
    $tests=Join-Path $PSScriptRoot 'out\protocol'
    dotnet publish "$PSScriptRoot\src\Tests\Tests.csproj" -c Release -o $tests --nologo
    if($LASTEXITCODE){throw 'Test build failed'}
    & "$tests\HubTests.exe"
    if($LASTEXITCODE){throw 'Test failed'}
}
Write-Host "Ready $root\AgentAccessHub.exe"
