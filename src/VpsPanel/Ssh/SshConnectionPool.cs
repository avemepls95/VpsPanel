using Renci.SshNet;
using VpsPanel.Settings;

namespace VpsPanel.Ssh;

/// <summary>
/// Keeps one SSH connection per server open between requests. A connection without requests for <see cref="IdleTimeout"/> is closed.
/// </summary>
internal sealed class SshConnectionPool(ISshConnector connector, TimeProvider time) : IAsyncDisposable
{
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = [];
    private readonly CancellationTokenSource _disposing = new();
    private bool _disposed;

    /// <summary>
    /// Returns a session on the shared connection to the server. Disposing the session returns the connection to the pool.
    /// </summary>
    public async Task<ISshSession> Acquire(ServerSettings server, CancellationToken ct)
    {
        var address = new Address(server.Host, server.Port, server.User, server.KeyPath, server.Ssm);
        Entry? replaced = null;
        Entry entry;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_entries.TryGetValue(server.Id, out var current) && !IsReusable(current, address))
            {
                _entries.Remove(server.Id);
                // A connection still in use is closed by its last request.
                if (current.Leases == 0)
                    replaced = current;
            }

            if (!_entries.TryGetValue(server.Id, out entry!))
            {
                // The request token is not passed on, so a cancelled request does not break the connection for the others.
                var token = _disposing.Token;
                entry = new Entry(server.Id, address, Task.Run(() => connector.Connect(server, token)), time.GetUtcNow());
                _entries.Add(server.Id, entry);
            }
            entry.Leases++;
            entry.IdleGeneration++;
        }

        // The old connection may still be connecting, and the request does not wait for that.
        if (replaced is not null)
            _ = replaced.Close();

        try
        {
            return new Lease(this, entry, await entry.Session.WaitAsync(ct));
        }
        catch
        {
            await Release(entry);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<Entry> entries;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            entries = _entries.Values.ToList();
            _entries.Clear();
        }

        await _disposing.CancelAsync();
        await Task.WhenAll(entries.Select(e => e.Close()));
        _disposing.Dispose();
    }

    private bool IsReusable(Entry entry, Address address)
    {
        if (entry.Address != address || entry.Session.IsFaulted || entry.Session.IsCanceled)
            return false;
        if (entry.Session.IsCompletedSuccessfully && !entry.Session.Result.IsConnected)
            return false;
        // The idle timer may fire late, for example after the computer wakes up from sleep.
        return entry.Leases > 0 || time.GetUtcNow() - entry.ReleasedAt < IdleTimeout;
    }

    private async Task Release(Entry entry)
    {
        bool close;
        lock (_gate)
        {
            entry.Leases--;
            if (entry.Leases > 0)
                return;

            entry.ReleasedAt = time.GetUtcNow();
            var pooled = _entries.GetValueOrDefault(entry.ServerId) == entry;
            close = !pooled || !IsReusable(entry, entry.Address);
            if (close && pooled)
                _entries.Remove(entry.ServerId);
            if (!close)
            {
                var generation = entry.IdleGeneration;
                entry.IdleTimer?.Dispose();
                entry.IdleTimer = time.CreateTimer(_ => Expire(entry, generation), null, IdleTimeout, Timeout.InfiniteTimeSpan);
            }
        }

        if (close)
            await entry.Close();
    }

    // Every request increments the generation, so a timer started before the latest request does nothing.
    private void Expire(Entry entry, int generation)
    {
        lock (_gate)
        {
            if (entry.IdleGeneration != generation || _entries.GetValueOrDefault(entry.ServerId) != entry)
                return;
            _entries.Remove(entry.ServerId);
        }
        _ = entry.Close();
    }

    private sealed record Address(string Host, int Port, string User, string KeyPath, SsmSettings? Ssm);

    private sealed class Entry(string serverId, Address address, Task<ISshSession> session, DateTimeOffset createdAt)
    {
        private int _closed;

        public string ServerId { get; } = serverId;

        public Address Address { get; } = address;

        public Task<ISshSession> Session { get; } = session;

        public int Leases { get; set; }

        public DateTimeOffset ReleasedAt { get; set; } = createdAt;

        public int IdleGeneration { get; set; }

        public ITimer? IdleTimer { get; set; }

        public async Task Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1)
                return;
            IdleTimer?.Dispose();
            try
            {
                await (await Session).DisposeAsync();
            }
            catch (Exception)
            {
                // A failed connect leaves nothing to close, and a dropped connection may fail to close.
            }
        }
    }

    private sealed class Lease(SshConnectionPool pool, Entry entry, ISshSession session) : ISshSession
    {
        private int _released;

        public bool IsConnected => session.IsConnected;

        public Task<ExecResult> Exec(string command, CancellationToken ct) => session.Exec(command, ct);

        public Task<int?> ExecStreaming(string command, Func<string, Task> onLine, CancellationToken ct) =>
            session.ExecStreaming(command, onLine, ct);

        public Task<ExecResult> ExecToStream(string command, Stream stdout, CancellationToken ct) =>
            session.ExecToStream(command, stdout, ct);

        public Task<Stream> OpenRead(string path, CancellationToken ct) => session.OpenRead(path, ct);

        public Task<Stream> OpenWrite(string path, bool createNew, CancellationToken ct) => session.OpenWrite(path, createNew, ct);

        public ShellStream OpenShell(int columns, int rows) => session.OpenShell(columns, rows);

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                await pool.Release(entry);
        }
    }
}