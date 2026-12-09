using System.Text.RegularExpressions;
using VpsPanel.Projects;
using VpsPanel.Runs;
using VpsPanel.Settings;
using VpsPanel.Ssh;

namespace VpsPanel.Systemd;

/// <summary>
/// Restarts, stops and starts systemd services on a server.
/// </summary>
internal sealed partial class SystemdService(ISettingsStore settings, ISshConnector connector, RunManager runs)
{
    // The panel reaches the server through these services. "systemctl edit --full" puts a copy of the unit file
    // into /etc/systemd/system, so they can be listed.
    private static readonly string[] ConnectionServices = ["ssh.service", "sshd.service", "amazon-ssm-agent.service"];

    public Run Run(string serverId, string unit, UnitAction action)
    {
        if (!UnitName().IsMatch(unit))
            throw new PanelException(400, $"{unit} is not a name of a systemd service.");
        if (unit.StartsWith("snap.", StringComparison.Ordinal))
            throw new PanelException(400, $"{unit} belongs to a snap package. Manage it with snap.");
        if (action == UnitAction.Stop && ConnectionServices.Contains(unit))
            throw new PanelException(400, $"The panel connects to the server through {unit}. Stop it from the server console.");

        var server = settings.Read().GetServer(serverId);
        var key = $"service:{unit}";
        return runs.Start(
            new RunStart(serverId, key, $"{action} · {unit}", server.Name, $"{serverId}:{key}",
                "An action is already running for this service. Wait for it to finish."),
            async run =>
            {
                await using var session = await connector.Connect(server, run.Token);
                return await session.ExecStreaming(CommandBuilder.ServiceAction(unit, action), line =>
                {
                    run.Append(line);
                    return Task.CompletedTask;
                }, run.Token);
            });
    }

    // A template such as worker@.service cannot run without an instance name. A backslash comes from escaped names
    // such as foo\x2dbar.service.
    [GeneratedRegex(@"^[A-Za-z0-9:_.@\\-]*[A-Za-z0-9:_.\\-]\.service\z")]
    private static partial Regex UnitName();
}