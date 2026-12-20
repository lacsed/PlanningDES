using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;

namespace PlanningDES.Simulation;

/// <summary>Replays explicit event sequences or dispatches a fixed order of controllable events.</summary>
public static class TimedSequenceSimulator
{
    /// <summary>Simulates a global supervisor, optionally overriding the problem's target and models.</summary>
    /// <remarks>Automatic or stochastic replay takes the controllable subsequence as a policy. Otherwise
    /// every event must be admissible and enabled on its clock. A valid prefix need not reach the target.</remarks>
    /// <exception cref="InvalidOperationException">A requested firing cannot be executed.</exception>
    public static SimulationTrace Simulate(ISchedulingProblem problem, IEnumerable<AbstractEvent> sequence,
        EnergyProfile? energyProfile = null, ResourceMap? resourceMap = null, IDurationModel? durationModel = null,
        Random? rng = null, AbstractState? targetState = null, bool autoCompleteUncontrollables = false) =>
        Run(problem, SupervisorReplay.Global(problem, targetState), problem.InitialScheduler, sequence,
            energyProfile, resourceMap, durationModel, rng, autoCompleteUncontrollables);

    /// <summary>Replays a sequence or policy by synchronizing local supervisors on demand.</summary>
    public static SimulationTrace SimulateModular(IModularSchedulingProblem problem, IEnumerable<AbstractEvent> sequence,
        EnergyProfile? energyProfile = null, ResourceMap? resourceMap = null, IDurationModel? durationModel = null,
        Random? rng = null, bool autoCompleteUncontrollables = false) =>
        Run(problem, SupervisorReplay.Local(problem), problem.InitialScheduler, sequence,
            energyProfile, resourceMap, durationModel, rng, autoCompleteUncontrollables);

    /// <summary>Samples repeated global runs from a single seeded stream, counting unreachable runs as failures.</summary>
    public static MonteCarloReport SimulateMonteCarlo(ISchedulingProblem problem, IEnumerable<AbstractEvent> sequence,
        IDurationModel durationModel, int iterations = 200, int seed = 42, EnergyProfile? energyProfile = null,
        ResourceMap? resourceMap = null, bool autoCompleteUncontrollables = true) =>
        Sample(problem, SupervisorReplay.Global(problem), problem.InitialScheduler, sequence, durationModel,
            iterations, seed, energyProfile, resourceMap, autoCompleteUncontrollables);

    /// <summary>Samples repeated local-supervisor runs without constructing a global product.</summary>
    public static MonteCarloReport SimulateModularMonteCarlo(IModularSchedulingProblem problem,
        IEnumerable<AbstractEvent> sequence, IDurationModel durationModel, int iterations = 200, int seed = 42,
        EnergyProfile? energyProfile = null, ResourceMap? resourceMap = null, bool autoCompleteUncontrollables = true) =>
        Sample(problem, SupervisorReplay.Local(problem), problem.InitialScheduler, sequence, durationModel,
            iterations, seed, energyProfile, resourceMap, autoCompleteUncontrollables);

    private sealed class ReplayException(string message) : InvalidOperationException(message);

    private static SimulationTrace Run<T>(object problem, SupervisorPath<T> path, Scheduler scheduler,
        IEnumerable<AbstractEvent> sequence, EnergyProfile? energy, ResourceMap? map, IDurationModel? model,
        Random? rng, bool autoComplete, bool captureSteps = true) where T : class
    {
        ArgumentNullException.ThrowIfNull(sequence);
        energy ??= (problem as IEnergyAwareProblem)?.EnergyProfile;
        map ??= (problem as IResourceMappedProblem)?.ResourceMap;
        rng ??= Random.Shared;
        var tracker = new ActivityTracker(scheduler, map, energy, captureSteps);
        var steps = new List<SimulationStep>();
        var state = path.Initial;
        var tasks = path.Tasks(state);
        double total = 0;
        bool policy = autoComplete || model is not (null or DeterministicDurationModel);
        using var input = (policy ? sequence.Where(e => e.IsControllable) : sequence).GetEnumerator();
        bool pending = input.MoveNext();
        int consecutiveCompletions = 0;
        while (pending || policy)
        {
            var e = pending ? input.Current : null;
            var next = e is not null && scheduler.IsEnabled(e) ? path.Next(state, e) : null;
            if (next is not null)
            {
                pending = input.MoveNext();
                consecutiveCompletions = 0;
            }
            else if (policy)
            {
                // Only clocks at the earliest uncontrollable deadline are scheduler-enabled.
                foreach (var completion in scheduler.Enabled)
                {
                    if (completion.IsControllable) continue;
                    next = path.Next(state, completion);
                    if (next is null) continue;
                    e = completion;
                    break;
                }
                if (next is null && !pending) break;
                if (++consecutiveCompletions > 100_000)
                    throw new ReplayException("Automatic completions did not terminate.");
            }
            if (e is null || next is null)
                throw new ReplayException($"Event {e} cannot fire at step {steps.Count} in state {state}.");

            float start = scheduler.ElapsedTime;
            float delta = scheduler[e];
            double cost = energy?.ComputeStepEnergy(e, delta, checked((int)tasks), tracker.Busy) ?? 0;
            total += cost;
            if (model is DisruptionDurationModel dm) dm.CurrentTime = start + delta;
            scheduler = model is null ? scheduler.Update(e) : scheduler.Update(e, model, rng);
            state = next;
            tasks = path.Tasks(state);
            tracker.Fire(e, scheduler.ElapsedTime);
            if (!captureSteps) continue;

            var clocks = new Dictionary<string, float>();
            foreach (var (clock, remaining) in scheduler.ActiveClocks)
                if (float.IsFinite(remaining)) clocks[clock.ToString()!] = remaining;
            steps.Add(new SimulationStep(steps.Count, e, e.IsControllable, start, scheduler.ElapsedTime,
                delta, state.ToString()!, path.Marked(state), tasks, tracker.Busy, clocks.AsReadOnly(), cost, total));
        }
        return new SimulationTrace(problem.GetType().Name, steps.AsReadOnly(), tracker.Activities.AsReadOnly(),
            scheduler.ElapsedTime, total, state.Equals(path.Target), path.Marked(state), tracker.Resources);
    }

    private sealed class ActivityTracker
    {
        private readonly EnergyProfile? _energy;
        private readonly bool _recordActivities;
        private readonly ILookup<AbstractEvent, ResourceOperation[]> _starts;
        private readonly List<(ResourceOperation[] Options, float Start)> _open = [];
        internal List<ResourceActivity> Activities { get; } = [];
        internal IReadOnlyList<string> Resources { get; }
        internal IReadOnlyList<string> Busy { get; private set; } = Array.Empty<string>();

        internal ActivityTracker(Scheduler scheduler, ResourceMap? map, EnergyProfile? energy, bool recordActivities)
        {
            _energy = energy;
            _recordActivities = recordActivities;
            var operations = map?.Operations.ToList() ?? [];
            foreach (var (start, ends) in scheduler.TimeTable)
                foreach (var (end, duration) in ends)
                    if (map is null || !map.ByStartEvent[start].Any(op => op.EndEvent == end))
                        operations.Add(new ResourceOperation($"E_{start}", $"{start} → {end}", start, end, duration));
            Resources = operations.Select(op => op.ResourceName).Distinct().ToList().AsReadOnly();
            // One start can engage multiple resources, or give one resource alternative end events.
            _starts = operations.GroupBy(op => (op.StartEvent, op.ResourceName))
                .ToLookup(group => group.Key.StartEvent, group => group.ToArray());
        }

        internal void Fire(AbstractEvent e, float time)
        {
            var closed = new HashSet<(AbstractEvent, string)>();
            for (int i = 0; i < _open.Count; i++)
            {
                var (options, start) = _open[i];
                var op = options.FirstOrDefault(option => option.EndEvent == e);
                if (op is null || !closed.Add((op.StartEvent, op.ResourceName))) continue;
                if (_recordActivities)
                {
                    double energy = (_energy?.GetActivePower(op.ResourceName) ?? 0) * (time - start);
                    Activities.Add(new ResourceActivity(op.ResourceName, op.TaskName, op.StartEvent.ToString()!,
                        e.ToString()!, start, time, energy));
                }
                _open.RemoveAt(i--);
            }
            foreach (var options in _starts[e]) _open.Add((options, time));
            Busy = _open.Select(item => item.Options[0].ResourceName).Distinct().ToList().AsReadOnly();
        }
    }

    private static MonteCarloReport Sample<T>(object problem, SupervisorPath<T> path, Scheduler initial,
        IEnumerable<AbstractEvent> sequence, IDurationModel durationModel, int iterations, int seed,
        EnergyProfile? energy, ResourceMap? map, bool autoComplete) where T : class
    {
        ArgumentNullException.ThrowIfNull(durationModel);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(iterations);
        var events = sequence.ToArray();
        var rng = new Random(seed);
        var times = new List<float>(iterations);
        double meanEnergy = 0, energyM2 = 0;
        for (int i = 0; i < iterations; i++)
        {
            SimulationTrace trace;
            try
            {
                // Reuse the immutable initial clocks and avoid retaining a clock dictionary for every firing.
                trace = Run(problem, path, initial, events, energy, map, durationModel, rng, autoComplete, captureSteps: false);
            }
            catch (ReplayException) { continue; }
            if (!trace.ReachedTargetState || !float.IsFinite(trace.Makespan)) continue;
            times.Add(trace.Makespan);
            // Welford's update preserves zero variance for identical samples without storing them.
            double delta = trace.TotalEnergy - meanEnergy;
            meanEnergy += delta / times.Count;
            energyM2 += delta * (trace.TotalEnergy - meanEnergy);
        }
        var sorted = times.Order().ToArray();
        float Quantile(double p)
        {
            if (sorted.Length == 0) return float.NaN;
            double index = p * (sorted.Length - 1);
            int left = (int)index, right = (int)Math.Ceiling(index);
            return (float)(sorted[left] + (index - left) * (sorted[right] - sorted[left]));
        }
        double mean = times.Count == 0 ? double.NaN : times.Average(t => (double)t);
        if (times.Count == 0) meanEnergy = double.NaN;
        double deviation = times.Count == 0 ? double.NaN : Math.Sqrt(times.Average(t => (t - mean) * (t - mean)));
        double energyDeviation = times.Count == 0 ? double.NaN : Math.Sqrt(energyM2 / times.Count);
        return new MonteCarloReport(iterations, times.Count, (float)mean, (float)deviation, Quantile(0), Quantile(1),
            Quantile(.5), Quantile(.9), Quantile(.95), Quantile(.99), meanEnergy, energyDeviation, times.AsReadOnly());
    }

    /// <summary>
    /// Simulates a global supervisor under online resource faults/maintenance and probabilistic rework.
    /// Uses automatic uncontrollable completion so delayed events finish in chronological order.
    /// </summary>
    public static DisruptedSimulationResult SimulateWithDisruptions(
        ISchedulingProblem problem,
        IEnumerable<AbstractEvent> sequence,
        DisruptionScenario scenario,
        int seed = 42,
        EnergyProfile? energyProfile = null,
        ResourceMap? resourceMap = null,
        AbstractState? targetState = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(scenario);

        var map = resourceMap ?? (problem as IResourceMappedProblem)?.ResourceMap;
        var rng = new Random(seed);
        var model = new DisruptionDurationModel(scenario, map);
        var trace = Run(problem, SupervisorReplay.Global(problem, targetState), problem.InitialScheduler,
            sequence, energyProfile, map, model, rng, autoComplete: true);

        return new DisruptedSimulationResult(
            trace,
            model.FaultsTriggered,
            model.TotalFaultDowntime,
            model.ReworkEventsTriggered,
            model.TotalReworkDelay,
            model.Log.AsReadOnly());
    }

    /// <summary>
    /// Simulates local-modular supervisors under online resource faults/maintenance and probabilistic rework.
    /// </summary>
    public static DisruptedSimulationResult SimulateModularWithDisruptions(
        IModularSchedulingProblem problem,
        IEnumerable<AbstractEvent> sequence,
        DisruptionScenario scenario,
        int seed = 42,
        EnergyProfile? energyProfile = null,
        ResourceMap? resourceMap = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(scenario);

        var map = resourceMap ?? (problem as IResourceMappedProblem)?.ResourceMap;
        var rng = new Random(seed);
        var model = new DisruptionDurationModel(scenario, map);
        var trace = Run(problem, SupervisorReplay.Local(problem), problem.InitialScheduler,
            sequence, energyProfile, map, model, rng, autoComplete: true);

        return new DisruptedSimulationResult(
            trace,
            model.FaultsTriggered,
            model.TotalFaultDowntime,
            model.ReworkEventsTriggered,
            model.TotalReworkDelay,
            model.Log.AsReadOnly());
    }

    private sealed class DisruptionDurationModel : IDurationModel
    {
        private readonly DisruptionScenario _scenario;
        private readonly ResourceMap? _map;
        private readonly HashSet<int> _appliedFaultIndices = new();

        internal float CurrentTime { get; set; }
        internal int FaultsTriggered { get; private set; }
        internal float TotalFaultDowntime { get; private set; }
        internal int ReworkEventsTriggered { get; private set; }
        internal float TotalReworkDelay { get; private set; }
        internal List<string> Log { get; } = new();

        internal DisruptionDurationModel(DisruptionScenario scenario, ResourceMap? map)
        {
            _scenario = scenario;
            _map = map;
        }

        public float ExpectedDuration(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration)
        {
            if (_scenario.ReworkModel is null) return nominalDuration;
            double p = Math.Max(
                _scenario.ReworkModel.GetReworkProbability(endEvent),
                _scenario.ReworkModel.GetReworkProbability(startEvent));
            var trigger = _scenario.ReworkModel.GetReworkProbability(endEvent) >= _scenario.ReworkModel.GetReworkProbability(startEvent)
                ? endEvent : startEvent;
            return nominalDuration + (float)(p * _scenario.ReworkModel.GetExtraDuration(trigger, nominalDuration));
        }

        public float Sample(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration, Random rng)
        {
            float duration = nominalDuration;

            if (_map is not null && _scenario.Faults.Count > 0)
            {
                var matchingResources = _map.ByStartEvent[startEvent]
                    .Where(op => op.EndEvent == endEvent)
                    .Select(op => op.ResourceName)
                    .Distinct(StringComparer.Ordinal);

                foreach (var resource in matchingResources)
                {
                    for (int i = 0; i < _scenario.Faults.Count; i++)
                    {
                        if (_appliedFaultIndices.Contains(i)) continue;
                        var fault = _scenario.Faults[i];
                        if (!string.Equals(fault.ResourceName, resource, StringComparison.Ordinal)) continue;

                        if (fault.StartTime <= CurrentTime + duration && fault.EndTime >= CurrentTime)
                        {
                            _appliedFaultIndices.Add(i);
                            duration += fault.RepairDuration;
                            FaultsTriggered++;
                            TotalFaultDowntime += fault.RepairDuration;
                            Log.Add($"[{fault.Reason}] {resource} at t={fault.StartTime:F2}: +{fault.RepairDuration:F2}s during {startEvent}->{endEvent}");
                        }
                    }
                }
            }

            if (_scenario.ReworkModel is not null)
            {
                double pEnd = _scenario.ReworkModel.GetReworkProbability(endEvent);
                double pStart = _scenario.ReworkModel.GetReworkProbability(startEvent);
                double p = Math.Max(pEnd, pStart);
                if (p > 0.0 && rng.NextDouble() < p)
                {
                    var trigger = pEnd >= pStart ? endEvent : startEvent;
                    float extra = _scenario.ReworkModel.GetExtraDuration(trigger, nominalDuration);
                    if (extra > 0f)
                    {
                        duration += extra;
                        ReworkEventsTriggered++;
                        TotalReworkDelay += extra;
                        Log.Add($"[Rework] {startEvent}->{endEvent} (p={p:P0}): +{extra:F2}s");
                    }
                }
            }

            return duration;
        }
    }
}

// Share exactly the same transition and marking rules between simulation and validation.
internal sealed record SupervisorPath<T>(T Initial, T Target, Func<T, AbstractEvent, T?> Next,
    Func<T, bool> Marked, Func<T, uint> Tasks) where T : class;

internal static class SupervisorReplay
{
    internal static SupervisorPath<AbstractState> Global(ISchedulingProblem problem, AbstractState? target = null)
    {
        var transitions = problem.Transitions;
        return new(problem.InitialState, target ?? problem.TargetState,
            (state, e) => transitions.GetValueOrDefault(state)?.GetValueOrDefault(e), s => s.IsMarked, s => s.ActiveTasks());
    }

    internal static SupervisorPath<ModularState> Local(IModularSchedulingProblem problem) =>
        new(problem.InitialModularState, problem.TargetModularState,
            (state, e) => problem.TryTransition(state, e, out var next) ? next : null, s => s.IsMarked, s => s.ActiveTasks);
}
