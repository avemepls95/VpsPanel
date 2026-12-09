namespace VpsPanel;

/// <summary>
/// Restart, stop or start of a container, a compose project or a systemd service.
/// </summary>
internal enum UnitAction
{
    Restart,
    Stop,
    Start
}

internal static class UnitActions
{
    /// <summary>
    /// Route constraint for the action segment of the URL.
    /// </summary>
    public const string RouteConstraint = "regex(^(restart|stop|start)$)";

    public static UnitAction Parse(string action) => Enum.Parse<UnitAction>(action, ignoreCase: true);

    public static string Command(this UnitAction action) => action.ToString().ToLowerInvariant();
}