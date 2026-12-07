using Microsoft.AspNetCore.Http;
using NSubstitute;
using VpsPanel.Files;
using VpsPanel.Settings;
using VpsPanel.Ssh;
using VpsPanel.Tests.Infrastructure;

namespace VpsPanel.Tests.Files;

/// <summary>
/// Short requests keep the server connection open for the next request, file transfers close their own connection.
/// </summary>
public sealed class FileConnectionTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly ServerSettings _server = TestServers.Create("Main");
    private readonly ISshConnector _connector = Substitute.For<ISshConnector>();
    private readonly ISshSession _session = Substitute.For<ISshSession>();

    public FileConnectionTests()
    {
        _session.IsConnected.Returns(true);
        _connector.Connect(Arg.Any<ServerSettings>(), Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>()).Returns(_session);
    }

    public void Dispose() => _dir.Dispose();

    private FileService Create(SshConnectionPool pool) =>
        new(TestSettings.Store(_dir, _server), _connector, pool, new BackupStore(new SettingsPaths(_dir.Path), TimeProvider.System));

    [Fact(DisplayName = "Folder listed => connection stays open for the next request")]
    public async Task List_Should_KeepConnectionOpen_When_ListingDone()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, TimeProvider.System);
        var service = Create(pool);
        _session.Exec(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new ExecResult(0, "", ""));

        // Act
        await service.List(_server.Id, "/tmp", CancellationToken.None);

        // Assert
        await _session.DidNotReceive().DisposeAsync();
    }

    [Fact(DisplayName = "File uploaded => connection of the upload closed")]
    public async Task Upload_Should_CloseConnection_When_UploadDone()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, TimeProvider.System);
        var service = Create(pool);
        _session.Exec(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new ExecResult(1, "", ""));
        _session.OpenWrite("/tmp/new.txt", true, Arg.Any<CancellationToken>()).Returns(new MemoryStream());

        // Act
        await service.Upload(_server.Id, "/tmp", "new.txt", false, new MemoryStream("text"u8.ToArray()), CancellationToken.None);

        // Assert
        await _session.Received(1).DisposeAsync();
    }

    [Fact(DisplayName = "File downloaded => connection of the download closed")]
    public async Task Download_Should_CloseConnection_When_DownloadDone()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, TimeProvider.System);
        var service = Create(pool);
        _session.Exec(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new ExecResult(0, "f", ""));
        _session.OpenRead("/tmp/file.txt", Arg.Any<CancellationToken>()).Returns(new MemoryStream("text"u8.ToArray()));
        var http = new DefaultHttpContext { Response = { Body = new MemoryStream() } };

        // Act
        await service.Download(_server.Id, "/tmp/file.txt", http, CancellationToken.None);

        // Assert
        await _session.Received(1).DisposeAsync();
    }
}