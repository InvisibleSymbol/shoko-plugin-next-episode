using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Shoko.Abstractions.Metadata.Anidb;
using Shoko.Abstractions.Metadata.Anidb.Services;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Services;

namespace Shoko.Plugin.NextEpisode.Tests.Fakes;

/// <summary>
///   A synthetic library shaped like a real one: many shows, each with a run
///   of linked weekly episodes, in the naming styles seen in the wild.
/// </summary>
/// <remarks>
///   Videos are plain fakes. Cross-references, episodes and anime are mocks,
///   created lazily, since only the few matched candidates ever touch them.
/// </remarks>
public sealed class FakeLibrary
{
    private readonly Dictionary<int, IVideo> _byID = [];

    private readonly Dictionary<int, IAnidbAnimeSearchResult> _anime = [];

    private readonly Lock _animeLock = new();

    private int _nextID;

    public FakeLibrary(int shows, int episodesPerShow, double renamedShare = 0.1)
    {
        Shows = shows;
        EpisodesPerShow = episodesPerShow;
        var random = new Random(42);
        for (var show = 0; show < shows; show++)
        {
            for (var episode = 1; episode <= episodesPerShow; episode++)
            {
                var id = ++_nextID;
                var name = NameFor(show, episode);
                var current = random.NextDouble() < renamedShare ? $"Renamed {id}.mkv" : name;
                var (anime, number) = (AnimeID(show), episode);
                Add(new FakeVideo(id, current, name, CrcFor(show, episode), () => [CrossReference(anime, number)]));
            }
        }

        VideoService = new();
        VideoService.Setup(s => s.GetAllVideos()).Returns(() => Videos);
        VideoService.Setup(s => s.GetVideoByID(It.IsAny<int>())).Returns((int id) => _byID.GetValueOrDefault(id));

        Anidb = new();
        Anidb.Setup(s => s.SearchAnimeByID(It.IsAny<int>())).Returns((int id) => GetAnime(id));
    }

    public int Shows { get; }

    public int EpisodesPerShow { get; }

    public List<IVideo> Videos { get; } = [];

    public Mock<IVideoService> VideoService { get; }

    public Mock<IAnidbService> Anidb { get; }

    public NextEpisodeProvider CreateProvider()
        => new(NullLogger<NextEpisodeProvider>.Instance, VideoService.Object, Anidb.Object);

    public static int AnimeID(int show) => 10_000 + show;

    public static int EpisodeID(int show, int episode) => AnimeID(show) * 1000 + episode;

    public static string CrcFor(int show, int episode) => (show * 1000 + episode).ToString("X8");

    /// <summary>
    ///   The name a group would give episode <paramref name="episode"/> of
    ///   show <paramref name="show"/>, in one of four common styles.
    /// </summary>
    public static string NameFor(int show, int episode) => (show % 4) switch
    {
        0 => $"[GroupA] Show Number {show} - S01E{episode:D2}.mkv",
        1 => $"[GroupB] Show Number {show} S2 - {episode:D2} [1080p HEVC][{CrcFor(show, episode)}].mkv",
        2 => $"[GroupC] Show Number {show} - {episode:D2} (1080p) [{CrcFor(show, episode)}].mkv",
        _ => $"Show.Number.{show}.S02E{episode:D2}.1080p.WEB.H264-GROUP.mkv",
    };

    /// <summary>
    ///   A new, unlinked file that is not part of the library.
    /// </summary>
    public FakeVideo NewFile(int show, int episode)
        => new(++_nextID, NameFor(show, episode), NameFor(show, episode), CrcFor(show, episode));

    /// <summary>
    ///   A new file for a show the library does not have.
    /// </summary>
    public FakeVideo NewUnknownFile()
        => new(++_nextID, "[GroupA] Brand New Show - S01E01.mkv", "[GroupA] Brand New Show - S01E01.mkv", "FFFFFFFF");

    /// <summary>
    ///   Adds a new, linked episode to the library, as an import would.
    /// </summary>
    public FakeVideo Import(int show, int episode)
    {
        var video = new FakeVideo(++_nextID, NameFor(show, episode), NameFor(show, episode), CrcFor(show, episode), () => [CrossReference(AnimeID(show), episode)]);
        Add(video);
        return video;
    }

    private void Add(IVideo video)
    {
        Videos.Add(video);
        _byID[video.LocalID] = video;
    }

    private IAnidbAnimeSearchResult GetAnime(int animeID)
    {
        lock (_animeLock)
        {
            if (_anime.TryGetValue(animeID, out var cached))
                return cached;

            // Episodes past the last one in the library exist, so new files can match.
            var episodes = Enumerable.Range(1, EpisodesPerShow + 20)
                .Select(number => Episode(animeID * 1000 + number, number))
                .ToList();
            var anime = new Mock<IAnidbAnime>();
            anime.Setup(a => a.AnidbID).Returns(animeID);
            anime.Setup(a => a.Episodes).Returns(episodes);
            var search = new Mock<IAnidbAnimeSearchResult>();
            search.Setup(s => s.AnidbAnime).Returns(anime.Object);
            return _anime[animeID] = search.Object;
        }
    }

    private static IAnidbEpisode Episode(int id, int number)
    {
        var episode = new Mock<IAnidbEpisode>();
        episode.Setup(e => e.AnidbID).Returns(id);
        episode.Setup(e => e.Type).Returns(EpisodeType.Episode);
        episode.Setup(e => e.EpisodeNumber).Returns(number);
        return episode.Object;
    }

    private static IVideoCrossReference CrossReference(int animeID, int number)
    {
        var xref = new Mock<IVideoCrossReference>();
        xref.Setup(x => x.AnidbAnimeID).Returns(animeID);
        xref.Setup(x => x.AnidbEpisode).Returns(Episode(animeID * 1000 + number, number));
        xref.Setup(x => x.Percentage).Returns(100);
        return xref.Object;
    }
}
