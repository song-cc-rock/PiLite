param([string]$Evidence)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
# Compare stable landmarks only. Version strings, provider controls and font
# rasterization differ and still require a side-by-side visual inspection.
function Measure-Landmarks([string]$prefix) {
  $welcome = [Drawing.Bitmap]::new((Join-Path $Evidence "${prefix}welcome.png"))
  $settings = [Drawing.Bitmap]::new((Join-Path $Evidence "${prefix}settings.png"))
  try {
    $x = [int](($welcome.Width + 286) / 2 + [Math]::Min(820, $welcome.Width - 318) / 2 - 26)
    $send = @(for ($y=140; $y -lt $welcome.Height; $y++) {
      $p = $welcome.GetPixel($x,$y)
      if ($p.B -gt 195 -and $p.B - $p.R -gt 40) { $y }
    })
    if (!$send.Count) { throw "No send button in ${prefix}welcome.png" }
    $top = 0
    for ($y=28; $y -lt $settings.Height; $y++) {
      if ($settings.GetPixel(160,$y).R -gt 225) { $top=$y; break }
    }
    if (!$top) { throw 'Settings surface not found' }
    return @{width=$welcome.Width; height=$welcome.Height; sendTop=$send[0]; panelTop=$top; title=$settings.GetPixel(5,8).R; shade=$settings.GetPixel(5,75).R}
  } finally { $welcome.Dispose(); $settings.Dispose() }
}
# Frozen WPF v0.2.34, 96 DPI, Actions run 52881643980 (comparison.json).
$reference = @{ width=1028; height=779; sendTop=438; panelTop=83; title=245; shade=152 }
$candidate = Measure-Landmarks ''
@{ reference=$reference; candidate=$candidate } | ConvertTo-Json | Tee-Object -FilePath (Join-Path $Evidence 'comparison.json')
foreach ($key in $reference.Keys) {
  $limit = switch ($key) { 'sendTop' { 5 } 'panelTop' { 2 } 'title' { 1 } 'shade' { 1 } default { 0 } }
  if ([Math]::Abs($reference[$key] - $candidate[$key]) -gt $limit) { throw "Visual mismatch: $key" }
}
