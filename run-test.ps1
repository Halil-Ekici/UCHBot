# UCHBot: derle, oyunu test moduyla baslat, gunlukte verilen desen gorunene ya da sure dolana kadar bekle.
param([string]$Until = 'autotest\] bitti', [int]$MaxSeconds = 300, [string]$Mode = 'on', [string]$Dll = '', [switch]$Windowed)
$g = 'C:\Program Files (x86)\Steam\steamapps\common\Ultimate Chicken Horse'; if (Test-Path "$PSScriptRoot\local.ps1") { . "$PSScriptRoot\local.ps1" }   # local.ps1: $g = '<oyun klasoru>' (depoya girmez)
$log = "$g\BepInEx\LogOutput.log"
Get-Process UltimateChickenHorse -ErrorAction SilentlyContinue | Stop-Process -Confirm:$false
Start-Sleep 2
$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
if ($Dll) { Copy-Item $Dll "$g\BepInEx\plugins\UCHBot.dll" -Force }
else {
    $b = dotnet build "$PSScriptRoot\src\UCHBot.csproj" -c Release -v q 2>&1
    if ($LASTEXITCODE -ne 0) { $b | Select-String 'error' | Select-Object -First 15; return }
}
New-Item -ItemType Directory -Force "$g\BepInEx\config" | Out-Null
Set-Content "$g\BepInEx\config\UCHBot.autotest" $Mode -Encoding ascii
Remove-Item "$PSScriptRoot\shots\*.png" -ErrorAction SilentlyContinue
Remove-Item $log -ErrorAction SilentlyContinue
# Penceresiz (batchmode) baslat: ekrani ve odagi almaz. Ses eklenti tarafindan askiya alinir.
if ($Windowed) { Start-Process 'C:\Program Files (x86)\Steam\steam.exe' -ArgumentList '-applaunch','386940' } else { Start-Process 'C:\Program Files (x86)\Steam\steam.exe' -ArgumentList '-applaunch','386940','-batchmode' }
$n = 0; while ($n -lt 30 -and -not (Get-Process UltimateChickenHorse -ErrorAction SilentlyContinue)) { Start-Sleep 2; $n++ }
$p = Get-Process UltimateChickenHorse -ErrorAction SilentlyContinue
if (-not $p) { 'oyun baslamadi'; return }
$p.PriorityClass = 'Normal'
$t = 0
while ($t -lt $MaxSeconds -and -not ((Test-Path $log) -and (Select-String -Path $log -Pattern $Until -Quiet))) { Start-Sleep 5; $t += 5 }
"bekleme: $t sn"
Select-String -Path $log -Pattern 'UCHBot\]|Error|Exception' | ForEach-Object Line | Select-Object -Skip 2

