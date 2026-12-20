using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Problems;

/// <summary>
/// Manufacturing cell with quality inspection and rework loop (SBAI 2019 / Queiroz line).
/// Raw parts are processed on machine M1, buffered in B1, inspected at test unit T1
/// (passing via pass event or routed into rework buffer B2 via rework event), and repaired at rework station R1.
/// </summary>
public sealed class ReworkManufacturingCell : ISchedulingProblem, IModularSchedulingProblem,
    IEnergyAwareProblem, IResourceMappedProblem
{
    private readonly ModularSupervisorEngine _engine;
    private readonly Lazy<Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>>>? _transitions;
    private readonly DFA? _supervisor;

    private readonly AbstractEvent _m1Start;
    private readonly AbstractEvent _m1End;
    private readonly AbstractEvent _t1Start;
    private readonly AbstractEvent _t1End;
    private readonly AbstractEvent _t1Pass;
    private readonly AbstractEvent _t1Fail;
    private readonly AbstractEvent _r1Start;
    private readonly AbstractEvent _r1End;

    /// <summary>Creates the rework manufacturing cell with optional monolithic supervisor synthesis.</summary>
    public ReworkManufacturingCell(bool buildMonolithic = true, int b1Capacity = 1, int b2Capacity = 1)
    {
        if (b1Capacity < 1) throw new ArgumentOutOfRangeException(nameof(b1Capacity));
        if (b2Capacity < 1) throw new ArgumentOutOfRangeException(nameof(b2Capacity));

        _m1Start = new Event("11", Controllability.Controllable);
        _m1End = new Event("12", Controllability.Uncontrollable);
        _t1Start = new Event("21", Controllability.Controllable);
        _t1End = new Event("22", Controllability.Uncontrollable);
        _t1Pass = new Event("23", Controllability.Controllable);
        _t1Fail = new Event("25", Controllability.Controllable);
        _r1Start = new Event("31", Controllability.Controllable);
        _r1End = new Event("32", Controllability.Uncontrollable);

        Events = new[] { _m1Start, _m1End, _t1Start, _t1End, _t1Pass, _t1Fail, _r1Start, _r1End };

        // Plants
        var m1 = FactoryModel.Machine("M1", _m1Start, _m1End);

        var tIdle = new ExpandedState("I", 0, Marking.Marked);
        var tBusy = new ExpandedState("W", 1);
        var tDone = new ExpandedState("D", 0);
        var t1 = new DFA(new Transition[]
        {
            (tIdle, _t1Start, tBusy),
            (tBusy, _t1End, tDone),
            (tDone, _t1Pass, tIdle),
            (tDone, _t1Fail, tIdle)
        }, tIdle, "T1");

        var r1 = FactoryModel.Machine("R1", _r1Start, _r1End);
        Plants = new[] { m1, t1, r1 };

        // Buffer specifications
        var b1 = BuildBufferSpec("B1", b1Capacity, _m1End, _t1Start);
        var b2 = BuildBufferSpec("B2", b2Capacity, _t1Fail, _r1Start);
        Specifications = new[] { b1, b2 };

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
            new ResourceOperation("M1", "Machining", _m1Start, _m1End, 4f),
            new ResourceOperation("T1", "Inspection", _t1Start, _t1End, 2f),
            new ResourceOperation("R1", "Rework", _r1Start, _r1End, 3f)
        });

        InitialScheduler = new Scheduler(
            Events.Select(e => (e, e.IsControllable ? 0f : float.PositiveInfinity)),
            new[]
            {
                (_m1Start, _m1End, 4f),
                (_t1Start, _t1End, 2f),
                (_r1Start, _r1End, 3f)
            });

        EnergyProfile = new EnergyProfile(
            new Dictionary<AbstractEvent, double>
            {
                [_m1Start] = 1.5,
                [_t1Start] = 0.5,
                [_r1Start] = 1.2
            },
            new Dictionary<string, double>
            {
                ["M1"] = 6.0,
                ["T1"] = 2.0,
                ["R1"] = 4.5
            },
            IdlePowerRate: 0.4,
            DefaultActivePowerRate: 3.0);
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
    public int Depth => 5;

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

    /// <summary>Builds a nominal production demand where all <paramref name="products"/> pass inspection.</summary>
    public Restriction InitialRestrition(int products)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(products);
        return InitialRestrictionWithRework(products, 0);
    }

    /// <summary>Builds a demand mixing <paramref name="normalProducts"/> passing inspection and <paramref name="reworkProducts"/> routed through R1.</summary>
    public Restriction InitialRestrictionWithRework(int normalProducts, int reworkProducts)
    {
        if (normalProducts < 0 || reworkProducts < 0 || normalProducts + reworkProducts == 0)
            throw new ArgumentOutOfRangeException(nameof(normalProducts), "Total products must be positive.");

        uint total = (uint)(normalProducts + reworkProducts);
        uint pass = (uint)normalProducts;
        uint rework = (uint)reworkProducts;

        return new Restriction(new Dictionary<AbstractEvent, uint>
        {
            [_m1Start] = total,
            [_m1End] = total,
            [_t1Start] = total,
            [_t1End] = total,
            [_t1Pass] = pass,
            [_t1Fail] = rework,
            [_r1Start] = rework,
            [_r1End] = rework
        });
    }

    /// <inheritdoc/>
    public Restriction InitialModularRestriction(int products) => InitialRestrition(products);

    /// <inheritdoc/>
    public ISet<AbstractEvent> GetEnabledEvents(ModularState state) => _engine.GetEnabledEvents(state);

    /// <inheritdoc/>
    public bool TryTransition(ModularState state, AbstractEvent e, out ModularState? nextState) =>
        _engine.TryTransition(state, e, out nextState);

    private static DFA BuildBufferSpec(string name, int capacity, AbstractEvent putEvent, AbstractEvent takeEvent)
    {
        var states = FactoryModel.States(capacity + 1, 0);
        var transitions = new List<Transition>();
        for (int i = 0; i < capacity; i++)
        {
            transitions.Add((states[i], putEvent, states[i + 1]));
            transitions.Add((states[i + 1], takeEvent, states[i]));
        }
        return new DFA(transitions.ToArray(), states[0], name);
    }
}
