using Shoko.Plugin.NextEpisode;
using Xunit;

namespace Shoko.Plugin.NextEpisode.Tests;

public class FileNameTemplateTests
{
    [Theory]
    // GroupA: no CRC tag.
    [InlineData("[GroupA] Show A - S01E10.mkv", null, "[GroupA] Show A - S01E09.mkv", null, 10)]
    [InlineData("[GroupA] Show B - S02E10.mkv", null, "[GroupA] Show B - S02E09.mkv", null, 10)]
    // GroupB: each file carries its own CRC.
    [InlineData("[GroupB] Show C S2 - 11 [1080p HEVC][1A2B3C4D].mkv", "1A2B3C4D", "[GroupB] Show C S2 - 10 [1080p HEVC][0F1E2D3C].mkv", "0F1E2D3C", 11)]
    [InlineData("[GroupB] Long Show - 1223 [1080p HEVC][5E6F7A8B].mkv", "5E6F7A8B", "[GroupB] Long Show - 1222 [1080p HEVC][12345678].mkv", "12345678", 1223)]
    // Number width changes with the value.
    [InlineData("[GroupB] Show D - 10 [1080p HEVC][AAAAAAAA].mkv", "AAAAAAAA", "[GroupB] Show D - 9 [1080p HEVC][BBBBBBBB].mkv", "BBBBBBBB", 10)]
    // CRC tag case does not have to match the hash's case.
    [InlineData("Show - 02 [deadbeef].mkv", "DEADBEEF", "Show - 01 [CAFEBABE].mkv", "cafebabe", 2)]
    // CRC in parentheses.
    [InlineData("Show - 02 (DEADBEEF).mkv", "DEADBEEF", "Show - 01 (CAFEBABE).mkv", "CAFEBABE", 2)]
    // A "v" ending a word is not a version tag.
    [InlineData("[GroupA] Show Rev06.mkv", null, "[GroupA] Show Rev05.mkv", null, 6)]
    // A two-letter title is enough.
    [InlineData("[GroupA] XY - 05.mkv", null, "[GroupA] XY - 04.mkv", null, 5)]
    public void MatchesTheNextEpisode(string newName, string? newCrc, string previousName, string? previousCrc, int expected)
    {
        Assert.True(FileNameTemplate.IsNextEpisode(newName, newCrc, previousName, previousCrc, out var number));
        Assert.Equal(expected, number);
    }

    [Theory]
    // Same episode.
    [InlineData("[GroupA] Show A - S01E10.mkv", "[GroupA] Show A - S01E10.mkv")]
    // Going down.
    [InlineData("[GroupA] Show A - S01E09.mkv", "[GroupA] Show A - S01E10.mkv")]
    // A gap.
    [InlineData("[GroupA] Show A - S01E12.mkv", "[GroupA] Show A - S01E10.mkv")]
    // Version tag.
    [InlineData("[GroupA] Show E - S01E11v2.mkv", "[GroupA] Show E - S01E10.mkv")]
    [InlineData("[GroupA] Show E - S01E11v2.mkv", "[GroupA] Show E - S01E11.mkv")]
    // Half episode.
    [InlineData("[GroupB] Show - 10.5 [1080p HEVC].mkv", "[GroupB] Show - 10 [1080p HEVC].mkv")]
    [InlineData("[GroupB] Show - 11 [1080p HEVC].mkv", "[GroupB] Show - 10.5 [1080p HEVC].mkv")]
    // Season bump with the same episode number.
    [InlineData("[GroupB] Show S3 - 05 [1080p HEVC].mkv", "[GroupB] Show S2 - 05 [1080p HEVC].mkv")]
    [InlineData("[GroupA] Show - S03E05.mkv", "[GroupA] Show - S02E05.mkv")]
    // Season and episode both change.
    [InlineData("[GroupA] Show - S02E01.mkv", "[GroupA] Show - S01E12.mkv")]
    // Number inside brackets changes.
    [InlineData("[GroupB] Show - 05 [1081p HEVC].mkv", "[GroupB] Show - 05 [1080p HEVC].mkv")]
    // Two numbers change.
    [InlineData("[GroupB] Show - 06 [720p HEVC].mkv", "[GroupB] Show - 05 [1080p HEVC].mkv")]
    // Different group.
    [InlineData("[GroupB] Show - 06 [1080p HEVC].mkv", "[GroupA] Show - 05 [1080p HEVC].mkv")]
    // Different case.
    [InlineData("[GroupA] show A - S01E10.mkv", "[GroupA] Show A - S01E09.mkv")]
    // Extra space.
    [InlineData("[GroupA] Show A  - S01E10.mkv", "[GroupA] Show A - S01E09.mkv")]
    // Different extension.
    [InlineData("[GroupA] Show A - S01E10.mp4", "[GroupA] Show A - S01E09.mkv")]
    // Trailing "END" marker.
    [InlineData("[GroupB] Show - 12 END [1080p HEVC].mkv", "[GroupB] Show - 11 [1080p HEVC].mkv")]
    // A number after the episode is the last one, so the episode can't be told apart.
    [InlineData("Show - 05 - Part 2.mkv", "Show - 04 - Part 2.mkv")]
    // Scene-style names put numbers after the episode (1080p is bracket-free here, H264 too),
    // so the episode is not the last number and the rule refuses them.
    [InlineData("Show.S02E06.1080p.WEB.H264-GROUP.mkv", "Show.S02E05.1080p.WEB.H264-GROUP.mkv")]
    // A version bump is not an episode bump, written any way outside brackets.
    [InlineData("[GroupA] Show A - S01E11v2.mkv", "[GroupA] Show A - S01E11v1.mkv")]
    [InlineData("[GroupB] Show C - 11v3 [1080p HEVC].mkv", "[GroupB] Show C - 11v2 [1080p HEVC].mkv")]
    [InlineData("[GroupB] Show C - 11 v2 [1080p HEVC].mkv", "[GroupB] Show C - 11 v1 [1080p HEVC].mkv")]
    [InlineData("[GroupB] Show C - 11 V2 [1080p HEVC].mkv", "[GroupB] Show C - 11 V1 [1080p HEVC].mkv")]
    // ... or inside brackets.
    [InlineData("[GroupB] Show C - 11 [v2][1080p HEVC].mkv", "[GroupB] Show C - 11 [v1][1080p HEVC].mkv")]
    [InlineData("[GroupB] Show C - 11 (V2) [1080p HEVC].mkv", "[GroupB] Show C - 11 (V1) [1080p HEVC].mkv")]
    // Versioned episodes: the version, not the episode, is the last number.
    [InlineData("[GroupA] Show A - S01E11v2.mkv", "[GroupA] Show A - S01E10v2.mkv")]
    // No title before the episode, so two shows sharing the rest cannot be told apart.
    [InlineData("S01E05-Some Title [5E6F7A8B].mkv", "S01E04-Some Title [1A2B3C4D].mkv")]
    [InlineData("05 - Some Title.mkv", "04 - Some Title.mkv")]
    [InlineData("[GroupA] - 05.mkv", "[GroupA] - 04.mkv")]
    [InlineData("[GroupA] X - 05.mkv", "[GroupA] X - 04.mkv")]
    // No number at all.
    [InlineData("Show.mkv", "Show.mkv")]
    public void RejectsAnythingButAnEpisodeBump(string newName, string previousName)
    {
        Assert.False(FileNameTemplate.IsNextEpisode(newName, null, previousName, null, out _));
    }

    [Fact]
    public void ACrcTagThatIsNotTheFilesOwnCrcMustMatchLiterally()
    {
        // The new file's tag is not its CRC32, so the tags stay text and differ.
        Assert.False(FileNameTemplate.IsNextEpisode(
            "[GroupB] Show - 11 [1080p HEVC][1A2B3C4D].mkv", "FFFFFFFF",
            "[GroupB] Show - 10 [1080p HEVC][0F1E2D3C].mkv", "0F1E2D3C",
            out _));
    }

    [Fact]
    public void AnUnknownCrcLeavesTheTagAsText()
    {
        Assert.False(FileNameTemplate.IsNextEpisode(
            "[GroupB] Show - 11 [1080p HEVC][1A2B3C4D].mkv", null,
            "[GroupB] Show - 10 [1080p HEVC][0F1E2D3C].mkv", "0F1E2D3C",
            out _));
    }

    [Fact]
    public void AnEightDigitDateIsNotTakenForTheCrc()
    {
        // The date looks like hex but is not the file's CRC, so it must match.
        Assert.False(FileNameTemplate.IsNextEpisode(
            "Show - 02 [20261214][DEADBEEF].mkv", "DEADBEEF",
            "Show - 01 [20261207][CAFEBABE].mkv", "CAFEBABE",
            out _));
        Assert.True(FileNameTemplate.IsNextEpisode(
            "Show - 02 [20261207][DEADBEEF].mkv", "DEADBEEF",
            "Show - 01 [20261207][CAFEBABE].mkv", "CAFEBABE",
            out _));
    }

    [Fact]
    public void ACrcTagInOnlyOneNameIsADifference()
    {
        Assert.False(FileNameTemplate.IsNextEpisode(
            "[GroupB] Show - 11 [1080p HEVC][1A2B3C4D].mkv", "1A2B3C4D",
            "[GroupB] Show - 10 [1080p HEVC].mkv", "0F1E2D3C",
            out _));
    }

    [Fact]
    public void OverflowingNumbersAreRejected()
    {
        Assert.False(FileNameTemplate.IsNextEpisode(
            "Show - 99999999999999999999.mkv", null,
            "Show - 99999999999999999998.mkv", null,
            out _));
    }
}
