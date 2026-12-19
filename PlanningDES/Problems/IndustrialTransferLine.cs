using System.Collections.Generic;
using System.Linq;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Problems;

/// <summary>Two parallel production lines feeding a common assembly and finishing line.</summary>
public class IndustrialTransferLine : ISchedulingProblem, IModularSchedulingProblem, IEnergyAwareProblem, IResourceMappedProblem
{
    private readonly FactoryModel _model;

    /// <summary>Creates the six machines, three transfer buffers and two-input assembly buffer.</summary>
    public IndustrialTransferLine()
    {
        var e = FactoryModel.NumberedEvents(Enumerable.Range(1, 12));
        Events = e.Values.ToList();
        float[] durations = [25, 25, 38, 21, 19, 24];
        var map = new ResourceMap(durations.Select((time, i) =>
            new ResourceOperation($"M{i + 1}", "Process", e[2 * i + 1], e[2 * i + 2], time)));
        var plants = map.Operations.Select(op => FactoryModel.Machine(op.ResourceName, op.StartEvent, op.EndEvent));

        var s = FactoryModel.States(4, 0);
        DFA Buffer(string name, int put, int take) => new(new Transition[]
        {
            (s[0], e[put], s[1]), (s[1], e[take], s[0])
        }, s[0], name);

        // M5 consumes one output from M2 and one from M4, in either arrival order.
        var assembly = new DFA(new Transition[]
        {
            (s[0], e[4], s[1]), (s[1], e[8], s[2]),
            (s[0], e[8], s[3]), (s[3], e[4], s[2]), (s[2], e[9], s[0])
        }, s[0], "E3");
        _model = new FactoryModel(plants, [Buffer("E1", 2, 3), Buffer("E2", 6, 7), assembly, Buffer("E4", 10, 11)],
            map, new() { ["M1"] = 1.5, ["M2"] = 1.5, ["M3"] = 2, ["M4"] = 1.2, ["M5"] = 2.5, ["M6"] = 1 });
    }

    /// <inheritdoc/>
    public int Depth => 12;

    /// <inheritdoc/>
    public Restriction InitialRestrition(int products) =>
        new(Events.Where(e => e.IsControllable).Select(e => (e, (uint)products)));

    /// <inheritdoc/>
    public DFA Supervisor => _model.Supervisor;

    /// <inheritdoc/>
    public IEnumerable<AbstractEvent> Events { get; }

    /// <inheritdoc/>
    public Dictionary<AbstractState, Dictionary<AbstractEvent, AbstractState>> Transitions => _model.Transitions;

    /// <inheritdoc/>
    public AbstractState InitialState => Supervisor.InitialState;

    /// <inheritdoc/>
    public AbstractState TargetState => InitialState;

    /// <inheritdoc/>
    public Scheduler InitialScheduler => _model.CreateScheduler(Events);

    /// <inheritdoc/>
    public IReadOnlyList<DFA> Plants => _model.Plants;

    /// <inheritdoc/>
    public IReadOnlyList<DFA> Specifications => _model.Specifications;

    /// <inheritdoc/>
    public IReadOnlyList<DFA> LocalSupervisors => _model.LocalSupervisors;

    /// <inheritdoc/>
    public ModularState InitialModularState => _model.InitialModularState;

    /// <inheritdoc/>
    public ModularState TargetModularState => InitialModularState;

    /// <inheritdoc/>
    public Restriction InitialModularRestriction(int products) => InitialRestrition(products);

    /// <inheritdoc/>
    public ISet<AbstractEvent> GetEnabledEvents(ModularState state) => _model.Engine.GetEnabledEvents(state);

    /// <inheritdoc/>
    public bool TryTransition(ModularState state, AbstractEvent e, out ModularState? nextState) =>
        _model.Engine.TryTransition(state, e, out nextState);

    /// <inheritdoc/>
    public ResourceMap ResourceMap => _model.ResourceMap;

    /// <inheritdoc/>
    public EnergyProfile EnergyProfile => _model.EnergyProfile;
}
