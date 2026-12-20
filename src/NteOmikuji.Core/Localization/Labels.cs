using NteOmikuji.Core.Analysis;

namespace NteOmikuji.Core.Localization;

/// <summary>Names for the app's fixed concepts in the interface language, kept in one place so every page agrees.</summary>
public static class Labels
{
    private static UiText L => UiText.Current;

    public static string Pool(HistoryKind kind) => kind switch
    {
        HistoryKind.LimitedCharacter => L["pool.limited"],
        HistoryKind.Permanent => L["pool.permanent"],
        HistoryKind.ArcMiracleBox => L["pool.arc"],
        HistoryKind.MysteryBox => L["pool.mysteryBox"],
        _ => kind.ToString(),
    };

    /// <summary>What a pool counts as its top reward: an S Arc for the Arc pool, plain S for the boards.</summary>
    public static string TopRank(HistoryKind kind) => kind == HistoryKind.ArcMiracleBox ? L["label.sArc"] : "S";

    public static string Limited => L["label.limited"];

    public static string Tier(LuckTier tier) => tier switch
    {
        LuckTier.VeryUnlucky => L["luck.veryUnlucky"],
        LuckTier.Unlucky => L["luck.unlucky"],
        LuckTier.SlightlyUnlucky => L["luck.slightlyUnlucky"],
        LuckTier.SlightlyLucky => L["luck.slightlyLucky"],
        LuckTier.Lucky => L["luck.lucky"],
        LuckTier.VeryLucky => L["luck.veryLucky"],
        _ => L["luck.normal"],
    };

    public static string TierRange(LuckTier tier) => tier switch
    {
        LuckTier.VeryUnlucky => L["luck.rangeVeryUnlucky"],
        LuckTier.Unlucky => L["luck.rangeUnlucky"],
        LuckTier.SlightlyUnlucky => L["luck.rangeSlightlyUnlucky"],
        LuckTier.SlightlyLucky => L["luck.rangeSlightlyLucky"],
        LuckTier.Lucky => L["luck.rangeLucky"],
        LuckTier.VeryLucky => L["luck.rangeVeryLucky"],
        _ => L["luck.rangeNormal"],
    };

    public static string Focus(RewardFocus focus) => focus switch
    {
        RewardFocus.SCharacter => L["focus.sCharacter"],
        RewardFocus.SArc => L["focus.sArc"],
        RewardFocus.SLimitedCharacter => L["focus.sLimitedCharacter"],
        RewardFocus.SLimitedArc => L["focus.sLimitedArc"],
        RewardFocus.Outfit => L["focus.outfit"],
        RewardFocus.VehicleSkin => L["focus.vehicleSkin"],
        RewardFocus.Glider => L["focus.glider"],
        _ => L["focus.none"],
    };

    /// <summary>A list in the interface language's style, such as 「甲、乙」 or "a, b".</summary>
    public static string List(IEnumerable<string> items) => string.Join(L["common.listSeparator"], items);
}
