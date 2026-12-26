using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>What the person chose about syncing, for every account alike.</summary>
/// <param name="Choices">What to send that is left out otherwise.</param>
/// <param name="UsesMeteredConnections">Whether to sync by itself also when the connection to the internet costs by use.</param>
public sealed record SyncPreferences(SyncChoices Choices, bool UsesMeteredConnections);
