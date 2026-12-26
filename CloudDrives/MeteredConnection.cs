using System.Runtime.InteropServices;
using NLog;
using Windows.Networking.Connectivity;

namespace CloudDrives;

/// <summary>
/// Knows whether using the internet costs by the amount now, as over a phone. Windows knows it of mobile networks, and people
/// can say it of any other in Windows' settings.
/// </summary>
internal sealed class MeteredConnection : IDisposable
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private volatile bool _isMetered;

    public MeteredConnection()
    {
        NetworkInformation.NetworkStatusChanged += OnStatusChanged;
        Look();
    }

    /// <summary>Raised, on any thread, when <see cref="IsMetered"/> changes.</summary>
    public event Action? Changed;

    /// <summary>Whether it was so at the last look. False when Windows does not know.</summary>
    public bool IsMetered => _isMetered;

    /// <summary>Asks Windows again. It says by itself when something changes, but may forget to after the computer slept.</summary>
    public void Look()
    {
        bool isMetered = Ask();

        if (isMetered != _isMetered)
        {
            _isMetered = isMetered;
            Logger.Info("The connection is {0}", isMetered ? "metered" : "not metered");
            Changed?.Invoke();
        }
    }

    public void Dispose() => NetworkInformation.NetworkStatusChanged -= OnStatusChanged;

    private void OnStatusChanged(object sender) => Look();

    private static bool Ask()
    {
        try
        {
            ConnectionCost? cost = NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost();
            return cost is not null
                && (cost.NetworkCostType is NetworkCostType.Fixed or NetworkCostType.Variable || cost.Roaming || cost.OverDataLimit || cost.BackgroundDataUsageRestricted);
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Syncing must not stop because Windows cannot say.
            Logger.Info("Windows could not say what the connection costs: {0}", e.Message);
            return false;
        }
    }
}
