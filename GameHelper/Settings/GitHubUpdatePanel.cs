namespace GameHelper.Settings
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Text.Json;
    using System.Threading.Tasks;
    using ImGuiNET;
    using L = GameHelper.Localization.OverlayLocalization;

    internal static class GitHubUpdatePanel
    {
        private const string HelperName = "GameHelper.Updater";
        private const string ReadyVariable = "GH_UPDATE_READY_FILE";
        private static readonly string Runtime = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        private static readonly string StatusPath = Runtime + ".update-status.json";
        private static readonly string Bundled = Path.Combine(Runtime, "Updater");
        private static readonly bool Available = File.Exists(Path.Combine(Runtime, "developer-build.json")) &&
            File.Exists(Path.Combine(Bundled, HelperName + ".exe"));
        private static Task<string?>? update;
        private static string? processError;
        private static string status = string.Empty;
        private static long nextRead;

        internal static void Draw()
        {
            if (update is { IsCompleted: true })
            {
                processError = update.GetAwaiter().GetResult();
                update = null;
                nextRead = 0;
            }

            ImGui.BeginDisabled(!Available || update is not null);
            if (ImGui.Button(L.Label("settings.update.button", "Update from GitHub and restart", "GitHubUpdate")))
            {
                processError = null;
                update = Task.Run(RunAsync);
                status = L.T("settings.update.checking", "Checking GitHub for updates…");
                nextRead = Environment.TickCount64 + 500;
            }
            ImGui.EndDisabled();

            if (!Available) return;
            if (Environment.TickCount64 >= nextRead)
            {
                nextRead = Environment.TickCount64 + 500;
                status = ReadStatus();
            }
            if (processError is { } error)
                ImGui.TextWrapped(L.F("settings.update.error", "Update failed. {0}", error));
            else if (!string.IsNullOrEmpty(status)) ImGui.TextWrapped(status);
        }

        internal static void SignalReady()
        {
            if (Environment.GetEnvironmentVariable(ReadyVariable) is not { Length: > 0 } path) return;
            Environment.SetEnvironmentVariable(ReadyVariable, null);
            try { File.WriteAllText(path, "ready"); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"[GitHubUpdate] {error.Message}");
            }
        }

        private static async Task<string?> RunAsync()
        {
            try
            {
                // The helper runs outside the installation so Windows can rename the old directory after exit.
                var helper = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "GameHelper2.Dev", "updater");
                Directory.CreateDirectory(helper);
                using var gate = new FileStream(Path.Combine(helper, "start.lock"), FileMode.OpenOrCreate,
                    FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
                foreach (var extension in new[] { ".exe", ".dll", ".deps.json", ".runtimeconfig.json" })
                    File.Copy(Path.Combine(Bundled, HelperName + extension), Path.Combine(helper, HelperName + extension), true);

                var start = new ProcessStartInfo(Path.Combine(helper, HelperName + ".exe"))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = helper,
                };
                start.ArgumentList.Add(Runtime);
                start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                using var worker = Process.Start(start) ?? throw new InvalidOperationException("Could not start the GitHub updater.");
                await worker.WaitForExitAsync().ConfigureAwait(false);
                return worker.ExitCode is 0 or 1 ? null : $"The updater could not start an update (code {worker.ExitCode}).";
            }
            catch (Exception error)
            {
                return error.Message;
            }
        }

        private static string ReadStatus()
        {
            try
            {
                if (!File.Exists(StatusPath)) return update is null ? string.Empty : L.T("settings.update.checking", "Checking GitHub for updates…");
                using var file = File.Open(StatusPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var json = JsonDocument.Parse(file);
                var entry = json.RootElement;
                var detail = entry.GetProperty("detail").GetString() ?? string.Empty;
                return entry.GetProperty("code").GetString() switch
                {
                    "checking" => L.T("settings.update.checking", "Checking GitHub for updates…"),
                    "downloading" => L.F("settings.update.downloading", "Downloading and verifying {0}…", detail),
                    "restarting" => L.T("settings.update.restarting", "Saving settings and restarting GH2…"),
                    "current" => L.T("settings.update.current", "This build is up to date."),
                    "updated" => L.F("settings.update.updated", "Updated to {0}. Settings restored.", detail),
                    "error" => L.F("settings.update.error", "Update failed. {0}", detail),
                    _ => string.Empty,
                };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                return status;
            }
        }
    }
}
