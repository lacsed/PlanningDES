using System;
using System.Collections.Generic;
using System.Linq;
using PlanningDES.Problems;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Core;

/// <summary>Collects automata and scheduling metadata. Supervisor synthesis is opt-in.</summary>
public sealed class SchedulingProblemBuilder
{
    private readonly List<DFA> _plants = [];
    private readonly List<DFA> _specs = [];
    private readonly List<ResourceOperation> _operations = [];
    private readonly Dictionary<(AbstractEvent Start, AbstractEvent End), float> _durations = [];
    private readonly Dictionary<string, (double Working, double Idle)> _power = [];
    private readonly Dictionary<string, double> _weights = [];
    private readonly List<(ProductType Product, bool InferDepth)> _products = [];
    private readonly Dictionary<AbstractEvent, float> _releases = [];
    private readonly Dictionary<string, float> _dueDates = [];
    private string? _name;
    private DFA? _supervisor;
    private IReadOnlyList<DFA> _locals = [];
    private bool _synthesizeMonolithic;
    private bool _synthesizeLocal;
    private EnergyProfile? _energy;
    private Restriction? _restriction;
    private AbstractState? _target;
    private IGoalCondition<AbstractState>? _goal;
    private int? _depth;

    public SchedulingProblemBuilder WithName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _name = name;
        return this;
    }

    public SchedulingProblemBuilder AddPlant(DFA plant)
    {
        _plants.Add(plant ?? throw new ArgumentNullException(nameof(plant)));
        return this;
    }

    public SchedulingProblemBuilder AddPlants(IEnumerable<DFA> plants)
    {
        foreach (var plant in plants) AddPlant(plant);
        return this;
    }

    public SchedulingProblemBuilder AddSpecification(DFA spec)
    {
        _specs.Add(spec ?? throw new ArgumentNullException(nameof(spec)));
        return this;
    }

    public SchedulingProblemBuilder AddSpecifications(IEnumerable<DFA> specs)
    {
        foreach (var spec in specs) AddSpecification(spec);
        return this;
    }

    public SchedulingProblemBuilder WithMonolithicSupervisor(DFA supervisor)
    {
        _supervisor = supervisor ?? throw new ArgumentNullException(nameof(supervisor));
        return this;
    }

    public SchedulingProblemBuilder SynthesizeMonolithic(bool enabled = true)
    {
        _synthesizeMonolithic = enabled;
        return this;
    }

    public SchedulingProblemBuilder WithLocalSupervisors(IEnumerable<DFA> supervisors)
    {
        _locals = supervisors.ToList().AsReadOnly();
        return this;
    }

    public SchedulingProblemBuilder SynthesizeLocalModular(bool enabled = true)
    {
        _synthesizeLocal = enabled;
        return this;
    }

    /// <summary>Explicit timing overrides the nominal duration of a matching resource operation.</summary>
    public SchedulingProblemBuilder WithEventDuration(AbstractEvent startEvent, AbstractEvent endEvent, float duration)
    {
        ValidateDuration(duration);
        _durations[(startEvent, endEvent)] = duration;
        return this;
    }

    public SchedulingProblemBuilder WithEventDurations(IEnumerable<(AbstractEvent Start, AbstractEvent End, float Duration)> durations)
    {
        foreach (var (start, end, duration) in durations) WithEventDuration(start, end, duration);
        return this;
    }

    public SchedulingProblemBuilder WithResourceOperation(string resourceName, string taskName,
        AbstractEvent startEvent, AbstractEvent endEvent, float duration)
    {
        ValidateDuration(duration);
        _operations.Add(new(resourceName, taskName, startEvent, endEvent, duration));
        return this;
    }

    public SchedulingProblemBuilder WithResourceMap(ResourceMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        _operations.Clear();
        _operations.AddRange(map.Operations);
        return this;
    }

    public SchedulingProblemBuilder WithEnergyProfile(EnergyProfile profile)
    {
        _energy = profile ?? throw new ArgumentNullException(nameof(profile));
        return this;
    }

    /// <summary>Overrides working power and adds the resource's idle contribution to the system idle rate.</summary>
    public SchedulingProblemBuilder WithResourcePower(string resource, double workingPower, double idlePower = 0.0)
    {
        _power[resource] = (workingPower, idlePower);
        return this;
    }

    public SchedulingProblemBuilder AddProductType(ProductType productType) => AddProductType(productType, 1.0);

    public SchedulingProblemBuilder AddProductType(ProductType productType, double weight)
    {
        ArgumentNullException.ThrowIfNull(productType);
        _weights.Add(productType.Name, weight);
        _products.Add((productType, false));
        return this;
    }

    /// <summary>Infers depth from the requested events and their timed completions at build time.</summary>
    public SchedulingProblemBuilder AddProductType(string name, IReadOnlyDictionary<AbstractEvent, uint> eventCounts,
        double weight = 1.0)
    {
        ArgumentNullException.ThrowIfNull(eventCounts);
        _weights.Add(name, weight);
        _products.Add((new ProductType(name, eventCounts, 0), true));
        return this;
    }

    public SchedulingProblemBuilder WithBaseRestriction(Restriction restriction)
    {
        _restriction = restriction ?? throw new ArgumentNullException(nameof(restriction));
        return this;
    }

    public SchedulingProblemBuilder WithBaseRestriction(IEnumerable<(AbstractEvent Event, uint Count)> counts) =>
        WithBaseRestriction(new Restriction(counts));

    public SchedulingProblemBuilder WithTargetState(AbstractState targetState)
    {
        _target = targetState ?? throw new ArgumentNullException(nameof(targetState));
        return this;
    }

    public SchedulingProblemBuilder WithGoalCondition(IGoalCondition<AbstractState> goal)
    {
        _goal = goal ?? throw new ArgumentNullException(nameof(goal));
        return this;
    }

    public SchedulingProblemBuilder WithReleaseDate(AbstractEvent e, float releaseTime)
    {
        _releases[e] = releaseTime;
        return this;
    }

    public SchedulingProblemBuilder WithDueDate(string productOrEvent, float dueDate)
    {
        _dueDates[productOrEvent] = dueDate;
        return this;
    }

    public SchedulingProblemBuilder WithDepth(int depth)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(depth);
        _depth = depth;
        return this;
    }

    /// <summary>Snapshots the configuration, synthesizing only missing, requested supervisors.</summary>
    public GenericSchedulingProblem Build()
    {
        var plants = _plants.ToList().AsReadOnly();
        var specs = _specs.ToList().AsReadOnly();
        var supervisor = _supervisor;
        if (_synthesizeMonolithic && supervisor is null)
            supervisor = DFA.MonolithicSupervisor(plants, specs, true);
        var locals = _locals;
        if (_synthesizeLocal && locals.Count == 0)
            locals = DFA.LocalModularSupervisor(plants, specs).ToList().AsReadOnly();

        var timings = _durations.ToDictionary();
        foreach (var op in _operations)
        {
            ValidateDuration(op.NominalDuration);
            timings.TryAdd((op.StartEvent, op.EndEvent), op.NominalDuration);
        }
        var events = plants.Concat(specs).Concat(locals).SelectMany(dfa => dfa.Events)
            .Concat(supervisor?.Events ?? [])
            .Concat(timings.Keys.SelectMany(pair => new[] { pair.Start, pair.End }))
            .Concat(_products.SelectMany(item => item.Product.ControllableEventCounts.Keys))
            .Concat(_restriction?.Counts.Keys ?? []).Concat(_releases.Keys)
            .Distinct().ToList().AsReadOnly();
        var scheduler = new Scheduler(events.Select(e => (e, e.IsControllable ? 0f : float.PositiveInfinity)),
            timings.Select(pair => (pair.Key.Start, pair.Key.End, pair.Value)));

        var starts = timings.Keys.Select(pair => pair.Start).ToHashSet();
        int InferDepth(IReadOnlyDictionary<AbstractEvent, uint> counts)
        {
            // A start may have alternative ends. Count one finish, unless ends are already explicit.
            bool includesEnds = counts.Keys.Any(e => !e.IsControllable);
            return counts.Sum(pair => checked((int)pair.Value * (!includesEnds && starts.Contains(pair.Key) ? 2 : 1)));
        }

        var products = _products.Select(item => item.Product with
        {
            ControllableEventCounts = item.Product.ControllableEventCounts.ToDictionary().AsReadOnly(),
            EventDepth = item.InferDepth ? InferDepth(item.Product.ControllableEventCounts) : item.Product.EventDepth
        }).ToList().AsReadOnly();
        var batch = _restriction ?? (products.Count == 0 ? new Restriction(events)
            : ProductionOrder.Counts(products, products.ToDictionary(p => p.Name, _ => 1)));
        int depth = _depth ?? (_restriction is null && products.Count > 0
            ? products.Sum(p => p.EventDepth) : InferDepth(batch.Counts));
        return new GenericSchedulingProblem(_name ?? supervisor?.Name ?? "GenericSchedulingProblem",
            plants, specs, supervisor, locals, events, scheduler, batch, depth, _target, _goal,
            new ResourceMap(_operations), CreateEnergyProfile(), products, _weights.ToDictionary().AsReadOnly(),
            _releases.ToDictionary().AsReadOnly(), _dueDates.ToDictionary().AsReadOnly());
    }

    private EnergyProfile CreateEnergyProfile()
    {
        var costs = _energy?.EventEnergyCosts.ToDictionary() ?? [];
        var rates = _energy?.ActivePowerRates.ToDictionary() ?? [];
        foreach (var (resource, power) in _power) rates[resource] = power.Working;
        return new EnergyProfile(costs.AsReadOnly(), rates.AsReadOnly(),
            (_energy?.IdlePowerRate ?? 0) + _power.Values.Sum(p => p.Idle), _energy?.DefaultActivePowerRate ?? 1);
    }

    private static void ValidateDuration(float duration)
    {
        if (!float.IsFinite(duration) || duration < 0) throw new ArgumentOutOfRangeException(nameof(duration));
    }
}
