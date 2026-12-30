# Compiles the shaders in unity\PhoticShaders into the bundle the mod loads.
# Unity must run in a normal window: batch mode rejects the free licence.
$root=Split-Path $PSScriptRoot # the Photic folder
$p="$root\unity\PhoticShaders"; $log="$p\build.log"; Remove-Item $log -ErrorAction SilentlyContinue
Add-Type 'using System;using System.Text;using System.Runtime.InteropServices;public class W{public delegate bool F(IntPtr h,IntPtr l);[DllImport("user32.dll")]public static extern bool EnumWindows(F f,IntPtr l);[DllImport("user32.dll")]public static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);[DllImport("user32.dll")]public static extern bool IsWindowVisible(IntPtr h);[DllImport("user32.dll",CharSet=CharSet.Unicode)]public static extern int GetWindowText(IntPtr h,StringBuilder s,int n);[DllImport("user32.dll")]public static extern bool EnumChildWindows(IntPtr h,F f,IntPtr l);
public static string Texts(uint pid){var r=new StringBuilder();EnumWindows((h,l)=>{uint q;GetWindowThreadProcessId(h,out q);if(q==pid&&IsWindowVisible(h)){var s=new StringBuilder(400);GetWindowText(h,s,400);r.AppendLine("window: "+s);EnumChildWindows(h,(c,m)=>{var t=new StringBuilder(800);GetWindowText(c,t,800);if(t.Length>0)r.AppendLine("   "+t);return true;},IntPtr.Zero);}return true;},IntPtr.Zero);return r.ToString();}}'
$u=Start-Process 'C:\Program Files\Unity\Hub\Editor\2019.4.36f1\Editor\Unity.exe' -PassThru -ArgumentList "-projectPath `"$p`" -force-d3d12 -executeMethod BuildShaders.Build -logFile `"$log`""
$null=$u.Handle; $size=0; $since=Get-Date
while(-not $u.WaitForExit(2000)){
  $now=(Get-Item $log -ErrorAction SilentlyContinue).Length
  if($now -ne $size){$size=$now;$since=Get-Date}
  elseif(((Get-Date)-$since).TotalSeconds -gt 50){ 'Unity went quiet for 50 seconds. On screen:'; [W]::Texts($u.Id); $u.Kill(); break }
}
"exit code $($u.ExitCode)"
Select-String $log -Pattern '\[photic\]|[Ss]hader error|error CS|warning in|valid License|Compilation failed' | ForEach-Object Line | Select-Object -Unique
Get-Item "$p\Bundles\photic.shaders" -ErrorAction SilentlyContinue | Select-Object Length,LastWriteTime | Format-List
if (Select-String $log -Pattern '[Ss]hader error|error CS|Compilation failed' -Quiet) { 'SHADERS FAILED'; exit 1 }
