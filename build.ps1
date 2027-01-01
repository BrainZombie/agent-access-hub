[CmdletBinding()]
param([switch]$Test)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$framework = if ([Environment]::Is64BitOperatingSystem) { 'Framework64' } else { 'Framework' }
$csc = Join-Path ([Environment]::GetFolderPath('Windows')) "Microsoft.NET\$framework\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) { throw 'Install .NET Framework 4.8 first.' }

function Invoke-Compiler {
    param([string[]]$Options)
    & $csc /nologo /langversion:5 /optimize+ /debug- /codepage:65001 /platform:anycpu /warnaserror /reference:System.Drawing.dll @Options
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed ($LASTEXITCODE)." }
}

Push-Location -LiteralPath $PSScriptRoot
try {
    [void][IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'build'))
    [void][IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'dist'))
    Invoke-Compiler @('/target:exe', '/out:build\MakeIcon.exe', 'scripts\MakeIcon.cs', 'src\Artwork.cs')
    & .\build\MakeIcon.exe 'build\Launcher.ico'
    if ($LASTEXITCODE -ne 0) { throw 'Icon generation failed.' }

    $sources = @('/reference:System.Windows.Forms.dll', '/reference:System.Management.dll',
        '/reference:System.Xml.dll', '/win32icon:build\Launcher.ico')
    if ($Test) {
        Invoke-Compiler ($sources + @('/target:exe', '/main:AdminLauncher.Tests',
            '/out:build\Tests.exe', 'src\*.cs', 'tests\*.cs'))
        & .\build\Tests.exe
        if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    }
    Invoke-Compiler ($sources + @('/target:winexe', '/win32manifest:src\Launcher.manifest',
        '/out:dist\ChatGPTAdminLauncher.exe', 'src\*.cs'))
    # Append the standard-user Python application. The PE entry point stays independent of Python.
    Add-Type -AssemblyName System.IO.Compression
    $stream = [IO.File]::Open((Join-Path $PSScriptRoot 'dist\ChatGPTAdminLauncher.exe'), 'Open', 'ReadWrite')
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
    $digest = (Get-FileHash -LiteralPath '.\dist\ChatGPTAdminLauncher.exe' -Algorithm SHA256).Hash.ToLowerInvariant()
    "$digest  ChatGPTAdminLauncher.exe" | Set-Content -LiteralPath '.\dist\SHA256SUMS.txt' -Encoding Ascii
    Write-Output "Built dist\ChatGPTAdminLauncher.exe  SHA256 $digest"
}
finally {
    Pop-Location
}
