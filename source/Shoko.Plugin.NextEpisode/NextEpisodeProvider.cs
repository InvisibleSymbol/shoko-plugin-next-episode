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
public class NextEpisodeProvider(
    ILogger<NextEpisodeProvider> logger,
    IVideoService videoService,
    IAnidbService anidbService
) : IReleaseInfoProvider
{
    private const string Crc32 = "CRC32";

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
        if (GetFileName(video) is not { } fileName)
        {
            logger.LogDebug("No file name for video {VideoID}.", video.LocalID);
            return null;
        }

        var crc32 = GetCrc32(video);
        var linkedFiles = videoService.GetAllVideos()
            .Where(other => other.LocalID != video.LocalID)
            .Select(other => (Video: other, Name: GetFileName(other)))
            // Cheap name check first, so cross-references are only read for real candidates.
            .Where(pair => pair.Name is not null && FileNameTemplate.IsNextEpisode(fileName, crc32, pair.Name, GetCrc32(pair.Video), out _))
            .Select(pair => new LinkedFile(pair.Name!, GetCrc32(pair.Video), GetLinks(pair.Video)))
            .Where(file => file.Links.Count > 0);

        var result = NextEpisodeResolver.Resolve(fileName, crc32, linkedFiles);
        if (result.Target is not { } target)
        {
            logger.LogDebug("No next-episode match for {FileName}: {Reason}", fileName, result.Reason);
            return null;
        }

        var episode = await FindEpisode(target.AnimeID, target.EpisodeNumber, cancellationToken).ConfigureAwait(false);
        if (episode is null)
        {
            logger.LogInformation("Anime {AnimeID} has no episode {EpisodeNumber} for {FileName}.", target.AnimeID, target.EpisodeNumber, fileName);
            return null;
        }

        logger.LogInformation(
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
    ///   The name to compare: the earliest known name, so a renamer changing
    ///   names after import does not matter, else the first file's name.
    /// </summary>
    internal static string? GetFileName(IVideo video)
        => !string.IsNullOrEmpty(video.EarliestKnownName)
            ? Path.GetFileName(video.EarliestKnownName)
            : video.Files.FirstOrDefault()?.FileName;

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
        var anime = anidbService.SearchAnimeByID(animeID)?.AnidbAnime;
        if (FindEpisode(anime, episodeNumber) is { } episode)
            return episode;

        try
        {
            anime = await anidbService.RefreshAnimeByID(
                animeID,
                AnidbRefreshMethod.Cache | AnidbRefreshMethod.Remote | AnidbRefreshMethod.SkipSupplementaryUpdate,
                cancellationToken
            ).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not refresh anime {AnimeID}.", animeID);
            return null;
        }

        return FindEpisode(anime, episodeNumber);
    }

    private static IAnidbEpisode? FindEpisode(IAnidbAnime? anime, int episodeNumber)
        => anime?.Episodes.FirstOrDefault(episode => episode.Type == EpisodeType.Episode && episode.EpisodeNumber == episodeNumber);
}
