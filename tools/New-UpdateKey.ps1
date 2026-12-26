# Makes the key that signs updates. Keep the file offline and out of the repository: whoever has it can give every user a program.
param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference = 'Stop'
if (Test-Path $Path) { throw "$Path exists already. A lost key means that installed copies can no longer update." }
$options = New-Object Security.Cryptography.CngKeyCreationParameters
$options.ExportPolicy = 'AllowPlaintextExport'
$key = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, $null, $options)
[IO.File]::WriteAllBytes($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path), $key.Export([Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob))
"Saved to $Path"