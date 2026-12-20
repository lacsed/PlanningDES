using System.Collections.Generic;
using System.Linq;
using PlanningDES.Problems;
using PlanningDES.Simulation;
using UltraDES;
using Xunit;

namespace PlanningDES.Tests;

public class AirspaceCorridorUtmTests
{
    [Fact]
    public void SynthesizesMonolithicAndModularCleanly()
    {
        var utm = new AirspaceCorridorUtm();

        Assert.Equal(3, utm.UavCount);
        Assert.Equal(18, utm.Depth);
        Assert.Equal(3, utm.Plants.Count);
        Assert.Equal(2, utm.Specifications.Count);
        Assert.Equal(2, utm.LocalSupervisors.Count);
        Assert.Equal(3, utm.ProductTypes.Count);
        Assert.True(utm.Supervisor.States.Count() > 1);
        Assert.Equal(utm.InitialState, utm.TargetState);
        Assert.Equal(utm.InitialModularState, utm.TargetModularState);
    }

    [Fact]
    public void GeneratesValidSchedulePassingSequenceValidator()
    {
        var utm = new AirspaceCorridorUtm(uavCount: 3);
        var sequence = BuildGreedyValidSequence(utm, products: 1);

        Assert.Equal(utm.Depth, sequence.Count);
        var validation = SequenceValidator.Validate(utm, sequence, batchRestriction: utm.InitialRestrition(1));
        Assert.True(validation.IsValid, string.Join("; ", validation.Violations));

        var trace = TimedSequenceSimulator.Simulate(utm, sequence, energyProfile: utm.EnergyProfile);
        Assert.True(trace.Makespan > 0f);
        Assert.True(trace.TotalEnergy > 0d);
    }

    [Fact]
    public void SupportsModularOnlyAndMultiProductOrders()
    {
        var utm = new AirspaceCorridorUtm(uavCount: 3, buildMonolithic: false);
        var order = new Dictionary<string, int>
        {
            ["FastUav"] = 2,
            ["HeavyUav"] = 1
        };

        var restriction = utm.InitialRestriction(order);
        Assert.Equal(18, utm.ComputeDepth(order));

        var state = utm.InitialModularState;
        var scheduler = utm.InitialScheduler;
        var events = new List<AbstractEvent>();

        while (true)
        {
            var enabled = utm.GetEnabledEvents(state);
            var dueUncontrollable = enabled.FirstOrDefault(e => !e.IsControllable && scheduler[e] == 0f);
            AbstractEvent? chosen = dueUncontrollable;

            if (chosen is null)
            {
                var controllable = enabled.FirstOrDefault(e => e.IsControllable && restriction[e] > 0);
                if (controllable is not null)
                    chosen = controllable;
                else
                {
                    var nextUncontrollable = enabled
                        .Where(e => !e.IsControllable && !float.IsPositiveInfinity(scheduler[e]))
                        .OrderBy(e => scheduler[e])
                        .FirstOrDefault();
                    chosen = nextUncontrollable;
                }
            }

            if (chosen is null)
                break;

            Assert.True(utm.TryTransition(state, chosen, out var nextState));
            state = nextState!;
            scheduler = scheduler.Update(chosen);
            if (chosen.IsControllable)
                restriction = restriction.Update(chosen);
            events.Add(chosen);
        }

        Assert.Equal(utm.TargetModularState, state);
        Assert.Equal(18, events.Count);
    }

    private static List<AbstractEvent> BuildGreedyValidSequence(AirspaceCorridorUtm utm, int products)
    {
        var state = utm.InitialState;
        var scheduler = utm.InitialScheduler;
        var restriction = utm.InitialRestrition(products);
        var result = new List<AbstractEvent>();

        while (true)
        {
            var transitions = utm.Transitions[state];
            var dueUncontrollable = transitions.Keys.FirstOrDefault(e => !e.IsControllable && scheduler[e] == 0f);
            AbstractEvent? chosen = dueUncontrollable;

            if (chosen is null)
            {
                chosen = transitions.Keys.FirstOrDefault(e => e.IsControllable && restriction[e] > 0);
                if (chosen is null)
                {
                    chosen = transitions.Keys
                        .Where(e => !e.IsControllable && !float.IsPositiveInfinity(scheduler[e]))
                        .OrderBy(e => scheduler[e])
                        .FirstOrDefault();
                }
            }

            if (chosen is null)
                break;

            state = transitions[chosen];
            scheduler = scheduler.Update(chosen);
            if (chosen.IsControllable)
                restriction = restriction.Update(chosen);
            result.Add(chosen);
        }

        return result;
    }
}
