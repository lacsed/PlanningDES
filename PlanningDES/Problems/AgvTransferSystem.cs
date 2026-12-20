using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Problems;

/// <summary>
/// Classic Wonham-inspired AGV transfer system with multiple AGVs traversing shared collision zones.
/// Designed for testing local-modular supervisor scalability without global state-space explosion.
/// </summary>
public sealed class AgvTransferSystem : ISchedulingProblem, IModularSchedulingProblem,
    IEnergyAwareProblem, IResourceMappedProblem
{
    private readonly ModularSupervisorEngine _engine;
    private readonly Lazy<Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>>>? _transitions;
    private readonly DFA? _supervisor;
    private readonly List<AbstractEvent> _events = new();

    /// <summary>
    /// Creates an AGV transfer system with <paramref name="agvCount"/> AGVs (default 5, range 2..8)
    /// sharing <c>agvCount - 1</c> collision zones.
    /// </summary>
    public AgvTransferSystem(int agvCount = 5, bool buildMonolithic = false)
    {
        if (agvCount < 2 || agvCount > 8)
            throw new ArgumentOutOfRangeException(nameof(agvCount), "AGV count must be between 2 and 8.");

        AgvCount = agvCount;

        var plants = new List<DFA>();
        var specs = new List<DFA>();
        var operations = new List<ResourceOperation>();
        var timeTable = new List<(AbstractEvent Start, AbstractEvent End, float Duration)>();
        var powerRates = new Dictionary<string, double>();
        var eventCosts = new Dictionary<AbstractEvent, double>();

        // Each AGV_i has two transport legs:
        // Leg 1 (Enter shared zone i-1 or i): start_i_1 (c) -> end_i_1 (u)
        // Leg 2 (Return / release zone):      start_i_2 (c) -> end_i_2 (u)
        var enterEvents = new AbstractEvent[agvCount];
        var leaveEvents = new AbstractEvent[agvCount];

        for (int i = 0; i < agvCount; i++)
        {
            int id = i + 1;
            var s1 = new Event($"a{id}_go", Controllability.Controllable);
            var e1 = new Event($"a{id}_arr", Controllability.Uncontrollable);
            var s2 = new Event($"a{id}_ret", Controllability.Controllable);
            var e2 = new Event($"a{id}_home", Controllability.Uncontrollable);

            enterEvents[i] = s1;
            leaveEvents[i] = e1;

            _events.AddRange(new[] { s1, e1, s2, e2 });

            var home = new ExpandedState($"H{id}", 0, Marking.Marked);
            var outbound = new ExpandedState($"O{id}", 1);
            var atStation = new ExpandedState($"S{id}", 0);
            var returning = new ExpandedState($"R{id}", 1);

            var plant = new DFA(new Transition[]
            {
                (home, s1, outbound),
                (outbound, e1, atStation),
                (atStation, s2, returning),
                (returning, e2, home)
            }, home, $"AGV{id}");
            plants.Add(plant);

            float dOut = 3f + (i % 3) * 1.5f;
            float dRet = 2.5f + ((i + 1) % 3) * 1.0f;
            string res = $"AGV{id}";

            operations.Add(new ResourceOperation(res, $"Outbound{id}", s1, e1, dOut));
            operations.Add(new ResourceOperation(res, $"Return{id}", s2, e2, dRet));
            timeTable.Add((s1, e1, dOut));
            timeTable.Add((s2, e2, dRet));

            powerRates[res] = 2.5 + 0.3 * i;
            eventCosts[s1] = 0.4;
            eventCosts[s2] = 0.3;
        }

        // Shared collision zone mutual-exclusion specs between adjacent AGV pairs (AGV_i and AGV_{i+1})
        for (int z = 0; z < agvCount - 1; z++)
        {
            var free = new ExpandedState($"Z{z + 1}_Free", 0, Marking.Marked);
            var occA = new ExpandedState($"Z{z + 1}_A", 0);
            var occB = new ExpandedState($"Z{z + 1}_B", 0);

            var zone = new DFA(new Transition[]
            {
                (free, enterEvents[z], occA),
                (occA, leaveEvents[z], free),
                (free, enterEvents[z + 1], occB),
                (occB, leaveEvents[z + 1], free)
            }, free, $"Zone{z + 1}");
            specs.Add(zone);
        }

        Plants = plants.AsReadOnly();
        Specifications = specs.AsReadOnly();
        Events = _events.AsReadOnly();
        Depth = agvCount * 4;

        var locals = FactoryModel.SynthesizeLocals(Plants, Specifications).ToList();
        LocalSupervisors = locals.AsReadOnly();
        _engine = new ModularSupervisorEngine(LocalSupervisors);
        InitialModularState = new ModularState(LocalSupervisors.Select(s => s.InitialState).ToArray());
        TargetModularState = InitialModularState;

        if (buildMonolithic)
        {
            _supervisor = DFA.MonolithicSupervisor(Plants, Specifications, true);
            _transitions = new Lazy<Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>>>(() =>
                _supervisor.Transitions.GroupBy(t => t.Origin)
                    .ToDictionary(g => g.Key, g => g.ToDictionary(t => t.Trigger, t => t.Destination)));
        }

        ResourceMap = new ResourceMap(operations);
        InitialScheduler = new Scheduler(
            _events.Select(e => (e, e.IsControllable ? 0f : float.PositiveInfinity)),
            timeTable);
        EnergyProfile = new EnergyProfile(eventCosts, powerRates, IdlePowerRate: 0.25, DefaultActivePowerRate: 2.5);
    }

    /// <summary>Gets the number of AGVs in the system.</summary>
    public int AgvCount { get; }

    /// <inheritdoc/>
    public DFA Supervisor => _supervisor ?? throw new InvalidOperationException(
        "Monolithic supervisor was not built. Construct with buildMonolithic: true or use IModularSchedulingProblem.");

    /// <inheritdoc/>
    public IEnumerable<AbstractEvent> Events { get; }

    /// <inheritdoc/>
    public Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>> Transitions =>
        _transitions?.Value ?? throw new InvalidOperationException("Monolithic supervisor was not built.");

    /// <inheritdoc/>
    public int Depth { get; }

    /// <inheritdoc/>
    public Scheduler InitialScheduler { get; }

    /// <inheritdoc/>
    public AbstractState InitialState => Supervisor.InitialState;

    /// <inheritdoc/>
    public AbstractState TargetState => Supervisor.InitialState;

    /// <inheritdoc/>
    public IReadOnlyList<DFA> Plants { get; }

    /// <inheritdoc/>
    public IReadOnlyList<DFA> Specifications { get; }

    /// <inheritdoc/>
    public IReadOnlyList<DFA> LocalSupervisors { get; }

    /// <inheritdoc/>
    public ModularState InitialModularState { get; }

    /// <inheritdoc/>
    public ModularState TargetModularState { get; }

    /// <inheritdoc/>
    public ResourceMap ResourceMap { get; }

    /// <inheritdoc/>
    public EnergyProfile EnergyProfile { get; }

    /// <inheritdoc/>
    public Restriction InitialRestrition(int products)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(products);
        return new Restriction(_events.Select(e => (e, (uint)products)));
    }

    /// <inheritdoc/>
    public Restriction InitialModularRestriction(int products) => InitialRestrition(products);

    /// <inheritdoc/>
    public ISet<AbstractEvent> GetEnabledEvents(ModularState state) => _engine.GetEnabledEvents(state);

    /// <inheritdoc/>
    public bool TryTransition(ModularState state, AbstractEvent e, out ModularState? nextState) =>
        _engine.TryTransition(state, e, out nextState);
}
