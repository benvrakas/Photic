# Compiles the shaders of PhoticNative, eight at a time. Called by build-native.cmd, from the folder of the plugin.
# Each one twice: with rays (shader model 6.5, g_name), and with NO_RAYS for cards without them and for the mode Voxel (6.0, nr_name). bin\norays.h includes all of the second kind.
# Path tracing and glass only exist with rays, Gather only without.
$dxc = 'C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64\dxc.exe'
# start of the shader, name in C++, header, file, and whether it is the version for glass
$list = @(
  'Main g_trace trace.h trace.hlsl',
  'Compare g_compare compare.h gi.hlsl',
  'Gather g_gather gather.h gi.hlsl', # only without rays
  'Settle g_settle settle.h gi.hlsl',
  'Temporal g_temporal temporal.h gi.hlsl',
  'Smooth g_smooth smooth.h gi.hlsl',
  'Reference g_reference reference.h gi.hlsl',
  'Paths g_paths paths.h gi.hlsl',
  'LightGrid g_lightGrid lightgrid.h volume.hlsl',
  'LightFog g_lightFog lightfog.h volume.hlsl',
  'SiltBed g_siltBedCode siltbed.h silt.hlsl',
  'SiltMove g_siltMoveCode siltmove.h silt.hlsl',
  'SiltPress g_siltPressCode siltpress.h silt.hlsl',
  'SiltDone g_siltDoneCode siltdone.h silt.hlsl',
  'SiltKeep g_siltKeepCode siltkeep.h silt.hlsl',
  'LightPoints g_lightPoints lightpoints.h silt.hlsl',
  'AddUp g_addUp addup.h volume.hlsl',
  'Fit g_fit fit.h volume.hlsl',
  'Bend g_bend bend.h bend.hlsl',
  'SeaRays g_seaRays searays.h sea.hlsl',
  'SeaCalm g_seaCalm seacalm.h sea.hlsl',
  'GlassRays g_glassRays glassrays.h sea.hlsl GLASS',
  'GlassCalm g_glassCalm glasscalm.h sea.hlsl GLASS',
  'AirShadow g_airShadow airshadow.h air.hlsl',
  'FindGlow g_findGlow findglow.h findglow.hlsl'
)
$voxels = @('VoxelEmpty', 'VoxelStore', 'VoxelNew', 'VoxelReady', 'VoxelFill', 'VoxelWide') # these make the voxels and only exist without rays
$running = @(); $bad = 0
function Wait-One { param($all) while (-not ($all | Where-Object { $_.HasExited })) { Start-Sleep -Milliseconds 50 }; $done = @($all | Where-Object { $_.HasExited }); foreach ($p in $done) { $p.WaitForExit(); if ($p.ExitCode -ne 0) { $script:bad++ } }; @($all | Where-Object { -not $done.Contains($_) }) }
$second = @($list | Where-Object { $_ -notmatch '^(Reference|Paths|Glass\w*) ' })
foreach ($rays in $true, $false) { foreach ($line in $(if ($rays) { $list | Where-Object { $_ -notmatch '^Gather ' } } else { $second })) {
  $a = $line -split ' '; $more = if ($a.Count -gt 4) { "-D $($a[4]) " } else { '' }
  $kind = if ($rays) { "-T cs_6_5 -Vn $($a[1]) -Fh bin\$($a[2])" } else { "-T cs_6_0 -D NO_RAYS -Vn $($a[1] -replace '^g_', 'nr_') -Fh bin\nr_$($a[2])" }
  $p = Start-Process $dxc "-nologo $kind -O3 -HV 2021 $more-E $($a[0]) $($a[3])" -NoNewWindow -PassThru; $null = $p.Handle
  $running += $p
  if ($running.Count -ge 8) { $running = @(Wait-One $running) }
} }
foreach ($v in $voxels) { $p = Start-Process $dxc "-nologo -T cs_6_0 -D NO_RAYS -O3 -HV 2021 -Vn g_$($v.Substring(0,1).ToLower() + $v.Substring(1)) -Fh bin\$($v.ToLower()).h -E $v voxelize.hlsl" -NoNewWindow -PassThru; $null = $p.Handle; $running += $p }
while ($running.Count) { $running = @(Wait-One $running) }
if ($bad) { Write-Host "$bad shaders failed"; exit 1 }
$second | ForEach-Object { "#include `"nr_$(($_ -split ' ')[2])`"" } | Set-Content bin\norays.h -Encoding ascii
