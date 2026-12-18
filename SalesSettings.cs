using Meitou.Modding;

namespace TradeJobs;

/// <summary>
/// The player's settings, shown under the mod's row on the Settings screen. Stage 2: the item the sellers sell is a setting, until the picker
/// window replaces it.
/// </summary>
public sealed class SalesSettings
{
    /// <summary>
    /// The settings in force: the registered object once the mod has loaded, defaults before.
    /// </summary>
    public static SalesSettings Current { get; internal set; } = new();

    /// <summary>
    /// Part of the name of the items every seller sells (any case): "iron plate" sells Iron Plates. Empty: sellers sell nothing.
    /// </summary>
    public string ItemText { get; set; } = "";

    /// <summary>
    /// Part of the name of the items every buyer buys from traders (any case). Empty: buyers buy nothing.
    /// </summary>
    public string BuyItemText { get; set; } = "";

    /// <summary>
    /// The items no seller ever sells (see <see cref="NeverList"/>).
    /// </summary>
    [Setting("Never sell", Hint = "Items no seller ever sells, separated by commas. Part of a name (masterwork, meitou), several parts joined with + that must all match (samurai + masterwork), or #Weapon or #Armour for a whole type.", MaxLength = 512)]
    public string NeverSell { get; set; } = "";

    /// <summary>
    /// Whether SET warns about seller and buyer settings that can send the character far away (the pop-up's "Don't show this again" turns it off).
    /// </summary>
    [Setting("Warnings", Hint = "Show a warning when SET would give a seller or buyer settings that could send the character a long way, or into danger.")]
    public bool WarnRisky { get; set; } = true;

    /// <summary>
    /// Whether SET warns that a seller selling out of a Fiefdom town stock with no amount kept would empty the town's shelves (the pop-up's "Don't show this again" turns it off).
    /// </summary>
    [Setting("Town stock warning", Hint = "Show a warning when SET would have a seller sell everything from a Fiefdom town's stock (no amount to keep is set), emptying what the town's merchants sell.")]
    public bool WarnTownStock { get; set; } = true;

    /// <summary>
    /// Whether SELL ALL asks to be confirmed first (its pop-up has a "Don't show this again" tick that turns this off).
    /// </summary>
    [Setting("Sell all confirmation", Hint = "Ask for confirmation when SELL ALL is pressed in a seller's window.")]
    public bool ConfirmSellAll { get; set; } = true;

    /// <summary>
    /// Whether a seller that sets out keeps selling from its storage until nothing sellable is left in it.
    /// </summary>
    [Setting("Empty the storage once started", Hint = "A seller that sets out (the wait settings let it) keeps taking loads from that storage and selling them until nothing sellable is left, without waiting again. Off: the waits are asked before every trip.", SubGroup = "Seller", VisibleWhen = nameof(NeverShown))]
    public bool DrainStorage { get; set; }

    /// <summary>
    /// Whether a seller also sells the matching items it already carries.
    /// </summary>
    [Setting("Also sell what the seller carries", Hint = "A seller sells the items in its own inventory that match its item list too, not only what it took from the storage on this trip.", SubGroup = "Seller")]
    public bool SellCarried { get; set; }

    /// <summary>
    /// Always false: the wait settings point their VisibleWhen here, so the Settings screen hides them (they are set in the WAIT CONFIG windows) while they still save.
    /// </summary>
    public bool NeverShown => false;

    /// <summary>
    /// Whether these settings can do anything on this machine: false only for a joined player, whose game has no world of its own (the host's world
    /// and settings do the trading), so the settings that only the host's world reads are hidden from the joiner.
    /// </summary>
    public bool HostSide => !TradeViews.IsJoiner;

    static readonly string[] s_synced =
    [
        "ItemText", "BuyItemText", "NeverSell", "MinItemsOn", "MinItems", "MinValueOn", "MinValue", "NearlyFullOn", "NearlyFullSlots", "FullLoadOn", "BuyFillOn",
        "BuySpaceOn", "BuySpace", "MaxWeapon", "MaxArmour", "MaxCrossbow", "MaxLimb", "MinWeapon", "MinArmour", "MinCrossbow", "MinLimb", "WarnSlowTrips", "AskFarTrader",
        "AvoidDanger", "AvoidTowns", "BypassTowns", "Chatter", "ChatterGap", "DrainStorage", "SellCarried",
    ];

    static System.Reflection.PropertyInfo[]? s_syncedProps;

    static System.Reflection.PropertyInfo[] SyncedProps() =>
        s_syncedProps ??= [.. s_synced.Select(n => typeof(SalesSettings).GetProperty(n)!)];

    /// <summary>
    /// The settings the world's trading reads, as text in a fixed order, to keep a hosted world and the game that changes them in step.
    /// </summary>
    public string[] GetSynced() =>
        [.. SyncedProps().Select(p => Convert.ToString(p.GetValue(this), System.Globalization.CultureInfo.InvariantCulture) ?? "")];

    /// <summary>
    /// Takes the settings <see cref="GetSynced"/> wrote (a value that does not read is left as it is).
    /// </summary>
    public void SetSynced(string[] values)
    {
        var props = SyncedProps();
        if (values.Length != props.Length) return;

        for (int i = 0; i < props.Length; i++)
        {
            var type = props[i].PropertyType;
            string text = values[i];
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            if (type == typeof(string)) props[i].SetValue(this, text.Length > 1024 ? text[..1024] : text);
            else if (type == typeof(bool) && bool.TryParse(text, out bool b)) props[i].SetValue(this, b);
            else if (type == typeof(int) && int.TryParse(text, System.Globalization.NumberStyles.Integer, culture, out int n)) props[i].SetValue(this, n);
            else if (type == typeof(double) && double.TryParse(text, System.Globalization.NumberStyles.Float, culture, out double d) && double.IsFinite(d)) props[i].SetValue(this, d);
        }
    }

    /// <summary>
    /// The <see cref="BuySpace"/> value that means the storage must be completely empty.
    /// </summary>
    public const int EmptyStorage = 100000;

    /// <summary>
    /// The fewest sellable items in a storage before a seller starts a trip (0: no minimum).
    /// </summary>
    [Setting("Wait for a minimum number of items", Hint = "A seller waits until its storage holds enough sellable items before it sets out. Its job pauses meanwhile, so the character can do other work.", SubGroup = "Seller waits: items", Header = true, VisibleWhen = nameof(NeverShown))]
    public bool MinItemsOn { get; set; }

    /// <summary>
    /// The number of sellable items (units) the storage must hold.
    /// </summary>
    [Setting("Items", Hint = "Sellable items the storage must hold before a seller sets out.", Min = 1, Max = 500, Step = 1, SubGroup = "Seller waits: items", VisibleWhen = nameof(NeverShown))]
    public int MinItems { get; set; } = 10;

    /// <summary>
    /// Whether a seller waits for a load worth a minimum.
    /// </summary>
    [Setting("Wait for a minimum load value", Hint = "A seller waits until the load it can carry from its storage is worth enough, by the items' values (what it can hold counts, best value first).", SubGroup = "Seller waits: load value", Header = true, VisibleWhen = nameof(NeverShown))]
    public bool MinValueOn { get; set; }

    /// <summary>
    /// The value (cats) a load must be worth.
    /// </summary>
    [Setting("Load value", Hint = "Cats a load must be worth before a seller sets out. The real price depends on the trader.", Min = 100, Max = 1000000, Step = 100, SubGroup = "Seller waits: load value", VisibleWhen = nameof(NeverShown))]
    public int MinValue { get; set; } = 5000;

    /// <summary>
    /// Whether a seller waits until its storage is nearly full.
    /// </summary>
    [Setting("Wait until the storage is nearly full", Hint = "A seller waits until its storage has only a few free slots left before it sets out.", SubGroup = "Seller waits: nearly full", Header = true, VisibleWhen = nameof(NeverShown))]
    public bool NearlyFullOn { get; set; }

    /// <summary>
    /// The free slots a storage may still have when the seller sets out.
    /// </summary>
    [Setting("Free slots left", Hint = "The seller sets out when the storage has this many free slots or fewer.", Min = 0, Max = 100, Step = 1, SubGroup = "Seller waits: nearly full", VisibleWhen = nameof(NeverShown))]
    public int NearlyFullSlots { get; set; }

    /// <summary>
    /// Whether a seller waits until the storage holds enough to fill its inventory.
    /// </summary>
    [Setting("Wait for a full inventory", Hint = "A seller waits until the storage holds enough sellable items to fill all of the seller's free inventory space.", SubGroup = "Seller waits: full inventory", Header = true, VisibleWhen = nameof(NeverShown))]
    public bool FullLoadOn { get; set; }

    /// <summary>
    /// Whether a buyer waits until it can buy enough to fill its inventory.
    /// </summary>
    [Setting("Wait until the buyer can fill its inventory", Hint = "A buyer waits until the trader stocks, and the player can pay for, enough of its items to fill all of its free inventory space and backpack. Its job pauses meanwhile, so the character can do other work.", SubGroup = "Buyer waits: full inventory", Header = true, VisibleWhen = nameof(NeverShown))]
    public bool BuyFillOn { get; set; }

    /// <summary>
    /// Whether a buyer waits until its storage has room for a load.
    /// </summary>
    [Setting("Wait for free storage space", Hint = "A buyer waits until its storage has enough free slots before it sets out.", SubGroup = "Buyer waits: free space", Header = true, VisibleWhen = nameof(NeverShown))]
    public bool BuySpaceOn { get; set; }

    /// <summary>
    /// The free slots the storage must have when a buyer sets out.
    /// </summary>
    [Setting("Free slots needed", Hint = "The buyer sets out when the storage has at least this many free slots.", Min = 1, Max = 100000, Step = 1, SubGroup = "Buyer waits: free space", VisibleWhen = nameof(NeverShown))]
    public int BuySpace { get; set; } = EmptyStorage;

    /// <summary>
    /// The text of "any grade" in the grade settings.
    /// </summary>
    public const string AnyGrade = "Any grade";

    /// <summary>
    /// The highest weapon grade the sellers sell, by its in-game name.
    /// </summary>
    [Setting("Sell weapons up to", Hint = "The best weapon grade the sellers sell. An item's own options in the $ configuration take priority.", SubGroup = "Item settings", Options = ["Any grade", "Rusted Junk", "Rusting Blade", "Mid-Grade Salvage", "Old Refitted Blade", "Refitted Blade", "Catun No.1", "Catun No.2", "Catun No.3", "Mk I", "Mk II", "Mk III", "Edge Type 1", "Edge Type 2", "Edge Type 3", "Meitou"])]
    public string MaxWeapon { get; set; } = AnyGrade;

    /// <summary>
    /// The highest armour grade the sellers sell.
    /// </summary>
    [Setting("Sell armour up to", Hint = "The best armour grade the sellers sell. An item's own options in the $ configuration take priority.", SubGroup = "Item settings", Options = ["Any grade", "Prototype", "Shoddy", "Standard", "High", "Specialist", "Masterwork"])]
    public string MaxArmour { get; set; } = AnyGrade;

    /// <summary>
    /// The highest crossbow grade the sellers sell.
    /// </summary>
    [Setting("Sell crossbows up to", Hint = "The best crossbow grade the sellers sell. An item's own options in the $ configuration take priority.", SubGroup = "Item settings", Options = ["Any grade", "Prototype", "Shoddy", "Standard", "High", "Specialist", "Masterwork"])]
    public string MaxCrossbow { get; set; } = AnyGrade;

    /// <summary>
    /// The highest robotic limb grade the sellers sell.
    /// </summary>
    [Setting("Sell robotic limbs up to", Hint = "The best robotic limb grade the sellers sell. An item's own options in the $ configuration take priority.", SubGroup = "Item settings", Options = ["Any grade", "Prototype", "Shoddy", "Standard", "High", "Specialist", "Masterwork"])]
    public string MaxLimb { get; set; } = AnyGrade;

    /// <summary>
    /// The lowest weapon grade the buyers buy, by its in-game name.
    /// </summary>
    [Setting("Buy weapons at least", Hint = "The worst weapon grade the buyers buy. An item's own options in the $ configuration take priority.", SubGroup = "Buyer item settings", Options = ["Any grade", "Rusted Junk", "Rusting Blade", "Mid-Grade Salvage", "Old Refitted Blade", "Refitted Blade", "Catun No.1", "Catun No.2", "Catun No.3", "Mk I", "Mk II", "Mk III", "Edge Type 1", "Edge Type 2", "Edge Type 3", "Meitou"])]
    public string MinWeapon { get; set; } = AnyGrade;

    /// <summary>
    /// The lowest armour grade the buyers buy.
    /// </summary>
    [Setting("Buy armour at least", Hint = "The worst armour grade the buyers buy. An item's own options in the $ configuration take priority.", SubGroup = "Buyer item settings", Options = ["Any grade", "Prototype", "Shoddy", "Standard", "High", "Specialist", "Masterwork"])]
    public string MinArmour { get; set; } = AnyGrade;

    /// <summary>
    /// The lowest crossbow grade the buyers buy.
    /// </summary>
    [Setting("Buy crossbows at least", Hint = "The worst crossbow grade the buyers buy. An item's own options in the $ configuration take priority.", SubGroup = "Buyer item settings", Options = ["Any grade", "Prototype", "Shoddy", "Standard", "High", "Specialist", "Masterwork"])]
    public string MinCrossbow { get; set; } = AnyGrade;

    /// <summary>
    /// The lowest robotic limb grade the buyers buy.
    /// </summary>
    [Setting("Buy robotic limbs at least", Hint = "The worst robotic limb grade the buyers buy. An item's own options in the $ configuration take priority.", SubGroup = "Buyer item settings", Options = ["Any grade", "Prototype", "Shoddy", "Standard", "High", "Specialist", "Masterwork"])]
    public string MinLimb { get; set; } = AnyGrade;

    /// <summary>
    /// How far the player has dragged the stats panel from its default place, pixels (saved, not shown).
    /// </summary>
    [Setting("Stats panel offset x", Min = -5000, Max = 5000, Step = 1, SubGroup = "Stats panel", VisibleWhen = nameof(NeverShown))]
    public double StatsX { get; set; }

    [Setting("Stats panel offset y", Min = -5000, Max = 5000, Step = 1, SubGroup = "Stats panel", VisibleWhen = nameof(NeverShown))]
    public double StatsY { get; set; }

    /// <summary>
    /// Where the player dragged the native HUD's stats dock (its layout offsets), once they have (saved, not shown).
    /// </summary>
    [Setting("Native stats dock set", SubGroup = "Stats panel", VisibleWhen = nameof(NeverShown))]
    public bool NativeSet { get; set; }

    [Setting("Native stats dock x", Min = -5000, Max = 5000, Step = 1, SubGroup = "Stats panel", VisibleWhen = nameof(NeverShown))]
    public double NativeX { get; set; }

    [Setting("Native stats dock y", Min = -5000, Max = 5000, Step = 1, SubGroup = "Stats panel", VisibleWhen = nameof(NeverShown))]
    public double NativeY { get; set; }

    /// <summary>
    /// Whether the trade stats panel shows above the clock for a selected buyer or seller.
    /// </summary>
    [Setting("Show the trade stats panel", Hint = "A small panel above the clock card shows what the selected buyer or seller is doing, its travel time estimate and its totals. It can be folded with HIDE on the panel.", SubGroup = "Stats panel")]
    public bool ShowStats { get; set; } = true;

    /// <summary>
    /// Whether the player is told when a trip will probably run past the trip time limit.
    /// </summary>
    [Setting("Warn about trips that will probably be too long", Hint = "A message names the character when its estimated travel time is over its trip time limit. Off: no such message.", SubGroup = "Speech")]
    public bool WarnSlowTrips { get; set; } = true;

    /// <summary>
    /// Whether a seller whose nearest trader is very far offers to walk to a much closer, unloaded, not hostile town first.
    /// </summary>
    [Setting("Offer a closer town when the trader is very far", Hint = "A seller whose trader is over 20000 units away, while a much closer town that is not hostile to it has no loaded shopkeepers, waits and asks: walk there to look for traders, or go to the far one anyway. Off: it just goes to the far trader.", SubGroup = "Trips")]
    public bool AskFarTrader { get; set; } = true;

    /// <summary>
    /// Whether buyers and sellers keep away from traders in places where their character is attacked on sight.
    /// </summary>
    [Setting("Avoid dangerous traders", Hint = "A buyer or seller does not go to a trader in a town whose guards would attack that character on sight, worked out for each character on its own from who the town spawns: an enemy faction (or the faction a disguise passes for), skeletons in the Holy Nation, a wanted character, a slave of another faction. Off: they go anyway.", SubGroup = "Trips")]
    public bool AvoidDanger { get; set; } = true;

    /// <summary>
    /// Towns no buyer or seller goes to, whatever their faction (names, separated by commas).
    /// </summary>
    [Setting("Towns to avoid", Hint = "Town names (separated by commas, e.g. Mongrel) that buyers and sellers never trade in. Works even with \"Avoid dangerous traders\" off.", SubGroup = "Trips", MaxLength = 512)]
    public string AvoidTowns { get; set; } = "";

    /// <summary>
    /// Towns where the hostility check is skipped (names, separated by commas).
    /// </summary>
    [Setting("Bypass hostility check for", Hint = "Town names (separated by commas) where \"Avoid dangerous traders\" is not applied, e.g. a town that also spawns a hostile faction's bar patrons.", SubGroup = "Trips", MaxLength = 512)]
    public string BypassTowns { get; set; } = "";

    /// <summary>
    /// Whether buyers and sellers speak (speech bubbles).
    /// </summary>
    [Setting("Buyers and sellers talk", Hint = "Off: they stay silent and post no messages at the top of the screen. On: they say what they are doing, at most once in the time below.", SubGroup = "Speech")]
    public bool Chatter { get; set; } = true;

    /// <summary>
    /// The least game hours between two speech bubbles of one character.
    /// </summary>
    [Setting("Time between speech", Hint = "The least game hours between two things one buyer or seller says. 0 is no limit.", Min = 0, Max = 24, Step = 0.5, SubGroup = "Speech")]
    public double ChatterGap { get; set; } = 2;
}
