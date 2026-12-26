# Packs every add-on of a folder and writes the catalogue file that eWeb reads. See ADDONS.md.
param(
    [string]$Source = (Join-Path $PSScriptRoot '..\addons'),
    [string]$Output = (Join-Path $PSScriptRoot '..\artifacts\catalog')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$null = New-Item -ItemType Directory -Force $Output
$addons = foreach ($folder in Get-ChildItem $Source -Directory) {
    $manifest = Get-Content (Join-Path $folder.FullName 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $name = "$($folder.Name)-$($manifest.version).zip"
    $file = Join-Path (Resolve-Path $Output) $name
    if (Test-Path $file) { Remove-Item $file }
    $zip = [IO.Compression.ZipFile]::Open($file, 'Create')
    try {
        foreach ($item in Get-ChildItem $folder.FullName -Recurse -File) {
            # ZIP files use forward slashes, which Windows PowerShell would not write by itself.
            $path = $item.FullName.Substring($folder.FullName.Length + 1).Replace('\', '/')
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $item.FullName, $path)
        }
    }
    finally { $zip.Dispose() }
    [ordered]@{
        id = $folder.Name; name = $manifest.name; description = $manifest.description; author = $manifest.author
        version = $manifest.version; download = $name; sha256 = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}
$json = [ordered]@{ addons = @($addons) } | ConvertTo-Json -Depth 4
[IO.File]::WriteAllText((Join-Path (Resolve-Path $Output) 'catalog.json'), $json, (New-Object Text.UTF8Encoding $false))
"$(@($addons).Count) add-ons in $(Resolve-Path $Output)"
