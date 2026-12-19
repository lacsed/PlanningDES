using PlanningDES.Problems;
using PlanningDES.Simulation;
using UltraDES;
using static PlanningDES.Tests.Schedules;

namespace PlanningDES.Tests;

public class ProblemsTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void SmallFactoryRequiresBothStagesPerProduct(int products)
    {
        var p = new SmallFactory();
        var cycle = Events(p, FactoryCycle);
        var counts = p.InitialRestrition(products);
        Assert.Equal(4, p.Depth);
        Assert.Equal(2u * (uint)products, counts.TotalRemaining);
        Assert.Equal((uint)products, counts[cycle[0]]);
        Assert.Equal((uint)products, counts[cycle[2]]);
        Assert.Equal(cycle[0], Assert.Single(p.GetEnabledEvents(p.InitialModularState)));
        Assert.False(p.TryTransition(p.InitialModularState, cycle[2], out _));
        Assert.Equal(new[] { 10f, 5f }, p.ResourceMap.Operations.Select(op => op.NominalDuration));
        Assert.Equal(1.5, p.EnergyProfile.GetActivePower("M1"));
        CheckCycle(p, products == 1 ? cycle : Events(p, Pipeline), 2, 1, 1, products);
    }

    [Fact]
    public void AssemblyRecipesReproduceLegacyBatchAndAllowAnUnevenOrder()
    {
        var p = Fms;
        var balanced = new Dictionary<string, int> { ["ProductA"] = 1, ["ProductB"] = 1 };
        Assert.Equal(new[] { "ProductA", "ProductB" }, p.ProductTypes.Select(t => t.Name));
        Assert.Equal(new[] { 19, 25 }, p.ProductTypes.Select(t => t.EventDepth));
        Assert.Equal(44, p.ComputeDepth(balanced));
        Assert.Equal(p.InitialRestrition(1).Counts, p.InitialRestriction(balanced).Counts);

        var order = new Dictionary<string, int> { ["ProductA"] = 2, ["ProductB"] = 1 };
        Assert.Equal(63, p.ComputeDepth(order));
        var counts = p.InitialRestriction(order);
        Assert.Equal(3u, counts[p._e[61]]);
        Assert.Equal(2u, counts[p._e[51]]);
        Assert.Equal(1u, counts[p._e[53]]);
        Assert.Equal(1u, counts[p._e[81]]);
        Assert.Equal(33u, counts.TotalRemaining);
        Assert.Throws<ArgumentException>(() => p.InitialRestriction(new Dictionary<string, int> { ["C"] = 1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => p.ComputeDepth(new Dictionary<string, int> { ["ProductA"] = -1 }));
    }

    [Fact]
    public void AssemblySupervisorsCoordinateBothRoutesAndAlternativeSetupClocks()
    {
        var p = Fms;
        Assert.True(p.GetEnabledEvents(p.InitialModularState).SetEquals([p._e[11], p._e[21]]));
        Assert.Equal(17, p.ResourceMap.Operations.Count);
        var setups = p.ResourceMap.ByStartEvent[p._e[61]].ToArray();
        Assert.Equal(new[] { p._e[63], p._e[65] }, setups.Select(op => op.EndEvent));
        Assert.All(setups, op => Assert.Equal(15f, op.NominalDuration));
        Assert.Equal(1.8, p.EnergyProfile.GetActivePower("AM"));
        CheckCycle(p, AssemblyBatch(true), 8, 8, 7);
    }

    [Fact]
    public void TransferLineAssemblyRequiresBothInputsInEitherOrder()
    {
        var p = new IndustrialTransferLine();
        Assert.Equal(new[] { 25f, 25f, 38f, 21f, 19f, 24f }, p.ResourceMap.Operations.Select(o => o.NominalDuration));
        Assert.Equal(2.5, p.EnergyProfile.GetActivePower("M5"));
        foreach (var first in new[] { "1 2 3 4", "5 6 7 8" })
        {
            var premature = Events(p, first + " 9");
            Assert.False(SequenceValidator.Validate(p, premature).IsSupervisorAdmissible);
            Assert.False(SequenceValidator.ValidateModular(p, premature).IsSupervisorAdmissible);
        }
        CheckCycle(p, Events(p, "1 2 3 4 5 6 7 8 9 10 11 12"), 6, 4, 4);
        CheckCycle(p, Events(p, "5 6 7 8 1 2 3 4 9 10 11 12"), 6, 4, 4);
    }

    [Fact]
    public void ClusterToolAliasPreservesOutboundAndReturnMovesAndCustomDurations()
    {
        LinearCusterTool[] tools = [new(2, 3, 7), new LinearClusterTool(2, 3, 7)];
        foreach (var p in tools)
        {
            var route = Events(p, "1|1 1|2 1|7 1|8 1|5 1|6 2|1 2|2 2|7 2|8 2|5 2|4 1|3 1|4");
            Assert.Equal(29f, TimedSequenceSimulator.Simulate(p, route).Makespan);
            CheckCycle(p, route, 4, 3);
        }
    }

    [Fact]
    public void EzpeletaBalancesTwoRoutesAndAllowsSingleProductOrders()
    {
        var p = new EzpeletaFms(buildMonolithicSupervisor: false);
        var order = new Dictionary<string, int> { ["P2"] = 3 };
        Assert.Equal(30, p.ComputeDepth(order));
        var counts = p.InitialRestriction(order);
        Assert.Equal(15u, counts.TotalRemaining);
        Assert.All(counts.Enabled, e => Assert.StartsWith("P2.", e.ToString()));
        var batch = RobotBatch(p);
        Assert.True(p.GetEnabledEvents(p.InitialModularState).SetEquals([batch[0], batch[10]]));
        Assert.True(p.TryTransition(p.InitialModularState, batch[0], out var busy));
        Assert.False(p.TryTransition(busy!, batch[0], out _));
        Assert.True(p.TryTransition(busy!, batch[10], out var both));
        Assert.Equal(2u, both!.ActiveTasks);
        Assert.Equal(10, p.ResourceMap.Operations.Count);
        Assert.Equal(1.2, p.EnergyProfile.GetActivePower("R2"));
        CheckCycle(p, batch, 7, 2, 2);
    }

    private static void CheckCycle(ISchedulingProblem p, AbstractEvent[] sequence, int plants, int specs,
        int? locals = null, int products = 1)
    {
        var modular = Assert.IsAssignableFrom<IModularSchedulingProblem>(p);
        var map = Assert.IsAssignableFrom<IResourceMappedProblem>(p).ResourceMap;
        var energy = Assert.IsAssignableFrom<IEnergyAwareProblem>(p).EnergyProfile;
        Assert.Equal(plants, modular.Plants.Count);
        Assert.Equal(specs, modular.Specifications.Count);
        if (locals.HasValue) Assert.Equal(locals.Value, modular.LocalSupervisors.Count);
        Assert.NotEmpty(modular.LocalSupervisors);
        Assert.All(modular.LocalSupervisors, local => Assert.NotEmpty(local.Transitions));
        Assert.Equal(plants, map.Resources.Count);
        Assert.All(map.Resources, name => Assert.True(energy.ActivePowerRates[name] > 0));
        Assert.All(sequence, e => Assert.Equal(e.IsControllable ? .1 : .05, energy.GetEventEnergy(e)));
        Assert.Equal(p.Depth * products, sequence.Length);
        var counts = p.InitialRestrition(products);
        Assert.Equal(counts.Counts, modular.InitialModularRestriction(products).Counts);
        var state = p.Supervisor.InitialState;
        var tuple = modular.InitialModularState;
        foreach (var e in sequence)
        {
            state = p.Transitions[state][e];
            Assert.Contains(e, modular.GetEnabledEvents(tuple));
            Assert.True(modular.TryTransition(tuple, e, out var next), $"Disabled event {e} in {tuple}");
            tuple = next!;
            Assert.Equal(state.ActiveTasks(), tuple.ActiveTasks);
            if (e.IsControllable) counts = counts.Update(e);
        }
        Assert.True(counts.IsEmpty);
        Assert.True(state.IsMarked && tuple.IsMarked);
        Assert.Equal(p.TargetState, state);
        Assert.Equal(modular.TargetModularState, tuple);
    }
}
