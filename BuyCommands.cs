using Meitou.Simulation;

namespace TradeJobs;

/// <summary>
/// Sets (or, with blank text, clears) the item a player's buyer sells: part of its name. Kept with the character, which the game saves.
/// </summary>
public sealed record SetBuyItemCommand(CharacterId Who, string Text, CharacterId? Trader = null) : SimCommand, IPausedCommand
{
    /// <summary>
    /// The longest item text, in characters.
    /// </summary>
    public const int MaxLength = 128;
}

/// <summary>
/// Gives the buyer job on the building <paramref name="Site"/> (a storage) to each of the player's characters in <paramref name="Who"/>.
/// </summary>
public sealed record AssignBuyerCommand(IReadOnlyList<CharacterId> Who, string Site) : SimCommand, IPausedCommand;

/// <summary>
/// Clears the player's inspected character, so the next click on a trader is the one picked.
/// </summary>
public sealed record ClearBuyInspectedCommand : SimCommand, IPausedCommand;

/// <summary>
/// Asks the system to publish the settings and shopkeepers of the current world now (also while paused), so a window opened on a freshly loaded
/// world never shows another world's data.
/// </summary>
public sealed record BuyRefreshCommand : SimCommand, IPausedCommand;

/// <summary>
/// Gives the settings text <paramref name="Text"/> (as <see cref="SetBuyItemCommand"/> takes it) to every other player character with the buyer job;
/// each keeps its own chosen trader.
/// </summary>
public sealed record BuyCopySettingsCommand(CharacterId Who, string Text) : SimCommand, IPausedCommand;
