using System.Diagnostics;
using System.Security.Cryptography;

namespace GameHelper.Updater;

internal static class Installation
{
    private static readonly HashSet<string> EditablePackageFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Plugins/Radar/boss_arena_tgt_files.txt", "Plugins/Radar/important_tgt_files.txt",
        "Plugins/Radar/stairs_tgt_files.txt",
    };

    internal static string Executable(string runtime) => Path.Combine(runtime, "GameHelper.exe");

    internal static async Task CloseAsync(Process process)
    {
        _ = process.Handle;
        if (!process.HasExited && !process.CloseMainWindow())
            throw new InvalidOperationException("Could not request a normal GH2 shutdown.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await process.WaitForExitAsync(timeout.Token);
        if (process.ExitCode != 0) throw new InvalidOperationException($"GH2 exited with code {process.ExitCode}.");
    }

    internal static async Task ReplaceAsync(string runtime, string work, BuildManifest installed)
    {
        var rollback = runtime + ".rollback";
        var incoming = Path.Combine(work, "incoming");
        var older = Path.Combine(work, "previous-rollback");
        var ready = Path.Combine(work, "ready");
        bool moved = false;
        bool replaced = false;
        bool canRestore = true;
        try
        {
            CopyProfile(runtime, incoming, installed);
            if (Directory.Exists(rollback)) Directory.Move(rollback, older);
            Directory.Move(runtime, rollback);
            moved = true;
            Directory.Move(incoming, runtime);
            replaced = true;

            using var updated = Start(runtime, ready);
            try
            {
                await WaitForReadyAsync(updated, ready);
            }
            catch
            {
                if (!updated.HasExited)
                {
                    try { await CloseAsync(updated); }
                    finally { canRestore = updated.HasExited; }
                }
                throw;
            }
        }
        catch (Exception updateError)
        {
            if (!canRestore)
                throw new IOException($"GH2 is still running. Previous build saved at {rollback}.", updateError);
            try
            {
                if (replaced) Directory.Move(runtime, Path.Combine(work, "failed"));
                if (moved) Directory.Move(rollback, runtime);
                if (Directory.Exists(older)) Directory.Move(older, rollback);
                using var restored = Start(runtime);
            }
            catch (Exception restoreError)
            {
                throw new IOException($"{updateError.Message} Restore failed: {restoreError.Message} Files kept at {rollback} and {work}.", restoreError);
            }
            throw new InvalidOperationException($"Previous GH2 restarted. {updateError.Message}", updateError);
        }
    }

    internal static void CheckDirectory(string directory)
    {
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"An update directory is a filesystem link: {directory}");
    }

    private static void CopyProfile(string runtime, string incoming, BuildManifest installed)
    {
        var bundled = new Dictionary<string, string>(installed.Files, StringComparer.OrdinalIgnoreCase);
        CopyDirectory(runtime);

        void CopyDirectory(string directory)
        {
            CheckDirectory(directory);
            foreach (var child in Directory.EnumerateDirectories(directory)) CopyDirectory(child);
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var relative = Path.GetRelativePath(runtime, file).Replace('\\', '/');
                var editable = EditablePackageFiles.Contains(relative);
                var inPackage = bundled.TryGetValue(relative, out var shippedHash);
                if (relative == BuildManifest.FileName || (inPackage && !editable)) continue;
                if (Path.GetExtension(file).ToLowerInvariant() is ".exe" or ".dll") continue;
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"A profile file is a filesystem link: {relative}");
                using var source = File.OpenRead(file);
                var originalHash = SHA256.HashData(source);
                if (inPackage && Convert.ToHexString(originalHash).Equals(shippedHash, StringComparison.OrdinalIgnoreCase)) continue;
                var target = Path.Combine(incoming, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: editable);
                using var copy = File.OpenRead(target);
                if (!originalHash.AsSpan().SequenceEqual(SHA256.HashData(copy)))
                    throw new IOException($"Profile changed while copying: {relative}");
            }
        }
    }

    private static Process Start(string runtime, string? ready = null)
    {
        var start = new ProcessStartInfo(Executable(runtime)) { WorkingDirectory = runtime, UseShellExecute = false };
        foreach (var key in new[] { "GH_EXCHANGE_TRADER_START", "GH_OFFSET_DUMP", "GH_PLUGIN_SMOKE_REPORT",
                     "GH_STRUCTURE_AUDIT", "GH_STRUCTURE_MAX_LIFE", "GH_UPDATE_READY_FILE" })
            start.Environment.Remove(key);
        if (ready is not null) start.Environment["GH_UPDATE_READY_FILE"] = ready;
        return Process.Start(start) ?? throw new InvalidOperationException("Could not start GameHelper.exe.");
    }

    private static async Task WaitForReadyAsync(Process process, string ready)
    {
        var deadline = Stopwatch.StartNew();
        while (!process.HasExited && deadline.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (File.Exists(ready)) return;
            await Task.Delay(150);
        }
        throw new InvalidOperationException(process.HasExited
            ? $"The new GH2 exited before initialization (code {process.ExitCode})."
            : "The new GH2 did not report initialization within 30 seconds.");
    }
}
