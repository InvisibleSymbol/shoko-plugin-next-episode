using Shoko.Abstractions.Metadata.Enums;
using Shoko.Plugin.NextEpisode;
using Xunit;

namespace Shoko.Plugin.NextEpisode.Tests;

public class NextEpisodeResolverTests
{
    private static LinkedFile File(string name, params EpisodeLink[] links) => new(name, null, links);

    private static EpisodeLink Episode(int anime, int number, int percentage = 100) => new(anime, EpisodeType.Episode, number, percentage);

    [Fact]
    public void IncrementsTheEpisodeOfThePreviousFile()
    {
        var result = NextEpisodeResolver.Resolve("[GroupA] Show A - S01E10.mkv", null, [
            File("[GroupA] Show A - S01E08.mkv", Episode(1001, 8)),
            File("[GroupA] Show A - S01E09.mkv", Episode(1001, 9)),
            File("[GroupA] Other - S01E09.mkv", Episode(1, 9)),
        ]);

        Assert.Equal(new NextEpisodeTarget(1001, 10, "[GroupA] Show A - S01E09.mkv"), result.Target);
    }

    [Fact]
    public void KeepsTheOffsetBetweenFileAndAnidbNumbering()
    {
        // A second cour: the group numbers 22, AniDB numbers 9.
        var result = NextEpisodeResolver.Resolve("[GroupB] Show F Part II S2 - 23 [1080p HEVC].mkv", null, [
            File("[GroupB] Show F Part II S2 - 22 [1080p HEVC].mkv", Episode(1003, 9)),
        ]);

        Assert.Equal(1003, result.Target?.AnimeID);
        Assert.Equal(10, result.Target?.EpisodeNumber);
    }

    [Fact]
    public void NeedsTheDirectlyPreviousEpisode()
    {
        var result = NextEpisodeResolver.Resolve("[GroupA] Show A - S01E10.mkv", null, [
            File("[GroupA] Show A - S01E08.mkv", Episode(1001, 8)),
        ]);

        Assert.Null(result.Target);
    }

    [Fact]
    public void AcceptsSeveralPreviousFilesLinkedToTheSameEpisode()
    {
        var result = NextEpisodeResolver.Resolve("[GroupA] Show A - S01E10.mkv", null, [
            File("[GroupA] Show A - S01E09.mkv", Episode(1001, 9)),
            File("[GroupA] Show A - S01E09.mkv", Episode(1001, 9)),
        ]);

        Assert.Equal(10, result.Target?.EpisodeNumber);
    }

    [Fact]
    public void RejectsPreviousFilesThatDisagree()
    {
        var result = NextEpisodeResolver.Resolve("[GroupA] Show A - S01E10.mkv", null, [
            File("[GroupA] Show A - S01E09.mkv", Episode(1001, 9)),
            File("[GroupA] Show A - S01E09.mkv", Episode(1004, 9)),
        ]);

        Assert.Null(result.Target);
    }

    [Fact]
    public void RejectsAPreviousFileLinkedToSeveralEpisodes()
    {
        var result = NextEpisodeResolver.Resolve("Show - 03.mkv", null, [
            File("Show - 02.mkv", Episode(1, 2, 50), Episode(1, 3, 50)),
        ]);

        Assert.Null(result.Target);
    }

    [Fact]
    public void RejectsAPreviousFileCoveringPartOfAnEpisode()
    {
        var result = NextEpisodeResolver.Resolve("Show - 03.mkv", null, [
            File("Show - 02.mkv", Episode(1, 2, 50)),
        ]);

        Assert.Null(result.Target);
    }

    [Theory]
    [InlineData(EpisodeType.Special)]
    [InlineData(EpisodeType.Credits)]
    [InlineData(EpisodeType.Other)]
    [InlineData(null)]
    public void RejectsAPreviousFileLinkedToSomethingOtherThanARegularEpisode(EpisodeType? type)
    {
        var result = NextEpisodeResolver.Resolve("Show - 03.mkv", null, [
            File("Show - 02.mkv", new EpisodeLink(1, type, 2, 100)),
        ]);

        Assert.Null(result.Target);
    }

    [Fact]
    public void NoCandidatesMeansNoMatch()
    {
        var result = NextEpisodeResolver.Resolve("Show - 03.mkv", null, []);

        Assert.Null(result.Target);
        Assert.False(string.IsNullOrEmpty(result.Reason));
    }
}
