using WinUIAppKit.Pages;
using WinUIAppKit.Updates;

namespace DrivesForSeafile.Classes;

/// <summary>
/// What the kit's shared About page shows (UI-5, BRAND-8), and the one place the product's name, repository and privacy
/// policy are written (BRAND-5).
/// </summary>
internal static class AboutContent
{
    /// <summary>The working name. The final one is chosen when it is reserved in the Store (BRAND-1).</summary>
    public const string ProductName = "Drives for Seafile";

    public const string RepoOwner = "Dynamic-Solutions-Canada";

    public const string RepoName = "drives-for-seafile";

    /// <summary>Published together with the first release (DOCS-8).</summary>
    public static readonly Uri PrivacyPolicy = new("https://www.dynamic-solutions.ca/privacy/drives-for-seafile");

    /// <summary>"Check for updates" (DIST-6). It only checks when asked.</summary>
    public static UpdateService Updates { get; } = new(RepoOwner, RepoName);

    /// <summary>Builds the page's content.</summary>
    public static AboutInfo Create()
    {
        (Uri source, Uri support, Uri license) = AboutInfo.GitHubLinks(RepoOwner, RepoName);

        return new AboutInfo
        {
            ProductName = ProductName,
            DescriptionKey = "AppDescription",
            IconPngPath = App.IconPngPath,
            PrivacyPolicy = PrivacyPolicy,
            Updates = Updates,
            SourceCode = source,
            Support = support,
            License = license,
            ThirdPartyNotices = AboutInfo.BundledThirdPartyNotices,
        };
    }
}
