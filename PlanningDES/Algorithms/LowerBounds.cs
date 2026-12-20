using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;

namespace PlanningDES.Algorithms;

/// <summary>Estimates a lower bound on the remaining time to complete a scheduling problem.</summary>
public interface ILowerBoundEstimator
{
    /// <summary>Gets the estimator display name.</summary>
    string Name { get; }

    /// <summary>Returns a nonnegative lower bound on remaining makespan from the given scheduler and demand.</summary>
    float EstimateRemainingTime(Scheduler scheduler, Restriction remaining, ISchedulingProblem problem);
}

/// <summary>Trivial zero lower bound, reducing A* to Dijkstra / uniform-cost search.</summary>
public sealed class ZeroLowerBound : ILowerBoundEstimator
{
    /// <summary>Shared singleton instance.</summary>
    public static ZeroLowerBound Instance { get; } = new();

    /// <inheritdoc/>
    public string Name => "Zero";

    /// <inheritdoc/>
    public float EstimateRemainingTime(Scheduler scheduler, Restriction remaining, ISchedulingProblem problem) => 0f;
}

/// <summary>
/// Admissible lower bound combining active clocks, per-resource remaining workload, and average parallel workload.
/// Suitable for A*, IDA*, Branch-and-Bound, and Beam Search.
/// </summary>
public sealed class RemainingWorkLowerBound : ILowerBoundEstimator
{
    private readonly CriticalResourceLowerBound _criticalResource = new();

    /// <summary>Shared singleton instance.</summary>
    public static RemainingWorkLowerBound Instance { get; } = new();

    /// <inheritdoc/>
    public string Name => "RemainingWork";

    /// <inheritdoc/>
    public float EstimateRemainingTime(Scheduler scheduler, Restriction remaining, ISchedulingProblem problem)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(remaining);
        ArgumentNullException.ThrowIfNull(problem);

        if (remaining.IsEmpty) return 0f;

        float best = MaxActiveRequiredClock(scheduler, remaining);

        if (problem is IResourceMappedProblem mapped && mapped.ResourceMap.Resources.Count > 0)
        {
            float critical = _criticalResource.EstimateRemainingTime(scheduler, remaining, problem);
            if (critical > best) best = critical;

            float totalWork = 0f;
            var countedStarts = new HashSet<AbstractEvent>();
            foreach (var op in mapped.ResourceMap.Operations)
            {
                if (!countedStarts.Add(op.StartEvent)) continue;
                uint count = remaining[op.StartEvent];
                if (count == 0) continue;

                float minDuration = mapped.ResourceMap.ByStartEvent[op.StartEvent]
                    .Min(o => MathF.Max(0f, o.NominalDuration));
                totalWork += count * minDuration;
            }

            float avgWork = totalWork / mapped.ResourceMap.Resources.Count;
            if (avgWork > best) best = avgWork;
        }

        return float.IsFinite(best) && best > 0f ? best : 0f;
    }

    internal static float MaxActiveRequiredClock(Scheduler scheduler, Restriction remaining)
    {
        float maxClock = 0f;
        foreach (var (ev, clock) in scheduler.ActiveClocks)
        {
            if (ev.IsControllable || !float.IsFinite(clock) || clock <= 0f) continue;
            if ((!remaining.Counts.ContainsKey(ev) || remaining.CanFire(ev)) && clock > maxClock)
                maxClock = clock;
        }
        return maxClock;
    }
}

/// <summary>
/// Admissible bottleneck-resource lower bound: maximum over each resource of
/// (remaining time of currently active operation on that resource + sum of durations of unstarted remaining operations
/// exclusively assigned to that resource).
/// </summary>
public sealed class CriticalResourceLowerBound : ILowerBoundEstimator
{
    /// <summary>Shared singleton instance.</summary>
    public static CriticalResourceLowerBound Instance { get; } = new();

    /// <inheritdoc/>
    public string Name => "CriticalResource";

    /// <inheritdoc/>
    public float EstimateRemainingTime(Scheduler scheduler, Restriction remaining, ISchedulingProblem problem)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(remaining);
        ArgumentNullException.ThrowIfNull(problem);

        if (remaining.IsEmpty) return 0f;

        float best = RemainingWorkLowerBound.MaxActiveRequiredClock(scheduler, remaining);
        if (problem is not IResourceMappedProblem mapped || mapped.ResourceMap.Resources.Count == 0)
            return best;

        foreach (var load in EstimatePerResource(scheduler, remaining, mapped).Values)
        {
            if (load > best) best = load;
        }

        return float.IsFinite(best) && best > 0f ? best : 0f;
    }

    /// <summary>Computes the admissible remaining workload lower bound for each resource.</summary>
    public IReadOnlyDictionary<string, float> EstimatePerResource(Scheduler scheduler, Restriction remaining,
        IResourceMappedProblem problem)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(remaining);
        ArgumentNullException.ThrowIfNull(problem);

        var map = problem.ResourceMap;
        var result = new Dictionary<string, float>(map.Resources.Count, StringComparer.Ordinal);

        foreach (var resource in map.Resources)
        {
            float activeRemaining = 0f;
            float unstartedWork = 0f;
            var countedStarts = new HashSet<AbstractEvent>();

            foreach (var op in map.ByResourceName[resource])
            {
                if (scheduler.TryGetClock(op.EndEvent, out float clock)
                    && float.IsFinite(clock) && clock > activeRemaining
                    && (!remaining.Counts.ContainsKey(op.EndEvent) || remaining.CanFire(op.EndEvent)))
                {
                    activeRemaining = clock;
                }

                if (!countedStarts.Add(op.StartEvent)) continue;
                uint count = remaining[op.StartEvent];
                if (count == 0) continue;

                // Only count operations whose start event is uniquely bound to this resource
                // (preserves strict admissibility when one start event has alternative resources).
                var opsForStart = map.ByStartEvent[op.StartEvent].ToArray();
                bool exclusivelyOnThisResource = opsForStart.All(o =>
                    string.Equals(o.ResourceName, resource, StringComparison.Ordinal));
                if (!exclusivelyOnThisResource) continue;

                float minDuration = opsForStart.Min(o => MathF.Max(0f, o.NominalDuration));
                unstartedWork += count * minDuration;
            }

            result[resource] = activeRemaining + unstartedWork;
        }

        return result.AsReadOnly();
    }
}
