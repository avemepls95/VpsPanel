using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using VpsPanel.Projects;
using VpsPanel.Tests.Infrastructure;

namespace VpsPanel.Tests.Api;

public sealed class ProjectEndpointsTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact(DisplayName = "Manual project added => project in the response and in the settings")]
    public async Task AddManualProject_Should_ReturnProject_When_Valid()
    {
        // Arrange
        var client = _app.CreatePanelClient();
        var server = TestServers.Create("Main");
        _app.Settings.Update(s => s.Servers.Add(server));

        // Act
        var response = await client.PostAsJsonAsync($"/api/servers/{server.Id}/manual-projects",
            new ManualProjectRequest("sync-job", "/srv/sync-job"));

        // Assert
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("folder").GetString().Should().Be("/srv/sync-job");
        _app.Settings.Read().Servers.Single().ManualProjects.Should().ContainSingle(p => p.Name == "sync-job");
    }

    [Theory(DisplayName = "Restart, stop or start of a compose project, a container or a service => a run is started")]
    [InlineData("compose/demo/restart")]
    [InlineData("compose/demo/stop")]
    [InlineData("compose/demo/start")]
    [InlineData("containers/vpn/restart")]
    [InlineData("containers/vpn/stop")]
    [InlineData("containers/vpn/start")]
    [InlineData("services/watcher.service/restart")]
    [InlineData("services/watcher.service/stop")]
    [InlineData("services/watcher.service/start")]
    public async Task UnitAction_Should_StartRun_When_ActionKnown(string path)
    {
        // Arrange
        var client = _app.CreatePanelClient();
        var server = TestServers.Create("Main");
        _app.Settings.Update(s => s.Servers.Add(server));

        // Act
        var response = await client.PostAsync($"/api/servers/{server.Id}/{path}", null);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("runId").GetString().Should().NotBeEmpty();
    }

    [Theory(DisplayName = "Unknown action => 404")]
    [InlineData("compose/demo/kill")]
    [InlineData("containers/vpn/kill")]
    [InlineData("services/watcher.service/kill")]
    public async Task UnitAction_Should_Return404_When_ActionUnknown(string path)
    {
        // Arrange
        var client = _app.CreatePanelClient();
        var server = TestServers.Create("Main");
        _app.Settings.Update(s => s.Servers.Add(server));

        // Act
        var response = await client.PostAsync($"/api/servers/{server.Id}/{path}", null);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(DisplayName = "Action on a unit that is not a service => 400 with the error text")]
    public async Task ServiceAction_Should_Return400_When_UnitNotService()
    {
        // Arrange
        var client = _app.CreatePanelClient();
        var server = TestServers.Create("Main");
        _app.Settings.Update(s => s.Servers.Add(server));

        // Act
        var response = await client.PostAsync($"/api/servers/{server.Id}/services/reboot.target/start", null);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail
            .Should().Be("reboot.target is not a name of a systemd service.");
    }

    [Fact(DisplayName = "Unknown command is run => 404")]
    public async Task RunCommand_Should_Return404_When_CommandUnknown()
    {
        // Arrange
        var client = _app.CreatePanelClient();
        var server = TestServers.Create("Main");
        _app.Settings.Update(s => s.Servers.Add(server));

        // Act
        var response = await client.PostAsync($"/api/servers/{server.Id}/commands/missing/run", null);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}