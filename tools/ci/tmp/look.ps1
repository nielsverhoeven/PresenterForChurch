$ErrorActionPreference = 'Stop'
$r = (Get-Location).Path; $look = "$r\look"; mkdir $look, "$r\stage" | Out-Null
Copy-Item LICENSE stage; Copy-Item C:\Windows\System32\where.exe stage\pfc-desktop.exe
$iscc = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
Copy-Item -Recurse installer\windows "$r\new"; Copy-Item -Recurse installer\windows "$r\old"
Copy-Item tools\ci\tmp\old.iss "$r\old\pfc.iss"
foreach ($k in 'old','new') {
  $f = "$r\$k\pfc.iss"; $ico = if ($k -eq 'old') { "$r\tools\ci\tmp\old.ico" } else { "$r\src\dotnet\Pfc.Desktop\Assets\pfc.ico" }
  (Get-Content $f) -replace '^SetupIconFile=.*', "SetupIconFile=$ico" | Set-Content -Encoding utf8BOM $f
  & $iscc -Q "-DAppVersion=0.0.1-$k" "-DSourceDir=$r\stage" "-DOutputDir=$look" $f
  if ($LASTEXITCODE) { throw "iscc $k" }
}
(Get-Item $iscc).VersionInfo.ProductVersion
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing.Common,System.Drawing.Primitives,System.Runtime.InteropServices -TypeDefinition @'
using System; using System.Drawing; using System.Runtime.InteropServices;
public static class Sh {
  [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
  [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  public interface IFac { void GetImage(SIZE s, int flags, out IntPtr h); }
  [DllImport("shell32.dll", CharSet=CharSet.Unicode, PreserveSig=false)]
  public static extern void SHCreateItemFromParsingName(string p, IntPtr b, [MarshalAs(UnmanagedType.LPStruct)] Guid g, [MarshalAs(UnmanagedType.Interface)] out IFac f);
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] public struct INFO { public IntPtr h; public int i; public uint a; [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string d; [MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)] public string t; }
  [DllImport("shell32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr SHGetFileInfo(string p, uint a, ref INFO i, int c, uint f);
  public static Image Item(string p, int n) { IFac f; SHCreateItemFromParsingName(p, IntPtr.Zero, typeof(IFac).GUID, out f); IntPtr h; f.GetImage(new SIZE{cx=n,cy=n}, 4, out h); return Image.FromHbitmap(h); }
  public static Image Info(string p, bool small) { var i=new INFO(); SHGetFileInfo(p,0,ref i,Marshal.SizeOf(i),0x100u|(small?1u:0u)); return Icon.FromHandle(i.h).ToBitmap(); }
}
'@
function Shot($n) { $b=[Windows.Forms.Screen]::PrimaryScreen.Bounds; $m=New-Object Drawing.Bitmap $b.Width,$b.Height; $g=[Drawing.Graphics]::FromImage($m); $g.CopyFromScreen(0,0,0,0,$m.Size); $m.Save("$look\$n.png") }
foreach ($k in 'old','new') {
  $e = (Get-Item "$look\*0.0.1-$k-*setup.exe").FullName
  foreach ($n in 16,32,48,256) { [Sh]::Item($e,$n).Save("$look\$k-explorer-$n.png") }
  [Sh]::Info($e,$true).Save("$look\$k-info-16.png"); [Sh]::Info($e,$false).Save("$look\$k-info-32.png")
}
explorer.exe $look; Start-Sleep 6; Shot 'explorer'
foreach ($k in 'old','new') {
  $e = (Get-Item "$look\*0.0.1-$k-*setup.exe").FullName
  $p = Start-Process $e -ArgumentList '/LANG=en','/ALLUSERS','/SP-' -PassThru; Start-Sleep 6
  $sh = New-Object -ComObject WScript.Shell; $null = $sh.AppActivate('Setup - Presenter for Church')
  Shot "$k-wizard-1"; $sh.SendKeys('%a'); Start-Sleep 1; $sh.SendKeys('%n'); Start-Sleep 2; Shot "$k-wizard-2"
  $sh.SendKeys('%n'); Start-Sleep 1; $sh.SendKeys('%n'); Start-Sleep 1; $sh.SendKeys('%i'); Start-Sleep 7; Shot "$k-wizard-3"
  Get-Process | Where-Object { $_.Name -like '*setup*' } | Stop-Process -Force
}
Remove-Item "$look\*setup.exe" -ErrorAction SilentlyContinue
$enc = [Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'
$par = New-Object Drawing.Imaging.EncoderParameters 1; $par.Param[0] = New-Object Drawing.Imaging.EncoderParameter ([Drawing.Imaging.Encoder]::Quality, [long]70)
foreach ($f in Get-ChildItem "$look\*.png") {
  if ($f.Name -match 'wizard|explorer\.png') { $i = [Drawing.Image]::FromFile($f.FullName); $j = "$($f.FullName).jpg"; $i.Save($j, $enc, $par); $i.Dispose(); $f = Get-Item $j }
  "IMG $($f.Name) " + [Convert]::ToBase64String([IO.File]::ReadAllBytes($f.FullName))
}
