using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NLog;
using SeafileSync.Contents;
using SeafileSync.Http;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.CloudFilters;

namespace CloudDrives;

/// <summary>
/// Connects a registered drive to this program for as long as it runs. Windows then asks it for a folder's contents
/// when one is first opened, for a file's contents when one is read, and for permission to delete or move something.
/// </summary>
/// <remarks>
/// Windows holds the asking program still until it gets an answer, or for 60 seconds. Every question here is therefore
/// answered, also after a mistake of our own, and long downloads report in while they go on.
/// </remarks>
internal sealed class DriveConnection : IDisposable
{
    /// <summary>Well inside the 60 seconds Windows waits, so the asking program gets our reason and not a timeout.</summary>
    private static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(50);

    private static readonly TimeSpan ReportEvery = TimeSpan.FromSeconds(15);

    /// <summary>How soon after trying a deletion Explorer goes through with it. It is much quicker than this.</summary>
    private static readonly TimeSpan TriedLately = TimeSpan.FromSeconds(10);

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly IDriveContents _contents;

    /// <summary>The drive's folder, as the questions name it.</summary>
    private readonly string _folder;
    private readonly DiskRoom _room;

    /// <summary>The questions being answered now, so that Windows can withdraw them.</summary>
    private readonly ConcurrentDictionary<Question, CancellationTokenSource> _open = [];

    /// <summary>The folders whose deletion was tried and taken back, and when.</summary>
    private readonly ConcurrentDictionary<string, long> _triedFolders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ends once the drive knows what is in it. Until then every question that needs that waits.</summary>
    private readonly TaskCompletionSource _isReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private GCHandle _self;
    private CF_CONNECTION_KEY _key;

    private DriveConnection(string folder, IDriveContents contents)
    {
        _contents = contents;
        _folder = PathInQuestions(folder);
        _room = new DiskRoom(folder);
    }

    /// <summary>Raised when the server could not supply something, usually because it cannot be reached.</summary>
    public event Action<Exception>? Failed;

    /// <summary>Whether a file could not be opened because the disk is almost full, and it still is.</summary>
    public bool IsDiskShort => _room.IsShort;

    /// <summary>
    /// Connects a drive. This comes before anything else that is done with its folder: Windows may refuse to list one that
    /// was registered and not connected yet, and goes on refusing until it is.
    /// </summary>
    /// <param name="folder">The registered folder.</param>
    /// <param name="contents">Answers the questions, from <see cref="StartAnswering"/> on.</param>
    public static DriveConnection Open(string folder, IDriveContents contents)
    {
        DriveConnection connection = new(folder, contents);
        connection.Connect(folder);
        return connection;
    }

    /// <summary>Lets the questions be answered that came since the drive was connected, and all later ones.</summary>
    public void StartAnswering() => _isReady.TrySetResult();

    public void Dispose()
    {
        if (!_self.IsAllocated)
        {
            return;
        }

        // Windows calls nothing any more once this returns, and only then may the handle go.
        HRESULT result = PInvoke.CfDisconnectSyncRoot(_key);
        _self.Free();

        if (result.Failed)
        {
            Logger.Warn("Disconnecting a drive failed with 0x{0:X8}", result.Value);
        }

        foreach (CancellationTokenSource question in _open.Values)
        {
            Cancel(question);
        }

        _isReady.TrySetCanceled();
    }

    private unsafe void Connect(string folder)
    {
        _self = GCHandle.Alloc(this);

        ReadOnlySpan<CF_CALLBACK_REGISTRATION> callbacks =
        [
            new() { Type = CF_CALLBACK_TYPE.CF_CALLBACK_TYPE_FETCH_DATA, Callback = &OnFetchData },
            new() { Type = CF_CALLBACK_TYPE.CF_CALLBACK_TYPE_CANCEL_FETCH_DATA, Callback = &OnCancelFetchData },
            new() { Type = CF_CALLBACK_TYPE.CF_CALLBACK_TYPE_FETCH_PLACEHOLDERS, Callback = &OnFetchPlaceholders },
            new() { Type = CF_CALLBACK_TYPE.CF_CALLBACK_TYPE_CANCEL_FETCH_PLACEHOLDERS, Callback = &OnCancelFetchPlaceholders },
            new() { Type = CF_CALLBACK_TYPE.CF_CALLBACK_TYPE_NOTIFY_DELETE, Callback = &OnDelete },
            new() { Type = CF_CALLBACK_TYPE.CF_CALLBACK_TYPE_NOTIFY_RENAME, Callback = &OnRename },
            new() { Type = CF_CALLBACK_TYPE.CF_CALLBACK_TYPE_NONE },
        ];

        CF_CONNECT_FLAGS flags = CF_CONNECT_FLAGS.CF_CONNECT_FLAG_REQUIRE_PROCESS_INFO
            | CF_CONNECT_FLAGS.CF_CONNECT_FLAG_REQUIRE_FULL_FILE_PATH
            // Nothing this program does itself may download a file by accident.
            | CF_CONNECT_FLAGS.CF_CONNECT_FLAG_BLOCK_SELF_IMPLICIT_HYDRATION;

        HRESULT result;

        fixed (CF_CALLBACK_REGISTRATION* table = callbacks)
        fixed (char* path = folder)
        fixed (CF_CONNECTION_KEY* key = &_key)
        {
            result = PInvoke.CfConnectSyncRoot(path, table, (void*)GCHandle.ToIntPtr(_self), flags, key);
        }

        if (result.Failed)
        {
            _self.Free();
            result.ThrowOnFailure();
        }
    }

    // The next six are called by Windows. They copy what they need, because what they are given is gone once they
    // return, and leave the work to another thread. Nothing thrown may leave them.

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe void OnFetchData(CF_CALLBACK_INFO* info, CF_CALLBACK_PARAMETERS* parameters)
    {
        DriveConnection connection = From(info);
        Question question = new(info, parameters->Anonymous.FetchData.RequiredFileOffset, parameters->Anonymous.FetchData.RequiredLength);
        PlaceholderIdentity? identity = IdentityOf(info);
        long fileSize = info->FileSize;
        Logger.Debug("What is in {0}, {1} bytes from {2}? {3} asks", connection.Relative(info->NormalizedPath), question.Length, question.Offset, AskerOf(info));

        _ = Task.Run(() => identity?.FileId is not null
            ? connection.SendFileAsync(question, identity, fileSize)
            : RefuseFileAsync(question));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe void OnCancelFetchData(CF_CALLBACK_INFO* info, CF_CALLBACK_PARAMETERS* parameters)
    {
        long from = parameters->Anonymous.Cancel.Anonymous.FetchData.FileOffset;
        long to = from + parameters->Anonymous.Cancel.Anonymous.FetchData.Length;
        From(info).Withdraw(info->TransferKey, question => question.Offset >= from && question.Offset + question.Length <= to);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe void OnFetchPlaceholders(CF_CALLBACK_INFO* info, CF_CALLBACK_PARAMETERS* parameters)
    {
        DriveConnection connection = From(info);
        Question question = new(info, 0, 0);
        PlaceholderIdentity? identity = IdentityOf(info);
        string? path = connection.Relative(info->NormalizedPath);
        bool own = IsOwn(info);

        if (path is null)
        {
            // An empty answer would show the folder as empty for good.
            Logger.Warn("Windows asked about a folder outside the drive");
            question.LeaveFolder(NTSTATUS.STATUS_CLOUD_FILE_UNSUCCESSFUL);
            return;
        }

        _ = Task.Run(() => connection.SendFolderAsync(question, identity, path, own));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe void OnCancelFetchPlaceholders(CF_CALLBACK_INFO* info, CF_CALLBACK_PARAMETERS* parameters) =>
        From(info).Withdraw(info->TransferKey, _ => true);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe void OnDelete(CF_CALLBACK_INFO* info, CF_CALLBACK_PARAMETERS* parameters)
    {
        DriveConnection connection = From(info);
        Question question = new(info, 0, 0);
        string? path = connection.Relative(info->NormalizedPath);

        if (IsOwn(info))
        {
            question.AnswerDeletion(NTSTATUS.STATUS_SUCCESS);
            return;
        }

        if (path is null)
        {
            Logger.Warn("Windows asked about deleting something outside the drive");
            question.AnswerDeletion(NTSTATUS.STATUS_CLOUD_FILE_ACCESS_DENIED);
            return;
        }

        CF_CALLBACK_DELETE_FLAGS flags = parameters->Anonymous.Delete.Flags;
        bool isFolder = flags.HasFlag(CF_CALLBACK_DELETE_FLAGS.CF_CALLBACK_DELETE_FLAG_IS_DIRECTORY);

        if (flags.HasFlag(CF_CALLBACK_DELETE_FLAGS.CF_CALLBACK_DELETE_FLAG_IS_UNDELETE))
        {
            if (isFolder)
            {
                connection._triedFolders[path] = Environment.TickCount64;
            }

            question.AnswerDeletion(NTSTATUS.STATUS_SUCCESS);
            return;
        }

        // Explorer first tries whether something can be deleted, takes that back, and then either deletes it for good
        // or moves it to the recycle bin. Other programs delete at once.
        bool isMeant = isFolder && connection.WasJustTried(path);
        PlaceholderIdentity? identity = IdentityOf(info);
        Logger.Debug("May {0} be deleted?", path);
        _ = Task.Run(() => connection.AnswerAsync(() => ValueTask.FromResult(connection._contents.MayDelete(identity, path, isMeant)), question.AnswerDeletion));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe void OnRename(CF_CALLBACK_INFO* info, CF_CALLBACK_PARAMETERS* parameters)
    {
        DriveConnection connection = From(info);
        Question question = new(info, 0, 0);
        string? path = connection.Relative(info->NormalizedPath);
        string? target = connection.Relative(parameters->Anonymous.Rename.TargetPath);

        if (IsOwn(info) || path is null)
        {
            // Something moved in from elsewhere has no path in the drive. The folder's own rules decide about it.
            question.AnswerMove(NTSTATUS.STATUS_SUCCESS);
            return;
        }

        connection._triedFolders.TryRemove(path, out _);
        PlaceholderIdentity? identity = IdentityOf(info);
        Logger.Debug("May {0} be moved to {1}?", path, target ?? "a place outside the drive");
        _ = Task.Run(() => connection.AnswerAsync(() => connection._contents.MayMoveAsync(identity, path, target), question.AnswerMove));
    }

    /// <summary>Answers whether something may be deleted or moved. When that cannot be found out, it may not.</summary>
    private async Task AnswerAsync(Func<ValueTask<bool>> mayAsync, Action<NTSTATUS> answer)
    {
        try
        {
            await _isReady.Task.ConfigureAwait(false);
            bool may = await mayAsync().ConfigureAwait(false);
            Logger.Debug("It may: {0}", may);
            answer(may ? NTSTATUS.STATUS_SUCCESS : NTSTATUS.STATUS_CLOUD_FILE_ACCESS_DENIED);
        }
        catch (Exception e)
        {
            Logger.Warn(e, "Deciding about a deletion or move failed, so it was refused");
            answer(StatusFor(e));
            Failed?.Invoke(e);
        }
    }

    /// <summary>Downloads the part of a file that was asked for and passes it on as it arrives.</summary>
    private async Task SendFileAsync(Question question, PlaceholderIdentity identity, long fileSize)
    {
        using CancellationTokenSource stop = Begin(question);
        long done = question.Offset;
        long end = Math.Min(fileSize, question.Offset + question.Length);

        // A slow line can take longer over one part than Windows waits, so tell it now and then that work goes on.
        using Timer report = new(_ => question.ReportProgress(fileSize, Volatile.Read(ref done)), null, ReportEvery, ReportEvery);

        try
        {
            await _isReady.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            _room.Require(end - question.Offset);

            AlignedPieces pieces = new(question.Offset, (position, piece) =>
            {
                stop.Token.ThrowIfCancellationRequested();
                _room.RequireNowAndThen(position, position + piece.Length, end);
                question.SendData(position, piece.Span);
                Volatile.Write(ref done, position + piece.Length);
            });

            await _contents.ReadAsync(
                identity,
                question.Offset,
                question.Length,
                (_, part, _) =>
                {
                    pieces.Write(part.Span);
                    return ValueTask.CompletedTask;
                },
                stop.Token).ConfigureAwait(false);

            pieces.Flush();

            if (pieces.Position < end)
            {
                throw new SeafileException(SeafileError.UnexpectedAnswer, "The file on the server is shorter than it was listed.");
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Nobody is waiting any more, but answer all the same: one that was not withdrawn would hang.
            question.RefuseData(done, NTSTATUS.STATUS_CLOUD_FILE_REQUEST_ABORTED);
        }
        catch (Exception e)
        {
            Logger.Warn(e, "Part of a file could not be supplied");
            question.RefuseData(done, StatusFor(e));
            Failed?.Invoke(e);
        }
        finally
        {
            _open.TryRemove(question, out _);
        }
    }

    private static Task RefuseFileAsync(Question question)
    {
        Logger.Warn("A file was opened that this app did not make");
        question.RefuseData(question.Offset, NTSTATUS.STATUS_CLOUD_FILE_UNSUCCESSFUL);
        return Task.CompletedTask;
    }

    /// <summary>Lists a folder that is being opened for the first time.</summary>
    /// <param name="question">The question.</param>
    /// <param name="folder">What the folder stands for. Null for the drive itself.</param>
    /// <param name="path">Where it is.</param>
    /// <param name="own">
    /// Whether this program opened it. It then gets an empty answer and the folder stays unlisted: waiting for the real
    /// one could mean waiting for itself, as when an update deletes a folder nobody ever opened.
    /// </param>
    private async Task SendFolderAsync(Question question, PlaceholderIdentity? folder, string path, bool own)
    {
        if (own)
        {
            question.LeaveFolder(NTSTATUS.STATUS_SUCCESS);
            return;
        }

        using CancellationTokenSource stop = Begin(question);
        stop.CancelAfter(AnswerLimit);
        Logger.Debug("What is in {0}?", path);

        try
        {
            if (path.Length == 0)
            {
                // The libraries' own folders are made when the list of libraries is known, not when the drive is opened.
                question.CompleteFolder();
                return;
            }

            await _isReady.Task.WaitAsync(stop.Token).ConfigureAwait(false);

            if (folder is null || !await _contents.ListAsync(folder, path, question, stop.Token).ConfigureAwait(false))
            {
                // Deleted on the server since it was shown here. The next update takes it away.
                question.LeaveFolder(NTSTATUS.STATUS_SUCCESS);
            }
        }
        catch (OperationCanceledException e)
        {
            // Windows withdrew the question, or the server took too long. An answer nobody waits for does no harm,
            // while a missing one would leave the program hanging.
            Logger.Info("Listing a folder was given up");
            question.LeaveFolder(StatusFor(e));
        }
        catch (Exception e)
        {
            Logger.Warn(e, "A folder could not be listed");
            question.LeaveFolder(StatusFor(e));
            Failed?.Invoke(e);
        }
        finally
        {
            _open.TryRemove(question, out _);
        }
    }

    private bool WasJustTried(string path) =>
        _triedFolders.TryRemove(path, out long when) && Environment.TickCount64 - when < TriedLately.TotalMilliseconds;

    /// <summary>Remembers a question as open, so that it can be withdrawn.</summary>
    private CancellationTokenSource Begin(Question question)
    {
        CancellationTokenSource stop = new();
        _open[question] = stop;
        return stop;
    }

    private void Withdraw(long transfer, Func<Question, bool> isMeant)
    {
        foreach ((Question question, CancellationTokenSource stop) in _open)
        {
            if (question.Transfer == transfer && isMeant(question))
            {
                Cancel(stop);
            }
        }
    }

    private static void Cancel(CancellationTokenSource question)
    {
        try
        {
            question.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Answered at the same moment.
        }
    }

    /// <summary>The reason a program is given for not getting what it asked for.</summary>
    private static NTSTATUS StatusFor(Exception e) => e switch
    {
        SeafileException { IsTemporary: true } => NTSTATUS.STATUS_CLOUD_FILE_NETWORK_UNAVAILABLE,
        DiskRoomException => NTSTATUS.STATUS_CLOUD_FILE_INSUFFICIENT_RESOURCES,
        OperationCanceledException => NTSTATUS.STATUS_CLOUD_FILE_NETWORK_UNAVAILABLE,
        SeafileException { Error: SeafileError.FileLocked or SeafileError.FolderReadOnly } => NTSTATUS.STATUS_CLOUD_FILE_ACCESS_DENIED,
        SeafileException { Error: SeafileError.SignInRejected or SeafileError.PermissionDenied } => NTSTATUS.STATUS_CLOUD_FILE_AUTHENTICATION_FAILED,
        _ => NTSTATUS.STATUS_CLOUD_FILE_UNSUCCESSFUL,
    };

    private static unsafe DriveConnection From(CF_CALLBACK_INFO* info) => (DriveConnection)GCHandle.FromIntPtr((nint)info->CallbackContext).Target!;

    private static unsafe PlaceholderIdentity? IdentityOf(CF_CALLBACK_INFO* info)
    {
        ReadOnlySpan<byte> bytes = new(info->FileIdentity, (int)Math.Min(info->FileIdentityLength, int.MaxValue));
        return PlaceholderIdentity.TryRead(bytes, out PlaceholderIdentity? identity) ? identity : null;
    }

    /// <summary>
    /// The name of the program that wants something. A backup or photo program that reads everything downloads everything, and
    /// the log is where that shows.
    /// </summary>
    private static unsafe string AskerOf(CF_CALLBACK_INFO* info) =>
        info->ProcessInfo is null ? "Something" : Path.GetFileName(info->ProcessInfo->ImagePath.ToString()) is { Length: > 0 } name ? name : "Something";

    private static unsafe bool IsOwn(CF_CALLBACK_INFO* info) => info->ProcessInfo is not null && info->ProcessInfo->ProcessId == Environment.ProcessId;

    /// <summary>
    /// Turns a path from Windows, which starts at the root of the disk, into one that starts at the drive. Null when it
    /// lies outside the drive.
    /// </summary>
    private unsafe string? Relative(PCWSTR path)
    {
        string full = WithoutDriveLetter(path.ToString());

        if (!full.StartsWith(_folder, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string rest = full[_folder.Length..];
        return rest.Length == 0 ? rest : rest[0] == '\\' ? rest[1..] : null;
    }

    /// <summary>
    /// The path by which Windows' questions name a drive. They follow no links, so a drive that is kept behind one has
    /// another path there. Only the folder around the drive is asked: its own must not be opened before it is connected.
    /// </summary>
    private static string PathInQuestions(string folder) =>
        Path.GetDirectoryName(folder) is { } around && WindowsDisk.PathOnDisk(around) is { } real
            ? $@"{real.TrimEnd('\\')}\{Path.GetFileName(folder)}"
            : WithoutDriveLetter(folder);

    private static string WithoutDriveLetter(string path)
    {
        string plain = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
        return (plain.Length > 1 && plain[1] == ':' ? plain[2..] : plain).TrimEnd('\\');
    }
}
