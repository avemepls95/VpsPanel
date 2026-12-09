using System.Text;
using VpsPanel.Overview;
using static VpsPanel.Ssh.ShellQuote;

namespace VpsPanel.Projects;

internal static class CommandBuilder
{
    /// <summary>
    /// Builds a command that changes to the folder and runs the script in bash -lc. If the folder change fails, the script is not run.
    /// </summary>
    public static string InFolder(string folder, string script) =>
        $"bash -lc {Q($"cd -- {Q(folder)} || exit 1\n{script}")} 2>&1";

    public static string ComposeUpdate(ComposeProjectView project)
    {
        var args = ComposeArgs(project);
        return $"docker compose {args} pull && docker compose {args} up -d";
    }

    public static string ComposeAction(ComposeProjectView project, UnitAction action) =>
        $"docker compose {ComposeArgs(project)} {action.Command()}";

    public static string ContainerAction(string name, UnitAction action) => $"docker {action.Command()} {Q(name)} 2>&1";

    /// <summary>
    /// Builds a systemctl command that runs only for a service with a regular unit file in /etc/systemd/system.
    /// Services installed by packages, such as systemd-poweroff.service, are refused.
    /// </summary>
    public static string ServiceAction(string unit, UnitAction action) =>
        "bash -c " + Q($"f=/etc/systemd/system/{Q(unit)}; if [ -f \"$f\" ] && [ ! -L \"$f\" ]; "
            + $"then systemctl {action.Command()} -- {Q(unit)} 2>&1; "
            + $"else printf '%s\\n' {Q($"{unit} is not a service from /etc/systemd/system.")}; exit 1; fi");

    private static string ComposeArgs(ComposeProjectView project)
    {
        var args = new StringBuilder($"-p {Q(project.Name)}");
        foreach (var file in project.ConfigFiles)
            args.Append($" -f {Q(file)}");
        if (!string.IsNullOrEmpty(project.EnvironmentFile))
            args.Append($" --env-file {Q(project.EnvironmentFile)}");
        return args.ToString();
    }
}