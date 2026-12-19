using PlanningDES.Problems;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Tests;

/// <summary>Checks the modeling layer against existing problems and small local automata.</summary>
public class CoreModelingTests
{
    private readonly AbstractEvent _start = new Event("start", Controllability.Controllable);
    private readonly AbstractEvent _finish = new Event("finish", Controllability.Uncontrollable);
    private readonly AbstractEvent _other = new Event("other", Controllability.Controllable);

    /// <summary>Exercises the existing nullable-target paths and the original restriction method.</summary>
    [Fact]
    public void SmallFactoryRetainsItsOriginalSchedule()
    {
        ISchedulingProblem problem = new SmallFactory();
        var starts = problem.Events.Where(e => e.IsControllable).ToArray();
        var (time, sequence) = problem.TimeEvaluationControllable(starts);
        Assert.Equal(15f, time);
        Assert.Equal(problem.Depth, sequence.Length);
        Assert.Equal(time, problem.TimeEvaluation(sequence));
        Assert.Equal(time, problem.TimeEvaluationControllableRandom(starts, new Random(1), null, 0).Item1);
        Assert.Equal(4f, problem.MetricEvaluation(sequence, _ => 1f));
        Assert.Equal(2u, problem.InitialRestrition(1).TotalRemaining);
    }

    /// <summary>Checks independent draws for two clocks started by the same manufacturing event.</summary>
    [Fact]
    public void ManufacturingStartSamplesBothEndEvents()
    {
        var problem = new FlexibleManufacturingSystem();
        var e = problem._e;
        var original = problem.InitialScheduler;
        var model = new UniformDurationModel();
        var sampled = original.Update(e[61], model, new Random(42));
        var replay = new Random(42);
        foreach (var end in new[] { e[63], e[65] })
        {
            Assert.Equal(model.Sample(e[61], end, 15, replay), sampled.RemainingTime(end));
            Assert.Equal(0f, original.ActiveClocks[end]);
        }
    }

    /// <summary>Checks that the new clamp does not change legacy additive bias or clock precedence.</summary>
    [Fact]
    public void SchedulerSeparatesSampleClampingFromLegacyBias()
    {
        var scheduler = new Scheduler(new[] { (_start, 2f), (_other, 7f), (_finish, float.PositiveInfinity) },
            new[] { (_start, _finish, -1f) }, 10f);
        scheduler.TimeTable[_start][0] = (_finish, 99f);
        Assert.Equal(-2f, scheduler.Update(_start, -1f)[_finish]);
        var next = scheduler.Update(_start, new DeterministicDurationModel(), new Random(0));
        Assert.Equal(12f, next.ElapsedTime);
        Assert.Equal(0f, next[_finish]);
        Assert.Equal(5f, next[_other]);
        Assert.True(next.IsEnabled(_finish));
        Assert.False(next.IsEnabled(_other));
        Assert.True(next.Enabled.SetEquals(new[] { _start, _finish }));
        Assert.True(next.Update(_finish).IsEnabled(_other));
    }

    /// <summary>Checks shared, distinct and exhausted event counts across snapshots.</summary>
    [Fact]
    public void RestrictionsComposeWithoutMutatingInputs()
    {
        var first = new Restriction(new[] { _start, _start, _finish }, onlyControllable: true);
        var second = new Restriction(new Dictionary<AbstractEvent, uint> { [_start] = 1, [_other] = 2 });
        var combined = first.Scale(2).Combine(second).Update(_start);
        Assert.Equal(4u, combined.Counts[_start]);
        Assert.Equal(6u, combined.TotalRemaining);
        Assert.Equal(2u, first.TotalRemaining);
        Assert.True(combined.CanFire(_other));
        Assert.False(combined.CanFire(_finish));
        Assert.True(combined.Scale(0).IsEmpty);
        Assert.Throws<OverflowException>(() => first.Scale(uint.MaxValue));
    }

    /// <summary>Checks distribution bounds and sample means against independently known means.</summary>
    [Fact]
    public void DurationModelsRespectBoundsAndMeans()
    {
        Check(new UniformDurationModel(), 8, 12, 10);
        Check(new UniformDurationModel(2), 0, 30, 11.25f);
        Check(new TruncatedNormalDurationModel(), 2, 30, 10);
        Check(new TruncatedNormalDurationModel(0.5f, 1, 2), 10, 20, 13.614f);
        Check(new TriangularDurationModel(), 7, 15, 32f / 3);
        Check(new ExponentialDurationModel(), 5, float.MaxValue, 10);

        void Check(IDurationModel model, float min, float max, float mean)
        {
            var rng = new Random(24);
            double total = 0;
            const int draws = 50000;
            for (var i = 0; i < draws; i++)
            {
                var duration = model.Sample(_start, _finish, 10, rng);
                Assert.InRange(duration, min, max);
                total += duration;
            }
            Assert.InRange(Math.Abs(total / draws - mean), 0, 0.2);
            Assert.Equal(mean, model.ExpectedDuration(_start, _finish, 10), 2);
        }
    }

    /// <summary>Verifies override and fallback selection for both draws and expectations.</summary>
    [Fact]
    public void EventSpecificModelSelectsByStart()
    {
        var model = new EventSpecificDurationModel(new DeterministicDurationModel(),
            new Dictionary<AbstractEvent, IDurationModel> { [_start] = new TriangularDurationModel(2, 2, 2) });
        Assert.Equal(20f, model.Sample(_start, _finish, 10, new Random(1)));
        Assert.Equal(20f, model.ExpectedDuration(_start, _finish, 10));
        Assert.Equal(10f, model.ExpectedDuration(_other, _finish, 10));
    }

    /// <summary>Checks operation indexes and energy accounting for named, anonymous and idle steps.</summary>
    [Fact]
    public void ResourceIndexesKeepSharedEventsAndEnergyUsesFallbacks()
    {
        var a = new ResourceOperation("A", "a", _start, _finish, 5);
        var b = new ResourceOperation("B", "b", _start, _other, 3);
        var map = new ResourceMap(new[] { a, b });
        Assert.Equal(new[] { "A", "B" }, map.Resources);
        Assert.Equal(map.Operations, map.ByStartEvent[_start]);
        Assert.Equal(a, Assert.Single(map.ByEndEvent[_finish]));
        Assert.Equal(b, Assert.Single(map.ByResourceName["B"]));
        Assert.Empty(map.ByStartEvent[_finish]);

        var profile = new EnergyProfile(new Dictionary<AbstractEvent, double> { [_finish] = 4 },
            new Dictionary<string, double> { ["A"] = 3 }, IdlePowerRate: 0.5, DefaultActivePowerRate: 2);
        Assert.Equal(19, profile.ComputeStepEnergy(_finish, 3, 2, map.Resources));
        Assert.Equal(12, profile.ComputeStepEnergy(_start, 3, 2));
        Assert.Equal(5, profile.ComputeStepEnergy(_finish, 2, 0));
    }

    /// <summary>Checks local vetoes, private steps, shared steps and tuple value semantics.</summary>
    [Fact]
    public void SharedEventsRequireEveryParticipantAndPrivateEventsLeaveOthersAlone()
    {
        var idle = new ExpandedState("idle", 0, Marking.Marked);
        var busy = new ExpandedState("busy", 1);
        var left = new DFA(new Transition[] { (idle, _start, busy), (busy, _finish, idle) }, idle, "left");
        var right = new DFA(new Transition[] { (idle, _other, busy), (busy, _finish, idle) }, idle, "right");
        var engine = new ModularSupervisorEngine(new[] { left, right });
        var initial = new ModularState(idle, idle);
        Assert.True(engine.GetEnabledEvents(initial).SetEquals(new[] { _start, _other }));
        Assert.True(engine.TryTransition(initial, _start, out var one));
        Assert.Equal(new ModularState(busy, idle), one);
        Assert.False(engine.TryTransition(one!, _finish, out var blocked));
        Assert.Null(blocked);
        Assert.Equal(_other, Assert.Single(engine.GetEnabledEvents(one!)));
        Assert.True(engine.TryTransition(one!, _other, out var both));
        Assert.Equal(2u, both!.ActiveTasks);
        Assert.False(both.IsMarked);
        Assert.True(engine.TryTransition(both, _finish, out var done));
        Assert.True(done!.IsMarked);
        done.ComponentStates[0] = busy;
        Assert.Equal(initial, done);
        Assert.Equal(initial.GetHashCode(), done.GetHashCode());
    }
}
