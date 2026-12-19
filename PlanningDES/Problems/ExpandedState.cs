using System;
using UltraDES;
using Marking = UltraDES.Marking;

namespace PlanningDES.Problems
{
    /// <summary>An UltraDES state annotated with the number of active tasks.</summary>
    [Serializable]
    public class ExpandedState : State
    {
        /// <summary>Gets the number of tasks active in this state.</summary>
        public uint Tasks { get; private set; }

        /// <summary>Creates a state with the given alias, task count and marking.</summary>
        public ExpandedState(string alias, uint tasks, Marking marking = Marking.Unmarked) : base(alias, marking)
        {
            Tasks = tasks;
        }

        /// <summary>Gets the marked equivalent, preserving the task count.</summary>
        public override AbstractState ToMarked => IsMarked ? this : new ExpandedState(Alias, Tasks, Marking.Marked);

        /// <summary>Gets the unmarked equivalent, preserving the task count.</summary>
        public override AbstractState ToUnmarked => !IsMarked ? this : new ExpandedState(Alias, Tasks, Marking.Unmarked);

        /// <summary>Compares state aliases and markings, independent of the task count.</summary>
        public override bool Equals(object? obj) =>
            obj is State state && Alias == state.Alias && Marking == state.Marking;

        /// <inheritdoc/>
        public override int GetHashCode() => Alias.GetHashCode();

        /// <inheritdoc/>
        public override string ToString() => Alias;
    }
}
