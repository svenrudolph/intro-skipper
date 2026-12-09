// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IntroSkipper.Riven;

/// <summary>
/// Persists the Riven path's state: per-episode results, season references and pending
/// fingerprints, in one small JSON file next to the plugin databases. Kept apart from the plugin's
/// SQLite databases so the fork needs no migration that could collide with upstream's.
/// </summary>
/// <remarks>Thread-safe. Every change is written at once, through a temp file and a rename.</remarks>
internal sealed class RivenStateStore
{
    /// <summary>
    /// File name of the state file in the plugin data directory.
    /// </summary>
    internal const string FileName = "introskipper-riven.json";

    // Pending fingerprints kept per season; a season gets its reference from the first pair.
    private const int MaximumPendingPerSeason = 4;

    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly Lock _lock = new();
    private readonly string? _path;
    private State _state;

    /// <summary>
    /// Initializes a new instance of the <see cref="RivenStateStore"/> class.
    /// </summary>
    /// <param name="path">The state file, or <see langword="null"/> to keep state in memory only.</param>
    internal RivenStateStore(string? path)
    {
        _path = path;
        _state = Load(path);
    }

    /// <summary>
    /// Gets an episode's recorded result.
    /// </summary>
    /// <param name="episodeId">The episode.</param>
    /// <returns>The record, or <see langword="null"/>.</returns>
    internal RivenEpisodeRecord? GetEpisode(Guid episodeId)
    {
        lock (_lock)
        {
            return _state.Episodes.GetValueOrDefault(episodeId);
        }
    }

    /// <summary>
    /// Gets every episode with a recorded intro.
    /// </summary>
    /// <returns>The episode ids.</returns>
    internal IReadOnlyList<Guid> EpisodesWithIntro()
    {
        lock (_lock)
        {
            return [.. _state.Episodes.Where(pair => pair.Value.Outcome == RivenOutcomes.Intro).Select(pair => pair.Key)];
        }
    }

    /// <summary>
    /// Records an episode's result. A pending fingerprint of the episode stays: the episodes
    /// behind a provisional reference keep theirs until the reference is confirmed.
    /// </summary>
    /// <param name="episodeId">The episode.</param>
    /// <param name="record">The result.</param>
    internal void SetEpisode(Guid episodeId, RivenEpisodeRecord record)
    {
        lock (_lock)
        {
            _state.Episodes[episodeId] = record;
            Save();
        }
    }

    /// <summary>
    /// Forgets an episode's result, so its next trigger analyzes it again.
    /// </summary>
    /// <param name="episodeId">The episode.</param>
    internal void RemoveEpisode(Guid episodeId)
    {
        lock (_lock)
        {
            if (_state.Episodes.Remove(episodeId))
            {
                Save();
            }
        }
    }

    /// <summary>
    /// Gets a season's theme fingerprint.
    /// </summary>
    /// <param name="seasonId">The season.</param>
    /// <returns>The points, or <see langword="null"/> when the season has no reference.</returns>
    internal (uint[] Points, Guid SourceEpisodeId, bool Provisional)? GetReference(Guid seasonId)
    {
        lock (_lock)
        {
            return _state.References.TryGetValue(seasonId, out var reference)
                ? (Decode(reference.Points), reference.SourceEpisodeId, reference.Provisional)
                : null;
        }
    }

    /// <summary>
    /// Stores a season's theme fingerprint, replacing an older one.
    /// </summary>
    /// <param name="seasonId">The season.</param>
    /// <param name="sourceEpisodeId">The episode it was cut from.</param>
    /// <param name="points">The theme's points.</param>
    /// <param name="utcNow">The current time.</param>
    /// <param name="provisional">Whether the reference comes from only two episodes and may still be replaced.</param>
    internal void SetReference(Guid seasonId, Guid sourceEpisodeId, ReadOnlySpan<uint> points, DateTime utcNow, bool provisional = false)
    {
        lock (_lock)
        {
            _state.References[seasonId] = new RivenSeasonReference { SourceEpisodeId = sourceEpisodeId, Points = Encode(points), CreatedUtc = utcNow, Provisional = provisional };
            Save();
        }
    }

    /// <summary>
    /// Forgets a season's theme fingerprint.
    /// </summary>
    /// <param name="seasonId">The season.</param>
    internal void RemoveReference(Guid seasonId)
    {
        lock (_lock)
        {
            if (_state.References.Remove(seasonId))
            {
                Save();
            }
        }
    }

    /// <summary>
    /// Gets the pending fingerprints of a season, newest last.
    /// </summary>
    /// <param name="seasonId">The season.</param>
    /// <returns>The pending entries with their decoded points.</returns>
    internal IReadOnlyList<(RivenPendingFingerprint Entry, uint[] Points)> GetPending(Guid seasonId)
    {
        lock (_lock)
        {
            return _state.Pending.TryGetValue(seasonId, out var pending)
                ? [.. pending.Select(entry => (entry, Decode(entry.Points)))]
                : [];
        }
    }

    /// <summary>
    /// Keeps an episode's fingerprint until a second episode of its season arrives. The oldest
    /// entries are dropped past a small cap.
    /// </summary>
    /// <param name="seasonId">The season.</param>
    /// <param name="episodeId">The episode.</param>
    /// <param name="identity">The identity it was read under.</param>
    /// <param name="duration">The probed duration.</param>
    /// <param name="points">The fingerprint.</param>
    /// <param name="utcNow">The current time.</param>
    internal void AddPending(Guid seasonId, Guid episodeId, string identity, double duration, ReadOnlySpan<uint> points, DateTime utcNow)
    {
        lock (_lock)
        {
            if (!_state.Pending.TryGetValue(seasonId, out var pending))
            {
                pending = [];
                _state.Pending[seasonId] = pending;
            }

            pending.RemoveAll(entry => entry.EpisodeId == episodeId);
            pending.Add(new RivenPendingFingerprint { EpisodeId = episodeId, Identity = identity, Duration = duration, Points = Encode(points), CreatedUtc = utcNow });
            if (pending.Count > MaximumPendingPerSeason)
            {
                pending.RemoveRange(0, pending.Count - MaximumPendingPerSeason);
            }

            Save();
        }
    }

    /// <summary>
    /// Drops every pending fingerprint of a season.
    /// </summary>
    /// <param name="seasonId">The season.</param>
    internal void ClearPending(Guid seasonId)
    {
        lock (_lock)
        {
            if (_state.Pending.Remove(seasonId))
            {
                Save();
            }
        }
    }

    /// <summary>
    /// Encodes fingerprint points as little-endian base64.
    /// </summary>
    /// <param name="points">The points.</param>
    /// <returns>The encoded points.</returns>
    internal static string Encode(ReadOnlySpan<uint> points) => Convert.ToBase64String(MemoryMarshal.AsBytes(points));

    /// <summary>
    /// Decodes points written by <see cref="Encode"/>.
    /// </summary>
    /// <param name="encoded">The encoded points.</param>
    /// <returns>The points.</returns>
    internal static uint[] Decode(string encoded) => MemoryMarshal.Cast<byte, uint>(Convert.FromBase64String(encoded)).ToArray();

    private static State Load(string? path)
    {
        if (path is null || !File.Exists(path))
        {
            return new State();
        }

        try
        {
            return JsonSerializer.Deserialize<State>(File.ReadAllText(path), _jsonOptions) ?? new State();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A damaged state file costs a re-analysis of the episodes it held, nothing more.
            return new State();
        }
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_state, _jsonOptions));
        File.Move(temp, _path, overwrite: true);
    }

    private sealed class State
    {
        public Dictionary<Guid, RivenEpisodeRecord> Episodes { get; set; } = [];

        public Dictionary<Guid, RivenSeasonReference> References { get; set; } = [];

        public Dictionary<Guid, List<RivenPendingFingerprint>> Pending { get; set; } = [];
    }
}
