using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UltraDES;

namespace PlanningDES
{
    /// <summary>A snapshot of the number of times each event may still fire.</summary>
    public class Restriction
    {
        private readonly RestrictionLayout _layout;
        private readonly uint[] _counts;
        // Keep the wide total so overflow is reported only when TotalRemaining is read.
        private readonly ulong _total;
        private CountView? _view;

        private Restriction(RestrictionLayout layout, uint[] counts, ulong total)
        {
            _layout = layout;
            _counts = counts;
            _total = total;
        }

        /// <summary>Gets the remaining counts, including exhausted events.</summary>
        public IReadOnlyDictionary<AbstractEvent, uint> Counts => _view ??= new CountView(this);

        /// <summary>Copies a dictionary of remaining event counts.</summary>
        public Restriction(Dictionary<AbstractEvent, uint> restriction)
            : this(restriction.Select(pair => (pair.Key, pair.Value)))
        {
        }

        /// <summary>Creates a restriction from event/count pairs.</summary>
        public Restriction(IEnumerable<(AbstractEvent key, uint value)> restriction)
        {
            var initial = restriction.ToArray();
            _layout = new RestrictionLayout(initial);
            _counts = new uint[initial.Length];
            for (var i = 0; i < initial.Length; i++)
            {
                _counts[i] = initial[i].value;
                _total += _counts[i];
            }
        }

        /// <summary>Counts event occurrences, optionally ignoring uncontrollable events.</summary>
        public Restriction(IEnumerable<AbstractEvent> sequence, bool onlyControllable = false)
            : this((onlyControllable ? sequence.Where(s => s.IsControllable) : sequence)
                .GroupBy(s => s).Select(g => (g.Key, (uint)g.Count())))
        {
        }

        /// <summary>Gets the events with a positive remaining count.</summary>
        public ISet<AbstractEvent> Enabled
        {
            get
            {
                var enabled = new HashSet<AbstractEvent>();
                for (var i = 0; i < _counts.Length; i++)
                    if (_counts[i] > 0) enabled.Add(_layout.Events[i]);
                return enabled;
            }
        }

        /// <summary>Gets an event's count, or zero for an absent event.</summary>
        public uint this[AbstractEvent e] => _layout.EventToIndex.TryGetValue(e, out var i) ? _counts[i] : 0;

        /// <summary>Gets whether all counts are zero.</summary>
        public bool IsEmpty => _total == 0;

        /// <summary>Gets the sum of all counts, throwing on unsigned overflow.</summary>
        public uint TotalRemaining => checked((uint)_total);

        /// <summary>Returns whether the event has at least one remaining occurrence.</summary>
        public bool CanFire(AbstractEvent e) => this[e] > 0;

        /// <summary>Returns a new restriction after consuming one occurrence of the event.</summary>
        public Restriction Update(AbstractEvent e)
        {
            if (!_layout.EventToIndex.TryGetValue(e, out var i) || _counts[i] == 0)
                throw new Exception($"Event {e} not allowed");
            var counts = (uint[])_counts.Clone();
            counts[i]--;
            return new Restriction(_layout, counts, _total - 1);
        }

        /// <summary>Hashes event/count pairs independently of declaration order.</summary>
        public int GetRestrictionHash()
        {
            var hash = 0u;
            for (var i = 0; i < _counts.Length; i++)
            {
                var pair = _layout.EventSeeds[i] ^ _counts[i];
                pair = (pair ^ (pair >> 16)) * 0x85ebca6bu;
                hash += pair ^ (pair >> 13);
            }
            return (int)hash;
        }

        /// <summary>Compares the counts for the same set of events, including exhausted events.</summary>
        public bool CountsEqual(Restriction? other)
        {
            if (other is null || _total != other._total || _counts.Length != other._counts.Length) return false;
            if (ReferenceEquals(_layout, other._layout)) return _counts.AsSpan().SequenceEqual(other._counts);
            for (var i = 0; i < _counts.Length; i++)
                if (!other._layout.EventToIndex.TryGetValue(_layout.Events[i], out var j) || _counts[i] != other._counts[j])
                    return false;
            return true;
        }

        /// <summary>Adds counts for the union of events without modifying either input.</summary>
        public Restriction Combine(Restriction other)
        {
            ArgumentNullException.ThrowIfNull(other);
            return new Restriction(Counts.Keys.Union(other.Counts.Keys).Select(e => (e, checked(this[e] + other[e]))));
        }

        /// <summary>Returns a new restriction with every count multiplied by the given factor.</summary>
        public Restriction Scale(uint factor)
        {
            var counts = new uint[_counts.Length];
            for (var i = 0; i < counts.Length; i++) counts[i] = checked(_counts[i] * factor);
            return new Restriction(_layout, counts, _total * factor);
        }

        private sealed class RestrictionLayout
        {
            internal readonly AbstractEvent[] Events;
            internal readonly Dictionary<AbstractEvent, int> EventToIndex;
            internal readonly uint[] EventSeeds;

            internal RestrictionLayout((AbstractEvent key, uint value)[] initial)
            {
                Events = new AbstractEvent[initial.Length];
                EventToIndex = new(initial.Length);
                EventSeeds = new uint[initial.Length];
                for (var i = 0; i < initial.Length; i++)
                {
                    Events[i] = initial[i].key;
                    EventToIndex.Add(Events[i], i);
                    var seed = 2166136261u;
                    if (Events[i] is Event ev)
                        foreach (var c in ev.Alias) seed = (seed ^ c) * 16777619u;
                    EventSeeds[i] = seed;
                }
            }
        }

        private sealed class CountView(Restriction owner) : IReadOnlyDictionary<AbstractEvent, uint>, IDictionary<AbstractEvent, uint>, IDictionary
        {
            public int Count => owner._counts.Length;
            public bool IsReadOnly => true;
            public IEnumerable<AbstractEvent> Keys => owner._layout.EventToIndex.Keys;
            public IEnumerable<uint> Values => owner._counts;
            ICollection<AbstractEvent> IDictionary<AbstractEvent, uint>.Keys => owner._layout.EventToIndex.Keys;
            ICollection<uint> IDictionary<AbstractEvent, uint>.Values => owner._counts;
            public uint this[AbstractEvent key] => owner._counts[owner._layout.EventToIndex[key]];
            uint IDictionary<AbstractEvent, uint>.this[AbstractEvent key]
            {
                get => this[key];
                set => throw new NotSupportedException("Restriction counts are read-only.");
            }
            public bool ContainsKey(AbstractEvent key) => owner._layout.EventToIndex.ContainsKey(key);

            public bool TryGetValue(AbstractEvent key, out uint value)
            {
                var found = owner._layout.EventToIndex.TryGetValue(key, out var i);
                value = found ? owner._counts[i] : 0;
                return found;
            }

            public bool Contains(KeyValuePair<AbstractEvent, uint> item) =>
                TryGetValue(item.Key, out var value) && value == item.Value;

            public void CopyTo(KeyValuePair<AbstractEvent, uint>[] array, int arrayIndex)
            {
                ArgumentNullException.ThrowIfNull(array);
                for (var i = 0; i < Count; i++)
                    array[arrayIndex + i] = new(owner._layout.Events[i], owner._counts[i]);
            }

            void IDictionary<AbstractEvent, uint>.Add(AbstractEvent key, uint value) => throw new NotSupportedException("Restriction counts are read-only.");
            bool IDictionary<AbstractEvent, uint>.Remove(AbstractEvent key) => throw new NotSupportedException("Restriction counts are read-only.");
            void ICollection<KeyValuePair<AbstractEvent, uint>>.Add(KeyValuePair<AbstractEvent, uint> item) => throw new NotSupportedException("Restriction counts are read-only.");
            void ICollection<KeyValuePair<AbstractEvent, uint>>.Clear() => throw new NotSupportedException("Restriction counts are read-only.");
            bool ICollection<KeyValuePair<AbstractEvent, uint>>.Remove(KeyValuePair<AbstractEvent, uint> item) => throw new NotSupportedException("Restriction counts are read-only.");

            public IEnumerator<KeyValuePair<AbstractEvent, uint>> GetEnumerator()
            {
                for (var i = 0; i < Count; i++) yield return new(owner._layout.Events[i], owner._counts[i]);
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

            bool IDictionary.IsFixedSize => true;
            ICollection IDictionary.Keys => owner._layout.EventToIndex.Keys;
            ICollection IDictionary.Values => owner._counts;
            bool ICollection.IsSynchronized => false;
            object ICollection.SyncRoot => this;
            object? IDictionary.this[object key]
            {
                get => key is AbstractEvent ev && TryGetValue(ev, out var val) ? val : null;
                set => throw new NotSupportedException("Restriction counts are read-only.");
            }
            bool IDictionary.Contains(object key) => key is AbstractEvent ev && ContainsKey(ev);
            void IDictionary.Add(object key, object? value) => throw new NotSupportedException("Restriction counts are read-only.");
            void IDictionary.Clear() => throw new NotSupportedException("Restriction counts are read-only.");
            void IDictionary.Remove(object key) => throw new NotSupportedException("Restriction counts are read-only.");
            void ICollection.CopyTo(Array array, int index)
            {
                ArgumentNullException.ThrowIfNull(array);
                for (var i = 0; i < Count; i++)
                    array.SetValue(new DictionaryEntry(owner._layout.Events[i], owner._counts[i]), index + i);
            }
            IDictionaryEnumerator IDictionary.GetEnumerator() => new DictEnumerator(owner);

            private sealed class DictEnumerator(Restriction owner) : IDictionaryEnumerator
            {
                private int _index = -1;
                public DictionaryEntry Entry => new(owner._layout.Events[_index], owner._counts[_index]);
                public object Key => owner._layout.Events[_index];
                public object Value => owner._counts[_index];
                public object Current => Entry;
                public bool MoveNext() => ++_index < owner._counts.Length;
                public void Reset() => _index = -1;
            }
        }
    }
}
