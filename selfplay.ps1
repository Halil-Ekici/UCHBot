# UCHBot: bot-bot olcum dongusu. Her bolumde penceresiz bir mac oynatir, gunlugu saklar, ozet satirlarini results.csv'ye ekler.
param([string[]]$Levels = @('FARM','ROOFTOPS','WATERFALL','OLDMANSION'), [int]$Bots = 3, [int]$Seconds = 380, [string]$Label = 'v0.5', [int]$Repeat = 1, [string]$Dll = '', [string]$Feat = '', [string]$Extra = '')
$root = $PSScriptRoot
$g = 'C:\Program Files (x86)\Steam\steamapps\common\Ultimate Chicken Horse'; if (Test-Path "$PSScriptRoot\local.ps1") { . "$PSScriptRoot\local.ps1" }   # local.ps1: $g = '<oyun klasoru>' (depoya girmez)
$runs = "$root\data\runs"; New-Item -ItemType Directory -Force $runs | Out-Null
$csv = "$root\data\results.csv"
if (-not (Test-Path $csv)) { 'zaman,etiket,bolum,oyuncu,tur,ulasti,oldu,bitmedi,parca,secilmisYer,rastgeleYer,macSonu,hata' | Set-Content $csv -Encoding utf8 }
foreach ($lv in ($Levels * $Repeat)) {
    & "$root\run-test.ps1" -Until 'autotest\] bitti|faz: END' -MaxSeconds $Seconds -Mode ("bots=$Bots level=$lv" + $(if ($Feat) { " feat=$Feat" } else { "" }) + $(if ($Extra) { " $Extra" } else { "" })) -Dll $Dll | Out-Null
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $copy = "$runs\$Label-$lv-$stamp.log"
    Copy-Item "$g\BepInEx\LogOutput.log" $copy -Force
    $l = Get-Content $copy | Where-Object { $_ -match 'UCHBot\]' } | ForEach-Object { $_ -replace '^\[\w+\s*:\s+UCHBot\] ', '' }
    $end = [int](($l | Where-Object { $_ -match 'faz: END' }).Count -gt 0)
    $err = (Get-Content $copy | Select-String 'rror|xception').Count
    foreach ($n in ($l | ForEach-Object { if ($_ -match '^(UCH(Driver|Bot_\d)) ') { $Matches[1] } } | Sort-Object -Unique)) {
        $m = $l | Where-Object { $_.StartsWith("$n ") }
        $rounds = ($m | Where-Object { $_ -match ' faz: PLAY' }).Count
        $win = ($m | Where-Object { $_ -match 'HEDEFE ULASTI' }).Count
        $dead = ($m | Where-Object { $_ -match ' oldu konum' }).Count
        $picks = ($m | Where-Object { $_ -match ' kutudan aliyor' }).Count
        $chosen = ($m | Where-Object { $_ -match 'secilmis yer' }).Count
        $rnd = ($m | Where-Object { $_ -match '\(rastgele\)' }).Count
        "$stamp,$Label,$lv,$n,$rounds,$win,$dead,$($rounds-$win-$dead),$picks,$chosen,$rnd,$end,$err" | Add-Content $csv -Encoding utf8
    }
    $causes = ($l | ForEach-Object { if ($_ -match 'olum nedeni: (.+?) konum') { $Matches[1] } } | Group-Object | Sort-Object Count -Descending | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ' '
    "$lv bitti ($stamp). olum nedenleri: $causes"
}
Get-Process UltimateChickenHorse -ErrorAction SilentlyContinue | Stop-Process -Confirm:$false
Start-Sleep 4
Remove-Item "$g\BepInEx\config\UCHBot.autotest" -ErrorAction SilentlyContinue
'--- ozet'
Import-Csv $csv | Where-Object etiket -eq $Label | Group-Object bolum | ForEach-Object {
    $t = ($_.Group | Measure-Object tur -Sum).Sum; $w = ($_.Group | Measure-Object ulasti -Sum).Sum; $d = ($_.Group | Measure-Object oldu -Sum).Sum
    "{0,-11} kosu={1} bitiris={2} olum={3} oran={4:P0}" -f $_.Name, $t, $w, $d, $(if ($t) { $w / $t } else { 0 })
}


