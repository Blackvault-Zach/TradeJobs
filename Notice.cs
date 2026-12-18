using Meitou.Simulation;

namespace TradeJobs;

/// <summary>
/// The game messages at the top of the screen that sellers and buyers post. They follow the "Buyers and sellers talk" setting, as their speech bubbles do.
/// </summary>
static class Notice
{
    /// <summary>
    /// Posts <paramref name="text"/> as a game message, unless talking is switched off.
    /// </summary>
    public static void Post(World world, string text)
    {
        if (SalesSettings.Current.Chatter) world.Post(text);
    }
}
