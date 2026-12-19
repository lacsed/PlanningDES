using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Problems;

/// <summary>Two machines separated by a single-place buffer.</summary>
public class SmallFactory : ISchedulingProblem, IModularSchedulingProblem, IEnergyAwareProblem, IResourceMappedProblem
{
    private readonly FactoryModel _model;

    /// <summary>Creates the two-stage factory with processing times of 10 and 5 seconds.</summary>
    public SmallFactory()
    {
        var e = FactoryModel.NumberedEvents(Enumerable.Range(1, 4));
        Events = e.Values.ToList();
        var map = new ResourceMap([
            new("M1", "Stage 1", e[1], e[2], 10f),
            new("M2", "Stage 2", e[3], e[4], 5f)
        ]);
        var plants = map.Operations.Select(op => FactoryModel.Machine(op.ResourceName, op.StartEvent, op.EndEvent));
        var empty = new ExpandedState("E", 0, Marking.Marked);
        var full = new ExpandedState("F", 0);
        var buffer = new DFA(new Transition[] { (empty, e[2], full), (full, e[3], empty) }, empty, "E1");
        _model = new FactoryModel(plants, [buffer], map, new() { ["M1"] = 1.5, ["M2"] = 1.0 });
    }

    /// <inheritdoc/>
    public int Depth => 4;

    /// <inheritdoc/>
    public Restriction InitialRestrition(int products) =>
        new(Events.Where(e => e.IsControllable).Select(e => (e, (uint)products)));

    /// <inheritdoc/>
    public DFA Supervisor => _model.Supervisor;

    /// <inheritdoc/>
    public IEnumerable<AbstractEvent> Events { get; }

    /// <inheritdoc/>
    public Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>> Transitions => _model.Transitions;

    /// <inheritdoc/>
    public AbstractState InitialState => Supervisor.InitialState;

    /// <inheritdoc/>
    public AbstractState TargetState => InitialState;

    /// <inheritdoc/>
    public Scheduler InitialScheduler => _model.CreateScheduler(Events);

    /// <inheritdoc/>
    public IReadOnlyList<DFA> Plants => _model.Plants;

    /// <inheritdoc/>
    public IReadOnlyList<DFA> Specifications => _model.Specifications;

    /// <inheritdoc/>
    public IReadOnlyList<DFA> LocalSupervisors => _model.LocalSupervisors;

    /// <inheritdoc/>
    public ModularState InitialModularState => _model.InitialModularState;

    /// <inheritdoc/>
    public ModularState TargetModularState => InitialModularState;

    /// <inheritdoc/>
    public Restriction InitialModularRestriction(int products) => InitialRestrition(products);

    /// <inheritdoc/>
    public ISet<AbstractEvent> GetEnabledEvents(ModularState state) => _model.Engine.GetEnabledEvents(state);

    /// <inheritdoc/>
    public bool TryTransition(ModularState state, AbstractEvent e, out ModularState? nextState) =>
        _model.Engine.TryTransition(state, e, out nextState);

    /// <inheritdoc/>
    public ResourceMap ResourceMap => _model.ResourceMap;

    /// <inheritdoc/>
    public EnergyProfile EnergyProfile => _model.EnergyProfile;
}

/// <summary>Shared synthesis and timing for the factory benchmarks. All cycles start and end idle.</summary>
internal sealed class FactoryModel
{
    private readonly Lazy<DFA> _supervisor;
    private readonly Lazy<Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>>> _transitions;

    internal FactoryModel(IEnumerable<DFA> plants, IEnumerable<DFA> specifications, ResourceMap map,
        Dictionary<string, double> power, IEnumerable<DFA>? monolithicPlants = null,
        IEnumerable<DFA>? localSupervisors = null, bool buildMonolithicSupervisor = true)
    {
        Plants = plants.ToList().AsReadOnly();
        Specifications = specifications.ToList().AsReadOnly();
        ResourceMap = map;

        // Illustrative normalized units: charge once per event, even for alternative end clocks.
        var costs = Plants.SelectMany(p => p.Events).Distinct().ToDictionary(e => e, e => e.IsControllable ? 0.1 : 0.05);
        EnergyProfile = new EnergyProfile(costs.AsReadOnly(), power.AsReadOnly(), IdlePowerRate: 0.1);

        _supervisor = new(() => DFA.MonolithicSupervisor(monolithicPlants ?? Plants, Specifications, true));
        _transitions = new(() => Supervisor.Transitions.GroupBy(t => t.Origin)
            .ToDictionary(g => g.Key, g => g.ToDictionary(t => t.Trigger, t => t.Destination)));
        if (buildMonolithicSupervisor) _ = Transitions;

        LocalSupervisors = Specifications.Count == 1 ? [Supervisor] :
            AssignTaskOwners(localSupervisors ?? SynthesizeLocals(Plants, Specifications)).ToList().AsReadOnly();
        InitialModularState = new ModularState(LocalSupervisors.Select(s => s.InitialState).ToArray());
        Engine = new ModularSupervisorEngine(LocalSupervisors);
    }

    internal IReadOnlyList<DFA> Plants { get; }
    internal IReadOnlyList<DFA> Specifications { get; }
    internal IReadOnlyList<DFA> LocalSupervisors { get; }
    internal ModularState InitialModularState { get; }
    internal ModularSupervisorEngine Engine { get; }
    internal ResourceMap ResourceMap { get; }
    internal EnergyProfile EnergyProfile { get; }
    internal DFA Supervisor => _supervisor.Value;
    internal Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>> Transitions => _transitions.Value;

    // UltraDES retains the original plant states inside each compound state. Different plants
    // may use identical aliases, so identify a shared component by its initial state instance.
    // Only its first supervisor contributes tasks to ModularState.ActiveTasks.
    private static IEnumerable<DFA> AssignTaskOwners(IEnumerable<DFA> supervisors)
    {
        var seen = new HashSet<AbstractState>(ReferenceEqualityComparer.Instance);
        foreach (var supervisor in supervisors)
        {
            var initial = (AbstractCompoundState)supervisor.InitialState;
            var owned = initial.S.Select(seen.Add).ToArray();
            if (owned.All(value => value))
            {
                yield return supervisor;
                continue;
            }

            var states = supervisor.States.ToDictionary(state => state, state =>
            {
                var parts = ((AbstractCompoundState)state).S.ToArray();
                for (int i = 0; i < parts.Length; i++)
                    if (!owned[i] && parts[i] is ExpandedState { Tasks: > 0 } busy)
                        parts[i] = new ExpandedState(busy.Alias, 0, busy.Marking);
                return new CompoundState(parts, state.Marking);
            });
            var transitions = supervisor.Transitions.Select(t =>
                new Transition(states[t.Origin], t.Trigger, states[t.Destination]));
            yield return new DFA(transitions, states[initial], supervisor.Name);
        }
    }

    internal static IEnumerable<DFA> SynthesizeLocals(IEnumerable<DFA> plants, IEnumerable<DFA> specs)
    {
        foreach (var spec in specs)
        {
            var alphabet = spec.Events.ToHashSet();
            var participants = plants.Where(p => p.Events.Any(alphabet.Contains));
            yield return DFA.MonolithicSupervisor(participants, [spec], true);
        }
    }

    internal Scheduler CreateScheduler(IEnumerable<AbstractEvent> events) => new(
        events.Select(e => (e, e.IsControllable ? 0f : float.PositiveInfinity)),
        ResourceMap.Operations.Select(op => (op.StartEvent, op.EndEvent, op.NominalDuration)));

    internal static Dictionary<int, AbstractEvent> NumberedEvents(IEnumerable<int> numbers) =>
        numbers.ToDictionary(n => n, n => (AbstractEvent)new Event($"{n}",
            n % 2 == 0 ? Controllability.Uncontrollable : Controllability.Controllable));

    internal static DFA Machine(string name, AbstractEvent start, AbstractEvent end)
    {
        var idle = new ExpandedState("I", 0, Marking.Marked);
        var working = new ExpandedState("W", 1);
        return new DFA(new Transition[] { (idle, start, working), (working, end, idle) }, idle, name);
    }

    internal static ExpandedState[] States(int count, uint busyTasks) => Enumerable.Range(0, count)
        .Select(i => i == 0 ? new ExpandedState("0", 0, Marking.Marked) : new ExpandedState($"{i}", busyTasks))
        .ToArray();
}
