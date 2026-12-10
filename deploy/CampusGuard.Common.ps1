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
        # OPS-2 services: the key-ring-protected hub key the Web creates, the first
        # administrator's password folder, and the install record.
        SecretsDir        = Join-Path $root 'secrets'
        HubKeyDir         = Join-Path (Join-Path $root 'secrets') 'hubkey'
        ServiceHubKeyFile = Join-Path (Join-Path (Join-Path $root 'secrets') 'hubkey') "$ConfigName.hubkey.dp"
        InitialAdminDir   = Join-Path (Join-Path $root 'secrets') 'initial-admin'
        ServicesFile      = Join-Path $root 'services.json'
        # OPS-2c: the key-ring-protected SMTP password (Set-SmtpPassword.ps1).
        SmtpDir           = Join-Path (Join-Path $root 'secrets') 'smtp'
        SmtpPasswordFile  = Join-Path (Join-Path (Join-Path $root 'secrets') 'smtp') 'smtp-password.dp'
        # OPS-2e: public .cer files of the dashboard certificate (no private keys).
        CertsDir          = Join-Path $root 'certs'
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
    # SEC-1 credentials: camera credentials and sign-in cookies are protected with
    # the shared key ring (DataProtection:KeyRingPath); in Production the apps
    # refuse to start without its folder. Older releases never read the setting.
    'credential-protection' = '0c1431c5fe2aac2eda5965c989fb1f7f3e4894f0'
    # SEC-1 retention: per-category ages, incident holds and Retention:DryRun.
    # Older Workers ignore DryRun and ship Retention:Enabled = true.
    'retention-dry-run' = '40423fd61252e8ecbc6618cfeba965f1d77c6a35'
}

# Every capability a release may declare. service-host (OPS-2): the apps read
# --runtime-config, the hub key file and run as Windows services; admin-reset
# (OPS-2b2): the Web's --reset-admin console tool (Reset-AdminPassword.ps1). Both
# are declared in deploy\release-capabilities.txt: a commit cannot name its own hash.
# https-lan (OPS-2e): the Web reads the Https section (HTTPS listener, loopback-only
# HTTP for the Worker); an older Web ignores it and would listen on Urls instead.
# path-guard (TRIAL-1): both apps refuse to start when a path resolves outside
# PathGuard:Root; camera-seed-switch (TRIAL-1): CameraSettings:SeedCameraTable = false
# leaves an empty Cameras table empty. Older apps ignore both settings.
$script:CgKnownCapabilities = @('credential-protection', 'retention-dry-run', 'service-host', 'admin-reset', 'health-alerts', 'https-lan', 'path-guard', 'camera-seed-switch')

function Get-CgDeclaredCapabilities {
    # Capabilities a checkout declares in deploy\release-capabilities.txt: one name
    # per line, '#' starts a comment. Commits before OPS-2 have no file (none).
    param([Parameter(Mandatory)][string]$RepositoryPath)
    $WhatIfPreference = $false
    $file = Join-Path (Join-Path $RepositoryPath 'deploy') 'release-capabilities.txt'
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return ,([string[]]@()) }
    $found = New-Object System.Collections.Generic.List[string]
    foreach ($line in Get-Content -LiteralPath $file) {
        $name = ($line -replace '#.*$', '').Trim()
        if (-not $name) { continue }
        if ($script:CgKnownCapabilities -notcontains $name) { throw "$file declares unknown capability '$name'." }
        if (-not $found.Contains($name)) { $found.Add($name) }
    }
    return ,$found.ToArray()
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

function Merge-CgCapabilities {
    # One list for RELEASE.json: the ancestry capabilities, then the declared ones,
    # in order, without duplicates or empty names. Both inputs are bound as arrays:
    # an inline @(Get-CgDeclaredCapabilities ...) would nest the returned array and
    # record it as a single string ("" when empty, "a b" for two names).
    param([string[]]$Ancestry = @(), [string[]]$Declared = @())
    $WhatIfPreference = $false
    $merged = New-Object System.Collections.Generic.List[string]
    foreach ($name in @($Ancestry) + @($Declared)) {
        if ($name -and -not $merged.Contains($name)) { $merged.Add($name) }
    }
    return ,$merged.ToArray()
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

# ---------------------------------------------------------------------------
# Runtime config checks (shared by Start-CampusGuard and Install-Services)
# ---------------------------------------------------------------------------

function Test-CgRuntimeConfig {
    # The checks every start makes on web.json / worker.json (already flattened by
    # Read-CgConfig). Throws on the first problem; returns what the callers need.
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$WebEnvironment,
        [Parameter(Mandatory)][System.Collections.IDictionary]$WorkerEnvironment,
        # SEC-1 key ring. Start passes $false only for a console start of a release
        # without the 'credential-protection' capability: such apps never read
        # DataProtection:KeyRingPath (a pre-SEC-1 rollback). Everything else,
        # Install-Services.ps1 included, requires it (fail closed).
        [bool]$RequireKeyRing = $true
    )
    $WhatIfPreference = $false
    foreach ($envSet in @(@{ Name = 'web.json'; Env = $WebEnvironment }, @{ Name = 'worker.json'; Env = $WorkerEnvironment })) {
        $db = $envSet.Env['RecognitionSettings__DatabasePath']
        $enroll = $envSet.Env['RecognitionSettings__EnrollPath']
        if (-not $db) { throw "$($envSet.Name) must set RecognitionSettings:DatabasePath." }
        if (-not (Test-Path -LiteralPath $db -PathType Leaf)) { throw "$($envSet.Name): database file not found: $db (refusing to create a new one)." }
        if ($enroll -and -not (Test-Path -LiteralPath $enroll -PathType Container)) { throw "$($envSet.Name): enrollment folder not found: $enroll" }
    }
    if ($WebEnvironment['Dashboard__DatabasePath'] -and $WebEnvironment['Dashboard__DatabasePath'] -ine $WebEnvironment['RecognitionSettings__DatabasePath']) {
        throw 'web.json: Dashboard:DatabasePath and RecognitionSettings:DatabasePath must name the same file.'
    }
    if ($WebEnvironment['RecognitionSettings__DatabasePath'] -ine $WorkerEnvironment['RecognitionSettings__DatabasePath']) {
        throw 'web.json and worker.json must point at the SAME database file.'
    }
    # SEC-1: one key ring for both apps; it must exist (the apps never create it in Production).
    $keyRing = $WebEnvironment['DataProtection__KeyRingPath']
    if ($RequireKeyRing) {
        if (-not $keyRing) { throw 'web.json must set DataProtection:KeyRingPath (the shared key ring, see docs/DEPLOYMENT.md).' }
        if ($keyRing -ine $WorkerEnvironment['DataProtection__KeyRingPath']) { throw 'web.json and worker.json must use the SAME DataProtection:KeyRingPath.' }
        if (-not (Test-Path -LiteralPath $keyRing -PathType Container)) { throw "Key ring folder not found: $keyRing. Create it with deploy\New-KeyRing.ps1." }
    }

    # OPS-2e: the dashboard listens on this PC only (Urls = http://localhost:<port>), or
    # on the LAN over HTTPS (Https:Enabled), never on the LAN over plain HTTP.
    $hubUrl = $WorkerEnvironment['BroadcastSettings__EventHubUrl']
    $https = $null
    if ([string]$WebEnvironment['Https__Enabled'] -ieq 'true') {
        $https = Get-CgHttpsSettings -WebEnvironment $WebEnvironment
        $port = $https.Port
        $loopback = $https.LoopbackHttpPort
        if (-not $hubUrl -or $hubUrl -notmatch "^http://(localhost|127\.0\.0\.1):$loopback/eventHub$") {
            throw ("worker.json BroadcastSettings:EventHubUrl must be http://localhost:$loopback/eventHub in HTTPS mode " +
                "(the Web's loopback listener, web.json Https:LoopbackHttpPort; found '$hubUrl').")
        }
        $ports = @($https.Port, $loopback)
        $probeBase = "http://127.0.0.1:$loopback"
    } else {
        $urls = $WebEnvironment['Urls']
        if (-not $urls -or $urls -notmatch '^http://(localhost|127\.0\.0\.1):(?<port>\d+)/?$') {
            throw ("web.json must set Urls to a single http://localhost:<port> (found '$urls'). The dashboard goes on the LAN " +
                'only over HTTPS: see the Https section in docs/DEPLOYMENT.md.')
        }
        $port = [int]$Matches['port']
        if ($hubUrl -and $hubUrl -notmatch ":$port/eventHub$") { throw "worker.json EventHubUrl ($hubUrl) does not point at the Web port $port." }
        $ports = @($port)
        $probeBase = "http://localhost:$port"
    }

    [pscustomobject]@{
        Database = [System.IO.Path]::GetFullPath($WebEnvironment['RecognitionSettings__DatabasePath'])
        Enroll   = if ($WebEnvironment['RecognitionSettings__EnrollPath']) { [System.IO.Path]::GetFullPath($WebEnvironment['RecognitionSettings__EnrollPath']) } else { $null }
        KeyRing  = if ($keyRing) { [System.IO.Path]::GetFullPath($keyRing) } else { $null }
        KeyRingRequired = $RequireKeyRing
        Port     = $port
        # Every port the Web will listen on, and where Start probes it (always plain HTTP on this PC).
        Ports    = $ports
        ProbeBase = $probeBase
        Https    = $https
    }
}

# ---------------------------------------------------------------------------
# HTTPS on the LAN (OPS-2e)
# ---------------------------------------------------------------------------

$script:CgServerAuthOid = '1.3.6.1.5.5.7.3.1'

function ConvertTo-CgThumbprint {
    # Upper-case hex without spaces, colons or the invisible marks a copy from the
    # certificate dialog adds; $null unless exactly 40 hex digits (SHA-1).
    param([AllowEmptyString()][string]$Value)
    if (-not $Value) { return $null }
    $clean = $Value -replace '[\s:\u200e\u200f\u202a-\u202e\ufeff]', ''
    if ($clean -notmatch '^[0-9A-Fa-f]{40}$') { return $null }
    return $clean.ToUpperInvariant()
}

function Get-CgHttpsSettings {
    # The Https section of web.json (flattened), checked the way the Web checks it.
    param([Parameter(Mandatory)][System.Collections.IDictionary]$WebEnvironment)
    $WhatIfPreference = $false
    $value = { param($name, $default) $v = $WebEnvironment["Https__$name"]; if ($null -eq $v -or [string]$v -eq '') { $default } else { [string]$v } }
    $hostName = (& $value 'HostName' '').Trim()
    $bind = (& $value 'BindAddress' '').Trim()
    $portText = & $value 'Port' '5194'
    $loopbackText = & $value 'LoopbackHttpPort' '5193'
    $location = & $value 'CertificateStoreLocation' 'LocalMachine'
    $store = & $value 'CertificateStoreName' 'My'
    if (@('Dns', 'IPv4', 'IPv6') -notcontains [string][System.Uri]::CheckHostName($hostName)) {
        throw "web.json Https:HostName must be a DNS name or an IP address (found '$hostName')."
    }
    $address = $null
    if (-not [System.Net.IPAddress]::TryParse($bind, [ref]$address)) {
        throw "web.json Https:BindAddress must be an IP address of this PC, or 0.0.0.0 (found '$bind')."
    }
    $port = 0; $loopback = 0
    if (-not [int]::TryParse($portText, [ref]$port) -or $port -lt 1 -or $port -gt 65535) { throw "web.json Https:Port must be 1..65535 (found '$portText')." }
    if (-not [int]::TryParse($loopbackText, [ref]$loopback) -or $loopback -lt 1 -or $loopback -gt 65535) { throw "web.json Https:LoopbackHttpPort must be 1..65535 (found '$loopbackText')." }
    if ($loopback -eq $port) { throw 'web.json Https:LoopbackHttpPort must differ from Https:Port.' }
    $thumbprint = ConvertTo-CgThumbprint -Value ([string]$WebEnvironment['Https__CertificateThumbprint'])
    if (-not $thumbprint) { throw "web.json Https:CertificateThumbprint must be the certificate's 40-character SHA-1 thumbprint (New-CampusGuardCertificate.ps1 prints it)." }
    if (@('LocalMachine', 'CurrentUser') -notcontains $location) { throw "web.json Https:CertificateStoreLocation must be LocalMachine or CurrentUser (found '$location')." }
    if ($store -notmatch '^[A-Za-z]+$') { throw "web.json Https:CertificateStoreName must be a store name such as My (found '$store')." }
    $urlHost = if ($hostName -match ':') { "[$hostName]" } else { $hostName }
    $url = if ($port -eq 443) { "https://$urlHost/" } else { "https://${urlHost}:$port/" }
    [pscustomobject]@{
        HostName         = $hostName
        BindAddress      = $bind
        Port             = $port
        LoopbackHttpPort = $loopback
        Thumbprint       = $thumbprint
        StoreLocation    = $location
        StoreName        = $store
        Url              = $url
    }
}

function Assert-CgHttpsCapability {
    # A Web older than OPS-2e ignores the Https section and would listen on Urls (or
    # its default) instead: refuse HTTPS mode for a release without 'https-lan'.
    param([Parameter(Mandatory)][string]$ReleaseName, [string[]]$Capabilities = @(), [Parameter(Mandatory)]$Runtime)
    $WhatIfPreference = $false
    if (-not $Runtime.Https) { return }
    if (@($Capabilities) -notcontains 'https-lan') {
        throw ("Refusing release $ReleaseName in HTTPS mode: its RELEASE.json does not declare the 'https-lan' capability " +
            '(a commit before OPS-2e, or published by an older Publish-Release.ps1), so its Web would ignore the Https section. ' +
            'To run it, set Https:Enabled to false, Urls to http://localhost:<port> and the Worker EventHubUrl back to that port (docs/DEPLOYMENT.md).')
    }
}

function Get-CgStoreCertificate {
    # A certificate from a store by thumbprint (.NET, so it also answers under -WhatIf); $null when absent.
    param([Parameter(Mandatory)][string]$Thumbprint, [string]$StoreLocation = 'LocalMachine', [string]$StoreName = 'My')
    $WhatIfPreference = $false
    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($StoreName, $StoreLocation)
    try {
        $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]'ReadOnly, OpenExistingOnly')
        $found = $store.Certificates.Find([System.Security.Cryptography.X509Certificates.X509FindType]::FindByThumbprint, $Thumbprint, $false)
        if ($found.Count -eq 0) { return $null }
        return $found[0]
    } catch [System.Security.Cryptography.CryptographicException] {
        return $null
    } finally {
        $store.Close()
    }
}

function Get-CgCertificateReport {
    # What makes a certificate unusable for the dashboard (Errors) or worth renewing
    # soon (Warnings), as the Web checks it at start; San = the SAN as Windows prints it.
    param([Parameter(Mandatory)][System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate)
    $WhatIfPreference = $false
    $errors = New-Object System.Collections.Generic.List[string]
    $warnings = New-Object System.Collections.Generic.List[string]
    if (-not $Certificate.HasPrivateKey) { $errors.Add('it has no private key in the store') }
    $eku = @($Certificate.Extensions | Where-Object { $_ -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] })
    $serverAuth = $eku.Count -gt 0 -and @($eku[0].EnhancedKeyUsages | Where-Object { $_.Value -eq $script:CgServerAuthOid }).Count -gt 0
    if (-not $serverAuth) { $errors.Add("it lacks the Server Authentication purpose (EKU $($script:CgServerAuthOid))") }
    $now = Get-Date
    if ($now -lt $Certificate.NotBefore) { $errors.Add("it is not valid before $($Certificate.NotBefore.ToString('yyyy-MM-dd HH:mm'))") }
    elseif ($now -gt $Certificate.NotAfter) { $errors.Add("it expired on $($Certificate.NotAfter.ToString('yyyy-MM-dd'))") }
    elseif (($Certificate.NotAfter - $now).TotalDays -lt 30) {
        $warnings.Add("it expires on $($Certificate.NotAfter.ToString('yyyy-MM-dd')) ($([int][Math]::Floor(($Certificate.NotAfter - $now).TotalDays)) days left): renew it")
    }
    $san = @($Certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.17' })
    if ($san.Count -eq 0) { $warnings.Add('it has no Subject Alternative Name: browsers will reject it') }
    [pscustomobject]@{
        Errors   = $errors.ToArray()
        Warnings = $warnings.ToArray()
        San      = if ($san.Count -gt 0) { $san[0].Format($false) } else { '(none)' }
    }
}

function Test-CgHttpsCertificate {
    # Start's look at the certificate the Web will load (the Web checks it again, with
    # its own account): it must exist and be usable now. Prints expiry and warnings.
    param([Parameter(Mandatory)]$Https)
    $WhatIfPreference = $false
    $certificate = Get-CgStoreCertificate -Thumbprint $Https.Thumbprint -StoreLocation $Https.StoreLocation -StoreName $Https.StoreName
    if (-not $certificate) {
        throw ("HTTPS certificate $($Https.Thumbprint) (web.json Https:CertificateThumbprint) not found in $($Https.StoreLocation)\$($Https.StoreName). " +
            'Create it with New-CampusGuardCertificate.ps1, or import the customer certificate and run Set-CampusGuardCertificate.ps1.')
    }
    $report = Get-CgCertificateReport -Certificate $certificate
    if ($report.Errors.Count -gt 0) { throw "HTTPS certificate $($Https.Thumbprint) cannot be used: $($report.Errors -join '; ')." }
    Write-Host "Certificate: $($certificate.Subject), expires $($certificate.NotAfter.ToString('yyyy-MM-dd')), SAN $($report.San)."
    foreach ($w in $report.Warnings) { Write-Warning "HTTPS certificate $($Https.Thumbprint): $w." }
    return $certificate
}

function Get-CgServiceSid {
    # The SID of NT SERVICE\<name>, computed as Windows does (S-1-5-80 and the SHA-1 of
    # the upper-case name in UTF-16LE), so it is known before the service exists
    # (sc.exe showsid <name> prints the same value).
    param([Parameter(Mandatory)][string]$ServiceName)
    $WhatIfPreference = $false
    $sha = [System.Security.Cryptography.SHA1]::Create()
    try { $hash = $sha.ComputeHash([System.Text.Encoding]::Unicode.GetBytes($ServiceName.ToUpperInvariant())) }
    finally { $sha.Dispose() }
    $parts = for ($i = 0; $i -lt 20; $i += 4) { [BitConverter]::ToUInt32($hash, $i) }
    return New-Object System.Security.Principal.SecurityIdentifier("S-1-5-80-$($parts -join '-')")
}

function Get-CgCertificateKeyFile {
    # The file holding a machine certificate's private key (CNG: ProgramData\Microsoft\
    # Crypto\Keys; legacy CSP: Crypto\RSA\MachineKeys), whose ACL decides who may use
    # the key. $null when it cannot be found.
    param([Parameter(Mandatory)][System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate)
    $WhatIfPreference = $false
    $programData = [Environment]::GetFolderPath('CommonApplicationData')
    $key = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($Certificate)
    if (-not $key) { $key = [System.Security.Cryptography.X509Certificates.ECDsaCertificateExtensions]::GetECDsaPrivateKey($Certificate) }
    if (-not $key) { return $null }
    try {
        if ($key -is [System.Security.Cryptography.RSACng] -or $key -is [System.Security.Cryptography.ECDsaCng]) {
            $name = $key.Key.UniqueName
            $candidates = @((Join-Path $programData "Microsoft\Crypto\Keys\$name"), (Join-Path $programData "Microsoft\Crypto\SystemKeys\$name"))
        } elseif ($key -is [System.Security.Cryptography.RSACryptoServiceProvider]) {
            $name = $key.CspKeyContainerInfo.UniqueKeyContainerName
            $candidates = @(Join-Path $programData "Microsoft\Crypto\RSA\MachineKeys\$name")
        } else {
            return $null
        }
    } finally {
        $key.Dispose()
    }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    }
    return $null
}

function Grant-CgCertificateKeyRead {
    # Adds Read on the private key file for each SID (existing entries stay).
    param([Parameter(Mandatory)][string]$KeyFile, [Parameter(Mandatory)][System.Security.Principal.SecurityIdentifier[]]$Sid)
    $security = [System.IO.File]::GetAccessControl($KeyFile, [System.Security.AccessControl.AccessControlSections]::Access)
    foreach ($s in $Sid) {
        $rule = New-Object System.Security.AccessControl.FileSystemAccessRule($s, 'Read', 'Allow')
        $security.AddAccessRule($rule)
    }
    [System.IO.File]::SetAccessControl($KeyFile, $security)
}

# ---------------------------------------------------------------------------
# Windows services (OPS-2)
# ---------------------------------------------------------------------------

# D5: restart after 10 s, 30 s, then 60 s (the last action repeats); the failure
# count resets after one day; failure flag 1 also restarts after a non-zero exit.
$script:CgServiceResetSeconds = 86400
$script:CgServiceRestartDelaysMs = [uint32[]]@(10000, 30000, 60000)
$script:CgSidAdministrators = 'S-1-5-32-544'
$script:CgSidSystem = 'S-1-5-18'

function Get-CgServiceNames {
    # Service and Event Log source names. A suffix (scratch runs) keeps them apart
    # from the real services.
    param([string]$NameSuffix = '')
    if ($NameSuffix -notmatch '^(-[A-Za-z0-9]+)?$') { throw "NameSuffix must be empty or '-' followed by letters and digits (found '$NameSuffix')." }
    [pscustomobject]@{
        Web         = "CampusGuardWeb$NameSuffix"
        Worker      = "CampusGuardWorker$NameSuffix"
        EventSource = "CampusGuard$NameSuffix"
    }
}

function Get-CgServiceAccount {
    # D1: a virtual account per service. No password to expire; one SID for ACLs.
    param([Parameter(Mandatory)][string]$ServiceName)
    "NT SERVICE\$ServiceName"
}

function Get-CgServiceCommandLine {
    # The service command line: the release's executable, Production, and the runtime
    # config file the app reads itself (D3). No secrets, no environment block.
    param([Parameter(Mandatory)][string]$Executable, [Parameter(Mandatory)][string]$ConfigFile)
    "`"$Executable`" --environment Production --runtime-config `"$ConfigFile`""
}

function Read-CgServicesFile {
    # <RuntimeRoot>\services.json, written by Install-Services.ps1. Its presence
    # switches Start/Stop to service mode. $null when absent.
    param([Parameter(Mandatory)]$Paths)
    $WhatIfPreference = $false
    if (-not (Test-Path -LiteralPath $Paths.ServicesFile -PathType Leaf)) { return $null }
    $services = Get-Content -LiteralPath $Paths.ServicesFile -Raw | ConvertFrom-Json
    foreach ($name in @('web', 'worker', 'eventSource', 'eventSourceCreated', 'configName')) {
        if ($null -eq $services.PSObject.Properties[$name]) {
            throw "$($Paths.ServicesFile) lacks '$name'. Run Uninstall-Services.ps1, then Install-Services.ps1."
        }
    }
    return $services
}

function Get-CgService {
    # The installed service's settings, or $null when no such service exists.
    param([Parameter(Mandatory)][string]$Name)
    $WhatIfPreference = $false
    if ($Name -notmatch '^[A-Za-z0-9-]+$') { throw "Unexpected service name '$Name'." }
    $service = Get-CimInstance Win32_Service -Filter "Name='$Name'"
    if (-not $service) { return $null }
    [pscustomobject]@{
        Name      = $service.Name
        State     = $service.State
        StartMode = $service.StartMode
        Account   = $service.StartName
        PathName  = $service.PathName
        ProcessId = [int]$service.ProcessId
    }
}

function ConvertTo-CgNativeArgument {
    # One argument for ProcessStartInfo.Arguments (Windows PowerShell 5.1 has no
    # ArgumentList): quoted when needed, trailing backslashes doubled before the quote.
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Value)
    if ($Value.Contains('"')) { throw "An argument contains a double quote: $Value" }
    if ($Value -eq '' -or $Value -match '\s') { return '"' + ($Value -replace '(\\+)$', '$1$1') + '"' }
    return $Value
}

function ConvertFrom-CgSecureString {
    # The plain text of a SecureString, only to hand it to a child's standard input.
    # The unmanaged copy is zeroed at once. Never print or log the result.
    param([Parameter(Mandatory)][System.Security.SecureString]$Value)
    $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($Value)
    try { return [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

function Test-CgElevated {
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object System.Security.Principal.WindowsPrincipal($identity)).IsInRole(
        [System.Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Assert-CgServiceConfig {
    # Service mode reads the hub key from the key-ring-protected file the Web creates
    # (D2). Both configs must name the same file under <root>\secrets\hubkey, whose ACL
    # Install-Services sets; the first administrator's file folder must be
    # <root>\secrets\initial-admin. Returns the hub key file path.
    param(
        [Parameter(Mandatory)]$Paths,
        [Parameter(Mandatory)][System.Collections.IDictionary]$WebEnvironment,
        [Parameter(Mandatory)][System.Collections.IDictionary]$WorkerEnvironment
    )
    $webFile = $WebEnvironment['EventHub__SharedKeyFile']
    $workerFile = $WorkerEnvironment['BroadcastSettings__EventHubKeyFile']
    if (-not $webFile) { throw 'web.json must set EventHub:SharedKeyFile for the services (the Web creates the file on its first start).' }
    if (-not $workerFile) { throw 'worker.json must set BroadcastSettings:EventHubKeyFile for the services (the same file as web.json EventHub:SharedKeyFile).' }
    $webFull = [System.IO.Path]::GetFullPath($webFile)
    if ($webFull -ine [System.IO.Path]::GetFullPath($workerFile)) { throw 'web.json EventHub:SharedKeyFile and worker.json BroadcastSettings:EventHubKeyFile must name the SAME file.' }
    if ((Split-Path -Parent $webFull) -ine $Paths.HubKeyDir) { throw "The hub key file must live in $($Paths.HubKeyDir) (its ACL is set by Install-Services.ps1); found $webFull." }
    $initialAdmin = $WebEnvironment['AuthSecurity__InitialAdminPasswordFolder']
    if ($initialAdmin -and ([System.IO.Path]::GetFullPath($initialAdmin).TrimEnd('\') -ine $Paths.InitialAdminDir)) {
        throw "web.json AuthSecurity:InitialAdminPasswordFolder must be $($Paths.InitialAdminDir) for the services (found $initialAdmin)."
    }
    return $webFull
}

function Get-CgServiceAclPlan {
    # D6 (Phase A report, table 2.1). Every listed folder gets a PROTECTED ACL (no
    # inherited entries: removes Users / Authenticated Users) with Administrators and
    # SYSTEM full control plus the grants below; files and subfolders inherit it.
    param(
        [Parameter(Mandatory)]$Paths,
        [Parameter(Mandatory)]$Runtime,
        [Parameter(Mandatory)][string]$WebAccount,
        [Parameter(Mandatory)][string]$WorkerAccount,
        [string]$OperatorAccount = ''
    )
    $dataDir = Split-Path -Parent $Runtime.Database
    $dataRoot = Split-Path -Parent $dataDir
    foreach ($candidate in @($Paths.Root, $dataRoot)) {
        if (-not $candidate -or [System.IO.Path]::GetPathRoot($candidate).TrimEnd('\') -ieq $candidate.TrimEnd('\')) {
            throw "Refusing to lock down a drive root ($candidate). The runtime root and the database's grandparent folder must be dedicated folders."
        }
    }

    $web = $WebAccount; $worker = $WorkerAccount
    $plan = New-Object System.Collections.Generic.List[object]
    $plan.Add([pscustomobject]@{ Path = $Paths.Root; Purpose = 'runtime root: releases, config, current.txt'; Grants = @(@{ Account = $web; Rights = 'ReadAndExecute' }, @{ Account = $worker; Rights = 'ReadAndExecute' }) })
    $plan.Add([pscustomobject]@{ Path = $Paths.SecretsDir; Purpose = 'secrets (console hub key)'; Grants = @() })
    $plan.Add([pscustomobject]@{ Path = $Paths.HubKeyDir; Purpose = 'service hub key file'; Grants = @(@{ Account = $web; Rights = 'Modify' }, @{ Account = $worker; Rights = 'ReadAndExecute' }) })
    $plan.Add([pscustomobject]@{ Path = $Paths.InitialAdminDir; Purpose = 'first administrator password file'; Grants = @(@{ Account = $web; Rights = 'Modify' }) })
    $plan.Add([pscustomobject]@{ Path = $Paths.SmtpDir; Purpose = 'SMTP password file'; Grants = @(@{ Account = $web; Rights = 'ReadAndExecute' }, @{ Account = $worker; Rights = 'ReadAndExecute' }) })
    $plan.Add([pscustomobject]@{ Path = $Runtime.KeyRing; Purpose = 'Data Protection key ring'; Grants = @(@{ Account = $web; Rights = 'Modify' }, @{ Account = $worker; Rights = 'Modify' }) })
    $plan.Add([pscustomobject]@{ Path = $dataRoot; Purpose = 'data root'; Grants = @(@{ Account = $web; Rights = 'ReadAndExecute' }, @{ Account = $worker; Rights = 'ReadAndExecute' }) })
    $plan.Add([pscustomobject]@{ Path = $dataDir; Purpose = 'database and evidence'; Grants = @(@{ Account = $web; Rights = 'Modify' }, @{ Account = $worker; Rights = 'Modify' }) })
    if ($Runtime.Enroll) {
        $plan.Add([pscustomobject]@{ Path = $Runtime.Enroll; Purpose = 'enrollment photos'; Grants = @(@{ Account = $web; Rights = 'Modify' }, @{ Account = $worker; Rights = 'ReadAndExecute' }) })
    }
    $logGrants = @(@{ Account = $web; Rights = 'Modify' }, @{ Account = $worker; Rights = 'Modify' })
    if ($OperatorAccount) { $logGrants += @{ Account = $OperatorAccount; Rights = 'ReadAndExecute' } }
    $plan.Add([pscustomobject]@{ Path = (Join-Path $dataRoot 'Logs'); Purpose = 'logs'; Grants = $logGrants })
    return ,$plan.ToArray()
}

function Format-CgAclEntry {
    param([Parameter(Mandatory)]$Entry)
    $short = @{ FullControl = 'F'; Modify = 'M'; ReadAndExecute = 'RX' }
    $grants = @('Administrators F', 'SYSTEM F') + @($Entry.Grants | ForEach-Object { "$($_.Account) $($short[$_.Rights])" })
    "$($Entry.Path) ($($Entry.Purpose)): protected; $($grants -join ', ')"
}

function ConvertTo-CgSid {
    param([Parameter(Mandatory)][string]$Account)
    if ($Account -match '^S-1-') { return New-Object System.Security.Principal.SecurityIdentifier($Account) }
    $parts = $Account.Split('\', 2)
    $nt = if ($parts.Count -eq 2) { New-Object System.Security.Principal.NTAccount($parts[0], $parts[1]) } else { New-Object System.Security.Principal.NTAccount($Account) }
    return $nt.Translate([System.Security.Principal.SecurityIdentifier])
}

function Set-CgDirectoryAcl {
    # Replaces the folder's DACL: protected, Administrators + SYSTEM full control and
    # the grants, all inherited by files and subfolders. The owner is not changed.
    param([Parameter(Mandatory)]$Entry)
    $inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    $propagation = [System.Security.AccessControl.PropagationFlags]::None
    $allow = [System.Security.AccessControl.AccessControlType]::Allow
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $grants = @(@{ Account = $script:CgSidAdministrators; Rights = 'FullControl' }, @{ Account = $script:CgSidSystem; Rights = 'FullControl' }) + @($Entry.Grants)
    foreach ($grant in $grants) {
        $rule = New-Object System.Security.AccessControl.FileSystemAccessRule(
            (ConvertTo-CgSid -Account $grant.Account), [System.Security.AccessControl.FileSystemRights]$grant.Rights, $inherit, $propagation, $allow)
        $acl.AddAccessRule($rule)
    }
    (New-Object System.IO.DirectoryInfo($Entry.Path)).SetAccessControl($acl)
}

$script:CgServiceNativeSource = @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

// Service control through the Win32 API: the command lines contain quoted paths,
// which Windows PowerShell 5.1 mangles when it passes them to sc.exe.
public static class CgServiceNative {
    const uint SC_MANAGER_ALL_ACCESS = 0xF003F, SERVICE_ALL_ACCESS = 0xF01FF, SERVICE_CHANGE_CONFIG = 0x0002, DELETE = 0x10000;
    const uint SERVICE_WIN32_OWN_PROCESS = 0x10, SERVICE_AUTO_START = 2, SERVICE_ERROR_NORMAL = 1, SERVICE_NO_CHANGE = 0xFFFFFFFF;
    const uint SERVICE_CONFIG_DESCRIPTION = 1, SERVICE_CONFIG_FAILURE_ACTIONS = 2, SERVICE_CONFIG_FAILURE_ACTIONS_FLAG = 4, SERVICE_CONFIG_SERVICE_SID_INFO = 5;
    const uint SERVICE_SID_TYPE_UNRESTRICTED = 1;
    const int SC_ACTION_RESTART = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SERVICE_DESCRIPTION { public string lpDescription; }
    [StructLayout(LayoutKind.Sequential)] struct SC_ACTION { public int Type; public uint Delay; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SERVICE_FAILURE_ACTIONS {
        public uint dwResetPeriod; public string lpRebootMsg; public string lpCommand; public uint cActions; public IntPtr lpsaActions; }
    [StructLayout(LayoutKind.Sequential)] struct SERVICE_FAILURE_ACTIONS_FLAG { public int fFailureActionsOnNonCrashFailures; }
    [StructLayout(LayoutKind.Sequential)] struct SERVICE_SID_INFO { public uint dwServiceSidType; }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr OpenSCManagerW(string machine, string database, uint access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateServiceW(IntPtr scm, string name, string display, uint access, uint type, uint start, uint error,
        string binaryPath, string group, IntPtr tagId, string dependencies, string account, string password);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr OpenServiceW(IntPtr scm, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool ChangeServiceConfigW(IntPtr service, uint type, uint start, uint error, string binaryPath, string group,
        IntPtr tagId, string dependencies, string account, string password, string display);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "ChangeServiceConfig2W")]
    static extern bool SetDescription(IntPtr service, uint level, ref SERVICE_DESCRIPTION info);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "ChangeServiceConfig2W")]
    static extern bool SetFailureActions(IntPtr service, uint level, ref SERVICE_FAILURE_ACTIONS info);
    [DllImport("advapi32.dll", SetLastError = true, EntryPoint = "ChangeServiceConfig2W")]
    static extern bool SetFailureActionsFlag(IntPtr service, uint level, ref SERVICE_FAILURE_ACTIONS_FLAG info);
    [DllImport("advapi32.dll", SetLastError = true, EntryPoint = "ChangeServiceConfig2W")]
    static extern bool SetSidInfo(IntPtr service, uint level, ref SERVICE_SID_INFO info);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool DeleteService(IntPtr service);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool CloseServiceHandle(IntPtr handle);

    static IntPtr OpenManager() {
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_ALL_ACCESS);
        if (scm == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenSCManager (run elevated)");
        return scm;
    }

    // Creates an own-process, automatic-start service under a virtual account, with
    // its description, an unrestricted service SID and the restart actions. A
    // service that cannot be fully configured is deleted again.
    public static void Install(string name, string display, string description, string commandLine, string account,
                               uint resetSeconds, uint[] restartDelaysMs) {
        IntPtr scm = OpenManager();
        try {
            IntPtr service = CreateServiceW(scm, name, display, SERVICE_ALL_ACCESS, SERVICE_WIN32_OWN_PROCESS,
                SERVICE_AUTO_START, SERVICE_ERROR_NORMAL, commandLine, null, IntPtr.Zero, null, account, null);
            if (service == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateService " + name);
            try {
                var text = new SERVICE_DESCRIPTION { lpDescription = description };
                if (!SetDescription(service, SERVICE_CONFIG_DESCRIPTION, ref text))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Set description of " + name);
                var sid = new SERVICE_SID_INFO { dwServiceSidType = SERVICE_SID_TYPE_UNRESTRICTED };
                if (!SetSidInfo(service, SERVICE_CONFIG_SERVICE_SID_INFO, ref sid))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Set service SID type of " + name);
                SetRecovery(service, name, resetSeconds, restartDelaysMs);
            } catch {
                DeleteService(service);
                throw;
            } finally {
                CloseServiceHandle(service);
            }
        } finally {
            CloseServiceHandle(scm);
        }
    }

    static void SetRecovery(IntPtr service, string name, uint resetSeconds, uint[] restartDelaysMs) {
        int size = Marshal.SizeOf(typeof(SC_ACTION));
        IntPtr actions = Marshal.AllocHGlobal(size * restartDelaysMs.Length);
        try {
            for (int i = 0; i < restartDelaysMs.Length; i++) {
                var action = new SC_ACTION { Type = SC_ACTION_RESTART, Delay = restartDelaysMs[i] };
                Marshal.StructureToPtr(action, IntPtr.Add(actions, i * size), false);
            }
            var failure = new SERVICE_FAILURE_ACTIONS {
                dwResetPeriod = resetSeconds, lpRebootMsg = null, lpCommand = null,
                cActions = (uint)restartDelaysMs.Length, lpsaActions = actions };
            if (!SetFailureActions(service, SERVICE_CONFIG_FAILURE_ACTIONS, ref failure))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Set recovery actions of " + name);
        } finally {
            Marshal.FreeHGlobal(actions);
        }
        var flag = new SERVICE_FAILURE_ACTIONS_FLAG { fFailureActionsOnNonCrashFailures = 1 };
        if (!SetFailureActionsFlag(service, SERVICE_CONFIG_FAILURE_ACTIONS_FLAG, ref flag))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Set failure flag of " + name);
    }

    public static void SetCommandLine(string name, string commandLine) {
        IntPtr scm = OpenManager();
        try {
            IntPtr service = OpenServiceW(scm, name, SERVICE_CHANGE_CONFIG);
            if (service == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenService " + name);
            try {
                if (!ChangeServiceConfigW(service, SERVICE_NO_CHANGE, SERVICE_NO_CHANGE, SERVICE_NO_CHANGE, commandLine,
                        null, IntPtr.Zero, null, null, null, null))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "ChangeServiceConfig " + name);
            } finally {
                CloseServiceHandle(service);
            }
        } finally {
            CloseServiceHandle(scm);
        }
    }

    public static void Delete(string name) {
        IntPtr scm = OpenManager();
        try {
            IntPtr service = OpenServiceW(scm, name, DELETE);
            if (service == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenService " + name);
            try {
                if (!DeleteService(service)) throw new Win32Exception(Marshal.GetLastWin32Error(), "DeleteService " + name);
            } finally {
                CloseServiceHandle(service);
            }
        } finally {
            CloseServiceHandle(scm);
        }
    }
}
'@

function Initialize-CgServiceNative {
    if (-not ('CgServiceNative' -as [type])) { Add-Type -TypeDefinition $script:CgServiceNativeSource }
}

function Install-CgService {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$DisplayName,
        [Parameter(Mandatory)][string]$Description,
        [Parameter(Mandatory)][string]$CommandLine
    )
    Initialize-CgServiceNative
    [CgServiceNative]::Install($Name, $DisplayName, $Description, $CommandLine, (Get-CgServiceAccount -ServiceName $Name),
        [uint32]$script:CgServiceResetSeconds, $script:CgServiceRestartDelaysMs)
}

function Set-CgServiceCommandLine {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$CommandLine)
    Initialize-CgServiceNative
    [CgServiceNative]::SetCommandLine($Name, $CommandLine)
}

function Remove-CgService {
    param([Parameter(Mandatory)][string]$Name)
    Initialize-CgServiceNative
    [CgServiceNative]::Delete($Name)
}

function Get-CgServiceController {
    param([Parameter(Mandatory)][string]$Name)
    Add-Type -AssemblyName System.ServiceProcess
    New-Object System.ServiceProcess.ServiceController($Name)
}

function Stop-CgServiceGracefully {
    # Asks the service manager to stop the service (the host's normal shutdown:
    # in-flight work drains, logs flush) and waits. Never kills. Returns the outcome.
    param([Parameter(Mandatory)][string]$Name, [int]$TimeoutSeconds = 90)
    $controller = Get-CgServiceController -Name $Name
    try {
        $controller.Refresh()
        if ($controller.Status -eq 'Stopped') { return 'already stopped' }
        if ($controller.Status -ne 'StopPending') { $controller.Stop() }
        try {
            $controller.WaitForStatus('Stopped', [TimeSpan]::FromSeconds($TimeoutSeconds))
            return 'stopped gracefully'
        } catch {
            $inner = $_.Exception
            while ($inner -and -not ($inner -is [System.ServiceProcess.TimeoutException])) { $inner = $inner.InnerException }
            if ($inner) { return 'STILL STOPPING' }
            throw
        }
    } finally {
        $controller.Dispose()
    }
}
