using NSubstitute;
using VpsPanel.Settings;
using VpsPanel.Ssh;
using VpsPanel.Tests.Infrastructure;

namespace VpsPanel.Tests.Ssh;

public sealed class SshConnectionPoolTests
{
    private readonly ISshConnector _connector = Substitute.For<ISshConnector>();
    private readonly AutoAdvanceTimeProvider _time = new();
    private readonly ServerSettings _server = TestServers.Create("Main");

    private static ISshSession Connected()
    {
        var session = Substitute.For<ISshSession>();
        session.IsConnected.Returns(true);
        return session;
    }

    private void ConnectReturns(ISshSession first, params ISshSession[] next) =>
        _connector.Connect(Arg.Any<ServerSettings>(), Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>()).Returns(first, next);

    private static async Task Use(SshConnectionPool pool, ServerSettings server) =>
        await (await pool.Acquire(server, CancellationToken.None)).DisposeAsync();

    [Fact(DisplayName = "Request after a finished request => same connection")]
    public async Task Acquire_Should_ReuseConnection_When_PreviousRequestFinished()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        var connection = Connected();
        ConnectReturns(connection);
        await Use(pool, _server);

        // Act
        await using var session = await pool.Acquire(_server, CancellationToken.None);

        // Assert
        await _connector.Received(1).Connect(Arg.Any<ServerSettings>(), Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>());
        await connection.DidNotReceive().DisposeAsync();
    }

    [Fact(DisplayName = "Second request while the connection is being opened => one connection for both")]
    public async Task Acquire_Should_OpenOneConnection_When_RequestArrivesDuringConnect()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        var connecting = new TaskCompletionSource<ISshSession>();
        _connector.Connect(Arg.Any<ServerSettings>(), Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>()).Returns(connecting.Task);
        var first = pool.Acquire(_server, CancellationToken.None);

        // Act
        var second = pool.Acquire(_server, CancellationToken.None);
        connecting.SetResult(Connected());
        await Task.WhenAll(first, second);

        // Assert
        await _connector.Received(1).Connect(Arg.Any<ServerSettings>(), Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>());
    }

    [Fact(DisplayName = "Request cancelled while the connection is being opened => connect goes on for the next request")]
    public async Task Acquire_Should_KeepConnecting_When_FirstRequestCancelled()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        var connecting = new TaskCompletionSource<ISshSession>();
        _connector.Connect(Arg.Any<ServerSettings>(), Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>()).Returns(connecting.Task);
        using var cancel = new CancellationTokenSource();
        var cancelled = pool.Acquire(_server, cancel.Token);
        await cancel.CancelAsync();
        await cancelled.Invoking(t => t).Should().ThrowAsync<OperationCanceledException>();

        // Act
        var next = pool.Acquire(_server, CancellationToken.None);
        connecting.SetResult(Connected());
        await using var session = await next;

        // Assert
        session.IsConnected.Should().BeTrue();
        await _connector.Received(1).Connect(
            Arg.Any<ServerSettings>(), Arg.Is<CancellationToken>(t => !t.IsCancellationRequested), Arg.Any<TimeSpan?>());
    }

    [Fact(DisplayName = "No requests for the idle timeout => connection closed")]
    public async Task IdleTimer_Should_CloseConnection_When_IdleTimeoutPassed()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        var connection = Connected();
        ConnectReturns(connection);
        await Use(pool, _server);

        // Act
        _time.Advance(SshConnectionPool.IdleTimeout);

        // Assert
        await connection.Received(1).DisposeAsync();
    }

    [Fact(DisplayName = "Request still running after the idle timeout => connection stays open")]
    public async Task IdleTimer_Should_KeepConnection_When_RequestRunsLongerThanIdleTimeout()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        var connection = Connected();
        ConnectReturns(connection);
        await Use(pool, _server);
        await using var session = await pool.Acquire(_server, CancellationToken.None);

        // Act
        _time.Advance(SshConnectionPool.IdleTimeout * 2);

        // Assert
        await connection.DidNotReceive().DisposeAsync();
    }

    [Fact(DisplayName = "Idle timer callback of an earlier request runs after a newer request => connection stays open")]
    public async Task IdleTimer_Should_KeepConnection_When_StaleCallbackRuns()
    {
        // Arrange
        var time = Substitute.For<TimeProvider>();
        var timer = Substitute.For<ITimer>();
        var callbacks = new List<Action>();
        time.GetUtcNow().Returns(DateTimeOffset.UnixEpoch);
        time.CreateTimer(Arg.Any<TimerCallback>(), Arg.Any<object?>(), Arg.Any<TimeSpan>(), Arg.Any<TimeSpan>())
            .Returns(call =>
            {
                var callback = call.Arg<TimerCallback>();
                var state = call.ArgAt<object?>(1);
                callbacks.Add(() => callback(state));
                return timer;
            });
        await using var pool = new SshConnectionPool(_connector, time);
        var connection = Connected();
        ConnectReturns(connection);
        await Use(pool, _server);
        await Use(pool, _server);

        // Act
        callbacks[0]();

        // Assert
        await connection.DidNotReceive().DisposeAsync();
    }

    [Fact(DisplayName = "Request in the middle of the idle timeout => idle timeout counted again from that request")]
    public async Task IdleTimer_Should_RestartCountdown_When_RequestArrives()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        var connection = Connected();
        ConnectReturns(connection);
        await Use(pool, _server);
        _time.Advance(SshConnectionPool.IdleTimeout / 2);
        await Use(pool, _server);

        // Act
        _time.Advance(SshConnectionPool.IdleTimeout / 2);

        // Assert
        await connection.DidNotReceive().DisposeAsync();
    }

    [Fact(DisplayName = "One of two parallel requests finishes => connection stays open for the other one")]
    public async Task Acquire_Should_KeepConnection_When_OtherRequestStillRuns()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        var connection = Connected();
        ConnectReturns(connection);
        await using var running = await pool.Acquire(_server, CancellationToken.None);
        var finished = await pool.Acquire(_server, CancellationToken.None);

        // Act
        await finished.DisposeAsync();
        _time.Advance(SshConnectionPool.IdleTimeout);

        // Assert
        await connection.DidNotReceive().DisposeAsync();
    }

    [Fact(DisplayName = "Request after the idle timeout => new connection")]
    public async Task Acquire_Should_OpenNewConnection_When_IdleTimeoutPassed()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        ConnectReturns(Connected(), Connected());
        await Use(pool, _server);
        _time.Advance(SshConnectionPool.IdleTimeout);

        // Act
        await using var session = await pool.Acquire(_server, CancellationToken.None);

        // Assert
        await _connector.Received(2).Connect(Arg.Any<ServerSettings>(), Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>());
    }

    [Fact(DisplayName = "Idle timer did not fire after the idle timeout (computer was asleep) => new connection, old one closed")]
    public async Task Acquire_Should_OpenNewConnection_When_IdleTimerLate()
    {
        // Arrange
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var time = Substitute.For<TimeProvider>();
        var silentTimer = Substitute.For<ITimer>();
        time.GetUtcNow().Returns(start);
        time.CreateTimer(Arg.Any<TimerCallback>(), Arg.Any<object?>(), Arg.Any<TimeSpan>(), Arg.Any<TimeSpan>()).Returns(silentTimer);
        await using var pool = new SshConnectionPool(_connector, time);
        var old = Connected();
        ConnectReturns(old, Connected());
        await Use(pool, _server);
        time.GetUtcNow().Returns(start + SshConnectionPool.IdleTimeout);

        // Act
        await using var session = await pool.Acquire(_server, CancellationToken.None);

        // Assert
        await _connector.Received(2).Connect(Arg.Any<ServerSettings>(), Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>());
        await old.Received(1).DisposeAsync();
    }

    [Fact(DisplayName = "Connection dropped between requests => new connection, old one closed")]
    public async Task Acquire_Should_OpenNewConnection_When_ConnectionDropped()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        var dropped = Connected();
        ConnectReturns(dropped, Connected());
        await Use(pool, _server);
        dropped.IsConnected.Returns(false);

        // Act
        await using var session = await pool.Acquire(_server, CancellationToken.None);

        // Assert
        await _connector.Received(2).Connect(Arg.Any<ServerSettings>(), Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>());
        await dropped.Received(1).DisposeAsync();
    }

    [Fact(DisplayName = "Connection dropped during a request => connection closed when the request ends")]
    public async Task Acquire_Should_CloseConnectionOnRelease_When_ConnectionDroppedDuringRequest()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        var connection = Connected();
        ConnectReturns(connection);
        var session = await pool.Acquire(_server, CancellationToken.None);
        connection.IsConnected.Returns(false);

        // Act
        await session.DisposeAsync();

        // Assert
        await connection.Received(1).DisposeAsync();
    }

    [Fact(DisplayName = "Server address changed in the settings => new connection to the new address, old one closed")]
    public async Task Acquire_Should_ConnectToNewAddress_When_AddressChanged()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        var old = Connected();
        ConnectReturns(old, Connected());
        await Use(pool, _server);
        var moved = TestServers.Create("Main", "192.0.2.20", _server.Id);

        // Act
        await using var session = await pool.Acquire(moved, CancellationToken.None);

        // Assert
        await _connector.Received(1).Connect(moved, Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>());
        await old.Received(1).DisposeAsync();
    }

    [Fact(DisplayName = "Connect to the old address hangs and the address changes => new connection without waiting")]
    public async Task Acquire_Should_NotWaitForOldConnect_When_AddressChanged()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        var hanging = new TaskCompletionSource<ISshSession>();
        var fresh = Connected();
        _connector.Connect(Arg.Is<ServerSettings>(s => s.Host == _server.Host), Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>())
            .Returns(hanging.Task);
        _connector.Connect(Arg.Is<ServerSettings>(s => s.Host == "192.0.2.20"), Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>())
            .Returns(fresh);
        using var cancel = new CancellationTokenSource();
        var abandoned = pool.Acquire(_server, cancel.Token);
        await cancel.CancelAsync();
        await abandoned.Invoking(t => t).Should().ThrowAsync<OperationCanceledException>();
        var moved = TestServers.Create("Main", "192.0.2.20", _server.Id);

        // Act
        await using var session = await pool.Acquire(moved, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        session.IsConnected.Should().BeTrue();
    }

    [Fact(DisplayName = "Address changed while a request uses the old connection => old connection closed when that request ends")]
    public async Task Acquire_Should_CloseOldConnectionAfterRequest_When_AddressChangedDuringRequest()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        var old = Connected();
        ConnectReturns(old, Connected());
        var running = await pool.Acquire(_server, CancellationToken.None);
        await using var moved = await pool.Acquire(TestServers.Create("Main", "192.0.2.20", _server.Id), CancellationToken.None);

        // Act
        await running.DisposeAsync();

        // Assert
        await old.Received(1).DisposeAsync();
    }

    [Fact(DisplayName = "Connect fails => error of the connect")]
    public async Task Acquire_Should_ThrowConnectError_When_ConnectFails()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        _connector.Connect(Arg.Any<ServerSettings>(), Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>())
            .Returns(Task.FromException<ISshSession>(new SshUnavailableException("the server rejected the key")));

        // Act
        var act = () => pool.Acquire(_server, CancellationToken.None);

        // Assert
        (await act.Should().ThrowAsync<SshUnavailableException>())
            .WithMessage("Could not connect over SSH: the server rejected the key");
    }

    [Fact(DisplayName = "Request after a failed connect => connects again")]
    public async Task Acquire_Should_ConnectAgain_When_PreviousConnectFailed()
    {
        // Arrange
        await using var pool = new SshConnectionPool(_connector, _time);
        var connection = Connected();
        _connector.Connect(Arg.Any<ServerSettings>(), Arg.Any<CancellationToken>(), Arg.Any<TimeSpan?>())
            .Returns(
                Task.FromException<ISshSession>(new SshUnavailableException("the server rejected the key")),
                Task.FromResult(connection));
        await pool.Invoking(p => p.Acquire(_server, CancellationToken.None)).Should().ThrowAsync<SshUnavailableException>();

        // Act
        await using var session = await pool.Acquire(_server, CancellationToken.None);

        // Assert
        session.IsConnected.Should().BeTrue();
    }

    [Fact(DisplayName = "Pool disposed => idle connections closed")]
    public async Task DisposeAsync_Should_CloseConnections_When_PoolDisposed()
    {
        // Arrange
        var pool = new SshConnectionPool(_connector, _time);
        var connection = Connected();
        ConnectReturns(connection);
        await Use(pool, _server);

        // Act
        await pool.DisposeAsync();

        // Assert
        await connection.Received(1).DisposeAsync();
    }
}