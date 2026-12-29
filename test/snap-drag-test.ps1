# Focused state-machine tests for edge snapping while dragging.
$exePath = if ($env:DSH_FLOAT_WIDGET_EXE) { $env:DSH_FLOAT_WIDGET_EXE } else { (Resolve-Path (Join-Path $PSScriptRoot '..\bin\DshFloatWidget.exe')).Path }
$asm = [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($exePath))
$type = $asm.GetType('DshFloatWidget.FloatForm', $true)
$flags = [System.Reflection.BindingFlags]'NonPublic,Static'
$m = $type.GetMethod('SnapAxis', $flags)
if ($m -eq $null) { throw 'SnapAxis not found' }
$script:fail = 0

function New-AxisState {
  return @{ lockNear = $false; lockFar = $false; relNear = $false; relFar = $false }
}

function Invoke-Axis([hashtable]$s, [int]$raw, [int]$size, [int]$start, [int]$end) {
  $a = @($raw, $size, $start, $end, [bool]$s.lockNear, [bool]$s.lockFar, [bool]$s.relNear, [bool]$s.relFar, 0)
  $snap = [int]$m.Invoke($null, $a)
  $s.lockNear = [bool]$a[4]
  $s.lockFar = [bool]$a[5]
  $s.relNear = [bool]$a[6]
  $s.relFar = [bool]$a[7]
  return [pscustomobject]@{ Snapped = $snap; Raw = [int]$a[8] }
}

function Assert-Axis([string]$name, [hashtable]$s, [int]$raw, [int]$size, [int]$start, [int]$end,
  [int]$snapped, [int]$adjustedRaw, [bool]$lockNear, [bool]$lockFar, [bool]$relNear, [bool]$relFar) {
  $r = Invoke-Axis $s $raw $size $start $end
  $ok = ($r.Snapped -eq $snapped -and $r.Raw -eq $adjustedRaw -and
         $s.lockNear -eq $lockNear -and $s.lockFar -eq $lockFar -and
         $s.relNear -eq $relNear -and $s.relFar -eq $relFar)
  if (-not $ok) { $script:fail++ }
  "{0}: {1} raw={2} -> snapped={3} raw'={4} locks=({5},{6}) released=({7},{8})" -f `
    ($(if ($ok) { 'PASS' } else { 'FAIL' })), $name, $raw, $r.Snapped, $r.Raw,
    $s.lockNear, $s.lockFar, $s.relNear, $s.relFar
}

$size = 360
$start = 0
$end = 2560

# Right edge: first approach snaps and resets raw to the edge; moving inward stays snapped
# until the inward distance exceeds 10, then moves freely after the 10..20 hysteresis band.
$h = New-AxisState
Assert-Axis 'right: free far inside' $h 2000 $size $start $end 2000 2000 $false $false $false $false
Assert-Axis 'right: enter snap zone at 10px' $h 2190 $size $start $end 2200 2200 $false $true $false $false
Assert-Axis 'right: 1px inward while locked' $h 2199 $size $start $end 2200 2199 $false $true $false $false
Assert-Axis 'right: 10px inward still locked' $h 2190 $size $start $end 2200 2190 $false $true $false $false
Assert-Axis 'right: 11px inward releases' $h 2189 $size $start $end 2189 2189 $false $false $false $true
Assert-Axis 'right: released inside band stays free' $h 2185 $size $start $end 2185 2185 $false $false $false $true
Assert-Axis 'right: 30px inward clears release' $h 2170 $size $start $end 2170 2170 $false $false $false $false
Assert-Axis 'right: return to band re-snaps and resets raw' $h 2180 $size $start $end 2200 2200 $false $true $false $false

# Outward overshoot while locked must not accumulate: a following 11px inward move releases.
$h2 = New-AxisState
Assert-Axis 'overshoot: lock at right' $h2 2190 $size $start $end 2200 2200 $false $true $false $false
Assert-Axis 'overshoot: push far outward' $h2 2300 $size $start $end 2200 2200 $false $true $false $false
Assert-Axis 'overshoot: 5px inward stays snapped' $h2 2195 $size $start $end 2200 2195 $false $true $false $false
Assert-Axis 'overshoot: 11px inward releases immediately' $h2 2189 $size $start $end 2189 2189 $false $false $false $true
Assert-Axis 'overshoot: reverse inward step stays free' $h2 2195 $size $start $end 2195 2195 $false $false $false $true
Assert-Axis 'overshoot: back at edge re-arms lock' $h2 2200 $size $start $end 2200 2200 $false $true $false $false

# Fast fling from far inside straight past the edge must still snap when crossing the band.
$h3 = New-AxisState
Assert-Axis 'fling: start free' $h3 2150 $size $start $end 2150 2150 $false $false $false $false
Assert-Axis 'fling: jump past edge' $h3 2230 $size $start $end 2200 2200 $false $true $false $false

# Left edge symmetric.
$l = New-AxisState
Assert-Axis 'left: free' $l 100 $size $start $end 100 100 $false $false $false $false
Assert-Axis 'left: snap at 15px' $l 15 $size $start $end 0 0 $true $false $false $false
Assert-Axis 'left: drag outward while locked' $l -30 $size $start $end 0 0 $true $false $false $false
Assert-Axis 'left: 5px inward stays snapped' $l 5 $size $start $end 0 5 $true $false $false $false
Assert-Axis 'left: 11px inward releases' $l 11 $size $start $end 11 11 $false $false $true $false
Assert-Axis 'left: 31px inward frees' $l 31 $size $start $end 31 31 $false $false $false $false
Assert-Axis 'left: approach again snaps' $l 15 $size $start $end 0 0 $true $false $false $false

# Top/bottom edges use the same axis machine on y; check both directions.
$vSize = 562
$v = New-AxisState
Assert-Axis 'top: free' $v 300 $vSize $start 1528 300 300 $false $false $false $false
Assert-Axis 'top: snap at 8px' $v 8 $vSize $start 1528 0 0 $true $false $false $false
Assert-Axis 'top: outward overshoot discarded' $v -40 $vSize $start 1528 0 0 $true $false $false $false
Assert-Axis 'top: 6px inward locked' $v 6 $vSize $start 1528 0 6 $true $false $false $false
Assert-Axis 'top: 11px inward releases' $v 11 $vSize $start 1528 11 11 $false $false $true $false
$vb = New-AxisState
Assert-Axis 'bottom: free' $vb 800 $vSize $start 1528 800 800 $false $false $false $false
Assert-Axis 'bottom: snap at 12px from edge' $vb 954 $vSize $start 1528 966 966 $false $true $false $false
Assert-Axis 'bottom: overshoot discarded' $vb 1150 $vSize $start 1528 966 966 $false $true $false $false
Assert-Axis 'bottom: 11px inward releases' $vb 955 $vSize $start 1528 955 955 $false $false $false $true

# Corner: both axes locked at bottom-right; outward overshoot in both axes is discarded,
# then a diagonal 11px inward drag unlocks both together (not stuck at the corner).
$cx = New-AxisState
$cy = New-AxisState
$null = Invoke-Axis $cx 2190 360 0 2560
$null = Invoke-Axis $cy 954 562 0 1528
Assert-Axis 'corner x: outward+right overshoot stays flush' $cx 2300 360 0 2560 2200 2200 $false $true $false $false
Assert-Axis 'corner y: outward+down overshoot stays flush' $cy 1150 562 0 1528 966 966 $false $true $false $false
Assert-Axis 'corner x: diagonal inward 11px unlocks' $cx 2189 360 0 2560 2189 2189 $false $false $false $true
Assert-Axis 'corner y: diagonal inward 11px unlocks' $cy 955 562 0 1528 955 955 $false $false $false $true
Assert-Axis 'corner x: continue inward frees' $cx 2150 360 0 2560 2150 2150 $false $false $false $false
Assert-Axis 'corner y: continue inward frees' $cy 918 562 0 1528 918 918 $false $false $false $false
Assert-Axis 'corner x: return to corner snaps' $cx 2180 360 0 2560 2200 2200 $false $true $false $false
Assert-Axis 'corner y: return to corner snaps' $cy 946 562 0 1528 966 966 $false $true $false $false

# Oversized window: no snapping and raw is untouched.
$big = New-AxisState
Assert-Axis 'oversized window passes through' $big 50 3000 0 2560 50 50 $false $false $false $false

if ($script:fail -gt 0) { throw "snap-drag-test: $($script:fail) failed" }
'snap-drag-test: all checks passed'
