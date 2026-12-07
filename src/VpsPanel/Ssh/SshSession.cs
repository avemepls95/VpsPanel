using System.Text;
using Renci.SshNet;

namespace VpsPanel.Ssh;

internal sealed class SshSession(SshClient ssh, Func<CancellationToken, Task<SftpClient>> connectSftp, IAsyncDisposable? tunnel)
    : ISshSession
{
    private readonly SemaphoreSlim _sftpGate = new(1, 1);
    private SftpClient? _sftp;

    public bool IsConnected => ssh.IsConnected && _sftp?.IsConnected != false;

    public async Task<ExecResult> Exec(string command, CancellationToken ct)
    {
        using var cmd = ssh.CreateCommand(command);
        await cmd.ExecuteAsync(ct);
        return new ExecResult(cmd.ExitStatus, cmd.Result, cmd.Error);
    }

    public async Task<int?> ExecStreaming(string command, Func<string, Task> onLine, CancellationToken ct)
    {
        using var cmd = ssh.CreateCommand(command);
        var execution = cmd.ExecuteAsync(ct);
        using (var reader = new StreamReader(cmd.OutputStream, Encoding.UTF8))
        {
            while (await reader.ReadLineAsync(ct) is { } line)
                await onLine(line);
        }
        await execution;
        return cmd.ExitStatus;
    }

    public async Task<ExecResult> ExecToStream(string command, Stream stdout, CancellationToken ct)
    {
        using var cmd = ssh.CreateCommand(command);
        var execution = cmd.ExecuteAsync(ct);
        await cmd.OutputStream.CopyToAsync(stdout, ct);
        await execution;
        return new ExecResult(cmd.ExitStatus, "", cmd.Error);
    }

    public async Task<Stream> OpenRead(string path, CancellationToken ct) =>
        await (await Sftp(ct)).OpenAsync(path, FileMode.Open, FileAccess.Read, ct);

    public async Task<Stream> OpenWrite(string path, bool createNew, CancellationToken ct) =>
        await (await Sftp(ct)).OpenAsync(path, createNew ? FileMode.CreateNew : FileMode.Create, FileAccess.Write, ct);

    public ShellStream OpenShell(int columns, int rows) =>
        ssh.CreateShellStream("xterm-256color", (uint)columns, (uint)rows, 0, 0, 64 * 1024);

    public async ValueTask DisposeAsync()
    {
        try
        {
            _sftp?.Dispose();
            ssh.Dispose();
        }
        finally
        {
            if (tunnel is not null)
                await tunnel.DisposeAsync();
        }
    }

    // Requests sharing the session may open files at the same time, and they share one SFTP connection.
    private async Task<SftpClient> Sftp(CancellationToken ct)
    {
        await _sftpGate.WaitAsync(ct);
        try
        {
            return _sftp ??= await connectSftp(ct);
        }
        finally
        {
            _sftpGate.Release();
        }
    }
}