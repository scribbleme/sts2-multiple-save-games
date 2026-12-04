param(
    [Parameter(Mandatory)][string]$FixtureRoot,
    [Parameter(Mandatory)][string]$HostExecutable,
    [Parameter(Mandatory)][string]$GuestExecutable,
    [Parameter(Mandatory)][string]$MainPack,
    [Parameter(Mandatory)][string]$DisposableSettings,
    [string]$ImportedHostSaves
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $FixtureRoot).Path.TrimEnd('\')
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
if (!$root.StartsWith($temp,[StringComparison]::OrdinalIgnoreCase)) { throw 'Fixture must be a dedicated temporary directory' }
$executables = @{
    host = (Resolve-Path -LiteralPath $HostExecutable).Path
    guest = (Resolve-Path -LiteralPath $GuestExecutable).Path
}
$settings = (Resolve-Path -LiteralPath $DisposableSettings).Path
$pack = (Resolve-Path -LiteralPath $MainPack).Path
foreach ($file in @($executables.host, $executables.guest, $settings)) {
    if (!$file.StartsWith($root + '\',[StringComparison]::OrdinalIgnoreCase)) { throw "Expected a staged file under the fixture root" }
}
if ($executables.host -eq $executables.guest) { throw 'Stage a separate executable and mods directory for each peer' }
foreach ($role in @('host','guest')) {
    $base = Split-Path -Parent $executables[$role]
    if (!(Test-Path -LiteralPath (Join-Path $base 'mods/InGameSmoke/InGameSmoke.dll'))) { throw "Missing $role test driver" }
    if (Test-Path -LiteralPath (Join-Path $base 'data_sts2_windows_x86_64/steam_api64.dll')) { throw 'Use an offline game copy' }
    $candidate = Test-Path -LiteralPath (Join-Path $base 'mods/MultipleSaveGames/MultipleSaveGames.dll')
    if ($candidate -ne ($role -eq 'host')) { throw "Unexpected candidate placement for $role" }
}

$exchange = Join-Path $root ('peer-' + [guid]::NewGuid().ToString('N').Substring(0,12))
foreach ($role in @('host','guest')) {
    $configuration = Join-Path $exchange "$role-user/SlayTheSpire2/default/1"
    New-Item $configuration -ItemType Directory -Force | Out-Null
    Copy-Item -LiteralPath $settings -Destination (Join-Path $configuration 'settings.save')
}

$phases = @('new','resume','abandon')
if ($ImportedHostSaves) {
    $source = (Resolve-Path -LiteralPath $ImportedHostSaves).Path
    if (!$source.StartsWith($root + '\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Use the output of the disposable beta import test' }
    $profile = New-Item "$exchange/host-user/SlayTheSpire2/default/1/modded/profile1" -ItemType Directory -Force
    Copy-Item -LiteralPath $source -Destination (Join-Path $profile.FullName 'saves') -Recurse
    $saves = Join-Path $profile.FullName 'saves'
    $copy = @(Get-ChildItem -LiteralPath $saves -Filter 'MultipleSaveGames_import_*.save')
    if ($copy.Count -ne 1) { throw 'Expected one imported host slot' }
    $run = Get-Content -LiteralPath $copy[0].FullName -Raw | ConvertFrom-Json
    [IO.File]::WriteAllText("$exchange/new-host-identity", ($copy[0].Name + '/' + $run.start_time))
    $originals = @(Get-ChildItem -LiteralPath $saves -Filter 'current_run*.save*') + @(Get-ChildItem "$saves/MultipleSaveGames" -Filter '*.name')
    $before = @($originals | Get-FileHash)
    $phases = @('resume')
}

function Start-Peer([string]$role, [string]$phase) {
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $executables[$role]
    $info.WorkingDirectory = Split-Path -Parent $info.FileName
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WindowStyle = 'Hidden'
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.EnvironmentVariables['MSG_SMOKE_ROOT'] = $root
    $info.EnvironmentVariables['MSG_PEER_ROLE'] = $role
    $info.EnvironmentVariables['MSG_PEER_EXCHANGE'] = $exchange
    $info.EnvironmentVariables['MSG_PEER_PHASE'] = $phase
    if ($ImportedHostSaves) { $info.EnvironmentVariables['MSG_PEER_IMPORTED'] = '1' }
    $info.EnvironmentVariables['APPDATA'] = Join-Path $exchange "$role-user"
    $info.EnvironmentVariables['LOCALAPPDATA'] = $info.EnvironmentVariables['APPDATA']
    $log = Join-Path $exchange "$phase-$role-engine.log"
    $info.Arguments = '--headless --force-steam=off --max-fps 120 --quit-after 18000 --main-pack "{0}" --log-file "{1}"' -f $pack,$log
    $process = [Diagnostics.Process]::Start($info)
    $process.BeginOutputReadLine()
    $process.BeginErrorReadLine()
    return $process
}

foreach ($phase in $phases) {
    $roles = if ($phase -eq 'abandon') { @('host') } else { @('host','guest') }
    $launched = @{}
    try {
        foreach ($role in $roles) { $launched[$role] = Start-Peer $role $phase }
        foreach ($role in $roles) {
            $process = $launched[$role]
            if (!$process.WaitForExit(165000)) { throw "$phase/$role timed out" }
            $marker = Join-Path $exchange "$phase-$role-pass"
            if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $marker)) {
                throw "$phase/$role failed. See the phase diagnostics in $exchange"
            }
            Write-Output "PASS $phase/$role"
        }
    }
    finally {
        foreach ($process in $launched.Values) {
            if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
            $process.Dispose()
        }
    }
}
if ($ImportedHostSaves) {
    foreach ($original in $before) {
        if ((Get-FileHash -LiteralPath $original.Path).Hash -ne $original.Hash) { throw 'Import source changed after peer resume' }
    }
}
Write-Output "Disposable results: $exchange"
