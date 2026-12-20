using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Problems;

/// <summary>
/// Configurable Flexible Manufacturing System generator with N machines, M = N-1 intermediate buffers
/// of configurable capacity, and K product types with deterministic seeded processing times.
/// Ideal for scalability benchmarks across monolithic and local-modular supervisors.
/// </summary>
public sealed class ParametricFms : ISchedulingProblem, IModularSchedulingProblem,
    IEnergyAwareProblem, IResourceMappedProblem, IMultiProductProblem
{
    private readonly ModularSupervisorEngine _engine;
    private readonly Lazy<Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>>>? _transitions;
    private readonly DFA? _supervisor;
    private readonly Dictionary<string, ProductType> _productLookup;

    /// <summary>
    /// Generates a parametric FMS with <paramref name="machineCount"/> machines,
    /// intermediate buffers of capacity <paramref name="bufferCapacity"/>, and
    /// <paramref name="productTypes"/> distinct product types.
    /// </summary>
    public ParametricFms(
        int machineCount = 3,
        int bufferCapacity = 1,
        int productTypes = 2,
        bool buildMonolithic = true,
        int seed = 42)
    {
        if (machineCount < 2) throw new ArgumentOutOfRangeException(nameof(machineCount), "At least 2 machines required.");
        if (bufferCapacity < 1) throw new ArgumentOutOfRangeException(nameof(bufferCapacity), "Buffer capacity must be >= 1.");
        if (productTypes < 1) throw new ArgumentOutOfRangeException(nameof(productTypes), "At least 1 product type required.");

        MachineCount = machineCount;
        BufferCapacity = bufferCapacity;
        ProductTypeCount = productTypes;

        var rng = new Random(seed);
        var allEvents = new List<AbstractEvent>();
        var operations = new List<ResourceOperation>();
        var timeTable = new List<(AbstractEvent Start, AbstractEvent End, float Duration)>();
        var powerRates = new Dictionary<string, double>();
        var eventCosts = new Dictionary<AbstractEvent, double>();

        var starts = new AbstractEvent[productTypes, machineCount];
        var ends = new AbstractEvent[productTypes, machineCount];

        for (int p = 0; p < productTypes; p++)
        {
            for (int m = 0; m < machineCount; m++)
            {
                var s = new Event($"p{p + 1}_m{m + 1}_s", Controllability.Controllable);
                var e = new Event($"p{p + 1}_m{m + 1}_e", Controllability.Uncontrollable);
                starts[p, m] = s;
                ends[p, m] = e;
                allEvents.Add(s);
                allEvents.Add(e);

                float dur = rng.Next(2, 10);
                string resName = $"M{m + 1}";
                operations.Add(new ResourceOperation(resName, $"P{p + 1}_Op{m + 1}", s, e, dur));
                timeTable.Add((s, e, dur));
                eventCosts[s] = 0.5 + 0.1 * m;
            }
        }

        // Plant automaton per machine (shared across all K product types)
        var plants = new List<DFA>(machineCount);
        for (int m = 0; m < machineCount; m++)
        {
            string resName = $"M{m + 1}";
            powerRates[resName] = 4.0 + m * 1.25;

            var idle = new ExpandedState($"M{m + 1}_I", 0, Marking.Marked);
            var trans = new List<Transition>();
            for (int p = 0; p < productTypes; p++)
            {
                var busy = new ExpandedState($"M{m + 1}_P{p + 1}", 1);
                trans.Add((idle, starts[p, m], busy));
                trans.Add((busy, ends[p, m], idle));
            }
            plants.Add(new DFA(trans.ToArray(), idle, resName));
        }

        // Typed intermediate buffer specs per (productType, stage) guaranteeing deadlock-free modular synthesis
        var specs = new List<DFA>();
        for (int p = 0; p < productTypes; p++)
        {
            for (int m = 0; m < machineCount - 1; m++)
            {
                var states = FactoryModel.States(bufferCapacity + 1, 0);
                var trans = new List<Transition>();
                for (int c = 0; c < bufferCapacity; c++)
                {
                    trans.Add((states[c], ends[p, m], states[c + 1]));
                    trans.Add((states[c + 1], starts[p, m + 1], states[c]));
                }
                specs.Add(new DFA(trans.ToArray(), states[0], $"B_P{p + 1}_{m + 1}_{m + 2}"));
            }
        }

        // Product types for IMultiProductProblem
        var prodList = new List<ProductType>(productTypes);
        for (int p = 0; p < productTypes; p++)
        {
            var counts = new Dictionary<AbstractEvent, uint>();
            for (int m = 0; m < machineCount; m++)
            {
                counts[starts[p, m]] = 1;
                counts[ends[p, m]] = 1;
            }
            prodList.Add(new ProductType($"P{p + 1}", counts.AsReadOnly(), machineCount * 2));
        }

        ProductTypes = prodList.AsReadOnly();
        _productLookup = prodList.ToDictionary(pt => pt.Name, StringComparer.Ordinal);

        Plants = plants.AsReadOnly();
        Specifications = specs.AsReadOnly();
        Events = allEvents.AsReadOnly();
        Depth = productTypes * machineCount * 2;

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
            allEvents.Select(e => (e, e.IsControllable ? 0f : float.PositiveInfinity)),
            timeTable);
        EnergyProfile = new EnergyProfile(eventCosts, powerRates, IdlePowerRate: 0.5, DefaultActivePowerRate: 4.0);
    }

    /// <summary>Gets the number of machines N.</summary>
    public int MachineCount { get; }

    /// <summary>Gets the capacity of each intermediate buffer.</summary>
    public int BufferCapacity { get; }

    /// <summary>Gets the number of product types K.</summary>
    public int ProductTypeCount { get; }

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
        return new Restriction(Events.Select(e => (e, (uint)products)));
    }

    /// <inheritdoc/>
    public Restriction InitialModularRestriction(int products) => InitialRestrition(products);

    /// <inheritdoc/>
    public Restriction InitialRestriction(IReadOnlyDictionary<string, int> quantities)
    {
        ArgumentNullException.ThrowIfNull(quantities);
        var totals = Events.ToDictionary(e => e, _ => 0u);
        foreach (var (name, qty) in quantities)
        {
            if (qty < 0) throw new ArgumentOutOfRangeException(nameof(quantities), $"Negative quantity for {name}.");
            if (!_productLookup.TryGetValue(name, out var pt))
                throw new KeyNotFoundException($"Unknown product type '{name}'.");
            if (qty == 0) continue;
            foreach (var (ev, count) in pt.ControllableEventCounts)
                totals[ev] = checked(totals[ev] + count * (uint)qty);
        }
        return new Restriction(totals);
    }

    /// <inheritdoc/>
    public int ComputeDepth(IReadOnlyDictionary<string, int> quantities)
    {
        ArgumentNullException.ThrowIfNull(quantities);
        int depth = 0;
        foreach (var (name, qty) in quantities)
        {
            if (qty < 0) throw new ArgumentOutOfRangeException(nameof(quantities), $"Negative quantity for {name}.");
            if (!_productLookup.TryGetValue(name, out var pt))
                throw new KeyNotFoundException($"Unknown product type '{name}'.");
            depth = checked(depth + qty * (int)pt.ControllableEventCounts.Values.Aggregate(0u, (s, c) => checked(s + c)));
        }
        return depth;
    }

    /// <inheritdoc/>
    public ISet<AbstractEvent> GetEnabledEvents(ModularState state) => _engine.GetEnabledEvents(state);

    /// <inheritdoc/>
    public bool TryTransition(ModularState state, AbstractEvent e, out ModularState? nextState) =>
        _engine.TryTransition(state, e, out nextState);
}
