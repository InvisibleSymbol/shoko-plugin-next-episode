using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Services;

namespace Shoko.Plugin.NextEpisode;

/// <summary>
///   One name of a video, as it was when indexed.
/// </summary>
/// <param name="VideoID">The video's ID.</param>
/// <param name="Name">The file name.</param>
/// <param name="Crc32">The video's CRC32, if known.</param>
/// <param name="Parts">The name split by <see cref="FileNameTemplate.Split"/>.</param>
internal sealed record IndexedName(int VideoID, string Name, string? Crc32, string[] Parts);

/// <summary>
///   In-memory index of every video's names, so a lookup does not read the
///   original name of every video from the database.
/// </summary>
/// <remarks>
///   <para>
///     The first use builds the index from all videos. After that, each use
///     only indexes videos with a higher ID than any indexed so far, which is
///     every video imported since, since IDs only grow.
///   </para>
///   <para>
///     Entries can go stale when a video is deleted or renamed. Callers check
///     their matches against the live video and call <see cref="Rebuild"/>
///     when one no longer holds.
///   </para>
/// </remarks>
internal sealed class VideoNameIndex(IVideoService videoService)
{
    private readonly Lock _lock = new();

    private List<IndexedName> _names = [];

    private int _highestVideoID;

    private bool _isBuilt;

    /// <summary>
    ///   How many full builds have run, for logging and tests.
    /// </summary>
    public int BuildCount { get; private set; }

    /// <summary>
    ///   The indexed names, after building the index on first use or adding
    ///   videos imported since the last call.
    /// </summary>
    public IReadOnlyList<IndexedName> GetNames()
    {
        lock (_lock)
        {
            if (!_isBuilt)
            {
                BuildLocked();
            }
            else
            {
                var added = videoService.GetAllVideos()
                    .Where(video => video.LocalID > _highestVideoID)
                    .ToList();
                if (added.Count > 0)
                    Add(added);
            }

            return _names;
        }
    }

    /// <summary>
    ///   Throws the index away and builds it again from all videos.
    /// </summary>
    public void Rebuild()
    {
        lock (_lock)
            BuildLocked();
    }

    private void BuildLocked()
    {
        _names = [];
        _highestVideoID = 0;
        Add(videoService.GetAllVideos().ToList());
        _isBuilt = true;
        BuildCount++;
    }

    // Copy on write, so a list handed out earlier never changes under its reader.
    private void Add(IReadOnlyList<IVideo> videos)
    {
        var names = new List<IndexedName>(_names);
        foreach (var video in videos)
        {
            names.AddRange(GetIndexedNames(video));
            if (video.LocalID > _highestVideoID)
                _highestVideoID = video.LocalID;
        }

        _names = names;
    }

    /// <summary>
    ///   The current file name and, if different, the original name.
    /// </summary>
    internal static IEnumerable<IndexedName> GetIndexedNames(IVideo video)
    {
        var crc32 = NextEpisodeProvider.GetCrc32(video);
        var current = NextEpisodeProvider.GetCurrentFileName(video);
        if (current is not null)
            yield return new(video.LocalID, current, crc32, FileNameTemplate.Split(current, crc32));

        var original = NextEpisodeProvider.GetOriginalFileName(video);
        if (original is not null && !string.Equals(original, current, StringComparison.Ordinal))
            yield return new(video.LocalID, original, crc32, FileNameTemplate.Split(original, crc32));
    }
}
