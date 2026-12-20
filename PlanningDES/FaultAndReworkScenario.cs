using System;
using System.Collections.Generic;
using System.Linq;
using PlanningDES.Simulation;
using UltraDES;

namespace PlanningDES;

/// <summary>A planned maintenance window or stochastic breakdown on a resource.</summary>
public sealed record ResourceFaultEvent
{
    /// <summary>Creates a validated fault or maintenance event.</summary>
    public ResourceFaultEvent(string resourceName, float startTime, float repairDuration, string reason = "Fault")
    {
        if (string.IsNullOrWhiteSpace(resourceName))
            throw new ArgumentException("Resource name cannot be empty.", nameof(resourceName));
        if (!float.IsFinite(startTime) || startTime < 0f)
            throw new ArgumentOutOfRangeException(nameof(startTime), "Start time must be finite and nonnegative.");
        if (!float.IsFinite(repairDuration) || repairDuration <= 0f)
            throw new ArgumentOutOfRangeException(nameof(repairDuration), "Repair duration must be finite and positive.");

        ResourceName = resourceName;
        StartTime = startTime;
        RepairDuration = repairDuration;
        Reason = string.IsNullOrWhiteSpace(reason) ? "Fault" : reason;
    }

    /// <summary>Gets the affected resource name.</summary>
    public string ResourceName { get; }

    /// <summary>Gets the time when the breakdown or maintenance begins.</summary>
    public float StartTime { get; }

    /// <summary>Gets the repair or maintenance duration (MTTR).</summary>
    public float RepairDuration { get; }

    /// <summary>Gets the time when the resource returns to service.</summary>
    public float EndTime => StartTime + RepairDuration;

    /// <summary>Gets a human-readable label for the disruption.</summary>
    public string Reason { get; }
}

/// <summary>Probabilistic rework model specifying per-event rework probabilities and extra processing durations.</summary>
public sealed class ReworkProbabilityModel
{
    private readonly Dictionary<string, (double Probability, float ExtraMultiplier, float ExtraFixed)> _rules =
        new(StringComparer.Ordinal);

    /// <summary>Creates an empty rework probability model.</summary>
    public ReworkProbabilityModel() { }

    /// <summary>Creates a rework model from event aliases and probabilities (default extra duration = 1.0x nominal).</summary>
    public ReworkProbabilityModel(IEnumerable<(string EventAlias, double Probability, float ExtraMultiplier, float ExtraFixed)> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        foreach (var (alias, prob, mult, extra) in rules)
            SetRule(alias, prob, mult, extra);
    }

    /// <summary>Configures the rework probability and extra duration for an event alias.</summary>
    public ReworkProbabilityModel SetRule(string eventAlias, double probability, float extraMultiplier = 1f, float extraFixed = 0f)
    {
        if (string.IsNullOrWhiteSpace(eventAlias))
            throw new ArgumentException("Event alias cannot be empty.", nameof(eventAlias));
        if (!double.IsFinite(probability) || probability < 0.0 || probability > 1.0)
            throw new ArgumentOutOfRangeException(nameof(probability), "Probability must be in [0, 1].");
        if (!float.IsFinite(extraMultiplier) || extraMultiplier < 0f)
            throw new ArgumentOutOfRangeException(nameof(extraMultiplier), "Multiplier must be nonnegative.");
        if (!float.IsFinite(extraFixed) || extraFixed < 0f)
            throw new ArgumentOutOfRangeException(nameof(extraFixed), "Fixed extra duration must be nonnegative.");

        _rules[eventAlias] = (probability, extraMultiplier, extraFixed);
        return this;
    }

    /// <summary>Configures the rework rule for an <see cref="AbstractEvent"/>.</summary>
    public ReworkProbabilityModel SetRule(AbstractEvent e, double probability, float extraMultiplier = 1f, float extraFixed = 0f)
    {
        ArgumentNullException.ThrowIfNull(e);
        return SetRule(e.ToString()!, probability, extraMultiplier, extraFixed);
    }

    /// <summary>Returns the configured rework probability for the event, or 0 if unconfigured.</summary>
    public double GetReworkProbability(AbstractEvent e) =>
        _rules.TryGetValue(e.ToString()!, out var rule) ? rule.Probability : 0.0;

    /// <summary>Computes the extra rework duration when rework is triggered.</summary>
    public float GetExtraDuration(AbstractEvent e, float nominalDuration)
    {
        if (!_rules.TryGetValue(e.ToString()!, out var rule)) return 0f;
        return MathF.Max(0f, nominalDuration * rule.ExtraMultiplier + rule.ExtraFixed);
    }
}

/// <summary>Combined online disruption scenario with resource faults/maintenance and probabilistic rework.</summary>
public sealed record DisruptionScenario(
    IReadOnlyList<ResourceFaultEvent> Faults,
    ReworkProbabilityModel? ReworkModel = null,
    string Name = "DisruptionScenario")
{
    /// <summary>Generates exponential inter-arrival breakdowns with fixed or exponential repair times.</summary>
    public static DisruptionScenario CreateRandomFaults(
        IEnumerable<string> resources,
        float horizon,
        double mtbf,
        double mttr,
        int seed = 42,
        ReworkProbabilityModel? reworkModel = null,
        string name = "RandomFaultScenario")
    {
        ArgumentNullException.ThrowIfNull(resources);
        if (!float.IsFinite(horizon) || horizon <= 0f)
            throw new ArgumentOutOfRangeException(nameof(horizon), "Horizon must be positive.");
        if (!double.IsFinite(mtbf) || mtbf <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(mtbf), "MTBF must be positive.");
        if (!double.IsFinite(mttr) || mttr <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(mttr), "MTTR must be positive.");

        var rng = new Random(seed);
        var faults = new List<ResourceFaultEvent>();

        foreach (var resource in resources.Distinct(StringComparer.Ordinal))
        {
            double t = SampleExponential(rng, mtbf);
            while (t < horizon)
            {
                float repair = MathF.Max(0.1f, (float)SampleExponential(rng, mttr));
                faults.Add(new ResourceFaultEvent(resource, (float)t, repair, "StochasticFault"));
                t += repair + SampleExponential(rng, mtbf);
            }
        }

        faults.Sort((a, b) => a.StartTime.CompareTo(b.StartTime));
        return new DisruptionScenario(faults.AsReadOnly(), reworkModel, name);
    }

    private static double SampleExponential(Random rng, double mean)
    {
        double u = Math.Max(1e-12, 1.0 - rng.NextDouble());
        return -mean * Math.Log(u);
    }
}

/// <summary>Outcome of simulating a sequence under online resource faults and probabilistic rework.</summary>
public sealed record DisruptedSimulationResult(
    SimulationTrace Trace,
    int FaultsTriggered,
    float TotalFaultDowntime,
    int ReworkEventsTriggered,
    float TotalReworkDelay,
    IReadOnlyList<string> DisruptionLog);
