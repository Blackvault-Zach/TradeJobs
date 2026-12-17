using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;

namespace TradeJobs;

/// <summary>
/// The towns of the world with their places, built once per world from the population data (positions never change). Read only when a seller's
/// trader is very far; hostility is never stored here (factions change), it is asked again at that moment.
/// </summary>
static class FarTowns
{
    public readonly record struct Entry(int Site, string Id, string Name, Vector3 Pos);

    static PopulationData? s_data;
    static Entry[] s_list = [];

    public static Entry[] Of(PopulationData data)
    {
        if (ReferenceEquals(s_data, data)) return s_list;

        var list = new List<Entry>();
        for (int i = 0; i < data.Sites.Count; i++)
        {
            var site = data.Sites[i];
            if (site.Town is not { } town) continue;

            list.Add(new Entry(i, SellerConfig.TownKey(town.Id ?? ""), town.Name ?? "", site.Position));
        }

        s_list = [.. list];
        s_data = data;
        return s_list;
    }

    /// <summary>
    /// How far (game units) a trader must be to be "much too far", and how long an offer or a "nothing to offer" is kept before the towns are judged
    /// again (factions change with the world).
    /// </summary>
    public const float FarLimit = 20000f;
    const double Refresh = 3;

    /// <summary>
    /// A buyer's or seller's offer about a much closer unloaded town: State 0 asking, 1 answered (go on), 2 nothing to offer.
    /// </summary>
    public sealed class Offer
    {
        public int State;
        public string Town = "", Far = "", Text = "";
        public Vector3 Pos;
        public double Checked;
    }

    static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    /// <summary>
    /// The far-trader check, shared by sellers and buyers. Normal searches pay nothing: only a pick over <see cref="FarLimit"/> away looks at the town
    /// list, and keeps the answer. A closer town that is not hostile to this character and has no shopkeeper loaded is offered; until the player
    /// answers, the character waits (null, with the question in <paramref name="why"/>).
    /// </summary>
    public static CharacterId? Check(World world, int slot, CharacterId me, CharacterId? found, Dictionary<CharacterId, Offer> offers, ref string why, Action<string> log)
    {
        var table = world.Characters;
        if (!SalesSettings.Current.AskFarTrader || found is not { } trader || !table.TryResolveNext(trader, out int t))
        {
            offers.Remove(me);
            return found;
        }

        var from = table.Next[slot].Position;
        float distance = Flat(table.Next[t].Position, from);
        if (distance <= FarLimit)
        {
            offers.Remove(me);
            return found;
        }

        double hours = world.GameHours;
        if (offers.TryGetValue(me, out var kept))
        {
            if (kept.State == 1) return found;
            if (hours - kept.Checked < Refresh)
            {
                if (kept.State != 0) return found;

                why = kept.Text;
                return null;
            }
        }

        var offer = new Offer { State = 2, Checked = hours };
        if (SalesSystem.PopulationOf(world)?.Data is { } data)
        {
            float best = distance * 0.5f;
            foreach (var town in Of(data))
            {
                float d = Flat(town.Pos, from);
                if (d >= best) continue;
                if (HasShopkeeper(world, town.Id)) continue;
                if (Danger.TownReason(world, town.Site, slot) is not null) continue;

                best = d;
                offer.State = 0;
                offer.Town = town.Name;
                offer.Pos = town.Pos;
            }
        }

        offers[me] = offer;
        if (offer.State != 0) return found;

        offer.Far = table.NameOf(trader);
        offer.Text = $"{offer.Town} is much closer and not hostile, but not loaded. Walk there to look for traders?";
        log($"character {slot}: trader {offer.Far} is {distance:0} away; offered {offer.Town} ({Flat(offer.Pos, from):0})");
        why = offer.Text;
        return null;
    }

    /// <summary>
    /// Whether any living shopkeeper is loaded in the town with this id.
    /// </summary>
    static bool HasShopkeeper(World world, string townId)
    {
        var table = world.Characters;
        for (int s = 0; s < table.HighWater; s++)
        {
            if (table.Cold(s) is not { IsPlayer: false } cold || !table.Next[s].Alive || TradeSystem.ShopOf(world, cold) is null) continue;
            if (SalesSystem.TownOf(world, table.Next[s].Position).Id == townId) return true;
        }

        return false;
    }
}
