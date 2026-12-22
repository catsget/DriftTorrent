$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    dotnet publish DriftTorrent/DriftTorrent.csproj -c Release -r win-x64 --self-contained true -o dist `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:NuGetLockFilePath=obj/publish.packages.lock.json `
        -p:PublishReadyToRun=true -p:EnableCompressionInSingleFile=false -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    $appVersion = ([xml](Get-Content DriftTorrent/DriftTorrent.csproj -Raw)).Project.PropertyGroup.Version
    $licenses = @("DriftTorrent $appVersion", 'Third-party notices', '')
    $packages = (Get-Content DriftTorrent/obj/publish.packages.lock.json -Raw | ConvertFrom-Json).dependencies.'net10.0-windows7.0'
    $nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget\packages' }
    foreach ($pkg in $packages.PSObject.Properties) {
        $folder = Join-Path $nuget "$($pkg.Name)\$($pkg.Value.resolved)"
        $license = Get-ChildItem -LiteralPath $folder -Filter 'LICENSE*' | Select-Object -First 1
        if ($license) {
            $licenses += $pkg.Name
            $licenses += Get-Content $license.FullName -Raw
        }
    }
    $licenses += 'Lucide'
    $licenses += Get-Content DriftTorrent/UI/Lucide.txt -Raw
    $licenses += '.NET'
    $assets = Get-Content DriftTorrent/obj/project.assets.json -Raw | ConvertFrom-Json
    $runtime = $assets.project.frameworks.PSObject.Properties.Value.downloadDependencies |
        Where-Object { $_.name -eq 'Microsoft.NETCore.App.Runtime.win-x64' } | Select-Object -First 1
    $version = $runtime.version.Split(',')[0].TrimStart('[')
    $runtimeDir = Join-Path $nuget "$($runtime.name)\$version"
    $licenses += Get-Content "$runtimeDir\LICENSE.TXT" -Raw
    $licenses += Get-Content "$runtimeDir\THIRD-PARTY-NOTICES.TXT" -Raw
    $licenses | Set-Content dist/THIRD-PARTY-NOTICES.txt -Encoding UTF8
    Compress-Archive -LiteralPath dist/DriftTorrent.exe,dist/THIRD-PARTY-NOTICES.txt,README.md,docs -DestinationPath dist/DriftTorrent-win-x64.zip -CompressionLevel Optimal -Force
} finally { Pop-Location }
