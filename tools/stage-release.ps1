<#
  配る中身（自己完結・win-x64・ReadyToRun の publish ＋ 文書 ＋ licenses）を、指定の場所に作る。
  ZIP 版（tools\make-release.ps1）とストア版（packaging\make-msix.ps1）が、この 1 つを使う。
  使い方: .\tools\stage-release.ps1 -Stage <作る場所>   （場所は空にしてから作る。管理者の権限は要らない）
#>
param([Parameter(Mandatory)][string]$Stage)
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $repo "src\ENJOYPC_MOVIES.csproj"

# 場所をまちがえて渡されたとき（-Stage . など）に、関係ないフォルダーを消さないための確かめ。
# 消してよいのは、まだ無いフォルダー・空のフォルダー・前に作った中身（上に ENJOYPC_MOVIES.exe がある）だけ。
$full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Stage).TrimEnd('\')
$repoFull = [IO.Path]::GetFullPath($repo).TrimEnd('\')
if (($repoFull + '\').StartsWith($full + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw "作る場所が、リポジトリそのものか、その上のフォルダーです。別の場所を指定してください：$full"
}
if (Test-Path -LiteralPath $Stage) {
    $hasItems = @(Get-ChildItem -LiteralPath $Stage -Force | Select-Object -First 1).Count -gt 0
    if ($hasItems -and -not (Test-Path -LiteralPath (Join-Path $Stage "ENJOYPC_MOVIES.exe"))) {
        throw "作る場所に、前に作った中身ではないファイルがあります。消さずに止めました：$full"
    }
    Remove-Item -LiteralPath $Stage -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $Stage | Out-Null

# 1. publish（Release・win-x64・自己完結。ReadyToRun は csproj の Release で入る）
Write-Host "publish ..."
& dotnet publish $csproj -c Release -r win-x64 --self-contained true -o $Stage -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish に失敗しました" }

# 2. 文書を入れる（libs・shaders の「ここに置く」案内の txt は配らない）
Get-ChildItem -LiteralPath $Stage -Recurse -File -Filter "README_PLACE_*" | Remove-Item -Force
foreach ($f in "LICENSE", "THIRD-PARTY-NOTICES.txt", "SOURCE.txt", "README.txt", "README.en.txt") {
    Copy-Item -LiteralPath (Join-Path $repo $f) -Destination (Join-Path $Stage $f) -Force
}
Copy-Item -LiteralPath (Join-Path $repo "CHANGELOG.md") -Destination (Join-Path $Stage "CHANGELOG.txt") -Force
Copy-Item -LiteralPath (Join-Path $repo "licenses") -Destination (Join-Path $Stage "licenses") -Recurse -Force
