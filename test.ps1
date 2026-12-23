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
    }
    if ($steps[-1] -notmatch '%') { Check "$($r[0]) level" 'none' '%' }
}

# Captured replies: product id, report bytes, level.
$captures = @(
    @('05ac:024f', '20 01 00 1f', 31),                      # this repository's own dongle
    @('05ac:024f', '20 01 00 5c', 92),                      # AJAZZ AK820 MAX
    @('046a:0330', '08 04 00 00 00 02 5f 00 0f f4', 95),    # Compx mouse receiver
    @('25a7:2420', '00 01 3a 00 01', 58),                   # Akko receiver
    @('3151:4011', '00 34 00 01 01 01 01', -2),             # MonsGeek: byte 2 = 0 is "no answer from the keyboard"
    @('3151:4011', '00 34 34 01 01 01 01', 52)
)
foreach ($c in $captures) {
    $vendor, $product = $c[0] -split ':'
    $row = $rows | Where-Object { $_[2] -match "$vendor`:[^ ]*$product" } | Select-Object -First 1
    $frame = New-Object byte[] 65
    $i = 0; foreach ($b in $c[1] -split ' ') { $frame[$i++] = [Convert]::ToByte($b, 16) }
    Check "$($c[0]) $($c[1])" (Call Match @((($row[4] -split '>')[-1]).Trim(), $frame)) $c[2]
}

# Level formats.
foreach ($t in @(@('%4', '02', 50), @('%255', '80', 50), @('%m', 'd5', 85), @('%a', '15', 100), @('%n+', '17', 75), @('%w', 'e8 03', 100), @('%V', '0e e3', 50), @('%v', 'e3 0e', 50), @('!01 %', '01 32', -2), @('%', '65', -2))) {
    $frame = [byte[]]($t[1] -split ' ' | ForEach-Object { [Convert]::ToByte($_, 16) })
    Check $t[0] (Call Match @($t[0], $frame)) $t[2]
}
$request = Call Bytes @('00 20 01 :33 +', 33)
Check 'checksum' $request[32] 0x21

if ($fail) { exit 1 }
$ids = ($rows | ForEach-Object { $_[2] -split ' ' | ForEach-Object { $v, $p = $_ -split ':'; $p -split ',' | ForEach-Object { "$v`:$_" } } } | Sort-Object -Unique).Count
"OK: $($rows.Count) protocols, $ids device ids"
