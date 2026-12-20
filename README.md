# PlanningDES

PlanningDES is a **.NET 8** library for production planning with discrete event systems (DES), built on [UltraDES 3.1.2](https://github.com/lacsed/UltraDES). It models which events a factory can execute, replays a proposed sequence against machine clocks, and measures the resulting schedule. You supply the event order or search algorithm.

[Quickstart](#quickstart) · [Models and architecture](#models-and-architecture) · [Build and test](#build-and-test) · [Resumo em português](#resumo-em-português)

## LACSED papers and benchmarks

PlanningDES provides models and evaluation tools for research at LACSED/UFMG. The following links lead to related papers by research topic. The library supports experiments with these methods; it does not bundle every paper's optimizer or reproduce published results automatically.

| Research question | What to use in PlanningDES |
| --- | --- |
| [Maximizing parallelism in production planning under supervisory control](https://scholar.google.com/scholar?q=Alves+Pena+maximization+parallelism+supervisory+control+production+planning) | Compare active-task counts, peak concurrency and time-weighted parallelism on the Small Factory, Industrial Transfer Line and Flexible Manufacturing System. |
| [Makespan minimization and task sequencing in DES](https://scholar.google.com/scholar?q=Alves+Pena+Takahashi+task+sequencing+makespan+discrete+event+systems) | Replay candidate sequences with event clocks, enforce a production order and compare completion times. |
| [Local modular supervisory control and scheduling](https://scholar.google.com/scholar?q=Alves+Pena+local+modular+supervisory+control+scheduling) | Compare a global supervisor with synchronized local supervisors on the same event sequence. |

The compact `EzpeletaFms` is inspired by Ezpeleta, Colom and Martínez (1995), *A Petri Net Based Deadlock Prevention Policy for Flexible Manufacturing Systems*. It uses two circulating parts, three robots and four machines. Its durations and the benchmark energy rates are illustrative, not measurements from the paper.

## Quickstart

From the repository root, create a console app **next to** the checkout and reference the library:

```sh
dotnet new console -f net8.0 -o ../PlanningDemo
dotnet add ../PlanningDemo/PlanningDemo.csproj reference PlanningDES/PlanningDES.csproj
```

Replace `../PlanningDemo/Program.cs` with the following. Run `dotnet run --project ../PlanningDemo` from the repository root. A Small Factory part passes through M1 (10 seconds), then M2 (5 seconds). Starting the next part while M2 works saves five seconds per pair.

```csharp
using PlanningDES;
using PlanningDES.Problems;
using PlanningDES.Problems.Fjsp;
using PlanningDES.Simulation;
using UltraDES;

var factory = new SmallFactory();
var events = factory.Events.ToDictionary(e => e.ToString()!);
AbstractEvent[] Sequence(string labels) => labels.Split(' ').Select(id => events[id]).ToArray();
var serial = Sequence("1 2 3 4 1 2 3 4");
var pipeline = Sequence("1 2 3 1 4 2 3 4");

var check = SequenceValidator.Validate(factory, pipeline, products: 2, checkTiming: true);
if (!check.IsValid)
    throw new InvalidOperationException(string.Join("; ", check.Violations.Select(v => v.Message)));

var trace = TimedSequenceSimulator.Simulate(factory, pipeline);
var local = TimedSequenceSimulator.SimulateModular(factory, pipeline);
Console.WriteLine($"Global: {trace.Makespan}s; local: {local.Makespan}s; energy: {trace.TotalEnergy:F1}");
// Global: 25s; local: 25s; energy: 40.6

var results = SequenceComparator.Compare(factory,
    [("Serial", serial, null), ("Pipeline", pipeline, null)], products: 2);
Console.WriteLine(SequenceComparator.FormatMarkdownTable(results));
// Pipeline: 25s (0% gap); Serial: 30s (20% gap).
GanttExporter.ExportAll(trace, "reports", "pipeline");
```

### Stochastic runs and product orders

Append this example to the same program. Sampled runs preserve the order of controllable events and dispatch completions according to the sampled clocks. Check `SuccessfulRuns` before interpreting the percentiles.

```csharp
var report = TimedSequenceSimulator.SimulateMonteCarlo(factory, pipeline,
    new UniformDurationModel(), iterations: 200, seed: 42);
Console.WriteLine($"{report.SuccessfulRuns}/{report.Iterations} reached target; P95: {report.P95Makespan:F2}s");

var fms = new FlexibleManufacturingSystem();
var order = new Dictionary<string, int> { ["ProductA"] = 2, ["ProductB"] = 1 };
var goal = fms.InitialRestriction(order);
Console.WriteLine($"{goal.TotalRemaining} starts in {fms.ComputeDepth(order)} events"); // 33 in 63
```

Pass `batchRestriction: goal` to `SequenceValidator.Validate` when checking a candidate for this order. The original API spelling, `InitialRestrition(1)`, still means one balanced batch: one ProductA and one ProductB, or 44 events. Omitted product types have quantity zero.

For continuous production, use `StochasticDemandScenario` to replay sampled orders. `GetArrivalsInWindow(from, to)` includes `from` and excludes `to`, so adjacent windows count each arrival once. `TotalDemand()` includes the initial order and all arrivals; `NewDemandWeight` is a priority for your scheduling policy, not a quantity multiplier.

```csharp
var shift = new StochasticDemandScenario("Day shift", goal,
    [new DemandArrival(30f, fms.InitialRestrition(1), "Rush", NewDemandWeight: 0.8)]);
var outstanding = shift.BaseRestriction;
foreach (var arrival in shift.GetArrivalsInWindow(0f, 60f))
    outstanding = outstanding.Combine(arrival.AdditionalDemand);
```

When comparing search states, use `Scheduler.GetClockHash()` to group candidates and `ClocksEqual` to confirm a match. Both ignore `ElapsedTime`, so you can compare completion times separately.

### Blocking flexible job shops

Append this example to run two jobs through two machines. A job keeps its current machine after processing finishes until its next operation starts. Finishing the final operation releases the machine immediately.

```csharp
var instance = FjspInstance.Parse("""
    2 2
    2  1 1 3  1 2 5
    2  1 1 2  1 2 4
    """, "line");
var shop = FjspTranslator.Translate(instance);
var starts = new[] {
    shop.GetStartEvent(0, 0, 1), shop.GetStartEvent(0, 1, 2),
    shop.GetStartEvent(1, 0, 1), shop.GetStartEvent(1, 1, 2)
};
var schedule = TimedSequenceSimulator.SimulateModular(shop, starts, autoCompleteUncontrollables: true);
Console.WriteLine($"Finished: {schedule.ReachedTargetState}, makespan: {schedule.Makespan}s"); // True, 12s
```

`FjspInstance.ParseFile` reads Brandimarte/Fattahi text. The header gives job and machine counts and an optional average. Each job line gives an operation count, then for each operation an option count and `(machine, duration)` pairs. Jobs and operations are zero-based; machines are numbered from one. The translator creates a plant per machine and a cyclic specification per job. Default batch counts use the fastest machine per operation, breaking ties in input order. Alternative routes can use an explicit restriction.

`FjspBenchmarks` includes `CreateSmall2x2()`, `CreateBlocking3x3()` and `CreateFlexible2x3()`. For larger instances, pass `new FjspTranslationOptions(BuildMonolithicSupervisor: false)` to `Translate` and use the modular API. Its `TryTransition` also checks for cross-job circular waits.

## Models and architecture

The [problem definitions](PlanningDES/Problems) separate **plants** (what machines can do) from **specifications** (what routing, buffer capacity and resource sharing allow). A supervisor restricts controllable starts while preserving uncontrollable events such as machine completions.

| Layer | API and behavior |
| --- | --- |
| Monolithic control | `ISchedulingProblem` exposes the global `Supervisor`, transition graph, initial state, target and clocks. |
| Local modular control | `IModularSchedulingProblem` stores a tuple of local states. `GetEnabledEvents` and `TryTransition` synchronize every participant in a shared event. |
| Production orders | `IMultiProductProblem` combines recipes into event counts and a total depth. `Restriction` tracks how many starts remain. |
| Timing and energy | `Scheduler` advances clocks. `ResourceMap` pairs starts and finishes with resources. `EnergyProfile` charges event costs plus power integrated over the preceding time interval. |
| Simulation | `TimedSequenceSimulator` records event steps, busy resources, active tasks, activities, energy and makespan. Explicit replay accepts a valid prefix; check the target flag to distinguish it from a completed run. |
| Uncertainty | Deterministic, uniform, truncated normal, triangular, exponential and event-specific duration models work with seeded global or modular Monte Carlo simulation. Statistics use successful runs only. |
| Validation | `SequenceValidator.Validate` and `ValidateModular` check admissibility, plant controllability, nonblocking, final marking/target and batch counts. Set `checkTiming: true` to enforce clocks. Modular co-accessibility is checked per local supervisor, not as a proof about the full product. |
| Reporting | `GanttExporter` writes CSV, JSON, Mermaid, SVG and standalone HTML. `ScheduleMetricsCalculator` measures utilization, idle time and parallelism. `SequenceComparator` ranks candidates by makespan, reports the gap from the best and flags the makespan/energy Pareto frontier in Markdown or ASCII. |

Other ready-to-run models include `IndustrialTransferLine` (two branches feeding one assembly station) and `LinearClusterTool` (robot/chamber pairs with transfer buffers). The original `LinearCusterTool` name remains available. `EzpeletaFms(buildMonolithicSupervisor: false)` defers global synthesis until a monolithic member is accessed.

## Build and test

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8). From the directory containing `PlanningDES.sln`, run:

```sh
dotnet restore
dotnet build -c Release --no-restore
dotnet test -c Release --no-build --verbosity normal
```

For a single command that restores, builds and runs the [xUnit suite](PlanningDES.Tests), use `dotnet test -c Release`. [GitHub Actions](.github/workflows/ci.yml) runs the three steps above for pushes and pull requests targeting `master` or `main`.

## Resumo em português

O **PlanningDES** é uma biblioteca em .NET 8 baseada no UltraDES 3.1.2 para planejar e avaliar a produção em sistemas a eventos discretos. Ela oferece modelos e métricas para estudos do LACSED/UFMG sobre paralelismo, sequenciamento de tarefas e redução do tempo total de produção (*makespan*).

As plantas representam o comportamento das máquinas e as especificações definem as regras de operação. É possível executar a mesma sequência com um supervisor monolítico ou com supervisores modulares locais. Os modelos incluem a pequena fábrica, a linha de transferência industrial, o sistema flexível de manufatura, a ferramenta de agrupamentos lineares e o sistema de Ezpeleta. O tradutor de FJSP lê instâncias de Brandimarte/Fattahi com bloqueio: a máquina só libera a peça quando começa a operação seguinte ou quando termina a última operação.

Nos [exemplos em C#](#quickstart), duas peças levam 30 segundos em série e 25 segundos com operações simultâneas. O validador verifica se a sequência respeita os supervisores, as plantas, a meta do lote e, opcionalmente, os tempos. O simulador calcula o consumo de energia e permite simulações de Monte Carlo com durações aleatórias. O comparador mostra o desempenho das sequências, e o exportador gera dados e gráficos de Gantt.

Para definir um lote com produtos diferentes, use `InitialRestriction` com as quantidades de cada tipo. No sistema flexível, `InitialRestrition(1)` mantém a convenção original de uma unidade de `ProductA` e uma de `ProductB`. Para compilar e executar os testes, instale o SDK do .NET 8 e rode `dotnet test -c Release` na raiz do repositório.

## Generic modeling, algorithm primitives & expanded benchmarks

### 1. Generic modeling & I/O (`PlanningDES.Core` & `PlanningDES.IO`)
- **Optimized `Restriction`:** backed by a shared immutable layout and indexed `uint[]` counts, with order-independent `GetRestrictionHash()` and `CountsEqual(Restriction)`.
- **Unified state space (`ISchedulableSystem<TState>` / `ISchedulableSystem`):** wraps monolithic (`MonolithicSchedulableSystem`) and local-modular (`ModularSchedulableSystem`) problems behind one on-demand transition contract with pluggable goal conditions (`TargetStateGoalCondition`, `MarkedStateGoalCondition`, `TargetStatesGoalCondition`, `PredicateGoalCondition`).
- **Fluent problem builder (`SchedulingProblemBuilder` & `GenericSchedulingProblem`):** assemble custom DES scheduling problems from plants, specifications, durations, `ResourceMap`, `EnergyProfile`, product types, release/due dates, and automatic monolithic or local-modular synthesis.
- **Pluggable objectives (`IScheduleObjective`):** `MakespanObjective`, `TotalEnergyObjective`, `WeightedSumObjective`, `TotalTardinessObjective`, `MaxLatenessObjective`, `SequenceDependentSetupObjective`, and `CyclicThroughputObjective`.
- **Serialization (`ProblemSerializer`):** JSON import/export of scheduling metadata plus direct loading of UltraDES/Supremica `.ads`, `.xml`, and `.wmod` models.

### 2. Primitives for search, RL, MILP/CP-SAT & online disruptions (`PlanningDES.Algorithms` & `PlanningDES.IO`)
- **Admissible lower bounds (`ILowerBoundEstimator`):** `ZeroLowerBound`, `RemainingWorkLowerBound`, and `CriticalResourceLowerBound` (with per-resource breakdown via `EstimatePerResource`) for A*, IDA*, Branch-and-Bound, and Beam Search.
- **Gymnasium-style environment (`SchedulingEnvironment`):** `Reset`, `Step`, `GetValidActions`, `GetActionMask`, normalized numeric observations (`DefaultStateFeatureExtractor`), and deep `Clone()` for MCTS, Beam Search, and Deep RL in both monolithic and local-modular modes.
- **MILP / CP-SAT export (`OptimizationModelExporter`):** exports resources, tasks, durations, demands, release/due dates, power rates, and optional transition graphs to structured JSON for OR-Tools CP-SAT, HiGHS, Pyomo, or Gurobi.
- **Online disruptions (`FaultAndReworkScenario`):** `ResourceFaultEvent`, `ReworkProbabilityModel`, `DisruptionScenario` (including `CreateRandomFaults`), and `TimedSequenceSimulator.SimulateWithDisruptions` / `SimulateModularWithDisruptions`.

### 3. New DES & Job Shop / FJSP benchmarks + executable examples
- **Classic DES benchmarks (`PlanningDES.Problems`):**
  - `ReworkManufacturingCell`: manufacturing cell with inspection and rework loop (SBAI 2019).
  - `AirspaceCorridorUtm` (multi-UAV heterogeneous airspace corridor & charging station UTM benchmark, Loures 2026), `AgvTransferSystem`: multi-AGV shared collision-zone system (Wonham-inspired, modular-friendly).
  - `ParametricFms`: configurable N-machine, M-buffer, K-product FMS generator for scalability studies.
  - `EnergyModeFactory`: 3-mode machines (`Off` / `Idle` / `Working`) with warmup and shutdown transitions (DEDS 2023).
- **Classic Job Shop / FJSP benchmarks & parsers (`PlanningDES.Problems.Fjsp`):**
  - `FjspInstance.ParseJobShop` (OR-Library / Taillard format with automatic 0-based/1-based detection) and `FjspInstance.Parse` (Brandimarte `.fjs`).
  - Built-in instances in `FjspBenchmarks`: **FT06** (opt = 55), **LA01** (opt = 666), **MK01** (best = 40), **MK02** (best = 26), plus `FT06Subset` and `MK01Subset` for fast monolithic tests.
- **Runnable CLI examples (`PlanningDES.Examples`):**

```sh
dotnet run --project PlanningDES.Examples -c Release -- --example all
dotnet run --project PlanningDES.Examples -c Release -- --example builder
```
