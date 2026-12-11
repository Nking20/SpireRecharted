param(
    [Parameter(Mandatory)]
    [ValidateSet('main', 'beta')]
    [string] $Branch,

    [Parameter(Mandatory)]
    [string] $GameDir,

    [switch] $BuildOnly
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$Branch = $Branch.ToLowerInvariant()
$game = (Resolve-Path -LiteralPath $GameDir).ProviderPath
$targets = @{
    main = @{
        Version = 'v0.111.1'
        Commit = 'cc1f9462'
        AssemblyHash = '3FB1FA1BF0249087B706A5D0F062A60579E2F5B08DF4EE477DDD6F2607F654D5'
        Folder = 'release'
        SteamBranch = 'main'
    }
    beta = @{
        Version = 'v0.115.0'
        Commit = '5b7e59a8'
        AssemblyHash = '395DC11003EA6ABED934D9CE13CEC62C151715B30399A0D7805978A4E3BDBBF0'
        Folder = 'beta'
        SteamBranch = 'public-beta'
    }
}
$target = $targets[$Branch]
$release = Get-Content -LiteralPath (Join-Path $game 'release_info.json') -Raw | ConvertFrom-Json
if ($release.version -ne $target.Version -or $release.commit -ne $target.Commit) {
    throw "Expected Steam $($target.SteamBranch) $($target.Version) ($($target.Commit)); found $($release.version) ($($release.commit))."
}
$gameData = Join-Path $game 'data_sts2_windows_x86_64'
foreach ($name in 'sts2.dll', '0Harmony.dll', 'GodotSharp.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $gameData $name) -PathType Leaf)) {
        throw "Missing game assembly: $name in $gameData."
    }
}
if ((Get-FileHash -LiteralPath (Join-Path $gameData 'sts2.dll')).Hash -ne $target.AssemblyHash) {
    throw "The game assembly does not match the verified Windows Steam $($target.Version) depot."
}

$artifacts = Join-Path $root "obj/steam/$Branch"
$payload = Join-Path $artifacts 'package'
dotnet build (Join-Path $root 'SpireRecharted.csproj') -c Release --artifacts-path $artifacts -o $payload "-p:GameDir=$game" "-p:GameBranch=$Branch"
if ($LASTEXITCODE -ne 0) { throw "Build failed for $($target.SteamBranch) ($LASTEXITCODE)." }

$manifest = Get-Content -LiteralPath (Join-Path $root 'SpireRecharted.json') -Raw | ConvertFrom-Json
$manifest.min_game_version = $target.Version.Substring(1)
if ($Branch -eq 'main') {
    $manifest.description = '七列扩展地图、额外先古与多 Boss 路线，支持单人和联机 / Seven-column expanded maps, extra Ancients, and multi-Boss routes in solo and co-op.'
}
$manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $payload 'SpireRecharted.json') -Encoding utf8
Write-Output "Build: $payload"
if ($BuildOnly) { return }

$install = @"
# Spire Recharted $($manifest.version)

Windows Steam $($target.SteamBranch) $($target.Version)

退出游戏，备份存档和配置，将 Install/mods/SpireRecharted 放入游戏的 mods 目录。切换 Steam 分支时替换为对应的模组构建，两份构建共用同一个模组 ID。联机时请统一游戏分支、游戏版本、模组包与玩法模组列表。

Close the game and back up your saves and settings. Copy Install/mods/SpireRecharted into the game's mods directory. When switching Steam branches, replace this build with the matching one. Both builds use the same mod ID. For co-op, use the same game branch, game version, mod package, and gameplay mods.
"@
$installPath = Join-Path $artifacts 'INSTALL.md'
$install | Set-Content -LiteralPath $installPath -Encoding utf8

Add-Type -AssemblyName System.IO.Compression.FileSystem
$export = Join-Path $root "exp/$($target.Folder)"
[void](New-Item -ItemType Directory -Path $export -Force)
$zip = Join-Path $export "SpireRecharted-$($manifest.version)-$Branch-$($target.Version).zip"
$temp = "$zip.$([guid]::NewGuid().ToString('N')).tmp"
try {
    $archive = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in 'SpireRecharted.dll', 'SpireRecharted.json', 'settings.json') {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $payload $name), "Install/mods/SpireRecharted/$name")
        }
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $installPath, 'INSTALL.md')
        foreach ($name in 'README.md', 'CHANGELOG.md', 'TEST_REPORT.md', 'KNOWN_ISSUES.md') {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $root $name), $name)
        }
    } finally { $archive.Dispose() }
    [IO.File]::Move($temp, $zip, $true)
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
}
Write-Output "Package: $zip"
