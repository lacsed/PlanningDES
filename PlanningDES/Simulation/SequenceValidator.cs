using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;
using Kind = PlanningDES.Simulation.ValidationViolationKind;

namespace PlanningDES.Simulation;

/// <summary>Checks an explicit sequence against supervisory, plant, production and optional clock constraints.</summary>
public static class SequenceValidator
{
    /// <summary>Checks the global graph, using the problem's plants when available unless explicitly overridden.</summary>
    /// <remarks>An explicit restriction takes precedence over the product count. Validation stops traversing
    /// at the first missing supervisor transition; final checks refer to the last reached state.</remarks>
    public static ValidationResult Validate(ISchedulingProblem problem, IEnumerable<AbstractEvent> sequence,
        int? products = null, Restriction? batchRestriction = null, IReadOnlyList<DFA>? plants = null,
        bool checkTiming = false)
    {
        ArgumentNullException.ThrowIfNull(problem);
        if (products is < 0) throw new ArgumentOutOfRangeException(nameof(products));
        var path = SupervisorReplay.Global(problem);
        var edges = problem.Transitions.SelectMany(row => row.Value.Values.Select(to => (row.Key, to)));
        var live = Coaccessible(path.Initial, edges);
        plants ??= (problem as IModularSchedulingProblem)?.Plants;
        return Check(path, sequence, live.Contains, plants, checkTiming ? problem.InitialScheduler : null,
            batchRestriction ?? (products.HasValue ? problem.InitialRestrition(products.Value) : null));
    }

    /// <summary>Checks synchronized firings and the co-accessibility of each local component separately.</summary>
    public static ValidationResult ValidateModular(IModularSchedulingProblem problem, IEnumerable<AbstractEvent> sequence,
        int? products = null, Restriction? batchRestriction = null, bool checkTiming = false)
    {
        ArgumentNullException.ThrowIfNull(problem);
        if (products is < 0) throw new ArgumentOutOfRangeException(nameof(products));
        var live = problem.LocalSupervisors.Select(s => Coaccessible(s.InitialState,
            s.Transitions.Select(t => (t.Origin, t.Destination)))).ToArray();
        bool CanComplete(ModularState state)
        {
            for (int i = 0; i < live.Length; i++)
                if (!live[i].Contains(state.Components[i])) return false;
            return true;
        }
        return Check(SupervisorReplay.Local(problem), sequence, CanComplete, problem.Plants,
            checkTiming ? problem.InitialScheduler : null,
            batchRestriction ?? (products.HasValue ? problem.InitialModularRestriction(products.Value) : null));
    }

    private static HashSet<AbstractState> Coaccessible(AbstractState initial,
        IEnumerable<(AbstractState From, AbstractState To)> edges)
    {
        var predecessors = new Dictionary<AbstractState, List<AbstractState>>();
        var live = new HashSet<AbstractState>();
        if (initial.IsMarked) live.Add(initial);
        foreach (var (from, to) in edges)
        {
            if (from.IsMarked) live.Add(from);
            if (to.IsMarked) live.Add(to); // A marked sink may not have an outgoing row.
            if (!predecessors.TryGetValue(to, out var sources)) predecessors[to] = sources = [];
            sources.Add(from);
        }
        var queue = new Queue<AbstractState>(live);
        while (queue.TryDequeue(out var current))
            if (predecessors.TryGetValue(current, out var sources))
                foreach (var source in sources)
                    if (live.Add(source)) queue.Enqueue(source);
        return live;
    }

    private static ValidationResult Check<T>(SupervisorPath<T> path, IEnumerable<AbstractEvent> sequence,
        Func<T, bool> canComplete, IReadOnlyList<DFA>? plants, Scheduler? scheduler, Restriction? batch) where T : class
    {
        var events = sequence as IReadOnlyList<AbstractEvent> ?? sequence.ToArray();
        var violations = new List<ValidationViolation>();
        var remaining = batch?.Counts.Where(pair => pair.Key.IsControllable).ToDictionary();
        var state = path.Initial;
        int processed = 0;
        void Report(int index, AbstractEvent? e, Kind kind, string message) =>
            violations.Add(new ValidationViolation(index, e, state.ToString()!, kind, message));

        var engine = plants is { Count: > 0 } ? new ModularSupervisorEngine(plants) : null;
        var plant = engine is null ? null : new ModularState(plants!.Select(p => p.InitialState).ToArray());
        if (!canComplete(state)) Report(0, null, Kind.Blocking, "The initial state cannot reach a marking.");
        // Controllability is a property of every reached state, including the final prefix.
        for (int i = 0; i <= events.Count; i++)
        {
            var e = i < events.Count ? events[i] : null;
            if (plant is not null && engine is not null)
            {
                foreach (var u in engine.GetEnabledEvents(plant))
                    if (!u.IsControllable && path.Next(state, u) is null)
                        Report(i, e, Kind.Controllability, $"The supervisor disables plant-enabled uncontrollable event {u}.");
                // If no plant successor exists, subsequent plant checks have no meaningful origin.
                if (e is not null && !engine.TryTransition(plant, e, out plant))
                    Report(i, e, Kind.Controllability, $"Event {e} is not enabled in the plant.");
            }
            if (e is null) break;
            if (scheduler is not null)
            {
                if (!scheduler.IsEnabled(e))
                    Report(i, e, Kind.TimingViolation, $"Event {e} is not enabled at time {scheduler.ElapsedTime}.");
                // An inactive event has no firing time. Preserve the last usable clocks for later diagnostics.
                if (float.IsFinite(scheduler[e])) scheduler = scheduler.Update(e);
            }
            if (remaining is not null && e.IsControllable && remaining.GetValueOrDefault(e) == 0)
                Report(i, e, Kind.BatchOverProduction, $"Event {e} exceeds its batch allowance.");

            var next = path.Next(state, e);
            if (next is null)
            {
                Report(i, e, Kind.SupervisorAdmissibility, $"The supervisor does not admit event {e}.");
                break;
            }
            if (remaining is not null && e.IsControllable && remaining.GetValueOrDefault(e) > 0) remaining[e]--;
            state = next;
            processed++;
            if (!canComplete(state)) Report(i, e, Kind.Blocking, "The reached state cannot reach a marking.");
        }

        bool marked = path.Marked(state), target = state.Equals(path.Target);
        if (!marked) Report(processed, null, Kind.UnmarkedFinalState, "The final state is unmarked.");
        if (!target) Report(processed, null, Kind.TargetStateNotReached, $"The target {path.Target} was not reached.");
        if (remaining is not null)
            foreach (var (e, count) in remaining)
                if (count > 0) Report(processed, e, Kind.BatchUnderProduction, $"Missing {count} occurrence(s) of {e}.");

        bool Passed(Kind kind) => !violations.Any(v => v.Kind == kind);
        return new ValidationResult(violations.Count == 0, Passed(Kind.SupervisorAdmissibility),
            Passed(Kind.Controllability), Passed(Kind.Blocking), marked, target,
            Passed(Kind.BatchUnderProduction) && Passed(Kind.BatchOverProduction), processed, events.Count,
            violations.AsReadOnly());
    }
}
