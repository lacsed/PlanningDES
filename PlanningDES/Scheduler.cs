using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using UltraDES;

namespace PlanningDES
{
    /// <summary>A snapshot of event clocks and the rules that start new clocks.</summary>
    public class Scheduler
    {
        private readonly SchedulerLayout _layout;
        private readonly float[] _clocks;
        private readonly float _nextUncontrollableTime;
        // Only needed for rules whose targets were omitted from the initial clocks.
        private readonly AddedClocks _added;
        private ClockView? _activeClocks;

        private Scheduler(SchedulerLayout layout, float[] clocks, AddedClocks added, float elapsedTime)
        {
            _layout = layout;
            _clocks = clocks;
            _added = added;
            ElapsedTime = elapsedTime;
            _nextUncontrollableTime = NextUncontrollableTime();
        }

        /// <summary>Creates a scheduler from initial clocks, start/end timing rules and elapsed time.</summary>
        public Scheduler(IEnumerable<(AbstractEvent key, float value)> scheduler, IEnumerable<(AbstractEvent start, AbstractEvent end, float dt)> timeTable, float elapsedTime = 0f)
        {
            var initial = scheduler.ToArray();
            _layout = new SchedulerLayout(initial, timeTable);
            _clocks = new float[_layout.Events.Length];
            for (var i = 0; i < initial.Length; i++) _clocks[i] = initial[i].value;
            _added = new AddedClocks([], new bool[_clocks.Length - initial.Length]);
            ElapsedTime = elapsedTime;
            _nextUncontrollableTime = NextUncontrollableTime();
        }

        /// <summary>Gets the total time elapsed before this snapshot.</summary>
        public float ElapsedTime { get; }

        /// <summary>Gets the current clock values, including positive infinity for inactive events.</summary>
        public IReadOnlyDictionary<AbstractEvent, float> ActiveClocks => _activeClocks ??= new ClockView(this);

        /// <summary>Gets a snapshot of the end events and nominal durations triggered by each start event.</summary>
        public IReadOnlyDictionary<AbstractEvent, (AbstractEvent end, float dt)[]> TimeTable =>
            _layout.CachedTimeTable;

        /// <summary>Gets the event's remaining time, or positive infinity if it is unknown or inactive.</summary>
        public float this[AbstractEvent e] => TryGetClock(e, out var time) ? time : float.PositiveInfinity;

        /// <summary>Looks up a clock, including inactive clocks. Unknown events return false and positive infinity.</summary>
        public bool TryGetClock(AbstractEvent e, out float remaining)
        {
            if (TryGetIndex(e, out var i))
            {
                remaining = _clocks[i];
                return true;
            }
            remaining = float.PositiveInfinity;
            return false;
        }

        private bool TryGetIndex(AbstractEvent e, out int i) => _layout.EventToIndex.TryGetValue(e, out i)
            && (i < _layout.InitialCount || _added.Present[i - _layout.InitialCount]);

        private int Count => _layout.InitialCount + _added.Order.Count;
        private int IndexAt(int position) => position < _layout.InitialCount ? position : _added.Order[position - _layout.InitialCount];

        /// <summary>Returns the same remaining time as the indexer.</summary>
        public float RemainingTime(AbstractEvent e) => this[e];

        private float NextUncontrollableTime()
        {
            var limit = float.PositiveInfinity;
            for (var position = 0; position < Count; position++)
            {
                var i = IndexAt(position);
                if (!_layout.IsControllable[i] && !float.IsInfinity(_clocks[i]))
                    limit = Math.Min(limit, _clocks[i]);
            }
            return limit;
        }

        /// <summary>Gets events scheduled no later than the earliest uncontrollable event.</summary>
        public ISet<AbstractEvent> Enabled
        {
            get
            {
                var enabled = new HashSet<AbstractEvent>();
                for (var position = 0; position < Count; position++)
                {
                    var i = IndexAt(position);
                    if (IsEnabledAt(i)) enabled.Add(_layout.Events[i]);
                }
                return enabled;
            }
        }

        /// <summary>Tests membership in <see cref="Enabled"/> without building the set.</summary>
        public bool IsEnabled(AbstractEvent e) => TryGetIndex(e, out var i) && IsEnabledAt(i);

        private bool IsEnabledAt(int i) => float.IsFinite(_clocks[i]) && _clocks[i] <= _nextUncontrollableTime;

        /// <summary>Hashes the event clocks independently of event order, timing rules and elapsed time.</summary>
        public int GetClockHash()
        {
            // Sum mixed pairs so different layout orders agree. Single.GetHashCode normalizes zeros and NaNs.
            var hash = 0u;
            for (var position = 0; position < Count; position++)
            {
                var i = IndexAt(position);
                var pair = _layout.EventSeeds[i] ^ (uint)_clocks[i].GetHashCode();
                pair = (pair ^ (pair >> 16)) * 0x85ebca6bu;
                hash += pair ^ (pair >> 13);
            }
            return (int)hash;
        }

        /// <summary>Compares event clocks exactly, ignoring timing rules and elapsed time.</summary>
        public bool ClocksEqual(Scheduler? other)
        {
            if (other is null || Count != other.Count) return false;
            if (ReferenceEquals(_layout, other._layout))
                return (ReferenceEquals(_added, other._added) || _added.Present.AsSpan().SequenceEqual(other._added.Present))
                    && _clocks.AsSpan().SequenceEqual(other._clocks);

            for (var position = 0; position < Count; position++)
            {
                var i = IndexAt(position);
                if (!other.TryGetClock(_layout.Events[i], out var time) || !_clocks[i].Equals(time))
                    return false;
            }
            return true;
        }

        /// <summary>Advances to the event and applies the same additive bias to each triggered duration.</summary>
        public Scheduler Update(AbstractEvent e, float bias = 0f) => Advance(e, bias, null, null);

        /// <summary>Advances to the event and independently samples each triggered duration, clamping it at zero.</summary>
        public Scheduler Update(AbstractEvent e, IDurationModel durationModel, Random rng)
        {
            ArgumentNullException.ThrowIfNull(durationModel);
            ArgumentNullException.ThrowIfNull(rng);
            return Advance(e, 0f, durationModel, rng);
        }

        private Scheduler Advance(AbstractEvent e, float bias, IDurationModel? model, Random? rng)
        {
            if (!TryGetIndex(e, out var index) || float.IsInfinity(_clocks[index]))
                throw new Exception($"Event {e} not allowed!");

            var time = _clocks[index];
            var clocks = new float[_clocks.Length];
            for (var i = 0; i < _layout.InitialCount; i++)
                clocks[i] = _clocks[i] > time ? _clocks[i] - time : 0f;
            foreach (var i in _added.Order)
                clocks[i] = _clocks[i] > time ? _clocks[i] - time : 0f;

            // Reset first: even a self-trigger must win over the reset.
            clocks[index] = e.IsControllable ? 0f : float.PositiveInfinity;
            var added = _added;
            foreach (var (endIdx, end, dt) in _layout.TransitionsByIndex[index])
            {
                var offset = endIdx - _layout.InitialCount;
                if (offset >= 0 && !added.Present[offset])
                {
                    if (ReferenceEquals(added, _added)) added = new([.. _added.Order], (bool[])_added.Present.Clone());
                    added.Order.Add(endIdx);
                    added.Present[offset] = true;
                }
                clocks[endIdx] = model is null ? dt + bias : Math.Max(0f, model.Sample(e, end, dt, rng!));
            }

            return new Scheduler(_layout, clocks, added, ElapsedTime + time);
        }

        // Copy on first insertion only. Order preserves dictionary enumeration; Present supports O(1) lookup.
        private sealed record AddedClocks(List<int> Order, bool[] Present);

        private sealed class SchedulerLayout
        {
            internal readonly int InitialCount;
            internal readonly AbstractEvent[] Events;
            internal readonly Dictionary<AbstractEvent, int> EventToIndex;
            internal readonly bool[] IsControllable;
            internal readonly uint[] EventSeeds;
            internal readonly (int endIdx, AbstractEvent end, float dt)[][] TransitionsByIndex;
            internal readonly IReadOnlyDictionary<AbstractEvent, (AbstractEvent end, float dt)[]> CachedTimeTable;

            internal SchedulerLayout((AbstractEvent key, float value)[] initial,
                IEnumerable<(AbstractEvent start, AbstractEvent end, float dt)> timeTable)
            {
                InitialCount = initial.Length;
                EventToIndex = new(InitialCount);
                foreach (var (key, _) in initial) EventToIndex.Add(key, EventToIndex.Count);

                var rules = timeTable.GroupBy(t => t.start)
                    .ToDictionary(g => g.Key, g => g.Select(t => (t.end, t.dt)).ToArray());
                CachedTimeTable = new TimeTableView(rules);
                foreach (var row in rules.Values)
                    foreach (var (end, _) in row)
                        EventToIndex.TryAdd(end, EventToIndex.Count);

                Events = EventToIndex.Keys.ToArray();
                IsControllable = new bool[Events.Length];
                EventSeeds = new uint[Events.Length];
                TransitionsByIndex = new (int, AbstractEvent, float)[Events.Length][];
                for (var i = 0; i < Events.Length; i++)
                {
                    IsControllable[i] = Events[i].IsControllable;
                    // Use stable aliases, not randomized string hash codes, for ordinary UltraDES events.
                    var seed = 2166136261u;
                    if (Events[i] is Event ev)
                        foreach (var c in ev.Alias) seed = (seed ^ c) * 16777619u;
                    EventSeeds[i] = seed;
                    TransitionsByIndex[i] = rules.TryGetValue(Events[i], out var row)
                        ? row.Select(t => (EventToIndex[t.end], t.end, t.dt)).ToArray()
                        : [];
                }
            }
        }

        private sealed class ClockView(Scheduler owner) : IReadOnlyDictionary<AbstractEvent, float>
        {
            public int Count => owner.Count;
            public IEnumerable<AbstractEvent> Keys => this.Select(pair => pair.Key);
            public IEnumerable<float> Values => this.Select(pair => pair.Value);
            public float this[AbstractEvent key] => owner.TryGetClock(key, out var time)
                ? time : throw new KeyNotFoundException();
            public bool ContainsKey(AbstractEvent key) => owner.TryGetIndex(key, out _);

            public bool TryGetValue(AbstractEvent key, out float value)
            {
                if (owner.TryGetClock(key, out value)) return true;
                value = default;
                return false;
            }

            public IEnumerator<KeyValuePair<AbstractEvent, float>> GetEnumerator()
            {
                for (var position = 0; position < Count; position++)
                {
                    var i = owner.IndexAt(position);
                    yield return new(owner._layout.Events[i], owner._clocks[i]);
                }
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        // The public API exposes mutable arrays. Copy just the requested row, never the entire table.
        private sealed class TimeTableView(Dictionary<AbstractEvent, (AbstractEvent end, float dt)[]> rules)
            : IReadOnlyDictionary<AbstractEvent, (AbstractEvent end, float dt)[]>
        {
            public int Count => rules.Count;
            public IEnumerable<AbstractEvent> Keys => rules.Keys;
            public IEnumerable<(AbstractEvent end, float dt)[]> Values => rules.Values.Select(row => row.ToArray());
            public (AbstractEvent end, float dt)[] this[AbstractEvent key] => rules[key].ToArray();
            public bool ContainsKey(AbstractEvent key) => rules.ContainsKey(key);

            public bool TryGetValue(AbstractEvent key, [MaybeNullWhen(false)] out (AbstractEvent end, float dt)[] value)
            {
                if (rules.TryGetValue(key, out var row))
                {
                    value = row.ToArray();
                    return true;
                }
                value = null;
                return false;
            }

            public IEnumerator<KeyValuePair<AbstractEvent, (AbstractEvent end, float dt)[]>> GetEnumerator()
            {
                foreach (var (key, row) in rules) yield return new(key, row.ToArray());
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}
