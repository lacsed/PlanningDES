using System;
using System.Collections.Generic;
using System.Linq;
using PlanningDES.Problems;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Core;

/// <summary>A snapshot of the supervisors and scheduling data supplied to a scheduling problem builder.</summary>
public sealed class GenericSchedulingProblem : ISchedulingProblem, IModularSchedulingProblem,
    IEnergyAwareProblem, IResourceMappedProblem, IMultiProductProblem
{
    private readonly Lazy<Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>>> _transitions;
    private readonly AbstractState? _targetState;
    private readonly ModularState? _initialModularState;
    private readonly Lazy<ModularSupervisorEngine>? _engine;

    internal GenericSchedulingProblem(string name, IReadOnlyList<DFA> plants, IReadOnlyList<DFA> specifications,
        DFA? supervisor, IReadOnlyList<DFA> localSupervisors, IReadOnlyList<AbstractEvent> events,
        Scheduler scheduler, Restriction baseRestriction, int depth, AbstractState? targetState,
        IGoalCondition<AbstractState>? goalCondition, ResourceMap resourceMap, EnergyProfile energyProfile,
        IReadOnlyList<ProductType> products, IReadOnlyDictionary<string, double> productWeights,
        IReadOnlyDictionary<AbstractEvent, float> releaseDates, IReadOnlyDictionary<string, float> dueDates)
    {
        Name = name;
        Plants = plants;
        Specifications = specifications;
        MonolithicSupervisor = supervisor;
        LocalSupervisors = localSupervisors;
        Events = events;
        InitialScheduler = scheduler;
        BaseRestriction = baseRestriction;
        Depth = depth;
        _targetState = targetState;
        GoalCondition = goalCondition;
        ResourceMap = resourceMap;
        EnergyProfile = energyProfile;
        ProductTypes = products;
        ProductWeights = productWeights;
        ReleaseDates = releaseDates;
        DueDates = dueDates;

        _transitions = new(() => Supervisor.Transitions.GroupBy(t => t.Origin)
            .ToDictionary(g => g.Key, g => g.ToDictionary(t => t.Trigger, t => t.Destination)));
        if (localSupervisors.Count > 0)
        {
            _initialModularState = new ModularState(localSupervisors.Select(s => s.InitialState).ToArray());
            _engine = new(() => new ModularSupervisorEngine(localSupervisors));
        }
    }

    public string Name { get; }
    public IReadOnlyList<DFA> Plants { get; }
    public IReadOnlyList<DFA> Specifications { get; }
    public IReadOnlyList<DFA> LocalSupervisors { get; }
    public DFA? MonolithicSupervisor { get; }
    public DFA Supervisor => MonolithicSupervisor ??
        throw new InvalidOperationException("No monolithic supervisor was supplied or synthesized.");
    public Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>> Transitions => _transitions.Value;
    public AbstractState InitialState => Supervisor.InitialState;
    public AbstractState TargetState => _targetState ?? InitialState;
    public IGoalCondition<AbstractState>? GoalCondition { get; }
    public IEnumerable<AbstractEvent> Events { get; }
    public Scheduler InitialScheduler { get; }
    public int Depth { get; }
    public ResourceMap ResourceMap { get; }
    public EnergyProfile EnergyProfile { get; }
    public Restriction BaseRestriction { get; }
    public IReadOnlyList<ProductType> ProductTypes { get; }
    public IReadOnlyDictionary<string, double> ProductWeights { get; }
    public IReadOnlyDictionary<AbstractEvent, float> ReleaseDates { get; }
    public IReadOnlyDictionary<string, float> DueDates { get; }

    /// <summary>Scales the base batch, which by default includes one unit of each product type.</summary>
    public Restriction InitialRestrition(int products)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(products);
        return BaseRestriction.Scale((uint)products);
    }

    public Restriction InitialModularRestriction(int products) => InitialRestrition(products);

    public Restriction RestrictionForProducts(IReadOnlyDictionary<string, int> productQuantities) =>
        ProductionOrder.Counts(ProductTypes, productQuantities);

    public Restriction InitialRestriction(IReadOnlyDictionary<string, int> productQuantities) =>
        RestrictionForProducts(productQuantities);

    public int ComputeDepth(IReadOnlyDictionary<string, int> productQuantities) =>
        ProductionOrder.Depth(ProductTypes, productQuantities);

    public ModularState InitialModularState => _initialModularState ??
        throw new InvalidOperationException("No local supervisors were supplied or synthesized.");
    public ModularState TargetModularState => InitialModularState;

    private ModularSupervisorEngine Engine => _engine?.Value ??
        throw new InvalidOperationException("No local supervisors were supplied or synthesized.");

    public ISet<AbstractEvent> GetEnabledEvents(ModularState state) => Engine.GetEnabledEvents(state);

    public bool TryTransition(ModularState state, AbstractEvent e, out ModularState? nextState) =>
        Engine.TryTransition(state, e, out nextState);
}
