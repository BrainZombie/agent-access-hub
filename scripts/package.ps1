#requires -Version 7.0
[CmdletBinding()]
param([string]$Cache=(Join-Path $PSScriptRoot '..\out\cache'))
$ErrorActionPreference='Stop'
$source=Split-Path $PSScriptRoot -Parent
$stage=Join-Path $source ('out\stage-'+[guid]::NewGuid().ToString('N'))
$root=Join-Path $stage 'AgentAccessHub'
Push-Location $source
try{
    & .\build.ps1 -OutputDir $root -Test
    # Intermediates are not needed at runtime. Construct a clean payload by excluding the build-only library.
    $ref=Join-Path $root 'app\lib\StrataOps.Core.dll'
    if((Get-FileHash $ref).Hash -ne (Get-FileHash "$root\app\views\Strata\StrataOps.Core.dll").Hash){throw 'Core version mismatch'}
    Move-Item -LiteralPath $ref -Destination (Join-Path $stage 'Core.build.dll')
    foreach($doc in 'README.md','README.en.md','COMPATIBILITY.md','THIRD-PARTY.md'){Copy-Item -LiteralPath $doc -Destination $root}
    python -X utf8 .\scripts\audit.py --app $root
    if($LASTEXITCODE){throw 'Distribution review failed'}
    & .\scripts\runtime.ps1 -Destination (Join-Path $root 'runtime') -Cache $Cache
    $file=Join-Path $stage 'AgentAccessHub-2.3.1-win-x64.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($root,$file,[IO.Compression.CompressionLevel]::Optimal,$true)
    $hash=(Get-FileHash -Algorithm SHA256 $file).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$file.sha256", "$hash  $([IO.Path]::GetFileName($file))"+[Environment]::NewLine,[Text.Encoding]::ASCII)
    Write-Host "Output $file"
    Write-Host "SHA256 $hash"
}finally{Pop-Location}
