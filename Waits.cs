using System.Globalization;

namespace TradeJobs;

/// <summary>
/// The wait settings of one seller or buyer, kept with the character in its saved string (so they belong to the character and to the save). A job whose
/// string holds none uses the values the mod's settings had (<see cref="From"/>) until its WAIT CONFIG is changed.
/// </summary>
/// <param name="MinItemsOn">Seller: waits until the storage holds <paramref name="MinItems"/> sellable items.</param>
/// <param name="MinValueOn">Seller: waits for a load worth <paramref name="MinValue"/> cats.</param>
/// <param name="NearlyFullOn">Seller: waits until the storage has <paramref name="NearlyFullSlots"/> free slots or fewer.</param>
/// <param name="FullLoadOn">Seller: waits until the storage can fill its inventory.</param>
/// <param name="Drain">Seller: once started, keeps selling until nothing sellable is left in the storage.</param>
/// <param name="BuyFillOn">Buyer: waits until it can buy enough to fill its inventory.</param>
/// <param name="BuySpaceOn">Buyer: waits for <paramref name="BuySpace"/> free slots in the storage.</param>
public sealed record WaitSet(
    bool MinItemsOn, int MinItems, bool MinValueOn, int MinValue, bool NearlyFullOn, int NearlyFullSlots, bool FullLoadOn, bool Drain,
    bool BuyFillOn, bool BuySpaceOn, int BuySpace)
{
    /// <summary>
    /// The wait settings the mod's settings hold.
    /// </summary>
    public static WaitSet From(SalesSettings s) => new(
        s.MinItemsOn, s.MinItems, s.MinValueOn, s.MinValue, s.NearlyFullOn, s.NearlyFullSlots, s.FullLoadOn, s.DrainStorage,
        s.BuyFillOn, s.BuySpaceOn, s.BuySpace);

    /// <summary>
    /// The settings as saved: values separated by colons (the saved string's own separators are never used).
    /// </summary>
    public string Format()
    {
        static string B(bool v) => v ? "1" : "0";
        var c = CultureInfo.InvariantCulture;
        return string.Join(':', B(MinItemsOn), MinItems.ToString(c), B(MinValueOn), MinValue.ToString(c), B(NearlyFullOn), NearlyFullSlots.ToString(c),
            B(FullLoadOn), B(Drain), B(BuyFillOn), B(BuySpaceOn), BuySpace.ToString(c));
    }

    /// <summary>
    /// The settings of a saved text; null when it does not read.
    /// </summary>
    public static WaitSet? Parse(string text)
    {
        string[] p = text.Split(':');
        if (p.Length != 11) return null;

        var c = CultureInfo.InvariantCulture;
        if (!int.TryParse(p[1], NumberStyles.Integer, c, out int items) || !int.TryParse(p[3], NumberStyles.Integer, c, out int value)
            || !int.TryParse(p[5], NumberStyles.Integer, c, out int slots) || !int.TryParse(p[10], NumberStyles.Integer, c, out int space)) return null;

        return new(p[0] == "1", items, p[2] == "1", value, p[4] == "1", slots, p[6] == "1", p[7] == "1", p[8] == "1", p[9] == "1", space);
    }
}
