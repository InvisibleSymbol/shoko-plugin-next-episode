// Leave-one-out simulation of the plugin on a real library export.
//
// Every linked file is treated as if it were new: the real NextEpisodeProvider
// picks a link from the rest of the library, and the pick is compared with the
// file's actual link. Wrong picks are what the plugin must never make.
//
// Usage: dotnet run -- <export.json> [report.tsv]
//
// The export is never part of this repository; it holds real file names.
// Shape: { "files": [{ "id", "size", "name", "crc", "links": [{ "aid", "eid", "pct" }] }],
//          "anime": { "<aid>": [{ "id", "type", "num" }] } }

using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Shoko.Abstractions.Extensions;
using Shoko.Abstractions.Metadata.Anidb;
using Shoko.Abstractions.Metadata.Anidb.Enums;
using Shoko.Abstractions.Metadata.Anidb.Services;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Release;
using Shoko.Abstractions.Video.Services;
using Shoko.Plugin.NextEpisode;
using Shoko.Plugin.NextEpisode.Tests.Fakes;

if (args.Length < 1)
{
    Console.Error.WriteLine("Usage: <export.json> [report.tsv]");
    return 2;
}

var export = JsonSerializer.Deserialize<Export>(File.ReadAllText(args[0]), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

// AniDB episodes and anime, as mocks.
var episodes = new Dictionary<int, IAnidbEpisode>();
var anime = new Dictionary<int, IAnidbAnimeSearchResult>();
var typeCounts = new Dictionary<string, int>();
foreach (var (aidText, list) in export.Anime)
{
    var aid = int.Parse(aidText);
    var animeEpisodes = new List<IAnidbEpisode>();
    foreach (var e in list)
    {
        typeCounts[e.Type] = typeCounts.GetValueOrDefault(e.Type) + 1;
        var mock = new Mock<IAnidbEpisode>();
        mock.Setup(x => x.AnidbID).Returns(e.Id);
        mock.Setup(x => x.Type).Returns(MapType(e.Type));
        mock.Setup(x => x.EpisodeNumber).Returns(e.Num);
        episodes[e.Id] = mock.Object;
        animeEpisodes.Add(mock.Object);
    }

    var animeMock = new Mock<IAnidbAnime>();
    animeMock.Setup(a => a.AnidbID).Returns(aid);
    animeMock.Setup(a => a.Episodes).Returns(animeEpisodes);
    var search = new Mock<IAnidbAnimeSearchResult>();
    search.Setup(s => s.AnidbAnime).Returns(animeMock.Object);
    anime[aid] = search.Object;
}

// Videos, with their real links.
var videos = new List<IVideo>();
var byID = new Dictionary<int, IVideo>();
foreach (var f in export.Files.Where(f => f.Name is not null))
{
    var links = f.Links;
    var video = new FakeVideo(f.Id, f.Name!, f.Name!, f.Crc, () => links.Select(CrossReference).ToList());
    videos.Add(video);
    byID[f.Id] = video;
}

var videoService = new Mock<IVideoService>();
videoService.Setup(s => s.GetAllVideos()).Returns(videos);
videoService.Setup(s => s.GetVideoByID(It.IsAny<int>())).Returns((int id) => byID.GetValueOrDefault(id));
var anidbService = new Mock<IAnidbService>();
anidbService.Setup(s => s.SearchAnimeByID(It.IsAny<int>())).Returns((int id) => anime.GetValueOrDefault(id));
anidbService
    .Setup(s => s.RefreshAnimeByID(It.IsAny<int>(), It.IsAny<AnidbRefreshMethod>(), It.IsAny<CancellationToken>()))
    .ReturnsAsync((int id, AnidbRefreshMethod _, CancellationToken _) => anime.GetValueOrDefault(id)?.AnidbAnime);
var provider = new NextEpisodeProvider(NullLogger<NextEpisodeProvider>.Instance, videoService.Object, anidbService.Object);

// Run.
var outcome = new Dictionary<string, int>();
var rows = new List<string>();
var stopwatch = Stopwatch.StartNew();
foreach (var f in export.Files.Where(f => f.Name is not null))
{
    var release = await provider.GetReleaseInfoForVideo(new ReleaseInfoContext { Video = byID[f.Id], IsAutomatic = true }, CancellationToken.None);
    var picked = release?.CrossReferences.Select(x => (Aid: x.AnidbAnimeID ?? 0, Eid: x.AnidbEpisodeID)).ToList();
    var regular = f.Links.Count == 1 && f.Links[0].Pct == 100 && episodes.TryGetValue(f.Links[0].Eid, out var linkedEpisode) && linkedEpisode.Type == EpisodeType.Episode;

    string category;
    if (f.Links.Count == 0)
        category = picked is null ? "unlinked: no pick" : "unlinked: would link";
    else if (picked is null)
        category = regular ? "linked: no pick" : "linked (irregular link): no pick";
    else if (picked.Count == f.Links.Count && picked.All(p => f.Links.Any(l => l.Aid == p.Aid && l.Eid == p.Eid)))
        category = "linked: CORRECT";
    else
        category = "linked: WRONG";

    outcome[category] = outcome.GetValueOrDefault(category) + 1;
    if (category is "linked: WRONG" or "unlinked: would link" || (picked is not null && VersionPattern.Tag().IsMatch(f.Name!)))
    {
        var actual = string.Join(",", f.Links.Select(l => $"a{l.Aid}/e{l.Eid}={Describe(l.Eid)}"));
        var pick = picked is null ? "-" : string.Join(",", picked.Select(p => $"a{p.Aid}/e{p.Eid}={Describe(p.Eid)}"));
        rows.Add($"{category}\t{f.Name}\tactual {actual}\tpicked {pick}\t{release?.Comment}");
    }
}

stopwatch.Stop();
Console.WriteLine($"Files: {export.Files.Count} ({videos.Count} with a name), anime: {anime.Count}, episode types: {string.Join(", ", typeCounts.Select(t => $"{t.Key}={t.Value}"))}");
Console.WriteLine($"Run: {stopwatch.Elapsed.TotalSeconds:F1} s, index builds: {provider.Index.BuildCount}");
foreach (var (category, count) in outcome.OrderBy(o => o.Key))
    Console.WriteLine($"  {category}: {count}");

if (args.Length > 1)
{
    File.WriteAllLines(args[1], rows);
    Console.WriteLine($"Details ({rows.Count} rows): {args[1]}");
}

return 0;

string Describe(int eid) => episodes.TryGetValue(eid, out var e) ? $"{e.Type}{e.EpisodeNumber}" : "unknown";

IVideoCrossReference CrossReference(ExportLink link)
{
    var xref = new Mock<IVideoCrossReference>();
    xref.Setup(x => x.AnidbAnimeID).Returns(link.Aid);
    xref.Setup(x => x.AnidbEpisode).Returns(episodes.GetValueOrDefault(link.Eid));
    xref.Setup(x => x.Percentage).Returns(link.Pct);
    return xref.Object;
}

static EpisodeType MapType(string type) => type switch
{
    "Episode" or "Normal" => EpisodeType.Episode,
    "Special" => EpisodeType.Special,
    "Credits" or "ThemeSong" or "OpeningSong" or "EndingSong" => EpisodeType.Credits,
    "Trailer" => EpisodeType.Trailer,
    "Parody" => EpisodeType.Parody,
    _ => EpisodeType.Other,
};

internal sealed record ExportLink(int Aid, int Eid, int Pct);

internal sealed record ExportFile(int Id, long Size, string? Name, string? Crc, List<ExportLink> Links);

internal sealed record ExportEpisode(int Id, string Type, int Num);

internal sealed record Export(List<ExportFile> Files, Dictionary<string, List<ExportEpisode>> Anime);

internal static partial class VersionPattern
{
    [GeneratedRegex(@"[vV][0-9]")]
    internal static partial Regex Tag();
}
