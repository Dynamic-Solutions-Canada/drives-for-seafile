using System.IO.Pipes;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using CloudDrives.Explorer;
using NLog;
using NLog.Config;
using NLog.Targets;
using SeafileSync.Drives;
using SeafileSync.Folders;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Sync;
using SeafileSync.Web;

namespace CloudDrives.Tests;

/// <summary>Stands in for the app: shows the drives, and does what the checking program tells it over a pipe.</summary>
internal static class DriveHost
{
    public const string PipeName = "cloud-drives-test";

    /// <summary>The text of the entry in the menu that has the commands under it.</summary>
    public const string MenuTitle = "Test drives";

    /// <summary>The icon of that entry.</summary>
    public const string MenuIcon = @"C:\Windows\System32\imageres.dll,-33";

    /// <summary>The icon of the drives.</summary>
    public const string DriveIcon = @"%SystemRoot%\system32\imageres.dll,-1043";

    /// <summary>What the test's package manifest calls that entry, and the maker of pictures.</summary>
    public static readonly Guid MenuId = new("D26A81F5-0C4E-4973-BE58-39F7A1C0D4E6");
    public static readonly Guid ThumbnailsId = new("7C2B95D8-31E6-4FA0-8D47-B0A9E5C6F214");

    /// <summary>The command that locks files, and one about a single item.</summary>
    public static readonly Guid LockCommandId = new("4E0F6A57-0B7D-4C39-9D0E-6F5A2B8C1D73");
    public static readonly Guid ShareCommandId = new("A95D0C3E-62F7-4B18-B3D4-1E8F70C9A256");

    /// <summary>What the command about a single item was last chosen for.</summary>
    private static volatile string _chosen = string.Empty;

    private static volatile HashSet<string> _on = [DriveLayout.MainKey];

    private static volatile IReadOnlyList<FolderPair> _pairs = [];

    /// <summary>Whether the drives are to believe that the connection is metered.</summary>
    private static volatile bool _isMetered;

    public static async Task<int> RunAsync()
    {
        StartLog();

        try
        {
            string[] signIn = await File.ReadAllLinesAsync(TestFolder.SignIn);

            if (File.Exists(TestFolder.TurnedOn))
            {
                _on = [.. (await File.ReadAllTextAsync(TestFolder.TurnedOn)).Split(',')];
            }

            if (File.Exists(TestFolder.Pairs))
            {
                _pairs = [.. (await File.ReadAllLinesAsync(TestFolder.Pairs)).Select(line => line.Split('|')).Select(parts => new FolderPair(parts[0], parts[1], parts[2], parts[3], parts[4]) { UsualFolder = parts[5].Length > 0 ? parts[5] : null })];
            }

            using NetworkSwitch network = new();
            using SeafileHttp http = new(new Uri(signIn[0]), new ProductInfoHeaderValue("cloud-drives-test", "1.0"), network);
            Device device = new("0123456789abcdef0123456789abcdef01234567", "Test VM", "1.0.0");
            string token = await new AccountClient(http).SignInAsync(signIn[1], signIn[2], null, device);
            AccountClient account = new(http, token);

            using StateDatabase state = StateDatabase.Open(TestFolder.State);
            AccountDrivesOptions options = new()
            {
                AccountId = "test",
                ParentFolder = signIn[3],
                Icon = DriveIcon,
                Device = device,
                AccountName = (await account.GetAccountAsync()).Id,
                LabelOf = drive => DriveLabels.For(drive),
                SharedFolders = () => new SharedFolderNames("Shared with me", "Everyone"),
                IsOn = drive => _on.Contains(drive.Key),
                Folders = () => _pairs,
                BelieveGoneAfter = TimeSpan.FromSeconds(3),
                IsMetered = () => _isMetered,
            };

            DownloadedFiles? downloaded;

            await using (AccountDrives drives = new(http, account, state, options))
            {
                MenuGroup menu = new(
                    MenuId,
                    MenuTitle,
                    MenuIcon,
                    [
                        LockCommand.Create(LockCommandId, () => [drives], offer => offer.ToString(), (_, _) => { }),
                        ItemCommand.Create(ShareCommandId, () => [drives], () => "Share", _ => true, (_, item) => _chosen = $"{item.LibraryId} '{item.Path}' {item.Name} {item.IsFolder} {item.IsOnServer}"),
                    ]);
                using ExplorerParts parts = new(menu, ThumbnailsId, new ThumbnailSource(() => [(drives, new ItemClient(http, token))]));
                drives.Start();
                downloaded = await ObeyAsync(drives, network);
            }

            if (downloaded is { } choice)
            {
                AccountDrives.RemoveAll(options.AccountId, state, choice);
            }

            return 0;
        }
        catch (Exception e)
        {
            LogManager.GetCurrentClassLogger().Fatal(e, "The host stopped");
            return 1;
        }
        finally
        {
            LogManager.Shutdown();
        }
    }

    /// <summary>Answers one command per connection until told to stop.</summary>
    /// <returns>Null when only the program is to end. Otherwise all drives go, and this tells what happens to downloaded files.</returns>
    private static async Task<DownloadedFiles?> ObeyAsync(AccountDrives drives, NetworkSwitch network)
    {
        while (true)
        {
            await using NamedPipeServerStream pipe = new(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            await pipe.WaitForConnectionAsync();
            using StreamReader reader = new(pipe, leaveOpen: true);
            await using StreamWriter writer = new(pipe, leaveOpen: true);
            string[] command = (await reader.ReadLineAsync() ?? string.Empty).Split(' ', 2);
            string answer = "ok";

            switch (command[0])
            {
                case "on":
                    _on = [.. command[1].Split(',')];
                    await File.WriteAllTextAsync(TestFolder.TurnedOn, command[1]);
                    drives.Refresh();
                    break;
                case "refresh":
                    drives.Refresh();
                    break;
                case "cut":
                    network.IsCut = true;
                    break;
                case "restore":
                    network.IsCut = false;
                    drives.Refresh();
                    break;
                case "answer":
                    network.Answers = command.Length < 2 ? [] : [.. network.Answers, StandIn.Parse(command[1])];
                    break;
                case "status":
                    answer = drives.Status.ToString();
                    break;
                case "look":
                    ChosenFolder chosen = Look(command[1], drives);
                    answer = $"{chosen.Problem} {chosen.Folder}";
                    break;
                case "pair":
                    // Name, folder, library and place in it. Done as asked, whatever is wrong with the folder.
                    string[] pair = command[1].Split('|');
                    ChosenFolder folder = Look(pair[1], drives);
                    string identity = folder.Identity.Length > 0 ? folder.Identity : new WindowsDisk().IdentityOf(folder.Folder)!;
                    await SetPairsAsync([.. _pairs, new FolderPair(pair[0], folder.Folder, identity, pair[2], pair[3]) { UsualFolder = folder.UsualFolder }], drives);
                    answer = folder.Problem.ToString();
                    break;
                case "unpair":
                    await SetPairsAsync([.. _pairs.Where(kept => kept.Id != command[1])], drives);
                    break;
                case "folder":
                    answer = Describe(drives.Libraries.FirstOrDefault(library => library.DriveKey == KeyOf(command[1])));
                    break;
                case "item":
                    answer = drives.FindItem(command[1]) is { } item ? $"{item.LibraryId} '{item.Path}' {item.IsFolder} {item.IsOnServer}" : "(none)";
                    break;
                case "allow-removals":
                    drives.AllowRemovals(KeyOf(command[1]));
                    break;
                case "keep-removed":
                    await drives.KeepRemovedAsync(KeyOf(command[1]));
                    break;
                case "library":
                    // By the name of its folder, whatever folders that is in.
                    answer = Describe(drives.Libraries.FirstOrDefault(library => library.Name.Split('/')[^1] == command[1]));
                    break;
                case "transfers":
                    answer = $"{drives.Transfers.Uploads} up, {drives.Transfers.Downloads} down";
                    break;
                case "left":
                    answer = drives.FindLeftFolder(command[1]) ?? string.Empty;
                    break;
                case "short":
                    answer = drives.IsDiskShort.ToString();
                    break;
                case "left-over":
                    answer = string.Join('|', drives.FindLeftOverFolders());
                    break;
                case "obstacle":
                    answer = drives.FindObstacle(command[1])?.Folder ?? string.Empty;
                    break;
                case "pause":
                    drives.PauseUntil(DateTimeOffset.UtcNow.AddSeconds(int.Parse(command[1], System.Globalization.CultureInfo.InvariantCulture)));
                    break;
                case "resume":
                    drives.PauseUntil(null);
                    break;
                case "metered":
                    _isMetered = command[1] == "on";
                    drives.Refresh();
                    break;
                case "prefer":
                    // Any of these words. What is not named is off, as it is at first.
                    string[] wanted = command.Length < 2 ? [] : command[1].Split(' ');
                    drives.Preferences = new SyncPreferences(new SyncChoices(wanted.Contains("temporary"), wanted.Contains("shortcuts")), wanted.Contains("metered"));
                    break;
                case "other":
                    answer = Look(command[1], drives).OtherProgram ?? "(none)";
                    break;
                case "unsent":
                    answer = string.Join('|', (await drives.FindUnsentAsync()).Select(file => $"{file.Place} {file.Item.Change} {file.Item.Reason}"));
                    break;
                case "chosen":
                    answer = _chosen;
                    break;
                case "bitmaps":
                    answer = GetGuiResources(System.Diagnostics.Process.GetCurrentProcess().Handle, 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case "leave":
                    await drives.FinishAsync();
                    return Enum.Parse<DownloadedFiles>(command[1]);
                case "allow":
                    drives.AllowDeletions(PlaceOf(command[1]).Key, PlaceOf(command[1]).Library);
                    break;
                case "undo":
                    await drives.UndoDeletionsAsync(PlaceOf(command[1]).Key, PlaceOf(command[1]).Library);
                    break;
            }

            await writer.WriteLineAsync(answer);
            await writer.FlushAsync();

            if (command[0] == "stop")
            {
                return null;
            }
        }
    }

    /// <summary>What the drives remember the folder by that has this name in the test.</summary>
    private static string KeyOf(string name) => _pairs.FirstOrDefault(pair => pair.Id == name)?.StateKey ?? string.Empty;

    /// <summary>A library in the main drive, or a synced folder's key and library with "|" between them.</summary>
    private static (string Key, string Library) PlaceOf(string text) =>
        text.Split('|') is [string key, string library] ? (key, library) : (DriveLayout.MainKey, text);

    private static ChosenFolder Look(string folder, AccountDrives drives) =>
        FolderPlace.Look(folder, [.. _pairs.Select(pair => pair.Folder)], [.. drives.Folders]);

    private static async Task SetPairsAsync(IReadOnlyList<FolderPair> pairs, AccountDrives drives)
    {
        _pairs = pairs;
        await File.WriteAllLinesAsync(TestFolder.Pairs, pairs.Select(pair => string.Join('|', pair.Id, pair.Folder, pair.Identity, pair.LibraryId, pair.CloudPath, pair.UsualFolder)));
        drives.Refresh();
    }

    /// <summary>What the app would show about a library, in one line. "fine" when that is nothing.</summary>
    private static string Describe(LibraryState? library) => library is null
        ? "fine"
        : $"syncing={library.IsSyncing} waiting={library.Waiting} held={library.HoldsDeletions} trouble={library.Trouble}{(library.HoldsRemovals ? " removals=True" : string.Empty)}{(library.IsReadOnly ? " read-only=True" : string.Empty)}";

    private static void StartLog()
    {
        LoggingConfiguration configuration = new();
        configuration.AddRule(LogLevel.Debug, LogLevel.Fatal, new FileTarget("file")
        {
            FileName = TestFolder.Log,
            Layout = "${time} ${level} ${logger:shortName=true} ${message} ${exception:format=tostring}",
        });
        LogManager.Configuration = configuration;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetGuiResources(nint process, uint kind);

    /// <summary>Lets the test pull the network cable, or have the server answer something else.</summary>
    private sealed class NetworkSwitch() : DelegatingHandler(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        public volatile bool IsCut;

        public volatile IReadOnlyList<StandIn> Answers = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (IsCut)
            {
                throw new HttpRequestException("The test cut the connection.");
            }

            string asked = $"{request.Method} {request.RequestUri!.PathAndQuery}";

            foreach (StandIn answer in Answers.Where(answer => asked.Contains(answer.Part, StringComparison.Ordinal)))
            {
                if (await answer.GiveAsync(cancellationToken) is { } given)
                {
                    return given;
                }
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>What to do about some requests instead of just asking the server.</summary>
    /// <param name="Kind">
    /// A status to answer with, "slow" to wait half a second before asking the server, or "broken" to fail in a way that
    /// nobody expects.
    /// </param>
    /// <param name="Part">Which requests: those with this in their method and address.</param>
    /// <param name="Body">What to answer with a status.</param>
    private sealed record StandIn(string Kind, string Part, string Body)
    {
        /// <summary>Reads the three from a command, with "|" between them.</summary>
        public static StandIn Parse(string text)
        {
            string[] parts = text.Split('|', 3);
            return new StandIn(parts[0], parts[1], parts.Length > 2 ? parts[2] : string.Empty);
        }

        /// <returns>The answer, or null when the server is to give it.</returns>
        public async Task<HttpResponseMessage?> GiveAsync(CancellationToken cancellation)
        {
            switch (Kind)
            {
                case "slow":
                    await Task.Delay(TimeSpan.FromSeconds(0.5), cancellation);
                    return null;
                case "broken":
                    throw new InvalidOperationException("The test has the app fail in a way that nobody expects.");
                default:
                    return new HttpResponseMessage((System.Net.HttpStatusCode)int.Parse(Kind, System.Globalization.CultureInfo.InvariantCulture))
                    {
                        Content = new StringContent(Body, System.Text.Encoding.UTF8, "application/json"),
                    };
            }
        }
    }
}
