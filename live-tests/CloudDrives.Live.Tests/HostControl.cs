using System.Diagnostics;
using System.IO.Pipes;
using SeafileSync.Tests;

namespace CloudDrives.Tests;

/// <summary>Starts, stops and commands the packaged program that shows the drives.</summary>
/// <param name="person">Whose drives it shows.</param>
internal sealed class HostControl(TestServer person) : IAsyncDisposable
{
    /// <param name="place">Where drives are made that are not there yet, instead of the usual folder.</param>
    public async Task StartAsync(string? place = null)
    {
        await File.WriteAllLinesAsync(TestFolder.SignIn, [person.Address.ToString(), person.User, person.Password, place ?? TestFolder.Drives]);
        Directory.CreateDirectory(TestFolder.Drives);
        string app = Environment.GetEnvironmentVariable("CLOUD_DRIVES_TEST_APP") ?? throw new InvalidOperationException("CLOUD_DRIVES_TEST_APP is not set.");
        Process.Start("explorer.exe", $@"shell:AppsFolder\{app}")!.Dispose();
        await WaitForAsync("UpToDate");
    }

    /// <summary>Has the server answer some requests differently until <see cref="AnswerAsUsualAsync"/>.</summary>
    /// <param name="kind">A status, "slow" or "broken".</param>
    /// <param name="part">Which requests: those with this in their method and address.</param>
    /// <param name="body">What to answer with a status.</param>
    public Task AnswerAsync(string kind, string part, string body = "") => SendAsync($"answer {kind}|{part}|{body}");

    /// <summary>Has the server answer everything itself again, and has the drives look at it now.</summary>
    public async Task AnswerAsUsualAsync()
    {
        await SendAsync("answer");
        await SendAsync("refresh");
    }

    /// <summary>Sends one command and returns the answer. See <see cref="DriveHost"/> for what there is.</summary>
    public async Task<string> SendAsync(string command)
    {
        await using NamedPipeClientStream pipe = new(".", DriveHost.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
        await using StreamWriter writer = new(pipe, leaveOpen: true) { AutoFlush = true };
        using StreamReader reader = new(pipe, leaveOpen: true);
        await writer.WriteLineAsync(command);
        return await reader.ReadLineAsync() ?? string.Empty;
    }

    /// <summary>Waits until the drives have a status.</summary>
    public async Task WaitForAsync(string status) =>
        await Wait.UntilAsync(async () => await SendAsync("status") == status, "the drives are " + status);

    /// <summary>Closes the program and waits until it is gone.</summary>
    public async Task StopAsync()
    {
        await SendAsync("stop");
        await WaitUntilGoneAsync();
    }

    /// <summary>Takes all drives away, as signing out does, and waits until the program is gone.</summary>
    /// <param name="downloaded">What happens to files that were downloaded.</param>
    public async Task LeaveAsync(DownloadedFiles downloaded)
    {
        await SendAsync($"leave {downloaded}");
        await WaitUntilGoneAsync();
    }

    /// <summary>Ends the program in the middle of whatever it is doing, as a crash or a power cut does.</summary>
    public static async Task KillAsync()
    {
        foreach (Process process in FindProcesses())
        {
            process.Kill();
        }

        await WaitUntilGoneAsync();
    }

    private static Task WaitUntilGoneAsync() => Wait.UntilAsync(() => FindProcesses().Length == 0, "the host is closed");

    /// <summary>The packaged half. This program has the same name.</summary>
    private static Process[] FindProcesses() =>
        [.. Process.GetProcessesByName("CloudDrives.Live.Tests").Where(process => process.Id != Environment.ProcessId)];

    public async ValueTask DisposeAsync() => await StopAsync();
}

/// <summary>Waits for things that take a moment.</summary>
internal static class Wait
{
    private const int Usual = 20;

    /// <param name="condition">What to wait for.</param>
    /// <param name="what">The same in words, for when it does not happen.</param>
    /// <param name="seconds">How long to wait at most.</param>
    public static Task UntilAsync(Func<bool> condition, string what, int seconds = Usual) =>
        UntilAsync(() => Task.FromResult(condition()), what, seconds);

    /// <inheritdoc cref="UntilAsync(Func{bool}, string, int)"/>
    public static async Task UntilAsync(Func<Task<bool>> condition, string what, int seconds = Usual)
    {
        Stopwatch waited = Stopwatch.StartNew();

        while (!await condition())
        {
            if (waited.Elapsed.TotalSeconds > seconds)
            {
                throw new TimeoutException("Still waiting until " + what);
            }

            await Task.Delay(100);
        }
    }
}
