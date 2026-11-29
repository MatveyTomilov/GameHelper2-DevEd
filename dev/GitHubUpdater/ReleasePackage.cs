using System.IO.Compression;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameHelper.Updater;

internal sealed record BuildManifest(int Schema, string Product, string ReleaseVersion, string BuildId,
    string Configuration, bool SavesProfileOnClose, Dictionary<string, string> Files)
{
    internal const string FileName = "developer-build.json";
    internal static readonly Regex BuildName = new(@"\A\d{8}-\d{6}-release-[a-f0-9]{8}\z");
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    internal static BuildManifest Read(string directory)
    {
        var path = Path.Combine(directory, FileName);
        var manifest = JsonSerializer.Deserialize<BuildManifest>(File.ReadAllText(path), Json);
        if (manifest is not { Schema: 1, Product: "GameHelper2 DevEd", Configuration: "Release", SavesProfileOnClose: true } ||
            !Version.TryParse(manifest.ReleaseVersion, out var version) || version.Build < 0 || version.Revision >= 0 ||
            manifest.BuildId is null || !BuildName.IsMatch(manifest.BuildId) || manifest.Files is null ||
            !manifest.Files.ContainsKey("GameHelper.exe") || !manifest.Files.ContainsKey("GameHelper.dll"))
            throw new InvalidDataException("Invalid DevEd Release manifest.");
        return manifest;
    }
}

internal sealed record ReleaseAsset(string Version, string BuildId, string Name, string Sha256, Uri Download);

internal static class ReleasePackage
{
    private const string Repository = "MatveyTomilov/GameHelper2-DevEd";
    private static readonly Regex AssetName = new(@"\AGameHelper2-DevEd-(?<version>\d+\.\d+\.\d+)-(?<build>\d{8}-\d{6}-release-[a-f0-9]{8})-win-x64\.zip\z");
    private static readonly Regex Digest = new(@"\Asha256:[a-fA-F0-9]{64}\z");

    internal static async Task<ReleaseAsset?> CheckAsync(HttpClient http, BuildManifest installed, CancellationToken token)
    {
        using var response = await http.GetFromJsonAsync<JsonDocument>(
            $"https://api.github.com/repos/{Repository}/releases/latest", token) ?? throw new InvalidDataException("Empty GitHub release.");
        var release = response.RootElement;
        var tag = release.GetProperty("tag_name").GetString();
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            tag is null || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var latest) ||
            latest.Build < 0 || latest.Revision >= 0 || tag != $"v{latest}")
            throw new InvalidDataException("GitHub did not return a stable DevEd release.");

        var current = Version.Parse(installed.ReleaseVersion);
        if (latest < current) return null;
        var assets = release.GetProperty("assets").EnumerateArray().Select(asset =>
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            return (Asset: asset, Name: name, Match: AssetName.Match(name));
        }).Where(item => item.Match.Success && item.Match.Groups["version"].Value == tag[1..])
          .OrderByDescending(item => item.Match.Groups["build"].Value, StringComparer.Ordinal).ToArray();
        if (assets.Length == 0) throw new InvalidDataException("The GitHub release has no DevEd Windows x64 ZIP.");
        var selected = assets[0];
        var build = selected.Match.Groups["build"].Value;
        // The random build suffix is for uniqueness. It is not a version or an ordering key.
        if (latest == current && string.CompareOrdinal(build[..15], installed.BuildId[..15]) <= 0) return null;
        var hash = selected.Asset.TryGetProperty("digest", out var digest) ? digest.GetString() : null;
        if (hash is null || !Digest.IsMatch(hash)) throw new InvalidDataException("GitHub did not provide an archive SHA-256.");
        return new ReleaseAsset(tag[1..], build, selected.Name, hash[7..],
            new Uri($"https://github.com/{Repository}/releases/download/{tag}/{selected.Name}"));
    }

    internal static async Task ExtractAsync(HttpClient http, ReleaseAsset asset, string staging, CancellationToken token)
    {
        var data = await http.GetByteArrayAsync(asset.Download, token);
        var actual = Convert.ToHexString(SHA256.HashData(data));
        if (!actual.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The downloaded archive does not match the GitHub SHA-256.");

        using (var buffer = new MemoryStream(data, writable: false))
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Read))
            archive.ExtractToDirectory(staging);
        var manifest = BuildManifest.Read(staging);
        if (manifest.ReleaseVersion != asset.Version || manifest.BuildId != asset.BuildId ||
            new[] { "exe", "dll", "deps.json", "runtimeconfig.json" }.Any(extension =>
                !manifest.Files.ContainsKey($"Updater/GameHelper.Updater.{extension}")))
            throw new InvalidDataException("The archive contents do not match the selected DevEd build.");

        // Check actual files against the manifest. Never use untrusted manifest keys as filesystem paths.
        var count = 0;
        foreach (var path in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(staging, path).Replace('\\', '/');
            if (relative == BuildManifest.FileName) continue;
            using var file = File.OpenRead(path);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
            if (!manifest.Files.TryGetValue(relative, out var expected) || !hash.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unexpected archive file or SHA-256 mismatch: {relative}");
            count++;
        }
        if (count != manifest.Files.Count) throw new InvalidDataException("The archive is missing files from the manifest.");
    }
}
