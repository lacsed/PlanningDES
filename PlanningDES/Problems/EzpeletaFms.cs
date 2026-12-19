using System.Collections.Generic;
using System.Linq;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Problems;

/// <summary>Compact two-route version of the Ezpeleta, Colom and Martínez (1995) FMS benchmark.</summary>
/// <remarks>
/// P1 follows R1–M1–R2–M2–R3; P2 follows R3–M4–R2–M3–R1. A single circulating
/// part per route bounds work in progress, with a waiting place between successive operations.
/// The two routes can overlap but cannot occupy the same robot at once. Durations (seconds)
/// and normalized power rates are illustrative, not measurements from the original Petri net.
/// </remarks>
public class EzpeletaFms : ISchedulingProblem, IModularSchedulingProblem, IMultiProductProblem,
    IEnergyAwareProblem, IResourceMappedProblem
{
    private readonly FactoryModel _model;

    /// <summary>Creates the three shared robots, four machines and two capacity-one route specifications.</summary>
    /// <param name="buildMonolithicSupervisor">If false, defer global synthesis until a monolithic member is read.</param>
    public EzpeletaFms(bool buildMonolithicSupervisor = true)
    {
        var p1 = Route("P1", ("R1", 2), ("M1", 10), ("R2", 3), ("M2", 8), ("R3", 2));
        var p2 = Route("P2", ("R3", 2), ("M4", 9), ("R2", 3), ("M3", 12), ("R1", 2));
        var map = new ResourceMap(p1.Concat(p2));
        Events = map.Operations.SelectMany(op => new[] { op.StartEvent, op.EndEvent }).ToArray();
        ProductTypes = [Product("P1", p1), Product("P2", p2)];
        string[] resources = ["R1", "R2", "R3", "M1", "M2", "M3", "M4"];
        var plants = resources.Select(name => Resource(name, map.ByResourceName[name]));
        _model = new FactoryModel(plants, [CapacityOne("P1", p1), CapacityOne("P2", p2)], map,
            new() { ["R1"] = 1, ["R2"] = 1.2, ["R3"] = 1, ["M1"] = 2, ["M2"] = 2.5, ["M3"] = 2, ["M4"] = 2.5 },
            buildMonolithicSupervisor: buildMonolithicSupervisor);
    }

    private static ResourceOperation[] Route(string product, params (string resource, float seconds)[] steps) =>
        steps.Select(step => new ResourceOperation(step.resource, product,
            new Event($"{product}.{step.resource}.start", Controllability.Controllable),
            new Event($"{product}.{step.resource}.end", Controllability.Uncontrollable), step.seconds)).ToArray();

    private static ProductType Product(string name, ResourceOperation[] route) =>
        new(name, route.ToDictionary(op => op.StartEvent, _ => 1u).AsReadOnly(), 2 * route.Length);

    private static DFA Resource(string name, IEnumerable<ResourceOperation> operations)
    {
        var idle = new ExpandedState("Idle", 0, Marking.Marked);
        var transitions = new List<Transition>();
        foreach (var op in operations)
        {
            // Remember the part in service so a robot cannot complete the other route's move.
            var busy = new ExpandedState(op.TaskName, 1);
            transitions.Add((idle, op.StartEvent, busy));
            transitions.Add((busy, op.EndEvent, idle));
        }
        return new DFA(transitions, idle, name);
    }

    private static DFA CapacityOne(string name, ResourceOperation[] route)
    {
        // Only the last completion returns the admission token to this route.
        var states = FactoryModel.States(2 * route.Length, 0);
        var transitions = new List<Transition>();
        for (int i = 0; i < route.Length; i++)
        {
            transitions.Add((states[2 * i], route[i].StartEvent, states[2 * i + 1]));
            transitions.Add((states[2 * i + 1], route[i].EndEvent, states[(2 * i + 2) % states.Length]));
        }
        return new DFA(transitions, states[0], name);
    }

    /// <summary>Number of events in one balanced batch (one P1 and one P2).</summary>
    public int Depth => ProductTypes.Sum(product => product.EventDepth);

    /// <summary>Requests the given number of balanced batches.</summary>
    public Restriction InitialRestrition(int products) =>
        InitialRestriction(new Dictionary<string, int> { ["P1"] = products, ["P2"] = products });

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
