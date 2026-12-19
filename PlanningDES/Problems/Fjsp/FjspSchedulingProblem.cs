using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Problems.Fjsp;

/// <summary>A blocking flexible job shop with one circulating part per job type.</summary>
/// <remarks>
/// Use <see cref="FjspTranslator.Translate"/> to select the supervisor representations.
/// Both modes allow alternative machines but veto starts that would force a job to deviate
/// from its fastest remaining route. This keeps the event counts feasible after every start.
/// </remarks>
public sealed class FjspSchedulingProblem : ISchedulingProblem, IModularSchedulingProblem,
    IMultiProductProblem, IEnergyAwareProblem, IResourceMappedProblem
{
    private readonly Dictionary<(int job, int op, int machine), ResourceOperation> _operations;
    private readonly HashSet<AbstractEvent> _continuation;
    private readonly Restriction _batch;
    private readonly ModularSupervisorEngine? _engine;
    private readonly ModularState? _initialModularState;
    private readonly Lazy<Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>>> _transitions;

    internal FjspSchedulingProblem(FjspInstance instance,
        Dictionary<(int job, int op, int machine), ResourceOperation> operations,
        IReadOnlyList<DFA> plants, IReadOnlyList<DFA> specifications, FjspTranslationOptions options)
    {
        Instance = instance;
        _operations = operations;
        Plants = plants;
        Specifications = specifications;
        ResourceMap = new ResourceMap(operations.Values);
        Events = operations.Values.SelectMany(op => new[] { op.StartEvent, op.EndEvent }).ToList().AsReadOnly();
        InitialScheduler = new Scheduler(Events.Select(e => (e, e.IsControllable ? 0f : float.PositiveInfinity)),
            operations.Values.Select(op => (op.StartEvent, op.EndEvent, op.NominalDuration)));
        var power = Enumerable.Range(1, instance.MachineCount).ToDictionary(m => $"M{m}", _ => 1.0);
        var costs = Events.ToDictionary(e => e, e => e.IsControllable ? 0.1 : 0.05);
        EnergyProfile = new EnergyProfile(costs.AsReadOnly(), power.AsReadOnly(), IdlePowerRate: 0.1);

        // A continuation may finish any task or advance an existing part, but cannot admit a new part.
        _continuation = Events.Where(e => !e.IsControllable).ToHashSet();
        var products = new List<ProductType>();
        foreach (var job in Jobs)
        {
            var counts = new Dictionary<AbstractEvent, uint>();
            foreach (var (j, i, choices) in job.Operations)
            {
                var fastest = choices.MinBy(option => option.ProcessingTime)!;
                var start = GetStartEvent(j, i, fastest.MachineId);
                counts.Add(start, 1);
                if (i > 0) _continuation.Add(start);
            }
            products.Add(new ProductType($"J{job.JobId}", counts.AsReadOnly(), checked(2 * counts.Count)));
        }
        ProductTypes = products.AsReadOnly();
        Depth = products.Sum(p => p.EventDepth);
        _batch = new Restriction(products.SelectMany(p => p.ControllableEventCounts.Keys));

        if (options.BuildMonolithicSupervisor)
            MonolithicSupervisor = FjspTranslator.BuildSupervisor(plants, specifications, _continuation,
                operations.Count > Depth / 2);
        _transitions = new(() => Supervisor.Transitions.GroupBy(t => t.Origin)
            .ToDictionary(g => g.Key, g => g.ToDictionary(t => t.Trigger, t => t.Destination)));

        if (options.BuildLocalModularSupervisors)
        {
            LocalSupervisors = FjspTranslator.BuildLocals(instance, operations, plants, specifications);
            _initialModularState = new ModularState(LocalSupervisors.Select(s => s.InitialState).ToArray());
            _engine = new ModularSupervisorEngine(LocalSupervisors);
        }
    }

    /// <summary>Gets the source job shop.</summary>
    public FjspInstance Instance { get; }

    /// <summary>Gets the routes, including every alternative regardless of the default restriction.</summary>
    public IReadOnlyList<FjspJob> Jobs => Instance.Jobs;

    /// <summary>Gets the controllable start of a particular machine option.</summary>
    public AbstractEvent GetStartEvent(int job, int op, int machine) => _operations[(job, op, machine)].StartEvent;

    /// <summary>Gets the uncontrollable completion of a particular machine option.</summary>
    public AbstractEvent GetFinishEvent(int job, int op, int machine) => _operations[(job, op, machine)].EndEvent;

    /// <summary>Gets the synthesized global supervisor, or null if global synthesis was disabled.</summary>
    public DFA? MonolithicSupervisor { get; }

    /// <inheritdoc/>
    public DFA Supervisor => MonolithicSupervisor ??
        throw new InvalidOperationException("Monolithic supervisor synthesis was disabled.");

    /// <inheritdoc/>
    public Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>> Transitions => _transitions.Value;

    /// <inheritdoc/>
    public AbstractState InitialState => Supervisor.InitialState;

    /// <inheritdoc/>
    public AbstractState TargetState => InitialState;

    /// <inheritdoc/>
    public IEnumerable<AbstractEvent> Events { get; }

    /// <inheritdoc/>
    public Scheduler InitialScheduler { get; }

    /// <inheritdoc/>
    public ResourceMap ResourceMap { get; }

    /// <inheritdoc/>
    public EnergyProfile EnergyProfile { get; }

    /// <summary>Gets the number of starts and finishes in one batch of all jobs.</summary>
    public int Depth { get; }

    /// <summary>Gets one product named J followed by the job identifier for each job.</summary>
    public IReadOnlyList<ProductType> ProductTypes { get; }

    /// <summary>Requests balanced batches on the fastest route, breaking ties in input order.</summary>
    public Restriction InitialRestrition(int products)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(products);
        return _batch.Scale((uint)products);
    }

    /// <inheritdoc/>
    public Restriction InitialRestriction(IReadOnlyDictionary<string, int> productQuantities) =>
        ProductionOrder.Counts(ProductTypes, productQuantities);

    /// <inheritdoc/>
    public int ComputeDepth(IReadOnlyDictionary<string, int> productQuantities) =>
        ProductionOrder.Depth(ProductTypes, productQuantities);

    /// <inheritdoc/>
    public IReadOnlyList<DFA> Plants { get; }

    /// <inheritdoc/>
    public IReadOnlyList<DFA> Specifications { get; }

    /// <summary>Machine controllers followed by job supervisors, or empty if local synthesis was disabled.</summary>
    /// <remarks>Use <see cref="GetEnabledEvents"/> and <see cref="TryTransition"/> for the cross-job deadlock check.</remarks>
    public IReadOnlyList<DFA> LocalSupervisors { get; } = [];

    /// <inheritdoc/>
    public ModularState InitialModularState => _initialModularState ??
        throw new InvalidOperationException("Local supervisor synthesis was disabled.");

    /// <inheritdoc/>
    public ModularState TargetModularState => InitialModularState;

    /// <inheritdoc/>
    public Restriction InitialModularRestriction(int products) => InitialRestrition(products);

    private ModularSupervisorEngine Engine => _engine ??
        throw new InvalidOperationException("Local supervisor synthesis was disabled.");

    /// <inheritdoc/>
    public ISet<AbstractEvent> GetEnabledEvents(ModularState state) => Engine.GetEnabledEvents(state)
        .Where(e => !e.IsControllable || TryTransition(state, e, out _)).ToHashSet();

    /// <inheritdoc/>
    public bool TryTransition(ModularState state, AbstractEvent e, out ModularState? nextState)
    {
        if (!Engine.TryTransition(state, e, out nextState)) return false;
        if (!e.IsControllable || CanComplete(nextState!)) return true;
        nextState = null;
        return false;
    }

    // Local nonblocking does not exclude a circular wait across jobs. Test the same fastest-route
    // condition as the global supervisor on demand, without building the full product graph.
    private bool CanComplete(ModularState state)
    {
        var pending = new Stack<ModularState>();
        var visited = new HashSet<ModularState>();
        pending.Push(state);
        while (pending.TryPop(out var current))
        {
            if (current.IsMarked) return true;
            if (!visited.Add(current)) continue;
            var enabled = Engine.GetEnabledEvents(current);
            // Completions only release resources or change busy to holding. They commute with
            // each other, so exploring one order suffices, independently of the actual clocks.
            var finish = enabled.FirstOrDefault(e => !e.IsControllable);
            if (finish is not null)
            {
                Engine.TryTransition(current, finish, out var completed);
                pending.Push(completed!);
                continue;
            }
            foreach (var e in enabled)
                if (_continuation.Contains(e) && Engine.TryTransition(current, e, out var next))
                    pending.Push(next!);
        }
        return false;
    }
}
