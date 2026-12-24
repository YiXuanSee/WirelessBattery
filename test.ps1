# Checks the protocol table without any device: replies captured from real ones must give the level their owners saw.
# Run after build.cmd:  pwsh -File test.ps1   (or powershell -File test.ps1)
$ErrorActionPreference = 'Stop'
$app = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$PSScriptRoot\BtBattery.exe")).GetType('App')
$any = [Reflection.BindingFlags]'NonPublic,Public,Static,Instance'
function Call($name, [object[]]$a) {
    $plain = New-Object object[] $a.Count # without PowerShell's wrappers, which Invoke refuses
    for ($k = 0; $k -lt $a.Count; $k++) { $plain[$k] = $a[$k].PSObject.BaseObject }
    $app.GetMethod($name, $any).Invoke($null, $plain)
}
$rows = $app.GetField('Protocols', $any).GetValue($null) | ForEach-Object { ,($_ -split '\|', 6) }
$fail = 0
function Check($what, $got, $want) { if ("$got" -ne "$want") { $script:fail++; Write-Host "FAIL $what`: got $got, want $want" } }

# Every row must parse: ids, collections, requests and reply patterns.
foreach ($r in $rows) {
    if ($r[1] -notmatch '^[mkhc]$') { Check "$($r[0]) kind" $r[1] 'm, k, h or c' }
    foreach ($id in $r[2] -split ' ') { if ($id -notmatch '^[0-9a-f]{4}:(\*|[0-9a-f]{4}(,[0-9a-f]{4})*)$') { Check "$($r[0]) id" $id 'vendor:product' } }
    foreach ($c in $r[3] -split '[ &]') { if ($c -notmatch '^(any|vendor|([0-9a-f]+)?(/[0-9a-f]+)?(@\d+)?)$' -or !$c) { Check "$($r[0]) collection" $c 'page/usage@interface' } }
    $steps = $r[4] -split ';'
    foreach ($s in $steps) {
        $ask, $reply = ($s -split '>').Trim()
        $ask = $ask -replace '^[FI] ?', ''
        $size = if ($ask -match ':(\d+)') { [int]$Matches[1] } else { 128 }
        if ($ask -and !(Call Bytes @($ask, $size))) { Check "$($r[0]) request" 'null' 'bytes' }
        [void](Call Match @($reply, (New-Object byte[] 128)))
        foreach ($t in $reply -split ' ') { if ($t -notmatch '^(\.\.|@\d+|[!=&]?[0-9a-f]{2}|%(\d+|m|a|n\+|w|V|v)?)$') { Check "$($r[0]) reply" $t 'a known token' } }
    }
    if ($steps[-1] -notmatch '%') { Check "$($r[0]) level" 'none' '%' }
}

# Captured replies: product id, report bytes, level (+256: charging).
$captures = @(
    @('05ac:024f', '20 01 00 1f', 31),                      # this repository's own dongle
    @('05ac:024f', '20 01 00 5c', 92),                      # AJAZZ AK820 MAX
    @('046a:0330', '08 04 00 00 00 02 5f 00 0f f4', 95),    # Compx mouse receiver
    @('25a7:2420', '00 01 3a 00 01', 58),                   # Akko receiver
    @('3151:4011', '00 34 00 01 01 01 01', -2),             # MonsGeek: byte 2 = 0 is "no answer from the keyboard"
    @('3151:4011', '00 34 34 01 01 01 01', 52),
    @('33e4:3617', '00 a1 00 02 02 00 83 01 60', (256 + 96)) # charging; from a WLmouse with the same protocol
)
foreach ($c in $captures) {
    $vendor, $product = $c[0] -split ':'
    $row = $rows | Where-Object { $_[2] -match "$vendor`:[^ ]*$product" } | Select-Object -First 1
    $frame = New-Object byte[] 65
    $i = 0; foreach ($b in $c[1] -split ' ') { $frame[$i++] = [Convert]::ToByte($b, 16) }
    Check "$($c[0]) $($c[1])" (Call Match @((($row[4] -split '>')[-1]).Trim(), $frame)) $c[2]
}

# Level formats.
foreach ($t in @(@('%4', '02', 50), @('%255', '80', 50), @('%m', 'd5', 85), @('%a', '15', 100), @('%n+', '17', 75), @('%w', 'e8 03', 100), @('%V', '0e e3', 50), @('%v', 'e3 0e', 50), @('!01 %', '01 32', -2), @('%', '65', -2),
    # charging: +256, but not when full; a reply without that byte still has its level
    @('% =01', '32 01', 306), @('% =01', '32 02', 50), @('% =01', '64 01', 100), @('% =01', '32', 50), @('%m @0 &80', 'd5', 341), @('%m @0 &80', '55', 85), @('% @1 =01 @1 =02', '32 02', 306))) {
    $frame = [byte[]]($t[1] -split ' ' | ForEach-Object { [Convert]::ToByte($_, 16) })
    Check $t[0] (Call Match @($t[0], $frame)) $t[2]
}
# Logitech: battery feature, status byte, charging. 3 / 81: full.
foreach ($t in @(@(0x1004, 0, $false), @(0x1004, 1, $true), @(0x1004, 2, $true), @(0x1004, 3, $false), @(0x1004, 4, $false), @(0x1000, 4, $true), @(0x1000, 3, $false),
    @(0x1001, 0x00, $false), @(0x1001, 0x80, $true), @(0x1001, 0x81, $false), @(0x1001, 0x82, $false))) {
    Check "Logitech $($t[0]) status $($t[1])" (Call LogitechCharging @($t[0], [byte[]](50, 0, $t[1]))) $t[2]
}
$request = Call Bytes @('00 20 01 :33 +', 33)
Check 'checksum' $request[32] 0x21

# Store licence rules: active, trial, hours until the trial ends (none: no end known), expected state.
$now = [DateTimeOffset]::Now
foreach ($l in @(
    @($true, $false, $null, 'Full'),
    @($true, $true, 168, 'Trial'), @($true, $true, 0.01, 'Trial'),
    @($true, $true, 0, 'Expired'), @($true, $true, -1, 'Expired'),   # ended while running
    @($false, $true, -1, 'Expired'),
    @($false, $true, $null, 'Unknown'),                              # what Windows says without a licence: must not lock
    @($false, $false, -1, 'Expired'),                                # ended trial reported as no licence
    @($false, $false, $null, 'Unknown'), @($false, $false, 24, 'Unknown') # no answer: must not lock
)) {
    $end = if ($null -eq $l[2]) { [DateTimeOffset]::MaxValue } else { $now.AddHours($l[2]) }
    Check "licence active=$($l[0]) trial=$($l[1]) hours=$($l[2])" (Call Judge @($l[0], $l[1], $end, $now)) $l[3]
}
# Trial end: active, trial, answered end, known end, expected (hours; 0 = none).
foreach ($e in @(@($true, $true, 5, 0, 5), @($false, $true, 0, 5, 5), @($false, $false, 0, 5, 5), @($true, $false, 0, 5, 0), @($true, $true, 9, 5, 9), @($false, $true, 0, 0, 0))) {
    $a, $k, $w = $e[2..4] | ForEach-Object { if ($_) { $now.AddHours($_) } else { [DateTimeOffset]::MaxValue } }
    Check "trial end $e" (Call TrialEnd @($e[0], $e[1], $a, $k)) $w
}
foreach ($t in @(@(168, '7 days'), @(167.5, '7 days'), @(24, '1 day'), @(23.5, '24 hours'), @(0.2, '1 hour'))) {
    Check "time left $($t[0])" (Call TimeLeft @([TimeSpan]::FromHours($t[0]))) $t[1]
}
# Updates: the version a release page is for, and one version number everywhere.
$tag = 'https://github.com/YiXuanSee/WirelessBattery/releases/tag/'
foreach ($u in @(@('v1.10.0', '1.10.0'), @('v1.2', ''), @('1.2.0', ''), @('v1.2.0/../x', ''), @('v1.2.0-beta', ''))) { Check "release $($u[0])" (Call VersionOf @(,"$tag$($u[0])")) $u[1] }
Check 'version in Program.cs' $app.Assembly.GetName().Version ([xml](Get-Content "$PSScriptRoot\store\AppxManifest.xml")).Package.Identity.Version
if ($fail) { exit 1 }
$ids = ($rows | ForEach-Object { $_[2] -split ' ' | ForEach-Object { $v, $p = $_ -split ':'; $p -split ',' | ForEach-Object { "$v`:$_" } } } | Sort-Object -Unique).Count
"OK: $($rows.Count) protocols, $ids device ids"
