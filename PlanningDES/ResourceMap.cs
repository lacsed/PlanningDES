using System.Collections.Generic;
using System.Linq;
using UltraDES;

namespace PlanningDES;

/// <summary>Identifies a task on a resource by its start and end events and nominal duration.</summary>
public sealed record ResourceOperation(string ResourceName, string TaskName, AbstractEvent StartEvent,
    AbstractEvent EndEvent, float NominalDuration);

/// <summary>Indexes operations without requiring start or end events to be unique.</summary>
public sealed class ResourceMap
{
    /// <summary>Snapshots the operations in declaration order and builds the three lookup indexes.</summary>
    public ResourceMap(IEnumerable<ResourceOperation> operations)
    {
        Operations = operations.ToList().AsReadOnly();
        ByStartEvent = Operations.ToLookup(op => op.StartEvent);
        ByEndEvent = Operations.ToLookup(op => op.EndEvent);
        ByResourceName = Operations.ToLookup(op => op.ResourceName);
        Resources = ByResourceName.Select(group => group.Key).ToList().AsReadOnly();
    }

    /// <summary>Gets all operations in declaration order.</summary>
    public IReadOnlyList<ResourceOperation> Operations { get; }

    /// <summary>Gets distinct resource names in order of first appearance.</summary>
    public IReadOnlyList<string> Resources { get; }

    /// <summary>Gets operations by start event. Unknown keys yield an empty sequence.</summary>
    public ILookup<AbstractEvent, ResourceOperation> ByStartEvent { get; }

    /// <summary>Gets operations by end event. Unknown keys yield an empty sequence.</summary>
    public ILookup<AbstractEvent, ResourceOperation> ByEndEvent { get; }

    /// <summary>Gets operations by resource name. Unknown keys yield an empty sequence.</summary>
    public ILookup<string, ResourceOperation> ByResourceName { get; }
}

/// <summary>A scheduling problem that relates events to resource operations.</summary>
public interface IResourceMappedProblem
{
    /// <summary>Gets the problem's resource and operation indexes.</summary>
    ResourceMap ResourceMap { get; }
}
