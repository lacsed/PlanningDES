using System.Collections.Generic;
using System.Linq;
using UltraDES;
using DFA = UltraDES.DeterministicFiniteAutomaton;

namespace PlanningDES.Problems;

/// <summary>A line of robot and chamber pairs with single-place transfer buffers.</summary>
public class LinearCusterTool : ISchedulingProblem, IModularSchedulingProblem, IEnergyAwareProblem, IResourceMappedProblem
{
    private readonly FactoryModel _model;

    /// <summary>Creates a line with the specified number of clusters and operation durations.</summary>
    public LinearCusterTool(int clusters = 2, float robotTime = 2f, float chamberTime = 12f)
    {
        Depth = 8 * clusters - 2;
        var plants = new List<DFA>();
        var specs = new List<DFA>();
        var operations = new List<ResourceOperation>();
        var power = new Dictionary<string, double>();
        var events = new HashSet<AbstractEvent>();
        var stations = new List<Event[]>();
        var s = FactoryModel.States(3, 0);

        DFA Buffer(string name, Event incoming, Event load, Event outgoing, Event unload) => new(new Transition[]
        {
            (s[0], incoming, s[1]), (s[1], load, s[0]), (s[0], outgoing, s[2]), (s[2], unload, s[0])
        }, s[0], name);

        for (int i = 1; i <= clusters; i++)
        {
            var e = Enumerable.Range(0, 9).Select(k => new Event($"{i}|{k}",
                k % 2 == 0 ? Controllability.Uncontrollable : Controllability.Controllable)).ToArray();
            stations.Add(e);
            string robot = $"R{i}", chamber = $"C{i}";
            power.Add(robot, 1.0);
            power.Add(chamber, 2.5);
            var p = FactoryModel.States(4, 1);
            var moves = new List<Transition>();
            void Move(string name, int start, int end, int busy)
            {
                moves.Add((p[0], e[start], p[busy]));
                moves.Add((p[busy], e[end], p[0]));
                operations.Add(new(robot, name, e[start], e[end], robotTime));
            }

            Move("Load chamber", 1, 2, 1);
            if (i < clusters)
            {
                // Keep the legacy alphabet, including the unused i|0 clock.
                events.UnionWith(e);
                Move("Return from next cluster", 3, 4, 2);
                Move("Forward to next cluster", 5, 6, 3);
            }
            else
            {
                events.UnionWith([e[1], e[2], e[5], e[4], e[7], e[8]]);
                Move("Return from chamber", 5, 4, 2);
            }

            plants.Add(new DFA(moves, p[0], robot));
            var c = FactoryModel.States(2, 1);
            plants.Add(new DFA(new Transition[] { (c[0], e[7], c[1]), (c[1], e[8], c[0]) }, c[0], chamber));
            operations.Add(new(chamber, "Process", e[7], e[8], chamberTime));
            specs.Add(Buffer($"E{i}", e[2], e[7], e[8], e[5]));
        }

        for (int i = 1; i < clusters; i++)
        {
            var left = stations[i - 1];
            var right = stations[i];
            specs.Add(Buffer($"E{i}_{i + 1}", left[6], right[1], right[4], left[3]));
        }

        Events = events;
        // Forward and returning parts compete for the same buffers. Merge conflicting modules.
        var local = clusters > 1 ? DFA.CompositionalModularSupervisor(plants, specs) : null;
        _model = new FactoryModel(plants, specs, new ResourceMap(operations), power, localSupervisors: local);
    }

    /// <inheritdoc/>
    public int Depth { get; }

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

/// <summary>Correctly spelled alias for <see cref="LinearCusterTool"/>.</summary>
public class LinearClusterTool : LinearCusterTool
{
    /// <summary>Creates a line with the same defaults and timing conventions as the original type.</summary>
    public LinearClusterTool(int clusters = 2, float robotTime = 2f, float chamberTime = 12f)
        : base(clusters, robotTime, chamberTime) { }
}
