# Run in a fresh PowerShell process against an isolated Windows player with
# Data/Bgm/tone.wav (continuous test tone) and Data/Bgm/AMB_Rain.ogg.
param(
    [Parameter(Mandatory)] [string] $Player,
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [string] $FFmpeg = (Get-Command ffmpeg -ErrorAction Stop).Source
)
$ErrorActionPreference = 'Stop'
$Player = (Resolve-Path -LiteralPath $Player).Path
$root = Split-Path -Parent $Player
$dir = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
foreach ($asset in 'tone.wav', 'AMB_Rain.ogg') {
    if (!(Test-Path -LiteralPath "$root\Data\Bgm\$asset")) { throw "Missing audio fixture $asset" }
}

# Exercise the player's actual token implementation without starting Unity objects.
$assembly = [Reflection.Assembly]::LoadFrom("$root\ArisStudio_Data\Managed\Assembly-CSharp.dll")
$type = $assembly.GetType('ArisStudio.Core.InFlightAssetLoads', $true)
$loads = [Activator]::CreateInstance($type, $true)
for ($i = 0; $i -lt 10000; $i++) {
    $key = "asset-$i"
    $old = $loads.Begin($key)
    $loads.Invalidate("ASSET-$i")
    if ($loads.Contains($key)) { throw "Invalidation left $key pending" }
    $current = $loads.Begin($key)
    $loads.Finish($key, $old)
    if ($old -eq $current -or !$loads.IsCurrent($key, $current)) { throw "Stale completion removed $key" }
    $loads.Finish($key, $current)
    if ($loads.Contains($key)) { throw "Completion left $key pending" }
}
$old = $loads.Begin('rain')
$loads.Clear()
$current = $loads.Begin('RAIN')
$loads.Finish('rain', $old)
if (!$loads.IsCurrent('rain', $current)) { throw 'Reset reused a token' }
$loads.Finish('rain', $current)
'Passed 10000 invalidations, replacements and completions, plus session reset.'

# amb load executes during playback. An immediate play must wait for the
# declared file and stop must cancel only playback, leaving the preload available.
$script = @'
load bgm A AMB_Rain.ogg
load bgm B tone.wav
load end
bgm set A
wait 1
bgm fade 0 0
bgm stop
bgm set B
wait 1
bgm stop
bgm set A
wait 1
bgm vol 0
bgm stop
bgm set B
wait 1
bgm stop
bgm play
wait 1
bgm stop
amb load testRain tone.wav
amb play testRain 0
wait 1
amb stop 0
amb load testReplay tone.wav
amb play testReplay 0
amb stop 0
wait 1
amb play testReplay 0
wait 1
amb stop 0
bgm vol 0.3
bgm set A
wait 1
bgm fade 0 0
bgm down
wait 1.2
bgm set B
wait 1
bgm stop
bgm set A
wait 1
bgm fade 0 0
bgm stop fade 0.3
wait 0.5
bgm set B
wait 1
'@
$prefix = Join-Path $dir ("player-" + [guid]::NewGuid().ToString('N').Substring(0,8))
$config = @{
    scriptPath = "$prefix.txt"
    outputPath = "$prefix.mp4"
    statusPath = "$prefix-status.json"
    ffmpegPath = $FFmpeg
    width = 960
    height = 720
    fps = 30
    preset = 'ultrafast'
    hideUiMenu = $true
    maxDurationSeconds = 45
    tailSeconds = 0.35
}
[IO.File]::WriteAllText($config.scriptPath, $script)
[IO.File]::WriteAllText("$prefix.json", ($config | ConvertTo-Json))
"Testing $prefix"
$proc = Start-Process -FilePath $Player -WorkingDirectory $root -WindowStyle Hidden -PassThru -ArgumentList @(
    '-batchmode', '-screen-fullscreen', '0', '--export-config', ('"{0}.json"' -f $prefix),
    '-logFile', ('"{0}.log"' -f $prefix))
if (!$proc.WaitForExit(120000)) { $proc.Kill(); throw 'Export timed out' }
$status = Get-Content -LiteralPath $config.statusPath -Raw | ConvertFrom-Json
if ($proc.ExitCode -ne 0 -or $status.phase -ne 'done') { throw "Export failed $($status.error)" }
if (Select-String -LiteralPath "$prefix.log" -Pattern 'Exception|Failed to load|Rejected Ambience|\[Script .*\] Error') {
    throw "Player reported an error in $prefix.log"
}

function Test-AudioWindow([string]$Label, [string]$Start, [bool]$Audible) {
    $stats = & $FFmpeg -hide_banner -nostats -i $config.outputPath -vn -af "atrim=start=${Start}:duration=0.18,astats" -f null - 2>&1
    $match = [regex]::Matches(($stats -join " "), 'RMS level dB: (-inf|[-\d.]+)')
    if ($LASTEXITCODE -ne 0 -or !$match.Count) { throw "No RMS measurement at $Start" }
    $value = $match[-1].Groups[1].Value
    $level = if ($value -eq '-inf') { [double]::NegativeInfinity } else { [double]::Parse($value, [cultureinfo]::InvariantCulture) }
    "$Label at $Start s = $value dBFS"
    if (($Audible -and $level -lt -60) -or (!$Audible -and $level -gt -85)) { throw "Unexpected level for $Label" }
}
Test-AudioWindow 'initial track A' '0.68' $true
Test-AudioWindow 'fade 0 / stop / set B' '1.68' $true
Test-AudioWindow 'track A before explicit mute' '2.68' $true
Test-AudioWindow 'vol 0 / stop / set B' '3.68' $false
Test-AudioWindow 'vol 0 / stop / play' '4.68' $false
Test-AudioWindow 'pending ambience alias' '5.68' $true
Test-AudioWindow 'cancelled ambience playback' '6.68' $false
Test-AudioWindow 'cached ambience after stop' '7.68' $true
Test-AudioWindow 'fade 0 / down / set B' '10.88' $true
Test-AudioWindow 'fade 0 / stop fade / set B' '13.38' $true
