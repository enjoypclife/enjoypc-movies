# 英語の表（src\Core\Strings.En*.cs）に足りない文字を探す。
# 使い方：powershell -ExecutionPolicy Bypass -File tools\check-english.ps1
# 「OK」と出れば、足りないものはない。
# 見るもの：.xaml の {l:Tr '…'}、.cs の L.T("…") / L.F("…")。
Add-Type -AssemblyName System.Web
$root = Join-Path $PSScriptRoot '..\src'
$used = New-Object 'System.Collections.Generic.HashSet[string]'
Get-ChildItem $root -Recurse -Include *.cs, *.xaml |
    Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' -and $_.Name -notlike 'Strings.En*.cs' -and $_.Name -ne 'Lang.cs' } |
    ForEach-Object {
        $t = [IO.File]::ReadAllText($_.FullName)
        if ($_.Extension -eq '.cs') {
            foreach ($m in [regex]::Matches($t, 'L\.[TF]\(\s*"((?:[^"\\]|\\.)*)"')) { [void]$used.Add([regex]::Unescape($m.Groups[1].Value)) }
        } else {
            foreach ($m in [regex]::Matches($t, "\{l:Tr '((?:[^'\\]|\\.)*)'\}")) { [void]$used.Add([System.Net.WebUtility]::HtmlDecode($m.Groups[1].Value)) }
        }
    }
$dict = New-Object 'System.Collections.Generic.HashSet[string]'
Get-ChildItem (Join-Path $root 'Core') -Filter 'Strings.En.*.cs' | ForEach-Object {
    $en = [IO.File]::ReadAllText($_.FullName)
    foreach ($m in [regex]::Matches($en, '\["((?:[^"\\]|\\.)*)"\]\s*=')) { [void]$dict.Add([regex]::Unescape($m.Groups[1].Value)) }
}
$missing = $used | Where-Object { -not $dict.Contains($_) } | Sort-Object
$unused = $dict | Where-Object { -not $used.Contains($_) } | Sort-Object
if ($missing) { "英語の表にないもの（$(@($missing).Count)件）："; $missing | ForEach-Object { "  $_" } }
if ($unused) { "表にあるが、まだ使っていないもの（$(@($unused).Count)件）："; $unused | ForEach-Object { "  $_" } }
if (-not $missing) { "OK：使っている $($used.Count) 件の文字は、すべて英語の表にあります。" }
