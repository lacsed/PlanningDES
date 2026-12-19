using System.Collections.Generic;
using UltraDES;

namespace PlanningDES;

/// <summary>Combines one-time event costs with power consumed during a scheduling step.</summary>
/// <param name="EventEnergyCosts">Fixed energy charged when each event fires.</param>
/// <param name="ActivePowerRates">Energy per unit time for each named active resource.</param>
/// <param name="IdlePowerRate">Power consumed when no task or resource is active.</param>
/// <param name="DefaultActivePowerRate">Power per unnamed task or resource without an explicit rate.</param>
public sealed record EnergyProfile(
    IReadOnlyDictionary<AbstractEvent, double> EventEnergyCosts,
    IReadOnlyDictionary<string, double> ActivePowerRates,
    double IdlePowerRate = 0.0,
    double DefaultActivePowerRate = 1.0)
{
    /// <summary>Gets the fixed cost of an event, or zero if no cost is specified.</summary>
    public double GetEventEnergy(AbstractEvent e) => EventEnergyCosts.GetValueOrDefault(e);

    /// <summary>Gets the resource's power rate, falling back to the default active rate.</summary>
    public double GetActivePower(string resourceName) =>
        ActivePowerRates.GetValueOrDefault(resourceName, DefaultActivePowerRate);

    /// <summary>Charges the event once and integrates power over the time leading up to it.</summary>
    /// <remarks>Each named resource contributes its rate. Remaining unnamed tasks use the default rate.</remarks>
    public double ComputeStepEnergy(AbstractEvent e, double deltaTime, int activeTasks,
        IEnumerable<string>? activeResources = null)
    {
        var power = 0.0;
        var named = 0;
        if (activeResources is not null)
        {
            foreach (var resource in activeResources)
            {
                power += GetActivePower(resource);
                named++;
            }
        }

        if (activeTasks > named) power += (activeTasks - named) * DefaultActivePowerRate;
        else if (named == 0) power = IdlePowerRate;

        return GetEventEnergy(e) + deltaTime * power;
    }
}

/// <summary>A scheduling problem that provides energy costs for its events and resources.</summary>
public interface IEnergyAwareProblem
{
    /// <summary>Gets the problem's energy model.</summary>
    EnergyProfile EnergyProfile { get; }
}
