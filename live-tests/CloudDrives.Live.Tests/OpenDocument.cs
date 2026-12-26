namespace CloudDrives.Tests;

/// <summary>A document as Office has it open: with a hidden file beside it, and nobody else may write to either.</summary>
internal sealed class OpenDocument : IDisposable
{
    private readonly string _owner;
    private readonly FileStream _ownerFile;
    private readonly FileStream _document;

    public OpenDocument(string folder, string name)
    {
        _owner = Path.Combine(folder, "~$" + name);
        _ownerFile = new FileStream(_owner, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        _ownerFile.Write("person"u8);
        _ownerFile.Flush();
        File.SetAttributes(_owner, FileAttributes.Hidden);
        _document = new FileStream(Path.Combine(folder, name), FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
    }

    /// <summary>Saves, and keeps the document open.</summary>
    public void Write(string contents)
    {
        _document.SetLength(0);
        _document.Write(System.Text.Encoding.UTF8.GetBytes(contents));
        _document.Flush(true);
    }

    /// <summary>Ends the way a program does that crashes.</summary>
    public void Crash()
    {
        _document.Dispose();
        _ownerFile.Dispose();
    }

    public void Dispose()
    {
        Crash();
        File.Delete(_owner);
    }
}
