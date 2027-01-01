[CmdletBinding()]
param([string]$OutputDir=(Join-Path $PSScriptRoot 'out\dev'),[switch]$Test,
      [ValidateSet('Strata','Comfy','Omp')][string[]]$WithoutService=@())
$ErrorActionPreference='Stop'
if (-not [Environment]::Is64BitOperatingSystem -or $env:OS -ne 'Windows_NT'){throw 'Windows x64 is required.'}
$root=[IO.Path]::GetFullPath($OutputDir)
$app=Join-Path $root 'app'
if ($WithoutService.Count -and (Test-Path -LiteralPath $app)) {
    throw 'Partial builds require a fresh OutputDir to avoid stale modules.'
}
if (Test-Path -LiteralPath "$app\tools\Strata\llm.dll") {
    throw 'Old service CLI files found. Choose a fresh OutputDir to avoid a mixed build.'
}
[void][IO.Directory]::CreateDirectory($app)
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /target:winexe /platform:x64 /codepage:65001 /optimize+ /warnaserror+ /r:System.Windows.Forms.dll "/win32icon:$PSScriptRoot\assets\hub.ico" "/out:$root\AgentAccessHub.exe" "$PSScriptRoot\src\Start.cs"
if($LASTEXITCODE){throw 'Launcher build failed'}
foreach($module in 'ChatGPT','Permissions','Strata'){
    if ($module -in $WithoutService) { continue }
    $options=@{}
    if($module -eq 'Strata' -and $WithoutService.Count){$options.ViewOnly=$true}
    if($module -eq 'ChatGPT' -and $Test){$options.Test=$true}
    & (Join-Path $PSScriptRoot "modules\$module\build.ps1") -OutputDir $app @options
}
& "$PSScriptRoot\src\Review\build.ps1" -OutputDir $app
foreach($service in 'Comfy','Omp'){
    if ($service -in $WithoutService) { continue }
    dotnet publish "$PSScriptRoot\modules\$service\View\HubView.$service.csproj" -c Release -o "$app\views\$service" -v quiet --nologo
    if($LASTEXITCODE){throw "View build failed ($service)"}
}
if ('Comfy' -notin $WithoutService) {
    dotnet publish "$PSScriptRoot\modules\Comfy\Check\ComfyCheck.csproj" -c Release -o "$app\tools\Comfy" -v quiet --nologo
    if($LASTEXITCODE){throw 'Comfy preflight build failed'}
}
if ('Strata' -notin $WithoutService -and 'Comfy' -notin $WithoutService) {
    & "$PSScriptRoot\modules\Coordination\build.ps1" -OutputDir $app -Test:$Test
}
foreach($key in 'Pi','Claude','Dsh','Agy','Cua','Orca','Permissions','ChatGPT','Strata','Omp','Comfy'){
    if ($key -in $WithoutService) { continue }
    dotnet publish "$PSScriptRoot\src\Probes\Adapter.csproj" -c Release "-p:Module=$key" "-p:ViewRoot=$app\views" -o "$app\modules" -v quiet --nologo
    if($LASTEXITCODE){throw "Adapter build failed ($key)"}
    Write-Host "Built HubProbe.$key"
}
dotnet publish "$PSScriptRoot\src\Host\AgentHub.csproj" -c Release -o $app -v quiet --nologo
if($LASTEXITCODE){throw 'Host build failed'}
if($Test){
    & "$PSScriptRoot\modules\Agents\test.ps1" -Modules "$app\modules"
    if (!$WithoutService.Count) {
        dotnet run --project "$PSScriptRoot\modules\Strata\OfflineChecks\OfflineChecks.csproj" -c Release
        if($LASTEXITCODE){throw 'Service compatibility checks failed'}
    } else { Write-Host 'Partial build: cross-service CLI and integration suite omitted.' }
    $tests=Join-Path $PSScriptRoot 'out\protocol'
    dotnet publish "$PSScriptRoot\src\Tests\Tests.csproj" -c Release -o $tests --nologo
    if($LASTEXITCODE){throw 'Test build failed'}
    & "$tests\HubTests.exe"
    if($LASTEXITCODE){throw 'Test failed'}
}
Write-Host "Ready $root\AgentAccessHub.exe"
