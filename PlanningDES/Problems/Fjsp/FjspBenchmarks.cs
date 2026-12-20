using System;
using System.Collections.Generic;

namespace PlanningDES.Problems.Fjsp;

/// <summary>Literature metadata for a standard Job Shop or FJSP benchmark instance.</summary>
public sealed record BenchmarkMetadata(
    string Name,
    int JobCount,
    int MachineCount,
    bool IsFlexible,
    float? KnownOptimalMakespan,
    float? BestKnownLowerBound,
    float? BestKnownUpperBound,
    string Reference);

/// <summary>Standard Job Shop and Flexible Job Shop benchmarks ready for PlanningDES translation.</summary>
public static class FjspBenchmarks
{
    private static readonly IReadOnlyDictionary<string, BenchmarkMetadata> MetadataMap =
        new Dictionary<string, BenchmarkMetadata>(StringComparer.OrdinalIgnoreCase)
        {
            ["Small2x2"] = new("Small2x2", 2, 2, false, null, null, null, "PlanningDES built-in"),
            ["Blocking3x3"] = new("Blocking3x3", 3, 3, false, null, null, null, "PlanningDES built-in"),
            ["Flexible2x3"] = new("Flexible2x3", 2, 3, true, null, null, null, "PlanningDES built-in"),
            ["FT06"] = new("FT06", 6, 6, false, 55f, 55f, 55f, "Fisher & Thompson (1963), OR-Library"),
            ["FT06Subset"] = new("FT06Subset", 3, 6, false, null, null, null, "First 3 jobs of FT06"),
            ["LA01"] = new("LA01", 10, 5, false, 666f, 666f, 666f, "Lawrence (1984), OR-Library"),
            ["MK01"] = new("MK01", 10, 6, true, 40f, 36f, 40f, "Brandimarte (1993), FJSP benchmark"),
            ["MK01Subset"] = new("MK01Subset", 3, 6, true, null, null, null, "First 3 jobs of Brandimarte MK01"),
            ["MK02"] = new("MK02", 10, 6, true, 26f, 24f, 26f, "Brandimarte (1993), FJSP benchmark")
        };

    /// <summary>Returns metadata for all built-in Job Shop and FJSP benchmark instances.</summary>
    public static IReadOnlyDictionary<string, BenchmarkMetadata> GetAllMetadata() => MetadataMap;

    /// <summary>Creates a built-in benchmark instance by name (case-insensitive).</summary>
    public static FjspInstance CreateByName(string name) => name.ToUpperInvariant() switch
    {
        "SMALL2X2" => CreateSmall2x2(),
        "BLOCKING3X3" => CreateBlocking3x3(),
        "FLEXIBLE2X3" => CreateFlexible2x3(),
        "FT06" => CreateFT06(),
        "FT06SUBSET" => CreateFT06Subset(),
        "LA01" => CreateLA01(),
        "MK01" => CreateMK01(),
        "MK01SUBSET" => CreateMK01Subset(),
        "MK02" => CreateMK02(),
        _ => throw new KeyNotFoundException($"Unknown FJSP/JSP benchmark '{name}'.")
    };

    /// <summary>Two jobs sharing a two-machine line. The first machine must wait for the second.</summary>
    public static FjspInstance CreateSmall2x2() => FjspInstance.Parse("""
        2 2
        2  1 1 3  1 2 5
        2  1 1 2  1 2 4
        """, "Small2x2");

    /// <summary>Three cyclically shifted routes; admitting all three jobs at once would deadlock.</summary>
    public static FjspInstance CreateBlocking3x3() => FjspInstance.Parse("""
        3 3
        3  1 1 3  1 2 2  1 3 4
        3  1 2 4  1 3 3  1 1 2
        3  1 3 2  1 1 4  1 2 3
        """, "Blocking3x3");

    /// <summary>Two flexible routes with competing first machines and a shared third machine.</summary>
    public static FjspInstance CreateFlexible2x3() => FjspInstance.Parse("""
        2 3
        3  2 1 2 2 4  2 2 3 3 5  1 3 2
        3  2 1 5 2 2  2 1 3 3 4  1 3 3
        """, "Flexible2x3");

    /// <summary>Fisher-Thompson 6x6 classic Job Shop benchmark (non-blocking optimum = 55). Recommended in modular mode.</summary>
    public static FjspInstance CreateFT06() => FjspInstance.ParseJobShop("""
        6 6
        2 1  0 3  1 6  3 7  5 3  4 6
        1 8  2 5  4 10 5 10 0 10 3 4
        2 5  3 4  5 8  0 9  1 1  4 7
        1 5  0 5  2 5  3 3  4 8  5 9
        2 9  1 3  4 5  5 4  0 3  3 1
        1 3  3 3  5 9  0 10 4 4  2 1
        """, "FT06", zeroBasedMachines: true);

    /// <summary>Subset of FT06 with the first <paramref name="jobCount"/> jobs for fast monolithic supervisor tests.</summary>
    public static FjspInstance CreateFT06Subset(int jobCount = 3) => CreateFT06().TakeJobs(jobCount, $"FT06_J{jobCount}");

    /// <summary>Lawrence 10x5 classic Job Shop benchmark (non-blocking optimum = 666). Recommended in modular mode.</summary>
    public static FjspInstance CreateLA01() => FjspInstance.ParseJobShop("""
        10 5
        1 21 0 53 4 95 3 55 2 34
        0 21 3 52 4 16 2 26 1 71
        3 39 4 98 1 42 2 31 0 12
        1 77 0 55 4 79 2 66 3 77
        0 83 3 34 2 64 1 19 4 37
        1 54 2 43 4 79 0 92 3 62
        3 69 4 77 1 87 2 87 0 93
        2 38 0 60 1 41 3 24 4 83
        3 17 1 49 4 25 0 44 2 98
        4 77 3 79 2 43 1 75 0 96
        """, "LA01", zeroBasedMachines: true);

    /// <summary>Brandimarte MK01 Flexible Job Shop benchmark (10 jobs x 6 machines, 55 operations). Recommended in modular mode.</summary>
    public static FjspInstance CreateMK01() => FjspInstance.Parse("""
        10 6 2
        6  2 1 5 3 4  1 2 6  3 3 4 5 1 6 1  3 2 1 6 3 3 6  2 2 6 4 6  1 5 1
        5  1 2 6  1 3 1  1 1 2  2 2 6 4 6  2 1 6 5 1
        5  1 2 6  3 3 4 5 1 6 1  2 2 6 4 6  2 1 6 5 1  3 2 1 6 3 3 6
        5  2 1 5 3 4  1 2 6  2 2 6 4 6  3 3 4 5 1 6 1  1 5 1
        6  1 2 6  2 1 5 3 4  3 3 4 5 1 6 1  1 5 1  2 2 6 4 6  3 2 1 6 3 3 6
        6  3 3 4 5 1 6 1  1 1 2  2 1 6 5 1  1 2 6  3 2 1 6 3 3 6  2 2 6 4 6
        5  1 6 1  2 1 6 5 1  2 2 6 4 6  1 3 1  3 3 4 5 1 6 1
        5  3 3 4 5 1 6 1  2 2 6 4 6  1 2 6  1 1 2  2 1 6 5 1
        6  1 6 1  1 5 1  3 2 1 6 3 3 6  1 1 2  2 1 5 3 4  2 2 6 4 6
        6  3 3 4 5 1 6 1  3 2 1 6 3 3 6  1 2 6  2 1 5 3 4  1 5 1  2 2 6 4 6
        """, "MK01");

    /// <summary>Subset of Brandimarte MK01 with the first <paramref name="jobCount"/> jobs for fast monolithic supervisor tests.</summary>
    public static FjspInstance CreateMK01Subset(int jobCount = 3) => CreateMK01().TakeJobs(jobCount, $"MK01_J{jobCount}");

    /// <summary>Brandimarte MK02 Flexible Job Shop benchmark (10 jobs x 6 machines, 58 operations, high flexibility). Recommended in modular mode.</summary>
    public static FjspInstance CreateMK02() => FjspInstance.Parse("""
        10 6 3.5
        6  4 1 5 2 3 3 6 4 4  3 2 4 4 2 5 6  5 1 6 2 3 3 5 5 2 6 4  3 1 3 3 4 6 5  4 2 2 3 6 4 3 5 4  3 1 4 4 5 6 2
        6  3 1 4 3 5 5 2  4 2 3 3 4 4 6 6 2  3 1 2 4 5 5 3  5 1 5 2 4 3 3 4 2 6 6  3 2 5 5 3 6 4  4 1 3 2 6 3 2 4 4
        6  4 1 2 2 4 5 3 6 5  3 2 6 3 2 4 4  4 1 5 3 3 4 2 6 4  3 2 3 5 4 6 2  5 1 4 2 5 3 6 4 3 5 2  3 1 3 4 2 6 5
        5  3 1 6 3 4 6 3  4 2 2 3 5 4 3 5 4  5 1 3 2 4 4 6 5 2 6 5  3 1 4 2 3 3 2  4 2 5 4 2 5 3 6 4
        6  4 1 3 2 5 4 2 5 6  3 2 4 3 3 6 2  4 1 2 3 5 5 4 6 3  3 1 5 4 3 5 2  4 2 6 3 2 4 4 6 3  5 1 4 2 3 3 5 4 2 6 4
        6  3 2 3 4 5 6 2  5 1 4 2 2 3 6 4 3 5 5  3 1 5 3 2 6 4  4 2 4 3 3 5 2 6 5  3 1 2 4 6 5 3  4 1 3 2 5 3 4 6 2
        5  4 1 5 2 4 3 2 6 3  3 2 3 4 2 5 6  4 1 4 3 5 4 3 6 2  5 1 2 2 5 3 4 5 3 6 6  3 2 4 3 2 4 5
        6  3 1 3 3 6 5 4  4 2 5 3 2 4 4 6 3  3 1 4 4 3 5 2  4 1 6 2 3 5 5 6 2  3 2 2 3 4 4 6  4 1 5 2 4 3 3 6 2
        6  4 1 4 2 3 5 6 6 2  3 1 2 3 5 4 3  5 1 3 2 6 3 4 4 2 5 5  3 2 4 4 5 6 3  4 1 5 2 2 3 3 5 4  3 1 3 4 4 6 2
        6  3 2 5 3 3 6 4  4 1 2 2 4 4 5 5 3  3 1 6 3 2 6 3  4 2 3 3 5 4 2 5 4  5 1 4 2 3 4 6 5 2 6 5  3 1 2 3 4 5 3
        """, "MK02");
}
