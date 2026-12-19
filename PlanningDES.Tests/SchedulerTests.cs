using System.Collections;
using UltraDES;

namespace PlanningDES.Tests;

public class SchedulerTests
{
    private readonly AbstractEvent _start = new Event("start", Controllability.Controllable);
    private readonly AbstractEvent _other = new Event("other", Controllability.Controllable);
    private readonly AbstractEvent _end = new Event("end", Controllability.Uncontrollable);
    private readonly AbstractEvent _late = new Event("late", Controllability.Uncontrollable);

    [Fact]
    public void SelfTriggerRecreatesSameClocksAtALaterTime()
    {
        var original = new Scheduler([(_start, 0f), (_end, 2f)], [(_end, _end, 2f)]);
        var later = original.Update(_end);
        Assert.Equal(2f, later.ElapsedTime);
        Assert.Same(original.TimeTable, later.TimeTable);
        Assert.Same(later.ActiveClocks, later.ActiveClocks);
        Assert.True(original.ClocksEqual(later));
        Assert.Equal(original.GetClockHash(), later.GetClockHash());
        Assert.False(original.ClocksEqual(original.Update(_end, 1f)));
        Assert.False(original.ClocksEqual(null));
    }

    [Fact]
    public void ClockComparisonMatchesByEventAcrossLayoutsAndNormalizesSignedZero()
    {
        const float inactive = float.PositiveInfinity;
        var left = new Scheduler([(_start, -0f), (_end, inactive)], [(_start, _end, 8f)]);
        AbstractEvent sameStart = new Event("start", Controllability.Controllable);
        var right = new Scheduler([(_end, inactive), (sameStart, 0f)], [], 20f);
        Assert.True(left.ClocksEqual(right));
        Assert.True(right.ClocksEqual(left));
        Assert.Equal(left.GetClockHash(), right.GetClockHash());
        Assert.False(left.ClocksEqual(new Scheduler([(_start, 0f)], [])));
        Assert.False(left.ClocksEqual(new Scheduler([(_start, 0f), (_late, inactive)], [])));
        Assert.False(left.ClocksEqual(new Scheduler([(_start, 0f), (_end, float.NegativeInfinity)], [])));
        Assert.False(left.ClocksEqual(new Scheduler([(_start, inactive), (_end, 0f)], [])));
        Assert.True(left.TryGetClock(_end, out var time));
        Assert.Equal(inactive, time);
        Assert.False(left.TryGetClock(_other, out time));
        Assert.Equal(inactive, time);
    }

    [Fact]
    public void SamplingDrawsOncePerRuleIncludingRepeatedAndPreviouslyMissingTargets()
    {
        var initial = new Scheduler([(_start, 1f)], [(_start, _end, 2f), (_start, _end, 4f), (_start, _late, -3f)]);
        var model = new UniformDurationModel();
        var next = initial.Update(_start, model, new Random(18));
        var replay = new Random(18);
        model.Sample(_start, _end, 2, replay);
        Assert.Equal(model.Sample(_start, _end, 4, replay), next[_end]);
        Assert.Equal(0f, next[_late]);
        var equivalent = new Scheduler([(_late, 0f), (_end, next[_end]), (_start, 0f)], []);
        Assert.True(next.ClocksEqual(equivalent));
        Assert.Equal(equivalent.GetClockHash(), next.GetClockHash());
    }

    [Fact]
    public void EmptyAndNonFiniteClocksRetainLegacyPrecedence()
    {
        var empty = new Scheduler([], []);
        Assert.Empty(empty.ActiveClocks);
        Assert.Empty(empty.Enabled);
        Assert.Empty(empty.TimeTable);
        var scheduler = new Scheduler([(_start, 2f), (_end, float.NaN), (_late, float.NegativeInfinity)], []);
        Assert.Empty(scheduler.Enabled);
        Assert.False(scheduler.IsEnabled(_start));
        Assert.Throws<Exception>(() => scheduler.Update(_late));
        var next = scheduler.Update(_start);
        Assert.Equal(0f, next[_end]);
        Assert.Equal(0f, next[_late]);
    }

    [Fact]
    public void AdvanceCountsDownThenResetsThenAppliesRulesInOrder()
    {
        var initial = new Scheduler([(_start, 3f), (_other, 8f), (_end, 1f), (_late, 6f)],
            [(_start, _late, 10f), (_start, _start, 4f), (_start, _late, 5f)], 10f);

        // Update accepts any finite clock, even one later than the first uncontrollable event.
        Assert.False(initial.IsEnabled(_start));
        var next = initial.Update(_start, -1f);
        Assert.Equal(13f, next.ElapsedTime);
        Assert.Equal([3f, 5f, 0f, 4f], next.ActiveClocks.Values);
        Assert.Equal([3f, 8f, 1f, 6f], initial.ActiveClocks.Values);
        Assert.Equal(float.PositiveInfinity, next.Update(_end)[_end]);
        Assert.Equal(0f, next.Update(_other)[_other]);
    }

    [Fact]
    public void EnabledIncludesTiesAndIgnoresInfiniteClocks()
    {
        var initial = new Scheduler([(_start, 2f), (_other, 3f), (_end, 2f), (_late, float.PositiveInfinity)], []);
        Assert.True(initial.Enabled.SetEquals([_start, _end]));
        foreach (var e in initial.ActiveClocks.Keys)
            Assert.Equal(initial.Enabled.Contains(e), initial.IsEnabled(e));
        var next = initial.Update(_end);
        Assert.True(next.Enabled.SetEquals([_start, _other]));
        Assert.Equal(1f, next.RemainingTime(_other));
        Assert.True(next.IsEnabled(_other));
        Assert.False(next.IsEnabled(_late));
    }

    [Fact]
    public void UnknownAndInactiveEventsCannotFire()
    {
        var scheduler = new Scheduler([(_end, float.PositiveInfinity)], []);
        Assert.Empty(scheduler.Enabled);
        foreach (var e in new[] { _start, _end })
        {
            Assert.Equal(float.PositiveInfinity, scheduler[e]);
            Assert.False(scheduler.IsEnabled(e));
            Assert.Equal($"Event {e} not allowed!", Assert.Throws<Exception>(() => scheduler.Update(e)).Message);
        }
        Assert.Throws<ArgumentException>(() => new Scheduler([(_start, 0f), (_start, 1f)], []));
        Assert.Throws<ArgumentNullException>(() => scheduler.Update(_end, null!, new Random()));
        Assert.Throws<ArgumentNullException>(() => scheduler.Update(_end, new DeterministicDurationModel(), null!));
    }

    [Fact]
    public void BranchesCanAddTheSameClocksInDifferentOrders()
    {
        var initial = new Scheduler([(_start, 0f), (_other, 0f)],
            [(_start, _end, 0f), (_other, _late, 0f)]);
        var first = initial.Update(_start);
        var second = initial.Update(_other);
        Assert.False(first.ClocksEqual(second));
        var left = first.Update(_other);
        var right = second.Update(_start);
        Assert.True(left.ClocksEqual(right));
        Assert.Equal(left.GetClockHash(), right.GetClockHash());
        Assert.Equal([_start, _other, _end, _late], left.ActiveClocks.Keys);
        Assert.Equal([_start, _other, _late, _end], right.ActiveClocks.Keys);
        Assert.False(first.TryGetClock(_late, out _));
        Assert.True(left.Update(_start).ClocksEqual(right));
    }

    [Fact]
    public void TriggerOnlyEventsJoinTheSnapshotWhenFirstScheduled()
    {
        var initial = new Scheduler([(_start, 0f), (_other, 1f)],
            [(_other, _late, 8f), (_start, _end, 2f), (_end, _late, 4f)]);
        Assert.False(initial.ActiveClocks.ContainsKey(_end));
        Assert.Throws<Exception>(() => initial.Update(_end));
        var next = initial.Update(_start);
        Assert.Equal([_start, _other, _end], next.ActiveClocks.Keys);
        Assert.Equal(2f, next[_end]);
        Assert.Equal(1f, next.Update(_other)[_end]);
        Assert.False(next.ActiveClocks.TryGetValue(_late, out _));
        var last = next.Update(_end);
        Assert.Equal([_start, _other, _end, _late], last.ActiveClocks.Keys);
        Assert.Equal(4f, last[_late]);
        Assert.Equal(2f, last.ElapsedTime);
        Assert.Equal([_start, _other, _late], initial.Update(_other).ActiveClocks.Keys);
    }

    [Fact]
    public void DictionaryViewsPreserveKeysValuesEnumerationAndIsolateEdits()
    {
        var scheduler = new Scheduler([(_start, 1f), (_end, 5f)], [(_start, _end, 9f)]);
        var clocks = scheduler.ActiveClocks;
        Assert.Equal(2, clocks.Count);
        Assert.Equal([_start, _end], clocks.Keys);
        Assert.Equal(1f, clocks[_start]);
        Assert.True(clocks.TryGetValue(_end, out var time));
        Assert.Equal(5f, time);
        Assert.False(clocks.TryGetValue(_other, out var missing));
        Assert.Equal(0f, missing);
        Assert.Throws<KeyNotFoundException>(() => clocks[_other]);
        var iterator = ((IEnumerable)clocks).GetEnumerator();
        Assert.True(iterator.MoveNext());
        Assert.Equal(clocks.First(), iterator.Current);

        var table = scheduler.TimeTable;
        Assert.Equal(table.Keys.Count(), table.Count);
        Assert.Equal(_start, Assert.Single(table.Keys));
        Assert.True(table.ContainsKey(_start));
        Assert.True(table.TryGetValue(_start, out var row));
        Assert.Equal((_end, 9f), Assert.Single(row));
        Assert.False(table.TryGetValue(_other, out _));
        Assert.Throws<KeyNotFoundException>(() => table[_other]);
        row[0] = (_other, 1f);
        table[_start][0] = (_other, 2f);
        Assert.Single(table.Values)[0] = (_other, 3f);
        Assert.Single(table).Value[0] = (_other, 4f);
        Assert.NotNull(((IEnumerable)table).GetEnumerator());
        Assert.Equal((_end, 9f), scheduler.TimeTable[_start][0]);
        Assert.Equal(9f, scheduler.Update(_start)[_end]);
    }
}
