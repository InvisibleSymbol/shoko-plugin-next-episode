# Shoko Next Episode Matcher

A [Shoko Server](https://github.com/ShokoAnime/ShokoServer) 6.0 release provider. When AniDB does not know a file yet, it links the file to the episode after the one its previous file is linked to, but only if the two file names are identical apart from the episode number and each file's CRC tag.

AniDB stays first. The release this plugin saves has no source and no languages, so Shoko counts it as incomplete and keeps asking AniDB about the file (after 6h, 24h, 72h, 7d, 90d). Once AniDB has it, AniDB's release replaces this one.

## Matching rules

| Rule | Detail |
|---|---|
| Names compared | Original name at import (`EarliestKnownName`), else the current file name |
| Allowed difference 1 | Exactly one number, exactly one higher than in the previous file |
| Allowed difference 2 | `[XXXXXXXX]` / `(XXXXXXXX)` tags equal to that file's own CRC32 |
| Episode position | The differing number must be the last number outside brackets, so `S2 - 05` → `S3 - 05` is not an episode bump |
| Everything else | Must match character for character (case, spaces, group, resolution, extension) |
| Previous file | Must be linked to exactly one regular AniDB episode, at 100% |
| Several previous files | Allowed only if all are linked to the same episode |
| Target | Same AniDB anime, AniDB episode number + 1; refreshed from AniDB once if missing |
| Never matched | `v2`, `.5`, `END`, gaps, season changes, specials, multi-episode files |

| New file | Previous file | Result |
|---|---|---|
| `[GroupA] Show A - S01E10.mkv` | `[GroupA] Show A - S01E09.mkv` → E9 | E10 |
| `[GroupB] Show C S2 - 11 [1080p HEVC][1A2B3C4D].mkv` | `… - 10 [1080p HEVC][<own crc>].mkv` → E10 | E11 |
| `[GroupB] Show F Part II S2 - 23 […]` | `… - 22 […]` → E9 | E10 |
| `[GroupA] Show E - S01E11v2.mkv` | `… S01E10.mkv` | no match |

## Lookup

| Step | What happens | Cost |
|---|---|---|
| First lookup | Builds an in-memory index of every video's current name, original name (`EarliestKnownName`) and CRC32 | One DB query per video, once |
| Every lookup | Indexes videos with an ID above the highest indexed one (new imports) | In-memory, plus one DB query per new video |
| Match | Compares the new file's current name, then its original name, against the index | In-memory |
| Verify | Each matched video must still exist, still carry the matched name (current first, original as fallback) and have the same CRC32; links are read live | A few cached reads |
| Stale match | Full rebuild of the index, then one more try | As the first lookup |

## Build and test

Needs the .NET 10 SDK, or the SDK container:

```bash
podman run --rm -v "$PWD":/src:Z -w /src mcr.microsoft.com/dotnet/sdk:10.0 dotnet test Shoko.Plugin.NextEpisode.slnx
```

```bash
podman run --rm -v "$PWD":/src:Z -w /src mcr.microsoft.com/dotnet/sdk:10.0 dotnet build source/Shoko.Plugin.NextEpisode/Shoko.Plugin.NextEpisode.csproj -c Release
```

## Install

1. Copy the contents of `source/Shoko.Plugin.NextEpisode/bin/Release/net10.0/` into a folder of its own in Shoko's `plugins` folder.
2. Restart Shoko.
3. In the Web UI, enable the **Next Episode** release provider and keep it after AniDB.
