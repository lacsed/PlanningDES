using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Problems;

/// <summary>The LACSED flexible manufacturing system with plain and painted assemblies.</summary>
public class FlexibleManufacturingSystem : ISchedulingProblem, IModularSchedulingProblem, IMultiProductProblem,
    IEnergyAwareProblem, IResourceMappedProblem
{
    private readonly FactoryModel _model;

    /// <summary>Original numeric event lookup, including robot completion 30.</summary>
    public readonly Dictionary<int, AbstractEvent> _e;

    /// <summary>Creates the eight plants and their interconnecting buffers.</summary>
    public FlexibleManufacturingSystem()
    {
        _e = FactoryModel.NumberedEvents([
            11, 12, 21, 22, 41, 42, 51, 52, 53, 54, 31, 32, 33, 34, 35, 36, 37, 38, 39, 30,
            61, 63, 65, 64, 66, 71, 72, 73, 74, 81, 82
        ]);
        Events = _e.Values.ToList();
        var s = FactoryModel.States(4, 0);
        DFA Plant(string name, params (int from, int trigger, int to)[] arcs)
        {
            var p = FactoryModel.States(6, 1);
            return new DFA(arcs.Select(a => new Transition(p[a.from], _e[a.trigger], p[a.to])), p[0], name);
        }
        DFA Buffer(string name, params (int from, int trigger, int to)[] arcs) =>
            new(arcs.Select(a => new Transition(s[a.from], _e[a.trigger], s[a.to])), s[0], name);

        var c1 = Plant("C1", (0, 11, 1), (1, 12, 0));
        var c2 = Plant("C2", (0, 21, 1), (1, 22, 0));
        var lathe = Plant("Lathe", (0, 41, 1), (1, 42, 0));
        var pd = Plant("PD", (0, 81, 1), (1, 82, 0));
        var mill = Plant("Mill", (0, 51, 1), (1, 52, 0), (0, 53, 2), (2, 54, 0));
        var c3 = Plant("C3", (0, 71, 1), (1, 72, 0), (0, 73, 2), (2, 74, 0));
        var robot = Plant("Robot", (0, 31, 1), (1, 32, 0), (0, 33, 2), (2, 34, 0), (0, 35, 3),
            (3, 36, 0), (0, 37, 4), (4, 38, 0), (0, 39, 5), (5, 30, 0));
        var am = Plant("AM", (0, 61, 1), (1, 63, 2), (1, 65, 3), (2, 64, 0), (3, 66, 0));

        var b1 = Buffer("B1", (0, 12, 1), (1, 31, 0));
        var b2 = Buffer("B2", (0, 22, 1), (1, 33, 0));
        var b3 = Buffer("B3", (0, 32, 1), (1, 41, 0), (0, 42, 2), (2, 35, 0));
        var b4 = Buffer("B4", (0, 34, 1), (1, 51, 0), (1, 53, 0), (0, 52, 2), (2, 37, 0),
            (0, 54, 3), (3, 39, 0));
        var b5 = Buffer("B5", (0, 36, 1), (1, 61, 0));
        var b6 = Buffer("B6", (0, 38, 1), (1, 63, 0));
        var b7 = Buffer("B7", (0, 30, 1), (1, 71, 0), (0, 74, 2), (2, 65, 0));
        var b8 = Buffer("B8", (0, 72, 1), (1, 81, 0), (0, 82, 2), (2, 73, 0));

        // B7 and B8 must coordinate the outbound and return trips to the paint device.
        DFA[] plants = [c1, c2, lathe, pd, mill, c3, robot, am];
        var locals = FactoryModel.SynthesizeLocals(plants, [b1, b2, b3, b4, b5, b6, b7.ParallelCompositionWith(b8)]);
        _model = new FactoryModel(plants, [b1, b2, b3, b4, b5, b6, b7, b8], Operations(),
            new() { ["C1"] = 0.5, ["C2"] = 0.5, ["Lathe"] = 2, ["Mill"] = 2.5, ["Robot"] = 1,
                ["AM"] = 1.8, ["C3"] = 0.5, ["PD"] = 1.5 },
            // Preserve the original component order of monolithic compound states.
            monolithicPlants: [c1, c2, lathe, mill, robot, am, c3, pd], localSupervisors: locals);

        // Both products need a base and a second component. AM setup (61) has no separate finish event.
        ProductType Recipe(string name, params int[] starts) =>
            new(name, starts.ToDictionary(n => _e[n], _ => 1u).AsReadOnly(), 2 * starts.Length - 1);
        ProductTypes = [
            Recipe("ProductA", 11, 21, 31, 33, 35, 37, 41, 51, 61, 63),
            Recipe("ProductB", 11, 21, 31, 33, 35, 39, 41, 53, 61, 65, 71, 73, 81)
        ];
    }

    private ResourceMap Operations()
    {
        ResourceOperation Op(string resource, string task, int start, int end, float time) =>
            new(resource, task, _e[start], _e[end], time);
        return new ResourceMap([
            Op("C1", "Feed base", 11, 12, 25), Op("C2", "Feed component", 21, 22, 25),
            Op("Robot", "Load lathe", 31, 32, 21), Op("Robot", "Load mill", 33, 34, 19),
            Op("Robot", "Transfer base", 35, 36, 16), Op("Robot", "Transfer plain component", 37, 38, 24),
            Op("Robot", "Transfer to C3", 39, 30, 20), Op("Lathe", "Turn base", 41, 42, 30),
            Op("Mill", "Mill A", 51, 52, 38), Op("Mill", "Mill B", 53, 54, 32),
            Op("AM", "Prepare A", 61, 63, 15), Op("AM", "Prepare B", 61, 65, 15),
            Op("AM", "Assemble A", 63, 64, 25), Op("AM", "Assemble B", 65, 66, 25),
            Op("C3", "To paint", 71, 72, 25), Op("C3", "From paint", 73, 74, 25),
            Op("PD", "Paint", 81, 82, 24)
        ]);
    }

    /// <summary>One legacy batch contains one ProductA (19 events) and one ProductB (25 events).</summary>
    public int Depth => 44;

    /// <summary>Returns the original counts for equal quantities of ProductA and ProductB.</summary>
    public Restriction InitialRestrition(int products) => new(_e.OrderBy(pair => pair.Key)
        .Select(pair => pair.Value).Where(e => e.IsControllable)
        .Select(e => (e, (uint)(products * ProductTypes.Count(p => p.ControllableEventCounts.ContainsKey(e))))));

    /// <inheritdoc/>
    public IReadOnlyList<ProductType> ProductTypes { get; }

    /// <inheritdoc/>
    public Restriction InitialRestriction(IReadOnlyDictionary<string, int> productQuantities) =>
        ProductionOrder.Counts(ProductTypes, productQuantities);

    /// <inheritdoc/>
    public int ComputeDepth(IReadOnlyDictionary<string, int> productQuantities) =>
        ProductionOrder.Depth(ProductTypes, productQuantities);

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

/// <summary>Combines product recipes, treating omitted product types as zero units.</summary>
internal static class ProductionOrder
{
    private static IEnumerable<(ProductType product, int quantity)> Items(IReadOnlyList<ProductType> types,
        IReadOnlyDictionary<string, int> quantities)
    {
        ArgumentNullException.ThrowIfNull(quantities);
        foreach (var (name, quantity) in quantities)
        {
            var product = types.FirstOrDefault(p => p.Name == name)
                ?? throw new ArgumentException($"Unknown product '{name}'.", nameof(quantities));
            ArgumentOutOfRangeException.ThrowIfNegative(quantity);
            yield return (product, quantity);
        }
    }

    internal static Restriction Counts(IReadOnlyList<ProductType> types, IReadOnlyDictionary<string, int> quantities)
    {
        var counts = new Dictionary<AbstractEvent, uint>();
        foreach (var (product, quantity) in Items(types, quantities))
            foreach (var (e, count) in product.ControllableEventCounts)
                counts[e] = checked(counts.GetValueOrDefault(e) + count * (uint)quantity);
        return new Restriction(counts);
    }

    internal static int Depth(IReadOnlyList<ProductType> types, IReadOnlyDictionary<string, int> quantities) =>
        Items(types, quantities).Sum(item => checked(item.product.EventDepth * item.quantity));
}
