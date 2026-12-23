using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StabilityChecker.Desktop;

sealed record ProfileVersion(int Version, string Source, string Intel, string Amd, AdditionalProfile[]? Additional,
    AdditionalProfile[]? Community = null);

// Both catalogues belong to one revision. Cache them together so interruption
// or a failed verification cannot leave the reader with a mixed pair.
sealed record ProfileFiles(ProfileVersion Manifest, byte[] Intel, byte[] Amd)
{
    const string Remote = "https://raw.githubusercontent.com/attixray/stability-checker/main/src/StabilityChecker.Desktop/Profiles/";
    const string IntelFile = "gigabyte-it87-intel.conf", AmdFile = "gigabyte-it87-amd.conf";
    static string Cache => Path.Combine(Settings.Folder, "sensor-profiles.json");
    static readonly HttpClient client = new() { MaxResponseContentBufferSize = 512 * 1024, Timeout = TimeSpan.FromSeconds(10) };

    internal ProfileCatalog Validate()
    {
        if (Manifest is not { Version: > 0 } || Intel is not { Length: > 0 } || Amd is not { Length: > 0 } ||
            Convert.ToHexString(SHA256.HashData(Intel)) != Manifest.Intel ||
            Convert.ToHexString(SHA256.HashData(Amd)) != Manifest.Amd)
            throw new InvalidDataException("Profile verification failed.");
        var catalog = new ProfileCatalog(Manifest.Version, [.. Manifest.Additional ?? [], .. Manifest.Community ?? []],
            Encoding.UTF8.GetString(Intel), Encoding.UTF8.GetString(Amd));
        if (catalog.ModelCount == 0) throw new InvalidDataException("Empty sensor database.");
        return catalog;
    }

    internal static ProfileCatalog Load(string? directory = null, string? cache = null)
    {
        directory ??= Path.Combine(AppContext.BaseDirectory, "Profiles");
        cache ??= Cache;
        var catalog = new ProfileCatalog(0);
        try
        {
            var manifest = JsonSerializer.Deserialize<ProfileVersion>(File.ReadAllBytes(Path.Combine(directory, "version.json")));
            if (manifest != null)
                catalog = new ProfileFiles(manifest, File.ReadAllBytes(Path.Combine(directory, IntelFile)),
                    File.ReadAllBytes(Path.Combine(directory, AmdFile))).Validate();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
        try
        {
            if (new FileInfo(cache) is { Exists: true, Length: <= 1500000 } &&
                JsonSerializer.Deserialize<ProfileFiles>(File.ReadAllBytes(cache)) is { Manifest: not null } saved &&
                saved.Manifest.Version > catalog.Version)
                return saved.Validate();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
        return catalog;
    }

    internal static async Task<ProfileVersion?> CheckAsync()
    {
        using var response = await client.GetAsync(Remote + "version.json");
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var next = JsonSerializer.Deserialize<ProfileVersion>(await response.Content.ReadAsByteArrayAsync());
        return next != null && next.Version > Load().Version ? next : null;
    }

    internal static async Task DownloadAsync(ProfileVersion next)
    {
        var intel = client.GetByteArrayAsync(Remote + IntelFile);
        var amd = client.GetByteArrayAsync(Remote + AmdFile);
        await Task.WhenAll(intel, amd);
        new ProfileFiles(next, await intel, await amd).Save(Cache);
    }

    internal void Save(string path)
    {
        Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }
}
