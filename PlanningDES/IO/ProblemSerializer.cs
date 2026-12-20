using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using PlanningDES.Core;
using PlanningDES.Problems.Fjsp;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.IO;

/// <summary>Scheduling metadata keyed by the event aliases in a companion automaton.</summary>
public sealed class ProblemDefinitionDto
{
    public string Name { get; set; } = string.Empty;
    public int? Depth { get; set; }
    public List<EventDurationDto> Durations { get; set; } = [];
    public List<ResourceOperationDto> ResourceOperations { get; set; } = [];
    public EnergyProfileDto? EnergyProfile { get; set; }
    public List<ProductTypeDto> ProductTypes { get; set; } = [];
    /// <summary>Omit to infer demand. An explicit empty dictionary requests no events.</summary>
    public Dictionary<string, uint>? BaseEventCounts { get; set; }
    public Dictionary<string, float> ReleaseDates { get; set; } = [];
    public Dictionary<string, float> DueDates { get; set; } = [];
    public FjspInstance? FjspInstanceData { get; set; }
}

public sealed record EventDurationDto(string StartEvent, string EndEvent, float Duration);
public sealed record ResourceOperationDto(string ResourceName, string TaskName, string StartEvent,
    string EndEvent, float NominalDuration);
public sealed record ProductTypeDto(string Name, Dictionary<string, uint> EventCounts, int EventDepth,
    double Weight = 1.0);

public sealed class EnergyProfileDto
{
    public Dictionary<string, double> EventEnergyCosts { get; set; } = [];
    public Dictionary<string, double> ActivePowerRates { get; set; } = [];
    public double IdlePowerRate { get; set; }
    public double DefaultActivePowerRate { get; set; } = 1.0;
}

/// <summary>Exchanges scheduling metadata as JSON and loads automata using UltraDES.</summary>
public static class ProblemSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Exports one batch and its timing and resource models, without requiring global synthesis.</summary>
    public static string ExportDefinitionToJson(ISchedulingProblem problem, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var generic = problem as GenericSchedulingProblem;
        var instance = (problem as FjspSchedulingProblem)?.Instance;
        var definition = new ProblemDefinitionDto
        {
            Name = name ?? generic?.Name ?? instance?.Name ?? problem.GetType().Name,
            Depth = problem.Depth,
            BaseEventCounts = ByAlias(problem.InitialRestrition(1).Counts),
            FjspInstanceData = instance
        };
        foreach (var (start, row) in problem.InitialScheduler.TimeTable)
            foreach (var (end, duration) in row)
                definition.Durations.Add(new(Alias(start), Alias(end), duration));

        if (problem is IResourceMappedProblem mapped)
            foreach (var op in mapped.ResourceMap.Operations)
                definition.ResourceOperations.Add(new(op.ResourceName, op.TaskName, Alias(op.StartEvent),
                    Alias(op.EndEvent), op.NominalDuration));
        if (problem is IEnergyAwareProblem energy)
        {
            var profile = energy.EnergyProfile;
            definition.EnergyProfile = new EnergyProfileDto
            {
                EventEnergyCosts = ByAlias(profile.EventEnergyCosts),
                ActivePowerRates = profile.ActivePowerRates.ToDictionary(),
                IdlePowerRate = profile.IdlePowerRate,
                DefaultActivePowerRate = profile.DefaultActivePowerRate
            };
        }
        if (problem is IMultiProductProblem multi)
            foreach (var product in multi.ProductTypes)
                definition.ProductTypes.Add(new(product.Name, ByAlias(product.ControllableEventCounts),
                    product.EventDepth, generic?.ProductWeights[product.Name] ?? 1.0));
        if (generic is not null)
        {
            definition.ReleaseDates = ByAlias(generic.ReleaseDates);
            definition.DueDates = generic.DueDates.ToDictionary();
        }
        return JsonSerializer.Serialize(definition, JsonOptions);
    }

    public static ProblemDefinitionDto ImportDefinitionFromJson(string json) =>
        JsonSerializer.Deserialize<ProblemDefinitionDto>(json, JsonOptions)
        ?? throw new JsonException("Expected a scheduling problem definition.");

    public static GenericSchedulingProblem LoadFromAdsFile(string adsFilePath, ProblemDefinitionDto? metadata = null,
        string? name = null) => FromSupervisor(DFA.FromAdsFile(adsFilePath), metadata, name);

    public static GenericSchedulingProblem LoadFromAdsString(string adsContent, ProblemDefinitionDto? metadata = null,
        string? name = null) => FromSupervisor(DFA.FromAdsString(adsContent), metadata, name);

    public static GenericSchedulingProblem LoadFromXmlFile(string xmlFilePath, ProblemDefinitionDto? metadata = null,
        string? name = null) => FromSupervisor(DFA.FromXMLFile(xmlFilePath), metadata, name);

    public static GenericSchedulingProblem LoadFromXmlString(string xmlContent, ProblemDefinitionDto? metadata = null,
        string? name = null) => FromSupervisor(DFA.FromXMLString(xmlContent), metadata, name);

    public static GenericSchedulingProblem LoadFromWmodFile(string wmodFilePath, ProblemDefinitionDto? metadata = null,
        bool synthesizeMonolithic = true, bool synthesizeLocalModular = true)
    {
        DFA.FromWmodFile(wmodFilePath, out var plants, out var specs);
        var builder = new SchedulingProblemBuilder().AddPlants(plants).AddSpecifications(specs)
            .SynthesizeMonolithic(synthesizeMonolithic).SynthesizeLocalModular(synthesizeLocalModular);
        var events = plants.Concat(specs).SelectMany(dfa => dfa.Events);
        return Configure(builder, events, metadata, Path.GetFileNameWithoutExtension(wmodFilePath));
    }

    /// <summary>ADS renumbers event aliases to odd/even integers. Use XML to retain original aliases.</summary>
    public static void SaveAutomatonToAds(DFA automaton, string adsFilePath) => automaton.ToAdsFile(adsFilePath);

    public static void SaveAutomatonToXml(DFA automaton, string xmlFilePath) => automaton.ToXMLFile(xmlFilePath);

    private static GenericSchedulingProblem FromSupervisor(DFA supervisor, ProblemDefinitionDto? metadata, string? name)
    {
        var builder = new SchedulingProblemBuilder().WithMonolithicSupervisor(supervisor)
            .WithLocalSupervisors([supervisor]);
        return Configure(builder, supervisor.Events, metadata, supervisor.Name, name);
    }

    private static GenericSchedulingProblem Configure(SchedulingProblemBuilder builder, IEnumerable<AbstractEvent> events,
        ProblemDefinitionDto? metadata, string defaultName, string? name = null)
    {
        builder.WithName(name ?? (string.IsNullOrWhiteSpace(metadata?.Name) ? defaultName : metadata.Name));
        if (metadata is null) return builder.Build();

        var aliases = events.Distinct().ToDictionary(Alias, StringComparer.Ordinal);
        AbstractEvent Resolve(string alias) => aliases.TryGetValue(alias, out var e) ? e :
            throw new InvalidDataException($"Event '{alias}' in scheduling metadata is absent from the automaton.");

        if (metadata.Depth is int depth) builder.WithDepth(depth);
        foreach (var duration in metadata.Durations)
            builder.WithEventDuration(Resolve(duration.StartEvent), Resolve(duration.EndEvent), duration.Duration);
        foreach (var op in metadata.ResourceOperations)
            builder.WithResourceOperation(op.ResourceName, op.TaskName, Resolve(op.StartEvent), Resolve(op.EndEvent),
                op.NominalDuration);
        if (metadata.EnergyProfile is { } profile)
            builder.WithEnergyProfile(new EnergyProfile(
                profile.EventEnergyCosts.ToDictionary(pair => Resolve(pair.Key), pair => pair.Value),
                profile.ActivePowerRates, profile.IdlePowerRate, profile.DefaultActivePowerRate));
        foreach (var product in metadata.ProductTypes)
        {
            var counts = product.EventCounts.ToDictionary(pair => Resolve(pair.Key), pair => pair.Value);
            builder.AddProductType(new ProductType(product.Name, counts, product.EventDepth), product.Weight);
        }
        if (metadata.BaseEventCounts is { } batch)
            builder.WithBaseRestriction(batch.Select(pair => (Resolve(pair.Key), pair.Value)));
        foreach (var (alias, time) in metadata.ReleaseDates) builder.WithReleaseDate(Resolve(alias), time);
        foreach (var (key, due) in metadata.DueDates) builder.WithDueDate(key, due);
        return builder.Build();
    }

    private static string Alias(AbstractEvent e) => e is Event ev ? ev.Alias : e.ToString()!;

    private static Dictionary<string, TValue> ByAlias<TValue>(IReadOnlyDictionary<AbstractEvent, TValue> entries) =>
        entries.ToDictionary(pair => Alias(pair.Key), pair => pair.Value);
}
