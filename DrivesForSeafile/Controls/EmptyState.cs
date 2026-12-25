using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace DrivesForSeafile.Controls;

/// <summary>What a list shows while there is nothing in it (UI-13): a picture, what is missing, and why or what to do.</summary>
public sealed partial class EmptyState : StackPanel
{
    private readonly FontIcon _icon = new() { FontSize = 32, Opacity = 0.75 };
    private readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.75, MaxWidth = 460 };

    public EmptyState()
    {
        Spacing = 8;
        Padding = new Thickness(0, 24, 0, 24);
        HorizontalAlignment = HorizontalAlignment.Stretch;
        _title.Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
        AutomationProperties.SetAccessibilityView(_icon, AccessibilityView.Raw);
        Children.Add(_icon);
        Children.Add(_title);
        Children.Add(_text);
    }

    /// <summary>The picture, as a character of Windows' icon font.</summary>
    public string Glyph
    {
        get => _icon.Glyph;
        set => _icon.Glyph = value;
    }

    /// <summary>Says what is missing, and why or what to do.</summary>
    public void Say(string title, string text)
    {
        _title.Text = title;
        _text.Text = text;
    }
}
