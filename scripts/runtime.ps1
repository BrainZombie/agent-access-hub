param([Parameter(Mandatory)][string]$Destination,[Parameter(Mandatory)][string]$Cache)
$ErrorActionPreference='Stop'
[void][IO.Directory]::CreateDirectory($Cache)
# Microsoft release metadata: https://builds.dotnet.microsoft.com/dotnet/release-metadata/8.0/releases.json
$files=@(
@('Runtime','dotnet-runtime','D86D165A29DCDB71DF23DD150A3FC5DB6386FA55DA5CB18C0C22889A0DAB5071A3A2D852572E6CEBFECF12B489870AC76243AE35665A746ED5B1011E7C68979D'),
@('WindowsDesktop','windowsdesktop-runtime','E2D06FF86F9BAC6A72E0C624364F400F53D0361220D926DB59BAEFFDDC8E9483C4F80CF8EAEBD5DC836E07A1D72293C7A75EC2ADBF90C33957EFE7771F5C2558')
)
foreach($entry in $files){
    $name=$entry[1]
    $file=Join-Path $Cache "$name-win-x64.zip"
    if(!(Test-Path -LiteralPath $file)){
        Invoke-WebRequest "https://builds.dotnet.microsoft.com/dotnet/$($entry[0])/8.0.34/$name-8.0.34-win-x64.zip" -OutFile $file -TimeoutSec 240
    }
    if((Get-FileHash -LiteralPath $file -Algorithm SHA512).Hash -ne $entry[2]){throw "Incorrect runtime hash ($name)"}
    [IO.Compression.ZipFile]::ExtractToDirectory($file,$Destination)
}
