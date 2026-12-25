using NLog;
using SeafileSync.Local;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.CloudFilters;

namespace CloudDrives;

/// <summary>
/// One thing Windows asked about a drive, by the keys its answer has to carry, with the ways to answer it. Windows
/// holds the asking program still until it gets one.
/// </summary>
/// <param name="Connection">The drive's connection.</param>
/// <param name="Transfer">What the answer is for.</param>
/// <param name="Request">Which of several questions about that it is.</param>
/// <param name="Offset">For a file's contents, where the part starts that is asked for.</param>
/// <param name="Length">How long that part is.</param>
internal readonly record struct Question(long Connection, long Transfer, long Request, long Offset, long Length)
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public unsafe Question(CF_CALLBACK_INFO* info, long offset, long length)
        : this(info->ConnectionKey.Value, info->TransferKey, info->RequestKey, offset, length)
    {
    }

    /// <summary>Hands over part of a file.</summary>
    /// <param name="position">Where in the file it starts. Has to be a multiple of 4 KB.</param>
    /// <param name="data">The part. Its length has to be one too, except at the end of the file.</param>
    public unsafe void SendData(long position, ReadOnlySpan<byte> data)
    {
        fixed (byte* buffer = data)
        {
            CF_OPERATION_PARAMETERS parameters = new() { ParamSize = ParametersSize<CF_OPERATION_PARAMETERS._Anonymous_e__Union._TransferData_e__Struct>() };
            parameters.Anonymous.TransferData.CompletionStatus = NTSTATUS.STATUS_SUCCESS;
            parameters.Anonymous.TransferData.Buffer = buffer;
            parameters.Anonymous.TransferData.Offset = position;
            parameters.Anonymous.TransferData.Length = data.Length;
            Execute(CF_OPERATION_TYPE.CF_OPERATION_TYPE_TRANSFER_DATA, &parameters).ThrowOnFailure();
        }
    }

    /// <summary>Says that the rest of the part that was asked for will not come, and why.</summary>
    public unsafe void RefuseData(long from, NTSTATUS reason)
    {
        CF_OPERATION_PARAMETERS parameters = new() { ParamSize = ParametersSize<CF_OPERATION_PARAMETERS._Anonymous_e__Union._TransferData_e__Struct>() };
        parameters.Anonymous.TransferData.CompletionStatus = reason;
        parameters.Anonymous.TransferData.Offset = from;
        parameters.Anonymous.TransferData.Length = Math.Max(1, Offset + Length - from);
        Execute(CF_OPERATION_TYPE.CF_OPERATION_TYPE_TRANSFER_DATA, &parameters);
    }

    /// <summary>Tells Windows that a long download is still going on, so that it keeps waiting.</summary>
    public void ReportProgress(long total, long done) =>
        PInvoke.CfReportProviderProgress(new CF_CONNECTION_KEY(Connection), Transfer, Math.Max(total, 1), Math.Clamp(done, 0, total));

    /// <summary>Hands over everything a folder holds, so that Windows need not ask again.</summary>
    /// <param name="libraryId">The library the items are from.</param>
    /// <param name="items">The items. Windows takes only one answer, so it has to be all of them.</param>
    /// <returns>What Windows did not make, with its reason for each.</returns>
    /// <remarks>
    /// Making the items in some other way before answering does not work. When a folder is moved out of the drive,
    /// Windows asks for its contents while it keeps everyone else away from it.
    /// </remarks>
    /// <exception cref="OperationCanceledException">Windows no longer wants the answer.</exception>
    public IReadOnlyList<(SyncedItem Item, HRESULT Reason)> CompleteFolder(string libraryId, IReadOnlyList<SyncedItem> items)
    {
        using PlaceholderBatch batch = new(libraryId, items);
        return AnswerFolder(NTSTATUS.STATUS_SUCCESS, batch);
    }

    /// <summary>Says that a folder is empty, or that everything in it is there already.</summary>
    /// <exception cref="OperationCanceledException">Windows no longer wants the answer.</exception>
    public void CompleteFolder() => CompleteFolder(string.Empty, []);

    /// <summary>Says that nothing can be shown now. Windows asks again when the folder is next opened.</summary>
    /// <param name="status">Why, or success for a folder that is to look empty.</param>
    public void LeaveFolder(NTSTATUS status)
    {
        try
        {
            AnswerFolder(status, null);
        }
        catch (Exception e) when (e is OperationCanceledException || PlaceholderFolder.IsExpected(e))
        {
            // Nobody is waiting any more.
        }
    }

    public unsafe void AnswerDeletion(NTSTATUS status)
    {
        CF_OPERATION_PARAMETERS parameters = new() { ParamSize = ParametersSize<CF_OPERATION_PARAMETERS._Anonymous_e__Union._AckDelete_e__Struct>() };
        parameters.Anonymous.AckDelete.CompletionStatus = status;
        Execute(CF_OPERATION_TYPE.CF_OPERATION_TYPE_ACK_DELETE, &parameters);
    }

    public unsafe void AnswerMove(NTSTATUS status)
    {
        CF_OPERATION_PARAMETERS parameters = new() { ParamSize = ParametersSize<CF_OPERATION_PARAMETERS._Anonymous_e__Union._AckRename_e__Struct>() };
        parameters.Anonymous.AckRename.CompletionStatus = status;
        Execute(CF_OPERATION_TYPE.CF_OPERATION_TYPE_ACK_RENAME, &parameters);
    }

    /// <summary>Answers a question about a folder.</summary>
    /// <param name="status">Whether that worked.</param>
    /// <param name="contents">Everything in the folder, or null when that is not known.</param>
    /// <returns>What Windows did not make, with its reason for each.</returns>
    private unsafe IReadOnlyList<(SyncedItem Item, HRESULT Reason)> AnswerFolder(NTSTATUS status, PlaceholderBatch? contents)
    {
        CF_OPERATION_PARAMETERS parameters = new() { ParamSize = ParametersSize<CF_OPERATION_PARAMETERS._Anonymous_e__Union._TransferPlaceholders_e__Struct>() };
        parameters.Anonymous.TransferPlaceholders.CompletionStatus = status;
        parameters.Anonymous.TransferPlaceholders.Flags = contents is not null
            ? CF_OPERATION_TRANSFER_PLACEHOLDERS_FLAGS.CF_OPERATION_TRANSFER_PLACEHOLDERS_FLAG_DISABLE_ON_DEMAND_POPULATION
            : CF_OPERATION_TRANSFER_PLACEHOLDERS_FLAGS.CF_OPERATION_TRANSFER_PLACEHOLDERS_FLAG_NONE;
        CF_PLACEHOLDER_CREATE_INFO[] infos = contents?.Infos ?? [];
        HRESULT result;

        fixed (CF_PLACEHOLDER_CREATE_INFO* first = infos)
        {
            parameters.Anonymous.TransferPlaceholders.PlaceholderTotalCount = infos.Length;
            parameters.Anonymous.TransferPlaceholders.PlaceholderArray = first;
            parameters.Anonymous.TransferPlaceholders.PlaceholderCount = (uint)infos.Length;
            result = Execute(CF_OPERATION_TYPE.CF_OPERATION_TYPE_TRANSFER_PLACEHOLDERS, &parameters);
        }

        if ((result.Value & 0xFFFF) == (int)WIN32_ERROR.ERROR_CLOUD_FILE_REQUEST_CANCELED)
        {
            throw new OperationCanceledException();
        }

        int processed = (int)parameters.Anonymous.TransferPlaceholders.EntriesProcessed;

        if (contents is null || processed == 0)
        {
            result.ThrowOnFailure();
        }

        return contents?.Refused(processed, result) ?? [];
    }

    private unsafe HRESULT Execute(CF_OPERATION_TYPE type, CF_OPERATION_PARAMETERS* parameters)
    {
        CF_OPERATION_INFO operation = new()
        {
            StructSize = (uint)sizeof(CF_OPERATION_INFO),
            Type = type,
            ConnectionKey = new CF_CONNECTION_KEY(Connection),
            TransferKey = Transfer,
            RequestKey = Request,
        };

        HRESULT result = PInvoke.CfExecute(&operation, parameters);

        if (result.Failed)
        {
            Logger.Info("Windows did not take an answer of type {0}: 0x{1:X8}", type, result.Value);
        }

        return result;
    }

    /// <summary>
    /// The size of the parameters when one kind is filled in. Windows checks it, and it is not the size of the whole
    /// structure, which has room for the largest kind.
    /// </summary>
    private static unsafe uint ParametersSize<T>()
        where T : unmanaged
    {
        CF_OPERATION_PARAMETERS example = default;
        return (uint)((byte*)&example.Anonymous - (byte*)&example) + (uint)sizeof(T);
    }
}
