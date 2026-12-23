// Copyright 2026 Julien Bombled
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.Text.Json.Serialization;
using Winsight.Core.Models;

namespace Winsight.Mcp;

/// <summary>Bounded, expiring observations. Reservation prevents concurrent or repeated dispatch.</summary>
public sealed class SceneStore
{
    private const int Capacity = 16;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private Entry? _latest;

    public SceneStore(SceneServices services, TimeProvider? clock = null)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        _clock = clock ?? TimeProvider.System;
    }

    public SceneStore(TimeProvider? clock = null)
        : this(SceneServices.Default, clock)
    {
    }

    public SceneServices Services { get; }

    public sealed record Entry(string Id, int ProcessId, long ProcessStart, string? Title,
        DateTimeOffset Expires, SceneCapture Capture, int? CdpPort = null, string? CdpTarget = null,
        [property: JsonIgnore] SceneCaptureFilter? Filter = null,
        [property: JsonIgnore] IReadOnlySet<string>? UnfilteredElementKeys = null,
        [property: JsonIgnore] SceneCapture? LooseBaseline = null,
        // Why the unfiltered keys above do not name every element.
        [property: JsonIgnore] SceneGaps? UnfilteredKeyGaps = null,
        // The strict side of a baseline read again: a page of its own, not a part of the loose one.
        [property: JsonIgnore] SceneCapture? StrictBaseline = null,
        // The page size of the observation a located one was made from.
        [property: JsonIgnore] int? ComparisonMaximum = null)
    {
        [JsonIgnore]
        public SceneCaptureFilter EffectiveFilter => Filter ?? new SceneCaptureFilter(WindowTitle: Title);
    }

    public Entry Add(int pid, long processStart, string? title, SceneCapture capture,
        int? cdpPort = null, string? cdpTarget = null,
        SceneCaptureFilter? filter = null, IReadOnlySet<string>? unfilteredElementKeys = null,
        SceneCapture? looseBaseline = null, SceneGaps? unfilteredKeyGaps = null, bool latest = true,
        int? comparisonMaximum = null)
    {
        lock (_gate)
        {
            foreach (string expired in _entries.Where(p => p.Value.Expires <= _clock.GetUtcNow()).Select(p => p.Key).ToArray()) _entries.Remove(expired);
            while (_entries.Count >= Capacity) _entries.Remove(_entries.MinBy(p => p.Value.Expires).Key);
            Entry entry = new(
                Guid.NewGuid().ToString("N"),
                pid,
                processStart,
                title,
                _clock.GetUtcNow().AddMinutes(2),
                capture,
                cdpPort,
                cdpTarget,
                filter ?? new SceneCaptureFilter(WindowTitle: title),
                unfilteredElementKeys,
                looseBaseline,
                unfilteredKeyGaps,
                ComparisonMaximum: comparisonMaximum);
            _entries.Add(entry.Id, entry);
            // A partial scene is not the latest observation, and the one before it is out of date.
            _latest = latest ? entry : null;
            return entry;
        }
    }

    public Entry? Latest()
    {
        lock (_gate) return _latest is not null && _latest.Expires > _clock.GetUtcNow() && _entries.ContainsKey(_latest.Id) ? _latest : null;
    }

    public Entry? Get(string id)
    {
        lock (_gate) return _entries.TryGetValue(id, out Entry? entry) && entry.Expires > _clock.GetUtcNow() ? entry : null;
    }

    public bool Consume(string id)
    {
        lock (_gate)
        {
            bool valid = _entries.TryGetValue(id, out Entry? entry) && entry.Expires > _clock.GetUtcNow();
            _entries.Remove(id);
            return valid;
        }
    }
}
