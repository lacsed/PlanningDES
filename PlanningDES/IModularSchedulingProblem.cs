using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;

namespace PlanningDES;

/// <summary>An ordered snapshot of the states of the local supervisors.</summary>
public sealed class ModularState : IEquatable<ModularState>
{
    private readonly AbstractState[] _components;

    /// <summary>Copies the components in supervisor order so that equality and hashing remain stable.</summary>
    public ModularState(params AbstractState[] componentStates)
    {
        ArgumentNullException.ThrowIfNull(componentStates);
        _components = componentStates.ToArray();
    }

    /// <summary>Gets a copy of the component states in supervisor order.</summary>
    public AbstractState[] ComponentStates => _components.ToArray();

    internal ReadOnlySpan<AbstractState> Components => _components;

    /// <summary>Gets whether every component is marked.</summary>
    public bool IsMarked => _components.All(state => state.IsMarked);

    /// <summary>Gets the sum of active tasks across all components.</summary>
    public uint ActiveTasks => _components.Aggregate(0u, (sum, state) => checked(sum + state.ActiveTasks()));

    /// <inheritdoc/>
    public bool Equals(ModularState? other) => other is not null && _components.SequenceEqual(other._components);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ModularState other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var state in _components) hash.Add(state);
        return hash.ToHashCode();
    }

    /// <inheritdoc/>
    public override string ToString() => $"({string.Join<AbstractState>(", ", _components)})";
}

/// <summary>A scheduling problem represented by local supervisors rather than a global state graph.</summary>
public interface IModularSchedulingProblem
{
    /// <summary>Gets the plant automata.</summary>
    IReadOnlyList<DeterministicFiniteAutomaton> Plants { get; }

    /// <summary>Gets the specification automata.</summary>
    IReadOnlyList<DeterministicFiniteAutomaton> Specifications { get; }

    /// <summary>Gets local supervisors in the order used by the modular states.</summary>
    IReadOnlyList<DeterministicFiniteAutomaton> LocalSupervisors { get; }

    /// <summary>Gets the problem's event alphabet.</summary>
    IEnumerable<AbstractEvent> Events { get; }

    /// <summary>Gets the starting tuple of local states.</summary>
    ModularState InitialModularState { get; }

    /// <summary>Gets the desired final tuple of local states.</summary>
    ModularState TargetModularState { get; }

    /// <summary>Gets the initial event clocks.</summary>
    Scheduler InitialScheduler { get; }

    /// <summary>Gets the number of events for one product.</summary>
    int Depth { get; }

    /// <summary>Builds the initial event counts for the requested number of products.</summary>
    Restriction InitialModularRestriction(int products);

    /// <summary>Returns the events allowed by all participating supervisors.</summary>
    ISet<AbstractEvent> GetEnabledEvents(ModularState state);

    /// <summary>Attempts a synchronized step, returning a null successor when the event is disabled.</summary>
    bool TryTransition(ModularState state, AbstractEvent e, out ModularState? nextState);
}

/// <summary>Synchronizes local transitions on demand, without enumerating the product state space.</summary>
public sealed class ModularSupervisorEngine
{
    private readonly Dictionary<(AbstractState, AbstractEvent), AbstractState>[] _transitions;
    private readonly Dictionary<AbstractEvent, List<int>> _participants = new();

    /// <summary>Indexes each local transition table and the supervisors participating in each event.</summary>
    public ModularSupervisorEngine(IEnumerable<DeterministicFiniteAutomaton> localSupervisors)
    {
        var supervisors = localSupervisors.ToArray();
        _transitions = new Dictionary<(AbstractState, AbstractEvent), AbstractState>[supervisors.Length];
        for (int i = 0; i < supervisors.Length; i++)
        {
            var supervisor = supervisors[i];
            _transitions[i] = supervisor.Transitions.ToDictionary(t => (t.Origin, t.Trigger), t => t.Destination);
            foreach (var e in supervisor.Events)
            {
                if (!_participants.TryGetValue(e, out var indices))
                    _participants.Add(e, indices = new List<int>());
                indices.Add(i);
            }
        }
    }

    /// <summary>Returns the events for which every participating supervisor has a local transition.</summary>
    public ISet<AbstractEvent> GetEnabledEvents(ModularState state)
    {
        ValidateState(state);
        var enabled = new HashSet<AbstractEvent>();
        foreach (var (e, indices) in _participants)
            if (TryStep(state, e, indices, null)) enabled.Add(e);
        return enabled;
    }

    /// <summary>Advances only participating supervisors. Unknown or disabled events have no successor.</summary>
    public bool TryTransition(ModularState state, AbstractEvent e, out ModularState? nextState)
    {
        ValidateState(state);
        nextState = null;
        if (!_participants.TryGetValue(e, out var indices)) return false;

        var components = state.ComponentStates;
        if (!TryStep(state, e, indices, components)) return false;
        nextState = new ModularState(components);
        return true;
    }

    private bool TryStep(ModularState state, AbstractEvent e, List<int> indices, AbstractState[]? destination)
    {
        foreach (var i in indices)
        {
            if (!_transitions[i].TryGetValue((state.Components[i], e), out var next)) return false;
            if (destination is not null) destination[i] = next;
        }
        return true;
    }

    private void ValidateState(ModularState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Components.Length != _transitions.Length)
            throw new ArgumentException("Expected one state per local supervisor.", nameof(state));
    }
}
