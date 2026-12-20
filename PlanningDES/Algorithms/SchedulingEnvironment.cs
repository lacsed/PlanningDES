using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;

namespace PlanningDES.Algorithms;

/// <summary>Outcome of a single step in <see cref="SchedulingEnvironment"/>.</summary>
public sealed record EnvironmentStepResult(
    float[] Observation,
    double Reward,
    bool Done,
    bool IsGoal,
    bool IsDeadEnd,
    float ElapsedTime,
    float DeltaTime,
    IReadOnlyList<AbstractEvent> ValidActions,
    bool[] ActionMask);

/// <summary>Encodes the current scheduling state, clocks, and remaining demand into a fixed-length numeric vector.</summary>
public interface IStateFeatureExtractor
{
    /// <summary>Returns the observation dimension for a given alphabet size.</summary>
    int GetFeatureDimension(int eventCount);

    /// <summary>Extracts a normalized feature vector from the current environment snapshot.</summary>
    float[] Extract(
        int stateIndex,
        int totalStates,
        Scheduler scheduler,
        Restriction remaining,
        Restriction initialRestriction,
        IReadOnlyList<AbstractEvent> orderedEvents,
        uint activeTasks,
        float maxDuration);
}

/// <summary>
/// Default fixed-length feature extractor producing:
/// [normalizedStateIndex, normalizedActiveTasks, totalRemainingFraction,
///  normalizedClocks[0..E-1], remainingFractions[0..E-1]].
/// </summary>
public sealed class DefaultStateFeatureExtractor : IStateFeatureExtractor
{
    /// <summary>Shared singleton instance.</summary>
    public static DefaultStateFeatureExtractor Instance { get; } = new();

    /// <inheritdoc/>
    public int GetFeatureDimension(int eventCount) => 3 + 2 * Math.Max(0, eventCount);

    /// <inheritdoc/>
    public float[] Extract(
        int stateIndex,
        int totalStates,
        Scheduler scheduler,
        Restriction remaining,
        Restriction initialRestriction,
        IReadOnlyList<AbstractEvent> orderedEvents,
        uint activeTasks,
        float maxDuration)
    {
        int n = orderedEvents.Count;
        var features = new float[3 + 2 * n];

        features[0] = totalStates > 1 ? Math.Clamp((float)stateIndex / (totalStates - 1), 0f, 1f) : 0f;
        features[1] = Math.Clamp(activeTasks / Math.Max(1f, n / 2f), 0f, 1f);
        uint initTotal = initialRestriction.TotalRemaining;
        features[2] = initTotal > 0 ? Math.Clamp((float)remaining.TotalRemaining / initTotal, 0f, 1f) : 0f;

        float denom = maxDuration > 0f && float.IsFinite(maxDuration) ? maxDuration : 1f;
        for (int i = 0; i < n; i++)
        {
            var ev = orderedEvents[i];
            float clock = scheduler[ev];
            features[3 + i] = float.IsFinite(clock) ? Math.Clamp(clock / denom, 0f, 1f) : 0f;

            uint initCount = initialRestriction[ev];
            features[3 + n + i] = initCount > 0 ? Math.Clamp((float)remaining[ev] / initCount, 0f, 1f) : 0f;
        }

        return features;
    }
}

/// <summary>
/// Gymnasium-style step-by-step scheduling environment supporting both monolithic and local-modular supervisors,
/// action masking, numeric feature extraction, and deep cloning for MCTS, Beam Search, and Deep RL.
/// </summary>
public sealed class SchedulingEnvironment
{
    private readonly ISchedulingProblem? _monolithicProblem;
    private readonly IModularSchedulingProblem? _modularProblem;
    private readonly IStateFeatureExtractor _featureExtractor;
    private readonly Dictionary<AbstractEvent, int> _eventToIndex;
    private readonly Dictionary<AbstractState, int>? _monolithicStateIndex;
    private readonly Dictionary<ModularState, int>? _modularStateIndex;
    private readonly double _invalidActionPenalty;
    private readonly double _deadEndPenalty;
    private readonly double _goalBonus;
    private readonly float _maxDuration;

    private AbstractState? _monolithicState;
    private ModularState? _modularState;
    private Restriction _initialRestriction;
    private readonly List<AbstractEvent> _executedSequence = new();

    /// <summary>Creates an environment over a monolithic (or dual monolithic/modular) scheduling problem.</summary>
    public SchedulingEnvironment(
        ISchedulingProblem problem,
        bool useModular = false,
        IStateFeatureExtractor? featureExtractor = null,
        double invalidActionPenalty = -1000.0,
        double deadEndPenalty = -1000.0,
        double goalBonus = 0.0)
    {
        ArgumentNullException.ThrowIfNull(problem);
        if (useModular)
        {
            if (problem is not IModularSchedulingProblem modular)
                throw new ArgumentException("Problem does not implement IModularSchedulingProblem.", nameof(problem));
            _modularProblem = modular;
            UseModular = true;
        }
        else
        {
            _monolithicProblem = problem;
            UseModular = false;
        }

        _featureExtractor = featureExtractor ?? DefaultStateFeatureExtractor.Instance;
        _invalidActionPenalty = invalidActionPenalty;
        _deadEndPenalty = deadEndPenalty;
        _goalBonus = goalBonus;

        OrderedEvents = (UseModular ? _modularProblem!.Events : _monolithicProblem!.Events)
            .Distinct()
            .OrderBy(e => e.ToString(), StringComparer.Ordinal)
            .ToArray();
        _eventToIndex = OrderedEvents.Select((e, i) => (e, i)).ToDictionary(x => x.e, x => x.i);

        var initScheduler = UseModular ? _modularProblem!.InitialScheduler : _monolithicProblem!.InitialScheduler;
        _maxDuration = ComputeMaxDuration(initScheduler);

        if (UseModular)
        {
            _modularStateIndex = new Dictionary<ModularState, int>();
            _modularState = _modularProblem!.InitialModularState;
            _modularStateIndex[_modularState] = 0;
            _initialRestriction = _modularProblem.InitialModularRestriction(1);
        }
        else
        {
            _monolithicStateIndex = _monolithicProblem!.Transitions.Keys
                .Select((s, i) => (s, i))
                .ToDictionary(x => x.s, x => x.i);
            _monolithicState = _monolithicProblem.InitialState;
            _initialRestriction = _monolithicProblem.InitialRestrition(1);
        }

        CurrentScheduler = initScheduler;
        CurrentRemaining = _initialRestriction;
        UpdateTerminalFlags();
    }

    /// <summary>Creates an environment directly over a modular-only scheduling problem.</summary>
    public SchedulingEnvironment(
        IModularSchedulingProblem modularProblem,
        IStateFeatureExtractor? featureExtractor = null,
        double invalidActionPenalty = -1000.0,
        double deadEndPenalty = -1000.0,
        double goalBonus = 0.0)
    {
        ArgumentNullException.ThrowIfNull(modularProblem);
        _modularProblem = modularProblem;
        UseModular = true;
        _featureExtractor = featureExtractor ?? DefaultStateFeatureExtractor.Instance;
        _invalidActionPenalty = invalidActionPenalty;
        _deadEndPenalty = deadEndPenalty;
        _goalBonus = goalBonus;

        OrderedEvents = modularProblem.Events
            .Distinct()
            .OrderBy(e => e.ToString(), StringComparer.Ordinal)
            .ToArray();
        _eventToIndex = OrderedEvents.Select((e, i) => (e, i)).ToDictionary(x => x.e, x => x.i);

        _maxDuration = ComputeMaxDuration(modularProblem.InitialScheduler);
        _modularStateIndex = new Dictionary<ModularState, int>();
        _modularState = modularProblem.InitialModularState;
        _modularStateIndex[_modularState] = 0;
        _initialRestriction = modularProblem.InitialModularRestriction(1);
        CurrentScheduler = modularProblem.InitialScheduler;
        CurrentRemaining = _initialRestriction;
        UpdateTerminalFlags();
    }

    private SchedulingEnvironment(SchedulingEnvironment source)
    {
        _monolithicProblem = source._monolithicProblem;
        _modularProblem = source._modularProblem;
        UseModular = source.UseModular;
        _featureExtractor = source._featureExtractor;
        OrderedEvents = source.OrderedEvents;
        _eventToIndex = source._eventToIndex;
        _monolithicStateIndex = source._monolithicStateIndex;
        _modularStateIndex = source._modularStateIndex is null ? null : new Dictionary<ModularState, int>(source._modularStateIndex);
        _invalidActionPenalty = source._invalidActionPenalty;
        _deadEndPenalty = source._deadEndPenalty;
        _goalBonus = source._goalBonus;
        _maxDuration = source._maxDuration;

        _monolithicState = source._monolithicState;
        _modularState = source._modularState;
        _initialRestriction = source._initialRestriction;
        CurrentScheduler = source.CurrentScheduler;
        CurrentRemaining = source.CurrentRemaining;
        IsDone = source.IsDone;
        IsGoal = source.IsGoal;
        IsDeadEnd = source.IsDeadEnd;
        StepCount = source.StepCount;
        _executedSequence.AddRange(source._executedSequence);
    }

    /// <summary>Gets whether the environment runs in local-modular supervisor mode.</summary>
    public bool UseModular { get; }

    /// <summary>Gets the canonical event list corresponding to action indices.</summary>
    public IReadOnlyList<AbstractEvent> OrderedEvents { get; }

    /// <summary>Gets the number of discrete actions.</summary>
    public int ActionCount => OrderedEvents.Count;

    /// <summary>Gets the fixed numeric observation dimension.</summary>
    public int ObservationDimension => _featureExtractor.GetFeatureDimension(OrderedEvents.Count);

    /// <summary>Gets the current elapsed simulation time.</summary>
    public float CurrentTime => CurrentScheduler.ElapsedTime;

    /// <summary>Gets the current scheduler snapshot.</summary>
    public Scheduler CurrentScheduler { get; private set; }

    /// <summary>Gets the current remaining event counts.</summary>
    public Restriction CurrentRemaining { get; private set; }

    /// <summary>Gets whether the episode has terminated (goal or dead-end).</summary>
    public bool IsDone { get; private set; }

    /// <summary>Gets whether the episode reached its target state with all demand satisfied.</summary>
    public bool IsGoal { get; private set; }

    /// <summary>Gets whether the episode terminated in a dead-end with no valid actions.</summary>
    public bool IsDeadEnd { get; private set; }

    /// <summary>Gets the number of valid steps executed since the last reset.</summary>
    public int StepCount { get; private set; }

    /// <summary>Gets the sequence of events executed since the last reset.</summary>
    public IReadOnlyList<AbstractEvent> ExecutedSequence => _executedSequence.AsReadOnly();

    /// <summary>Resets the environment for a batch of <paramref name="products"/> products.</summary>
    public float[] Reset(int products = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(products);
        var demand = UseModular
            ? _modularProblem!.InitialModularRestriction(products)
            : _monolithicProblem!.InitialRestrition(products);
        return Reset(demand);
    }

    /// <summary>Resets the environment with an explicit demand restriction.</summary>
    public float[] Reset(Restriction demand)
    {
        ArgumentNullException.ThrowIfNull(demand);
        _initialRestriction = demand;
        CurrentRemaining = demand;
        CurrentScheduler = UseModular ? _modularProblem!.InitialScheduler : _monolithicProblem!.InitialScheduler;
        if (UseModular) _modularState = _modularProblem!.InitialModularState;
        else _monolithicState = _monolithicProblem!.InitialState;

        StepCount = 0;
        _executedSequence.Clear();
        UpdateTerminalFlags();
        return GetObservation();
    }

    /// <summary>Returns all events simultaneously enabled by the supervisor, scheduler clocks, and remaining demand.</summary>
    public IReadOnlyList<AbstractEvent> GetValidActions()
    {
        if (IsDone) return Array.Empty<AbstractEvent>();

        var valid = new List<AbstractEvent>();
        if (UseModular)
        {
            var supEnabled = _modularProblem!.GetEnabledEvents(_modularState!);
            foreach (var ev in OrderedEvents)
            {
                if (supEnabled.Contains(ev) && CurrentScheduler.IsEnabled(ev) && IsAllowedByRestriction(ev))
                    valid.Add(ev);
            }
        }
        else if (_monolithicProblem!.Transitions.TryGetValue(_monolithicState!, out var nextMap))
        {
            foreach (var ev in OrderedEvents)
            {
                if (nextMap.ContainsKey(ev) && CurrentScheduler.IsEnabled(ev) && IsAllowedByRestriction(ev))
                    valid.Add(ev);
            }
        }

        return valid.AsReadOnly();
    }

    /// <summary>Returns a boolean mask aligned with <see cref="OrderedEvents"/> indicating currently valid actions.</summary>
    public bool[] GetActionMask()
    {
        var mask = new bool[OrderedEvents.Count];
        foreach (var ev in GetValidActions())
        {
            if (_eventToIndex.TryGetValue(ev, out int idx))
                mask[idx] = true;
        }
        return mask;
    }

    /// <summary>Executes the action at <paramref name="actionIndex"/>.</summary>
    public EnvironmentStepResult Step(int actionIndex)
    {
        if (actionIndex < 0 || actionIndex >= OrderedEvents.Count)
            throw new ArgumentOutOfRangeException(nameof(actionIndex));
        return Step(OrderedEvents[actionIndex]);
    }

    /// <summary>Executes event <paramref name="e"/> and returns the resulting observation, reward, and terminal flags.</summary>
    public EnvironmentStepResult Step(AbstractEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (IsDone)
        {
            return new EnvironmentStepResult(GetObservation(), 0.0, IsDone, IsGoal, IsDeadEnd,
                CurrentTime, 0f, Array.Empty<AbstractEvent>(), new bool[OrderedEvents.Count]);
        }

        if (!CurrentScheduler.IsEnabled(e) || !IsAllowedByRestriction(e))
        {
            var validNow = GetValidActions();
            return new EnvironmentStepResult(GetObservation(), _invalidActionPenalty, IsDone, IsGoal, IsDeadEnd,
                CurrentTime, 0f, validNow, BuildMask(validNow));
        }

        if (UseModular)
        {
            if (!_modularProblem!.TryTransition(_modularState!, e, out var nextModular) || nextModular is null)
            {
                var validNow = GetValidActions();
                return new EnvironmentStepResult(GetObservation(), _invalidActionPenalty, IsDone, IsGoal, IsDeadEnd,
                    CurrentTime, 0f, validNow, BuildMask(validNow));
            }
            _modularState = nextModular;
            if (!_modularStateIndex!.ContainsKey(nextModular))
                _modularStateIndex[nextModular] = _modularStateIndex.Count;
        }
        else
        {
            if (!_monolithicProblem!.Transitions.TryGetValue(_monolithicState!, out var nextMap)
                || !nextMap.TryGetValue(e, out var nextMono))
            {
                var validNow = GetValidActions();
                return new EnvironmentStepResult(GetObservation(), _invalidActionPenalty, IsDone, IsGoal, IsDeadEnd,
                    CurrentTime, 0f, validNow, BuildMask(validNow));
            }
            _monolithicState = nextMono;
        }

        float delta = CurrentScheduler[e];
        CurrentScheduler = CurrentScheduler.Update(e);
        if (CurrentRemaining.Counts.ContainsKey(e)) CurrentRemaining = CurrentRemaining.Update(e);
        StepCount++;
        _executedSequence.Add(e);

        UpdateTerminalFlags();

        double reward = -delta;
        if (IsGoal) reward += _goalBonus;
        else if (IsDeadEnd) reward += _deadEndPenalty;

        var validAfter = GetValidActions();
        return new EnvironmentStepResult(GetObservation(), reward, IsDone, IsGoal, IsDeadEnd,
            CurrentTime, delta, validAfter, BuildMask(validAfter));
    }

    /// <summary>Extracts the current fixed-length numeric observation vector.</summary>
    public float[] GetObservation()
    {
        int stateIdx;
        int totalStates;
        uint activeTasks;

        if (UseModular)
        {
            stateIdx = _modularStateIndex!.TryGetValue(_modularState!, out int idx) ? idx : 0;
            totalStates = Math.Max(1, _modularStateIndex.Count);
            activeTasks = _modularState!.ActiveTasks;
        }
        else
        {
            stateIdx = _monolithicStateIndex!.TryGetValue(_monolithicState!, out int idx) ? idx : 0;
            totalStates = Math.Max(1, _monolithicStateIndex.Count);
            activeTasks = _monolithicState!.ActiveTasks();
        }

        return _featureExtractor.Extract(stateIdx, totalStates, CurrentScheduler, CurrentRemaining,
            _initialRestriction, OrderedEvents, activeTasks, _maxDuration);
    }

    /// <summary>Creates an independent deep copy of this environment for tree search (MCTS / Beam Search).</summary>
    public SchedulingEnvironment Clone() => new(this);

    private bool IsAllowedByRestriction(AbstractEvent e) =>
        CurrentRemaining.Counts.ContainsKey(e) ? CurrentRemaining.CanFire(e) : !e.IsControllable;

    private void UpdateTerminalFlags()
    {
        bool atTarget = UseModular
            ? _modularState!.Equals(_modularProblem!.TargetModularState)
            : _monolithicState!.Equals(_monolithicProblem!.TargetState);

        IsGoal = atTarget && CurrentRemaining.IsEmpty;
        if (IsGoal)
        {
            IsDeadEnd = false;
            IsDone = true;
            return;
        }

        IsDone = false;
        IsDeadEnd = GetValidActions().Count == 0;
        if (IsDeadEnd) IsDone = true;
    }

    private bool[] BuildMask(IReadOnlyList<AbstractEvent> validActions)
    {
        var mask = new bool[OrderedEvents.Count];
        foreach (var ev in validActions)
        {
            if (_eventToIndex.TryGetValue(ev, out int idx))
                mask[idx] = true;
        }
        return mask;
    }

    private static float ComputeMaxDuration(Scheduler scheduler)
    {
        float max = 1f;
        foreach (var entries in scheduler.TimeTable.Values)
            foreach (var (_, dt) in entries)
                if (float.IsFinite(dt) && dt > max) max = dt;
        return max;
    }
}
