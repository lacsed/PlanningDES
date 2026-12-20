using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PlanningDES.Core;
using PlanningDES.IO;
using PlanningDES.Problems;
using PlanningDES.Problems.Fjsp;
using PlanningDES.Simulation;
using UltraDES;
using Xunit;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Tests;

public class GenericModelingTests
{
    [Fact]
    public void RestrictionHashAndEqualityAreOrderIndependentAndPreserveApi()
    {
        var e1 = new Event("a", Controllability.Controllable);
        var e2 = new Event("b", Controllability.Controllable);
        var e3 = new Event("c", Controllability.Uncontrollable);

        var r1 = new Restriction([(e1, 2u), (e2, 3u), (e3, 1u)]);
        var r2 = new Restriction([(e3, 1u), (e1, 2u), (e2, 3u)]);

        Assert.Equal(r1.GetRestrictionHash(), r2.GetRestrictionHash());
        Assert.True(r1.CountsEqual(r2));
        Assert.Equal(6u, r1.TotalRemaining);
        Assert.False(r1.IsEmpty);
        Assert.True(r1.CanFire(e1));

        var updated = r1.Update(e1);
        Assert.Equal(1u, updated[e1]);
        Assert.Equal(2u, r1[e1]); // immutable
        Assert.False(r1.CountsEqual(updated));

        var scaled = updated.Scale(2);
        Assert.Equal(10u, scaled.TotalRemaining);
        Assert.Equal(2u, scaled[e1]);

        var combined = updated.Combine(new Restriction([(e1, 1u)]));
        Assert.True(r1.CountsEqual(combined));
        Assert.Equal(r1.GetRestrictionHash(), combined.GetRestrictionHash());
    }

    [Fact]
    public void UnifiedSchedulableSystemSupportsMonolithicModularAndCustomGoals()
    {
        var sf = new SmallFactory();
        Assert.True(sf.InitialRestrition(2).CountsEqual(sf.InitialRestriction(2)));

        var mono = new MonolithicSchedulableSystem(sf);
        var mod = new ModularSchedulableSystem(sf);
        var untyped = mono.AsUntyped();

        Assert.Equal(sf.Events.Count(), mono.Events.Count());
        Assert.Equal(sf.Events.Count(), mod.Events.Count());
        Assert.True(mono.IsMarkedState(mono.InitialState));
        Assert.True(mod.IsMarkedState(mod.InitialState));
        Assert.Equal(0u, mono.ActiveTasks(mono.InitialState));
        Assert.Equal(0u, mod.ActiveTasks(mod.InitialState));

        var e1 = sf.Events.First(e => e.ToString() == "1");
        Assert.True(mono.TryTransition(mono.InitialState, e1, out var nextMono));
        Assert.True(mod.TryTransition(mod.InitialState, e1, out var nextMod));
        Assert.True(untyped.TryTransition(untyped.InitialState, e1, out var nextUntyped));
        Assert.Equal(1u, mono.ActiveTasks(nextMono));
        Assert.Equal(1u, mod.ActiveTasks(nextMod));
        Assert.Equal(1u, untyped.ActiveTasks(nextUntyped));

        // Goal conditions
        var empty = new Restriction(Array.Empty<(AbstractEvent, uint)>());
        Assert.True(new TargetStateGoalCondition<AbstractState>(sf.TargetState).IsGoal(sf.TargetState, empty));
        Assert.True(new MarkedStateGoalCondition<AbstractState>(s => s.IsMarked).IsGoal(sf.InitialState, empty));
        Assert.True(new TargetStatesGoalCondition<AbstractState>([sf.TargetState]).IsGoal(sf.TargetState, empty));
        Assert.True(new PredicateGoalCondition<AbstractState>((_, rem) => rem.TotalRemaining <= 1).IsGoal(nextMono, new Restriction([(e1, 1u)])));
    }

    [Fact]
    public void SchedulingProblemBuilderBuildsMonolithicAndModularProblems()
    {
        var e1 = new Event("s1", Controllability.Controllable);
        var e2 = new Event("f1", Controllability.Uncontrollable);
        var e3 = new Event("s2", Controllability.Controllable);
        var e4 = new Event("f2", Controllability.Uncontrollable);

        var i1 = new ExpandedState("I1", 0, Marking.Marked);
        var w1 = new ExpandedState("W1", 1);
        var m1 = new DFA(new Transition[] { (i1, e1, w1), (w1, e2, i1) }, i1, "M1");

        var i2 = new ExpandedState("I2", 0, Marking.Marked);
        var w2 = new ExpandedState("W2", 1);
        var m2 = new DFA(new Transition[] { (i2, e3, w2), (w2, e4, i2) }, i2, "M2");

        var b0 = new ExpandedState("B0", 0, Marking.Marked);
        var b1 = new ExpandedState("B1", 0);
        var buf = new DFA(new Transition[] { (b0, e2, b1), (b1, e3, b0) }, b0, "B1");

        var problem = new SchedulingProblemBuilder()
            .WithName("BuiltCell")
            .AddPlants([m1, m2])
            .AddSpecification(buf)
            .SynthesizeMonolithic()
            .SynthesizeLocalModular()
            .WithResourceOperation("M1", "Op1", e1, e2, 6f)
            .WithResourceOperation("M2", "Op2", e3, e4, 4f)
            .WithResourcePower("M1", 5.0, 0.5)
            .WithResourcePower("M2", 3.0, 0.5)
            .AddProductType("A", new Dictionary<AbstractEvent, uint> { [e1] = 1, [e3] = 1 })
            .WithReleaseDate(e1, 0f)
            .WithDueDate("Op2", 12f)
            .Build();

        Assert.Equal("BuiltCell", problem.Name);
        Assert.Equal(6, problem.Supervisor.Size);
        Assert.Single(problem.LocalSupervisors);
        Assert.Equal(2, problem.ResourceMap.Operations.Count);
        Assert.Single(problem.ProductTypes);
        Assert.Equal(12f, problem.DueDates["Op2"]);

        var trace = TimedSequenceSimulator.Simulate(problem, [e1, e2, e3, e4]);
        Assert.True(trace.ReachedTargetState);
        Assert.Equal(10f, trace.Makespan);
        Assert.True(trace.TotalEnergy > 0);
    }

    [Fact]
    public void ScheduleObjectivesEvaluateMakespanEnergyTardinessSetupAndThroughput()
    {
        var sf = new SmallFactory();
        var byName = sf.Events.ToDictionary(e => e.ToString()!);
        var seq = new[] { byName["1"], byName["2"], byName["3"], byName["1"], byName["4"], byName["2"], byName["3"], byName["4"] };
        var trace = TimedSequenceSimulator.Simulate(sf, seq);

        var makespan = new MakespanObjective();
        var energy = new TotalEnergyObjective();
        var tardiness = new TotalTardinessObjective(20f);
        var lateness = new MaxLatenessObjective(20f);
        var throughput = new CyclicThroughputObjective(2);
        var setup = new SequenceDependentSetupObjective(new Dictionary<(string, string), double>
        {
            [("Stage 1", "Stage 1")] = 2.5,
            [("Stage 2", "Stage 2")] = 1.5
        });
        var weighted = new WeightedSumObjective([(makespan, 1.0), (energy, 0.5), (throughput, 10.0)]);

        Assert.Equal(25.0, makespan.Evaluate(trace, sf), 5);
        Assert.Equal(trace.TotalEnergy, energy.Evaluate(trace, sf), 5);
        Assert.Equal(5.0, tardiness.Evaluate(trace, sf), 5);
        Assert.Equal(5.0, lateness.Evaluate(trace, sf), 5);
        Assert.Equal(2.0 / 25.0, throughput.Evaluate(trace, sf), 5);
        Assert.Equal(12.5, throughput.AverageCycleTime(trace), 5);
        Assert.Equal(4.0, setup.Evaluate(trace, sf), 5);
        Assert.Equal(25.0 + 0.5 * trace.TotalEnergy - 10.0 * (2.0 / 25.0), weighted.Evaluate(trace, sf), 5);
    }

    [Fact]
    public void ProblemSerializerRoundTripsJsonAdsAndXml()
    {
        var sf = new SmallFactory();
        string json = ProblemSerializer.ExportDefinitionToJson(sf, "SmallFactory");
        var dto = ProblemSerializer.ImportDefinitionFromJson(json);

        Assert.Equal("SmallFactory", dto.Name);
        Assert.Equal(2, dto.Durations.Count);
        Assert.Equal(2, dto.ResourceOperations.Count);
        Assert.NotNull(dto.EnergyProfile);

        // XML round-trip via temp file
        string xmlPath = Path.Combine(Path.GetTempPath(), $"planningdes_{Guid.NewGuid():N}.xml");
        string adsPath = Path.Combine(Path.GetTempPath(), $"planningdes_{Guid.NewGuid():N}.ads");
        try
        {
            sf.Supervisor.ToXMLFile(xmlPath);
            var loadedXml = ProblemSerializer.LoadFromXmlFile(xmlPath, dto, "FromXml");
            Assert.Equal(sf.Supervisor.Size, loadedXml.Supervisor.Size);
            Assert.Equal(2, loadedXml.ResourceMap.Operations.Count);

            sf.Supervisor.ToAdsFile(adsPath);
            var loadedAds = ProblemSerializer.LoadFromAdsFile(adsPath, dto, "FromAds");
            Assert.Equal(sf.Supervisor.Size, loadedAds.Supervisor.Size);
        }
        finally
        {
            if (File.Exists(xmlPath)) File.Delete(xmlPath);
            if (File.Exists(adsPath)) File.Delete(adsPath);
        }

        // FJSP JSON metadata preservation
        var fjsp = FjspTranslator.Translate(FjspBenchmarks.CreateSmall2x2(), new(false, true));
        var fjspDto = ProblemSerializer.ImportDefinitionFromJson(ProblemSerializer.ExportDefinitionToJson(fjsp));
        Assert.NotNull(fjspDto.FjspInstanceData);
        Assert.Equal(2, fjspDto.FjspInstanceData!.Jobs.Count);
    }
}
