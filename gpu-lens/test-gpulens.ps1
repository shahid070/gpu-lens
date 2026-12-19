# GPU Lens smoke test. Writes PASS / FAIL for each check to test-results.txt next to this script.
$ErrorActionPreference = 'Continue'
$here    = Split-Path -Parent $MyInvocation.MyCommand.Path
$outFile = Join-Path $here 'test-results.txt'
$exe     = Join-Path $here 'bin\Debug\net8.0-windows10.0.17763.0\GpuLens.exe'
$data    = Join-Path $env:LOCALAPPDATA 'GpuLens'
$results = New-Object System.Collections.ArrayList

function Add-Result([string]$name, [bool]$pass, [string]$detail) {
    [void]$results.Add([pscustomobject]@{ Result = $(if ($pass) { 'PASS' } else { 'FAIL' }); Test = $name; Detail = $detail })
}
function Get-Lens { @(Get-Process GpuLens -ErrorAction SilentlyContinue) }

"Started $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')" | Set-Content $outFile

# 1-3. Running, right copy, one copy
$p = Get-Lens
Add-Result 'GPU Lens is running' ($p.Count -ge 1) ("{0} copy/copies running" -f $p.Count)
$path = if ($p.Count -ge 1) { $p[0].Path } else { '' }
Add-Result 'It is the copy in this folder' ($path -eq $exe) $path
Add-Result 'Only one copy is running' ($p.Count -eq 1) ("{0} running" -f $p.Count)

# 4. Settings file
$settings = $null
try {
    $settings = Get-Content (Join-Path $data 'settings.json') -Raw | ConvertFrom-Json
    Add-Result 'Settings file loads' $true ("alerts after {0}s, mode {1} (0=Normal), keep in tray {2}" -f $settings.AlertAfterSeconds, $settings.Profile, $settings.CloseToTray)
} catch { Add-Result 'Settings file loads' $false $_.Exception.Message }

# 5. Windows notifications registration
$aumid = Get-ItemProperty 'HKCU:\Software\Classes\AppUserModelId\GpuLens.App' -ErrorAction SilentlyContinue
Add-Result 'Registered for Windows notifications as "GPU Lens"' ($aumid -and $aumid.DisplayName -eq 'GPU Lens') ("name: {0}" -f $aumid.DisplayName)

# 6. Alert click link
$cmd = (Get-ItemProperty 'HKCU:\Software\Classes\gpulens\shell\open\command' -ErrorAction SilentlyContinue).'(default)'
Add-Result 'Clicking an alert opens this copy (gpulens: link)' ($cmd -and $cmd.Contains($exe)) "$cmd"

# 7. Start with Windows matches what Settings says (it should be off)
$run = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).GpuLens
Add-Result 'Start with Windows is off, as set' (-not $run) $(if ($run) { "entry found: $run" } else { 'no startup entry' })

# 8. History is being saved
$hist = Join-Path $data ("history\{0}.csv" -f (Get-Date -Format 'yyyy-MM-dd'))
if (Test-Path $hist) {
    $age = ((Get-Date) - (Get-Item $hist).LastWriteTime).TotalSeconds
    $mins = @(Select-String -Path $hist -Pattern '^T,').Count
    Add-Result 'History is being saved every minute' ($age -lt 180 -and $mins -gt 0) ("{0} minutes saved today, last saved {1:N0}s ago" -f $mins, $age)
} else { Add-Result 'History is being saved every minute' $false 'no history file for today' }

# 9. NVIDIA driver answers (GPU Lens reads the same data)
$nv = & nvidia-smi --query-gpu=name,utilization.gpu --format=csv,noheader 2>&1
Add-Result 'NVIDIA driver answers' ($LASTEXITCODE -eq 0) (($nv | Out-String).Trim())

# 10-11. Opening GPU Lens again keeps one copy and shows the window
Start-Process $exe
Start-Sleep -Seconds 4
$p = Get-Lens
Add-Result 'Opening it a second time keeps only one copy' ($p.Count -eq 1) ("{0} running" -f $p.Count)
$title = if ($p.Count -ge 1) { $p[0].Refresh(); $p[0].MainWindowTitle } else { '' }
Add-Result 'Opening it again brings its window to the front' ($title -eq 'GPU Lens') "window title: '$title'"

# 12. The alert link works
Start-Process 'gpulens:alert'
Start-Sleep -Seconds 4
$p = Get-Lens
Add-Result 'The alert link opens the running copy (no extra copy)' ($p.Count -eq 1) ("{0} running" -f $p.Count)

# 13-14. Watchdog: hidden AI job on the NVIDIA GPU must be detected and alerted
$alertsFile = Join-Path $data 'alerts.log'
$before = if (Test-Path $alertsFile) { @(Get-Content $alertsFile).Count } else { 0 }
& ollama stop llama3.2:1b 2>&1 | Out-Null
Start-Sleep -Seconds 2
$wait = 45
if ($settings) { $wait = [int]$settings.AlertAfterSeconds + 45 }
# One story can finish before the alert limit, so keep two generation loops going
# side by side: while one starts its next story, the other keeps the GPU busy.
$loop = 'while ($true) { & ollama run llama3.2:1b "Write a very long story of at least 3000 words about a robot who fixes GPUs. Do not stop early." | Out-Null }'
$encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($loop))  # avoids quoting problems
$jobs = @(1..2 | ForEach-Object {
    Start-Process powershell -ArgumentList "-NoProfile -WindowStyle Hidden -EncodedCommand $encoded" -WindowStyle Hidden -PassThru
    Start-Sleep -Seconds 3
})
$sw = [Diagnostics.Stopwatch]::StartNew()
$newAlert = $null
$nvPct = 0
while ($sw.Elapsed.TotalSeconds -lt $wait -and -not $newAlert) {
    Start-Sleep -Seconds 2
    $nvNow = & nvidia-smi --query-gpu=utilization.gpu --format=csv,noheader 2>&1
    if ((($nvNow | Out-String) -match '(\d+)\s*%') -and [int]$Matches[1] -gt $nvPct) { $nvPct = [int]$Matches[1] }
    if (Test-Path $alertsFile) {
        $lines = @(Get-Content $alertsFile)
        if ($lines.Count -gt $before) { $newAlert = ($lines[$before..($lines.Count - 1)] | Where-Object { $_ -match 'llama-server' } | Select-Object -First 1) }
    }
}
Add-Result 'AI job really used the NVIDIA GPU (checked with nvidia-smi)' ($nvPct -ge 30) ("NVIDIA busiest reading: $nvPct%")
Add-Result 'Watchdog alerted about the hidden AI job' ([bool]$newAlert) $(if ($newAlert) { "$newAlert (after {0:N0}s)" -f $sw.Elapsed.TotalSeconds } else { "no alert within $wait s" })
$pct = if ($newAlert -and $newAlert -match 'at (\d+)%') { [int]$Matches[1] } else { 0 }
Add-Result 'Alert shows real NVIDIA usage (not 0%)' ($pct -ge 50) "usage in alert: $pct%"

foreach ($j in $jobs) { try { Stop-Process -Id $j.Id -Force -ErrorAction SilentlyContinue } catch {} }
# The loops' own 'ollama run' clients end once the model is unloaded below.
Get-CimInstance Win32_Process -Filter "Name = 'ollama.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -match ' run llama3\.2:1b' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
& ollama stop llama3.2:1b 2>&1 | Out-Null

# 15. Still exactly one copy at the end
$p = Get-Lens
Add-Result 'GPU Lens still running fine at the end' ($p.Count -eq 1) ("{0} running" -f $p.Count)

$pass = @($results | Where-Object Result -eq 'PASS').Count
$results | Format-Table -AutoSize -Wrap | Out-String -Width 240 | Add-Content $outFile
"TOTAL: $pass of $($results.Count) passed" | Add-Content $outFile
"Finished $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')" | Add-Content $outFile
