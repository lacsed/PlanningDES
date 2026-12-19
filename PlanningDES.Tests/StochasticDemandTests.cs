using UltraDES;

namespace PlanningDES.Tests;

public class StochasticDemandTests
{
    private readonly AbstractEvent _a = new Event("a", Controllability.Controllable);
    private readonly AbstractEvent _b = new Event("b", Controllability.Controllable);
    private readonly Restriction _empty = new(Array.Empty<AbstractEvent>());

    [Theory]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void RejectsInvalidReleaseTimes(float time) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new DemandArrival(time, _empty));

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void RejectsInvalidWeights(double weight) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new DemandArrival(0, _empty, NewDemandWeight: weight));

    [Fact]
    public void ArrivalDefaultsAndRecordCopiesRespectValidation()
    {
        Assert.Throws<ArgumentNullException>(() => new DemandArrival(0, null!));
        var arrival = new DemandArrival(0, _empty);
        var (time, demand, label, weight) = arrival;
        Assert.Equal(0f, time);
        Assert.Same(_empty, demand);
        Assert.Equal("Demand", label);
        Assert.Equal(0.5, weight);
        Assert.Throws<ArgumentNullException>(() => arrival with { AdditionalDemand = null! });
        Assert.Throws<ArgumentOutOfRangeException>(() => arrival with { ArrivalTime = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => arrival with { NewDemandWeight = 2 });
        var extra = new Restriction([_a]);
        Assert.Equal(new DemandArrival(1, extra, "Rush", 1),
            arrival with { ArrivalTime = 1, AdditionalDemand = extra, Label = "Rush", NewDemandWeight = 1 });
    }

    [Fact]
    public void ScenarioValidatesInputsAndWindows()
    {
        Assert.Throws<ArgumentNullException>(() => new StochasticDemandScenario(null!, _empty, []));
        Assert.Throws<ArgumentException>(() => new StochasticDemandScenario(" ", _empty, []));
        Assert.Throws<ArgumentNullException>(() => new StochasticDemandScenario("Run", null!, []));
        Assert.Throws<ArgumentNullException>(() => new StochasticDemandScenario("Run", _empty, null!));
        Assert.Throws<ArgumentException>(() => new StochasticDemandScenario("Run", _empty, [null!]));
        var scenario = new StochasticDemandScenario("Run", _empty, []);
        Assert.Empty(scenario.Arrivals);
        Assert.True(scenario.TotalDemand().IsEmpty);
        Assert.Empty(scenario.GetArrivalsInWindow(0, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => scenario.GetArrivalsInWindow(2, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => scenario.GetArrivalsInWindow(float.NaN, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => scenario.GetArrivalsInWindow(0, float.NaN));
    }

    [Fact]
    public void AdjacentWindowsPartitionSortedSnapshotWithoutSplittingTies()
    {
        var first = new DemandArrival(0, _empty);
        var second = new DemandArrival(5, _empty, "Second");
        var third = new DemandArrival(5, _empty, "Third");
        var last = new DemandArrival(10, _empty);
        var input = new List<DemandArrival> { second, last, first, third };
        var scenario = new StochasticDemandScenario("Day", _empty, input);
        input.Clear();
        Assert.Equal("Day", scenario.Name);
        Assert.Same(_empty, scenario.BaseRestriction);
        Assert.Equal([first, second, third, last], scenario.Arrivals);
        Assert.Equal([first], scenario.GetArrivalsInWindow(0, 5));
        Assert.Equal([second, third], scenario.GetArrivalsInWindow(5, 10));
        Assert.Equal([last], scenario.GetArrivalsInWindow(10, float.PositiveInfinity));
        Assert.Empty(scenario.GetArrivalsInWindow(5, 5));
    }

    [Fact]
    public void TotalDemandAddsOverlappingAndNewCountsWithoutWeightingOrMutating()
    {
        var initial = new Restriction([_a, _a]);
        var extra = new Restriction([_a, _b]);
        var scenario = new StochasticDemandScenario("Day", initial,
            [new(0, extra, NewDemandWeight: 0), new(1, extra, NewDemandWeight: 1)]);
        var total = scenario.TotalDemand();
        Assert.Equal(4u, total[_a]);
        Assert.Equal(2u, total[_b]);
        Assert.Equal(2u, initial.TotalRemaining);
        Assert.Equal(2u, extra.TotalRemaining);
        var overflow = new StochasticDemandScenario("Overflow", new Restriction([(_a, uint.MaxValue)]), scenario.Arrivals);
        Assert.Throws<OverflowException>(() => overflow.TotalDemand());
    }
}
