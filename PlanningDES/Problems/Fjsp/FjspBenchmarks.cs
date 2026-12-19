namespace PlanningDES.Problems.Fjsp;

/// <summary>Small blocking job shops in the same format accepted by <see cref="FjspInstance.Parse"/>.</summary>
public static class FjspBenchmarks
{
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
}
