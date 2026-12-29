Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
$exePath = if ($env:DSH_FLOAT_WIDGET_EXE) { $env:DSH_FLOAT_WIDGET_EXE } else { (Resolve-Path (Join-Path $PSScriptRoot '..\bin\DshFloatWidget.exe')).Path }
$asm = [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($exePath))
$type = $asm.GetType('DshFloatWidget.FloatForm', $true)
$flags = [System.Reflection.BindingFlags]'NonPublic,Static'
$m = $type.GetMethod('ComputeAnchoredToggleBounds', $flags)
if ($m -eq $null) { throw 'ComputeAnchoredToggleBounds not found' }
$fail = 0
function Assert-Rect([string]$name, [System.Drawing.Rectangle]$actual, [System.Drawing.Rectangle]$expected) {
  $ok = ($actual -eq $expected)
  if (-not $ok) { $script:fail++ }
  "{0}: {1} actual={2} expected={3}" -f ($(if($ok){'PASS'}else{'FAIL'}), $name, $actual, $expected)
}
function Invoke-Toggle([System.Drawing.Rectangle]$anchor, [bool]$valid, [System.Drawing.Rectangle]$wa, [bool]$sL, [bool]$sR, [bool]$sT, [bool]$sB, [bool]$toExpanded, [bool]$locked, [int]$lockedX = 0, [int]$lockedY = 0) {
  return $m.Invoke($null, @($anchor, $valid, $wa, $sL, $sR, $sT, $sB, $toExpanded, $locked, $lockedX, $lockedY))
}
$wa = New-Object System.Drawing.Rectangle 0,0,2560,1528
$expandedOnEdge = New-Object System.Drawing.Rectangle 2200,966,360,562
$collapsedTop = New-Object System.Drawing.Rectangle 2247,4,300,52

# Locked: always keep the recorded top-left anchor; ClampToScreen may shift it temporarily, and collapse restores the anchor.
$r = Invoke-Toggle $expandedOnEdge $true $wa $false $false $false $false $false $true 2200 1058
Assert-Rect 'locked expanded -> collapsed keeps top-left' $r (New-Object System.Drawing.Rectangle 2200,1058,300,52)
$r = Invoke-Toggle $collapsedTop $true $wa $false $false $false $false $true $true 2247 4
Assert-Rect 'locked collapsed -> expanded uses anchor' $r (New-Object System.Drawing.Rectangle 2247,4,360,562)
$cur = $collapsedTop
for ($i = 0; $i -lt 3; $i++) {
  $cur = Invoke-Toggle $cur $true $wa $false $false $false $false $true $true 2247 4
  $cur = Invoke-Toggle $cur $true $wa $false $false $false $false $false $true 2247 4
}
Assert-Rect 'locked three expand/collapse cycles stay at anchor' $cur (New-Object System.Drawing.Rectangle 2247,4,300,52)

# Unlocked floating (not snapped): fix the top-left anchor, never follow the clamped expanded bounds.
$floating = New-Object System.Drawing.Rectangle 100,200,300,52
$r = Invoke-Toggle $floating $true $wa $false $false $false $false $true $false
Assert-Rect 'unlocked floating -> expanded keeps top-left' $r (New-Object System.Drawing.Rectangle 100,200,360,562)
$r = Invoke-Toggle $r $true $wa $false $false $false $false $false $false
Assert-Rect 'unlocked floating expanded -> collapsed keeps top-left' $r $floating
# Near-top anchor clamped temporarily while expanded: collapse returns to the stored anchor.
$nearTop = New-Object System.Drawing.Rectangle 2247,4,300,52
$expandedNearTop = Invoke-Toggle $nearTop $true $wa $false $false $false $false $true $false
Assert-Rect 'unlocked near-top -> expanded from anchor' $expandedNearTop (New-Object System.Drawing.Rectangle 2247,4,360,562)
# While expanded, ClampToScreen may temporarily move the window (e.g. 2192,8), but the stored
# reference passed to the next toggle is still the user's anchor: collapsing restores it exactly.
$r = Invoke-Toggle $nearTop $true $wa $false $false $false $false $false $false
Assert-Rect 'unlocked expanded(clamped) -> collapsed restores anchor' $r $nearTop
$cur = $nearTop
for ($i = 0; $i -lt 3; $i++) {
  $cur = Invoke-Toggle $cur $true $wa $false $false $false $false $true $false
  $cur = Invoke-Toggle $cur $true $wa $false $false $false $false $false $false
}
Assert-Rect 'unlocked near-top three cycles stay at anchor' $cur $nearTop

# Unlocked snapped edges: preserve flush edges while expanding/collapsing, reversible.
$brCollapsed = New-Object System.Drawing.Rectangle 2260,1476,300,52
$r = Invoke-Toggle $brCollapsed $true $wa $false $true $false $true $true $false
Assert-Rect 'unlocked bottom-right collapsed -> expanded flush' $r (New-Object System.Drawing.Rectangle 2200,966,360,562)
$r = Invoke-Toggle $r $true $wa $false $true $false $true $false $false
Assert-Rect 'unlocked bottom-right expanded -> collapsed flush' $r $brCollapsed
$trCollapsed = New-Object System.Drawing.Rectangle 2260,0,300,52
$r = Invoke-Toggle $trCollapsed $true $wa $false $true $true $false $true $false
Assert-Rect 'unlocked top-right collapsed -> expanded flush' $r (New-Object System.Drawing.Rectangle 2200,0,360,562)
$r = Invoke-Toggle $r $true $wa $false $true $true $false $false $false
Assert-Rect 'unlocked top-right expanded -> collapsed flush' $r $trCollapsed
$tlCollapsed = New-Object System.Drawing.Rectangle 0,0,300,52
$r = Invoke-Toggle $tlCollapsed $true $wa $true $false $true $false $true $false
Assert-Rect 'unlocked top-left collapsed -> expanded flush' $r (New-Object System.Drawing.Rectangle 0,0,360,562)
$r = Invoke-Toggle $r $true $wa $true $false $true $false $false $false
Assert-Rect 'unlocked top-left expanded -> collapsed flush' $r $tlCollapsed

if ($fail -gt 0) { throw "lock-toggle-test: $fail failed" }
'lock-toggle-test: all checks passed'
