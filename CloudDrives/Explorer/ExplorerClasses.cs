using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using NLog;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;

namespace CloudDrives.Explorer;

/// <summary>
/// Offers objects of this program to Explorer, until this is disposed of. They run in this program, never inside Explorer,
/// so a fault in them cannot take Explorer down.
/// </summary>
/// <remarks>
/// The package manifest names each class and this program, and Windows starts the program when one is needed and it is not
/// running. See <see cref="ExplorerParts.AnswerForClosedApp"/> for that.
/// </remarks>
internal sealed unsafe class ExplorerClasses : IDisposable
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly List<uint> _registered = [];

    /// <param name="classes">For each class ID in the package manifest, what makes an object of it.</param>
    public ExplorerClasses(IReadOnlyDictionary<Guid, Func<object>> classes)
    {
        // On a thread of the pool, so that Explorer's questions arrive on such threads too and not on the interface's.
        Task.Run(() =>
        {
            foreach ((Guid classId, Func<object> make) in classes)
            {
                Register(classId, make);
            }
        }).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        foreach (uint registered in _registered)
        {
            PInvoke.CoRevokeClassObject(registered);
        }

        _registered.Clear();
    }

    private void Register(Guid classId, Func<object> make)
    {
        StrategyBasedComWrappers wrappers = new();
        nint factory = wrappers.GetOrCreateComInterfaceForObject(new ClassFactory(make, wrappers), CreateComInterfaceFlags.None);

        try
        {
            uint registered;
            PInvoke.CoRegisterClassObject(&classId, (IUnknown*)factory, CLSCTX.CLSCTX_LOCAL_SERVER, REGCLS.REGCLS_MULTIPLEUSE, &registered).ThrowOnFailure();
            _registered.Add(registered);
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException)
        {
            // Everything else works without it.
            Logger.Warn(e, "Something could not be offered to Explorer");
        }
        finally
        {
            Marshal.Release(factory);
        }
    }
}

/// <summary>Hands Windows the objects of one class.</summary>
[GeneratedComClass]
internal sealed partial class ClassFactory(Func<object> make, StrategyBasedComWrappers wrappers) : IClassFactory
{
    /// <summary>Windows' CLASS_E_NOAGGREGATION: the object cannot be made part of another one.</summary>
    private const int NoAggregation = unchecked((int)0x80040110);

    public int CreateInstance(nint outer, in Guid interfaceId, out nint instance)
    {
        instance = 0;

        if (outer != 0)
        {
            return NoAggregation;
        }

        nint made = wrappers.GetOrCreateComInterfaceForObject(make(), CreateComInterfaceFlags.None);

        try
        {
            return Marshal.QueryInterface(made, interfaceId, out instance);
        }
        finally
        {
            Marshal.Release(made);
        }
    }

    public int LockServer(int isLocked) => HRESULT.S_OK;
}
