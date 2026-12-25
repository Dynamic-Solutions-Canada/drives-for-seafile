using System.Runtime.InteropServices;

namespace CloudDrives.Tests;

/// <summary>What Windows lets this program see of placeholders.</summary>
internal static partial class ProgramView
{
    private const sbyte ExposePlaceholders = 2;

    /// <summary>
    /// Asks Windows to show placeholders as what they are, as it does for Explorer. To other programs it shows them as
    /// ordinary files, whose marks cannot be read.
    /// </summary>
    public static void ShowPlaceholders() => SetPlaceholderMode(ExposePlaceholders);

    [LibraryImport("ntdll.dll", EntryPoint = "RtlSetProcessPlaceholderCompatibilityMode")]
    private static partial sbyte SetPlaceholderMode(sbyte mode);
}
