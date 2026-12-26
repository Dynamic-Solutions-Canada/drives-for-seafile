using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DrivesForSeafile.Controls;

/// <summary>Texts of rows that pages build in code.</summary>
internal static class PageText
{
    /// <summary>The smaller, paler text below a row's name.</summary>
    public static TextBlock Caption(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Opacity = 0.75,
    };
}
