namespace SeafileSync.Tests;

/// <summary>Runs named scenarios in order, reports each one, and fails the program if any of them failed.</summary>
public static class Harness
{
    /// <summary>How long one scenario may take. Set TEST_LIMIT_SECONDS for a long search.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(
        int.TryParse(Environment.GetEnvironmentVariable("TEST_LIMIT_SECONDS"), out int seconds) ? seconds : 60);

    public static async Task<int> RunAsync(params (string Name, Func<Task> Body)[] scenarios)
    {
        int failed = 0;

        // TEST_ONLY runs the scenarios with this in their name, to look into some of them. Several parts have a | between.
        if (Environment.GetEnvironmentVariable("TEST_ONLY") is { Length: > 0 } only)
        {
            scenarios = [.. scenarios.Where(scenario => only.Split('|').Any(part => scenario.Name.Contains(part, StringComparison.OrdinalIgnoreCase)))];
            Check(scenarios.Length > 0, $"a scenario with '{only}' in its name");
        }

        // TEST_PART runs every so many of them, such as "1/3", so that several runs side by side are done sooner.
        if (Environment.GetEnvironmentVariable("TEST_PART")?.Split('/') is [string part, string parts])
        {
            scenarios = [.. scenarios.Where((_, index) => index % int.Parse(parts) == int.Parse(part) - 1)];
        }

        foreach ((string name, Func<Task> body) in scenarios)
        {
            try
            {
                await Task.Run(body).WaitAsync(Limit);
                Console.WriteLine("PASS: " + name);
            }
            catch (Exception e)
            {
                failed++;
                Console.WriteLine($"FAIL: {name}\n{e}");
            }
        }

        Console.WriteLine(failed == 0 ? $"All {scenarios.Length} scenarios passed." : $"{failed} of {scenarios.Length} scenarios failed.");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>A scenario with nothing to await.</summary>
    public static Func<Task> Sync(Action body) => () =>
    {
        body();
        return Task.CompletedTask;
    };

    public static void Check(bool condition, string what)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Expected: " + what);
        }
    }

    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{what}: expected\n{expected}\nbut got\n{actual}");
        }
    }

    /// <summary>Compares two lists item by item.</summary>
    public static void Same<T>(IEnumerable<T> expected, IEnumerable<T> actual, string what) =>
        Equal(string.Join("\n", expected), string.Join("\n", actual), what);

    /// <summary>Runs something that has to fail in a particular way, and returns the failure.</summary>
    public static async Task<T> FailsAsync<T>(Func<Task> body, string what)
        where T : Exception
    {
        try
        {
            await body();
        }
        catch (T e)
        {
            return e;
        }

        throw new InvalidOperationException($"Expected {typeof(T).Name}: {what}");
    }
}
