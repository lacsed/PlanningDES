using System.Collections.Generic;
using UltraDES;

namespace PlanningDES;

/// <summary>Describes the controllable event counts and total event depth for one unit of a product.</summary>
public sealed record ProductType(string Name, IReadOnlyDictionary<AbstractEvent, uint> ControllableEventCounts,
    int EventDepth);

/// <summary>A scheduling problem that accepts a production order by product name.</summary>
public interface IMultiProductProblem
{
    /// <summary>Gets the supported product types.</summary>
    IReadOnlyList<ProductType> ProductTypes { get; }

    /// <summary>Builds the event counts required for the specified quantities.</summary>
    Restriction InitialRestriction(IReadOnlyDictionary<string, int> productQuantities);

    /// <summary>Returns the event depth for the specified quantities.</summary>
    int ComputeDepth(IReadOnlyDictionary<string, int> productQuantities);
}
