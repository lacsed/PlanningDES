using System.Collections.Generic;
using UltraDES;

namespace PlanningDES.Simulation;

/// <summary>One firing, indexed from zero. State, tasks, resources and finite clocks are post-event snapshots.</summary>
/// <remarks>DeltaTime and StepEnergy cover the wait before the event and the firing itself.</remarks>
public sealed record SimulationStep(int Index, AbstractEvent Event, bool IsControllable, float StartTime,
    float EndTime, float DeltaTime, string StateLabel, bool IsMarkedState, uint ActiveTasks,
    IReadOnlyList<string> BusyResources, IReadOnlyDictionary<string, float> ActiveClocks,
    double StepEnergy, double CumulativeEnergy);

/// <summary>A completed operation and the energy consumed by its resource during the interval.</summary>
public sealed record ResourceActivity(string ResourceName, string TaskName, string StartEvent,
    string EndEvent, float StartTime, float EndTime, double Energy)
{
    /// <summary>Gets the observed duration, including any delay before the end event fired.</summary>
    public float Duration => EndTime - StartTime;
}

/// <summary>A timed replay, including completed operations and all known resources, even unused ones.</summary>
public sealed record SimulationTrace(string ProblemName, IReadOnlyList<SimulationStep> Steps,
    IReadOnlyList<ResourceActivity> Activities, float Makespan, double TotalEnergy,
    bool ReachedTargetState, bool ReachedMarkedState, IReadOnlyList<string> Resources);

/// <summary>Statistics over runs that reached the target, with samples in execution order.</summary>
/// <remarks>Uses population deviations and interpolated percentiles. Statistics are NaN if no run succeeded.</remarks>
public sealed record MonteCarloReport(int Iterations, int SuccessfulRuns, float MeanMakespan,
    float StdDevMakespan, float MinMakespan, float MaxMakespan, float P50Makespan, float P90Makespan,
    float P95Makespan, float P99Makespan, double MeanEnergy, double StdDevEnergy,
    IReadOnlyList<float> MakespanSamples);
