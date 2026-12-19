using PlanningDES.Problems;
using PlanningDES.Simulation;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;
using Kind = PlanningDES.Simulation.ValidationViolationKind;
using static PlanningDES.Tests.Schedules;

namespace PlanningDES.Tests;

public class SimulationAndValidationTests
{
    [Fact]
    public void SmallFactoryPipelineOverlapsMachinesWithoutDoubleCountingTime()
    {
        var p = new SmallFactory();
        var events = Events(p, Pipeline);
        var trace = CheckReplay(p, events, 25, 40.6, 4, 2);
        Assert.Equal(new[] { 0f, 10, 10, 10, 15, 20, 20, 25 }, trace.Steps.Select(s => s.EndTime));
        Assert.Equal(new uint[] { 1, 0, 1, 2, 1, 0, 1, 0 }, trace.Steps.Select(s => s.ActiveTasks));
        Assert.Equal(new[] { "M1", "M2" }, trace.Steps[3].BusyResources.Order());
        Assert.Equal(5f, trace.Steps[4].ActiveClocks["2"]);
        Assert.Equal(12.55, trace.Steps[4].StepEnergy, 8);
        Assert.Equal(new ResourceActivity("M1", "Stage 1", "1", "2", 10, 20, 15), trace.Activities[2]);
        var starts = events.Where(e => e.IsControllable);
        var automatic = TimedSequenceSimulator.Simulate(p, starts, autoCompleteUncontrollables: true);
        Assert.Equal(events, automatic.Steps.Select(s => s.Event));
    }

    [Fact]
    public void AssemblyBatchChargesOnlyTheChosenSetupAndCountsSharedResourcesOnce()
    {
        // Serial routes take 238 and 302 seconds. Each concurrent feed saves 25 seconds.
        var trace = CheckReplay(Fms, AssemblyBatch(true), 490, 709.35, 23, 1);
        Assert.Equal(new[] { "C1", "C2" }, trace.Steps[1].BusyResources);
        Assert.Equal(2u, trace.Steps[1].ActiveTasks);
        var assembly = trace.Activities.Where(a => a.ResourceName == "AM").ToList();
        Assert.Equal(new[] { "Prepare A", "Assemble A", "Prepare B", "Assemble B" }, assembly.Select(a => a.TaskName));
        Assert.Equal(new[] { 15f, 25, 15, 25 }, assembly.Select(a => a.Duration));
    }

    [Fact]
    public void EzpeletaCompletesBothRobotRoutes()
    {
        var p = new EzpeletaFms();
        var trace = CheckReplay(p, RobotBatch(p), 53, 103.2, 10, 1);
        Assert.Equal(1u, trace.Steps[0].ActiveTasks);
        Assert.Equal("R1", Assert.Single(trace.Steps[0].BusyResources));
        Assert.Equal(new[] { 2f, 10, 3, 8, 2, 2, 9, 3, 12, 2 }, trace.Activities.Select(a => a.Duration));
    }

    private static SimulationTrace CheckReplay(ISchedulingProblem p, AbstractEvent[] events, float makespan,
        double energy, int operations, int products)
    {
        var modular = (IModularSchedulingProblem)p;
        var global = TimedSequenceSimulator.Simulate(p, events);
        var local = TimedSequenceSimulator.SimulateModular(modular, events);
        Assert.True(global.ReachedMarkedState && global.ReachedTargetState);
        Assert.True(local.ReachedMarkedState && local.ReachedTargetState);
        Assert.Equal(makespan, global.Makespan);
        Assert.Equal(energy, global.TotalEnergy, 8);
        Assert.Equal(operations, global.Activities.Count);
        Assert.Equal(events, global.Steps.Select(s => s.Event));
        Assert.Equal(global.Makespan, local.Makespan);
        Assert.Equal(global.TotalEnergy, local.TotalEnergy, 8);
        Assert.Equal(global.Activities, local.Activities);
        Assert.Equal(global.Steps.Count, local.Steps.Count);
        foreach (var (a, b) in global.Steps.Zip(local.Steps))
        {
            Assert.Equal(a.Event, b.Event);
            Assert.Equal(a.EndTime, b.EndTime);
            Assert.Equal(a.CumulativeEnergy, b.CumulativeEnergy, 8);
            Assert.Equal((uint)a.BusyResources.Count, a.ActiveTasks);
            Assert.Equal(a.ActiveTasks, b.ActiveTasks);
            Assert.Equal(a.BusyResources, b.BusyResources);
        }
        Assert.Empty(global.Steps[^1].BusyResources);
        Assert.Equal(0u, global.Steps[^1].ActiveTasks);
        foreach (var result in new[] { SequenceValidator.Validate(p, events, products, checkTiming: true),
                     SequenceValidator.ValidateModular(modular, events, products, checkTiming: true) })
        {
            Assert.Empty(result.Violations);
            Assert.True(result.IsValid);
            Assert.True(result.IsSupervisorAdmissible);
            Assert.True(result.IsControllable);
            Assert.True(result.IsNonBlocking);
            Assert.True(result.ReachedMarkedState);
            Assert.True(result.ReachedTargetState);
            Assert.True(result.FulfilledBatchGoal);
            Assert.Equal(events.Length, result.ProcessedEvents);
            Assert.Equal(events.Length, result.TotalEvents);
        }
        return global;
    }

    [Theory]
    [InlineData("deterministic")]
    [InlineData("uniform")]
    [InlineData("normal")]
    [InlineData("triangular")]
    [InlineData("exponential")]
    [InlineData("specific")]
    public void SeededMonteCarloReproducesSamplesAndOrderedPercentiles(string distribution)
    {
        var p = new SmallFactory();
        var starts = Events(p, "1 3");
        IDurationModel model = distribution switch
        {
            "deterministic" => new DeterministicDurationModel(),
            "uniform" => new UniformDurationModel(),
            "normal" => new TruncatedNormalDurationModel(),
            "triangular" => new TriangularDurationModel(),
            "exponential" => new ExponentialDurationModel(),
            "specific" => new EventSpecificDurationModel(new DeterministicDurationModel(),
                new Dictionary<AbstractEvent, IDurationModel> { [starts[1]] = new UniformDurationModel() }),
            _ => throw new ArgumentException(distribution)
        };
        var report = TimedSequenceSimulator.SimulateMonteCarlo(p, starts, model, 100, seed: 37);
        var local = TimedSequenceSimulator.SimulateModularMonteCarlo(p, starts, model, 100, seed: 37);
        Assert.Equal(100, report.SuccessfulRuns);
        Assert.Equal(100, report.MakespanSamples.Count);
        Assert.Equal(report.MakespanSamples, local.MakespanSamples);
        Assert.Equal(report.MeanEnergy, local.MeanEnergy);
        Assert.True(report.MeanMakespan > 0 && report.MeanEnergy > 0);
        Assert.Equal(report.MakespanSamples.Min(), report.MinMakespan);
        Assert.Equal(report.MakespanSamples.Max(), report.MaxMakespan);
        var percentiles = new[] { report.MinMakespan, report.P50Makespan, report.P90Makespan,
            report.P95Makespan, report.P99Makespan, report.MaxMakespan };
        Assert.Equal(percentiles.Order(), percentiles);
        if (distribution == "deterministic")
        {
            Assert.Equal(15f, report.MeanMakespan);
            Assert.Equal(20.3, report.MeanEnergy, 8);
            Assert.Equal(0f, report.StdDevMakespan);
            Assert.Equal(0d, report.StdDevEnergy);
        }
        else
        {
            Assert.True(report.StdDevMakespan > 0 && report.StdDevEnergy > 0);
            if (distribution == "specific") Assert.All(report.MakespanSamples, t => Assert.InRange(t, 14f, 16f));
        }
    }

    [Fact]
    public void MonteCarloExcludesUnfinishedRunsFromStatistics()
    {
        var p = new SmallFactory();
        var report = TimedSequenceSimulator.SimulateMonteCarlo(p, Events(p, "1"), new UniformDurationModel(), 5);
        Assert.Equal(5, report.Iterations);
        Assert.Equal(0, report.SuccessfulRuns);
        Assert.Empty(report.MakespanSamples);
        Assert.True(float.IsNaN(report.MeanMakespan));
        Assert.True(double.IsNaN(report.MeanEnergy));
        Assert.True(double.IsNaN(report.StdDevEnergy));
    }

    private static IEnumerable<ValidationResult> ValidateBoth(ISchedulingProblem p, AbstractEvent[] events,
        int? products = null, bool timed = false)
    {
        yield return SequenceValidator.Validate(p, events, products, checkTiming: timed);
        yield return SequenceValidator.ValidateModular((IModularSchedulingProblem)p, events, products, checkTiming: timed);
    }

    [Theory]
    [InlineData("3", true)] // M2 is idle but its buffer is empty.
    [InlineData("2", false)] // M1 cannot finish before it starts.
    public void ValidatorDistinguishesSupervisorVetoFromImpossiblePlantEvent(string label, bool plantAllows)
    {
        var p = new SmallFactory();
        var sequence = Events(p, label);
        foreach (var result in ValidateBoth(p, sequence))
        {
            Assert.False(result.IsValid);
            Assert.False(result.IsSupervisorAdmissible);
            Assert.Equal(plantAllows, result.IsControllable);
            Assert.Equal(0, result.ProcessedEvents);
            Assert.Contains(result.Violations, v => v.Kind == Kind.SupervisorAdmissibility &&
                v.StepIndex == 0 && v.Event == sequence[0]);
            Assert.Equal(!plantAllows, result.Violations.Any(v => v.Kind == Kind.Controllability));
        }
    }

    [Fact]
    public void TruncationIsUnmarkedButStillCoaccessible()
    {
        var p = new SmallFactory();
        foreach (var result in ValidateBoth(p, Events(p, "1 2 3"), 1))
        {
            Assert.False(result.IsValid);
            Assert.False(result.ReachedMarkedState);
            Assert.False(result.ReachedTargetState);
            Assert.True(result.IsNonBlocking);
            Assert.True(result.FulfilledBatchGoal);
            Assert.Contains(result.Violations, v => v.Kind == Kind.UnmarkedFinalState && v.StepIndex == 3);
            Assert.Contains(result.Violations, v => v.Kind == Kind.TargetStateNotReached && v.StepIndex == 3);
        }
    }

    [Theory]
    [InlineData(FactoryCycle, 2, Kind.BatchUnderProduction)]
    [InlineData(Pipeline, 1, Kind.BatchOverProduction)]
    public void ReturningToIdleDoesNotGuaranteeTheRequestedQuantity(string labels, int products, Kind expected)
    {
        var p = new SmallFactory();
        foreach (var result in ValidateBoth(p, Events(p, labels), products))
        {
            Assert.False(result.IsValid);
            Assert.True(result.ReachedMarkedState && result.ReachedTargetState);
            Assert.False(result.FulfilledBatchGoal);
            Assert.Equal(2, result.Violations.Count);
            Assert.All(result.Violations, v => Assert.Equal(expected, v.Kind));
        }
    }

    [Fact]
    public void TimingCheckRejectsOutOfOrderCompletionsEvenIfGraphAllowsThem()
    {
        var p = new SmallFactory();
        var late = Events(p, "1 2 3 1 2 4 3 4");
        Assert.All(ValidateBoth(p, late, 2), r => Assert.True(r.IsValid));
        foreach (var result in ValidateBoth(p, late, 2, timed: true))
        {
            Assert.False(result.IsValid);
            Assert.Contains(result.Violations, v => v.Kind == Kind.TimingViolation && v.StepIndex == 4);
        }
        Assert.ThrowsAny<InvalidOperationException>(() => TimedSequenceSimulator.Simulate(p, late));
    }

    [Fact]
    public void EnteringAnUnmarkedSinkIsBlockingInBothRepresentations()
    {
        var idle = new State("idle", Marking.Marked);
        var trap = new State("trap", Marking.Unmarked);
        var enter = new Event("enter", Controllability.Controllable);
        var graph = new DFA(new Transition[] { (idle, enter, trap), (trap, enter, trap) }, idle, "blocking");
        foreach (var result in ValidateBoth(new TestGraph(graph, graph), [enter]))
        {
            Assert.False(result.IsValid);
            Assert.True(result.IsSupervisorAdmissible && result.IsControllable);
            Assert.False(result.IsNonBlocking);
            var violation = Assert.Single(result.Violations, v => v.Kind == Kind.Blocking);
            Assert.Equal(0, violation.StepIndex);
            Assert.Equal(enter, violation.Event);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void SupervisorCannotDisableAPlantCompletionEvenAtTheEndOfAPrefix(int length)
    {
        var idle = new State("idle", Marking.Marked);
        var busy = new State("busy", Marking.Unmarked);
        var start = new Event("start", Controllability.Controllable);
        var reset = new Event("reset", Controllability.Controllable);
        var finish = new Event("finish", Controllability.Uncontrollable);
        var plant = new DFA(new Transition[] { (idle, start, busy), (busy, reset, idle), (busy, finish, idle) }, idle, "plant");
        var supervisor = new DFA(new Transition[] { (idle, start, busy), (busy, reset, idle) }, idle, "supervisor");
        AbstractEvent[] sequence = [start, reset];
        foreach (var result in ValidateBoth(new TestGraph(supervisor, plant), sequence[..length]))
        {
            Assert.True(result.IsSupervisorAdmissible);
            Assert.False(result.IsControllable);
            var violation = Assert.Single(result.Violations, v => v.Kind == Kind.Controllability);
            Assert.Equal(1, violation.StepIndex);
            Assert.Contains("finish", violation.Message);
        }
    }

    // Supply deliberately unsafe graphs directly: supervisor synthesis would trim the trap.
    private sealed class TestGraph(DFA supervisor, DFA plant) : ISchedulingProblem, IModularSchedulingProblem
    {
        private readonly ModularSupervisorEngine _engine = new([supervisor]);
        public DFA Supervisor => supervisor;
        public IEnumerable<AbstractEvent> Events => plant.Events;
        public AbstractState InitialState => supervisor.InitialState;
        public AbstractState TargetState => InitialState;
        public Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>> Transitions { get; } =
            supervisor.Transitions.GroupBy(t => t.Origin)
                .ToDictionary(row => row.Key, row => row.ToDictionary(t => t.Trigger, t => t.Destination));
        public IReadOnlyList<DFA> Plants => [plant];
        public IReadOnlyList<DFA> Specifications => [];
        public IReadOnlyList<DFA> LocalSupervisors => [supervisor];
        public ModularState InitialModularState => new(InitialState);
        public ModularState TargetModularState => InitialModularState;
        public ISet<AbstractEvent> GetEnabledEvents(ModularState state) => _engine.GetEnabledEvents(state);
        public bool TryTransition(ModularState state, AbstractEvent e, out ModularState? next) =>
            _engine.TryTransition(state, e, out next);
        public int Depth => throw new NotSupportedException();
        public Scheduler InitialScheduler => throw new NotSupportedException();
        public Restriction InitialRestrition(int products) => throw new NotSupportedException();
        public Restriction InitialModularRestriction(int products) => throw new NotSupportedException();
    }
}
