<#
  配る ZIP（自己完結・win-x64・ReadyToRun）を作る。
  使い方（PowerShell。管理者の権限は要らない）:
    .\tools\make-release.ps1                 → release-out\ENJOYPC_MOVIES-<版>-win-x64.zip
    .\tools\make-release.ps1 -Suffix rc3     → release-out\ENJOYPC_MOVIES-<版>-win-x64-rc3.zip
    .\tools\make-release.ps1 -OutDir <場所>   → 出力先を変える
  先に src\libs（ffmpeg・ffprobe・DLL・libmpv-2.dll）と src\shaders を置いておくこと（README.md のビルドの節）。
  場所は、このスクリプトのある場所から決める。
#>
param(
    [string]$Suffix = "",
    [string]$OutDir = ""
)
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $repo "release-out" }
$csproj = Join-Path $repo "src\ENJOYPC_MOVIES.csproj"
$version = ([xml](Get-Content -LiteralPath $csproj -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$name = "ENJOYPC_MOVIES-$version-win-x64"
$zipName = if ($Suffix) { "$name-$Suffix.zip" } else { "$name.zip" }

$stageRoot = Join-Path $OutDir "stage"
$stage = Join-Path $stageRoot $name
if (Test-Path -LiteralPath $stageRoot) { Remove-Item -LiteralPath $stageRoot -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

# 1. publish（Release・win-x64・自己完結。ReadyToRun は csproj の Release で入る）
Write-Host "publish ..."
& dotnet publish $csproj -c Release -r win-x64 --self-contained true -o $stage -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish に失敗しました" }

# 2. 文書を入れる（libs・shaders の「ここに置く」案内の txt は配らない）
Get-ChildItem -LiteralPath $stage -Recurse -File -Filter "README_PLACE_*" | Remove-Item -Force
foreach ($f in "LICENSE", "THIRD-PARTY-NOTICES.txt", "SOURCE.txt", "README.txt", "README.en.txt") {
    Copy-Item -LiteralPath (Join-Path $repo $f) -Destination (Join-Path $stage $f) -Force
}
Copy-Item -LiteralPath (Join-Path $repo "CHANGELOG.md") -Destination (Join-Path $stage "CHANGELOG.txt") -Force
Copy-Item -LiteralPath (Join-Path $repo "licenses") -Destination (Join-Path $stage "licenses") -Recurse -Force

# 3. ZIP（中の区切りは / にする。上に版の名前のフォルダーを 1 つ置く）
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$zipPath = Join-Path $OutDir $zipName
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    $base = (Resolve-Path -LiteralPath $stage).Path.TrimEnd('\')
    Get-ChildItem -LiteralPath $stage -Recurse -File | Sort-Object FullName | ForEach-Object {
        $rel = $_.FullName.Substring($base.Length + 1).Replace('\', '/')
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, "$name/$rel", [System.IO.Compression.CompressionLevel]::Optimal)
    }
}
finally { $zip.Dispose() }

# 4. 大きさと SHA-256
$zi = Get-Item -LiteralPath $zipPath
$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLower()
Write-Host ""
Write-Host "ZIP      : $($zi.Name)"
Write-Host ("大きさ   : {0:N0} バイト（{1:N1} MiB）" -f $zi.Length, ($zi.Length / 1MB))
Write-Host "SHA-256  : $hash"
"$hash  $($zi.Name)" | Set-Content -LiteralPath "$zipPath.sha256" -Encoding ASCII

# 5. 確かめ（警告）
$warn = @()
$pdb = @(Get-ChildItem -LiteralPath $stage -Recurse -File -Filter *.pdb)
if ($pdb.Count -gt 0) { $warn += ".pdb が $($pdb.Count) 個入っています" }
foreach ($f in "README.txt", "README.en.txt", "CHANGELOG.txt", "SOURCE.txt", "THIRD-PARTY-NOTICES.txt", "LICENSE") {
    $bytes = [System.IO.File]::ReadAllBytes((Join-Path $stage $f))
    $lf = 0; $crlf = 0
    for ($i = 0; $i -lt $bytes.Length; $i++) {
        if ($bytes[$i] -eq 10) { if ($i -gt 0 -and $bytes[$i - 1] -eq 13) { $crlf++ } else { $lf++ } }
    }
    if ($lf -gt 0) { $warn += "$f の改行が CRLF ではありません（LF だけの行が $lf）" }
    $text = [System.Text.Encoding]::UTF8.GetString($bytes)
    if ($text.Contains("<<GITHUB_URL>>")) { $warn += "$f に <<GITHUB_URL>> が残っています" }
}
if (Test-Path -LiteralPath (Join-Path $stage "data")) { $warn += "data フォルダーが入っています" }
Write-Host ""
Write-Host ".pdb の数 : $($pdb.Count)"
Write-Host ("ファイル数: {0}" -f (Get-ChildItem -LiteralPath $stage -Recurse -File).Count)
if ($warn.Count -gt 0) { Write-Warning "確かめで見つかったこと："; $warn | ForEach-Object { Write-Warning "  $_" } }
else { Write-Host "確かめ: .pdb 0 個・文書は CRLF・<<GITHUB_URL>> なし・data なし" }
