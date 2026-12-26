# Builds the installer, the portable version and, with a key, the signed description of the update. See RELEASING.md.
#   tools\New-Release.ps1 -Version 1.0.0
#   tools\New-Release.ps1 -Version 1.0.0 -Feed https://example.org/eweb/ -KeyFile E:\eweb-update.key -Notes "What is new."
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [ValidateSet('Stable', 'Beta')][string]$Channel = 'Stable',
    # The HTTPS folder that will hold stable.json, beta.json and the installers.
    [ValidatePattern('^https://.+/$')][string]$Feed,
    [string]$KeyFile,
    [string]$Notes = ''
)
$ErrorActionPreference = 'Stop'
if ([bool]$Feed -ne [bool]$KeyFile) { throw 'Feed and KeyFile belong together.' }
$root = Split-Path $PSScriptRoot
$out = Join-Path $root "artifacts\release\$Version"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
$app = Join-Path $out 'app'
[void](New-Item -ItemType Directory -Force $app)
$text = New-Object Text.UTF8Encoding $false

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed." }
}

$source = @()
if ($Feed) {
    $key = New-Object Security.Cryptography.ECDsaCng ([Security.Cryptography.CngKey]::Import([IO.File]::ReadAllBytes((Resolve-Path $KeyFile)), [Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob))
    # What every P-256 key starts with in the form SubjectPublicKeyInfo, then the point itself.
    $start = [byte[]](0x30,0x59,0x30,0x13,0x06,0x07,0x2A,0x86,0x48,0xCE,0x3D,0x02,0x01,0x06,0x08,0x2A,0x86,0x48,0xCE,0x3D,0x03,0x01,0x07,0x03,0x42,0x00,0x04)
    $point = $key.Key.Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
    $source = "-p:UpdateFeed=$Feed", "-p:UpdateKey=$([Convert]::ToBase64String([byte[]]($start + $point[8..71])))"
}

# Contains .NET, so nothing else has to be installed. Compiled ahead of time, so that it starts faster.
Invoke-Dotnet publish "$root\src\eWeb.App\eWeb.App.csproj" -c Release -p:Platform=x64 -o $app -p:ForRelease=true -v q -nologo "-p:Version=$Version" -p:DebugType=none @source
Copy-Item "$root\LICENSE", "$root\THIRD_PARTY_NOTICES.md" $app

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
function Compress-Folder($folder, $file) { [IO.Compression.ZipFile]::CreateFromDirectory($folder, $file, 'Optimal', $false) }

$mark = Join-Path $app 'portable.txt'
[IO.File]::WriteAllText($mark, "This file makes eWeb keep its data in the folder Data beside it. Passwords can only be read by the Windows account that saved them.", $text)
Compress-Folder $app "$out\eWeb-$Version-portable.zip"
Remove-Item $mark

$setup = @("$root\src\eWeb.Setup\eWeb.Setup.csproj", '-c', 'Release', '-p:Platform=x64', '-v', 'q', '-nologo', "-p:Version=$Version", '-p:DebugType=none')
Invoke-Dotnet build @setup -o "$out\remover"
Copy-Item "$out\remover\eWeb.Setup.exe" "$app\Uninstall.exe"
Compress-Folder $app "$out\payload.zip"
Invoke-Dotnet build @setup --no-incremental -o "$out\installer" "-p:Payload=$out\payload.zip"
$installer = "$out\eWeb-$Version-setup.exe"
Move-Item "$out\installer\eWeb.Setup.exe" $installer
Remove-Item "$out\remover", "$out\installer", "$out\payload.zip" -Recurse -Force

if ($Feed) {
    $manifest = $text.GetBytes((ConvertTo-Json ([ordered]@{
        version = $Version; channel = $Channel; address = "${Feed}eWeb-$Version-setup.exe"
        sha256 = (Get-FileHash $installer -Algorithm SHA256).Hash; size = (Get-Item $installer).Length; notes = $Notes })))
    $signature = $key.SignData($manifest, [Security.Cryptography.HashAlgorithmName]::SHA256)
    [IO.File]::WriteAllText("$out\$($Channel.ToLowerInvariant()).json", (ConvertTo-Json @{ manifest = [Convert]::ToBase64String($manifest); signature = [Convert]::ToBase64String($signature) }), $text)
}
Get-ChildItem $out -File | ForEach-Object { '{0,8:N1} MB  {1}  {2}' -f ($_.Length / 1MB), (Get-FileHash $_.FullName).Hash, $_.Name }