# ストア版（MSIX）を作る。使い方は packaging\作り方.md を参照。管理者の権限は要らない。
#   ストアに出す版：   powershell -ExecutionPolicy Bypass -File packaging\make-msix.ps1
#   VM で試す版：      powershell -ExecutionPolicy Bypass -File packaging\make-msix.ps1 -Test
#     -Test は、WIDGETS の artifacts\devcert のテスト用の証明書で署名する（-CertDir で場所を変えられる）。
#     証明書の名前（Subject）と Publisher が合わないと入らないので、-Test のときだけ、できる MSIX の中の Publisher を証明書の名前に置き換える。
# 中身（publish・文書・licenses）は、ZIP 版と同じ tools\stage-release.ps1 で作る。
param(
    [switch]$Test,
    [string]$CertDir = ""
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
# 証明書の場所の決まり：このリポジトリと同じフォルダーにある DesktopWidget（ENJOYPC WIDGETS）の artifacts\devcert。
# 公開するスクリプトに PC のフォルダーの場所を書かないため、ここから決める。
if (-not $CertDir) { $CertDir = Join-Path (Split-Path $repo -Parent) "DesktopWidget\artifacts\devcert" }
Set-Location $repo
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:WINAPP_CLI_TELEMETRY_OPTOUT = '1'

# 版の番号は csproj の Version から取り、MSIX の形（4つの数）にする
$csproj = Join-Path $repo "src\ENJOYPC_MOVIES.csproj"
$version = ([xml](Get-Content -LiteralPath $csproj -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$parts = @($version.Split('.'))
while ($parts.Count -lt 4) { $parts += '0' }
$msixVersion = ($parts[0..3]) -join '.'

$outDir = Join-Path $repo "release-out\msix"
$layout = Join-Path $outDir "layout"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
& (Join-Path $repo "tools\stage-release.ps1") -Stage $layout

# 説明書き（版の番号を合わせる。-Test のときは Publisher も）と、絵を、中身の横に置く
$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot "Package.appxmanifest") -Raw -Encoding UTF8
$manifest = $manifest -replace '(<Identity[^>]*?\sVersion=")[0-9.]+(")', "`${1}$msixVersion`${2}"
if ($Test) {
    $cer = New-Object Security.Cryptography.X509Certificates.X509Certificate2 (Join-Path $CertDir "devcert.cer")
    $subject = $cer.Subject
    $manifest = $manifest -replace '(<Identity[^>]*?\sPublisher=")[^"]*(")', "`${1}$subject`${2}"
}
[IO.File]::WriteAllText((Join-Path $layout "AppxManifest.xml"), $manifest, (New-Object Text.UTF8Encoding $false))
New-Item -ItemType Directory -Force -Path (Join-Path $layout "Assets") | Out-Null
Copy-Item (Join-Path $PSScriptRoot "Assets\*") (Join-Path $layout "Assets") -Recurse -Force

if ($Test) {
    $out = Join-Path $outDir "ENJOYPC_MOVIES_${msixVersion}_x64_test.msix"
    $pw = (Get-Content -LiteralPath (Join-Path $CertDir "password.txt")).Trim()  # 画面には出さない
    winapp package $layout --cert (Join-Path $CertDir "devcert.pfx") --cert-password $pw --output $out | Out-Null
} else {
    $out = Join-Path $outDir "ENJOYPC_MOVIES_${msixVersion}_x64.msix"
    winapp package $layout --no-sign --output $out | Out-Null
}
if ($LASTEXITCODE -ne 0) { throw "MSIX を作れませんでした" }

# 大きさ・SHA-256・確かめ
$fi = Get-Item -LiteralPath $out
$hash = (Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash.ToLower()
$pdb = @(Get-ChildItem -LiteralPath $layout -Recurse -File -Filter *.pdb)
$hasData = Test-Path -LiteralPath (Join-Path $layout "data")
"$hash  $($fi.Name)" | Set-Content -LiteralPath "$out.sha256" -Encoding ASCII
Write-Host ""
Write-Host "MSIX     : $($fi.Name)"
Write-Host ("大きさ   : {0:N0} バイト（{1:N1} MiB）" -f $fi.Length, ($fi.Length / 1MB))
Write-Host "SHA-256  : $hash"
Write-Host ".pdb の数 : $($pdb.Count)"
Write-Host ("data が入っていない : {0}" -f (-not $hasData))
if ($pdb.Count -gt 0 -or $hasData) { Write-Warning ".pdb か data が入っています。公開しないでください" }
if ($Test) { Write-Host "（-Test 版：テスト用の証明書で署名。ストアには出さない）" }
"できあがり：$out"
