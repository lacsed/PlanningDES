using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Problems;

/// <summary>
/// Heterogeneous multi-UAV urban airspace coordination benchmark inspired by
/// M. P. Loures, "Hierarchical UTM via Model Predictive Supervisory Control" (PPGEE/UFMG, 2026).
/// </summary>
/// <remarks>
/// Multiple heterogeneous UAVs execute mission cycles consisting of:
/// (1) traversing a shared urban airspace corridor (mutual exclusion specification E_A),
/// (2) performing a private sector task, and
/// (3) recharging at a shared charging station (mutual exclusion specification E_D),
/// with distinct flight/charging durations and power profiles per UAV class.
/// </remarks>
public sealed class AirspaceCorridorUtm : ISchedulingProblem, IModularSchedulingProblem,
    IEnergyAwareProblem, IResourceMappedProblem, IMultiProductProblem
{
    private static readonly (string Name, float CorridorTime, float TaskTime, float ChargeTime, double PowerRate)[] DefaultFleet =
    [
        ("FastUav", 4f, 6f, 3f, 2.2),
        ("HeavyUav", 7f, 8f, 5f, 3.6),
        ("ScoutUav", 5f, 5f, 2.5f, 1.8),
        ("RelayUav", 6f, 7f, 4f, 2.8)
    ];

    private readonly ModularSupervisorEngine _engine;
    private readonly Lazy<Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>>>? _transitions;
    private readonly DFA? _supervisor;
    private readonly List<AbstractEvent> _events = new();
    private readonly List<ProductType> _productTypes = new();
    private readonly Dictionary<string, ProductType> _productLookup = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Creates a heterogeneous multi-UAV airspace corridor problem.
    /// </summary>
    /// <param name="uavCount">Number of heterogeneous UAVs (default 3, supported range 2..4).</param>
    /// <param name="buildMonolithic">Whether to synthesize the monolithic supervisor eagerly (default true).</param>
    public AirspaceCorridorUtm(int uavCount = 3, bool buildMonolithic = true)
    {
        if (uavCount < 2 || uavCount > DefaultFleet.Length)
            throw new ArgumentOutOfRangeException(nameof(uavCount), $"UAV count must be between 2 and {DefaultFleet.Length}.");

        UavCount = uavCount;

        var plants = new List<DFA>();
        var specs = new List<DFA>();
        var operations = new List<ResourceOperation>();
        var timeTable = new List<(AbstractEvent Start, AbstractEvent End, float Duration)>();
        var powerRates = new Dictionary<string, double>();
        var eventCosts = new Dictionary<AbstractEvent, double>();

        var enterCorridor = new AbstractEvent[uavCount];
        var exitCorridor = new AbstractEvent[uavCount];
        var startCharge = new AbstractEvent[uavCount];
        var finishCharge = new AbstractEvent[uavCount];

        for (int i = 0; i < uavCount; i++)
        {
            int id = i + 1;
            var spec = DefaultFleet[i];

            var cEnter = new Event($"u{id}_corridor_in", Controllability.Controllable);
            var cExit = new Event($"u{id}_corridor_out", Controllability.Uncontrollable);
            var tStart = new Event($"u{id}_task_start", Controllability.Controllable);
            var tEnd = new Event($"u{id}_task_done", Controllability.Uncontrollable);
            var chStart = new Event($"u{id}_charge_in", Controllability.Controllable);
            var chEnd = new Event($"u{id}_charge_out", Controllability.Uncontrollable);

            enterCorridor[i] = cEnter;
            exitCorridor[i] = cExit;
            startCharge[i] = chStart;
            finishCharge[i] = chEnd;

            _events.AddRange(new[] { cEnter, cExit, tStart, tEnd, chStart, chEnd });

            var idle = new ExpandedState($"U{id}_Idle", 0, Marking.Marked);
            var inCorridor = new ExpandedState($"U{id}_Corridor", 1);
            var atSector = new ExpandedState($"U{id}_Sector", 0);
            var inTask = new ExpandedState($"U{id}_Task", 1);
            var lowBattery = new ExpandedState($"U{id}_LowBat", 0);
            var charging = new ExpandedState($"U{id}_Charging", 1);

            var plant = new DFA(new Transition[]
            {
                (idle, cEnter, inCorridor),
                (inCorridor, cExit, atSector),
                (atSector, tStart, inTask),
                (inTask, tEnd, lowBattery),
                (lowBattery, chStart, charging),
                (charging, chEnd, idle)
            }, idle, $"UAV{id}");
            plants.Add(plant);

            string resource = $"UAV{id}";
            operations.Add(new ResourceOperation(resource, $"Corridor{id}", cEnter, cExit, spec.CorridorTime));
            operations.Add(new ResourceOperation(resource, $"PrivateTask{id}", tStart, tEnd, spec.TaskTime));
            operations.Add(new ResourceOperation(resource, $"Charge{id}", chStart, chEnd, spec.ChargeTime));

            timeTable.Add((cEnter, cExit, spec.CorridorTime));
            timeTable.Add((tStart, tEnd, spec.TaskTime));
            timeTable.Add((chStart, chEnd, spec.ChargeTime));

            powerRates[resource] = spec.PowerRate;
            eventCosts[cEnter] = 0.6 + 0.1 * i;
            eventCosts[tStart] = 0.5 + 0.1 * i;
            eventCosts[chStart] = 0.2;

            var counts = new Dictionary<AbstractEvent, uint>
            {
                [cEnter] = 1,
                [tStart] = 1,
                [chStart] = 1
            };
            var productType = new ProductType(spec.Name, counts, 6);
            _productTypes.Add(productType);
            _productLookup[spec.Name] = productType;
        }

        // Specification E_A: Shared urban airspace corridor mutual exclusion (capacity 1)
        var corridorFree = new ExpandedState("Corridor_Free", 0, Marking.Marked);
        var corridorTransitions = new List<Transition>();
        for (int i = 0; i < uavCount; i++)
        {
            var occupied = new ExpandedState($"Corridor_U{i + 1}", 0);
            corridorTransitions.Add((corridorFree, enterCorridor[i], occupied));
            corridorTransitions.Add((occupied, exitCorridor[i], corridorFree));
        }
        specs.Add(new DFA(corridorTransitions, corridorFree, "CorridorMutex"));

        // Specification E_D: Shared charging station mutual exclusion (capacity 1)
        var chargerFree = new ExpandedState("Charger_Free", 0, Marking.Marked);
        var chargerTransitions = new List<Transition>();
        for (int i = 0; i < uavCount; i++)
        {
            var occupied = new ExpandedState($"Charger_U{i + 1}", 0);
            chargerTransitions.Add((chargerFree, startCharge[i], occupied));
            chargerTransitions.Add((occupied, finishCharge[i], chargerFree));
        }
        specs.Add(new DFA(chargerTransitions, chargerFree, "ChargingStationMutex"));

        Plants = plants.AsReadOnly();
        Specifications = specs.AsReadOnly();
        Events = _events.AsReadOnly();
        ProductTypes = _productTypes.AsReadOnly();
        Depth = uavCount * 6;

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
        EnergyProfile = new EnergyProfile(eventCosts, powerRates, IdlePowerRate: 0.4, DefaultActivePowerRate: 2.5);
    }

    /// <summary>Gets the number of heterogeneous UAVs in this scenario.</summary>
    public int UavCount { get; }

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
    public IReadOnlyList<ProductType> ProductTypes { get; }

    /// <inheritdoc/>
    public Restriction InitialRestrition(int products)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(products);
        return new Restriction(_events.Where(e => e.IsControllable).Select(e => (e, (uint)products)));
    }

    /// <inheritdoc/>
    public Restriction InitialModularRestriction(int products) => InitialRestrition(products);

    /// <inheritdoc/>
    public ISet<AbstractEvent> GetEnabledEvents(ModularState state) => _engine.GetEnabledEvents(state);

    /// <inheritdoc/>
    public bool TryTransition(ModularState state, AbstractEvent e, out ModularState? nextState) =>
        _engine.TryTransition(state, e, out nextState);

    /// <inheritdoc/>
    public Restriction InitialRestriction(IReadOnlyDictionary<string, int> productQuantities)
    {
        ArgumentNullException.ThrowIfNull(productQuantities);
        var counts = _events.Where(e => e.IsControllable).ToDictionary(e => e, _ => 0u);

        foreach (var (name, quantity) in productQuantities)
        {
            if (!_productLookup.TryGetValue(name, out var type))
                throw new ArgumentException($"Unknown UAV product type '{name}'.", nameof(productQuantities));
            if (quantity < 0)
                throw new ArgumentOutOfRangeException(nameof(productQuantities), $"Quantity for '{name}' cannot be negative.");

            foreach (var (ev, perUnit) in type.ControllableEventCounts)
                counts[ev] += perUnit * (uint)quantity;
        }

        return new Restriction(counts);
    }

    /// <inheritdoc/>
    public int ComputeDepth(IReadOnlyDictionary<string, int> productQuantities)
    {
        ArgumentNullException.ThrowIfNull(productQuantities);
        int depth = 0;
        foreach (var (name, quantity) in productQuantities)
        {
            if (!_productLookup.TryGetValue(name, out var type))
                throw new ArgumentException($"Unknown UAV product type '{name}'.", nameof(productQuantities));
            if (quantity < 0)
                throw new ArgumentOutOfRangeException(nameof(productQuantities), $"Quantity for '{name}' cannot be negative.");
            depth += type.EventDepth * quantity;
        }
        return depth;
    }
}
