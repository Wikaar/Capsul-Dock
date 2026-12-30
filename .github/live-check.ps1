$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class W {
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L,T,Rt,B; }
  [StructLayout(LayoutKind.Sequential)] public struct ABD { public int cb; public IntPtr h; public uint msg, edge; public R rc; public IntPtr l; }
  public delegate bool EP(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EP p, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("shell32.dll")] public static extern IntPtr SHAppBarMessage(uint m, ref ABD d);
  [DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr h);
  [DllImport("ntdll.dll")] public static extern int NtResumeProcess(IntPtr h);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, int d, IntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte sc, uint f, IntPtr e);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern bool SystemParametersInfo(uint a, uint b, string s, uint f);
  public static IntPtr Bar() { IntPtr found = IntPtr.Zero;
    EnumWindows((h,l)=>{ var s=new StringBuilder(64); GetClassName(h,s,64); if(s.ToString()=="Shell_TrayWnd"){ uint p; GetWindowThreadProcessId(h,out p);
      try { if(System.Diagnostics.Process.GetProcessById((int)p).ProcessName.ToLower()=="explorer") { found=h; return false; } } catch {} } return true; }, IntPtr.Zero); return found; }
  public static void SetState(int s) { var d=new ABD(); d.cb=Marshal.SizeOf(typeof(ABD)); d.h=Bar(); d.l=(IntPtr)s; SHAppBarMessage(10, ref d); }
  public static int State() { var d=new ABD(); d.cb=Marshal.SizeOf(typeof(ABD)); d.h=Bar(); return (int)SHAppBarMessage(4, ref d); }
  public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(400); mouse_event(2,0,0,0,IntPtr.Zero); System.Threading.Thread.Sleep(60); mouse_event(4,0,0,0,IntPtr.Zero); }
}
'@
function Bar($t) { $h=[W]::Bar(); $r=New-Object W+R; [void][W]::GetWindowRect($h,[ref]$r); $w=[Windows.Forms.Screen]::PrimaryScreen.WorkingArea
  "[$t] bar visible=$([W]::IsWindowVisible($h)) state=$([W]::State()) rect=$($r.L),$($r.T),$($r.Rt),$($r.B) work=$($w.Width)x$($w.Height)" }
function Shot($name) {
  $b=[Windows.Forms.SystemInformation]::VirtualScreen; $bmp=New-Object Drawing.Bitmap $b.Width,$b.Height
  $g=[Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($b.Left,$b.Top,0,0,$bmp.Size)
  $enc=[Drawing.Imaging.ImageCodecInfo]::GetImageEncoders()|?{$_.MimeType -eq 'image/jpeg'}
  $p=New-Object Drawing.Imaging.EncoderParameters 1; $p.Param[0]=New-Object Drawing.Imaging.EncoderParameter ([Drawing.Imaging.Encoder]::Quality),([long]72)
  $m=New-Object IO.MemoryStream; $bmp.Save($m,$enc,$p); $s=[Convert]::ToBase64String($m.ToArray())
  Write-Host "SHOT-BEGIN $name"; for($i=0;$i -lt $s.Length;$i+=4000){ Write-Host ("SHOT:"+$s.Substring($i,[Math]::Min(4000,$s.Length-$i))) }; Write-Host "SHOT-END $name" }
$exe=(Resolve-Path out/CapsulDock.exe).Path; $dir="$env:APPDATA\CapsulDock"
function StartDock { $p=Start-Process $exe -PassThru; Start-Sleep 22; $p }
function Procs($t) { "[$t] " + ((Get-Process CapsulDock,CapsulGuard -ErrorAction SilentlyContinue | %{ "$($_.ProcessName):$($_.Id) ws=$([int]($_.WorkingSet64/1MB))MB cpu=$([math]::Round($_.TotalProcessorTime.TotalSeconds,2))" }) -join ' ') }

# обои с рисунком — для стекла
$bmp=New-Object Drawing.Bitmap 1600,1200; $g=[Drawing.Graphics]::FromImage($bmp)
$br=New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.Rectangle 0,0,1600,1200),([Drawing.Color]::MidnightBlue),([Drawing.Color]::Coral),35
$g.FillRectangle($br,0,0,1600,1200); $pen=New-Object Drawing.Pen ([Drawing.Color]::Wheat),6
for($i=-1200;$i -lt 1600;$i+=80){ $g.DrawLine($pen,$i,0,$i+500,1200) }; for($i=0;$i -lt 1200;$i+=200){ $g.DrawLine($pen,0,$i,1600,$i) }
$wp="$env:TEMP\wall.png"; $bmp.Save($wp); Set-ItemProperty 'HKCU:\Control Panel\Desktop' WallpaperStyle 10; Set-ItemProperty 'HKCU:\Control Panel\Desktop' TileWallpaper 0; [void][W]::SystemParametersInfo(20,0,$wp,3)
Start-Sleep 2

'=== 1. старт и снятие дерева процессов'
Bar 'до'
$d=StartDock; Bar 'док работает'; Procs 'док работает'; Shot 'first'
taskkill /F /T /PID $d.Id | Out-Host; Start-Sleep 5; Bar 'после taskkill'; Procs 'после taskkill'
Get-ChildItem $dir | %{ $_.Name }; 
'=== 2. автоскрытие сохраняется'
[W]::SetState(1); Start-Sleep 2; Bar 'автоскрытие до'
$d=StartDock; Bar 'док работает'; Stop-Process -Id $d.Id -Force; Start-Sleep 5; Bar 'после снятия'
[W]::SetState(0); Start-Sleep 2; Bar 'обычная'
'=== 3. зависание'
$d=StartDock; $h=(Get-Process -Id $d.Id).Handle; [void][W]::NtSuspendProcess($h); Start-Sleep 12; Bar 'завис 12 с'; Start-Sleep 14; Bar 'завис 26 с'
[void][W]::NtResumeProcess($h); Start-Sleep 5; Bar 'отвис 5 с'
'=== 4. аварийная клавиша и --restore'
foreach($k in 0x11,0x12,0x10,0x54){[W]::keybd_event($k,0,0,[IntPtr]::Zero)}; foreach($k in 0x54,0x10,0x12,0x11){[W]::keybd_event($k,0,2,[IntPtr]::Zero)}
Start-Sleep 3; Bar 'клавиша 1'
foreach($k in 0x11,0x12,0x10,0x54){[W]::keybd_event($k,0,0,[IntPtr]::Zero)}; foreach($k in 0x54,0x10,0x12,0x11){[W]::keybd_event($k,0,2,[IntPtr]::Zero)}
Start-Sleep 3; Bar 'клавиша 2'
Start-Process out/CapsulGuard.exe -ArgumentList '--restore' -Wait; Start-Sleep 2; Bar '--restore при работающем доке'
Stop-Process -Id $d.Id -Force; Start-Sleep 3
Get-Content "$dir\guard.log" -ErrorAction SilentlyContinue
'=== 5. виджеты, стекло, панель'
$f="$dir\settings.json"; $j=Get-Content $f -Raw | ConvertFrom-Json -AsHashtable
$x=0; $j.Dock.DesktopWidgets=@('timer','disks','notes','todo','steam','lyrics','discord' | %{ $c=[math]::Floor($x/2); $o=@{Kind=$_;X=20+$c*250;Y=(30,330)[$x%2];Scale=0.65}; $x++; $o })
$j.Dock.Glass=@{Enabled=$true;Dock=$true;Widgets=$true;Bend=0.5;Tint=0.45;Frost=0.3;Glare=0.55}
$j | ConvertTo-Json -Depth 30 | Set-Content $f -Encoding utf8
(New-Object -ComObject Shell.Application).MinimizeAll(); Start-Sleep 1
$d=StartDock; Procs 'с виджетами'; Shot 'widgets'
$c0=(Get-Process -Id $d.Id).TotalProcessorTime.TotalSeconds; Start-Sleep 10; $c1=(Get-Process -Id $d.Id).TotalProcessorTime.TotalSeconds; "CPU за 10 с, виджеты видно: $([math]::Round($c1-$c0,2)) с"
$n=Start-Process notepad -WindowStyle Maximized -PassThru; Start-Sleep 5
$c0=(Get-Process -Id $d.Id).TotalProcessorTime.TotalSeconds; Start-Sleep 10; $c1=(Get-Process -Id $d.Id).TotalProcessorTime.TotalSeconds; "CPU за 10 с, виджеты закрыты: $([math]::Round($c1-$c0,2)) с"
Stop-Process -Id $n.Id -Force
# кнопка панели: ищем по подсказке через UI Automation
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$root=[Windows.Automation.AutomationElement]::RootElement
$cond=New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty),$d.Id
$wins=$root.FindAll([Windows.Automation.TreeScope]::Children,$cond)
foreach($w in $wins){ "win: '$($w.Current.Name)' $($w.Current.BoundingRectangle)" }
if($env:PANEL_X){ [W]::Click([int]$env:PANEL_X,[int]$env:PANEL_Y); Start-Sleep 3; Shot 'panel'; [W]::Click([int]$env:PANEL_X,[int]$env:PANEL_Y); Start-Sleep 2; Shot 'panel-closed' }
'=== журналы'
Get-ChildItem $dir -Filter *.log -Recurse | %{ "--- $($_.Name)"; Get-Content $_.FullName -Tail 60 }
Stop-Process -Id $d.Id -Force; Start-Sleep 4; Bar 'конец'
