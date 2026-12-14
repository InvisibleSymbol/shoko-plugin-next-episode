using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Extensions;
using Shoko.Abstractions.Metadata.Anidb;
using Shoko.Abstractions.Metadata.Anidb.Enums;
using Shoko.Abstractions.Metadata.Anidb.Services;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Hashing;
using Shoko.Abstractions.Video.Release;
using Shoko.Abstractions.Video.Services;

namespace Shoko.Plugin.NextEpisode;

/// <summary>
///   Release provider that links a file to the episode after the one its
///   previous file is linked to, when the two names differ only in the episode
///   number and their CRC tags.
/// </summary>
/// <remarks>
///   The release it returns has no source and no languages, so the server
///   counts it as incomplete and keeps asking AniDB for the file on AniDB's
///   rescan schedule; AniDB's release replaces this one once AniDB knows the
///   file.
/// </remarks>
public class NextEpisodeProvider : IReleaseInfoProvider
{
    private const string Crc32 = "CRC32";

    private readonly ILogger<NextEpisodeProvider> _logger;

    private readonly IVideoService _videoService;

    private readonly IAnidbService _anidbService;

    private readonly VideoNameIndex _index;

    public NextEpisodeProvider(ILogger<NextEpisodeProvider> logger, IVideoService videoService, IAnidbService anidbService)
    {
        _logger = logger;
        _videoService = videoService;
        _anidbService = anidbService;
        _index = new(videoService);
    }

    /// <summary>
    ///   The name index, for tests.
    /// </summary>
    internal VideoNameIndex Index => _index;

    /// <inheritdoc/>
    public string Name => "Next Episode";

    /// <inheritdoc/>
    public string Description => """
        Links a file AniDB does not know yet to the episode after the one its
        previous file is linked to. The two file names must be identical except
        for the episode number, which must be exactly one higher, and each
        file's own CRC tag. The previous file must be linked to exactly one
        whole regular episode, and the next episode must exist in the same
        anime. Put it after AniDB: AniDB's release replaces this one once AniDB
        has the file.
    """;

    /// <inheritdoc/>
    public async Task<ReleaseInfo?> GetReleaseInfoForVideo(ReleaseInfoContext context, CancellationToken cancellationToken)
    {
        var video = context.Video;
        var crc32 = GetCrc32(video);

        // The current name first, the original name only if that finds nothing.
        string? fileName = null;
        NextEpisodeTarget? target = null;
        var reason = "No file name.";
        foreach (var name in GetNamesToTry(video))
        {
            var result = Resolve(video, name, crc32);
            reason = result.Reason;
            if (result.Target is not null)
            {
                fileName = name;
                target = result.Target;
                break;
            }
        }

        if (fileName is null || target is null)
        {
            _logger.LogDebug("No next-episode match for video {VideoID}: {Reason}", video.LocalID, reason);
            return null;
        }

        var episode = await FindEpisode(target.AnimeID, target.EpisodeNumber, cancellationToken).ConfigureAwait(false);
        if (episode is null)
        {
            _logger.LogInformation("Anime {AnimeID} has no episode {EpisodeNumber} for {FileName}.", target.AnimeID, target.EpisodeNumber, fileName);
            return null;
        }

        _logger.LogInformation(
            "Matched {FileName} to anime {AnimeID} episode {EpisodeNumber} (episode {EpisodeID}), following {PreviousFileName}.",
            fileName, target.AnimeID, target.EpisodeNumber, episode.AnidbID, target.PreviousFileName
        );

        var crossReference = new ReleaseVideoCrossReference { PercentageStart = 0, PercentageEnd = 100 };
        crossReference.AnidbEpisodeID = episode.AnidbID;
        crossReference.AnidbAnimeID = target.AnimeID;
        return new ReleaseInfo
        {
            OriginalFilename = fileName,
            Version = 1,
            FileSize = video.Size,
            Comment = $"Next episode after \"{target.PreviousFileName}\".",
            Hashes = video.Hashes
                .Select(hash => new HashDigest { Type = hash.Type, Value = hash.Value, Metadata = hash.Metadata })
                .ToList(),
            CrossReferences = [crossReference],
            CreatedAt = DateTime.Now,
        };
    }

    /// <inheritdoc/>
    public Task<ReleaseInfo?> GetReleaseInfoById(string releaseId, CancellationToken cancellationToken)
        => Task.FromResult<ReleaseInfo?>(null);

    /// <summary>
    ///   Finds the target for one name of the video, from the cached index.
    /// </summary>
    /// <remarks>
    ///   Each cached match is checked against the live video: it must still
    ///   exist, still carry the matched name and have the same CRC32. If one
    ///   does not, the index is rebuilt and the lookup runs once more. The
    ///   episode links are always read from the live video.
    /// </remarks>
    private ResolveResult Resolve(IVideo video, string fileName, string? crc32)
    {
        var parts = FileNameTemplate.Split(fileName, crc32);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var matches = _index.GetNames()
                .Where(entry => entry.VideoID != video.LocalID && FileNameTemplate.IsNextEpisode(parts, entry.Parts, out _))
                .GroupBy(entry => entry.VideoID)
                .Select(group => group.First())
                .ToList();
            if (matches.Count == 0)
                return ResolveResult.Fail("No file with the same name and the previous episode number.");

            var linkedFiles = new List<LinkedFile>();
            var isStale = false;
            foreach (var match in matches)
            {
                var live = _videoService.GetVideoByID(match.VideoID);
                if (live is null || !HasName(live, match.Name) || !string.Equals(GetCrc32(live), match.Crc32, StringComparison.OrdinalIgnoreCase))
                {
                    isStale = true;
                    break;
                }

                linkedFiles.Add(new(match.Name, match.Crc32, GetLinks(live)));
            }

            if (isStale)
            {
                _logger.LogDebug("Name index is out of date for {FileName}, rebuilding it.", fileName);
                _index.Rebuild();
                continue;
            }

            return NextEpisodeResolver.Resolve(fileName, crc32, linkedFiles.Where(file => file.Links.Count > 0));
        }

        return ResolveResult.Fail("Name index was still out of date after a rebuild.");
    }

    private static IEnumerable<string> GetNamesToTry(IVideo video)
    {
        var current = GetCurrentFileName(video);
        if (current is not null)
            yield return current;

        var original = GetOriginalFileName(video);
        if (original is not null && !string.Equals(original, current, StringComparison.Ordinal))
            yield return original;
    }

    private static bool HasName(IVideo video, string name)
        => string.Equals(GetCurrentFileName(video), name, StringComparison.Ordinal) ||
            string.Equals(GetOriginalFileName(video), name, StringComparison.Ordinal);

    /// <summary>
    ///   The name of the video's first file, from Shoko's cache.
    /// </summary>
    internal static string? GetCurrentFileName(IVideo video)
        => video.Files.FirstOrDefault()?.FileName is { Length: > 0 } name ? name : null;

    /// <summary>
    ///   The first name Shoko saw for the video's hash. Costs a database query.
    /// </summary>
    internal static string? GetOriginalFileName(IVideo video)
        => video.EarliestKnownName is { Length: > 0 } name ? Path.GetFileName(name) : null;

    internal static string? GetCrc32(IVideo video)
        => video.Hashes.FirstOrDefault(hash => string.Equals(hash.Type, Crc32, StringComparison.OrdinalIgnoreCase))?.Value;

    internal static IReadOnlyList<EpisodeLink> GetLinks(IVideo video)
        => video.CrossReferences
            .Select(xref => xref.AnidbEpisode is { } episode
                ? new EpisodeLink(xref.AnidbAnimeID, episode.Type, episode.EpisodeNumber, xref.Percentage)
                // An episode not in the local AniDB data cannot be followed on from.
                : new EpisodeLink(xref.AnidbAnimeID, null, 0, xref.Percentage))
            .ToList();

    private async Task<IAnidbEpisode?> FindEpisode(int animeID, int episodeNumber, CancellationToken cancellationToken)
    {
        var anime = _anidbService.SearchAnimeByID(animeID)?.AnidbAnime;
        if (FindEpisode(anime, episodeNumber) is { } episode)
            return episode;

        try
        {
            anime = await _anidbService.RefreshAnimeByID(
                animeID,
                AnidbRefreshMethod.Cache | AnidbRefreshMethod.Remote | AnidbRefreshMethod.SkipSupplementaryUpdate,
                cancellationToken
            ).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not refresh anime {AnimeID}.", animeID);
            return null;
        }

        return FindEpisode(anime, episodeNumber);
    }

    private static IAnidbEpisode? FindEpisode(IAnidbAnime? anime, int episodeNumber)
        => anime?.Episodes.FirstOrDefault(episode => episode.Type == EpisodeType.Episode && episode.EpisodeNumber == episodeNumber);
}
