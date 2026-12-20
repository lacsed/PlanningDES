using System;
using System.Collections.Generic;
using System.Linq;
using PlanningDES.Simulation;

namespace PlanningDES.Core;

/// <summary>Scores a completed or partial replay.</summary>
public interface IScheduleObjective
{
    string Name { get; }
    bool IsMinimization { get; }
    double Evaluate(SimulationTrace trace, ISchedulingProblem? problem = null);
}

public sealed class MakespanObjective : IScheduleObjective
{
    public string Name => "Makespan";
    public bool IsMinimization => true;
    public double Evaluate(SimulationTrace trace, ISchedulingProblem? problem = null) => trace.Makespan;
}

public sealed class TotalEnergyObjective : IScheduleObjective
{
    public string Name => "TotalEnergy";
    public bool IsMinimization => true;
    public double Evaluate(SimulationTrace trace, ISchedulingProblem? problem = null) => trace.TotalEnergy;
}

/// <summary>Minimizes the weighted sum of costs minus the weighted sum of rewards.</summary>
public sealed class WeightedSumObjective : IScheduleObjective
{
    private readonly (IScheduleObjective Objective, double Weight)[] _terms;

    public WeightedSumObjective(IReadOnlyList<(IScheduleObjective Objective, double Weight)> terms)
    {
        _terms = terms.ToArray();
    }

    public string Name => "WeightedSum";
    public bool IsMinimization => true;

    public double Evaluate(SimulationTrace trace, ISchedulingProblem? problem = null) =>
        _terms.Sum(term => (term.Objective.IsMinimization ? term.Weight : -term.Weight)
            * term.Objective.Evaluate(trace, problem));
}

/// <summary>Charges only late completions, using a common deadline or task/event deadlines.</summary>
public sealed class TotalTardinessObjective : IScheduleObjective
{
    private readonly Deadlines _deadlines;

    public TotalTardinessObjective(float dueDate) => _deadlines = new(dueDate);
    public TotalTardinessObjective(IReadOnlyDictionary<string, float> dueDatesByEventOrTask) =>
        _deadlines = new(dueDatesByEventOrTask);

    public string Name => "TotalTardiness";
    public bool IsMinimization => true;
    public double Evaluate(SimulationTrace trace, ISchedulingProblem? problem = null) =>
        _deadlines.Lateness(trace).Sum(lateness => Math.Max(0, lateness));
}

/// <summary>Returns the worst signed lateness, or zero when no completion has a deadline.</summary>
public sealed class MaxLatenessObjective : IScheduleObjective
{
    private readonly Deadlines _deadlines;

    public MaxLatenessObjective(float dueDate) => _deadlines = new(dueDate);
    public MaxLatenessObjective(IReadOnlyDictionary<string, float> dueDatesByEventOrTask) =>
        _deadlines = new(dueDatesByEventOrTask);

    public string Name => "MaxLateness";
    public bool IsMinimization => true;
    public double Evaluate(SimulationTrace trace, ISchedulingProblem? problem = null) =>
        _deadlines.Lateness(trace).DefaultIfEmpty().Max();
}

// Prefer completed activities. A matching task name takes precedence over its event aliases.
// Count standalone event deadlines too, without charging the corresponding trace steps twice.
internal sealed class Deadlines
{
    private readonly float _common;
    private readonly IReadOnlyDictionary<string, float>? _byName;

    internal Deadlines(float dueDate) => _common = dueDate;
    internal Deadlines(IReadOnlyDictionary<string, float> byName) =>
        _byName = byName ?? throw new ArgumentNullException(nameof(byName));

    internal IEnumerable<double> Lateness(SimulationTrace trace)
    {
        if (_byName is null)
        {
            if (trace.Activities.Count > 0)
                foreach (var activity in trace.Activities) yield return (double)activity.EndTime - _common;
            else
                foreach (var step in trace.Steps)
                    if (!step.IsControllable) yield return (double)step.EndTime - _common;
            yield break;
        }

        var covered = new HashSet<(string Event, float Time)>();
        foreach (var activity in trace.Activities)
        {
            covered.Add((activity.StartEvent, activity.StartTime));
            covered.Add((activity.EndEvent, activity.EndTime));
            if (_byName.TryGetValue(activity.TaskName, out var due) ||
                _byName.TryGetValue(activity.EndEvent, out due) || _byName.TryGetValue(activity.StartEvent, out due))
                yield return (double)activity.EndTime - due;
        }
        foreach (var step in trace.Steps)
        {
            var name = step.Event.ToString()!;
            if (!covered.Contains((name, step.EndTime)) && _byName.TryGetValue(name, out var due))
                yield return (double)step.EndTime - due;
        }
    }
}

/// <summary>Charges consecutive activities on each resource, by task name or start/end event aliases.</summary>
public sealed class SequenceDependentSetupObjective : IScheduleObjective
{
    private readonly IReadOnlyDictionary<(string FromTask, string ToTask), double> _costs;
    private readonly double _defaultSetup;

    public SequenceDependentSetupObjective(IReadOnlyDictionary<(string FromTask, string ToTask), double> setupCosts,
        double defaultSetup = 0)
    {
        _costs = setupCosts ?? throw new ArgumentNullException(nameof(setupCosts));
        _defaultSetup = defaultSetup;
    }

    public string Name => "SequenceDependentSetup";
    public bool IsMinimization => true;

    public double Evaluate(SimulationTrace trace, ISchedulingProblem? problem = null)
    {
        double total = 0;
        foreach (var resource in trace.Activities.GroupBy(activity => activity.ResourceName))
        {
            ResourceActivity? previous = null;
            foreach (var current in resource.OrderBy(activity => activity.StartTime))
            {
                if (previous is not null)
                {
                    if (!_costs.TryGetValue((previous.TaskName, current.TaskName), out var cost) &&
                        !_costs.TryGetValue((previous.StartEvent, current.StartEvent), out cost) &&
                        !_costs.TryGetValue((previous.EndEvent, current.EndEvent), out cost))
                        cost = _defaultSetup;
                    total += cost;
                }
                previous = current;
            }
        }
        return total;
    }
}

/// <summary>Maximizes the number of products completed per unit time.</summary>
public sealed class CyclicThroughputObjective : IScheduleObjective
{
    private readonly int _completedProducts;

    public CyclicThroughputObjective(int completedProducts)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(completedProducts);
        _completedProducts = completedProducts;
    }

    public string Name => "CyclicThroughput";
    public bool IsMinimization => false;
    public double Evaluate(SimulationTrace trace, ISchedulingProblem? problem = null) =>
        (double)_completedProducts / trace.Makespan;
    public double AverageCycleTime(SimulationTrace trace) => (double)trace.Makespan / _completedProducts;
}
