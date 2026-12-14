using System.Diagnostics;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Release;
using Shoko.Plugin.NextEpisode.Tests.Fakes;
using Xunit;

namespace Shoko.Plugin.NextEpisode.Tests;

[CollectionDefinition(nameof(PerformanceCollection), DisableParallelization = true)]
public sealed class PerformanceCollection;

/// <summary>
///   End-to-end runs on a library the size of a real one, with budgets well
///   above the expected numbers, so they catch real regressions (a scan per
///   lookup, a database read per video) without flaking.
/// </summary>
[Collection(nameof(PerformanceCollection))]
[Trait("Category", "Performance")]
public sealed class PerformanceTests(ITestOutputHelper output)
{
    // ~15k videos, the size of a large real library.
    private const int Shows = 600;

    private const int EpisodesPerShow = 25;

    private static readonly FakeLibrary Library = new(Shows, EpisodesPerShow);

    private static long AllocatedBytes() => GC.GetTotalAllocatedBytes(precise: true);

    private static ReleaseInfoContext For(IVideo video) => new() { Video = video, IsAutomatic = true };

    [Fact]
    public async Task ColdLookupBuildsTheIndexOnceWithinBudget()
    {
        var provider = Library.CreateProvider();
        FakeVideo.ResetCounters();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var retainedBefore = GC.GetTotalMemory(forceFullCollection: true);
        var allocatedBefore = AllocatedBytes();
        var stopwatch = Stopwatch.StartNew();

        var release = await provider.GetReleaseInfoForVideo(For(Library.NewFile(1, EpisodesPerShow + 1)), CancellationToken.None);

        stopwatch.Stop();
        var allocated = AllocatedBytes() - allocatedBefore;
        var retained = GC.GetTotalMemory(forceFullCollection: true) - retainedBefore;
        GC.KeepAlive(provider);
        var indexed = provider.Index.GetNames().Count;
        output.WriteLine($"Cold lookup: {stopwatch.Elapsed.TotalMilliseconds:F1} ms, {allocated / 1024.0 / 1024.0:F1} MiB allocated, {retained / 1024.0 / 1024.0:F1} MiB retained, {indexed} names for {Library.Videos.Count} videos, {FakeVideo.OriginalNameReads} original-name reads");

        Assert.NotNull(release);
        Assert.Equal(1, provider.Index.BuildCount);
        // One original-name read per library video for the build, plus a few for the lookup itself.
        Assert.InRange(FakeVideo.OriginalNameReads, Library.Videos.Count, Library.Videos.Count + 3);
        Assert.InRange(stopwatch.Elapsed.TotalMilliseconds, 0, 2_000);
        Assert.InRange(retained, 0, 40L * 1024 * 1024);
    }

    [Fact]
    public async Task WarmLookupsStayCheapAndNeverRescan()
    {
        var provider = Library.CreateProvider();
        await provider.GetReleaseInfoForVideo(For(Library.NewUnknownFile()), CancellationToken.None);
        FakeVideo.ResetCounters();

        // Hits in the three styles the episode rule supports, spread over the library.
        var files = Enumerable.Range(0, 300)
            .Select(i => (i * 7) % Shows)
            .Where(show => show % 4 != 3)
            .Select(show => Library.NewFile(show, EpisodesPerShow + 1))
            .ToList();
        var allocatedBefore = AllocatedBytes();
        var stopwatch = Stopwatch.StartNew();
        var matched = 0;
        foreach (var file in files)
            if (await provider.GetReleaseInfoForVideo(For(file), CancellationToken.None) is not null)
                matched++;
        stopwatch.Stop();

        var perLookupMs = stopwatch.Elapsed.TotalMilliseconds / files.Count;
        var perLookupBytes = (AllocatedBytes() - allocatedBefore) / files.Count;
        output.WriteLine($"Warm hit: {perLookupMs:F3} ms and {perLookupBytes / 1024.0:F1} KiB per lookup over {files.Count} lookups, {matched} matched, {FakeVideo.OriginalNameReads} original-name reads");

        Assert.Equal(files.Count, matched);
        Assert.Equal(1, provider.Index.BuildCount);
        // At most one read per lookup: a library match whose current name was renamed.
        Assert.InRange(FakeVideo.OriginalNameReads, 0, files.Count);
        Assert.InRange(perLookupMs, 0, 25);
        Assert.InRange(perLookupBytes, 0, 1024 * 1024);
    }

    [Fact]
    public async Task WarmMissesStayCheapAndNeverRescan()
    {
        var provider = Library.CreateProvider();
        await provider.GetReleaseInfoForVideo(For(Library.NewUnknownFile()), CancellationToken.None);
        FakeVideo.ResetCounters();

        var files = Enumerable.Range(0, 200).Select(_ => Library.NewUnknownFile()).ToList();
        var allocatedBefore = AllocatedBytes();
        var stopwatch = Stopwatch.StartNew();
        foreach (var file in files)
            Assert.Null(await provider.GetReleaseInfoForVideo(For(file), CancellationToken.None));
        stopwatch.Stop();

        var perLookupMs = stopwatch.Elapsed.TotalMilliseconds / files.Count;
        var perLookupBytes = (AllocatedBytes() - allocatedBefore) / files.Count;
        output.WriteLine($"Warm miss: {perLookupMs:F3} ms and {perLookupBytes / 1024.0:F1} KiB per lookup over {files.Count} lookups, {FakeVideo.OriginalNameReads} original-name reads");

        Assert.Equal(1, provider.Index.BuildCount);
        // Only the new file's own original name, once each.
        Assert.Equal(files.Count, FakeVideo.OriginalNameReads);
        Assert.InRange(perLookupMs, 0, 25);
        Assert.InRange(perLookupBytes, 0, 1024 * 1024);
    }

    [Fact]
    public async Task NewImportsAreIndexedIncrementally()
    {
        var library = new FakeLibrary(Shows, EpisodesPerShow);
        var provider = library.CreateProvider();
        await provider.GetReleaseInfoForVideo(For(library.NewUnknownFile()), CancellationToken.None);
        FakeVideo.ResetCounters();

        // A season's worth of weekly imports, each followed by the next file arriving.
        var stopwatch = Stopwatch.StartNew();
        for (var week = 1; week <= 12; week++)
        {
            library.Import(0, EpisodesPerShow + week);
            Assert.NotNull(await provider.GetReleaseInfoForVideo(For(library.NewFile(0, EpisodesPerShow + week + 1)), CancellationToken.None));
        }

        stopwatch.Stop();
        output.WriteLine($"12 imports + lookups: {stopwatch.Elapsed.TotalMilliseconds:F1} ms, {FakeVideo.OriginalNameReads} original-name reads");

        Assert.Equal(1, provider.Index.BuildCount);
        // One read per imported video, none for the rest of the library.
        Assert.InRange(FakeVideo.OriginalNameReads, 12, 24);
    }
}
