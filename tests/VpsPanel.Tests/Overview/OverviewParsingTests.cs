using VpsPanel.Overview;
using VpsPanel.Settings;
using VpsPanel.Tests.Infrastructure;

namespace VpsPanel.Tests.Overview;

public sealed class OverviewParsingTests
{
    private const string Output = """
        @@hostname
        srv-1
        @@os
        Debian GNU/Linux 13 (trixie)
        @@uptime
        2937600.52
        @@cpus
        2
        @@mem
        941621248 672137216
        @@disk
        38654705664 3865470566
        @@docker
        available
        {"name":"demo-web-1","image":"nginx:alpine","state":"running","status":"Up 2 hours","ports":"0.0.0.0:8080->80/tcp","project":"demo","workingDir":"/srv/demo","configFiles":"/srv/demo/compose.yml,/srv/demo/compose.prod.yml","environmentFile":"/srv/demo/.env.prod"}
        {"name":"demo-worker-1","image":"busybox:1.37","state":"exited","status":"Exited (0) 1 hour ago","ports":"","project":"demo","workingDir":"/srv/demo","configFiles":"/srv/demo/compose.yml,/srv/demo/compose.prod.yml","environmentFile":"/srv/demo/.env.prod"}
        {"name":"vpn","image":"example/vpn:1.0","state":"running","status":"Up 3 days","ports":"0.0.0.0:8443->443/tcp","project":"","workingDir":"","configFiles":"","environmentFile":""}
        @@timers
        [{"next":1791921600000000,"left":1791921600000000,"last":1791835200000000,"passed":3994979133797,"unit":"backup.timer","activates":"backup.service"},{"next":1791903985198982,"left":0,"last":null,"passed":null,"unit":"systemd-tmpfiles-clean.timer","activates":"systemd-tmpfiles-clean.service"}]
        @@timer-files
        backup.timer
        @@results
        Result=exit-code
        Id=backup.service
        @@services
        Id=watcher.service
        Description=P2P watcher (shekels=rubles)
        ActiveState=active
        SubState=running
        Result=success
        ActiveEnterTimestamp=Mon 2026-12-07 11:00:00 UTC
        InactiveEnterTimestamp=Sun 2026-12-06 09:00:00 UTC

        Id=backup.service
        Description=Backup
        ActiveState=inactive
        SubState=dead
        Result=exit-code
        InactiveEnterTimestamp=Mon 2026-12-07 03:00:00 UTC

        Id=agent.service
        Description=Agent
        ActiveState=failed
        SubState=failed
        Result=exit-code
        InactiveEnterTimestamp=
        """;

    [Fact(DisplayName = "Script output => system snapshot")]
    public void Build_Should_ReadSystemSnapshot_When_OutputComplete()
    {
        // Arrange
        var server = TestServers.Create("Main");
        var raw = OverviewOutputParser.Parse(Output);

        // Act
        var overview = OverviewBuilder.Build(server, raw);

        // Assert
        overview.System.Should().Be(new SystemSnapshot("srv-1", "Debian GNU/Linux 13 (trixie)", 2937600.52, 2,
            941621248, 672137216, 38654705664, 3865470566));
    }

    [Fact(DisplayName = "Containers with a project label => compose project with files, env file and counters")]
    public void Build_Should_GroupContainersIntoComposeProject_When_LabelsPresent()
    {
        // Arrange
        var server = TestServers.Create("Main");
        var raw = OverviewOutputParser.Parse(Output);

        // Act
        var overview = OverviewBuilder.Build(server, raw);

        // Assert
        overview.ComposeProjects.Should().BeEquivalentTo(new[]
        {
            new ComposeProjectView("demo", "/srv/demo", ["/srv/demo/compose.yml", "/srv/demo/compose.prod.yml"],
                "/srv/demo/.env.prod", 1, 2, false,
                [
                    new ContainerView("demo-web-1", "nginx:alpine", "running", "Up 2 hours", "0.0.0.0:8080->80/tcp"),
                    new ContainerView("demo-worker-1", "busybox:1.37", "exited", "Exited (0) 1 hour ago", "")
                ],
                [])
        });
    }

    [Fact(DisplayName = "Container without a project label => container without compose")]
    public void Build_Should_ListStandaloneContainer_When_ProjectLabelEmpty()
    {
        // Arrange
        var server = TestServers.Create("Main");
        var raw = OverviewOutputParser.Parse(Output);

        // Act
        var overview = OverviewBuilder.Build(server, raw);

        // Assert
        overview.StandaloneContainers.Should().BeEquivalentTo(new[]
        {
            new ContainerView("vpn", "example/vpn:1.0", "running", "Up 3 days", "0.0.0.0:8443->443/tcp")
        });
    }

    [Fact(DisplayName = "systemd timers => only timers from /etc/systemd/system with the service result")]
    public void Build_Should_KeepOnlyOwnTimers_When_ListContainsSystemTimers()
    {
        // Arrange
        var server = TestServers.Create("Main");
        var raw = OverviewOutputParser.Parse(Output);

        // Act
        var overview = OverviewBuilder.Build(server, raw);

        // Assert
        overview.Timers.Should().BeEquivalentTo(new[]
        {
            new TimerView("backup.timer", "backup.service",
                DateTimeOffset.FromUnixTimeMilliseconds(1791921600000), DateTimeOffset.FromUnixTimeMilliseconds(1791835200000),
                "exit-code")
        });
    }

    [Fact(DisplayName = "systemd services => services without timer targets, time the service entered its state")]
    public void Build_Should_ListServices_When_ServicesSectionPresent()
    {
        // Arrange
        var server = TestServers.Create("Main");
        var raw = OverviewOutputParser.Parse(Output);

        // Act
        var overview = OverviewBuilder.Build(server, raw);

        // Assert
        overview.Services.Should().Equal(
            new ServiceView("agent.service", "Agent", "failed", "failed", "exit-code", null),
            new ServiceView("watcher.service", "P2P watcher (shekels=rubles)", "active", "running", "success",
                new DateTimeOffset(2026, 12, 7, 11, 0, 0, TimeSpan.Zero)));
    }

    [Fact(DisplayName = "Project with its own commands and no containers => stopped project from the settings")]
    public void Build_Should_ShowRememberedProjectAsStopped_When_NoContainers()
    {
        // Arrange
        var server = TestServers.Create("Main");
        var command = new ProjectCommand { Id = "c1", Name = "Restart", Script = "./restart.sh" };
        server.ComposeProjects["landing"] = new ComposeProjectSettings
        {
            WorkingDir = "/srv/landing",
            ConfigFiles = ["/srv/landing/compose.yml"],
            Commands = [command]
        };
        var raw = OverviewOutputParser.Parse(Output);

        // Act
        var overview = OverviewBuilder.Build(server, raw);

        // Assert
        overview.ComposeProjects.Should().ContainEquivalentOf(new ComposeProjectView("landing", "/srv/landing",
            ["/srv/landing/compose.yml"], null, 0, 0, true, [], [new CommandView("c1", "Restart", "./restart.sh")]));
    }

    [Fact(DisplayName = "Docker section is empty => Docker not found, no containers")]
    public void Parse_Should_ReportDockerMissing_When_SectionEmpty()
    {
        // Arrange
        var output = "@@hostname\nsrv-1\n@@docker\n@@timers\n@@timer-files\n@@results\n";

        // Act
        var raw = OverviewOutputParser.Parse(output);

        // Assert
        raw.DockerAvailable.Should().BeFalse();
        raw.Containers.Should().BeEmpty();
    }

    [Fact(DisplayName = "systemctl returned no JSON => no timers, no error")]
    public void Parse_Should_ReturnNoTimers_When_TimersSectionNotJson()
    {
        // Arrange
        var output = "@@timers\nSystem has not been booted with systemd as init system (PID 1).\n@@timer-files\n";

        // Act
        var raw = OverviewOutputParser.Parse(output);

        // Assert
        raw.Timers.Should().BeEmpty();
    }

    [Theory(DisplayName = "Service state => the time from the timestamp systemctl status shows for that state")]
    [InlineData("active", 1)] // ActiveEnterTimestamp
    [InlineData("reloading", 1)] // ActiveEnterTimestamp
    [InlineData("activating", 2)] // InactiveExitTimestamp
    [InlineData("deactivating", 3)] // ActiveExitTimestamp
    [InlineData("inactive", 4)] // InactiveEnterTimestamp
    [InlineData("failed", 4)] // InactiveEnterTimestamp
    public void Build_Should_TakeSinceByState_When_ServiceListed(string state, int hour)
    {
        // Arrange
        var server = TestServers.Create("Main");
        var raw = OverviewOutputParser.Parse(
            $"@@services\nId=w.service\nActiveState={state}\n"
            + "ActiveEnterTimestamp=Mon 2026-12-07 01:00:00 UTC\nInactiveExitTimestamp=Mon 2026-12-07 02:00:00 UTC\n"
            + "ActiveExitTimestamp=Mon 2026-12-07 03:00:00 UTC\nInactiveEnterTimestamp=Mon 2026-12-07 04:00:00 UTC\n");

        // Act
        var overview = OverviewBuilder.Build(server, raw);

        // Assert
        overview.Services.Should().Equal(
            new ServiceView("w.service", "", state, "", "", new DateTimeOffset(2026, 12, 7, hour, 0, 0, TimeSpan.Zero)));
    }

    [Fact(DisplayName = "systemctl did not list timers as JSON => the service of a timer is still hidden")]
    public void Build_Should_HideTimerService_When_TimersNotJson()
    {
        // Arrange
        var server = TestServers.Create("Main");
        var raw = OverviewOutputParser.Parse(
            "@@timers\n@@timer-files\nbackup.timer\n@@results\nId=backup.service\nResult=success\n"
            + "@@services\nId=backup.service\nActiveState=failed\n\nId=watcher.service\nActiveState=active\n");

        // Act
        var overview = OverviewBuilder.Build(server, raw);

        // Assert
        overview.Services.Should().Equal(new ServiceView("watcher.service", "", "active", "", "", null));
    }

    [Fact(DisplayName = "Overview script => the docker ps template is quoted in the command")]
    public void Command_Should_ContainQuotedDockerFormat_When_Built()
    {
        // Arrange
        var format = OverviewScript.DockerFormat;

        // Act
        var command = OverviewScript.Command;

        // Assert
        command.Should().StartWith("bash -c '");
        command.Should().Contain("docker ps -a --format '\\''" + format + "'\\''");
    }

    [Fact(DisplayName = "Script source with CRLF => only LF in the command")]
    public void Command_Should_ContainNoCarriageReturn_When_Built()
    {
        // Act
        var command = OverviewScript.Command;

        // Assert
        command.Should().NotContain("\r");
    }
}