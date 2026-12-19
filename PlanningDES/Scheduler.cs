using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;

namespace PlanningDES
{
    /// <summary>A snapshot of event clocks and the rules that start new clocks.</summary>
    public class Scheduler
    {
        private readonly Dictionary<AbstractEvent, (AbstractEvent end, float dt)[]> _timeTable;

        private Scheduler(Dictionary<AbstractEvent, float> scheduler, Dictionary<AbstractEvent, (AbstractEvent end, float dt)[]> timeTable, float elapsedTime)
        {
            ActiveClocks = scheduler.AsReadOnly();
            _timeTable = timeTable;
            ElapsedTime = elapsedTime;
        }

        /// <summary>Creates a scheduler from initial clocks, start/end timing rules and elapsed time.</summary>
        public Scheduler(IEnumerable<(AbstractEvent key, float value)> scheduler, IEnumerable<(AbstractEvent start, AbstractEvent end, float dt)> timeTable, float elapsedTime = 0f)
            : this(scheduler.ToDictionary(kvp => kvp.key, kvp => kvp.value),
                timeTable.GroupBy(t => t.start).ToDictionary(g => g.Key, g => g.Select(t => (t.end, t.dt)).ToArray()),
                elapsedTime)
        {
        }

        /// <summary>Gets the total time elapsed before this snapshot.</summary>
        public float ElapsedTime { get; }

        /// <summary>Gets the current clock values, including positive infinity for inactive events.</summary>
        public IReadOnlyDictionary<AbstractEvent, float> ActiveClocks { get; }

        /// <summary>Gets a snapshot of the end events and nominal durations triggered by each start event.</summary>
        public IReadOnlyDictionary<AbstractEvent, (AbstractEvent end, float dt)[]> TimeTable =>
            _timeTable.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());

        /// <summary>Gets the event's remaining time, or positive infinity if it is unknown or inactive.</summary>
        public float this[AbstractEvent e] => ActiveClocks.GetValueOrDefault(e, float.PositiveInfinity);

        /// <summary>Returns the same remaining time as the indexer.</summary>
        public float RemainingTime(AbstractEvent e) => this[e];

        private float NextUncontrollableTime => ActiveClocks
            .Where(pair => !float.IsInfinity(pair.Value) && !pair.Key.IsControllable)
            .Select(pair => pair.Value).DefaultIfEmpty(float.PositiveInfinity).Min();

        /// <summary>Gets events scheduled no later than the earliest uncontrollable event.</summary>
        public ISet<AbstractEvent> Enabled
        {
            get
            {
                var limit = NextUncontrollableTime;
                return ActiveClocks.Where(pair => pair.Value <= limit && !float.IsInfinity(pair.Value))
                    .Select(pair => pair.Key).ToSet();
            }
        }

        /// <summary>Tests membership in <see cref="Enabled"/> without building the set.</summary>
        public bool IsEnabled(AbstractEvent e)
        {
            var time = this[e];
            return float.IsFinite(time) && time <= NextUncontrollableTime;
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
            var time = this[e];
            if (float.IsInfinity(time)) throw new Exception($"Event {e} not allowed!");

            var clocks = ActiveClocks.ToDictionary(pair => pair.Key, pair => pair.Value > time ? pair.Value - time : 0f);
            clocks[e] = e.IsControllable ? 0f : float.PositiveInfinity;
            if (_timeTable.TryGetValue(e, out var triggers))
            {
                foreach (var (end, dt) in triggers)
                    clocks[end] = model is null ? dt + bias : Math.Max(0f, model.Sample(e, end, dt, rng!));
            }

            return new Scheduler(clocks, _timeTable, ElapsedTime + time);
        }
    }
}
