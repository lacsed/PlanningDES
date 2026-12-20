using System;
using System.Collections.Generic;
using System.Linq;
using PlanningDES.Algorithms;
using PlanningDES.Problems;
using PlanningDES.Problems.Fjsp;
using PlanningDES.Simulation;
using Xunit;

namespace PlanningDES.Tests;

public class NewBenchmarksTests
{
    [Fact]
    public void ReworkManufacturingCellSupportsNormalAndReworkProduction()
    {
        var cell = new ReworkManufacturingCell(buildMonolithic: true);
        Assert.True(cell.Supervisor.Size > 0);
        Assert.Equal(2, cell.LocalSupervisors.Count);
        Assert.Equal(3, cell.ResourceMap.Operations.Count);

        // Normal + rework batch via environment
        var env = new SchedulingEnvironment(cell, useModular: false);
        env.Reset(cell.InitialRestrictionWithRework(normalProducts: 1, reworkProducts: 1));
        while (!env.IsDone)
            env.Step(env.GetValidActions()[0]);

        Assert.True(env.IsGoal);
        Assert.True(env.CurrentTime >= 9f);

        var trace = TimedSequenceSimulator.SimulateModular(cell, env.ExecutedSequence);
        Assert.True(trace.ReachedTargetState);
        Assert.Equal(env.CurrentTime, trace.Makespan);
    }

    [Fact]
    public void AgvTransferSystemRunsInModularAndMonolithicModes()
    {
        var agv5 = new AgvTransferSystem(agvCount: 5, buildMonolithic: false);
        Assert.Equal(5, agv5.AgvCount);
        Assert.Equal(4, agv5.LocalSupervisors.Count);
        Assert.Throws<InvalidOperationException>(() => _ = agv5.Supervisor);

        var env = new SchedulingEnvironment((IModularSchedulingProblem)agv5);
        env.Reset(products: 1);
        while (!env.IsDone)
        {
            var next = env.GetValidActions().OrderBy(e => env.CurrentScheduler[e]).First();
            env.Step(next);
        }
        Assert.True(env.IsGoal);
        Assert.Equal(20, env.StepCount);

        // Smaller 3-AGV monolithic check
        var agv3 = new AgvTransferSystem(agvCount: 3, buildMonolithic: true);
        Assert.True(agv3.Supervisor.Size > 0);
    }

    [Fact]
    public void ParametricFmsGeneratesScalableMultiProductModels()
    {
        var small = new ParametricFms(machineCount: 3, bufferCapacity: 1, productTypes: 2, buildMonolithic: true, seed: 42);
        Assert.Equal(3, small.MachineCount);
        Assert.Equal(2, small.ProductTypes.Count);
        Assert.True(small.Supervisor.Size > 0);

        var order = new Dictionary<string, int> { ["P1"] = 2, ["P2"] = 1 };
        Assert.Equal(18, small.ComputeDepth(order));
        var demand = small.InitialRestriction(order);
        Assert.Equal(18u, demand.TotalRemaining);

        var env = new SchedulingEnvironment(small, useModular: false);
        env.Reset(demand);
        while (!env.IsDone)
        {
            var next = env.GetValidActions().OrderBy(e => env.CurrentScheduler[e]).First();
            env.Step(next);
        }
        Assert.True(env.IsGoal);

        // Larger modular-only instance (5 machines, 3 product types) without monolithic blowup
        var larger = new ParametricFms(machineCount: 5, bufferCapacity: 2, productTypes: 3, buildMonolithic: false, seed: 99);
        Assert.Equal(5, larger.Plants.Count);
        Assert.Equal(12, larger.LocalSupervisors.Count);
    }

    [Fact]
    public void EnergyModeFactorySupportsWarmupWorkingAndShutdownCycle()
    {
        var factory = new EnergyModeFactory(buildMonolithic: true);
        Assert.True(factory.Supervisor.Size > 0);
        Assert.Single(factory.LocalSupervisors);

        var env = new SchedulingEnvironment(factory, useModular: false);
        env.Reset(products: 2);
        while (!env.IsDone)
        {
            var next = env.GetValidActions()
                .OrderBy(e => e.ToString()!.Contains("off") ? 1 : 0)
                .ThenBy(e => env.CurrentScheduler[e])
                .First();
            env.Step(next);
        }

        Assert.True(env.IsGoal);
        var trace = TimedSequenceSimulator.Simulate(factory, env.ExecutedSequence);
        Assert.True(trace.ReachedTargetState);
        Assert.True(trace.TotalEnergy > 0);
    }

    [Fact]
    public void JobShopParserAndClassicBenchmarksParseAndTranslateCleanly()
    {
        // Auto-detect 0-based vs 1-based Job Shop format
        var zeroBased = FjspInstance.ParseJobShop("2 2\n0 3 1 5\n1 4 0 2", "Test0");
        Assert.Equal(1, zeroBased.Jobs[0].Operations[0].Options[0].MachineId);
        Assert.Equal(2, zeroBased.Jobs[0].Operations[1].Options[0].MachineId);

        var oneBased = FjspInstance.ParseJobShop("2 2\n1 3 2 5\n2 4 1 2", "Test1");
        Assert.Equal(1, oneBased.Jobs[0].Operations[0].Options[0].MachineId);
        Assert.Equal(2, oneBased.Jobs[0].Operations[1].Options[0].MachineId);

        Assert.Throws<FormatException>(() => FjspInstance.ParseJobShop("2 2\n0 3 1", "Bad"));

        // Classic benchmarks
        var ft06 = FjspBenchmarks.CreateFT06();
        Assert.Equal(6, ft06.Jobs.Count);
        Assert.Equal(6, ft06.MachineCount);
        Assert.Equal(36, ft06.Jobs.Sum(j => j.Operations.Count));

        var la01 = FjspBenchmarks.CreateLA01();
        Assert.Equal(10, la01.Jobs.Count);
        Assert.Equal(5, la01.MachineCount);
        Assert.Equal(50, la01.Jobs.Sum(j => j.Operations.Count));

        var mk01 = FjspBenchmarks.CreateMK01();
        Assert.Equal(10, mk01.Jobs.Count);
        Assert.Equal(6, mk01.MachineCount);
        Assert.Equal(55, mk01.Jobs.Sum(j => j.Operations.Count));

        var mk02 = FjspBenchmarks.CreateMK02();
        Assert.Equal(10, mk02.Jobs.Count);
        Assert.Equal(6, mk02.MachineCount);
        Assert.Equal(58, mk02.Jobs.Sum(j => j.Operations.Count));

        // Modular translation of full FT06, MK01, MK02, LA01 (no monolithic explosion)
        var modOpts = new FjspTranslationOptions(BuildMonolithicSupervisor: false, BuildLocalModularSupervisors: true);
        Assert.Equal(12, FjspTranslator.Translate(ft06, modOpts).LocalSupervisors.Count);
        Assert.Equal(16, FjspTranslator.Translate(mk01, modOpts).LocalSupervisors.Count);
        Assert.Equal(16, FjspTranslator.Translate(mk02, modOpts).LocalSupervisors.Count);
        Assert.Equal(15, FjspTranslator.Translate(la01, modOpts).LocalSupervisors.Count);

        // Subset instances work with monolithic translation too
        var ft06Sub = FjspTranslator.Translate(FjspBenchmarks.CreateFT06Subset(2),
            new FjspTranslationOptions(BuildMonolithicSupervisor: true, BuildLocalModularSupervisors: true));
        Assert.True(ft06Sub.Supervisor.Size > 0);

        var mk01Sub = FjspTranslator.Translate(FjspBenchmarks.CreateMK01Subset(2),
            new FjspTranslationOptions(BuildMonolithicSupervisor: true, BuildLocalModularSupervisors: true));
        Assert.True(mk01Sub.Supervisor.Size > 0);

        // Metadata & CreateByName
        var meta = FjspBenchmarks.GetAllMetadata();
        Assert.Equal(55f, meta["FT06"].KnownOptimalMakespan);
        Assert.Equal(666f, meta["LA01"].KnownOptimalMakespan);
        Assert.Equal("MK01", FjspBenchmarks.CreateByName("mk01").Name);
    }
}
