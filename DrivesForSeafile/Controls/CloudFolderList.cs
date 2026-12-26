using DrivesForSeafile.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Web;
using WinUIAppKit.Localization;

namespace DrivesForSeafile.Controls;

/// <summary>Chooses a folder in a library: shows the folders in the current one, goes into them and back, and makes new ones.</summary>
internal sealed partial class CloudFolderList : StackPanel
{
    private readonly TextBlock _place = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListView _folders = new() { MaxHeight = 160, MinHeight = 60, SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true };
    private readonly TextBlock _empty = PageText.Caption(string.Empty);
    private readonly Button _up = new();
    private readonly TextBox _name = new() { MaxLength = 200 };
    private readonly Button _newFolder = new();
    private readonly Flyout _naming = new();

    private ItemClient? _items;
    private Library? _library;

    /// <summary>Counts what was asked for, so that a late answer about another folder is not shown.</summary>
    private int _asked;

    public CloudFolderList()
    {
        Spacing = 8;
        _up.Content = UiText.Get("sync-folder.up");
        _up.Click += async (_, _) => await GoAsync(Path.Contains('/') ? Path[..Path.LastIndexOf('/')] : string.Empty);
        _folders.ItemClick += async (_, e) => await GoAsync(Inside((string)e.ClickedItem));

        _name.Header = UiText.Get("sync-folder.new-folder-name");
        Button make = new() { Content = UiText.Get("sync-folder.make") };
        make.Click += async (_, _) => await MakeAsync();
        _naming.Content = new StackPanel { Spacing = 8, Width = 260, Children = { _name, make } };
        _newFolder.Content = UiText.Get("sync-folder.new-folder");
        _newFolder.Flyout = _naming;

        Children.Add(new TextBlock { Text = UiText.Get("sync-folder.place") });
        Children.Add(_place);
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _up, _newFolder } });
        Children.Add(_empty);
        Children.Add(_folders);
    }

    /// <summary>Raised when the server did not do what was asked. Null when it did.</summary>
    public event Action<string?>? Failed;

    /// <summary>The chosen folder, with forward slashes. Empty for the whole library.</summary>
    public string Path { get; private set; } = string.Empty;

    /// <summary>Shows a library from its top.</summary>
    /// <param name="items">Asks the account's server.</param>
    /// <param name="library">The library, or null to show nothing.</param>
    public async Task ShowAsync(ItemClient items, Library? library)
    {
        (_items, _library) = (items, library);
        Path = string.Empty;

        // Until the server answers, nothing of the library before may be left to choose from.
        Show([]);
        _empty.Text = string.Empty;
        Visibility = library is null ? Visibility.Collapsed : Visibility.Visible;
        await GoAsync(string.Empty);
    }

    private string Inside(string name) => Path.Length == 0 ? name : $"{Path}/{name}";

    private async Task GoAsync(string path)
    {
        if (_items is null || _library is null)
        {
            return;
        }

        int asked = ++_asked;

        try
        {
            IReadOnlyList<string> folders = await _items.GetFoldersAsync(_library.Id, path);

            if (asked == _asked)
            {
                Path = path;
                Show(folders);
                Failed?.Invoke(null);
            }
        }
        catch (SeafileException e) when (asked == _asked)
        {
            Fail(e);
        }
        catch (SeafileException)
        {
            // Another folder is shown by now.
        }
    }

    private void Show(IReadOnlyList<string> folders)
    {
        _place.Text = Path.Length == 0 || _library is null ? UiText.Get("sync-folder.whole") : AccountText.CloudPlace(_library.Name, Path);
        _up.IsEnabled = Path.Length > 0;
        _folders.ItemsSource = folders;
        _folders.Visibility = folders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text = folders.Count > 0 ? string.Empty : UiText.Get("sync-folder.no-folders");
        _empty.Visibility = folders.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Makes a folder with the name that was typed, and goes into it.</summary>
    private async Task MakeAsync()
    {
        string name = _name.Text.Trim();

        if (_items is not { } items || _library is not { } library || name.Length == 0)
        {
            return;
        }

        // The person can go to another folder or library while the server is asked, and the new one belongs into this.
        string place = Path;
        string path = Inside(name);
        int asked = _asked;

        _naming.Hide();

        // One that Windows cannot hold could never be here either.
        if (LocalNames.ToFolderName(name) != name)
        {
            Failed?.Invoke(UiText.Get("sync-folder.bad-name"));
            return;
        }

        try
        {
            // The server would choose another name by itself, so it is asked first.
            if (await items.IsTakenAsync(library.Id, place, name))
            {
                Failed?.Invoke(UiText.Get("sync-folder.name-taken"));
                return;
            }

            await items.CreateFolderAsync(library.Id, path);
            _name.Text = string.Empty;

            if (asked == _asked)
            {
                await GoAsync(path);
            }
        }
        catch (SeafileException e)
        {
            Fail(e);
        }
    }

    private void Fail(SeafileException e) => Failed?.Invoke(SyncFolderDialog.Reason(e));
}
