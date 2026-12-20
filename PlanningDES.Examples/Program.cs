using System;
using System.Collections.Generic;
using System.Linq;
using PlanningDES;
using PlanningDES.Algorithms;
using PlanningDES.Core;
using PlanningDES.IO;
using PlanningDES.Problems;
using PlanningDES.Problems.Fjsp;
using PlanningDES.Simulation;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Examples;

internal static class Program
{
    private static int Main(string[] args)
    {
        string selected = "all";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--example" or "-e" && i + 1 < args.Length)
                selected = args[++i].ToLowerInvariant();
            else if (args[i] is "--help" or "-h")
            {
                PrintUsage();
                return 0;
            }
        }

        var runners = new Dictionary<string, Action>(StringComparer.OrdinalIgnoreCase)
        {
            ["builder"] = RunBuilderExample,
            ["gantt"] = RunGanttAndObjectivesExample,
            ["benchmarks"] = RunBenchmarksExample,
            ["env"] = RunEnvironmentAndLowerBoundsExample,
            ["export"] = RunOptimizationExportExample,
            ["rework"] = RunReworkCellExample,
            ["agv"] = RunAgvExample,
            ["energy"] = RunEnergyFactoryExample
        };

        if (selected == "all")
        {
            foreach (var (name, action) in runners)
            {
                Console.WriteLine($"=== Example: {name} ===");
                action();
                Console.WriteLine();
            }
            return 0;
        }

        if (!runners.TryGetValue(selected, out var run))
        {
            Console.Error.WriteLine($"Unknown example '{selected}'.");
            PrintUsage();
            return 1;
        }

        Console.WriteLine($"=== Example: {selected} ===");
        run();
        return 0;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Usage: PlanningDES.Examples [--example builder|gantt|benchmarks|env|export|rework|agv|energy|all]");
    }

    private static void RunBuilderExample()
    {
        var e1 = new Event("m1_s", Controllability.Controllable);
        var e2 = new Event("m1_e", Controllability.Uncontrollable);
        var e3 = new Event("m2_s", Controllability.Controllable);
        var e4 = new Event("m2_e", Controllability.Uncontrollable);

        var i1 = new ExpandedState("M1_I", 0, Marking.Marked);
        var w1 = new ExpandedState("M1_W", 1);
        var m1 = new DFA(new Transition[] { (i1, e1, w1), (w1, e2, i1) }, i1, "M1");

        var i2 = new ExpandedState("M2_I", 0, Marking.Marked);
        var w2 = new ExpandedState("M2_W", 1);
        var m2 = new DFA(new Transition[] { (i2, e3, w2), (w2, e4, i2) }, i2, "M2");

        var b0 = new ExpandedState("B0", 0, Marking.Marked);
        var b1 = new ExpandedState("B1", 0);
        var buf = new DFA(new Transition[] { (b0, e2, b1), (b1, e3, b0) }, b0, "B1");

        var problem = new SchedulingProblemBuilder()
            .WithName("CustomTwoStageLine")
            .AddPlants([m1, m2])
            .AddSpecification(buf)
            .SynthesizeMonolithic()
            .SynthesizeLocalModular()
            .WithResourceOperation("M1", "Cut", e1, e2, 6f)
            .WithResourceOperation("M2", "Polish", e3, e4, 4f)
            .WithResourcePower("M1", workingPower: 5.0, idlePower: 0.5)
            .WithResourcePower("M2", workingPower: 3.5, idlePower: 0.3)
            .WithDueDate("Polish", 12f)
            .Build();

        var trace = TimedSequenceSimulator.Simulate(problem, [e1, e2, e3, e4]);
        Console.WriteLine($"Built '{problem.Name}': {problem.Supervisor.Size} monolithic states, {problem.LocalSupervisors.Count} local supervisor(s).");
        Console.WriteLine($"1-product makespan={trace.Makespan:F1}, energy={trace.TotalEnergy:F2}, reachedTarget={trace.ReachedTargetState}");
    }

    private static void RunGanttAndObjectivesExample()
    {
        var sf = new SmallFactory();
        var byName = sf.Events.ToDictionary(e => e.ToString()!);
        var seq = new[] { byName["1"], byName["2"], byName["3"], byName["1"], byName["4"], byName["2"], byName["3"], byName["4"] };

        var validation = SequenceValidator.Validate(sf, seq, products: 2);
        var trace = TimedSequenceSimulator.Simulate(sf, seq);

        var objectives = new IScheduleObjective[]
        {
            new MakespanObjective(),
            new TotalEnergyObjective(),
            new TotalTardinessObjective(dueDate: 20f),
            new MaxLatenessObjective(dueDate: 20f),
            new CyclicThroughputObjective(completedProducts: 2)
        };

        Console.WriteLine($"SmallFactory (n=2): valid={validation.IsValid}, makespan={trace.Makespan:F1}, energy={trace.TotalEnergy:F2}");
        foreach (var obj in objectives)
            Console.WriteLine($"  Objective {obj.Name}: {obj.Evaluate(trace, sf):F3} ({(obj.IsMinimization ? "min" : "max")})");

        string mermaid = GanttExporter.ToMermaidGantt(trace);
        Console.WriteLine($"Gantt Mermaid preview ({mermaid.Length} chars): {mermaid.Split('\n')[0]}");
    }

    private static void RunBenchmarksExample()
    {
        var ft06 = FjspBenchmarks.CreateFT06();
        var ft06Modular = FjspTranslator.Translate(ft06, new FjspTranslationOptions(BuildMonolithicSupervisor: false, BuildLocalModularSupervisors: true));

        var mk01 = FjspBenchmarks.CreateMK01();
        var mk01Modular = FjspTranslator.Translate(mk01, new FjspTranslationOptions(BuildMonolithicSupervisor: false, BuildLocalModularSupervisors: true));

        var la01 = FjspBenchmarks.CreateLA01();
        var la01Modular = FjspTranslator.Translate(la01, new FjspTranslationOptions(BuildMonolithicSupervisor: false, BuildLocalModularSupervisors: true));

        var pfms = new ParametricFms(machineCount: 4, bufferCapacity: 1, productTypes: 2, buildMonolithic: false);

        Console.WriteLine($"FT06 (opt=55): {ft06.Jobs.Count} jobs x {ft06.MachineCount} machines -> {ft06Modular.LocalSupervisors.Count} local supervisors, {ft06Modular.Events.Count()} events");
        Console.WriteLine($"MK01 (best=40): {mk01.Jobs.Count} jobs x {mk01.MachineCount} machines -> {mk01Modular.LocalSupervisors.Count} local supervisors, {mk01Modular.Events.Count()} events");
        Console.WriteLine($"LA01 (opt=666): {la01.Jobs.Count} jobs x {la01.MachineCount} machines -> {la01Modular.LocalSupervisors.Count} local supervisors, {la01Modular.Events.Count()} events");
        Console.WriteLine($"ParametricFms(4M, B=1, 2P): {pfms.Plants.Count} plants, {pfms.LocalSupervisors.Count} local supervisors, depth={pfms.Depth}");
    }

    private static void RunEnvironmentAndLowerBoundsExample()
    {
        var sf = new SmallFactory();
        var env = new SchedulingEnvironment(sf, useModular: false);
        var obs = env.Reset(products: 2);
        var lb = CriticalResourceLowerBound.Instance;

        float initialLb = lb.EstimateRemainingTime(env.CurrentScheduler, env.CurrentRemaining, sf);
        Console.WriteLine($"Env obs dim={obs.Length}, actionCount={env.ActionCount}, initial CriticalResource LB={initialLb:F1}");

        while (!env.IsDone)
        {
            var valid = env.GetValidActions();
            if (valid.Count == 0) break;
            // Greedy shortest-clock / controllable-first rollout
            var chosen = valid.OrderBy(e => env.CurrentScheduler[e]).ThenBy(e => e.IsControllable ? 0 : 1).First();
            env.Step(chosen);
        }

        Console.WriteLine($"Rollout finished: isGoal={env.IsGoal}, steps={env.StepCount}, makespan={env.CurrentTime:F1} (LB={initialLb:F1} <= {env.CurrentTime:F1})");
    }

    private static void RunOptimizationExportExample()
    {
        var sf = new SmallFactory();
        string json = OptimizationModelExporter.ExportToJson(sf, products: 2, includeTransitions: true, indented: false);
        Console.WriteLine($"Exported MILP/CP-SAT JSON snapshot for SmallFactory (n=2): {json.Length} bytes");

        string defJson = ProblemSerializer.ExportDefinitionToJson(sf, "SmallFactory");
        var parsed = ProblemSerializer.ImportDefinitionFromJson(defJson);
        Console.WriteLine($"Serialized problem definition '{parsed.Name}': {parsed.Durations.Count} durations, {parsed.ResourceOperations.Count} resource ops");
    }

    private static void RunReworkCellExample()
    {
        var cell = new ReworkManufacturingCell(buildMonolithic: true);
        var env = new SchedulingEnvironment(cell, useModular: false);
        env.Reset(cell.InitialRestrictionWithRework(normalProducts: 1, reworkProducts: 1));

        while (!env.IsDone)
        {
            var valid = env.GetValidActions();
            if (valid.Count == 0) break;
            env.Step(valid[0]);
        }

        Console.WriteLine($"ReworkManufacturingCell: {cell.Supervisor.Size} states, 1 pass + 1 rework -> isGoal={env.IsGoal}, makespan={env.CurrentTime:F1}");
    }

    private static void RunAgvExample()
    {
        var agv = new AgvTransferSystem(agvCount: 5, buildMonolithic: false);
        var env = new SchedulingEnvironment((IModularSchedulingProblem)agv);
        env.Reset(products: 1);

        while (!env.IsDone)
        {
            var valid = env.GetValidActions();
            if (valid.Count == 0) break;
            var chosen = valid.OrderBy(e => env.CurrentScheduler[e]).First();
            env.Step(chosen);
        }

        Console.WriteLine($"AgvTransferSystem (5 AGVs, modular): {agv.LocalSupervisors.Count} local supervisors -> isGoal={env.IsGoal}, steps={env.StepCount}, makespan={env.CurrentTime:F1}");
    }

    private static void RunEnergyFactoryExample()
    {
        var factory = new EnergyModeFactory(buildMonolithic: true);
        var env = new SchedulingEnvironment(factory, useModular: false);
        env.Reset(products: 2);

        while (!env.IsDone)
        {
            var valid = env.GetValidActions();
            if (valid.Count == 0) break;
            // Prefer processing over premature shutdown
            var chosen = valid.OrderBy(e => e.ToString()!.Contains("off") ? 1 : 0)
                .ThenBy(e => env.CurrentScheduler[e])
                .First();
            env.Step(chosen);
        }

        var trace = TimedSequenceSimulator.Simulate(factory, env.ExecutedSequence);
        Console.WriteLine($"EnergyModeFactory (n=2): {factory.Supervisor.Size} states, isGoal={env.IsGoal}, makespan={trace.Makespan:F1}, energy={trace.TotalEnergy:F2}");
    }
}
