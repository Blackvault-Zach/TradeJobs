using System.Collections.Concurrent;
using Meitou.Simulation.Items;

namespace TradeJobs;

/// <summary>
/// One entry of a seller's list: what it sells, and its own options. Saved as <c>[!]text[~k50][~g60]</c>: a leading <c>!</c> is off; <c>text</c> is part
/// of an item's name, or <c>#Weapon</c> and its like for every item of a record type; <c>~k</c> is how many to keep in the storage; <c>~g</c> is the highest grade (as a gear level) of this item that is sold,
/// which wins over the general limit of the settings (0, or none, for no limit of its own). A buyer's entry may also have <c>~s&lt;storage id&gt;</c>: the storage its goods go to
/// (empty: the storage of the buyer's job).
/// </summary>
public readonly record struct SellEntry(bool On, string Text, int Keep, int MaxGrade, string Site = "")
{
    /// <summary>
    /// The mark that starts an entry's option.
    /// </summary>
    public const char Mark = '~';

    /// <summary>
    /// The mark that starts a type entry's text.
    /// </summary>
    public const char TypeMark = '#';

    /// <summary>
    /// The type entry that covers every item (the seller sells all of the storage; the buyer's list does not offer it).
    /// </summary>
    public const string AllText = "#All";

    /// <summary>
    /// The record types a type entry may name, with what the list shows for each.
    /// </summary>
    public static readonly (string Text, string Label)[] Types =
    [
        (AllText, "Sell all"),
        ("#Weapon", "All weapons"),
        ("#Armour", "All armour"),
        ("#Crossbow", "All crossbows"),
        ("#LimbReplacement", "All robotic limbs"),
        ("#Item", "All other goods"),
    ];

    /// <summary>
    /// The weapon grades by their in-game names, worst first, with the gear level of each.
    /// </summary>
    public static readonly (string Name, int Level)[] WeaponGrades =
    [
        ("Rusted Junk", 5), ("Rusting Blade", 10), ("Mid-Grade Salvage", 15), ("Old Refitted Blade", 20), ("Refitted Blade", 25),
        ("Catun No.1", 30), ("Catun No.2", 35), ("Catun No.3", 40), ("Mk I", 50), ("Mk II", 55), ("Mk III", 60),
        ("Edge Type 1", 70), ("Edge Type 2", 75), ("Edge Type 3", 80), ("Meitou", 100),
    ];

    /// <summary>
    /// The armour grades by their in-game names, worst first, with the gear level of each.
    /// </summary>
    public static readonly (string Name, int Level)[] ArmourGrades =
    [
        ("Prototype", 5), ("Shoddy", 20), ("Standard", 40), ("High", 60), ("Specialist", 80), ("Masterwork", 95),
    ];

    /// <summary>
    /// The name of the best grade at or below a level, or "" for none.
    /// </summary>
    public static string GradeName((string Name, int Level)[] grades, int level)
    {
        string name = "";
        foreach (var g in grades)
        {
            if (g.Level <= level) name = g.Name;
        }

        return name;
    }

    static readonly ConcurrentDictionary<string, SellEntry> Cache = new();

    /// <summary>
    /// Whether the entry is a record type (every item of it).
    /// </summary>
    public bool IsType => Text.Length > 0 && Text[0] == TypeMark;

    /// <summary>
    /// What the entry is called in lists.
    /// </summary>
    public string Label
    {
        get
        {
            string text = Text;
            return IsType ? Types.FirstOrDefault(t => t.Text == text).Label ?? text : text;
        }
    }

    /// <summary>
    /// The entry in a saved string (settled once, quickly).
    /// </summary>
    public static SellEntry Cached(string raw) => Cache.GetOrAdd(raw, Parse);

    /// <summary>
    /// The entry of a saved string.
    /// </summary>
    public static SellEntry Parse(string raw)
    {
        raw = raw.Trim();
        bool on = !raw.StartsWith('!');
        string[] parts = (on ? raw : raw[1..]).Split(Mark);
        int keep = 0, grade = 0;
        string site = "";
        for (int i = 1; i < parts.Length; i++)
        {
            string p = parts[i].Trim();
            if (p.Length >= 2 && p[0] == 's')
            {
                site = p[1..];
                continue;
            }

            if (p.Length < 2 || !int.TryParse(p.AsSpan(1), out int n) || n < 0) continue;

            if (p[0] == 'k') keep = n;
            else if (p[0] == 'g') grade = n;
        }

        return new(on, parts[0].Trim(), keep, grade, site);
    }

    /// <summary>
    /// The entry as it is saved.
    /// </summary>
    public string Format() => (On ? "" : "!") + Text + (Keep > 0 ? Mark + "k" + Keep : "") + (MaxGrade > 0 ? Mark + "g" + MaxGrade : "") + (Site.Length > 0 ? Mark + "s" + Site : "");

    /// <summary>
    /// Whether the grade limits let an item be sold: the entry's own limit when it has one, else the general limit of the settings for the item's kind.
    /// </summary>
    public bool Allows(ItemInstance item)
    {
        string kind = item.Type.ToString();
        if (kind is not ("Weapon" or "Armour" or "Crossbow" or "LimbReplacement")) return true;

        int limit = MaxGrade;
        if (limit == 0)
        {
            var settings = SalesSettings.Current;
            limit = kind switch
            {
                "Weapon" => LevelOf(WeaponGrades, settings.MaxWeapon),
                "Armour" => LevelOf(ArmourGrades, settings.MaxArmour),
                "Crossbow" => LevelOf(ArmourGrades, settings.MaxCrossbow),
                _ => LevelOf(ArmourGrades, settings.MaxLimb),
            };
        }

        return limit == 0 || item.GearLevel <= limit;
    }

    /// <summary>
    /// Whether the grade floors let an item be bought: the entry's own floor (<see cref="MaxGrade"/> read as "at least" in a buyer's list) when it has
    /// one, else the general floor of the settings for the item's kind. A grade's level is its top, so "at least" a grade means above the grade before it.
    /// </summary>
    public bool AllowsAtLeast(ItemInstance item)
    {
        string kind = item.Type.ToString();
        if (kind is not ("Weapon" or "Armour" or "Crossbow" or "LimbReplacement")) return true;

        var grades = kind == "Weapon" ? WeaponGrades : ArmourGrades;
        int floor = MaxGrade;
        if (floor == 0)
        {
            var settings = SalesSettings.Current;
            floor = kind switch
            {
                "Weapon" => LevelOf(WeaponGrades, settings.MinWeapon),
                "Armour" => LevelOf(ArmourGrades, settings.MinArmour),
                "Crossbow" => LevelOf(ArmourGrades, settings.MinCrossbow),
                _ => LevelOf(ArmourGrades, settings.MinLimb),
            };
        }

        if (floor == 0) return true;

        int below = 0;
        foreach (var g in grades)
        {
            if (g.Level < floor) below = g.Level;
        }

        return item.GearLevel > below;
    }

    /// <summary>
    /// The gear level of a grade by its name; 0 for "any grade" or a name that is not known.
    /// </summary>
    public static int LevelOf((string Name, int Level)[] grades, string name)
    {
        foreach (var g in grades)
        {
            if (g.Name == name) return g.Level;
        }

        return 0;
    }

    /// <summary>
    /// The grades the entry's items have (null when they have none or the entry's kind is not known): by the entry's type, or by the item its text names.
    /// </summary>
    public (string Name, int Level)[]? Grades()
    {
        string kind = "";
        if (IsType) kind = Text[1..];
        else if (TradeJobsMod.ItemKinds.TryGetValue(Text, out string? exact)) kind = exact;
        else
        {
            foreach (var n in TradeJobsMod.ItemNames)
            {
                if (n.Contains(Text, StringComparison.OrdinalIgnoreCase) && TradeJobsMod.ItemKinds.TryGetValue(n, out string? k))
                {
                    kind = k;
                    break;
                }
            }
        }

        return kind switch
        {
            "Weapon" => WeaponGrades,
            "Armour" or "Crossbow" or "LimbReplacement" => ArmourGrades,
            _ => null,
        };
    }

    /// <summary>
    /// Whether an item is one the entry covers: by name or by type. The never-sell list is not asked.
    /// </summary>
    public bool Covers(ItemInstance item)
    {
        if (Text.Length == 0) return false;

        if (Text == AllText) return true;

        return IsType ? item.Type.ToString().Equals(Text[1..], StringComparison.OrdinalIgnoreCase)
            : item.ShownName().Contains(Text, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The items no seller ever sells: the Never sell setting, entries separated by commas. An entry is part of an item's name ("masterwork", "meitou"), or
/// several of them joined with <c>+</c> that must all be in the name ("samurai + masterwork"); <c>#Weapon</c> for every item of a record type. An item matching an entry is never sold.
/// </summary>
public static class NeverList
{
    static readonly ConcurrentDictionary<string, string[][]> Cache = new();

    /// <summary>
    /// Whether the setting keeps <paramref name="item"/> from being sold.
    /// </summary>
    public static bool Blocks(ItemInstance item)
    {
        string text = SalesSettings.Current.NeverSell;
        if (string.IsNullOrWhiteSpace(text)) return false;

        string name = item.ShownName();
        foreach (var rule in Cache.GetOrAdd(text, Parse))
        {
            if (rule.All(term => Matches(term, item, name))) return true;
        }

        return false;
    }

    static string[][] Parse(string text) =>
        [.. text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(r => r.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(r => r.Length > 0)];

    static bool Matches(string term, ItemInstance item, string name)
    {
        if (term[0] == SellEntry.TypeMark) return item.Type.ToString().Equals(term[1..], StringComparison.OrdinalIgnoreCase);

        return name.Contains(term, StringComparison.OrdinalIgnoreCase);
    }
}
