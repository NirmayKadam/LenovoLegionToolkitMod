using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.PackageDownloader;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.SoftwareDisabler;
using LenovoLegionToolkit.Lib.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.Settings;

/// <summary>
/// Part 5 of the bug hunt (settings, files and plumbing): checked package downloads, the Lenovo software status
/// check, settings loaded once, and "Check for updates: Never". Real files in temporary folders and real Windows
/// services; the downloads are supplied by the test (nothing goes to the network).
/// </summary>
public sealed class Round30DPlumbingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "llt-30d-" + Guid.NewGuid().ToString("N"));
    private readonly string _temp;
    private readonly string _target;

    public Round30DPlumbingTests()
    {
        _temp = Directory.CreateDirectory(Path.Combine(_dir, "temp")).FullName;
        _target = Directory.CreateDirectory(Path.Combine(_dir, "downloads")).FullName;
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    // ---- Checked package downloads ----

    private static readonly byte[] Content = Encoding.UTF8.GetBytes("a Lenovo driver package");
    private static readonly string ContentSha256 = Convert.ToHexString(SHA256.HashData(Content));

    private static Package PackageWith(string? catalogHash) => new()
    {
        Title = "Audio Driver",
        FileName = "audio.exe",
        FileLocation = "https://download.lenovo.com/audio.exe",
        FileCrc = catalogHash,
    };

    private static Task Write(Stream stream) => stream.WriteAsync(Content).AsTask();

    private static Func<Task<string>> Published(string text) => () => Task.FromResult(text);

    private static Func<Task<string>> NotPublished => () => throw new HttpRequestException("404");

    [Theory]
    [InlineData("ABC123", "ABC123", true)]
    [InlineData("ABC123", "abc123", true)]
    [InlineData("ABC123", "abc123\n", true)]
    [InlineData("ABC123", "abc123  audio.exe", true)]
    [InlineData("ABC123", "abc123 *audio.exe\r\n", true)]
    [InlineData("ABC123", "ABC124", false)]
    [InlineData("ABC123", "audio.exe abc123", false)]
    [InlineData("ABC123", "", false)]
    [InlineData("ABC123", null, false)]
    public void APublishedHash_IsComparedByItsHashOnly(string fileHash, string? published, bool same)
    {
        Assert.Equal(same, AbstractPackageDownloader.IsSameHash(fileHash, published));
    }

    [Fact]
    public async Task ADownloadWithTheCatalogsHash_IsKept()
    {
        var path = await AbstractPackageDownloader.DownloadVerifiedAsync(PackageWith(ContentSha256), _target, _temp, Write, NotPublished, CancellationToken.None);

        Assert.Equal(Content, await File.ReadAllBytesAsync(path));
        Assert.Empty(Directory.GetFiles(_temp));
    }

    [Fact]
    public async Task ADownloadMatchingThePublishedSha256File_IsKept()
    {
        var path = await AbstractPackageDownloader.DownloadVerifiedAsync(PackageWith(null), _target, _temp, Write, Published($"{ContentSha256.ToLowerInvariant()}  audio.exe\n"), CancellationToken.None);

        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task ADownloadWithTheWrongHash_IsRefused_AndLeavesNothingBehind()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            AbstractPackageDownloader.DownloadVerifiedAsync(PackageWith(new string('0', 64)), _target, _temp, Write, Published(new string('1', 64)), CancellationToken.None));

        Assert.Empty(Directory.GetFiles(_target));
        Assert.Empty(Directory.GetFiles(_temp));
    }

    [Fact]
    public async Task ADownloadThatFails_LeavesNothingBehind()
    {
        Task FailHalfWay(Stream stream)
        {
            stream.Write(Content, 0, 5);
            throw new HttpRequestException("connection reset");
        }

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            AbstractPackageDownloader.DownloadVerifiedAsync(PackageWith(ContentSha256), _target, _temp, FailHalfWay, NotPublished, CancellationToken.None));

        Assert.Empty(Directory.GetFiles(_temp));
        Assert.Empty(Directory.GetFiles(_target));
    }

    // ---- The Lenovo software status check ----

    private sealed class TestDisabler(string[] services, string[] processes) : AbstractSoftwareDisabler
    {
        protected override IEnumerable<string> ScheduledTasksPaths => [];
        protected override IEnumerable<string> ServiceNames => services;
        protected override IEnumerable<string> ProcessNames => processes;
    }

    private const string AlwaysRunningService = "EventLog";   // Windows Event Log: always running
    private const string MissingService = "IndraTestServiceThatDoesNotExist";

    [Fact]
    public void AServiceIsLookedUpByName()
    {
        Assert.Equal((true, true), AbstractSoftwareDisabler.ReadServiceState(AlwaysRunningService));
        Assert.Equal((false, false), AbstractSoftwareDisabler.ReadServiceState(MissingService));
    }

    [Fact]
    public async Task TheStatus_FollowsTheServicesAndProcesses()
    {
        Assert.Equal(SoftwareStatus.Enabled, await new TestDisabler([AlwaysRunningService], []).GetStatusAsync());
        Assert.Equal(SoftwareStatus.NotFound, await new TestDisabler([MissingService], []).GetStatusAsync());

        using var self = Process.GetCurrentProcess();
        Assert.Equal(SoftwareStatus.Enabled, await new TestDisabler([MissingService], [self.ProcessName]).GetStatusAsync());
    }

    [Fact]
    public async Task ChecksAtTheSameTime_ShareOneRead()
    {
        var disabler = new TestDisabler([AlwaysRunningService], []);
        var reads = 0;
        disabler.OnRefreshed += (_, _) => Interlocked.Increment(ref reads);

        var statuses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => disabler.GetStatusAsync()));

        Assert.All(statuses, s => Assert.Equal(SoftwareStatus.Enabled, s));
        Assert.Equal(1, reads);
    }

    // ---- A settings file is loaded once ----

    public sealed class Store
    {
        public List<string> Items { get; set; } = [];
    }

    private sealed class SlowLoadingSettings(string folder) : AbstractSettings<Store>("slow.json", folder)
    {
        public int Loads;

        // Long enough for every caller to arrive while the first load is still running.
        public override Store? LoadStore()
        {
            Interlocked.Increment(ref Loads);
            Thread.Sleep(200);
            return base.LoadStore();
        }
    }

    [Fact]
    public async Task FirstReadsAtTheSameTime_LoadTheFileOnce_AndShareIt()
    {
        var settings = new SlowLoadingSettings(_dir);

        var stores = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => settings.Store)));

        Assert.Equal(1, settings.Loads);
        Assert.All(stores, s => Assert.Same(stores[0], s));
    }

    // ---- "Check for updates: Never" ----

    [Fact]
    public async Task Never_DoesNotCheckOnItsOwn()
    {
        var lastCheck = DateTime.UtcNow.AddDays(-400);
        var settings = new UpdateSettings(_dir);
        settings.Store.UpdateCheckFrequency = UpdateCheckFrequency.Never;
        settings.Store.LastUpdateCheckDateTime = lastCheck;
        settings.SynchronizeStore();
        var checker = new UpdateChecker(new HttpClientFactory(), settings);

        Assert.Null(await checker.CheckAsync(false));

        // A check that ran would have recorded its time.
        Assert.Equal(lastCheck, new UpdateSettings(_dir).Store.LastUpdateCheckDateTime);
    }
}
