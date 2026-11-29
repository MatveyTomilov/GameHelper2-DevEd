using System.Diagnostics;
using System.Text.Json;

namespace GameHelper.Updater;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length != 2 || !int.TryParse(args[1], out var pid) || pid <= 0) return 2;
        var runtime = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[0]));
        if (Path.GetDirectoryName(runtime) is null) return 2;
        var expectedExe = Installation.Executable(runtime);
        using var process = Process.GetProcessById(pid);
        if (!string.Equals(process.MainModule?.FileName, expectedExe, StringComparison.OrdinalIgnoreCase)) return 2;

        using var http = new HttpClient { MaxResponseContentBufferSize = 256L * 1024 * 1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GameHelper2-DevEd-Updater/1.0");
        return await RunAsync(runtime, process, http);
    }

    internal static async Task<int> RunAsync(string runtime, Process process, HttpClient http)
    {
        var status = runtime + ".update-status.json";
        var work = runtime + ".update";
        bool createdWork = false;
        bool keepWork = false;
        FileStream updateLock;
        try
        {
            updateLock = new FileStream(runtime + ".update.lock", FileMode.OpenOrCreate, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException) { return 2; }

        using (updateLock)
        {
            try
            {
                Installation.CheckDirectory(runtime);
                var installed = BuildManifest.Read(runtime);
                WriteStatus("checking");
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                var asset = await ReleasePackage.CheckAsync(http, installed, timeout.Token);
                if (asset is null)
                {
                    WriteStatus("current");
                    return 0;
                }

                if (Directory.Exists(work)) throw new IOException($"An unfinished update is saved at {work}.");
                var rollback = runtime + ".rollback";
                if (Directory.Exists(rollback))
                {
                    Installation.CheckDirectory(rollback);
                    _ = BuildManifest.Read(rollback);
                }
                Directory.CreateDirectory(work);
                createdWork = true;
                WriteStatus("downloading", asset.Version);
                await ReleasePackage.ExtractAsync(http, asset, Path.Combine(work, "incoming"), timeout.Token);

                WriteStatus("restarting");
                await Installation.CloseAsync(process);
                try
                {
                    await Installation.ReplaceAsync(runtime, work, installed);
                }
                catch (IOException)
                {
                    keepWork = true;
                    throw;
                }
                WriteStatus("updated", asset.Version);
                return 0;
            }
            catch (Exception error)
            {
                WriteStatus("error", error is OperationCanceledException ? "The operation timed out." : error.Message);
                return 1;
            }
            finally
            {
                if (createdWork && !keepWork)
                {
                    try { Directory.Delete(work, recursive: true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        void WriteStatus(string code, string? detail = null)
        {
            var temp = status + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new { code, detail }));
            File.Move(temp, status, overwrite: true);
        }
    }
}
