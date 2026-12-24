using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Population;

namespace TradeJobs;

/// <summary>
/// Whether a trader stands somewhere unsafe for one character: a town the player listed to avoid, or a town whose guards would attack it.
/// The guards are read from the town's spawn data (its faction and the factions of its resident, roaming and bar squad templates), not counted
/// alive, and tested against this character's faction (and the one its disguise passes for) with the game's faction enemy test. Robots (skeletons)
/// are never sent where the Holy Nation spawns (its kill on sight is a dialogue event, not a relation). The trader himself is also asked with the
/// game's full enemy test (squad memory: wanted, slaves). Not the same for every character of the player's.
/// </summary>
static class Danger
{
    /// <summary>
    /// How long an answer is kept (game hours).
    /// </summary>
    const double Keep = 0.2;

    static Dictionary<(int Me, int Trader), (double Until, string? Reason)> s_seen = [];

    /// <summary>
    /// Whether the trader's place is unsafe for the character at <paramref name="meSlot"/> (always false with both settings off).
    /// </summary>
    public static bool Attacks(World world, int traderSlot, int meSlot) => Reason(world, traderSlot, meSlot) is not null;

    static Dictionary<int, (int Count, string Reason)> s_skipped = [];

    /// <summary>
    /// Drops every answer (see <see cref="SalesSystem.Forget"/>).
    /// </summary>
    public static void Forget()
    {
        s_seen = [];
        s_skipped = [];
    }

    /// <summary>
    /// Starts counting the traders a search skips as unsafe for the character at <paramref name="me"/>.
    /// </summary>
    public static void Start(int me) => s_skipped.Remove(me);

    /// <summary>
    /// Whether the trader's place is safe for the character; an unsafe one is counted for <see cref="Summary"/>.
    /// </summary>
    public static bool Allows(World world, int traderSlot, int me)
    {
        if (Reason(world, traderSlot, me) is not { } reason) return true;

        s_skipped[me] = s_skipped.TryGetValue(me, out var was) ? (was.Count + 1, was.Reason) : (1, reason);
        return false;
    }

    /// <summary>
    /// What the last search skipped as unsafe, for the stop reason ("2 traders skipped as unsafe: Squin spawns ..."); null when none.
    /// </summary>
    public static string? Summary(int me) =>
        s_skipped.TryGetValue(me, out var s) ? $"{s.Count} {(s.Count == 1 ? "trader" : "traders")} skipped as unsafe: {s.Reason}" : null;

    /// <summary>
    /// Why the trader's place is unsafe for the character at <paramref name="meSlot"/> (who would attack, or the avoided list), for the stop reason; null when it is not.
    /// </summary>
    public static string? Reason(World world, int traderSlot, int meSlot)
    {
        var settings = SalesSettings.Current;
        if (meSlot < 0 || !settings.AvoidDanger && settings.AvoidTowns.Trim().Length == 0) return null;

        double hours = world.GameHours;
        var key = (meSlot, traderSlot);
        if (s_seen.TryGetValue(key, out var seen) && hours < seen.Until) return seen.Reason;

        string? reason = Check(world, traderSlot, meSlot, settings);
        if (s_seen.Count > 512) s_seen.Clear();
        s_seen[key] = (hours + Keep, reason);
        return reason;
    }

    /// <summary>
    /// Why a whole town (by its index in the population sites) is unsafe for the character at <paramref name="meSlot"/>: the avoid list, or a faction
    /// it spawns being hostile to it. Judged now from the town's spawn data, so it works for a town that is not loaded; null when it is safe.
    /// </summary>
    public static string? TownReason(World world, int site, int meSlot)
    {
        var settings = SalesSettings.Current;
        if (!settings.AvoidDanger && settings.AvoidTowns.Trim().Length == 0) return null;
        if (world.Characters.Cold(meSlot) is not { } me) return null;

        var data = world.Systems.OfType<PopulationSystem>().FirstOrDefault()?.Data;
        if (data is null || site < 0 || site >= data.Sites.Count) return null;

        var town = data.Sites[site].Town;
        if (town is null) return null;
        if (Listed(settings.AvoidTowns, town)) return $"{town.Name} is on the \"Towns to avoid\" list";
        if (!settings.AvoidDanger || Listed(settings.BypassTowns, town)) return null;

        var relations = data.Relations;
        if (relations is null) return null;

        int seenAs = ArrestSystem.SeenFaction(me);
        bool robot = me.Race is { IsRobot: true };
        foreach (int faction in GuardFactions(data, town, me.Faction))
        {
            if (CharacterFacts.FactionEnemy(relations, faction, me.Faction) || CharacterFacts.FactionEnemy(relations, faction, seenAs))
                return $"{town.Name} spawns {Named(world, relations, faction)}, hostile to it";
            if (robot && relations.FactionOf(faction)?.BaseName == "The Holy Nation") return "the Holy Nation attacks skeletons on sight";
        }

        return null;
    }

    static string? Check(World world, int traderSlot, int meSlot, SalesSettings settings)
    {
        var table = world.Characters;
        if (table.Cold(meSlot) is not { } me || table.Cold(traderSlot) is not { } trader) return null;

        var data = world.Systems.OfType<PopulationSystem>().FirstOrDefault()?.Data;
        var relations = data?.Relations;
        int site = data?.TownAt(table.Next[traderSlot].Position) ?? -1;
        var town = site >= 0 && site < data!.Sites.Count ? data.Sites[site].Town : null;

        // Towns the player listed (names or ids, separated by commas or semicolons).
        if (town is not null && Listed(settings.AvoidTowns, town)) return $"{town.Name} is on the \"Towns to avoid\" list";
        if (!settings.AvoidDanger || town is not null && Listed(settings.BypassTowns, town)) return null;
        string bypass = town is null ? "" : $". To go anyway: Settings > Bypass hostility check for {town.Name}";

        var memory = world.Systems.OfType<DialogueSystem>().FirstOrDefault()?.Memory;
        int seenAs = ArrestSystem.SeenFaction(me);
        bool robot = me.Race is { IsRobot: true };

        // The trader himself, by the game's whole enemy test (squad memory, wanted, slaves, disguise counted and not).
        if (CharacterFacts.RegardsEnemy(world, memory, relations, traderSlot, trader, meSlot, me, true)
            || CharacterFacts.RegardsEnemy(world, memory, relations, traderSlot, trader, meSlot, me, false))
        {
            string theirs = Named(world, relations, trader.Faction), mine = Named(world, relations, me.Faction);
            string cause = relations is not null && CharacterFacts.FactionEnemy(relations, trader.Faction, me.Faction)
                ? $"{theirs} is hostile to {mine}"
                : relations is not null && CharacterFacts.FactionEnemy(relations, trader.Faction, seenAs)
                    ? $"{theirs} is hostile to {Named(world, relations, seenAs)} disguise"
                    : "marked as an enemy in squad memory (wanted, slave or attacked before)";
            return $"{trader.Name} would attack on sight: {cause}{bypass}";
        }
        if (relations is null) return null;

        foreach (int faction in GuardFactions(data!, town, trader.Faction))
        {
            bool own = CharacterFacts.FactionEnemy(relations, faction, me.Faction);
            if (own || CharacterFacts.FactionEnemy(relations, faction, seenAs))
            {
                int against = own ? me.Faction : seenAs;
                string who = Named(world, relations, against);
                return $"{town?.Name ?? "that town"} spawns {Named(world, relations, faction)}, hostile to "
                    + (own ? who : $"{who} disguise") + bypass;
            }

            // Holy Nation kills robots (skeletons) on sight by a dialogue event, not a faction relation.
            if (robot && relations.FactionOf(faction)?.BaseName == "The Holy Nation") return $"the Holy Nation attacks skeletons on sight{bypass}";
        }

        return null;
    }

    /// <summary>
    /// A faction's name as the player sees it: the player's own faction under the name they gave it, else the game data's.
    /// </summary>
    static string Named(World world, FactionRelations? relations, int faction)
    {
        var mine = world.Player.Seat.Faction;
        if (mine.Index == faction && !string.IsNullOrWhiteSpace(mine.FactionName)) return mine.FactionName;

        return relations?.FactionOf(faction)?.Name ?? "?";
    }

    /// <summary>
    /// The factions the town's people spawn as: the town's own, and those of its resident, default resident, roaming and bar squad templates;
    /// the trader's faction too.
    /// </summary>
    static IEnumerable<int> GuardFactions(PopulationData data, TownData? town, int traderFaction)
    {
        var seen = new HashSet<int> { traderFaction };
        var relations = data.Relations;
        if (town is not null)
        {
            if (town.Faction is { } own && relations.IndexOf(own) is >= 0 and var f) seen.Add(f);

            foreach (var list in new[] { town.Residents, town.DefaultResident, town.RoamingSquads, town.BarSquads })
            {
                foreach (var link in list)
                {
                    if (data.Db.Find(link.Id) is not { Type: FcsRecordType.SquadTemplate or FcsRecordType.UniqueSquadTemplate } record) continue;

                    if (SquadTemplate.From(record).Faction is { } id && relations.IndexOf(id) is >= 0 and var tf) seen.Add(tf);
                }
            }
        }

        return seen;
    }

    static bool Listed(string list, TownData town)
    {
        foreach (string part in list.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Equals(town.Name, StringComparison.OrdinalIgnoreCase) || part.Equals(town.Id, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }
}
