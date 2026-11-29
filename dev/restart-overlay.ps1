#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $RuntimeDirectory,
    [string] $SavedProfileDirectory,
    [switch] $AllowAutomation
)

. (Join-Path $PSScriptRoot 'runtime.ps1')
if (-not ('DevEd.OverlayProcess' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DevEd {
    public static class OverlayProcess {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int length);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out int id);
        [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        public static SafeProcessHandle Open(int id) {
            const uint queryLimitedInformation = 0x1000, synchronize = 0x100000;
            var handle = OpenProcess(queryLimitedInformation | synchronize, false, id);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            return handle;
        }
        public static string ImagePath(SafeProcessHandle handle) {
            int length = 32768;
            var path = new StringBuilder(length);
            if (!QueryFullProcessImageName(handle, 0, path, ref length)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return path.ToString();
        }
        public static void RequestClose(IntPtr window, int id) {
            int owner;
            if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out owner) == 0 || owner != id)
                throw new InvalidOperationException("Could not identify the running GameHelper window. Close it from its menu.");
            const uint wmClose = 0x0010;
            if (PostMessage(window, wmClose, IntPtr.Zero, IntPtr.Zero)) return;
            int error = Marshal.GetLastWin32Error();
            if (error == 5) throw new Win32Exception(error, "Windows denied the close request. Close GameHelper from its menu to save the profile.");
            throw new Win32Exception(error);
        }
        public static bool Wait(SafeProcessHandle handle, uint milliseconds) {
            switch (WaitForSingleObject(handle, milliseconds)) {
                case 0: return true;
                case 258: return false;
                default: throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        public static uint ExitCode(SafeProcessHandle handle) {
            uint code;
            if (!GetExitCodeProcess(handle, out code)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return code;
        }
    }
}
'@
}

$start = Join-Path $PSScriptRoot '../start.ps1'
$target = (Get-Item -LiteralPath $RuntimeDirectory).FullName
[void] (Read-RuntimeManifest $target -AllowProfileChanges)

$running = @(Get-Process -Name GameHelper -ErrorAction SilentlyContinue)
if ($running.Count -gt 1) { throw 'More than one GameHelper instance is running.' }
$process = $running | Select-Object -First 1
$handle = $null
try {
    if ($process) {
        if ($SavedProfileDirectory) { throw 'The running overlay is the source of truth for its profile.' }
        $handle = [DevEd.OverlayProcess]::Open($process.Id)
        $image = [DevEd.OverlayProcess]::ImagePath($handle)
        if ([IO.Path]::GetFileName($image) -ine 'GameHelper.exe') { throw "Unexpected process image: $image" }
        $source = [IO.Path]::GetDirectoryName($image)
        $manifest = Read-RuntimeManifest $source -AllowProfileChanges
        if ($manifest.savesProfileOnClose -ne $true) {
            throw "Close this older build from the GH2 menu to save its profile, then retry with -SavedProfileDirectory '$source'."
        }
    } elseif ($SavedProfileDirectory) {
        $source = (Get-Item -LiteralPath $SavedProfileDirectory).FullName
        [void] (Read-RuntimeManifest $source -AllowProfileChanges)
    } else {
        throw 'No running GameHelper profile found. Supply -SavedProfileDirectory after closing GH2 from its menu.'
    }

    if ($source -ne $target) {
        $existingPluginConfigs = Get-ChildItem -LiteralPath (Join-Path $target 'Plugins') -Directory |
            Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'config') } | Select-Object -First 1
        if ($existingPluginConfigs -or (Test-Path -LiteralPath (Join-Path $target 'configs')) -or
            (Test-Path -LiteralPath (Join-Path $target 'imgui.ini'))) {
            throw 'The destination already has a profile. Use a fresh build directory.'
        }
    }

    if ($process) {
        & $start -RuntimeDirectory $source -CheckProfileOnly -AllowAutomation:$AllowAutomation
        if (-not [DevEd.OverlayProcess]::Wait($handle, 0)) {
            [DevEd.OverlayProcess]::RequestClose($process.MainWindowHandle, $process.Id)
        }
        if (-not [DevEd.OverlayProcess]::Wait($handle, 15000)) {
            throw 'GameHelper did not finish saving and close. The profile was not copied.'
        }
        $exitCode = [DevEd.OverlayProcess]::ExitCode($handle)
        if ($exitCode -ne 0) { throw "GameHelper exited with code $exitCode. The profile was not copied." }
    }
} finally {
    if ($handle) { $handle.Dispose() }
}

try {
    if ($source -ne $target) { Copy-RuntimeSettings $source $target }
    & $start -RuntimeDirectory $target -AllowAutomation:$AllowAutomation
} catch {
    if ($process) { & $start -RuntimeDirectory $source -AllowAutomation:$AllowAutomation | Out-Null }
    throw
}
