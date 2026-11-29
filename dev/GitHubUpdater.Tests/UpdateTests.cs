using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameHelper.Updater;

internal static class UpdateTests
{
    private static async Task Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Pass a packaged DevEd Release directory before copying in a profile.");
        var source = Path.GetFullPath(args[0]);
        var sandbox = Path.Combine(Path.GetTempPath(), "GH2-update-test-" + Guid.NewGuid().ToString("N"));
        var runtime = Path.Combine(sandbox, "GH2 with spaces");
        var profile = Path.Combine(runtime, "configs", "core_settings.json");
        var marker = Path.Combine(runtime, "Plugins", "Radar", "config", "update-test.json");
        var custom = Path.Combine(runtime, "custom.build");
        CopyRelease(source, runtime);
        var initialVersion = Version.Parse(BuildManifest.Read(runtime).ReleaseVersion);
        string VersionAfter(int count) => new Version(initialVersion.Major, initialVersion.Minor, initialVersion.Build + count).ToString();
        Directory.CreateDirectory(Path.GetDirectoryName(profile)!);
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(profile, "{\"LeaderName\":\"UpdateProfileTest\",\"AutomateNpcQuests\":false}");
        File.WriteAllText(marker, "{\"retained\":true}");
        File.WriteAllText(custom, "{\"name\":\"user build\"}");
        var metadata = JsonNode.Parse(File.ReadAllText(Path.Combine(runtime, BuildManifest.FileName)))!;
        var plugins = metadata["plugins"]!.AsArray().ToDictionary(name => name!.GetValue<string>(), _ => new { Enable = false });
        File.WriteAllText(Path.Combine(runtime, "configs", "plugins.json"), JsonSerializer.Serialize(plugins));

        bool completed = false;
        try
        {
            using var live = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            live.DefaultRequestHeaders.UserAgent.ParseAdd("GameHelper2-DevEd-Updater-Test/1.0");
            Check(await ReleasePackage.CheckAsync(live, BuildManifest.Read(runtime), CancellationToken.None) == null,
                "GitHub latest release does not downgrade the installed build");

            var start = new ProcessStartInfo(Installation.Executable(runtime)) { WorkingDirectory = runtime, UseShellExecute = false };
            using var old = Process.Start(start)!;
            await WaitForWindow(old);
            await Update(old, version: VersionAfter(1), expected: 0);
            CheckProfile(VersionAfter(1));
            Check(BuildManifest.Read(runtime + ".rollback").ReleaseVersion == VersionAfter(0), "first backup");

            using var first = await FindRunning();
            await Update(first, version: VersionAfter(2), expected: 0);
            CheckProfile(VersionAfter(2));
            Check(BuildManifest.Read(runtime + ".rollback").ReleaseVersion == VersionAfter(1), "previous backup replaced");

            using var second = await FindRunning();
            await Update(second, version: VersionAfter(3), expected: 1, badDigest: true);
            Check(!second.HasExited && !Directory.Exists(runtime + ".update"), "bad digest leaves old GH2 open and discards staging");
            CheckProfile(VersionAfter(2));

            await Update(second, version: VersionAfter(3), expected: 1, badLaunch: true);
            using var restored = await FindRunning();
            Check(restored.Id != second.Id, "failure restarted the previous GH2");
            CheckProfile(VersionAfter(2));
            Check(BuildManifest.Read(runtime + ".rollback").ReleaseVersion == VersionAfter(1), "previous backup restored");
            Check(!Directory.Exists(runtime + ".update"), "staging cleaned after rollback");
            await Installation.CloseAsync(restored);
            completed = true;
            Console.WriteLine("GitHub check, two updates, profile retention, bad digest, bad startup, and rollback passed.");
        }
        finally
        {
            if (completed) Directory.Delete(sandbox, recursive: true);
            else Console.WriteLine($"Test files kept at {sandbox}");
        }

        void CheckProfile(string version)
        {
            Check(BuildManifest.Read(runtime).ReleaseVersion == version, "same runtime path and expected build");
            Check(File.ReadAllText(profile).Contains("UpdateProfileTest", StringComparison.Ordinal), "core settings retained");
            Check(File.ReadAllText(marker) == "{\"retained\":true}", "plugin config retained byte for byte");
            Check(File.ReadAllText(custom) == "{\"name\":\"user build\"}", "local build retained byte for byte");
            Check(File.Exists(Path.Combine(runtime, "imgui.ini")), "overlay layout saved and copied");
        }

        async Task Update(Process process, string version, int expected, bool badDigest = false, bool badLaunch = false)
        {
            var uncompressed = Path.Combine(sandbox, "candidate");
            CopyRelease(source, uncompressed);
            var path = Path.Combine(uncompressed, BuildManifest.FileName);
            var manifest = JsonNode.Parse(File.ReadAllText(path))!;
            manifest["releaseVersion"] = version;
            if (badLaunch)
            {
                const string name = "GameHelper.runtimeconfig.json";
                var config = Path.Combine(uncompressed, name);
                File.WriteAllText(config, "Invalid runtime configuration");
                manifest["files"]![name] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(config)));
            }
            File.WriteAllText(path, manifest.ToJsonString());
            using var buffer = new MemoryStream();
            ZipFile.CreateFromDirectory(uncompressed, buffer);
            Directory.Delete(uncompressed, recursive: true);
            var archive = buffer.ToArray();
            var hash = badDigest ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(archive));
            var asset = $"GameHelper2-DevEd-{version}-{manifest["buildId"]!.GetValue<string>()}-win-x64.zip";
            using var fixture = new HttpClient(new FixtureRelease(version, asset, hash, archive));
            var result = await Program.RunAsync(runtime, process, fixture);
            var status = File.ReadAllText(runtime + ".update-status.json");
            Console.WriteLine(status);
            Check(result == expected, $"updater exit code for {version}");
        }

        async Task<Process> FindRunning()
        {
            var process = Process.GetProcessesByName("GameHelper").Single(candidate =>
            {
                try { return string.Equals(candidate.MainModule?.FileName, Installation.Executable(runtime), StringComparison.OrdinalIgnoreCase); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
            });
            await WaitForWindow(process);
            return process;
        }
    }

    private static void CopyRelease(string source, string target)
    {
        var manifest = BuildManifest.Read(source);
        foreach (var relative in manifest.Files.Keys.Append(BuildManifest.FileName))
        {
            var path = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(source, relative), path);
        }
    }

    private static async Task WaitForWindow(Process process)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        while (!process.HasExited)
        {
            process.Refresh();
            if (process.MainWindowHandle != IntPtr.Zero) return;
            await Task.Delay(150, timeout.Token);
        }
        throw new InvalidOperationException("GH2 exited during test startup.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class FixtureRelease(string version, string name, string digest, byte[] archive) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = request.RequestUri!.Host == "api.github.com"
                ? (HttpContent)new StringContent(JsonSerializer.Serialize(new
                {
                    tag_name = "v" + version,
                    draft = false,
                    prerelease = false,
                    assets = new[] { new { name, digest = "sha256:" + digest } },
                }), System.Text.Encoding.UTF8, "application/json")
                : new ByteArrayContent(archive);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
