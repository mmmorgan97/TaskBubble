# Builds TaskBubble.exe with the C# compiler that ships with Windows. -Test builds the self-test instead.
param([switch]$Test, [string]$TestOut)
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$src = $PSScriptRoot
$out = if ($Test) { $TestOut } else { Join-Path (Split-Path $src) 'TaskBubble.exe' }
$cscArgs = @('/nologo', '/target:winexe', '/optimize+', '/codepage:65001', "/out:$out",
  "/r:$fw\WPF\PresentationFramework.dll", "/r:$fw\WPF\PresentationCore.dll", "/r:$fw\WPF\WindowsBase.dll",
  "/r:$fw\System.Xaml.dll", "/r:$fw\System.Web.Extensions.dll", "/r:$fw\System.Windows.Forms.dll", "/r:$fw\System.Drawing.dll")
if (Test-Path "$src\bubble.ico") { $cscArgs += "/win32icon:$src\bubble.ico" }
if ($Test) { $cscArgs += '/define:SELFTEST' }
& "$fw\csc.exe" @cscArgs (Get-ChildItem "$src\*.cs").FullName
exit $LASTEXITCODE
