using Meitou.Simulation.Items;

namespace TradeJobs;

/// <summary>
/// Free space in item grids, counted the way items actually fit.
/// </summary>
static class Space
{
    /// <summary>
    /// The smallest width and the smallest height among the items (1 x 1 when there are none).
    /// </summary>
    public static (int Width, int Height) Footprint(IEnumerable<ItemInstance> items)
    {
        int fw = int.MaxValue, fh = int.MaxValue;
        foreach (var item in items)
        {
            fw = Math.Min(fw, Math.Max(1, item.Width));
            fh = Math.Min(fh, Math.Max(1, item.Height));
        }

        return fw == int.MaxValue ? (1, 1) : (fw, fh);
    }

    /// <summary>
    /// The free cells of a grid that an item of at least <paramref name="fw"/> x <paramref name="fh"/> can take: a free cell counts only when a free
    /// rectangle of that size covers it, so a strip at the grid's edge too thin for such an item is not counted as space. Only items for which
    /// <paramref name="counts"/> is true (all when null) take up cells.
    /// </summary>
    public static int Usable(Inventory grid, int fw, int fh, Func<ItemInstance, bool>? counts = null)
    {
        int width = grid.Width, height = grid.Height;
        if (width <= 0 || height <= 0) return 0;

        var filled = new bool[width, height];
        foreach (var item in grid.Items)
        {
            if (counts is not null && !counts(item)) continue;

            int w = Math.Max(1, item.Width), h = Math.Max(1, item.Height);
            for (int x = Math.Max(0, item.X); x < Math.Min(width, item.X + w); x++)
                for (int y = Math.Max(0, item.Y); y < Math.Min(height, item.Y + h); y++)
                    filled[x, y] = true;
        }

        fw = Math.Clamp(fw, 1, width);
        fh = Math.Clamp(fh, 1, height);

        // prefix sums of the filled cells, to test a rectangle at once
        var sum = new int[width + 1, height + 1];
        for (int x = 0; x < width; x++)
            for (int y = 0; y < height; y++)
                sum[x + 1, y + 1] = sum[x, y + 1] + sum[x + 1, y] - sum[x, y] + (filled[x, y] ? 1 : 0);

        // a difference grid marks every cell some free rectangle covers
        var mark = new int[width + 1, height + 1];
        for (int x = 0; x + fw <= width; x++)
        {
            for (int y = 0; y + fh <= height; y++)
            {
                if (sum[x + fw, y + fh] - sum[x, y + fh] - sum[x + fw, y] + sum[x, y] != 0) continue;

                mark[x, y]++;
                mark[x + fw, y]--;
                mark[x, y + fh]--;
                mark[x + fw, y + fh]++;
            }
        }

        var acc = new int[width, height];
        int covered = 0;
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
            {
                int v = mark[x, y] + (x > 0 ? acc[x - 1, y] : 0) + (y > 0 ? acc[x, y - 1] : 0) - (x > 0 && y > 0 ? acc[x - 1, y - 1] : 0);
                acc[x, y] = v;
                if (v > 0) covered++;
            }
        }

        return covered;
    }

    /// <summary>
    /// The free cells a character can carry more into for items of at least <paramref name="fw"/> x <paramref name="fh"/>: its main grid, the worn
    /// backpack and any bag it carries.
    /// </summary>
    public static int CarryRoom(Inventory carried, int fw, int fh)
    {
        int room = Usable(carried, fw, fh, i => !InventoryCommands.IsEquipmentSection(i.Section));
        var bags = new HashSet<Inventory>(ReferenceEqualityComparer.Instance as IEqualityComparer<Inventory>);
        if (carried.Backpack?.Contents is { } worn) bags.Add(worn);
        foreach (var bag in carried.CarriedBags()) bags.Add(bag);
        foreach (var bag in bags) room += Usable(bag, fw, fh);

        return room;
    }
}
