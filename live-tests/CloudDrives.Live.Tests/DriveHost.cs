using System.IO.Pipes;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using CloudDrives.Explorer;
using NLog;
using NLog.Config;
using NLog.Targets;
using SeafileSync.Drives;
using SeafileSync.Http;
using SeafileSync.Local;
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

    /// <summary>What the test's package manifest calls that entry, and the maker of pictures.</summary>
    public static readonly Guid MenuId = new("D26A81F5-0C4E-4973-BE58-39F7A1C0D4E6");
    public static readonly Guid ThumbnailsId = new("7C2B95D8-31E6-4FA0-8D47-B0A9E5C6F214");

    /// <summary>What the command about a single item was last chosen for.</summary>
    /// <summary>The command that locks files, and one about a single item.</summary>
    public static readonly Guid LockCommandId = new("4E0F6A57-0B7D-4C39-9D0E-6F5A2B8C1D73");
    public static readonly Guid ShareCommandId = new("A95D0C3E-62F7-4B18-B3D4-1E8F70C9A256");

    private static volatile string _chosen = string.Empty;

    private static volatile HashSet<string> _on = [DriveLayout.MainKey];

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
                Icon = @"%SystemRoot%\system32\imageres.dll,-1043",
                Device = device,
                AccountName = (await account.GetAccountAsync()).Id,
                LabelOf = drive => DriveLabels.For(drive, "Shared with me", "Shared with all"),
                IsOn = drive => _on.Contains(drive.Key),
                BelieveGoneAfter = TimeSpan.FromSeconds(3),
            };

            bool? keepDownloaded;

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
                keepDownloaded = await ObeyAsync(drives, network);
            }

            if (keepDownloaded is { } keep)
            {
                AccountDrives.RemoveAll(options.AccountId, state, keep);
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
    /// <returns>Null when only the program is to end. Otherwise all drives go, and this tells whether downloaded files stay.</returns>
    private static async Task<bool?> ObeyAsync(AccountDrives drives, NetworkSwitch network)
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
                case "library":
                    answer = Describe(drives.Libraries.FirstOrDefault(library => library.Name == command[1]));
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
                    return command[1] == "keep";
                case "allow":
                    drives.AllowDeletions(DriveLayout.MainKey, command[1]);
                    break;
                case "undo":
                    await drives.UndoDeletionsAsync(DriveLayout.MainKey, command[1]);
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

    /// <summary>What the app would show about a library, in one line. "fine" when that is nothing.</summary>
    private static string Describe(LibraryState? library) => library is null
        ? "fine"
        : $"syncing={library.IsSyncing} waiting={library.Waiting} held={library.HoldsDeletions} trouble={library.Trouble}";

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
