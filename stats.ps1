# UCHBot: son oyun gunlugunden bot basina ozet cikarir.
param([string]$Log = '')
$g = 'C:\Program Files (x86)\Steam\steamapps\common\Ultimate Chicken Horse'; if (Test-Path "$PSScriptRoot\local.ps1") { . "$PSScriptRoot\local.ps1" }   # local.ps1: $g = '<oyun klasoru>' (depoya girmez)
if (-not $Log) { $Log = "$g\BepInEx\LogOutput.log" }
$l = Get-Content $Log | Where-Object { $_ -match 'UCHBot\]' } | ForEach-Object { $_ -replace '^\[\w+\s*:\s+UCHBot\] ', '' }
$names = $l | ForEach-Object { if ($_ -match '^(UCH(Driver|Bot_\d)) ') { $Matches[1] } } | Sort-Object -Unique
foreach ($n in $names) {
    $m = $l | Where-Object { $_.StartsWith("$n ") }
    $rounds = ($m | Where-Object { $_ -match ' faz: PLAY' }).Count
    $win = ($m | Where-Object { $_ -match 'HEDEFE ULASTI' }).Count
    $dead = ($m | Where-Object { $_ -match ' oldu konum' }).Count
    $picks = ($m | Where-Object { $_ -match ' kutudan aliyor' }).Count
    $chosen = ($m | Where-Object { $_ -match 'secilmis yer' }).Count
    $rnd = ($m | Where-Object { $_ -match '\(rastgele\)' }).Count
    "{0,-10} tur={1} ulasti={2} oldu={3} bitmedi={4} | parca={5} secilmisYer={6} rastgeleYer={7}" -f $n, $rounds, $win, $dead, ($rounds - $win - $dead), $picks, $chosen, $rnd
}
$err = (Get-Content $Log | Select-String 'rror|xception').Count
"hata satiri: $err | mac sonu: $(($l | Where-Object { $_ -match 'faz: END' }).Count -gt 0)"
"olum nedenleri: " + (($l | ForEach-Object { if ($_ -match 'olum nedeni: (.+?) konum') { $Matches[1] } } | Group-Object | Sort-Object Count -Descending | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ', ')
