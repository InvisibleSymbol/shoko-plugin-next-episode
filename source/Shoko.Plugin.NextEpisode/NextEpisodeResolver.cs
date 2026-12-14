using Shoko.Abstractions.Metadata.Enums;

namespace Shoko.Plugin.NextEpisode;

/// <summary>
///   An already linked file, as the resolver sees it.
/// </summary>
/// <param name="FileName">The file's original name.</param>
/// <param name="Crc32">The file's CRC32, if known.</param>
/// <param name="Links">The AniDB episodes the file is linked to.</param>
public sealed record LinkedFile(string FileName, string? Crc32, IReadOnlyList<EpisodeLink> Links);

/// <summary>
///   One link of a file to an AniDB episode.
/// </summary>
/// <param name="AnimeID">AniDB anime ID.</param>
/// <param name="EpisodeType">Type of the AniDB episode, or <c>null</c> if the episode is not in the local AniDB data.</param>
/// <param name="EpisodeNumber">Number of the AniDB episode within its type.</param>
/// <param name="Percentage">How much of the episode the file covers.</param>
public sealed record EpisodeLink(int AnimeID, EpisodeType? EpisodeType, int EpisodeNumber, int Percentage);

/// <summary>
///   What the new file should be linked to.
/// </summary>
/// <param name="AnimeID">AniDB anime ID.</param>
/// <param name="EpisodeNumber">Number of the regular AniDB episode.</param>
/// <param name="PreviousFileName">Name of the file the guess follows on from.</param>
public sealed record NextEpisodeTarget(int AnimeID, int EpisodeNumber, string PreviousFileName);

/// <summary>
///   Outcome of a resolve: a target, or why there is none.
/// </summary>
public sealed record ResolveResult(NextEpisodeTarget? Target, string Reason)
{
    public static ResolveResult Fail(string reason) => new(null, reason);
}

/// <summary>
///   Finds the episode a new file continues from among already linked files.
/// </summary>
public static class NextEpisodeResolver
{
    /// <summary>
    ///   Resolves the target for <paramref name="fileName"/>.
    /// </summary>
    /// <remarks>
    ///   Every linked file whose name is the previous episode under the strict
    ///   name rule must be linked to exactly one whole regular episode, and all
    ///   of them to the same one. Anything else is left alone.
    /// </remarks>
    public static ResolveResult Resolve(string fileName, string? crc32, IEnumerable<LinkedFile> linkedFiles)
    {
        var previous = linkedFiles
            .Where(file => FileNameTemplate.IsNextEpisode(fileName, crc32, file.FileName, file.Crc32, out _))
            .ToList();
        if (previous.Count == 0)
            return ResolveResult.Fail("No linked file with the same name and the previous episode number.");

        var links = new HashSet<(int AnimeID, int EpisodeNumber)>();
        foreach (var file in previous)
        {
            if (file.Links.Count != 1)
                return ResolveResult.Fail($"Previous file \"{file.FileName}\" is linked to {file.Links.Count} episodes, not one.");

            var link = file.Links[0];
            if (link.EpisodeType != EpisodeType.Episode)
                return ResolveResult.Fail($"Previous file \"{file.FileName}\" is linked to a {link.EpisodeType?.ToString() ?? "unknown episode"}, not a regular episode.");

            if (link.Percentage != 100)
                return ResolveResult.Fail($"Previous file \"{file.FileName}\" covers {link.Percentage}% of its episode, not all of it.");

            links.Add((link.AnimeID, link.EpisodeNumber));
        }

        if (links.Count != 1)
            return ResolveResult.Fail("Previous files are linked to different episodes.");

        var (animeID, episodeNumber) = links.First();
        return new(new(animeID, episodeNumber + 1, previous[0].FileName), "Found.");
    }
}
