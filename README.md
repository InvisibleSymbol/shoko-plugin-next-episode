# Shoko Next Episode Matcher

A [Shoko Server](https://github.com/ShokoAnime/ShokoServer) 6.0 release provider. When AniDB does not know a file yet, it links the file to the episode after the one its previous file is linked to, but only if the two file names are identical apart from the episode number and each file's CRC tag.

AniDB stays first. The release this plugin saves has no source and no languages, so Shoko counts it as incomplete and keeps asking AniDB about the file (after 6h, 24h, 72h, 7d, 90d). Once AniDB has it, AniDB's release replaces this one.

## Matching rules

| Rule | Detail |
|---|---|
| Names compared | Current file name first, original name at import (`EarliestKnownName`) as fallback |
| Allowed difference 1 | Exactly one number, exactly one higher than in the previous file |
| Allowed difference 2 | `[XXXXXXXX]` / `(XXXXXXXX)` tags equal to that file's own CRC32 |
| Episode position | The differing number must be the last number outside brackets, so `S2 - 05` → `S3 - 05` is not an episode bump |
| Version tags | A number right after a `v`/`V` that is not the end of a word (`11v2`, `11 v2`) is a version, never the episode |
| Title | Two or more letters in a row outside brackets must come before the episode, so a name like `S01E05-Some Title` (no show title) never matches |
| Everything else | Must match character for character (case, spaces, group, resolution, extension) |
| Previous file | Must be linked to exactly one regular AniDB episode, at 100% |
| Several previous files | Allowed only if all are linked to the same episode |
| Target | Same AniDB anime, AniDB episode number + 1; refreshed from AniDB once if missing |
| Never matched | `v2`, `.5`, `END`, gaps, season changes, specials, multi-episode files, scene-style names with numbers after the episode (`S02E06.1080p.WEB.H264`) |

| New file | Previous file | Result |
|---|---|---|
| `[GroupA] Show A - S01E10.mkv` | `[GroupA] Show A - S01E09.mkv` → E9 | E10 |
| `[GroupB] Show C S2 - 11 [1080p HEVC][1A2B3C4D].mkv` | `… - 10 [1080p HEVC][<own crc>].mkv` → E10 | E11 |
| `[GroupB] Show F Part II S2 - 23 […]` | `… - 22 […]` → E9 | E10 |
| `[GroupA] Show E - S01E11v2.mkv` | `… S01E10.mkv` | no match |
| `[GroupB] Show C - 11v3 […]` | `… - 11v2 […]` → E11 | no match |

## Simulation on a real library

`simulation/` runs the real provider leave-one-out over a library export: each linked file is treated as new, and the provider's pick is compared with the file's actual link. The export holds real file names and never goes into this repository.

```bash
podman run --rm -v "$PWD":/src:Z -v /path/to/export:/data:Z -w /src/simulation mcr.microsoft.com/dotnet/sdk:10.0 dotnet run -c Release -- /data/library.json /data/report.tsv
```

Export shape: `{ "files": [{ "id", "size", "name", "crc", "links": [{ "aid", "eid", "pct" }] }], "anime": { "<aid>": [{ "id", "type", "num" }] } }`, from Shoko's `/api/v3/File?include=XRefs` and `/api/v3/Series/AniDB/{aid}/Episode`.

Result on one real library, version 1.0.1:

| Outcome | Share of picks |
|---|---|
| Correct | 99.8% |
| Wrong because the previous file was itself linked wrong | ~0.1% |
| Wrong because the group numbers differently from AniDB (recaps AniDB counts as specials, double episodes, compilations) | ~0.1% |

The guards added in 1.0.1 (version tags, missing title) removed every wrong pick the plugin itself caused, without losing a correct one. In practice the plugin only acts on files AniDB does not know yet, and AniDB's release replaces its pick once AniDB has the file.

## Lookup

| Step | What happens | Cost |
|---|---|---|
| First lookup | Builds an in-memory index of every video's current name, original name (`EarliestKnownName`) and CRC32 | One DB query per video, once |
| Every lookup | Indexes videos with an ID above the highest indexed one (new imports) | In-memory, plus one DB query per new video |
| Match | Compares the new file's current name, then its original name, against the index | In-memory |
| Verify | Each matched video must still exist, still carry the matched name (current first, original as fallback) and have the same CRC32; links are read live | A few cached reads |
| Stale match | Full rebuild of the index, then one more try | As the first lookup |

## Performance

Synthetic library of 15,000 videos (600 shows × 25 episodes, four naming styles, 10% renamed after import), BenchmarkDotNet short job, .NET 10 SDK container:

| Benchmark | Mean | Allocated |
|---|---|---|
| Split one name | 0.50 µs | 1.7 KiB |
| Compare two split names, match | 33 ns | 0 |
| Compare, same part count, mismatch | 7.7 ns | 0 |
| Compare, different part count | 0.4 ns | 0 |
| Scan the whole index once | 200 µs | 0.4 KiB |
| Warm lookup, miss | 172 µs | 1.7 KiB |
| Warm lookup, hit (includes Moq-mocked links and anime) | 234 µs | 23 KiB |
| Build the index (first lookup) | 26 ms | 26 MiB transient, ~7 MiB retained |

In Shoko the build also reads every video's original name from the database, once. `PerformanceTests` asserts the same shape with loose budgets: one build, no original-name reads for library videos on warm lookups, incremental indexing of new imports.

```bash
podman run --rm -v "$PWD":/src:Z -w /src/benchmarks mcr.microsoft.com/dotnet/sdk:10.0 dotnet run -c Release -- --filter "*" --job short
```

## Build and test

Needs the .NET 10 SDK, or the SDK container:

```bash
podman run --rm -v "$PWD":/src:Z -w /src mcr.microsoft.com/dotnet/sdk:10.0 dotnet test Shoko.Plugin.NextEpisode.slnx
```

```bash
podman run --rm -v "$PWD":/src:Z -w /src mcr.microsoft.com/dotnet/sdk:10.0 dotnet build source/Shoko.Plugin.NextEpisode/Shoko.Plugin.NextEpisode.csproj -c Release
```

## Install

1. In the Shoko Web UI, open **Settings → Plugin Management → Repositories → Add Repository** and add:

   ```
   https://raw.githubusercontent.com/InvisibleSymbol/shoko-plugin-next-episode/metadata/manifest.json
   ```

2. Under **Browse**, install **Next Episode Matcher** and restart Shoko.
3. Under **Settings → Hashing & Release**, enable the **Next Episode** release provider and keep it after AniDB.

## Releasing

1. Set `<Version>` in `Directory.Build.props`.
2. Publish a GitHub release tagged `v<version>`. The release workflow builds and tests it, attaches the zip and adds the release to `manifest.json` on the `metadata` branch.
