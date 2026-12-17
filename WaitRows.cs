namespace TradeJobs;

/// <summary>
/// One wait setting as the seller and buyer windows' WAIT CONFIG view shows it: an on/off switch, its amount (null when it has none) with steps.
/// </summary>
public sealed record WaitRow(string Label, Func<SalesSettings, bool> On, Action<SalesSettings, bool> SetOn, Func<SalesSettings, string>? Value, Action<SalesSettings, int>? Step);

/// <summary>
/// The wait settings of sellers and buyers (the same ones the mod's Settings screen holds).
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
        new("Wait until the storage holds at least", s => s.MinItemsOn, (s, v) => s.MinItemsOn = v, s => s.MinItems + " items", (s, by) => s.MinItems = Next(ItemSteps, s.MinItems, by)),
        new("Wait until a load is worth at least", s => s.MinValueOn, (s, v) => s.MinValueOn = v, s => s.MinValue + " cats", (s, by) => s.MinValue = Next(ValueSteps, s.MinValue, by)),
        new("Wait until the storage has at most", s => s.NearlyFullOn, (s, v) => s.NearlyFullOn = v, s => s.NearlyFullSlots == 0 ? "Full" : s.NearlyFullSlots + " free", (s, by) => s.NearlyFullSlots = Next(SlotSteps, s.NearlyFullSlots, by)),
        new("Wait until it can fill its inventory", s => s.FullLoadOn, (s, v) => s.FullLoadOn = v, null, null),
    ];

    /// <summary>
    /// The buyer's wait rows.
    /// </summary>
    public static readonly WaitRow[] Buyer =
    [
        new("Wait until buyer can fill their inventory", s => s.BuyFillOn, (s, v) => s.BuyFillOn = v, null, null),
        new("Wait until the storage has at least", s => s.BuySpaceOn, (s, v) => s.BuySpaceOn = v, s => s.BuySpace >= SalesSettings.EmptyStorage ? "Empty" : s.BuySpace + (s.BuySpace == 1 ? " item" : " items"), (s, by) => s.BuySpace = Next(SpaceSteps, s.BuySpace, by)),
    ];
}
