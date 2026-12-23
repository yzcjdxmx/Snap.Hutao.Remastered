param([string]$LocalArchive, [string]$Destination)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
if (!$Destination) { $Destination = Join-Path $repoRoot 'src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Assets/Native' }

# Original fixed source revisions now return 404. Reuse only these exact, previously
# tested build 62 files. No downloaded script or native module is executed here.
$expected = [ordered]@{
    'CraftModifiersIsland.dll' = '56CCA02578A4D56AE018735A4DAEA53AF6E428069CE0922FE024FD55DFF855FF'
    'CraftModifiersIsland_7.2.0.dll' = '6BC73EBD35C751D6B6BEBEDCC4D449CB4163635A0973CB70A1C47FEAB769A131'
    'CraftModifiersIsland_7.3.0.dll' = '6F63F904FE05531C67C0D8ED8BD2EAEC3E9ABE9F0DD9F4DA1829D083AA82A5D6'
    'UnlockerIsland-LICENSE.txt' = '002C2696D92B5C8CF956C11072BAA58EAF9F6ADE995C031EA635C6A1EE342AD1'
}
if (!$LocalArchive) {
    $api = "$env:GITHUB_API_URL/repos/$env:GITHUB_REPOSITORY/actions/artifacts"
    $headers = @{ Authorization = "Bearer $env:GH_TOKEN"; Accept = 'application/vnd.github+json' }
    $artifacts = (Invoke-RestMethod -Uri "${api}?per_page=100" -Headers $headers -MaximumRetryCount 2).artifacts
    $available = @($artifacts | Where-Object { !$_.expired -and $_.name -match '^Hutao-UID-Test-[0-9]+$' -and $_.size_in_bytes -lt 250MB })
    $asset = $available | Where-Object id -eq 17456770431 | Select-Object -First 1
    # Later successful builds carry the same pinned modules after build 62 expires.
    if (!$asset) { $asset = $available | Sort-Object id -Descending | Select-Object -First 1 }
    if (!$asset) { throw 'No retained personal package. Supply a locally verified build 62 archive.' }
    $LocalArchive = Join-Path $env:RUNNER_TEMP 'prior-personal.zip'
    Invoke-WebRequest -Uri "$api/$($asset.id)/zip" -OutFile $LocalArchive -Headers $headers -MaximumRetryCount 2
    if ("sha256:$((Get-FileHash $LocalArchive).Hash)" -ne $asset.digest) { throw 'Artifact checksum mismatch' }
    Write-Output "Using $($asset.name) for pinned files"
}
$outer = [IO.Compression.ZipFile]::OpenRead($LocalArchive)
$temp = [IO.MemoryStream]::new()
try {
    $entries = @($outer.Entries | Where-Object FullName -match '^src/output/Snap\.Hutao\.Remastered\.Alpha-[0-9.]+\.msix$')
    if ($entries.Count -ne 1 -or $entries[0].Length -gt 300MB) { throw 'Invalid source archive' }
    $inputStream = $entries[0].Open()
    try { $inputStream.CopyTo($temp) } finally { $inputStream.Dispose() }
    $temp.Position = 0
    $pkg = [IO.Compression.ZipArchive]::new($temp,[IO.Compression.ZipArchiveMode]::Read)
    try {
        $files = @{}
        foreach ($name in $expected.Keys) {
            $entry = $pkg.GetEntry("Assets/Native/$name")
            if (!$entry -or $entry.Length -gt 16MB) { throw "Invalid entry $name" }
            $s = $entry.Open()
            $buf = [IO.MemoryStream]::new()
            try { $s.CopyTo($buf); $bytes = $buf.ToArray() } finally { $s.Dispose(); $buf.Dispose() }
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ne $expected[$name]) { throw "Unapproved module $name" }
            $files[$name] = $bytes
        }
    } finally { $pkg.Dispose() }
} finally { $temp.Dispose(); $outer.Dispose() }
[IO.Directory]::CreateDirectory($Destination) | Out-Null
foreach ($name in $expected.Keys) { [IO.File]::WriteAllBytes((Join-Path $Destination $name), $files[$name]); Write-Output "Verified $name" }
