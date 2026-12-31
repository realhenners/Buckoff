using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Buckoff;

/// Finds and downloads new versions. Every update has to be signed with a key that isn't kept on GitHub,
/// so somebody who gets into the GitHub account still can't push one out.
public static class Updates
{
    // The other half is made and used by sign.ps1.
    public const string PublicKey = "";
    const string Releases = "https://github.com/realhenners/Buckoff/releases/";
    const long Biggest = 300 * 1024 * 1024;

    public sealed record Update(string Version, string Sha256, string Signature)
    {
        public string Notes => $"{Releases}tag/v{Version}";
        public string File => $"Buckoff-Setup-{Version}.exe";
        /// What the signature covers. The version is part of it, so an old signed setup can't pose as a new one.
        public byte[] Signed => Encoding.UTF8.GetBytes($"Buckoff {Version} {Sha256}");
    }

    /// Only the copy that setup installed can be updated in place.
    public static bool CanInstall => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Buckoff", "Buckoff.exe").Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);

    /// Setup was still running from its folder when the last update closed Buckoff.
    public static void CleanUp()
    {
        foreach (var folder in Directory.GetDirectories(Path.GetTempPath(), Temporary + "*"))
            try { Directory.Delete(folder, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    const string Temporary = "buckoff-update-";

    static readonly HttpClient web = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// Null when this is the newest version.
    public static async Task<Update?> Check(Version current, HttpClient? client = null, string key = PublicKey)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var answer = await (client ?? web).GetAsync(Releases + "latest/download/update.json", HttpCompletionOption.ResponseHeadersRead, limit.Token);
        if (answer.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // that release came without one
        answer.EnsureSuccessStatusCode();
        using var body = await answer.Content.ReadAsStreamAsync(limit.Token);
        var buffer = new byte[4096];
        var length = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, limit.Token);
        return Read(Encoding.UTF8.GetString(buffer, 0, length), current, key);
    }

    public static Update? Read(string json, Version current, string key)
    {
        Update? update;
        try { update = JsonSerializer.Deserialize<Update>(json); }
        catch (JsonException) { update = null; }
        if (update is not { Version: not null, Sha256: not null, Signature: not null } || !IsSigned(update, key)) throw new CryptographicException("The update isn't signed by Buckoff's maker, so it was ignored.");
        return new Version(update.Version) > new Version(current.ToString(3)) ? update : null;
    }

    static bool IsSigned(Update update, string key)
    {
        // It ends up in a web address, so only a plain version will do.
        if (!Version.TryParse(update.Version, out var version) || version.ToString(3) != update.Version) return false;
        try
        {
            using var signer = ECDsa.Create();
            signer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            return signer.VerifyData(update.Signed, Convert.FromBase64String(update.Signature), HashAlgorithmName.SHA256);
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { return false; }
    }

    /// Downloads the setup file and hands it over, still open so nothing can change it, once it matches the signed fingerprint.
    public static async Task Download(Update update, Action<double> progress, Action<string> use, CancellationToken stop, HttpClient? client = null)
    {
        var folder = Directory.CreateTempSubdirectory(Temporary);
        try
        {
            var path = Path.Combine(folder.FullName, update.File);
            using (var answer = await (client ?? web).GetAsync($"{Releases}download/v{update.Version}/{update.File}", HttpCompletionOption.ResponseHeadersRead, stop))
            {
                answer.EnsureSuccessStatusCode();
                using var from = await answer.Content.ReadAsStreamAsync(stop);
                using var to = File.Create(path);
                var buffer = new byte[128 * 1024];
                long done = 0;
                for (int read; (read = await from.ReadAsync(buffer, stop)) > 0;)
                {
                    if ((done += read) > Biggest) throw new IOException("The download is far bigger than it should be.");
                    await to.WriteAsync(buffer.AsMemory(0, read), stop);
                    if (answer.Content.Headers.ContentLength is > 0 and var size) progress(done / (double)size);
                }
            }
            using var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!Convert.ToHexString(await SHA256.HashDataAsync(hold, stop)).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new CryptographicException("The download doesn't match what Buckoff's maker signed, so it was thrown away.");
            use(path);
        }
        finally
        {
            try { folder.Delete(true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // setup is running from it
        }
    }
}
