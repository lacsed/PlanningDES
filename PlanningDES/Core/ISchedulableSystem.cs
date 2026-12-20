using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;

namespace PlanningDES
{
    public static class SchedulingProblemExtensions
    {
        /// <summary>Returns the initial counts using the original scheduling problem contract.</summary>
        public static Restriction InitialRestriction(this ISchedulingProblem problem, int products) =>
            problem.InitialRestrition(products);
    }
}

namespace PlanningDES.Core
{
    /// <summary>Decides whether a state and its outstanding demand constitute a solution.</summary>
    public interface IGoalCondition<TState>
    {
        bool IsGoal(TState state, Restriction remaining);
    }

    public sealed class TargetStateGoalCondition<TState>(TState targetState) : IGoalCondition<TState>
    {
        public bool IsGoal(TState state, Restriction remaining) =>
            remaining.IsEmpty && EqualityComparer<TState>.Default.Equals(state, targetState);
    }

    public sealed class MarkedStateGoalCondition<TState>(Func<TState, bool> isMarked) : IGoalCondition<TState>
    {
        public bool IsGoal(TState state, Restriction remaining) => remaining.IsEmpty && isMarked(state);
    }

    public sealed class TargetStatesGoalCondition<TState>(IEnumerable<TState> targetStates) : IGoalCondition<TState>
    {
        private readonly HashSet<TState> _targets = targetStates.ToHashSet();
        public bool IsGoal(TState state, Restriction remaining) => remaining.IsEmpty && _targets.Contains(state);
    }

    /// <summary>The predicate controls both the state and remaining-demand requirements.</summary>
    public sealed class PredicateGoalCondition<TState>(Func<TState, Restriction, bool> predicate) : IGoalCondition<TState>
    {
        public bool IsGoal(TState state, Restriction remaining) => predicate(state, remaining);
    }

    /// <summary>Uses the wrapped state's equality and hash code for untyped searches.</summary>
    public readonly record struct StateKey(object Value)
    {
        public override string ToString() => Value?.ToString() ?? string.Empty;
    }

    /// <summary>A supervisor's untimed transitions, initial clocks and batch goal.</summary>
    public interface ISchedulableSystem<TState> where TState : notnull
    {
        string Name { get; }
        TState InitialState { get; }
        IEnumerable<AbstractEvent> Events { get; }
        Scheduler InitialScheduler { get; }
        int Depth { get; }
        Restriction InitialRestriction(int products);
        bool IsGoalState(TState state, Restriction remaining);
        bool IsMarkedState(TState state);
        uint ActiveTasks(TState state);
        ISet<AbstractEvent> GetEnabledEvents(TState state);
        bool TryTransition(TState state, AbstractEvent e, out TState nextState);
    }

    public interface ISchedulableSystem : ISchedulableSystem<StateKey> { }

    /// <summary>Adapts an existing global supervisor without copying its transition table.</summary>
    public sealed class MonolithicSchedulableSystem : ISchedulableSystem<AbstractState>
    {
        private readonly IGoalCondition<AbstractState> _goal;

        public MonolithicSchedulableSystem(ISchedulingProblem problem, IGoalCondition<AbstractState>? goalCondition = null)
        {
            Problem = problem ?? throw new ArgumentNullException(nameof(problem));
            _goal = goalCondition ?? (problem as GenericSchedulingProblem)?.GoalCondition
                ?? new TargetStateGoalCondition<AbstractState>(problem.TargetState);
        }

        public ISchedulingProblem Problem { get; }
        public string Name => (Problem as GenericSchedulingProblem)?.Name ?? Problem.GetType().Name;
        public AbstractState InitialState => Problem.InitialState;
        public IEnumerable<AbstractEvent> Events => Problem.Events;
        public Scheduler InitialScheduler => Problem.InitialScheduler;
        public int Depth => Problem.Depth;
        public Restriction InitialRestriction(int products) => Problem.InitialRestrition(products);
        public bool IsGoalState(AbstractState state, Restriction remaining) => _goal.IsGoal(state, remaining);
        public bool IsMarkedState(AbstractState state) => state.IsMarked;
        public uint ActiveTasks(AbstractState state) => state.ActiveTasks();
        public ISet<AbstractEvent> GetEnabledEvents(AbstractState state) =>
            Problem.Transitions.TryGetValue(state, out var row) ? row.Keys.ToHashSet() : new HashSet<AbstractEvent>();

        public bool TryTransition(AbstractState state, AbstractEvent e, out AbstractState nextState)
        {
            nextState = Problem.Transitions.GetValueOrDefault(state)?.GetValueOrDefault(e)!;
            return nextState is not null;
        }

        public ISchedulableSystem AsUntyped() => new UntypedSchedulableSystem<AbstractState>(this);
    }

    /// <summary>Delegates synchronized steps and any problem-specific vetoes to the modular problem.</summary>
    public sealed class ModularSchedulableSystem : ISchedulableSystem<ModularState>
    {
        private readonly IGoalCondition<ModularState> _goal;

        public ModularSchedulableSystem(IModularSchedulingProblem problem, IGoalCondition<ModularState>? goalCondition = null)
        {
            Problem = problem ?? throw new ArgumentNullException(nameof(problem));
            _goal = goalCondition ?? new TargetStateGoalCondition<ModularState>(problem.TargetModularState);
        }

        public IModularSchedulingProblem Problem { get; }
        public string Name => (Problem as GenericSchedulingProblem)?.Name ?? Problem.GetType().Name;
        public ModularState InitialState => Problem.InitialModularState;
        public IEnumerable<AbstractEvent> Events => Problem.Events;
        public Scheduler InitialScheduler => Problem.InitialScheduler;
        public int Depth => Problem.Depth;
        public Restriction InitialRestriction(int products) => Problem.InitialModularRestriction(products);
        public bool IsGoalState(ModularState state, Restriction remaining) => _goal.IsGoal(state, remaining);
        public bool IsMarkedState(ModularState state) => state.IsMarked;
        public uint ActiveTasks(ModularState state) => state.ActiveTasks;
        public ISet<AbstractEvent> GetEnabledEvents(ModularState state) => Problem.GetEnabledEvents(state);

        public bool TryTransition(ModularState state, AbstractEvent e, out ModularState nextState) =>
            Problem.TryTransition(state, e, out nextState!);

        public ISchedulableSystem AsUntyped() => new UntypedSchedulableSystem<ModularState>(this);
    }

    /// <summary>Exposes a typed system to algorithms that use a common state key.</summary>
    public sealed class UntypedSchedulableSystem<TState>(ISchedulableSystem<TState> system) : ISchedulableSystem
        where TState : notnull
    {
        public ISchedulableSystem<TState> System { get; } = system ?? throw new ArgumentNullException(nameof(system));
        public string Name => System.Name;
        public StateKey InitialState => new(System.InitialState);
        public IEnumerable<AbstractEvent> Events => System.Events;
        public Scheduler InitialScheduler => System.InitialScheduler;
        public int Depth => System.Depth;
        public Restriction InitialRestriction(int products) => System.InitialRestriction(products);
        public bool IsGoalState(StateKey state, Restriction remaining) => System.IsGoalState((TState)state.Value, remaining);
        public bool IsMarkedState(StateKey state) => System.IsMarkedState((TState)state.Value);
        public uint ActiveTasks(StateKey state) => System.ActiveTasks((TState)state.Value);
        public ISet<AbstractEvent> GetEnabledEvents(StateKey state) => System.GetEnabledEvents((TState)state.Value);

        public bool TryTransition(StateKey state, AbstractEvent e, out StateKey nextState)
        {
            var success = System.TryTransition((TState)state.Value, e, out var next);
            nextState = success ? new StateKey(next) : default;
            return success;
        }
    }
}
