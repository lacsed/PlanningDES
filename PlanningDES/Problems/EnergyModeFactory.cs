using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Problems;

/// <summary>
/// Two-machine factory with three power modes per machine (Off, Idle/Standby, Working)
/// plus controllable Warmup and Shutdown transitions (DEDS 2023 makespan vs. energy trade-off).
/// </summary>
public sealed class EnergyModeFactory : ISchedulingProblem, IModularSchedulingProblem,
    IEnergyAwareProblem, IResourceMappedProblem
{
    private readonly ModularSupervisorEngine _engine;
    private readonly Lazy<Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>>>? _transitions;
    private readonly DFA? _supervisor;

    private readonly AbstractEvent _m1WarmStart, _m1WarmEnd, _m1WorkStart, _m1WorkEnd, _m1Shutdown;
    private readonly AbstractEvent _m2WarmStart, _m2WarmEnd, _m2WorkStart, _m2WorkEnd, _m2Shutdown;

    /// <summary>Creates the multi-mode energy factory with optional monolithic synthesis and configurable buffer capacity.</summary>
    public EnergyModeFactory(bool buildMonolithic = true, int bufferCapacity = 2)
    {
        if (bufferCapacity < 1) throw new ArgumentOutOfRangeException(nameof(bufferCapacity));

        _m1WarmStart = new Event("m1_warm_s", Controllability.Controllable);
        _m1WarmEnd = new Event("m1_warm_e", Controllability.Uncontrollable);
        _m1WorkStart = new Event("m1_work_s", Controllability.Controllable);
        _m1WorkEnd = new Event("m1_work_e", Controllability.Uncontrollable);
        _m1Shutdown = new Event("m1_off", Controllability.Controllable);

        _m2WarmStart = new Event("m2_warm_s", Controllability.Controllable);
        _m2WarmEnd = new Event("m2_warm_e", Controllability.Uncontrollable);
        _m2WorkStart = new Event("m2_work_s", Controllability.Controllable);
        _m2WorkEnd = new Event("m2_work_e", Controllability.Uncontrollable);
        _m2Shutdown = new Event("m2_off", Controllability.Controllable);

        Events = new[]
        {
            _m1WarmStart, _m1WarmEnd, _m1WorkStart, _m1WorkEnd, _m1Shutdown,
            _m2WarmStart, _m2WarmEnd, _m2WorkStart, _m2WorkEnd, _m2Shutdown
        };

        var m1 = BuildEnergyMachine("M1", _m1WarmStart, _m1WarmEnd, _m1WorkStart, _m1WorkEnd, _m1Shutdown);
        var m2 = BuildEnergyMachine("M2", _m2WarmStart, _m2WarmEnd, _m2WorkStart, _m2WorkEnd, _m2Shutdown);
        Plants = new[] { m1, m2 };

        var bufStates = FactoryModel.States(bufferCapacity + 1, 0);
        var bufTrans = new List<Transition>();
        for (int i = 0; i < bufferCapacity; i++)
        {
            bufTrans.Add((bufStates[i], _m1WorkEnd, bufStates[i + 1]));
            bufTrans.Add((bufStates[i + 1], _m2WorkStart, bufStates[i]));
        }
        var b1 = new DFA(bufTrans.ToArray(), bufStates[0], "B1");
        Specifications = new[] { b1 };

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

        ResourceMap = new ResourceMap(new[]
        {
            new ResourceOperation("M1", "Warmup", _m1WarmStart, _m1WarmEnd, 2f),
            new ResourceOperation("M1", "Processing", _m1WorkStart, _m1WorkEnd, 5f),
            new ResourceOperation("M2", "Warmup", _m2WarmStart, _m2WarmEnd, 3f),
            new ResourceOperation("M2", "Processing", _m2WorkStart, _m2WorkEnd, 7f)
        });

        InitialScheduler = new Scheduler(
            Events.Select(e => (e, e.IsControllable ? 0f : float.PositiveInfinity)),
            new[]
            {
                (_m1WarmStart, _m1WarmEnd, 2f),
                (_m1WorkStart, _m1WorkEnd, 5f),
                (_m2WarmStart, _m2WarmEnd, 3f),
                (_m2WorkStart, _m2WorkEnd, 7f)
            });

        EnergyProfile = new EnergyProfile(
            new Dictionary<AbstractEvent, double>
            {
                [_m1WarmStart] = 8.0,
                [_m2WarmStart] = 10.0,
                [_m1WorkStart] = 1.0,
                [_m2WorkStart] = 1.5,
                [_m1Shutdown] = 0.2,
                [_m2Shutdown] = 0.2
            },
            new Dictionary<string, double>
            {
                ["M1"] = 12.0,
                ["M2"] = 15.0
            },
            IdlePowerRate: 3.5,
            DefaultActivePowerRate: 10.0);
    }

    /// <inheritdoc/>
    public DFA Supervisor => _supervisor ?? throw new InvalidOperationException(
        "Monolithic supervisor was not built. Construct with buildMonolithic: true or use IModularSchedulingProblem.");

    /// <inheritdoc/>
    public IEnumerable<AbstractEvent> Events { get; }

    /// <inheritdoc/>
    public Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>> Transitions =>
        _transitions?.Value ?? throw new InvalidOperationException("Monolithic supervisor was not built.");

    /// <inheritdoc/>
    public int Depth => 10;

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

    /// <summary>
    /// Builds a demand that warms each machine up once, processes <paramref name="products"/> parts,
    /// and shuts both machines down back to the marked Off target state.
    /// </summary>
    public Restriction InitialRestrition(int products)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(products);
        uint n = (uint)products;
        return new Restriction(new Dictionary<AbstractEvent, uint>
        {
            [_m1WarmStart] = 1,
            [_m1WarmEnd] = 1,
            [_m1WorkStart] = n,
            [_m1WorkEnd] = n,
            [_m1Shutdown] = 1,
            [_m2WarmStart] = 1,
            [_m2WarmEnd] = 1,
            [_m2WorkStart] = n,
            [_m2WorkEnd] = n,
            [_m2Shutdown] = 1
        });
    }

    /// <inheritdoc/>
    public Restriction InitialModularRestriction(int products) => InitialRestrition(products);

    /// <inheritdoc/>
    public ISet<AbstractEvent> GetEnabledEvents(ModularState state) => _engine.GetEnabledEvents(state);

    /// <inheritdoc/>
    public bool TryTransition(ModularState state, AbstractEvent e, out ModularState? nextState) =>
        _engine.TryTransition(state, e, out nextState);

    private static DFA BuildEnergyMachine(string name, AbstractEvent warmS, AbstractEvent warmE,
        AbstractEvent workS, AbstractEvent workE, AbstractEvent shutdown)
    {
        var off = new ExpandedState($"{name}_Off", 0, Marking.Marked);
        var warming = new ExpandedState($"{name}_Warming", 1);
        var idle = new ExpandedState($"{name}_Idle", 0, Marking.Marked);
        var working = new ExpandedState($"{name}_Working", 1);

        return new DFA(new Transition[]
        {
            (off, warmS, warming),
            (warming, warmE, idle),
            (idle, workS, working),
            (working, workE, idle),
            (idle, shutdown, off)
        }, off, name);
    }
}
