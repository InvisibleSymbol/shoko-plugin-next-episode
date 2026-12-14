using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using Shoko.Abstractions.Video.Release;
using Shoko.Plugin.NextEpisode;
using Shoko.Plugin.NextEpisode.Tests.Fakes;

BenchmarkSwitcher.FromAssembly(typeof(TemplateBenchmarks).Assembly).Run(args);

/// <summary>
///   The name rule on its own.
/// </summary>
[MemoryDiagnoser]
public class TemplateBenchmarks
{
    private const string Previous = "[GroupB] Show C S2 - 10 [1080p HEVC][0F1E2D3C].mkv";

    private const string Next = "[GroupB] Show C S2 - 11 [1080p HEVC][1A2B3C4D].mkv";

    private string[] _previousParts = [];

    private string[] _nextParts = [];

    private string[] _otherSameLengthParts = [];

    private string[] _otherLengthParts = [];

    [GlobalSetup]
    public void Setup()
    {
        _previousParts = FileNameTemplate.Split(Previous, "0F1E2D3C");
        _nextParts = FileNameTemplate.Split(Next, "1A2B3C4D");
        _otherSameLengthParts = FileNameTemplate.Split("[GroupB] Show C S2 - 10 [720p HEVC][0F1E2D3C].mkv", "0F1E2D3C");
        _otherLengthParts = FileNameTemplate.Split("[GroupA] Show A - S01E10.mkv", null);
    }

    [Benchmark]
    public string[] Split() => FileNameTemplate.Split(Next, "1A2B3C4D");

    [Benchmark]
    public bool CompareMatch() => FileNameTemplate.IsNextEpisode(_nextParts, _previousParts, out _);

    [Benchmark]
    public bool CompareSamePartCountMismatch() => FileNameTemplate.IsNextEpisode(_nextParts, _otherSameLengthParts, out _);

    [Benchmark]
    public bool CompareDifferentPartCount() => FileNameTemplate.IsNextEpisode(_nextParts, _otherLengthParts, out _);

    [Benchmark]
    public bool CompareFromStrings() => FileNameTemplate.IsNextEpisode(Next, "1A2B3C4D", Previous, "0F1E2D3C", out _);
}

/// <summary>
///   Whole lookups on a library of ~15k videos.
/// </summary>
/// <remarks>
///   Hits touch the mocked episode links and anime (Moq), so part of their
///   cost is the mocks, not the plugin; <see cref="ScanIndexOnly"/> is the
///   plugin's own per-lookup work without them.
/// </remarks>
[MemoryDiagnoser]
public class LookupBenchmarks
{
    [Params(15_000)]
    public int Videos { get; set; }

    private FakeLibrary _library = null!;

    private NextEpisodeProvider _provider = null!;

    private ReleaseInfoContext _hit = null!;

    private ReleaseInfoContext _miss = null!;

    private string[] _hitParts = [];

    [GlobalSetup]
    public void Setup()
    {
        _library = new(Videos / 25, 25);
        _provider = _library.CreateProvider();
        var hitFile = _library.NewFile(1, 26);
        _hit = new() { Video = hitFile, IsAutomatic = true };
        _miss = new() { Video = _library.NewUnknownFile(), IsAutomatic = true };
        _hitParts = FileNameTemplate.Split(FakeLibrary.NameFor(1, 26), FakeLibrary.CrcFor(1, 26));

        // Build the index and create the lazy mocks the hit touches.
        _provider.GetReleaseInfoForVideo(_hit, CancellationToken.None).GetAwaiter().GetResult();
        _provider.GetReleaseInfoForVideo(_miss, CancellationToken.None).GetAwaiter().GetResult();
    }

    [Benchmark]
    public Task<ReleaseInfo?> WarmHit() => _provider.GetReleaseInfoForVideo(_hit, CancellationToken.None);

    [Benchmark]
    public Task<ReleaseInfo?> WarmMiss() => _provider.GetReleaseInfoForVideo(_miss, CancellationToken.None);

    [Benchmark]
    public int ScanIndexOnly()
    {
        var matches = 0;
        foreach (var entry in _provider.Index.GetNames())
            if (FileNameTemplate.IsNextEpisode(_hitParts, entry.Parts, out _))
                matches++;
        return matches;
    }

    [Benchmark]
    public int BuildIndex()
    {
        var index = new VideoNameIndex(_library.VideoService.Object);
        return index.GetNames().Count;
    }
}
