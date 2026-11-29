using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Extensions;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.PackageDownloader;

public abstract class AbstractPackageDownloader(HttpClientFactory httpClientFactory) : IPackageDownloader
{
    protected HttpClientFactory HttpClientFactory => httpClientFactory;

    public abstract Task<List<Package>> GetPackagesAsync(string machineType, OS os, IProgress<float>? progress = null, CancellationToken token = default);

    public async Task<string> DownloadPackageFileAsync(Package package, string location, IProgress<float>? progress = null, CancellationToken token = default)
    {
        using var httpClient = httpClientFactory.Create();

        return await DownloadVerifiedAsync(package, location, Path.GetTempPath(),
            stream => httpClient.DownloadAsync(package.FileLocation, stream, progress, token),
            () => httpClient.GetStringAsync($"{package.FileLocation}.sha256", token),
            token).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads into a temporary file, checks it, and only then moves it to <paramref name="location"/>. The
    /// temporary file is always removed when that doesn't happen (a failed or cancelled download, a wrong checksum):
    /// it used to stay in the Temp folder, and driver packages can be hundreds of MB.
    /// </summary>
    internal static async Task<string> DownloadVerifiedAsync(Package package, string location, string tempFolder,
        Func<Stream, Task> download, Func<Task<string>> readPublishedSha256, CancellationToken token)
    {
        var tempPath = Path.Combine(tempFolder, Guid.NewGuid().ToString());
        var moved = false;
        try
        {
            await using (var fileStream = File.OpenWrite(tempPath))
                await download(fileStream).ConfigureAwait(false);

            await ValidateChecksumAsync(package, tempPath, readPublishedSha256, token).ConfigureAwait(false);

            var filename = SanitizeFileName(package.Title) + " - " + package.FileName;
            var finalPath = Path.Combine(location, filename);

            File.Move(tempPath, finalPath, true);
            moved = true;

            return finalPath;
        }
        finally
        {
            if (!moved)
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception ex)
                {
                    Log.Instance.Trace($"Couldn't remove the unfinished download. [path={tempPath}]", ex);
                }
            }
        }
    }

    private static async Task ValidateChecksumAsync(Package package, string tempPath, Func<Task<string>> readPublishedSha256, CancellationToken token)
    {
        string fileSha256;
        await using (var fileStream = File.OpenRead(tempPath))
        using (var managedSha256 = SHA256.Create())
        {
            var fileSha256Bytes = await managedSha256.ComputeHashAsync(fileStream, token).ConfigureAwait(false);
            fileSha256 = Convert.ToHexString(fileSha256Bytes);
        }

        if (IsSameHash(fileSha256, package.FileCrc))
        {
            Log.Instance.Trace($"Package file checksum match. [fileName={package.FileName}, fileLocation={package.FileLocation}, fileCrc={package.FileCrc}]");
            return;
        }

        try
        {
            if (IsSameHash(fileSha256, await readPublishedSha256().ConfigureAwait(false)))
            {
                Log.Instance.Trace($"External file checksum match. [fileName={package.FileName}, fileLocation={package.FileLocation}, fileCrc={package.FileCrc}]");
                return;
            }
        }
        catch (HttpRequestException ex)
        {
            Log.Instance.Trace($"External file checksum not found. [statusCode={ex.StatusCode}, fileName={package.FileName}, fileLocation={package.FileLocation}, fileCrc={package.FileCrc}]");
        }

        Log.Instance.Trace($"File checksum mismatch. [fileName={package.FileName}, fileLocation={package.FileLocation}]");

        throw new InvalidDataException("File checksum mismatch");
    }

    /// <summary>
    /// Whether <paramref name="published"/> gives the file's SHA-256. A ".sha256" file often has the file name after
    /// the hash ("&lt;hash&gt;  file.exe") or a line break at the end; only the hash itself is compared. Empty never matches.
    /// </summary>
    internal static bool IsSameHash(string fileSha256, string? published)
    {
        if (string.IsNullOrWhiteSpace(published))
            return false;

        var hash = published.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries)[0];
        return fileSha256.Equals(hash, StringComparison.OrdinalIgnoreCase);
    }

    private static string SanitizeFileName(string name)
    {
        var invalidChars = Regex.Escape(new string(Path.GetInvalidFileNameChars()));
        var invalidRegStr = string.Format(@"([{0}]*\.+$)|([{0}]+)", invalidChars);
        return Regex.Replace(name, invalidRegStr, "_");
    }
}
