# UCHBot: gunluklerden tur sonuclarini siniflar. cokKolay = herkes bitirdi (puan yok), hicKimse = kimse bitiremedi (puan yok), puanli = bir kismi bitirdi.
param([string[]]$Labels)
$d = "$PSScriptRoot\data\runs"
foreach ($lab in $Labels) {
    $easy=0; $none=0; $scored=0; $unplaced=0; $rnd=0; $sel=0; $err=0
    foreach ($f in Get-ChildItem "$d\$lab-*.log") {
        $win=0; $dead=0; $in=$false
        foreach ($x in Get-Content $f.FullName) {
            if ($x -match 'UCHDriver faz: PLAY') { $in=$true; $win=0; $dead=0 }
            elseif ($x -match 'HEDEFE ULASTI') { $win++ }
            elseif ($x -match ' oldu konum') { $dead++ }
            elseif ($x -match 'UCHDriver faz: (PLACE|END)' -and $in) { $in=$false; if ($win+$dead -ge 3) { if ($dead -eq 0) { $easy++ } elseif ($win -eq 0) { $none++ } else { $scored++ } } }
            if ($x -match 'parcayi koyuyor.*rastgele') { $rnd++ } elseif ($x -match 'parcayi koyuyor.*secilmis') { $sel++ }
            if ($x -match 'rror|xception') { $err++ }
        }
    }
    $t = $easy+$none+$scored
    "{0}: tur={1} cokKolay={2} hicKimse={3} puanli={4} ({5:P0}) | secilmisYer={6} rastgele={7} hata={8}" -f $lab,$t,$easy,$none,$scored,$(if($t){$scored/$t}else{0}),$sel,$rnd,$err
}
