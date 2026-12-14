using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Shoko.Abstractions.Extensions;
using Shoko.Abstractions.Metadata.Anidb;
using Shoko.Abstractions.Metadata.Anidb.Enums;
using Shoko.Abstractions.Metadata.Anidb.Services;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Enums;
using Shoko.Abstractions.Video.Hashing;
using Shoko.Abstractions.Video.Release;
using Shoko.Abstractions.Video.Services;
using Shoko.Plugin.NextEpisode;
using Xunit;

namespace Shoko.Plugin.NextEpisode.Tests;

public class NextEpisodeProviderTests
{
    private const int AnimeID = 1002;

    private readonly List<IVideo> _videos = [];

    private readonly Mock<IAnidbService> _anidb = new();

    private NextEpisodeProvider CreateProvider()
    {
        var videoService = new Mock<IVideoService>();
        videoService.Setup(s => s.GetAllVideos()).Returns(() => _videos.ToList());
        videoService.Setup(s => s.GetVideoByID(It.IsAny<int>())).Returns((int id) => _videos.FirstOrDefault(v => v.LocalID == id));
        return new(NullLogger<NextEpisodeProvider>.Instance, videoService.Object, _anidb.Object);
    }

    private static IHashDigest Hash(string type, string value)
    {
        var hash = new Mock<IHashDigest>();
        hash.Setup(h => h.Type).Returns(type);
        hash.Setup(h => h.Value).Returns(value);
        return hash.Object;
    }

    private static IAnidbEpisode Episode(int id, int number, EpisodeType type = EpisodeType.Episode)
    {
        var episode = new Mock<IAnidbEpisode>();
        episode.Setup(e => e.AnidbID).Returns(id);
        episode.Setup(e => e.Type).Returns(type);
        episode.Setup(e => e.EpisodeNumber).Returns(number);
        return episode.Object;
    }

    private static IAnidbAnime Anime(params IAnidbEpisode[] episodes)
    {
        var anime = new Mock<IAnidbAnime>();
        anime.Setup(a => a.AnidbID).Returns(AnimeID);
        anime.Setup(a => a.Episodes).Returns(episodes);
        return anime.Object;
    }

    private void SetCachedAnime(IAnidbAnime? anime)
    {
        var search = new Mock<IAnidbAnimeSearchResult>();
        search.Setup(s => s.AnidbAnime).Returns(anime);
        _anidb.Setup(s => s.SearchAnimeByID(AnimeID)).Returns(search.Object);
    }

    private static IVideoCrossReference CrossReference(IAnidbEpisode? episode, int percentage = 100)
    {
        var xref = new Mock<IVideoCrossReference>();
        xref.Setup(x => x.AnidbAnimeID).Returns(AnimeID);
        xref.Setup(x => x.AnidbEpisode).Returns(episode);
        xref.Setup(x => x.Percentage).Returns(percentage);
        return xref.Object;
    }

    private static IVideoFile FileNamed(string name)
    {
        var file = new Mock<IVideoFile>();
        file.Setup(f => f.FileName).Returns(name);
        return file.Object;
    }

    private static Mock<IVideo> VideoMock(int id, string name, string crc32, params IVideoCrossReference[] xrefs)
    {
        var video = new Mock<IVideo>();
        video.Setup(v => v.LocalID).Returns(id);
        video.Setup(v => v.EarliestKnownName).Returns(name);
        video.Setup(v => v.Size).Returns(1000 + id);
        video.Setup(v => v.Files).Returns([FileNamed(name)]);
        video.Setup(v => v.Hashes).Returns([Hash("ED2K", $"ED2K{id:D28}"), Hash("CRC32", crc32)]);
        video.Setup(v => v.CrossReferences).Returns(xrefs);
        return video;
    }

    private static IVideo Video(int id, string name, string crc32, params IVideoCrossReference[] xrefs)
        => VideoMock(id, name, crc32, xrefs).Object;

    private static ReleaseInfoContext Context(IVideo video) => new() { Video = video, IsAutomatic = true };

    [Fact]
    public async Task LinksTheNextEpisodeOfTheSameAnime()
    {
        var e10 = Episode(2010, 10);
        var e11 = Episode(2011, 11);
        SetCachedAnime(Anime(e10, e11));
        _videos.Add(Video(1, "[GroupB] Show C S2 - 10 [1080p HEVC][0F1E2D3C].mkv", "0F1E2D3C", CrossReference(e10)));
        var video = Video(2, "[GroupB] Show C S2 - 11 [1080p HEVC][1A2B3C4D].mkv", "1A2B3C4D");
        _videos.Add(video);

        var release = await CreateProvider().GetReleaseInfoForVideo(Context(video), CancellationToken.None);

        Assert.NotNull(release);
        var xref = Assert.Single(release.CrossReferences);
        Assert.Equal(2011, xref.AnidbEpisodeID);
        Assert.Equal(AnimeID, xref.AnidbAnimeID);
        Assert.Equal(0, xref.PercentageStart);
        Assert.Equal(100, xref.PercentageEnd);
        Assert.Equal(1002, release.FileSize);
        Assert.Equal("[GroupB] Show C S2 - 11 [1080p HEVC][1A2B3C4D].mkv", release.OriginalFilename);
        Assert.Contains(release.Hashes!, hash => hash is { Type: "CRC32", Value: "1A2B3C4D" });
    }

    [Fact]
    public async Task LeavesTheReleaseIncompleteSoAnidbReplacesIt()
    {
        var e1 = Episode(1, 1);
        SetCachedAnime(Anime(e1, Episode(2, 2)));
        _videos.Add(Video(1, "Show - 01.mkv", "AAAAAAAA", CrossReference(e1)));
        var video = Video(2, "Show - 02.mkv", "BBBBBBBB");

        var release = await CreateProvider().GetReleaseInfoForVideo(Context(video), CancellationToken.None);

        // The server rescans releases with an unknown source or no languages, and
        // the AniDB provider only skips releases marked as not public.
        Assert.NotNull(release);
        Assert.Equal(ReleaseSource.Unknown, release.Source);
        Assert.Null(release.MediaInfo);
        Assert.Null(release.IsPublic);
        Assert.False(release.PreventRescan);
    }

    [Fact]
    public async Task RefreshesTheAnimeWhenTheEpisodeIsNotKnownYet()
    {
        var e10 = Episode(2010, 10);
        SetCachedAnime(Anime(e10));
        _anidb
            .Setup(s => s.RefreshAnimeByID(AnimeID, It.IsAny<AnidbRefreshMethod>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Anime(e10, Episode(2011, 11)));
        _videos.Add(Video(1, "Show - 10.mkv", "AAAAAAAA", CrossReference(e10)));
        var video = Video(2, "Show - 11.mkv", "BBBBBBBB");

        var release = await CreateProvider().GetReleaseInfoForVideo(Context(video), CancellationToken.None);

        Assert.Equal(2011, Assert.Single(release!.CrossReferences).AnidbEpisodeID);
        _anidb.Verify(s => s.RefreshAnimeByID(AnimeID, It.IsAny<AnidbRefreshMethod>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GivesUpWhenTheEpisodeDoesNotExist()
    {
        var e12 = Episode(12, 12);
        SetCachedAnime(Anime(e12));
        _anidb
            .Setup(s => s.RefreshAnimeByID(AnimeID, It.IsAny<AnidbRefreshMethod>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Anime(e12));
        _videos.Add(Video(1, "Show - 12.mkv", "AAAAAAAA", CrossReference(e12)));
        var video = Video(2, "Show - 13.mkv", "BBBBBBBB");

        Assert.Null(await CreateProvider().GetReleaseInfoForVideo(Context(video), CancellationToken.None));
    }

    [Fact]
    public async Task GivesUpWhenTheRefreshFails()
    {
        var e1 = Episode(1, 1);
        SetCachedAnime(Anime(e1));
        _anidb
            .Setup(s => s.RefreshAnimeByID(AnimeID, It.IsAny<AnidbRefreshMethod>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("banned"));
        _videos.Add(Video(1, "Show - 01.mkv", "AAAAAAAA", CrossReference(e1)));
        var video = Video(2, "Show - 02.mkv", "BBBBBBBB");

        Assert.Null(await CreateProvider().GetReleaseInfoForVideo(Context(video), CancellationToken.None));
    }

    [Fact]
    public async Task IgnoresAnUnlinkedPreviousFile()
    {
        SetCachedAnime(Anime(Episode(1, 1), Episode(2, 2)));
        _videos.Add(Video(1, "Show - 01.mkv", "AAAAAAAA"));
        var video = Video(2, "Show - 02.mkv", "BBBBBBBB");

        Assert.Null(await CreateProvider().GetReleaseInfoForVideo(Context(video), CancellationToken.None));
    }

    [Fact]
    public async Task IgnoresAPreviousFileLinkedToASpecial()
    {
        var s1 = Episode(100, 1, EpisodeType.Special);
        SetCachedAnime(Anime(s1, Episode(1, 2)));
        _videos.Add(Video(1, "Show - 01.mkv", "AAAAAAAA", CrossReference(s1)));
        var video = Video(2, "Show - 02.mkv", "BBBBBBBB");

        Assert.Null(await CreateProvider().GetReleaseInfoForVideo(Context(video), CancellationToken.None));
    }

    [Fact]
    public async Task ComparesAgainstTheOriginalNameOfARenamedFile()
    {
        var e9 = Episode(9, 9);
        SetCachedAnime(Anime(e9, Episode(10, 10)));

        // Renamed on disk after import; the original name still matches.
        var file = new Mock<IVideoFile>();
        file.Setup(f => f.FileName).Returns("Show A 09 - Renamed.mkv");
        var renamed = new Mock<IVideo>();
        renamed.Setup(v => v.LocalID).Returns(1);
        renamed.Setup(v => v.EarliestKnownName).Returns("[GroupA] Show A - S01E09.mkv");
        renamed.Setup(v => v.Files).Returns([file.Object]);
        renamed.Setup(v => v.Hashes).Returns([]);
        renamed.Setup(v => v.Size).Returns(1);
        renamed.Setup(v => v.CrossReferences).Returns([CrossReference(e9)]);
        _videos.Add(renamed.Object);
        var video = Video(2, "[GroupA] Show A - S01E10.mkv", "BBBBBBBB");

        var release = await CreateProvider().GetReleaseInfoForVideo(Context(video), CancellationToken.None);

        Assert.Equal(10, Assert.Single(release!.CrossReferences).AnidbEpisodeID);
    }

    [Fact]
    public void ReadsTheCurrentAndOriginalNames()
    {
        var video = new Mock<IVideo>();
        video.Setup(v => v.EarliestKnownName).Returns("/some/folder/Show - 02.mkv");
        video.Setup(v => v.Files).Returns([FileNamed("Renamed.mkv")]);

        Assert.Equal("Renamed.mkv", NextEpisodeProvider.GetCurrentFileName(video.Object));
        Assert.Equal("Show - 02.mkv", NextEpisodeProvider.GetOriginalFileName(video.Object));
    }

    [Fact]
    public async Task MatchesANewFileByItsOriginalNameIfTheCurrentOneFindsNothing()
    {
        var e1 = Episode(1, 1);
        SetCachedAnime(Anime(e1, Episode(2, 2)));
        _videos.Add(Video(1, "Show - 01.mkv", "AAAAAAAA", CrossReference(e1)));
        var video = VideoMock(2, "Show - 02.mkv", "BBBBBBBB");
        video.Setup(v => v.Files).Returns([FileNamed("Renamed by something.mkv")]);

        var release = await CreateProvider().GetReleaseInfoForVideo(Context(video.Object), CancellationToken.None);

        Assert.Equal(2, Assert.Single(release!.CrossReferences).AnidbEpisodeID);
        Assert.Equal("Show - 02.mkv", release.OriginalFilename);
    }

    [Fact]
    public async Task LaterLookupsUseTheIndexWithoutReadingOriginalNamesAgain()
    {
        var e1 = Episode(1, 1);
        var e2 = Episode(2, 2);
        SetCachedAnime(Anime(e1, e2, Episode(3, 3)));
        var previous = VideoMock(1, "Show - 01.mkv", "AAAAAAAA", CrossReference(e1));
        var bystander = VideoMock(2, "Other - 07.mkv", "CCCCCCCC");
        _videos.Add(previous.Object);
        _videos.Add(bystander.Object);
        var provider = CreateProvider();

        Assert.NotNull(await provider.GetReleaseInfoForVideo(Context(Video(10, "Show - 02.mkv", "BBBBBBBB")), CancellationToken.None));
        Assert.NotNull(await provider.GetReleaseInfoForVideo(Context(Video(11, "Show - 02.mkv", "DDDDDDDD")), CancellationToken.None));

        Assert.Equal(1, provider.Index.BuildCount);
        // Read once, by the build. The match is confirmed by its current name, which is cached in Shoko.
        bystander.Verify(v => v.EarliestKnownName, Times.Once);
        previous.Verify(v => v.EarliestKnownName, Times.Once);
    }

    [Fact]
    public async Task PicksUpFilesImportedAfterTheBuildWithoutRebuilding()
    {
        var e1 = Episode(1, 1);
        var e2 = Episode(2, 2);
        SetCachedAnime(Anime(e1, e2, Episode(3, 3)));
        _videos.Add(Video(1, "Show - 01.mkv", "AAAAAAAA", CrossReference(e1)));
        var provider = CreateProvider();
        Assert.NotNull(await provider.GetReleaseInfoForVideo(Context(Video(2, "Show - 02.mkv", "BBBBBBBB")), CancellationToken.None));

        // Episode 2 gets imported and linked after the index was built.
        _videos.Add(Video(3, "Show - 02.mkv", "BBBBBBBB", CrossReference(e2)));
        var release = await provider.GetReleaseInfoForVideo(Context(Video(4, "Show - 03.mkv", "CCCCCCCC")), CancellationToken.None);

        Assert.Equal(3, Assert.Single(release!.CrossReferences).AnidbEpisodeID);
        Assert.Equal(1, provider.Index.BuildCount);
    }

    [Fact]
    public async Task RebuildsTheIndexWhenTheCachedMatchWasDeleted()
    {
        var e1 = Episode(1, 1);
        SetCachedAnime(Anime(e1, Episode(2, 2)));
        var previous = Video(1, "Show - 01.mkv", "AAAAAAAA", CrossReference(e1));
        _videos.Add(previous);
        var provider = CreateProvider();
        Assert.Null(await provider.GetReleaseInfoForVideo(Context(Video(5, "Unrelated - 01.mkv", "EEEEEEEE")), CancellationToken.None));

        _videos.Remove(previous);
        var release = await provider.GetReleaseInfoForVideo(Context(Video(2, "Show - 02.mkv", "BBBBBBBB")), CancellationToken.None);

        Assert.Null(release);
        Assert.Equal(2, provider.Index.BuildCount);
    }

    [Fact]
    public async Task RebuildsTheIndexWhenTheCachedMatchWasRenamedAway()
    {
        var e1 = Episode(1, 1);
        SetCachedAnime(Anime(e1, Episode(2, 2)));
        var currentName = "Show - 01.mkv";
        var originalName = "Show - 01.mkv";
        var previous = VideoMock(1, "Show - 01.mkv", "AAAAAAAA", CrossReference(e1));
        previous.Setup(v => v.Files).Returns(() => [FileNamed(currentName)]);
        previous.Setup(v => v.EarliestKnownName).Returns(() => originalName);
        _videos.Add(previous.Object);
        var provider = CreateProvider();
        Assert.Null(await provider.GetReleaseInfoForVideo(Context(Video(5, "Unrelated - 01.mkv", "EEEEEEEE")), CancellationToken.None));

        // Neither name matches any more, so the cached entry is stale.
        currentName = "Something else.mkv";
        originalName = "Something else.mkv";
        var release = await provider.GetReleaseInfoForVideo(Context(Video(2, "Show - 02.mkv", "BBBBBBBB")), CancellationToken.None);

        Assert.Null(release);
        Assert.Equal(2, provider.Index.BuildCount);
    }

    [Fact]
    public async Task KeepsUsingTheIndexWhenOnlyTheCurrentNameChanged()
    {
        var e1 = Episode(1, 1);
        SetCachedAnime(Anime(e1, Episode(2, 2)));
        var currentName = "Show - 01.mkv";
        var previous = VideoMock(1, "Show - 01.mkv", "AAAAAAAA", CrossReference(e1));
        previous.Setup(v => v.Files).Returns(() => [FileNamed(currentName)]);
        _videos.Add(previous.Object);
        var provider = CreateProvider();
        Assert.Null(await provider.GetReleaseInfoForVideo(Context(Video(5, "Unrelated - 01.mkv", "EEEEEEEE")), CancellationToken.None));

        // Renamed after indexing; the original name still matches the cached entry.
        currentName = "Renamed.mkv";
        var release = await provider.GetReleaseInfoForVideo(Context(Video(2, "Show - 02.mkv", "BBBBBBBB")), CancellationToken.None);

        Assert.Equal(2, Assert.Single(release!.CrossReferences).AnidbEpisodeID);
        Assert.Equal(1, provider.Index.BuildCount);
    }

    [Fact]
    public async Task ReadsTheLinksLiveNotFromTheIndex()
    {
        var e1 = Episode(1, 1);
        SetCachedAnime(Anime(e1, Episode(2, 2)));
        var links = new List<IVideoCrossReference>();
        var previous = VideoMock(1, "Show - 01.mkv", "AAAAAAAA");
        previous.Setup(v => v.CrossReferences).Returns(() => links);
        _videos.Add(previous.Object);
        var provider = CreateProvider();
        Assert.Null(await provider.GetReleaseInfoForVideo(Context(Video(2, "Show - 02.mkv", "BBBBBBBB")), CancellationToken.None));

        // Linked after the index was built.
        links.Add(CrossReference(e1));
        var release = await provider.GetReleaseInfoForVideo(Context(Video(2, "Show - 02.mkv", "BBBBBBBB")), CancellationToken.None);

        Assert.Equal(2, Assert.Single(release!.CrossReferences).AnidbEpisodeID);
        Assert.Equal(1, provider.Index.BuildCount);
    }

    [Fact]
    public async Task ByIdLookupsAreNotSupported()
    {
        Assert.Null(await CreateProvider().GetReleaseInfoById("anything", CancellationToken.None));
    }
}
