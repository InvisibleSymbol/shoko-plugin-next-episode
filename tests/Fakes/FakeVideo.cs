using Shoko.Abstractions.FileSystem;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.User;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Hashing;
using Shoko.Abstractions.Video.Media;
using Shoko.Abstractions.Video.Release;

namespace Shoko.Plugin.NextEpisode.Tests.Fakes;

/// <summary>
///   A plain video without mocking overhead, for performance tests and
///   benchmarks. Counts reads of <see cref="EarliestKnownName"/>, which costs
///   a database query in Shoko.
/// </summary>
public sealed class FakeVideo : IVideo
{
    private static long _originalNameReads;

    private readonly Lazy<IReadOnlyList<IVideoCrossReference>> _crossReferences;

    private readonly string? _originalName;

    public FakeVideo(int id, string currentName, string? originalName, string? crc32, Func<IReadOnlyList<IVideoCrossReference>>? crossReferences = null)
    {
        LocalID = id;
        _originalName = originalName;
        Files = [new FakeVideoFile(this, currentName)];
        Hashes = crc32 is null
            ? [new FakeHashDigest("ED2K", $"{id:X32}")]
            : [new FakeHashDigest("ED2K", $"{id:X32}"), new FakeHashDigest("CRC32", crc32)];
        _crossReferences = new(crossReferences ?? (() => []));
    }

    /// <summary>
    ///   Total reads of <see cref="EarliestKnownName"/> across all fake videos.
    /// </summary>
    public static long OriginalNameReads => Interlocked.Read(ref _originalNameReads);

    public static void ResetCounters() => Interlocked.Exchange(ref _originalNameReads, 0);

    public int LocalID { get; }

    public string? EarliestKnownName
    {
        get
        {
            Interlocked.Increment(ref _originalNameReads);
            return _originalName;
        }
    }

    public string ED2K => Hashes[0].Value;

    public long Size => 1000 + LocalID;

    public bool IsVariation => false;

    public bool IsIgnored => false;

    public bool IsRecognized => _crossReferences.Value.Count > 0;

    public bool IsManuallyLinked => false;

    public bool IsInImportLimbo => false;

    public IReadOnlySet<TitleLanguage> AudioLanguages { get; } = new HashSet<TitleLanguage>();

    public IReadOnlySet<TitleLanguage> SubtitleLanguages { get; } = new HashSet<TitleLanguage>();

    public DateTime? ImportedAt => null;

    public IReadOnlyList<IVideoFile> Files { get; }

    public IReleaseInfo? ReleaseInfo => null;

    public IReadOnlyList<IHashDigest> Hashes { get; }

    public IMediaInfo? MediaInfo => null;

    public IReadOnlyList<IVideoCrossReference> CrossReferences => _crossReferences.Value;

    public IReadOnlyList<IShokoEpisode> Episodes => [];

    public IReadOnlyList<IShokoSeries> Series => [];

    public IReadOnlyList<IShokoGroup> Groups => [];

    public MetadataGuid ID => default!;

    public DateTime CreatedAt => DateTime.UnixEpoch;

    public DateTime LastUpdatedAt => DateTime.UnixEpoch;

    public Stream? GetStream() => null;

    public IVideoUserData? GetUserData(IUser user) => null;
}

public sealed class FakeVideoFile(IVideo video, string fileName) : IVideoFile
{
    public int ID => video.LocalID;

    public int PrimaryFileID => video.LocalID;

    public int VideoID => video.LocalID;

    public int ManagedFolderID => 1;

    public FileStat? Stat => null;

    public SymbolicLinkStat? LinkStat => null;

    public bool IsAvailable => true;

    public bool IsKept => false;

    public bool IsSymbolicLink => false;

    public string? SymbolicLinkTarget => null;

    public string FileName { get; set; } = fileName;

    public string Path => "/library/" + FileName;

    public string RelativePath => "/" + FileName;

    public long Size => video.Size;

    public IVideo Video => video;

    public IManagedFolder ManagedFolder => throw new NotSupportedException();

    public Stream? GetStream() => null;
}

public sealed class FakeHashDigest(string type, string value) : IHashDigest
{
    public string Type => type;

    public string Value => value;

    public string? Metadata => null;

    public bool Equals(IHashDigest? other)
        => other is not null && other.Type == Type && other.Value == Value;

    public int CompareTo(IHashDigest? other)
        => other is null ? 1 : string.CompareOrdinal(Type + Value, other.Type + other.Value);

    public override bool Equals(object? obj) => obj is IHashDigest other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Type, Value);
}
