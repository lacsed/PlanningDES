using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Problems.Fjsp;

/// <summary>Selects the supervisor representations to synthesize.</summary>
public sealed record FjspTranslationOptions(bool BuildMonolithicSupervisor = true,
    bool BuildLocalModularSupervisors = true);

/// <summary>Translates a blocking flexible job shop into machine plants and cyclic job specifications.</summary>
public static class FjspTranslator
{
    /// <summary>Creates a scheduling problem. By default both supervisor representations are built.</summary>
    public static FjspSchedulingProblem Translate(FjspInstance instance, FjspTranslationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(instance.MachineCount);
        if (instance.Jobs.Count == 0) throw new ArgumentException("At least one job is required.", nameof(instance));

        var operations = new Dictionary<(int job, int op, int machine), ResourceOperation>();
        var ids = new HashSet<int>();
        foreach (var job in instance.Jobs)
        {
            if (!ids.Add(job.JobId) || job.Operations.Count == 0)
                throw new ArgumentException($"Empty or duplicate job {job.JobId}.", nameof(instance));

            for (int i = 0; i < job.Operations.Count; i++)
            {
                var op = job.Operations[i];
                if (op.JobId != job.JobId || op.OperationIndex != i || op.Options.Count == 0)
                    throw new ArgumentException($"Invalid operation {i} for job {job.JobId}.", nameof(instance));

                foreach (var (m, duration) in op.Options)
                {
                    var key = (job.JobId, i, m);
                    if (m < 1 || m > instance.MachineCount || !float.IsFinite(duration) || duration <= 0 ||
                        operations.ContainsKey(key))
                        throw new ArgumentException($"Invalid or duplicate machine option {key}.", nameof(instance));

                    string suffix = $"{job.JobId}_{i}_{m}";
                    operations.Add(key, new ResourceOperation($"M{m}", $"J{job.JobId}.O{i}",
                        new Event($"s_{suffix}", Controllability.Controllable),
                        new Event($"f_{suffix}", Controllability.Uncontrollable), duration));
                }
            }
        }

        var plants = Enumerable.Range(1, instance.MachineCount)
            .Select(m => Machine(m, instance.Jobs, operations)).ToList().AsReadOnly();
        var specs = instance.Jobs.Select(j => Routing(j, operations)).ToList().AsReadOnly();
        return new FjspSchedulingProblem(instance, operations, plants, specs, options ?? new());
    }

    private static DFA Routing(FjspJob job, Dictionary<(int, int, int), ResourceOperation> operations)
    {
        var ready = job.Operations.Select(op => new ExpandedState($"Ready({op.OperationIndex})", 0,
            op.OperationIndex == 0 ? Marking.Marked : Marking.Unmarked)).ToArray();
        var transitions = new List<Transition>();
        foreach (var (j, i, options) in job.Operations)
        foreach (var option in options)
        {
            var task = operations[(j, i, option.MachineId)];
            var running = new ExpandedState($"Running({i},{option.MachineId})", 0);
            transitions.Add((ready[i], task.StartEvent, running));
            transitions.Add((running, task.EndEvent, ready[(i + 1) % ready.Length]));
        }
        return new DFA(transitions, ready[0], $"J{job.JobId}");
    }

    private static DFA Machine(int machine, IEnumerable<FjspJob> jobs,
        Dictionary<(int, int, int), ResourceOperation> operations, uint busyTasks = 1)
    {
        var idle = new ExpandedState("Idle", 0, Marking.Marked);
        var states = new List<ExpandedState> { idle };
        var transitions = new List<Transition>();
        var releases = new List<(ExpandedState holding, AbstractEvent start)>();
        foreach (var job in jobs)
        {
            ExpandedState? holding = null;
            foreach (var (j, i, options) in job.Operations)
            {
                var previous = holding;
                holding = null;
                foreach (var option in options)
                {
                    var task = operations[(j, i, option.MachineId)];
                    if (option.MachineId != machine)
                    {
                        if (previous is null) continue;
                        transitions.Add((previous, task.StartEvent, idle));
                        if (job.Operations[i - 1].Options.Count > 1) releases.Add((previous, task.StartEvent));
                        continue;
                    }

                    var busy = new ExpandedState($"Busy({j},{i})", busyTasks);
                    states.Add(busy);
                    transitions.Add((idle, task.StartEvent, busy));
                    // A transfer to the current machine changes tasks without an intervening idle state.
                    if (previous is not null) transitions.Add((previous, task.StartEvent, busy));
                    if (i + 1 < job.Operations.Count)
                    {
                        holding = new ExpandedState($"Holding({j},{i})", 0);
                        states.Add(holding);
                    }
                    transitions.Add((busy, task.EndEvent, holding ?? idle));
                }
            }
        }

        // A shared start synchronizes with every possible source. If a different source was
        // selected, this machine must neither veto the transfer nor release an unrelated job.
        foreach (var (holding, start) in releases)
        foreach (var state in states)
            if (state != holding) transitions.Add((state, start, state));

        return new DFA(transitions, idle, $"M{machine}");
    }

    internal static IReadOnlyList<DFA> BuildLocals(FjspInstance instance,
        Dictionary<(int, int, int), ResourceOperation> operations, IReadOnlyList<DFA> plants, IReadOnlyList<DFA> specs)
    {
        // Machine controllers arbitrate the shared resources. Each job supervisor sees only its
        // own part of each machine; count active tasks once, in the shared machine controllers.
        var locals = new List<DFA>(plants);
        for (int i = 0; i < instance.Jobs.Count; i++)
        {
            var job = instance.Jobs[i];
            var machines = job.Operations.SelectMany(op => op.Options).Select(opt => opt.MachineId).Distinct();
            var projections = machines.Select(m => Machine(m, [job], operations, busyTasks: 0));
            locals.Add(DFA.MonolithicSupervisor(projections, [specs[i]], true));
        }
        return locals.AsReadOnly();
    }

    internal static DFA BuildSupervisor(IReadOnlyList<DFA> plants, IReadOnlyList<DFA> specs,
        HashSet<AbstractEvent> continuation, bool flexible)
    {
        var supervisor = DFA.MonolithicSupervisor(plants, specs, true);
        if (!flexible) return supervisor;

        // An unrestricted flexible supervisor can rely on a slower alternative to break a cycle.
        // Retain states from which jobs already admitted can drain using their fastest suffixes.
        // Finishes never acquire a machine, so the test cannot disable an uncontrollable event.
        var edges = supervisor.Transitions.ToArray();
        var predecessors = edges.Where(t => continuation.Contains(t.Trigger))
            .ToLookup(t => t.Destination, t => t.Origin);
        var safe = new HashSet<AbstractState> { supervisor.InitialState };
        var pending = new Queue<AbstractState>(safe);
        while (pending.TryDequeue(out var state))
        {
            foreach (var source in predecessors[state])
                if (safe.Add(source)) pending.Enqueue(source);
        }

        if (safe.Count == supervisor.Size) return supervisor;
        var allowed = edges.Where(t => safe.Contains(t.Origin) && safe.Contains(t.Destination));
        return new DFA(allowed, supervisor.InitialState, supervisor.Name).AccessiblePart;
    }
}
