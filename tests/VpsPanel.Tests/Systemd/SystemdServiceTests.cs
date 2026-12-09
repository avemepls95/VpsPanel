using VpsPanel.Runs;
using VpsPanel.Settings;
using VpsPanel.Ssh;
using VpsPanel.Systemd;
using VpsPanel.Tests.Infrastructure;

namespace VpsPanel.Tests.Systemd;

[Collection("ssh")]
public sealed class SystemdServiceTests(SshServerFixture fixture) : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private static SystemdService CreateService(SettingsStore store) =>
        new(store, new SshConnector(store, SsmOptions.Default), new RunManager(TimeProvider.System));

    [Theory(DisplayName = "Action on a service => systemctl runs it with the service name")]
    [InlineData("Restart", "Restart · watcher.service", "systemctl restart -- watcher.service")]
    [InlineData("Stop", "Stop · watcher.service", "systemctl stop -- watcher.service")]
    [InlineData("Start", "Start · watcher.service", "systemctl start -- watcher.service")]
    public async Task Run_Should_RunSystemctl_When_Called(string action, string title, string output)
    {
        // Arrange
        var server = fixture.Server.Server();
        var service = CreateService(TestSettings.Store(_dir, server));

        // Act
        var run = service.Run(server.Id, "watcher.service", Enum.Parse<UnitAction>(action));

        // Assert
        await run.Completed;
        run.Status.Should().Be(RunStatus.Succeeded);
        run.Title.Should().Be(title);
        run.ProjectKey.Should().Be("service:watcher.service");
        run.ReadAfter(0).Lines.Select(l => l.Text).Should().Equal(output);
    }

    [Theory(DisplayName = "Service without a regular file in /etc/systemd/system => run fails, systemctl does not run")]
    [InlineData("pkg.service")] // a unit in /usr/lib/systemd/system
    [InlineData("watcher-alias.service")] // a symlink
    [InlineData("missing.service")] // no unit file
    [InlineData("ssh.service")] // start of a service the panel connects through passes validation
    public async Task Run_Should_Fail_When_ServiceNotInEtc(string unit)
    {
        // Arrange
        var server = fixture.Server.Server();
        var service = CreateService(TestSettings.Store(_dir, server));

        // Act
        var run = service.Run(server.Id, unit, UnitAction.Start);

        // Assert
        await run.Completed;
        run.Status.Should().Be(RunStatus.Failed);
        run.ReadAfter(0).Lines.Select(l => l.Text).Should().Equal($"{unit} is not a service from /etc/systemd/system.");
    }

    [Fact(DisplayName = "Service of a snap package => validation error, nothing runs")]
    public void Run_Should_Throw_When_ServiceFromSnap()
    {
        // Arrange
        var server = fixture.Server.Server();
        var service = CreateService(TestSettings.Store(_dir, server));

        // Act
        var act = () => service.Run(server.Id, "snap.lxd.daemon.service", UnitAction.Stop);

        // Assert
        act.Should().Throw<PanelException>().Which.Should().BeEquivalentTo(
            new { StatusCode = 400, Message = "snap.lxd.daemon.service belongs to a snap package. Manage it with snap." });
    }

    [Theory(DisplayName = "Stop of a service the panel connects through => validation error, nothing runs")]
    [InlineData("ssh.service")]
    [InlineData("sshd.service")]
    [InlineData("amazon-ssm-agent.service")]
    public void Run_Should_Throw_When_StoppingConnectionService(string unit)
    {
        // Arrange
        var server = fixture.Server.Server();
        var service = CreateService(TestSettings.Store(_dir, server));

        // Act
        var act = () => service.Run(server.Id, unit, UnitAction.Stop);

        // Assert
        act.Should().Throw<PanelException>().Which.Should().BeEquivalentTo(new
        {
            StatusCode = 400,
            Message = $"The panel connects to the server through {unit}. Stop it from the server console."
        });
    }

    [Theory(DisplayName = "Name is not a service => validation error, nothing runs")]
    [InlineData("reboot.target")]
    [InlineData("watcher")]
    [InlineData("a b.service")]
    [InlineData("watcher.service\n")]
    [InlineData("worker@.service")]
    [InlineData("../x.service")]
    public void Run_Should_Throw_When_NameIsNotService(string unit)
    {
        // Arrange
        var server = fixture.Server.Server();
        var service = CreateService(TestSettings.Store(_dir, server));

        // Act
        var act = () => service.Run(server.Id, unit, UnitAction.Start);

        // Assert
        act.Should().Throw<PanelException>()
            .Which.Should().BeEquivalentTo(new { StatusCode = 400, Message = $"{unit} is not a name of a systemd service." });
    }
}