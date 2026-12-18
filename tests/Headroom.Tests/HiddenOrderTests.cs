using Headroom.Core;

namespace Headroom.Tests;

public class HiddenOrderTests
{
    private static readonly DateTime T0 = new(2026, 12, 18, 20, 0, 0, DateTimeKind.Utc);

    // Hidden in the order a, b, c, d; d's mods aren't known yet and nobody knows where c is.
    private static readonly HiddenRow[] Rows =
    [
        new(1, "Mira Sol", T0, "frame rate", 40f, 300, 900_000),
        new(2, "aeryn Vale", T0.AddSeconds(3), "graphics memory", 25f, 800, 200_000),
        new(3, "Zed Ono", T0.AddSeconds(6), "frame rate", null, 100, 500_000),
        new(4, "Kai Lun", T0.AddSeconds(9), "frame rate", 60f, null, null),
    ];

    private static uint[] Ids(HiddenSort by, bool descending) =>
        HiddenOrder.Sort(Enumerable.Reverse(Rows), by, descending).Select(r => r.Id).ToArray();

    [Fact]
    public void Without_a_column_its_the_order_they_were_hidden_in() =>
        Assert.Equal([1u, 2, 3, 4], Ids(HiddenSort.Hidden, false));

    [Fact]
    public void By_name_ignores_case() => Assert.Equal([2u, 4, 1, 3], Ids(HiddenSort.Name, false));

    [Fact]
    public void By_name_turned_around() => Assert.Equal([3u, 1, 4, 2], Ids(HiddenSort.Name, true));

    [Fact]
    public void Unknown_distance_goes_last_either_way()
    {
        Assert.Equal([2u, 1, 4, 3], Ids(HiddenSort.Away, false));
        Assert.Equal([4u, 1, 2, 3], Ids(HiddenSort.Away, true));
    }

    [Fact]
    public void Heaviest_first_and_unmeasured_last()
    {
        Assert.Equal([2u, 1, 3, 4], Ids(HiddenSort.Textures, true));
        Assert.Equal([3u, 1, 2, 4], Ids(HiddenSort.Textures, false));
        Assert.Equal([1u, 3, 2, 4], Ids(HiddenSort.Triangles, true));
    }

    [Fact]
    public void Same_reason_keeps_the_order_they_were_hidden_in()
    {
        Assert.Equal([1u, 3, 4, 2], Ids(HiddenSort.Why, false));
        Assert.Equal([2u, 1, 3, 4], Ids(HiddenSort.Why, true));
    }

    [Fact]
    public void An_empty_list_stays_empty() => Assert.Empty(HiddenOrder.Sort([], HiddenSort.Name, false));
}
