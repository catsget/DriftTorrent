# Build and verify the local release files. Publishing to GitHub is separate.
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    & .\publish.ps1
    $version = ([xml](Get-Content DriftTorrent/DriftTorrent.csproj -Raw)).Project.PropertyGroup.Version
    $cache = New-Item -ItemType Directory -Path artifacts/installer -Force
    $compilerVersion = '7.1.1'
    $compilerHash = '116CC1548C861F2F9BB9AEF9B3017ED834E49804B6435853A8B6BA2E8F76BA67'
    $archive = Join-Path $cache.FullName 'inno.zip'
    if (!(Test-Path $archive) -or (Get-FileHash $archive).Hash -ne $compilerHash) {
        $url = "https://api.nuget.org/v3-flatcontainer/tools.innosetup/$compilerVersion/tools.innosetup.$compilerVersion.nupkg"
        Invoke-WebRequest -Uri $url -OutFile $archive -UseBasicParsing
    }
    if ((Get-FileHash $archive).Hash -ne $compilerHash) { throw 'Inno Setup package checksum mismatch.' }
    $tools = Join-Path $cache.FullName 'inno'
    Expand-Archive -LiteralPath $archive -DestinationPath $tools -Force
    $compiler = Join-Path $tools 'tools\ISCC.exe'
    $bootstrapper = Join-Path $cache.FullName 'MicrosoftEdgeWebview2Setup.exe'
    if (!(Test-Path $bootstrapper)) {
        Invoke-WebRequest -Uri 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $bootstrapper -UseBasicParsing
    }
    $signature = Get-AuthenticodeSignature -FilePath $bootstrapper
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '^CN=Microsoft Corporation,') {
        throw 'WebView2 bootstrapper must be signed by Microsoft.'
    }
    & $compiler --quiet "--define=ReleaseVersion=$version" installer/DriftTorrent.iss
    if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }

    $lines = foreach ($name in 'DriftTorrent-Setup-x64.exe','DriftTorrent-win-x64.zip') {
        $hash = (Get-FileHash -LiteralPath "dist/$name" -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $name"
    }
    $lines | Set-Content -LiteralPath dist/SHA256SUMS.txt -Encoding ascii
    $lines
} finally { Pop-Location }
