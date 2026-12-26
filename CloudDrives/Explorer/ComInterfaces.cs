using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace CloudDrives.Explorer;

/// <summary>Windows' interface for one command in Explorer. See IExplorerCommand in its documentation.</summary>
[GeneratedComInterface]
[Guid("a08ce4d0-fa25-44ab-b57c-c7b1c323e0b9")]
internal partial interface IExplorerCommand
{
    [PreserveSig]
    int GetTitle(nint items, out nint title);

    [PreserveSig]
    int GetIcon(nint items, out nint icon);

    [PreserveSig]
    int GetToolTip(nint items, out nint toolTip);

    [PreserveSig]
    int GetCanonicalName(out Guid name);

    [PreserveSig]
    int GetState(nint items, int mayBeSlow, out uint state);

    [PreserveSig]
    int Invoke(nint items, nint context);

    [PreserveSig]
    int GetFlags(out uint flags);

    [PreserveSig]
    int EnumSubCommands(out nint commands);
}

/// <summary>Windows' interface for going through the commands under another one. See IEnumExplorerCommand in its documentation.</summary>
[GeneratedComInterface]
[Guid("a88826f8-186f-4987-aade-ea0cef8fbfe8")]
internal unsafe partial interface IEnumExplorerCommand
{
    [PreserveSig]
    int Next(uint count, nint* commands, uint* fetched);

    [PreserveSig]
    int Skip(uint count);

    [PreserveSig]
    int Reset();

    [PreserveSig]
    int Clone(out nint copy);
}

/// <summary>Windows' interface for telling an object which file it is about. See IInitializeWithItem in its documentation.</summary>
[GeneratedComInterface]
[Guid("7f73be3f-fb79-493c-a6c7-7ee14e245841")]
internal partial interface IInitializeWithItem
{
    [PreserveSig]
    int Initialize(nint item, uint mode);
}

/// <summary>Windows' interface for a file's picture. See IThumbnailProvider in its documentation.</summary>
[GeneratedComInterface]
[Guid("e357fccd-a995-4576-b01f-234630154e96")]
internal partial interface IThumbnailProvider
{
    [PreserveSig]
    int GetThumbnail(uint size, out nint bitmap, out uint alpha);
}

/// <summary>Windows' interface for making an object of a class. See IClassFactory in its documentation.</summary>
[GeneratedComInterface]
[Guid("00000001-0000-0000-c000-000000000046")]
internal partial interface IClassFactory
{
    [PreserveSig]
    int CreateInstance(nint outer, in Guid interfaceId, out nint instance);

    [PreserveSig]
    int LockServer(int isLocked);
}
