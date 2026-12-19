using PlanningDES.Problems.Fjsp;
using PlanningDES.Simulation;
using UltraDES;

namespace PlanningDES.Tests;

public class FjspTranslatorTests
{
    [Fact]
    public void ParsePreservesOneBasedMachinesAndZeroBasedJobsAndOperations()
    {
        var instance = FjspInstance.Parse("""
            # jobs, machines, average number of options
            2 3 1.33

            2  2 1 3.5 3 2  1 2 7   # two operations
            1  1 3 6
            """, "shop");
        Assert.Equal("shop", instance.Name);
        Assert.Equal(3, instance.MachineCount);
        Assert.Equal(new[] { 0, 1 }, instance.Jobs.Select(j => j.JobId));
        var first = instance.Jobs[0].Operations;
        Assert.Equal(new[] { 0, 1 }, first.Select(op => op.OperationIndex));
        Assert.Equal(new FjspMachineOption[] { new(1, 3.5f), new(3, 2) }, first[0].Options);
        Assert.Equal(new FjspMachineOption(2, 7), Assert.Single(first[1].Options));
        Assert.Equal(1, Assert.Single(instance.Jobs[1].Operations).JobId);
    }

    [Theory]
    [InlineData("0 1")]
    [InlineData("1 2\n1 2 1 3 1 4")] // duplicate machine
    [InlineData("1 2\n1 1 3 5")]
    [InlineData("1 2\n1 1 1 0")]
    [InlineData("1 2\n1 1 1 NaN")]
    [InlineData("1 2\n1 1 1")]
    [InlineData("2 2\n1 1 1 3")]
    [InlineData("1 2\n1 1 1 3\n1 1 2 4")]
    public void MalformedInputReportsInstanceAndLine(string input)
    {
        var error = Assert.Throws<FormatException>(() => FjspInstance.Parse(input, "bad"));
        Assert.StartsWith("bad, line ", error.Message);
    }

    [Theory]
    [InlineData("2x2", 2, 2, 4, 14, "12 12")]
    [InlineData("3x3", 3, 3, 9, 27, "123 231 312")]
    [InlineData("2x3", 2, 3, 10, 15, "123 213")]
    public void BenchmarkRoutesReachBothTargets(string name, int jobs, int machines, int options,
        int makespan, string machineOrder)
    {
        var instance = name switch
        {
            "2x2" => FjspBenchmarks.CreateSmall2x2(),
            "3x3" => FjspBenchmarks.CreateBlocking3x3(),
            _ => FjspBenchmarks.CreateFlexible2x3()
        };
        var p = FjspTranslator.Translate(instance);
        Assert.Equal(machines, p.Plants.Count);
        Assert.Equal(jobs, p.Specifications.Count);
        Assert.Equal(jobs + machines, p.LocalSupervisors.Count);
        Assert.All(p.LocalSupervisors, s => Assert.NotEmpty(s.Transitions));
        Assert.NotEmpty(p.Supervisor.Transitions);
        Assert.Equal(options, p.ResourceMap.Operations.Count);
        Assert.Equal(2 * options, p.Events.Distinct().Count());
        var events = new List<AbstractEvent>();
        var routes = machineOrder.Split(' ');
        for (int j = 0; j < jobs; j++)
        for (int i = 0; i < routes[j].Length; i++)
        {
            int machine = routes[j][i] - '0';
            var start = p.GetStartEvent(j, i, machine);
            var finish = p.GetFinishEvent(j, i, machine);
            Assert.True(start.IsControllable);
            Assert.False(finish.IsControllable);
            Assert.Equal(1u, p.InitialRestrition(1)[start]);
            events.AddRange([start, finish]);
        }
        Assert.Equal(p.Depth, events.Count);
        Assert.True(SequenceValidator.Validate(p, events, products: 1, checkTiming: true).IsValid);
        Assert.True(SequenceValidator.ValidateModular(p, events, products: 1, checkTiming: true).IsValid);
        var global = TimedSequenceSimulator.Simulate(p, events);
        var local = TimedSequenceSimulator.SimulateModular(p, events);
        Assert.True(global.ReachedTargetState && local.ReachedTargetState);
        Assert.Equal((float)makespan, global.Makespan);
        Assert.Equal(global.Makespan, local.Makespan);
        Assert.Equal(global.TotalEnergy, local.TotalEnergy, 8);
    }

    [Fact]
    public void MachineHoldsCompletedPartUntilTransferThenAcceptsAnotherJob()
    {
        var p = FjspTranslator.Translate(FjspBenchmarks.CreateSmall2x2());
        var competing = p.GetStartEvent(1, 0, 1);
        var transfer = p.GetStartEvent(0, 1, 2);
        var global = p.InitialState;
        var local = p.InitialModularState;
        void Fire(AbstractEvent e)
        {
            global = p.Transitions[global][e];
            Assert.True(p.TryTransition(local, e, out var next));
            local = next!;
        }

        Assert.Contains(competing, p.GetEnabledEvents(local));
        Fire(p.GetStartEvent(0, 0, 1));
        Fire(p.GetFinishEvent(0, 0, 1));
        Assert.Equal(0u, local.ActiveTasks);
        Assert.False(local.ComponentStates[0].IsMarked);
        Assert.DoesNotContain(competing, p.Transitions[global].Keys);
        Assert.DoesNotContain(competing, p.GetEnabledEvents(local));
        Assert.False(p.TryTransition(local, competing, out _));
        Fire(transfer);
        Assert.True(local.ComponentStates[0].IsMarked);
        Fire(competing);
        Assert.Equal(2u, local.ActiveTasks);
    }

    [Fact]
    public void ThirdAdmissionThatWouldCloseACircularWaitIsVetoed()
    {
        var p = FjspTranslator.Translate(FjspBenchmarks.CreateBlocking3x3());
        var a = p.GetStartEvent(0, 0, 1);
        var b = p.GetStartEvent(1, 0, 2);
        var c = p.GetStartEvent(2, 0, 3);
        var global = p.Transitions[p.Transitions[p.InitialState][a]][b];
        Assert.DoesNotContain(c, p.Transitions[global].Keys);
        Assert.True(p.TryTransition(p.InitialModularState, a, out var first));
        Assert.True(p.TryTransition(first!, b, out var second));
        Assert.DoesNotContain(c, p.GetEnabledEvents(second!));
        Assert.False(p.TryTransition(second!, c, out var blocked));
        Assert.Null(blocked);
    }

    [Fact]
    public void LocalOnlyTranslationAllowsSlowerAlternativeAndSameMachineHandoff()
    {
        var p = FjspTranslator.Translate(FjspBenchmarks.CreateFlexible2x3(), new(BuildMonolithicSupervisor: false));
        Assert.Null(p.MonolithicSupervisor);
        var alternative = p.GetStartEvent(0, 0, 2);
        Assert.False(p.InitialRestrition(1).CanFire(alternative));
        AbstractEvent[] route = [alternative, p.GetFinishEvent(0, 0, 2),
            p.GetStartEvent(0, 1, 2), p.GetFinishEvent(0, 1, 2),
            p.GetStartEvent(0, 2, 3), p.GetFinishEvent(0, 2, 3)];
        var trace = TimedSequenceSimulator.SimulateModular(p, route);
        Assert.True(trace.ReachedTargetState);
        Assert.Equal(9f, trace.Makespan);
        Assert.Equal(new[] { "M2", "M2", "M3" }, trace.Activities.Select(a => a.ResourceName));
    }
}
