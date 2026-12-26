namespace CloudDrives.Explorer;

/// <summary>The states of a command in Explorer's menu, from Windows' EXPCMDSTATE.</summary>
internal static class CommandState
{
    public const uint Enabled = 0;
    public const uint Disabled = 1;
    public const uint Hidden = 2;
}
