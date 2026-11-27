param([Parameter(Mandatory=$true)][string]$Installation)
$ErrorActionPreference = 'Stop'
if (!$env:JINDAN_TEST_DIAGNOSTICS) { throw 'An isolated test profile is required.' }
$entry = (Resolve-Path -LiteralPath (Join-Path $Installation 'modules/host/Jindan.Wpf.Desktop.dll')).Path
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class LoginProbe {
    delegate bool WindowVisitor(IntPtr window, IntPtr state);
    [DllImport("user32")] static extern bool EnumWindows(WindowVisitor visitor, IntPtr state);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint owner);
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder title, int capacity);
    public static bool Visible(int pid) {
        bool found=false;
        EnumWindows(delegate(IntPtr window, IntPtr state) {
            uint owner;
            GetWindowThreadProcessId(window,out owner);
            if(owner!=pid || !IsWindowVisible(window)) return true;
            var title=new StringBuilder(160);
            GetWindowText(window,title,title.Capacity);
            found=title.ToString().EndsWith("\uB85C\uADF8\uC778",StringComparison.Ordinal);
            return !found;
        },IntPtr.Zero);
        return found;
    }
}
'@
$start = [Diagnostics.ProcessStartInfo]::new()
$start.FileName = (Get-Command dotnet.exe).Source
$start.Arguments = '"' + $entry + '"'
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.WorkingDirectory = (Resolve-Path -LiteralPath $Installation).Path
$child = [Diagnostics.Process]::Start($start)
try {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (!$child.HasExited -and $clock.Elapsed.TotalSeconds -lt 30) {
        if ([LoginProbe]::Visible($child.Id)) {
            Write-Output 'PASS installed WPF shell displayed its real LoginWindow in the isolated profile'
            return
        }
        Start-Sleep -Milliseconds 200
    }
    throw 'The installed shell did not display its login dialog.'
} finally {
    # Only the QA child created above is closed. No credentials are entered.
    if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() }
    $child.Dispose()
}
