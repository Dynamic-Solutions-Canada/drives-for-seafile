using WinUIAppKit.Localization;

namespace DrivesForSeafile.Classes;

/// <summary>
/// The interface languages. Only English until the wording settles; the family's other languages are added before the
/// first release, here, in <c>Localization/Catalogs</c> and in the package manifest.
/// </summary>
public static class AppLanguages
{
    /// <summary>The supported set, in picker order.</summary>
    public static SupportedLanguages Supported { get; } = new("en-US",
    [
        ("en-US", "en-US", "English (United States)"),
    ]);
}
