[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDir, [switch]$Test)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($OutputDir -notmatch '^[a-zA-Z]:[\\/]') { throw 'OutputDir must be a local absolute path.' }
$target = [IO.Path]::GetFullPath($OutputDir)
$tools = Join-Path $target 'tools\ChatGPT'
$views = Join-Path $target 'views\ChatGPT'
$work = Join-Path $PSScriptRoot 'obj\pack'
foreach ($folder in $tools, $views, $work) { [void][IO.Directory]::CreateDirectory($folder) }
$csc = Join-Path ([Environment]::GetFolderPath('Windows')) 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not [IO.File]::Exists($csc)) { throw 'Install the x64 .NET Framework 4.x developer tools.' }

function Invoke-FrameworkBuild([string[]]$Options) {
    & $csc /nologo /langversion:5 /optimize+ /debug- /codepage:65001 /platform:x64 /warnaserror /reference:System.Drawing.dll @Options
    if ($LASTEXITCODE -ne 0) { throw "Framework compiler exit $LASTEXITCODE" }
}

Push-Location -LiteralPath $PSScriptRoot
try {
    Invoke-FrameworkBuild @('/target:exe',"/out:$work\MakeIcon.exe",'scripts\MakeIcon.cs','launcher\Artwork.cs')
    & "$work\MakeIcon.exe" "$work\Launcher.ico"
    if ($LASTEXITCODE -ne 0) { throw 'Icon generation failed.' }
    $sources = @('/reference:System.Windows.Forms.dll','/reference:System.Management.dll','/reference:System.Xml.dll')
    if ($Test) {
        $smoke = Join-Path $PSScriptRoot 'obj\smoke'
        [void][IO.Directory]::CreateDirectory($smoke)
        Invoke-FrameworkBuild ($sources + @('/target:exe','/main:AdminLauncher.Tests',"/out:$smoke\Checks.exe",'launcher\*.cs','tests\*.cs'))
        & "$smoke\Checks.exe"
        if ($LASTEXITCODE -ne 0) { throw 'Launcher checks failed.' }
        Invoke-FrameworkBuild @('/target:exe','/define:HUB_READONLY,HUB_ELEVATED_CHECK',"/out:$smoke\ReadOnly.exe",
            '/r:System.Management.dll','/r:System.Web.Extensions.dll','/r:System.Xml.dll',
            'ReadOnlyCheck.cs','launcher\Model.cs','launcher\ProcessInspector.cs','launcher\PackageLocator.cs',
            'launcher\PackageActivation.cs','launcher\UacPolicy.cs','tests\ReadOnlyCheckTests.cs')
        & "$smoke\ReadOnly.exe"
        if ($LASTEXITCODE -ne 0) { throw 'Read-only checks failed.' }
    }

    $helper = Join-Path $work 'ChatGPTAdminLauncher.exe'
    Invoke-FrameworkBuild ($sources + @('/target:winexe',"/win32icon:$work\Launcher.ico",
        '/win32manifest:launcher\Launcher.manifest',"/out:$helper",'launcher\*.cs'))
    # Append only the audited standard-user health application, never machine state.
    Add-Type -AssemblyName System.IO.Compression
    $stream = [IO.File]::Open($helper, 'Open', 'ReadWrite')
    try {
        $stream.Position = $stream.Length
        $zip = [IO.Compression.ZipArchive]::new($stream, 'Create', $true)
        try {
            foreach ($name in '__main__.py','doctor_context.py','codex_health.py','health_panel.py') {
                $entry = $zip.CreateEntry($name).Open()
                try {
                    $bytes = [IO.File]::ReadAllBytes((Join-Path $PSScriptRoot "scripts\$name"))
                    $entry.Write($bytes, 0, $bytes.Length)
                } finally { $entry.Dispose() }
            }
        } finally { $zip.Dispose() }
    } finally { $stream.Dispose() }

    $hash = (Get-FileHash -LiteralPath $helper -Algorithm SHA256).Hash
    $generated = 'namespace AdminLauncher { internal static class ChatGPTDigest { internal const string Value = "' + $hash + '"; } }'
    [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'obj\ChatGPTDigest.g.cs'), $generated + [Environment]::NewLine, [Text.Encoding]::ASCII)

    & dotnet.exe build HubView.ChatGPT.csproj -c Release --source $work --nologo -o "$work\view"
    if ($LASTEXITCODE -ne 0) { throw 'Embedded ChatGPT view build failed.' }
    if ($Test) {
        & dotnet.exe build tests\Instances\Checks.csproj -c Release --source $work --nologo -o "$work\checks"
        if ($LASTEXITCODE -ne 0) { throw 'Instance test build failed.' }
        & dotnet.exe "$work\checks\Checks.dll"
        if ($LASTEXITCODE -ne 0) { throw 'Instance policy checks failed.' }
    }
    Copy-Item -LiteralPath $helper -Destination $tools -Force
    Copy-Item -LiteralPath "$work\view\HubView.ChatGPT.dll" -Destination $views -Force
    if ((Get-FileHash -LiteralPath "$tools\ChatGPTAdminLauncher.exe").Hash -ne $hash) { throw 'Packaged helper mismatch.' }
    Write-Output "ChatGPT helper and view built. SHA256 $hash"
} finally { Pop-Location }
