namespace Geospatial;

/// <summary>
/// Sample positions around Ottawa, a nod to the first edition's Ottawa open data sample. The stores are made up
/// and the coordinates are approximate neighbourhood centres, good enough for a demo, not for navigation.
/// </summary>
public static class OttawaSampleData
{
    public static readonly Store ParliamentHill = new("parliament-hill", -75.7009, 45.4236);

    public static readonly IReadOnlyList<Store> Stores =
    [
        new("byward-market", -75.6920, 45.4289),
        new("centretown", -75.6980, 45.4160),
        new("the-glebe", -75.6860, 45.4010),
        new("hull", -75.7150, 45.4280),
        new("westboro", -75.7550, 45.3920),
        new("orleans", -75.5160, 45.4700),
        new("barrhaven", -75.7370, 45.2740),
        new("kanata", -75.9000, 45.3090),
    ];
}
