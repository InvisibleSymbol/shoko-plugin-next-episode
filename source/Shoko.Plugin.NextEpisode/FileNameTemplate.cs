using System.Globalization;
using System.Text.RegularExpressions;

namespace Shoko.Plugin.NextEpisode;

/// <summary>
///   Compares two file names under the strict rule: they must be identical,
///   character for character, except for one number (the episode) and the CRC
///   tag of each file.
/// </summary>
/// <remarks>
///   A CRC tag is an 8-digit hex value in square brackets or parentheses that
///   equals the CRC32 of the file whose name it is in. A tag that does not
///   equal its own file's CRC32, or a file without a known CRC32, leaves the
///   tag as plain text, which then has to match exactly like the rest.
/// </remarks>
public static partial class FileNameTemplate
{
    // Stands in for a verified CRC tag. Contains no digits, so it can never
    // be taken for a number.
    private const string CrcPlaceholder = "\u0000crc\u0000";

    [GeneratedRegex(@"(?<open>[\[\(])(?<crc>[0-9A-Fa-f]{8})(?<close>[\]\)])", RegexOptions.CultureInvariant)]
    private static partial Regex CrcTagRegex();

    [GeneratedRegex(@"([0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex NumberRegex();

    /// <summary>
    ///   Splits a file name into alternating text and number parts, with every
    ///   tag equal to <paramref name="crc32"/> replaced by a placeholder. Even
    ///   indexes are text, odd indexes are numbers.
    /// </summary>
    internal static string[] Split(string fileName, string? crc32)
    {
        var normalized = fileName;
        if (crc32 is { Length: 8 })
            normalized = CrcTagRegex().Replace(fileName, match =>
                string.Equals(match.Groups["crc"].Value, crc32, StringComparison.OrdinalIgnoreCase)
                    ? match.Groups["open"].Value + CrcPlaceholder + match.Groups["close"].Value
                    : match.Value
            );

        return NumberRegex().Split(normalized);
    }

    /// <summary>
    ///   Checks whether <paramref name="newName"/> is the episode right after
    ///   <paramref name="previousName"/>: everything identical except one
    ///   number, which is exactly one higher, and the files' own CRC tags.
    /// </summary>
    /// <param name="newName">File name of the file to match.</param>
    /// <param name="newCrc32">CRC32 of the file to match, if known.</param>
    /// <param name="previousName">File name of the already linked file.</param>
    /// <param name="previousCrc32">CRC32 of the already linked file, if known.</param>
    /// <param name="newNumber">The episode number in the new name.</param>
    /// <returns><c>true</c> if the names follow on from each other.</returns>
    public static bool IsNextEpisode(string newName, string? newCrc32, string previousName, string? previousCrc32, out int newNumber)
        => IsNextEpisode(Split(newName, newCrc32), Split(previousName, previousCrc32), out newNumber);

    /// <summary>
    ///   Same as the string overload, on names already split by
    ///   <see cref="Split"/>.
    /// </summary>
    internal static bool IsNextEpisode(string[] next, string[] previous, out int newNumber)
    {
        newNumber = 0;
        if (next.Length != previous.Length)
            return false;

        var differingIndex = -1;
        for (var i = 0; i < next.Length; i++)
        {
            if (string.Equals(next[i], previous[i], StringComparison.Ordinal))
                continue;

            // Text has to match exactly.
            if (i % 2 == 0)
                return false;

            // Only one number may differ.
            if (differingIndex != -1)
                return false;

            differingIndex = i;
        }

        if (differingIndex == -1)
            return false;

        // The episode is the last number outside brackets. Without this, a
        // season bump ("S2 - 05" to "S3 - 05") would pass as the next episode.
        if (differingIndex != LastUnbracketedNumberIndex(next))
            return false;

        // A version tag ("11v2" to "11v3", "11 v1" to "11 v2") is not an episode.
        if (IsVersionNumber(next, differingIndex))
            return false;

        // Without a title before the episode ("S01E05-Some Title"), two shows
        // that share the rest of the name cannot be told apart.
        if (!HasTitleBefore(next, differingIndex))
            return false;

        if (!int.TryParse(next[differingIndex], NumberStyles.None, CultureInfo.InvariantCulture, out var nextValue) ||
            !int.TryParse(previous[differingIndex], NumberStyles.None, CultureInfo.InvariantCulture, out var previousValue))
            return false;

        if (nextValue != previousValue + 1)
            return false;

        newNumber = nextValue;
        return true;
    }

    /// <summary>
    ///   Whether the number at <paramref name="index"/> is a version: right
    ///   after a <c>v</c> or <c>V</c> that is not the end of a word ("11v2",
    ///   "11 v2", but not "Rev2").
    /// </summary>
    internal static bool IsVersionNumber(string[] parts, int index)
    {
        var before = parts[index - 1].TrimEnd(' ');
        if (before.Length == 0 || before[^1] is not ('v' or 'V'))
            return false;

        // Directly after the previous number ("11v2"), or after a non-letter.
        return before.Length == 1 || !char.IsLetter(before[^2]);
    }

    /// <summary>
    ///   Whether some title text, two or more letters in a row outside
    ///   brackets, comes before the number at <paramref name="index"/>.
    /// </summary>
    internal static bool HasTitleBefore(string[] parts, int index)
    {
        var depth = 0;
        var run = 0;
        for (var i = 0; i < index; i += 2)
        {
            // Numbers in between break a run of letters.
            run = 0;
            foreach (var character in parts[i])
            {
                if (character is '[' or '(')
                {
                    depth++;
                    run = 0;
                }
                else if (character is ']' or ')')
                {
                    if (depth > 0)
                        depth--;
                    run = 0;
                }
                else if (depth == 0 && char.IsLetter(character))
                {
                    if (++run >= 2)
                        return true;
                }
                else
                {
                    run = 0;
                }
            }
        }

        return false;
    }

    /// <summary>
    ///   Index, in the parts from <see cref="Split"/>, of the last number that
    ///   is not inside square brackets or parentheses, or -1 if there is none.
    /// </summary>
    internal static int LastUnbracketedNumberIndex(string[] parts)
    {
        var depth = 0;
        var last = -1;
        for (var i = 0; i < parts.Length; i++)
        {
            if (i % 2 == 1)
            {
                if (depth == 0)
                    last = i;
                continue;
            }

            foreach (var character in parts[i])
            {
                if (character is '[' or '(')
                    depth++;
                else if (character is ']' or ')' && depth > 0)
                    depth--;
            }
        }

        return last;
    }
}
