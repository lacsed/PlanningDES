using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using UltraDES;

namespace PlanningDES.IO;

/// <summary>Structured task entry for MILP / CP-SAT solvers.</summary>
public sealed record OptimizationTaskDto(
    string ResourceName,
    string TaskName,
    string StartEvent,
    string EndEvent,
    float Duration,
    uint DemandCount);

/// <summary>Resource power metadata for MILP / CP-SAT solvers.</summary>
public sealed record OptimizationResourceDto(string Name, double WorkingPower, double IdlePower);

/// <summary>Event metadata including controllability, demand, and initial clock.</summary>
public sealed record OptimizationEventDto(string Alias, bool IsControllable, uint InitialDemand, float? InitialClock);

/// <summary>Directed supervisor transition for exact graph-based formulations.</summary>
public sealed record OptimizationTransitionDto(string FromState, string Event, string ToState);

/// <summary>Complete structured snapshot of a DES scheduling problem for OR-Tools CP-SAT, HiGHS, Pyomo, or Gurobi.</summary>
public sealed record OptimizationModelSnapshot(
    string ProblemName,
    int Products,
    int Depth,
    IReadOnlyList<OptimizationResourceDto> Resources,
    IReadOnlyList<OptimizationTaskDto> Tasks,
    IReadOnlyList<OptimizationEventDto> Events,
    IReadOnlyDictionary<string, float> ReleaseDates,
    IReadOnlyDictionary<string, float> DueDates,
    IReadOnlyList<OptimizationTransitionDto>? Transitions);

/// <summary>Exports PlanningDES problems to structured JSON models consumable by MILP and CP-SAT solvers.</summary>
public static class OptimizationModelExporter
{
    private static readonly JsonSerializerOptions IndentedOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Builds a structured optimization snapshot from a monolithic scheduling problem.</summary>
    public static OptimizationModelSnapshot BuildSnapshot(
        ISchedulingProblem problem,
        int products = 1,
        bool includeTransitions = false,
        string? problemName = null,
        IReadOnlyDictionary<string, float>? releaseDates = null,
        IReadOnlyDictionary<string, float>? dueDates = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(products);

        var demand = problem.InitialRestrition(products);
        var (resources, tasks) = ExtractResourcesAndTasks(problem, problem.InitialScheduler, demand);
        var events = ExtractEvents(problem.Events, problem.InitialScheduler, demand);

        List<OptimizationTransitionDto>? transitions = null;
        if (includeTransitions)
        {
            transitions = new List<OptimizationTransitionDto>();
            foreach (var (from, outgoing) in problem.Transitions)
            {
                string fromLabel = from.ToString()!;
                foreach (var (ev, to) in outgoing)
                    transitions.Add(new OptimizationTransitionDto(fromLabel, ev.ToString()!, to.ToString()!));
            }
        }

        return new OptimizationModelSnapshot(
            problemName ?? problem.GetType().Name,
            products,
            problem.Depth,
            resources,
            tasks,
            events,
            releaseDates ?? new Dictionary<string, float>(),
            dueDates ?? new Dictionary<string, float>(),
            transitions?.AsReadOnly());
    }

    /// <summary>Builds a structured optimization snapshot from a local-modular scheduling problem.</summary>
    public static OptimizationModelSnapshot BuildModularSnapshot(
        IModularSchedulingProblem problem,
        int products = 1,
        string? problemName = null,
        IReadOnlyDictionary<string, float>? releaseDates = null,
        IReadOnlyDictionary<string, float>? dueDates = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(products);

        var demand = problem.InitialModularRestriction(products);
        var (resources, tasks) = ExtractResourcesAndTasks(problem, problem.InitialScheduler, demand);
        var events = ExtractEvents(problem.Events, problem.InitialScheduler, demand);

        return new OptimizationModelSnapshot(
            problemName ?? problem.GetType().Name,
            products,
            problem.Depth,
            resources,
            tasks,
            events,
            releaseDates ?? new Dictionary<string, float>(),
            dueDates ?? new Dictionary<string, float>(),
            null);
    }

    /// <summary>Serializes a scheduling problem directly to JSON for external MILP/CP-SAT solvers.</summary>
    public static string ExportToJson(
        ISchedulingProblem problem,
        int products = 1,
        bool includeTransitions = false,
        bool indented = true,
        string? problemName = null) =>
        ExportToJson(BuildSnapshot(problem, products, includeTransitions, problemName), indented);

    /// <summary>Serializes a previously built <see cref="OptimizationModelSnapshot"/> to JSON.</summary>
    public static string ExportToJson(OptimizationModelSnapshot snapshot, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return JsonSerializer.Serialize(snapshot, indented ? IndentedOptions : CompactOptions);
    }

    private static (IReadOnlyList<OptimizationResourceDto>, IReadOnlyList<OptimizationTaskDto>) ExtractResourcesAndTasks(
        object problem, Scheduler scheduler, Restriction demand)
    {
        var energy = (problem as IEnergyAwareProblem)?.EnergyProfile;
        var map = (problem as IResourceMappedProblem)?.ResourceMap;

        var tasks = new List<OptimizationTaskDto>();
        var resourceNames = new List<string>();
        var seenResources = new HashSet<string>(StringComparer.Ordinal);

        if (map is not null)
        {
            foreach (var r in map.Resources)
                if (seenResources.Add(r)) resourceNames.Add(r);

            foreach (var op in map.Operations)
            {
                tasks.Add(new OptimizationTaskDto(
                    op.ResourceName,
                    op.TaskName,
                    op.StartEvent.ToString()!,
                    op.EndEvent.ToString()!,
                    op.NominalDuration,
                    demand[op.StartEvent]));
            }
        }
        else
        {
            foreach (var (start, ends) in scheduler.TimeTable)
            {
                foreach (var (end, dt) in ends)
                {
                    string resName = $"R_{start}";
                    if (seenResources.Add(resName)) resourceNames.Add(resName);
                    tasks.Add(new OptimizationTaskDto(
                        resName,
                        $"{start}->{end}",
                        start.ToString()!,
                        end.ToString()!,
                        dt,
                        demand[start]));
                }
            }
        }

        var resources = resourceNames
            .Select(r => new OptimizationResourceDto(
                r,
                energy?.GetActivePower(r) ?? 0.0,
                energy?.IdlePowerRate ?? 0.0))
            .ToList()
            .AsReadOnly();

        return (resources, tasks.AsReadOnly());
    }

    private static IReadOnlyList<OptimizationEventDto> ExtractEvents(
        IEnumerable<AbstractEvent> events, Scheduler scheduler, Restriction demand) =>
        events.Distinct()
            .Select(e =>
            {
                float clock = scheduler[e];
                return new OptimizationEventDto(
                    e.ToString()!,
                    e.IsControllable,
                    demand[e],
                    float.IsFinite(clock) ? clock : null);
            })
            .ToList()
            .AsReadOnly();
}
