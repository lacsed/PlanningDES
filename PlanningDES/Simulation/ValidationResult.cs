using System.Collections.Generic;
using UltraDES;

namespace PlanningDES.Simulation;

/// <summary>Identifies the scheduling constraint that failed.</summary>
public enum ValidationViolationKind
{
    /// <summary>The supervisor did not admit the requested event.</summary>
    SupervisorAdmissibility,
    /// <summary>The event was impossible in the plant or the supervisor disabled a plant completion.</summary>
    Controllability,
    /// <summary>A reached state cannot reach any marked state.</summary>
    Blocking,
    /// <summary>The last reached state was unmarked.</summary>
    UnmarkedFinalState,
    /// <summary>The last reached state differed from the target.</summary>
    TargetStateNotReached,
    /// <summary>One or more required starts were missing.</summary>
    BatchUnderProduction,
    /// <summary>A start exceeded its batch allowance.</summary>
    BatchOverProduction,
    /// <summary>The clock was inactive or an earlier uncontrollable firing was due.</summary>
    TimingViolation
}

/// <summary>A diagnostic at a zero-based firing index, or a state-only check with no event.</summary>
public sealed record ValidationViolation(int StepIndex, AbstractEvent? Event, string StateLabel,
    ValidationViolationKind Kind, string Message);

/// <summary>Independent constraint results and the number of supervisor transitions actually traversed.</summary>
public sealed record ValidationResult(bool IsValid, bool IsSupervisorAdmissible, bool IsControllable,
    bool IsNonBlocking, bool ReachedMarkedState, bool ReachedTargetState, bool FulfilledBatchGoal,
    int ProcessedEvents, int TotalEvents, IReadOnlyList<ValidationViolation> Violations);
