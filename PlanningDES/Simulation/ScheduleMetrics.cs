using System;
using System.Collections.Generic;
using System.Linq;

namespace PlanningDES.Simulation;

/// <summary>Performance and feasibility measures for one candidate. Utilization is a fraction from zero to one.</summary>
public sealed record ScheduleMetrics(string Name, float Makespan, double TotalEnergy, double MeanParallelism,
    double TimeWeightedParallelism, uint MaxParallelism, double AverageResourceUtilization,
    IReadOnlyDictionary<string, double> ResourceUtilization, IReadOnlyDictionary<string, double> ResourceIdleTime,
    int EventCount, bool? IsValid, double? ComputationTimeMs, double RelativeMakespanGapPercent = 0.0,
    bool IsParetoOptimal = false);

/// <summary>Computes per-event and elapsed-time schedule statistics.</summary>
public static class ScheduleMetricsCalculator
{
    /// <summary>Measures task counts after each firing and integrates them until the next firing.</summary>
    /// <remarks>Overlapping activity intervals on one resource count only once. Unused resources contribute
    /// zero utilization. A zero-length schedule has zero time-weighted parallelism and utilization.</remarks>
    public static ScheduleMetrics Compute(string name, SimulationTrace trace, ValidationResult? validation = null,
        double? computationTimeMs = null)
    {
        ArgumentNullException.ThrowIfNull(trace);
        double sum = 0, area = 0;
        uint peak = 0, previous = 0;
        var intervals = new Dictionary<string, List<(float Start, float End)>>();
        foreach (string resource in trace.Resources) intervals.TryAdd(resource, []);
        void Add(string resource, float start, float end)
        {
            if (!intervals.TryGetValue(resource, out var list)) intervals[resource] = list = [];
            list.Add((start, end));
        }
        foreach (var activity in trace.Activities) Add(activity.ResourceName, activity.StartTime, activity.EndTime);

        // Also account for operations still open when a prefix ends.
        var busySince = new Dictionary<string, float>();
        foreach (var step in trace.Steps)
        {
            area += previous * (double)step.DeltaTime;
            previous = step.ActiveTasks;
            peak = Math.Max(peak, previous);
            sum += previous;
            foreach (var resource in busySince.Keys)
                if (!step.BusyResources.Contains(resource)) busySince.Remove(resource);
            foreach (var resource in step.BusyResources) busySince.TryAdd(resource, step.EndTime);
        }
        foreach (var (resource, start) in busySince) Add(resource, start, trace.Makespan);

        var utilization = new Dictionary<string, double>();
        var idle = new Dictionary<string, double>();
        foreach (var (resource, list) in intervals)
        {
            double busy = 0, until = 0;
            foreach (var (start, end) in list.OrderBy(interval => interval.Start))
            {
                double finish = Math.Min(end, trace.Makespan);
                busy += Math.Max(0, finish - Math.Max(start, until));
                until = Math.Max(until, finish);
            }
            utilization[resource] = trace.Makespan > 0 ? busy / trace.Makespan : 0;
            idle[resource] = Math.Max(0, trace.Makespan - busy);
        }
        return new ScheduleMetrics(name, trace.Makespan, trace.TotalEnergy,
            trace.Steps.Count > 0 ? sum / trace.Steps.Count : 0, trace.Makespan > 0 ? area / trace.Makespan : 0,
            peak, utilization.Values.DefaultIfEmpty().Average(), utilization.AsReadOnly(), idle.AsReadOnly(),
            trace.Steps.Count, validation?.IsValid, computationTimeMs);
    }
}
