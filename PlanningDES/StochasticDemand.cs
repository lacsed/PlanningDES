using System;
using System.Collections.Generic;
using System.Linq;
using UltraDES;

namespace PlanningDES;

/// <summary>An additional production order released at a given time during continuous production.</summary>
/// <param name="ArrivalTime">Finite, nonnegative release time in the scheduler's time units.</param>
/// <param name="AdditionalDemand">Event counts added to the outstanding order.</param>
/// <param name="Label">A name for the incoming order.</param>
/// <param name="NewDemandWeight">Relative priority of the incoming order, from zero to one.</param>
public sealed record DemandArrival(float ArrivalTime, Restriction AdditionalDemand,
    string Label = "Demand", double NewDemandWeight = 0.5)
{
    private readonly float _arrivalTime = CheckTime(ArrivalTime);
    private readonly Restriction _additionalDemand = AdditionalDemand ?? throw new ArgumentNullException(nameof(AdditionalDemand));
    private readonly double _newDemandWeight = CheckWeight(NewDemandWeight);

    /// <summary>Gets the time at which the order becomes available.</summary>
    public float ArrivalTime
    {
        get => _arrivalTime;
        init => _arrivalTime = CheckTime(value);
    }

    /// <summary>Gets the extra occurrences required per event.</summary>
    public Restriction AdditionalDemand
    {
        get => _additionalDemand;
        init => _additionalDemand = value ?? throw new ArgumentNullException(nameof(AdditionalDemand));
    }

    /// <summary>Gets the priority weight for rescheduling. It does not scale event counts.</summary>
    public double NewDemandWeight
    {
        get => _newDemandWeight;
        init => _newDemandWeight = CheckWeight(value);
    }

    private static float CheckTime(float time) => float.IsFinite(time) && time >= 0
        ? time : throw new ArgumentOutOfRangeException(nameof(ArrivalTime));

    private static double CheckWeight(double weight) => weight is >= 0 and <= 1
        ? weight : throw new ArgumentOutOfRangeException(nameof(NewDemandWeight));
}

/// <summary>A realization of stochastic demand: an initial order and its subsequent arrivals.</summary>
public sealed class StochasticDemandScenario
{
    /// <summary>Snapshots arrivals in time order, preserving declaration order for simultaneous orders.</summary>
    public StochasticDemandScenario(string name, Restriction baseRestriction, IEnumerable<DemandArrival> arrivals)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(baseRestriction);
        ArgumentNullException.ThrowIfNull(arrivals);
        Name = name;
        BaseRestriction = baseRestriction;
        Arrivals = arrivals.OrderBy(a => a?.ArrivalTime ?? throw new ArgumentException(
            "An arrival cannot be null.", nameof(arrivals))).ToList().AsReadOnly();
    }

    /// <summary>Gets the scenario name.</summary>
    public string Name { get; }

    /// <summary>Gets the initial order before any arrivals.</summary>
    public Restriction BaseRestriction { get; }

    /// <summary>Gets the additional orders in chronological order.</summary>
    public IReadOnlyList<DemandArrival> Arrivals { get; }

    /// <summary>Sums the initial and incoming counts per event, throwing on unsigned overflow.</summary>
    public Restriction TotalDemand()
    {
        var counts = new Dictionary<AbstractEvent, uint>(BaseRestriction.Counts);
        foreach (var arrival in Arrivals)
            foreach (var (e, count) in arrival.AdditionalDemand.Counts)
                counts[e] = checked(counts.GetValueOrDefault(e) + count);
        return new Restriction(counts);
    }

    /// <summary>Returns orders released at or after <paramref name="from"/> and strictly before <paramref name="to"/>.</summary>
    public IReadOnlyList<DemandArrival> GetArrivalsInWindow(float from, float to)
    {
        if (float.IsNaN(from)) throw new ArgumentOutOfRangeException(nameof(from));
        if (float.IsNaN(to) || to < from) throw new ArgumentOutOfRangeException(nameof(to));
        return Arrivals.SkipWhile(a => a.ArrivalTime < from).TakeWhile(a => a.ArrivalTime < to).ToArray();
    }
}
