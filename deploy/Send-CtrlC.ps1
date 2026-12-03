<#
.SYNOPSIS
  Internal helper for Stop-CampusGuard.ps1: delivers a console Ctrl+C to ONE process.

.DESCRIPTION
  Runs in its own short-lived process (started hidden by Stop-CampusGuard.ps1):
  it detaches from its own console, attaches to the target's console, ignores
  Ctrl+C itself, and raises CTRL_C_EVENT on that console. The CampusGuard apps
  are started with a private console each, so only the target receives it.
  Exit codes: 0 sent, 2 attach failed, 3 send failed.
#>
param([Parameter(Mandatory)][int]$ProcessId)

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class CgCtrlC {
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint processGroupId);
}
'@

[void][CgCtrlC]::FreeConsole()
if (-not [CgCtrlC]::AttachConsole([uint32]$ProcessId)) { exit 2 }
[void][CgCtrlC]::SetConsoleCtrlHandler([IntPtr]::Zero, $true)
$ok = [CgCtrlC]::GenerateConsoleCtrlEvent(0, 0)
Start-Sleep -Milliseconds 500
[void][CgCtrlC]::FreeConsole()
if ($ok) { exit 0 } else { exit 3 }
