using PlanningDES.Problems;
using UltraDES;

namespace PlanningDES.Tests;

internal static class Schedules
{
    // Synthesis is expensive. Tests only read the graph; each replay gets fresh clocks.
    private static readonly Lazy<FlexibleManufacturingSystem> Manufacturing = new(() => new());
    internal static FlexibleManufacturingSystem Fms => Manufacturing.Value;

    internal static AbstractEvent[] Events(ISchedulingProblem problem, string labels)
    {
        var alphabet = problem.Events.ToDictionary(e => e.ToString()!);
        return labels.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(label => alphabet[label]).ToArray();
    }

    internal const string FactoryCycle = "1 2 3 4";
    internal const string Pipeline = "1 2 3 1 4 2 3 4";

    // Feed the two components either serially or concurrently; keep all later operations serial.
    internal static AbstractEvent[] AssemblyBatch(bool parallel)
    {
        const string serial = "11 12 31 32 41 42 35 36 21 22";
        const string concurrent = "11 21 12 22 31 32 41 42 35 36";
        var feed = parallel ? concurrent : serial;
        return Events(Fms, $"{feed} 33 34 51 52 37 38 61 63 64 " +
            $"{feed} 33 34 53 54 39 30 71 72 81 82 73 74 61 65 66");
    }

    internal static AbstractEvent[] RobotBatch(EzpeletaFms problem)
    {
        string[] route = ["P1.R1", "P1.M1", "P1.R2", "P1.M2", "P1.R3",
                          "P2.R3", "P2.M4", "P2.R2", "P2.M3", "P2.R1"];
        return Events(problem, string.Join(' ', route.Select(op => $"{op}.start {op}.end")));
    }
}
