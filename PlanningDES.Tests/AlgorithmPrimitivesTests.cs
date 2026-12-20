using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using PlanningDES.Algorithms;
using PlanningDES.IO;
using PlanningDES.Problems;
using PlanningDES.Simulation;
using UltraDES;
using Xunit;

namespace PlanningDES.Tests;

public class AlgorithmPrimitivesTests
{
    [Fact]
    public void LowerBoundsAreAdmissibleAlongOptimalSmallFactoryTrace()
    {
        var sf = new SmallFactory();
        var byName = sf.Events.ToDictionary(e => e.ToString()!);
        // Optimal n=2 makespan is 25
        var seq = new[] { byName["1"], byName["2"], byName["3"], byName["1"], byName["4"], byName["2"], byName["3"], byName["4"] };
        const float optimalMakespan = 25f;

        var zero = ZeroLowerBound.Instance;
        var remWork = RemainingWorkLowerBound.Instance;
        var crit = CriticalResourceLowerBound.Instance;

        var scheduler = sf.InitialScheduler;
        var remaining = sf.InitialRestrition(2);

        // Initial check: M1 needs 2*10=20, M2 needs 2*5=10 -> LB = 20 <= 25
        Assert.Equal(0f, zero.EstimateRemainingTime(scheduler, remaining, sf));
        Assert.Equal(20f, crit.EstimateRemainingTime(scheduler, remaining, sf));
        Assert.Equal(20f, remWork.EstimateRemainingTime(scheduler, remaining, sf));

        foreach (var ev in seq)
        {
            float lbCrit = crit.EstimateRemainingTime(scheduler, remaining, sf);
            float lbRem = remWork.EstimateRemainingTime(scheduler, remaining, sf);
            float remainingActual = optimalMakespan - scheduler.ElapsedTime;

            Assert.True(lbCrit <= remainingActual + 1e-4f, $"Critical LB {lbCrit} exceeded remaining actual {remainingActual}");
            Assert.True(lbRem <= remainingActual + 1e-4f, $"RemainingWork LB {lbRem} exceeded remaining actual {remainingActual}");

            scheduler = scheduler.Update(ev);
            if (remaining.Counts.ContainsKey(ev))
                remaining = remaining.Update(ev);
        }

        Assert.Equal(0f, crit.EstimateRemainingTime(scheduler, remaining, sf));
        Assert.Equal(0f, remWork.EstimateRemainingTime(scheduler, remaining, sf));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SchedulingEnvironmentRunsMonolithicAndModularAndSupportsCloning(bool useModular)
    {
        var sf = new SmallFactory();
        var env = new SchedulingEnvironment(sf, useModular: useModular);
        var obs0 = env.Reset(products: 2);

        Assert.Equal(env.ObservationDimension, obs0.Length);
        Assert.All(obs0, v => Assert.True(float.IsFinite(v) && v >= 0f && v <= 1f));
        Assert.False(env.IsDone);

        var mask0 = env.GetActionMask();
        Assert.Equal(env.ActionCount, mask0.Length);
        Assert.Contains(true, mask0);

        // Invalid action penalty test
        int invalidIdx = Array.IndexOf(mask0, false);
        var badStep = env.Step(invalidIdx);
        Assert.True(badStep.Reward < 0);
        Assert.Equal(0, env.StepCount);

        // Execute 1 valid step then clone
        var firstAction = env.GetValidActions()[0];
        env.Step(firstAction);
        var clone = env.Clone();

        while (!env.IsDone)
        {
            var valid = env.GetValidActions();
            var next = valid.OrderBy(e => env.CurrentScheduler[e]).ThenBy(e => e.IsControllable ? 0 : 1).First();
            env.Step(next);
        }

        Assert.True(env.IsGoal);
        Assert.Equal(25f, env.CurrentTime);
        Assert.Equal(8, env.StepCount);

        // Clone remained untouched at step 1
        Assert.Equal(1, clone.StepCount);
        Assert.False(clone.IsDone);
    }

    [Fact]
    public void OptimizationModelExporterProducesValidStructuredJson()
    {
        var sf = new SmallFactory();
        var snap = OptimizationModelExporter.BuildSnapshot(sf, products: 2, includeTransitions: true);

        Assert.Equal(2, snap.Products);
        Assert.Equal(2, snap.Resources.Count);
        Assert.Equal(2, snap.Tasks.Count);
        Assert.Equal(4, snap.Events.Count);
        Assert.NotNull(snap.Transitions);
        Assert.True(snap.Transitions!.Count > 0);

        string json = OptimizationModelExporter.ExportToJson(snap, indented: false);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("SmallFactory", doc.RootElement.GetProperty("ProblemName").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("Tasks").GetArrayLength());

        var modSnap = OptimizationModelExporter.BuildModularSnapshot(sf, products: 3);
        Assert.Equal(3, modSnap.Products);
        Assert.Null(modSnap.Transitions);
    }

    [Fact]
    public void SimulateWithDisruptionsAppliesResourceFaultsAndProbabilisticRework()
    {
        var sf = new SmallFactory();
        var byName = sf.Events.ToDictionary(e => e.ToString()!);
        var seq = new[] { byName["1"], byName["2"], byName["3"], byName["4"] };

        var baseline = TimedSequenceSimulator.Simulate(sf, seq);
        Assert.Equal(15f, baseline.Makespan);

        var fault = new ResourceFaultEvent("M1", startTime: 2f, repairDuration: 5f, reason: "Maintenance");
        var rework = new ReworkProbabilityModel().SetRule(byName["4"], probability: 1.0, extraMultiplier: 0.5f);
        var scenario = new DisruptionScenario([fault], rework, "FaultAndReworkTest");

        var disrupted = TimedSequenceSimulator.SimulateWithDisruptions(sf, seq, scenario, seed: 42);
        Assert.True(disrupted.Trace.ReachedTargetState);
        Assert.Equal(1, disrupted.FaultsTriggered);
        Assert.Equal(5f, disrupted.TotalFaultDowntime);
        Assert.Equal(1, disrupted.ReworkEventsTriggered);
        Assert.Equal(2.5f, disrupted.TotalReworkDelay);
        Assert.Equal(22.5f, disrupted.Trace.Makespan, 3);
        Assert.Equal(2, disrupted.DisruptionLog.Count);

        var randomScenario = DisruptionScenario.CreateRandomFaults(["M1", "M2"], horizon: 100f, mtbf: 20.0, mttr: 3.0, seed: 7);
        Assert.True(randomScenario.Faults.Count > 0);
        for (int i = 1; i < randomScenario.Faults.Count; i++)
            Assert.True(randomScenario.Faults[i - 1].StartTime <= randomScenario.Faults[i].StartTime);
    }
}
