namespace TradeJobs;

/// <summary>
/// One wait setting as the seller and buyer windows' WAIT CONFIG view shows it: an on/off switch, its amount (null when it has none) with steps.
/// </summary>
public sealed record WaitRow(string Label, Func<WaitSet, bool> On, Func<WaitSet, bool, WaitSet> SetOn, Func<WaitSet, string>? Value, Func<WaitSet, int, WaitSet>? Step);

/// <summary>
/// The wait settings of sellers and buyers: each row reads and returns the <see cref="WaitSet"/> of the character whose window is open.
/// </summary>
public static class WaitRows
{
    static readonly int[] ItemSteps = [1, 2, 3, 5, 10, 15, 20, 25, 30, 40, 50, 75, 100, 150, 200, 300, 500];
    static readonly int[] ValueSteps = [100, 250, 500, 1000, 2500, 5000, 10000, 25000, 50000, 100000, 250000, 500000, 1000000];
    static readonly int[] SlotSteps = [0, 1, 2, 3, 5, 8, 10, 15, 20, 30, 50, 100];
    static readonly int[] SpaceSteps = [SalesSettings.EmptyStorage, 1, 2, 5, 10, 15, 20, 30, 50, 100];

    /// <summary>
    /// The value one step from <paramref name="value"/> on a ladder of values (the step nearest it first).
    /// </summary>
    static int Next(int[] ladder, int value, int by)
    {
        int at = 0;
        for (int i = 0; i < ladder.Length; i++)
        {
            if (Math.Abs(ladder[i] - value) < Math.Abs(ladder[at] - value)) at = i;
        }

        return ladder[Math.Clamp(at + by, 0, ladder.Length - 1)];
    }

    /// <summary>
    /// The seller's wait rows.
    /// </summary>
    public static readonly WaitRow[] Seller =
    [
        new("Wait until the storage holds at least", w => w.MinItemsOn, (w, v) => w with { MinItemsOn = v }, w => w.MinItems + " items", (w, by) => w with { MinItems = Next(ItemSteps, w.MinItems, by) }),
        new("Wait until a load is worth at least", w => w.MinValueOn, (w, v) => w with { MinValueOn = v }, w => w.MinValue + " cats", (w, by) => w with { MinValue = Next(ValueSteps, w.MinValue, by) }),
        new("Wait until the storage has at most", w => w.NearlyFullOn, (w, v) => w with { NearlyFullOn = v }, w => w.NearlyFullSlots == 0 ? "Full" : w.NearlyFullSlots + " free", (w, by) => w with { NearlyFullSlots = Next(SlotSteps, w.NearlyFullSlots, by) }),
        new("Wait until it can fill its inventory", w => w.FullLoadOn, (w, v) => w with { FullLoadOn = v }, null, null),
        new("Empty the storage once started", w => w.Drain, (w, v) => w with { Drain = v }, null, null),
    ];

    /// <summary>
    /// The buyer's wait rows.
    /// </summary>
    public static readonly WaitRow[] Buyer =
    [
        new("Wait until buyer can fill their inventory", w => w.BuyFillOn, (w, v) => w with { BuyFillOn = v }, null, null),
        new("Wait until the storage has at least", w => w.BuySpaceOn, (w, v) => w with { BuySpaceOn = v }, w => w.BuySpace >= SalesSettings.EmptyStorage ? "Empty" : w.BuySpace + (w.BuySpace == 1 ? " item" : " items"), (w, by) => w with { BuySpace = Next(SpaceSteps, w.BuySpace, by) }),
    ];
}
