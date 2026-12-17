using Meitou.Data.Gameplay.Ai;

namespace TradeJobs;

/// <summary>
/// The seller job's identity. The number is a placeholder inside a block of 100 that no other mod may claim.
/// </summary>
public static class SellJob
{
    /// <summary>
    /// The job's task type number.
    /// </summary>
    public const int Number = 5200;

    /// <summary>
    /// The job's task type.
    /// </summary>
    public static readonly TaskType Type = (TaskType)Number;

    /// <summary>
    /// The job's name in the jobs panel and on buttons.
    /// </summary>
    public const string Name = "Seller";
}
