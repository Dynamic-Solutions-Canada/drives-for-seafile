using SeafileSync.Folders;

namespace SeafileSync.Tests;

/// <summary>The disk of the machine that the tests run on, with what a test needs besides what the app does.</summary>
public interface IMachineDisk : IDisk
{
    /// <summary>The path under which something really is, whatever its capital letters.</summary>
    string Resolve(string path);

    /// <summary>Looks at an item without following a link. Null when there is nothing.</summary>
    /// <param name="real">Where it really is.</param>
    DiskItem? Look(string real);

    /// <summary>Gives a file another name beside the one it has, which is as good as the first.</summary>
    /// <param name="real">Where it really is.</param>
    /// <param name="name">The full path of the other name.</param>
    void LinkAnother(string real, string name);
}
