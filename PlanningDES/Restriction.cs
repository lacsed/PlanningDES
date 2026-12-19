using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;

namespace PlanningDES
{
    /// <summary>A snapshot of the number of times each event may still fire.</summary>
    public class Restriction
    {
        /// <summary>Gets the remaining counts, including exhausted events.</summary>
        public IReadOnlyDictionary<AbstractEvent, uint> Counts { get; }

        /// <summary>Copies a dictionary of remaining event counts.</summary>
        public Restriction(Dictionary<AbstractEvent, uint> restriction)
        {
            Counts = new Dictionary<AbstractEvent, uint>(restriction).AsReadOnly();
        }

        /// <summary>Creates a restriction from event/count pairs.</summary>
        public Restriction(IEnumerable<(AbstractEvent key, uint value)> restriction)
        {
            Counts = restriction.ToDictionary(kvp => kvp.key, kvp => kvp.value).AsReadOnly();
        }

        /// <summary>Counts event occurrences, optionally ignoring uncontrollable events.</summary>
        public Restriction(IEnumerable<AbstractEvent> sequence, bool onlyControllable = false)
        {
            Counts = (onlyControllable ? sequence.Where(s => s.IsControllable) : sequence).GroupBy(s => s)
                .ToDictionary(g => g.Key, g => (uint)g.Count()).AsReadOnly();
        }

        /// <summary>Gets the events with a positive remaining count.</summary>
        public ISet<AbstractEvent> Enabled => Counts.Where(kvp => kvp.Value > 0).Select(kvp => kvp.Key).ToSet();

        /// <summary>Gets an event's count, or zero for an absent event.</summary>
        public uint this[AbstractEvent e] => Counts.GetValueOrDefault(e);

        /// <summary>Gets whether all counts are zero.</summary>
        public bool IsEmpty => Counts.Values.All(count => count == 0);

        /// <summary>Gets the sum of all counts, throwing on unsigned overflow.</summary>
        public uint TotalRemaining => Counts.Values.Aggregate(0u, (sum, count) => checked(sum + count));

        /// <summary>Returns whether the event has at least one remaining occurrence.</summary>
        public bool CanFire(AbstractEvent e) => this[e] > 0;

        /// <summary>Returns a new restriction after consuming one occurrence of the event.</summary>
        public Restriction Update(AbstractEvent e)
        {
            if (!CanFire(e)) throw new Exception($"Event {e} not allowed");
            return new Restriction(Counts.Select(kvp => (kvp.Key, kvp.Key == e ? kvp.Value - 1 : kvp.Value)));
        }

        /// <summary>Adds counts for the union of events without modifying either input.</summary>
        public Restriction Combine(Restriction other)
        {
            ArgumentNullException.ThrowIfNull(other);
            return new Restriction(Counts.Keys.Union(other.Counts.Keys).Select(e => (e, checked(this[e] + other[e]))));
        }

        /// <summary>Returns a new restriction with every count multiplied by the given factor.</summary>
        public Restriction Scale(uint factor) =>
            new Restriction(Counts.Select(pair => (pair.Key, checked(pair.Value * factor))));
    }
}
