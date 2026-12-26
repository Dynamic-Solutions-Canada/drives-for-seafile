using System.Runtime.InteropServices;
using SeafileSync.Sync;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.CloudFilters;
using Windows.Win32.Storage.FileSystem;

namespace CloudDrives;

/// <summary>
/// An item as Windows describes it when a folder is listed. That takes no opening of the item itself, which would be
/// slow for a folder with thousands of them.
/// </summary>
/// <param name="Name">Its name.</param>
/// <param name="Attributes">Its attributes.</param>
/// <param name="Tag">What kind of special item it is, or 0 for an ordinary one.</param>
/// <param name="Size">Its length.</param>
/// <param name="Modified">When it was last changed, in seconds since 1970 (UTC).</param>
internal readonly record struct ListedItem(string Name, FileAttributes Attributes, uint Tag, long Size, long Modified)
{
    public bool IsFolder => Attributes.HasFlag(FileAttributes.Directory);

    /// <inheritdoc cref="ItemKinds.Of"/>
    public LocalKind Kind => ItemKinds.Of(Attributes, Tag);

    public bool IsPlaceholder => State.HasFlag(CF_PLACEHOLDER_STATE.CF_PLACEHOLDER_STATE_PLACEHOLDER);

    /// <summary>Windows' own mark that nobody touched the item since this app last looked after it.</summary>
    public bool IsInSync => State.HasFlag(CF_PLACEHOLDER_STATE.CF_PLACEHOLDER_STATE_IN_SYNC);

    /// <summary>False for a folder that was never listed, and for a file that is not all here.</summary>
    public bool IsFullyHere => !Attributes.HasFlag(Placeholders.NotFullyHere);

    private CF_PLACEHOLDER_STATE State => PInvoke.CfGetPlaceholderStateFromAttributeTag((uint)Attributes, Tag);

    /// <summary>Lists a folder, including hidden and system items.</summary>
    /// <exception cref="IOException">It could not be read to the end.</exception>
    public static unsafe IReadOnlyList<ListedItem> In(string folder)
    {
        List<ListedItem> items = [];
        WIN32_FIND_DATAW data;
        HANDLE search;

        fixed (char* pattern = Placeholders.LongPath(Path.Combine(folder, "*")))
        {
            search = PInvoke.FindFirstFileEx(
                pattern,
                FINDEX_INFO_LEVELS.FindExInfoBasic,
                &data,
                FINDEX_SEARCH_OPS.FindExSearchNameMatch,
                null,
                FIND_FIRST_EX_FLAGS.FIND_FIRST_EX_LARGE_FETCH);
        }

        if ((nint)search.Value == -1)
        {
            throw FileHandles.Failure(Marshal.GetLastPInvokeError());
        }

        try
        {
            do
            {
                ListedItem item = Read(&data);

                if (item.Name is not ("." or ".."))
                {
                    items.Add(item);
                }
            }
            while (PInvoke.FindNextFile(search, &data));

            int error = Marshal.GetLastPInvokeError();

            // Half a folder must never pass for a whole one, or the rest would look deleted.
            return error == (int)WIN32_ERROR.ERROR_NO_MORE_FILES ? items : throw FileHandles.Failure(error);
        }
        finally
        {
            PInvoke.FindClose(search);
        }
    }

    private static unsafe ListedItem Read(WIN32_FIND_DATAW* data)
    {
        FileAttributes attributes = (FileAttributes)data->dwFileAttributes;
        long written = ((long)data->ftLastWriteTime.dwHighDateTime << 32) | (uint)data->ftLastWriteTime.dwLowDateTime;

        return new ListedItem(
            data->cFileName.ToString(),
            attributes,
            // The field means nothing for an ordinary item.
            attributes.HasFlag(FileAttributes.ReparsePoint) ? data->dwReserved0 : 0,
            ((long)data->nFileSizeHigh << 32) | data->nFileSizeLow,
            FileDates.ToSeconds(written));
    }
}
