using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using VpsPanel.Ssh;
using VpsPanel.Tests.Infrastructure;

namespace VpsPanel.Tests.Ssh;

[Collection("ssh")]
public sealed class SshSessionTests(SshServerFixture fixture) : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact(DisplayName = "Command writes to stdout and stderr => the result contains both streams and the exit code")]
    public async Task Exec_Should_ReturnStreamsAndExitCode_When_CommandFinishes()
    {
        // Arrange
        var server = fixture.Server.Server();
        var connector = new SshConnector(TestSettings.Store(_dir, server), SsmOptions.Default);
        await using var session = await connector.Connect(server, CancellationToken.None);

        // Act
        var result = await session.Exec("echo out; echo err >&2; exit 3", CancellationToken.None);

        // Assert
        result.Should().BeEquivalentTo(new ExecResult(3, "out\n", "err\n"));
    }

    [Fact(DisplayName = "Command prints lines => lines arrive in order")]
    public async Task ExecStreaming_Should_DeliverLinesInOrder_When_CommandPrintsLines()
    {
        // Arrange
        var server = fixture.Server.Server();
        var connector = new SshConnector(TestSettings.Store(_dir, server), SsmOptions.Default);
        await using var session = await connector.Connect(server, CancellationToken.None);
        var lines = new List<string>();

        // Act
        var exitCode = await session.ExecStreaming("for i in 1 2 3; do echo line$i; sleep 0.1; done",
            line =>
            {
                lines.Add(line);
                return Task.CompletedTask;
            },
            CancellationToken.None);

        // Assert
        exitCode.Should().Be(0);
        lines.Should().Equal("line1", "line2", "line3");
    }

    [Theory(DisplayName = "Value with special characters quoted with Q => the shell receives the value unchanged")]
    [InlineData("it's")]
    [InlineData("$HOME")]
    [InlineData("a\nb")]
    [InlineData("`id`")]
    [InlineData("-n")]
    [InlineData("")]
    public async Task Exec_Should_PassValueUnchanged_When_ValueQuoted(string value)
    {
        // Arrange
        var server = fixture.Server.Server();
        var connector = new SshConnector(TestSettings.Store(_dir, server), SsmOptions.Default);
        await using var session = await connector.Connect(server, CancellationToken.None);

        // Act
        var result = await session.Exec($"printf %s {ShellQuote.Q(value)}", CancellationToken.None);

        // Assert
        result.Stdout.Should().Be(value);
    }

    [Fact(DisplayName = "Command writes to stdout and fails => stdout in the stream, stderr and the code in the result")]
    public async Task ExecToStream_Should_CopyStdout_When_CommandFails()
    {
        // Arrange
        var server = fixture.Server.Server();
        var connector = new SshConnector(TestSettings.Store(_dir, server), SsmOptions.Default);
        await using var session = await connector.Connect(server, CancellationToken.None);
        using var stdout = new MemoryStream();

        // Act
        var result = await session.ExecToStream("printf abc; echo err >&2; exit 2", stdout, CancellationToken.None);

        // Assert
        Encoding.UTF8.GetString(stdout.ToArray()).Should().Be("abc");
        result.Should().BeEquivalentTo(new ExecResult(2, "", "err\n"));
    }

    [Fact(DisplayName = "Write over a file with permissions 600 => new content, same permissions")]
    public async Task OpenWrite_Should_KeepMode_When_OverwritingExistingFile()
    {
        // Arrange
        await fixture.Server.Run("printf old-content > /tmp/mode-test && chmod 600 /tmp/mode-test");
        var server = fixture.Server.Server();
        var connector = new SshConnector(TestSettings.Store(_dir, server), SsmOptions.Default);
        await using var session = await connector.Connect(server, CancellationToken.None);

        // Act
        await using (var stream = await session.OpenWrite("/tmp/mode-test", createNew: false, CancellationToken.None))
            await stream.WriteAsync("new"u8.ToArray());

        // Assert
        (await fixture.Server.Run("cat /tmp/mode-test")).Should().Be("new");
        (await fixture.Server.Run("stat -c %a /tmp/mode-test")).Should().Be("600\n");
    }

    [Fact(DisplayName = "File on the server => read returns its bytes")]
    public async Task OpenRead_Should_ReturnFileBytes_When_FileExists()
    {
        // Arrange
        await fixture.Server.Run("printf 'hello\\nworld' > /tmp/read-test");
        var server = fixture.Server.Server();
        var connector = new SshConnector(TestSettings.Store(_dir, server), SsmOptions.Default);
        await using var session = await connector.Connect(server, CancellationToken.None);
        using var copy = new MemoryStream();

        // Act
        await using (var stream = await session.OpenRead("/tmp/read-test", CancellationToken.None))
            await stream.CopyToAsync(copy);

        // Assert
        Encoding.UTF8.GetString(copy.ToArray()).Should().Be("hello\nworld");
    }

    [Fact(DisplayName = "Two commands that wait for each other on one session => both finish with their own output")]
    public async Task Exec_Should_RunCommandsConcurrently_When_SessionShared()
    {
        // Arrange
        await fixture.Server.Run("rm -f /tmp/exec-first /tmp/exec-second");
        var server = fixture.Server.Server();
        var connector = new SshConnector(TestSettings.Store(_dir, server), SsmOptions.Default);
        await using var session = await connector.Connect(server, CancellationToken.None);
        var commands = new[] { ("first", "second"), ("second", "first") }.Select(p =>
            $"touch /tmp/exec-{p.Item1}; timeout 5 sh -c 'until [ -f /tmp/exec-{p.Item2} ]; do sleep 0.05; done' && echo {p.Item1}");

        // Act
        var results = await Task.WhenAll(commands.Select(c => session.Exec(c, CancellationToken.None)));

        // Assert
        results.Select(r => r.Stdout).Should().Equal("first\n", "second\n");
    }

    [Fact(DisplayName = "Command cancelled on a shared session => next command on that session works")]
    public async Task Exec_Should_KeepSessionUsable_When_PreviousCommandCancelled()
    {
        // Arrange
        var server = fixture.Server.Server();
        var connector = new SshConnector(TestSettings.Store(_dir, server), SsmOptions.Default);
        await using var session = await connector.Connect(server, CancellationToken.None);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await session.Invoking(s => s.Exec("sleep 10", cancel.Token)).Should().ThrowAsync<OperationCanceledException>();

        // Act
        var result = await session.Exec("echo ok", CancellationToken.None);

        // Assert
        result.Stdout.Should().Be("ok\n");
    }

    [Fact(DisplayName = "File read cancelled in the middle on a shared session => next file read on that session works")]
    public async Task OpenRead_Should_KeepSessionUsable_When_PreviousReadCancelled()
    {
        // Arrange
        await fixture.Server.Run("head -c 100000000 /dev/zero > /tmp/big-read && printf content > /tmp/after-cancel");
        var server = fixture.Server.Server();
        var connector = new SshConnector(TestSettings.Store(_dir, server), SsmOptions.Default);
        await using var session = await connector.Connect(server, CancellationToken.None);
        using var cancel = new CancellationTokenSource();
        await using (var big = await session.OpenRead("/tmp/big-read", CancellationToken.None))
        {
            var buffer = new byte[64 * 1024];
            await big.ReadExactlyAsync(buffer);
            cancel.CancelAfter(TimeSpan.FromMilliseconds(100));
            await big.Invoking(s => s.CopyToAsync(Stream.Null, cancel.Token)).Should().ThrowAsync<OperationCanceledException>();
        }

        using var copy = new MemoryStream();

        // Act
        await using (var stream = await session.OpenRead("/tmp/after-cancel", CancellationToken.None))
            await stream.CopyToAsync(copy);

        // Assert
        Encoding.UTF8.GetString(copy.ToArray()).Should().Be("content");
    }

    [Fact(DisplayName = "File written while another file is read on the same session => both files have the right content")]
    public async Task OpenWrite_Should_WriteFile_When_ReadRunsOnSameSession()
    {
        // Arrange
        var content = Enumerable.Range(0, 1_000_000).Select(i => (byte)(i % 251)).ToArray();
        await fixture.Server.Run("head -c 1000000 /dev/urandom > /tmp/parallel-read && rm -f /tmp/parallel-write");
        var expectedRead = await fixture.Server.Run("sha256sum /tmp/parallel-read | cut -d' ' -f1");
        var server = fixture.Server.Server();
        var connector = new SshConnector(TestSettings.Store(_dir, server), SsmOptions.Default);
        await using var session = await connector.Connect(server, CancellationToken.None);
        using var read = new MemoryStream();

        // Act
        await Task.WhenAll(
            Task.Run(async () =>
            {
                await using var stream = await session.OpenWrite("/tmp/parallel-write", createNew: true, CancellationToken.None);
                await stream.WriteAsync(content);
            }),
            Task.Run(async () =>
            {
                await using var stream = await session.OpenRead("/tmp/parallel-read", CancellationToken.None);
                await stream.CopyToAsync(read);
            }));

        // Assert
        Convert.ToHexStringLower(SHA256.HashData(read.ToArray())).Should().Be(expectedRead.Trim());
        (await fixture.Server.Run("sha256sum /tmp/parallel-write | cut -d' ' -f1")).Trim()
            .Should().Be(Convert.ToHexStringLower(SHA256.HashData(content)));
    }

    [Fact(DisplayName = "Two files opened at once on a new session => one SFTP connection")]
    public async Task OpenRead_Should_OpenOneSftpConnection_When_FilesOpenedConcurrently()
    {
        // Arrange
        await fixture.Server.Run("printf a > /tmp/sftp-a && printf b > /tmp/sftp-b");
        var server = fixture.Server.Server();
        var info = new ConnectionInfo(server.Host, server.Port, server.User,
            new PrivateKeyAuthenticationMethod(server.User, new PrivateKeyFile(server.KeyPath)));
        var sftpConnects = 0;
        await using var session = new SshSession(new SshClient(info), async ct =>
        {
            Interlocked.Increment(ref sftpConnects);
            var sftp = new SftpClient(info);
            await sftp.ConnectAsync(ct);
            return sftp;
        }, null);

        // Act
        await Task.WhenAll(
            session.OpenRead("/tmp/sftp-a", CancellationToken.None),
            session.OpenRead("/tmp/sftp-b", CancellationToken.None));

        // Assert
        sftpConnects.Should().Be(1);
    }
}