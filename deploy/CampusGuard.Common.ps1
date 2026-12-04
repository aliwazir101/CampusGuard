# CampusGuard deployment helpers (dot-sourced by the deploy scripts).
# Windows PowerShell 5.1 compatible. Never prints secret values.

Set-StrictMode -Version 2.0

# Read-only helpers must keep working under -WhatIf: cmdlets such as Get-FileHash
# and module auto-import honour the caller's $WhatIfPreference and would
# otherwise return nothing. Load the modules now with WhatIf off.
& {
    $WhatIfPreference = $false
    Import-Module CimCmdlets -ErrorAction SilentlyContinue
}

function Get-CgSha256 {
    # .NET hashing: Get-FileHash returns nothing under -WhatIf on Windows PowerShell 5.1.
    param([Parameter(Mandatory)][string]$Path)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $stream = [System.IO.File]::OpenRead($Path)
    try { return ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '').ToLowerInvariant() }
    finally { $stream.Dispose(); $sha.Dispose() }
}

$script:CgDefaultRuntimeRoot = 'D:\CampusGuardRuntime'
$script:CgWebExe = 'CampusGuard.Web.exe'
$script:CgWorkerExe = 'CampusGuard.VisionWorker.exe'
# Fixed, non-secret DPAPI entropy: binds the protected blob to this purpose.
$script:CgHubKeyEntropy = [System.Text.Encoding]::UTF8.GetBytes('CampusGuard.HubKey.v1')

function Get-CgRuntimePaths {
    param([string]$RuntimeRoot = $script:CgDefaultRuntimeRoot, [string]$ConfigName = 'production')
    $root = [System.IO.Path]::GetFullPath($RuntimeRoot).TrimEnd('\')
    [pscustomobject]@{
        Root        = $root
        Releases    = Join-Path $root 'releases'
        CurrentFile = Join-Path $root 'current.txt'
        ConfigDir   = Join-Path (Join-Path $root 'config') $ConfigName
        HubKeyFile  = Join-Path (Join-Path $root 'secrets') "$ConfigName.hubkey.dpapi"
        KeysDir     = Join-Path $root 'keys'
        LauncherLog = Join-Path $root 'launcher.log'
    }
}

function Write-CgLauncherLog {
    param([Parameter(Mandatory)]$Paths, [Parameter(Mandatory)][hashtable]$Entry)
    $Entry['utc'] = (Get-Date).ToUniversalTime().ToString('o')
    $Entry['user'] = [Environment]::UserName
    $line = ($Entry | ConvertTo-Json -Compress -Depth 4)
    New-Item -ItemType Directory -Force -Path $Paths.Root | Out-Null
    Add-Content -LiteralPath $Paths.LauncherLog -Value $line -Encoding UTF8
}

# ---------------------------------------------------------------------------
# Releases
# ---------------------------------------------------------------------------

function Get-CgCurrentRelease {
    param([Parameter(Mandatory)]$Paths)
    if (-not (Test-Path -LiteralPath $Paths.CurrentFile)) {
        throw "No current release: $($Paths.CurrentFile) does not exist."
    }
    $name = (Get-Content -LiteralPath $Paths.CurrentFile -TotalCount 1).Trim()
    if ($name -notmatch '^\d{8}-\d{4}-[0-9a-f]{7,40}$') {
        throw "current.txt must contain a release folder name like 20261203-1430-17b0ae9 (found '$name')."
    }
    $dir = Join-Path $Paths.Releases $name
    if (-not (Test-Path -LiteralPath (Join-Path $dir 'RELEASE.json'))) {
        throw "Release '$name' has no RELEASE.json under $($Paths.Releases)."
    }
    [pscustomobject]@{ Name = $name; Directory = $dir }
}

function Test-CgRelease {
    # Verifies every file listed in RELEASE.json (SHA-256) and that no
    # unlisted file was added. Returns a result object; never throws on mismatch.
    param([Parameter(Mandatory)][string]$ReleaseDirectory)
    $WhatIfPreference = $false   # read-only; must run for real under -WhatIf
    $manifestPath = Join-Path $ReleaseDirectory 'RELEASE.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $problems = New-Object System.Collections.Generic.List[string]
    $listed = @{}
    foreach ($f in $manifest.files) {
        $listed[$f.path.ToLowerInvariant()] = $true
        $full = Join-Path $ReleaseDirectory $f.path
        if (-not (Test-Path -LiteralPath $full)) { $problems.Add("missing: $($f.path)"); continue }
        $hash = Get-CgSha256 -Path $full
        if ($hash -ne $f.sha256) { $problems.Add("hash mismatch: $($f.path)") }
    }
    foreach ($file in Get-ChildItem -LiteralPath $ReleaseDirectory -Recurse -File) {
        $rel = $file.FullName.Substring($ReleaseDirectory.TrimEnd('\').Length + 1)
        if ($rel -ieq 'RELEASE.json') { continue }
        if (-not $listed.ContainsKey($rel.ToLowerInvariant())) { $problems.Add("unlisted file: $rel") }
    }
    [pscustomobject]@{
        Commit    = $manifest.commit
        Files     = @($manifest.files).Count
        Problems  = $problems.ToArray()
        Ok        = ($problems.Count -eq 0)
    }
}

# ---------------------------------------------------------------------------
# Release capabilities and the rollback guard (OPS-2)
# ---------------------------------------------------------------------------

# Each capability names the commit that introduced it. Publish-Release records,
# in RELEASE.json, every capability whose commit is an ancestor of the published
# commit. A release without the list has no capabilities (fail closed).
$script:CgCapabilityCommits = [ordered]@{
    # SEC-1 retention: per-category ages, incident holds and Retention:DryRun.
    # Older Workers ignore DryRun and ship Retention:Enabled = true.
    'retention-dry-run' = '40423fd61252e8ecbc6618cfeba965f1d77c6a35'
}

function Get-CgCommitCapabilities {
    # Capabilities of a commit, by Git ancestry. Throws when Git cannot answer
    # (unknown commit, shallow clone), so a capability is never guessed.
    param([Parameter(Mandatory)][string]$RepositoryPath, [Parameter(Mandatory)][string]$Commit)
    $WhatIfPreference = $false        # read-only; must run for real under -WhatIf
    $ErrorActionPreference = 'Continue'   # git's stderr must not become a terminating error
    $found = New-Object System.Collections.Generic.List[string]
    foreach ($name in $script:CgCapabilityCommits.Keys) {
        $introduced = $script:CgCapabilityCommits[$name]
        & git -C $RepositoryPath merge-base --is-ancestor $introduced $Commit 2>&1 | Out-Null
        $code = $LASTEXITCODE
        if ($code -eq 0) { $found.Add($name) }
        elseif ($code -ne 1) { throw "git merge-base --is-ancestor $introduced $Commit failed in $RepositoryPath (exit $code)." }
    }
    return ,$found.ToArray()
}

function Get-CgReleaseCapabilities {
    # Capabilities recorded in a release's RELEASE.json; none when the list is missing.
    param([Parameter(Mandatory)][string]$ReleaseDirectory)
    $WhatIfPreference = $false
    $manifest = Get-Content -LiteralPath (Join-Path $ReleaseDirectory 'RELEASE.json') -Raw | ConvertFrom-Json
    $property = $manifest.PSObject.Properties['capabilities']
    if ($null -eq $property -or $null -eq $property.Value) { return ,([string[]]@()) }
    return ,([string[]]@($property.Value | ForEach-Object { [string]$_ }))
}

function Get-CgRetentionSetting {
    # The Retention:Enabled value the release's Worker would run with: the
    # runtime worker.json (already flattened to Section__Key) wins, then the
    # release's own Worker\appsettings.Production.json and appsettings.json.
    # Anything but an explicit false counts as enabled (fail closed), including
    # a value that is not set anywhere (older releases default to true in code).
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$WorkerEnvironment,
        [Parameter(Mandatory)][string]$WorkerDirectory
    )
    $WhatIfPreference = $false
    foreach ($k in @($WorkerEnvironment.Keys)) {
        if ([string]$k -ieq 'Retention__Enabled') {
            $v = [string]$WorkerEnvironment[$k]
            return [pscustomobject]@{ Enabled = ($v.Trim() -ine 'false'); Value = $v; Source = 'runtime worker.json' }
        }
    }
    $value = $null
    $source = $null
    foreach ($file in @('appsettings.json', 'appsettings.Production.json')) {
        $path = Join-Path $WorkerDirectory $file
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        try { $json = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json }
        catch { return [pscustomobject]@{ Enabled = $true; Value = '(unreadable)'; Source = "release Worker\$file could not be parsed" } }
        $section = $json.PSObject.Properties['Retention']
        if ($null -eq $section -or $null -eq $section.Value) { continue }
        $enabled = $section.Value.PSObject.Properties['Enabled']
        if ($null -ne $enabled) { $value = [string]$enabled.Value; $source = "release Worker\$file" }
    }
    if ($null -eq $value) {
        return [pscustomobject]@{ Enabled = $true; Value = '(not set)'; Source = "not set in worker.json or the release's appsettings; the release's code default applies" }
    }
    return [pscustomobject]@{ Enabled = ($value.Trim() -ine 'false'); Value = $value; Source = $source }
}

function Assert-CgRetentionGuard {
    # A release older than the SEC-1 retention commit ignores Retention:DryRun
    # and deletes evidence with its old rules: it must never start while
    # Retention:Enabled is true. Only Retention:Enabled is checked; the 90-day
    # log cleanup is always on and is not part of the guard.
    param(
        [Parameter(Mandatory)][string]$ReleaseName,
        [AllowEmptyCollection()][string[]]$Capabilities = @(),
        [Parameter(Mandatory)]$Retention
    )
    if ($Retention.Enabled -and (@($Capabilities) -notcontains 'retention-dry-run')) {
        throw ("Refusing to start release ${ReleaseName}: Retention:Enabled is $($Retention.Value) ($($Retention.Source)) " +
            "and its RELEASE.json does not declare the 'retention-dry-run' capability. A release older than the SEC-1 " +
            "retention commit $($script:CgCapabilityCommits['retention-dry-run'].Substring(0, 7)) ignores Retention:DryRun and really deletes evidence. " +
            'Set "Retention": { "Enabled": false } in the runtime worker.json, or publish the release again with this Publish-Release.ps1 ' +
            '(releases published before OPS-2 carry no capabilities).')
    }
}

# ---------------------------------------------------------------------------
# Configuration -> child environment
# ---------------------------------------------------------------------------

function ConvertTo-CgEnvironment {
    # Flattens a JSON config object into .NET configuration environment
    # variables ("Section:Key" -> "Section__Key"). Arrays become indexed keys.
    param($Node, [string]$Prefix = '')
    $result = [ordered]@{}
    if ($null -eq $Node) { return $result }
    if ($Node -is [System.Management.Automation.PSCustomObject]) {
        foreach ($p in $Node.PSObject.Properties) {
            if ($p.Name -like '_*') { continue }   # "_comment" style keys are documentation only
            if ($p.Name.Contains(':')) { throw "Config key '$($p.Name)' contains ':' which .NET configuration treats as a section separator." }
            $key = if ($Prefix) { "${Prefix}__$($p.Name)" } else { $p.Name }
            $child = ConvertTo-CgEnvironment -Node $p.Value -Prefix $key
            foreach ($k in $child.Keys) { $result[$k] = $child[$k] }
        }
    } elseif ($Node -is [System.Array]) {
        for ($i = 0; $i -lt $Node.Count; $i++) {
            $child = ConvertTo-CgEnvironment -Node $Node[$i] -Prefix "${Prefix}__$i"
            foreach ($k in $child.Keys) { $result[$k] = $child[$k] }
        }
    } else {
        if ($Node -is [bool]) { $result[$Prefix] = $Node.ToString().ToLowerInvariant() }
        else { $result[$Prefix] = [string]$Node }
    }
    return $result
}

function Read-CgConfig {
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { throw "Missing runtime config file: $Path" }
    $json = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    foreach ($p in $json.PSObject.Properties) {
        if ($p.Name -match '(?i)key|password|secret|token') {
            throw "Runtime config $Path contains '$($p.Name)'. Secrets never go in config files."
        }
    }
    $flat = ConvertTo-CgEnvironment -Node $json
    foreach ($k in @($flat.Keys)) {
        if ($k -match '(?i)(^|__)[^_]*(key|password|secret|token)$' -and $k -notmatch '(?i)MaxSidePx') {
            throw "Runtime config $Path sets '$k'. Secrets never go in config files."
        }
    }
    return $flat
}

# ---------------------------------------------------------------------------
# Hub key (DPAPI, CurrentUser)
# ---------------------------------------------------------------------------

function Protect-CgSecret {
    param([Parameter(Mandatory)][byte[]]$Plain)
    Add-Type -AssemblyName System.Security
    [System.Security.Cryptography.ProtectedData]::Protect(
        $Plain, $script:CgHubKeyEntropy, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
}

function Read-CgHubKey {
    # Returns the decrypted key as a string. Callers must not print it and
    # should drop the reference as soon as it is in the child environment.
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { throw "Hub key file not found: $Path (run New-HubKey.ps1)." }
    Add-Type -AssemblyName System.Security
    $blob = [System.IO.File]::ReadAllBytes($Path)
    $plain = [System.Security.Cryptography.ProtectedData]::Unprotect(
        $blob, $script:CgHubKeyEntropy, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
    try {
        $key = [System.Text.Encoding]::UTF8.GetString($plain)
    } finally {
        [Array]::Clear($plain, 0, $plain.Length)
    }
    if ($key.Length -lt 43) { throw "Hub key in $Path is shorter than 32 bytes of entropy; regenerate it." }
    return $key
}

# ---------------------------------------------------------------------------
# Processes
# ---------------------------------------------------------------------------

function Get-CgProcesses {
    # Every process whose executable path or command line mentions CampusGuard,
    # classified as Managed (an exe under <root>\releases) or Unknown.
    param([Parameter(Mandatory)]$Paths)
    $WhatIfPreference = $false   # read-only; must run for real under -WhatIf
    $releasesPrefix = $Paths.Releases.TrimEnd('\') + '\'
    $self = $PID
    Get-CimInstance Win32_Process | Where-Object {
        $_.ProcessId -ne $self -and (
            ($_.ExecutablePath -and $_.ExecutablePath -like '*CampusGuard*') -or
            ($_.Name -in @($script:CgWebExe, $script:CgWorkerExe)) -or
            ($_.CommandLine -and $_.CommandLine -match '(?i)CampusGuard\.(Web|VisionWorker)(\.dll|\.exe)'))
    } | ForEach-Object {
        $exe = [string]$_.ExecutablePath
        $managed = $exe -and $exe.StartsWith($releasesPrefix, [StringComparison]::OrdinalIgnoreCase) -and
                   ((Split-Path $exe -Leaf) -in @($script:CgWebExe, $script:CgWorkerExe))
        $role = if (-not $managed) { 'Unknown' } elseif ((Split-Path $exe -Leaf) -ieq $script:CgWebExe) { 'Web' } else { 'Worker' }
        [pscustomobject]@{
            ProcessId = $_.ProcessId
            Name      = $_.Name
            Role      = $role
            Managed   = [bool]$managed
            Path      = $exe
            Release   = if ($managed) { ($exe.Substring($releasesPrefix.Length) -split '\\')[0] } else { $null }
            Started   = $_.CreationDate
        }
    }
}

function Test-CgPortFree {
    param([Parameter(Mandatory)][int]$Port)
    $listeners = [System.Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
    return (-not ($listeners | Where-Object { $_.Port -eq $Port }))
}

$script:CgNativeSource = @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class CgConsoleNative {
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
}

// A started child. Holds its process handle so HasExited/ExitCode stay valid.
public sealed class CgChild {
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    readonly IntPtr _handle;
    public int Id { get; private set; }
    internal CgChild(IntPtr handle, int id) { _handle = handle; Id = id; }
    public bool HasExited { get { return WaitForSingleObject(_handle, 0) == 0; } }
    public int ExitCode { get { uint c; GetExitCodeProcess(_handle, out c); return unchecked((int)c); } }
}

// CreateProcess with an explicit inherited-handle list: the child receives ONLY
// the NUL device as stdin/stdout/stderr. Nothing else the caller holds (pipes of
// a redirected or piped launcher, consoles) leaks into the long-running app, so
// the launcher can be piped/captured and still return. CREATE_NO_WINDOW gives the
// child its own hidden console, which Stop-CampusGuard uses for Ctrl+C.
public static class CgLauncher {
    const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000, FILE_SHARE_RW = 0x3, OPEN_EXISTING = 3;
    const uint CREATE_NO_WINDOW = 0x08000000, CREATE_UNICODE_ENVIRONMENT = 0x400, EXTENDED_STARTUPINFO_PRESENT = 0x80000;
    const int STARTF_USESTDHANDLES = 0x100;
    static readonly IntPtr PROC_THREAD_ATTRIBUTE_HANDLE_LIST = (IntPtr)0x20002;

    [StructLayout(LayoutKind.Sequential)] struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public bool bInheritHandle; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct STARTUPINFO {
        public int cb; public string lpReserved; public string lpDesktop; public string lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
    [StructLayout(LayoutKind.Sequential)] struct STARTUPINFOEX { public STARTUPINFO StartupInfo; public IntPtr lpAttributeList; }
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateFileW(string name, uint access, uint share, ref SECURITY_ATTRIBUTES sa, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attr, IntPtr value, IntPtr size, IntPtr prev, IntPtr retSize);
    [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
        IntPtr env, string dir, ref STARTUPINFOEX si, out PROCESS_INFORMATION pi);

    public static CgChild Start(string exe, string arguments, string workingDirectory, string[] names, string[] values) {
        var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)), bInheritHandle = true };
        IntPtr nul = CreateFileW("NUL", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_RW, ref sa, OPEN_EXISTING, 0, IntPtr.Zero);
        if (nul == (IntPtr)(-1)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Open NUL");
        IntPtr attrList = IntPtr.Zero, handleArray = IntPtr.Zero, env = IntPtr.Zero;
        try {
            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attrList = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref size)) throw new Win32Exception(Marshal.GetLastWin32Error(), "InitializeProcThreadAttributeList");
            handleArray = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(handleArray, nul);
            if (!UpdateProcThreadAttribute(attrList, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handleArray, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateProcThreadAttribute");

            // Environment block: sorted NAME=value\0 ... \0 (Unicode).
            var sorted = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < names.Length; i++) sorted[names[i]] = values[i];
            var sb = new StringBuilder();
            foreach (var kv in sorted) sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
            sb.Append('\0');
            env = Marshal.StringToHGlobalUni(sb.ToString());
            sb.Clear();

            var si = new STARTUPINFOEX();
            si.StartupInfo.cb = Marshal.SizeOf(typeof(STARTUPINFOEX));
            si.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
            si.StartupInfo.hStdInput = nul; si.StartupInfo.hStdOutput = nul; si.StartupInfo.hStdError = nul;
            si.lpAttributeList = attrList;
            var cmd = new StringBuilder("\"" + exe + "\"" + (string.IsNullOrEmpty(arguments) ? "" : " " + arguments));
            PROCESS_INFORMATION pi;
            if (!CreateProcessW(exe, cmd, IntPtr.Zero, IntPtr.Zero, true,
                    CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT | EXTENDED_STARTUPINFO_PRESENT,
                    env, workingDirectory, ref si, out pi))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcess " + exe);
            CloseHandle(pi.hThread);
            return new CgChild(pi.hProcess, pi.dwProcessId);
        } finally {
            if (env != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(env);   // the block holds the hub key
            if (attrList != IntPtr.Zero) { DeleteProcThreadAttributeList(attrList); Marshal.FreeHGlobal(attrList); }
            if (handleArray != IntPtr.Zero) Marshal.FreeHGlobal(handleArray);
            CloseHandle(nul);
        }
    }
}
'@

function Reset-CgCtrlCInheritance {
    # Children inherit the "ignore Ctrl+C" attribute. Clear it in this process
    # before launching so the apps can later be stopped gracefully with Ctrl+C.
    if (-not ('CgLauncher' -as [type])) { Add-Type -TypeDefinition $script:CgNativeSource }
    [void][CgConsoleNative]::SetConsoleCtrlHandler([IntPtr]::Zero, $false)
}

function Start-CgChild {
    # Starts an exe with a CHILD-ONLY environment (the parent environment is
    # never modified), its own hidden console, and no inherited config noise.
    # $Secrets values are added to the child environment and never logged.
    param(
        [Parameter(Mandatory)][string]$FilePath,
        [Parameter(Mandatory)][string]$WorkingDirectory,
        [string[]]$Arguments = @(),
        [Parameter(Mandatory)][System.Collections.IDictionary]$Environment,
        [System.Collections.IDictionary]$Secrets = @{}
    )
    Reset-CgCtrlCInheritance
    $argumentLine = ($Arguments | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }) -join ' '

    # Start from this process's environment, minus inherited settings that would
    # silently override the runtime config; then add config and secrets.
    $envMap = New-Object 'System.Collections.Generic.Dictionary[string,string]' ([StringComparer]::OrdinalIgnoreCase)
    $inherited = [Environment]::GetEnvironmentVariables()
    foreach ($name in $inherited.Keys) {
        $n = [string]$name
        if ($n -like 'ASPNETCORE_*' -or $n -ieq 'DOTNET_ENVIRONMENT' -or $n -ieq 'OPENCV_FFMPEG_CAPTURE_OPTIONS' -or
            $n -ieq 'URLS' -or $n.Contains('__')) { continue }
        $envMap[$n] = [string]$inherited[$name]
    }
    foreach ($k in $Environment.Keys) { $envMap[[string]$k] = [string]$Environment[$k] }
    foreach ($k in $Secrets.Keys) { $envMap[[string]$k] = [string]$Secrets[$k] }

    $names = [string[]]@($envMap.Keys)
    $values = [string[]]@($names | ForEach-Object { $envMap[$_] })
    try {
        return [CgLauncher]::Start($FilePath, $argumentLine, $WorkingDirectory, $names, $values)
    } finally {
        foreach ($k in $Secrets.Keys) { [void]$envMap.Remove([string]$k) }
        for ($i = 0; $i -lt $values.Length; $i++) { $values[$i] = $null }
    }
}
