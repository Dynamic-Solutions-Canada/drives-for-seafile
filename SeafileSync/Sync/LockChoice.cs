namespace SeafileSync.Sync;

/// <summary>Decides what a menu offers for several files that are selected together.</summary>
public static class LockChoice
{
    /// <summary>The one thing that can be done with all of them. Nothing when they differ, so that no choice does half of what it says.</summary>
    /// <param name="offers">What can be done with each. Only as many are looked at as it takes.</param>
    public static LockOffer ForAll(IEnumerable<LockOffer> offers)
    {
        LockOffer? common = null;

        foreach (LockOffer offer in offers)
        {
            if (offer == LockOffer.None || (common is { } before && before != offer))
            {
                return LockOffer.None;
            }

            common = offer;
        }

        return common ?? LockOffer.None;
    }
}
