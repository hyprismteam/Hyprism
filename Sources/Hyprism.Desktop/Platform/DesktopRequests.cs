// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace Hyprism.Desktop.Platform;

internal readonly record struct DesktopRequest(string? InstanceId = null, string? ProfileId = null)
{
    internal static bool IsValidId(string id) =>
        id.Length is > 0 and <= byte.MaxValue && char.IsAsciiLetterOrDigit(id[0]) &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}

internal sealed class DesktopRequests : IDisposable
{
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private readonly string _name;
    private readonly Mutex _owner;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Channel<DesktopRequest> _requests = Channel.CreateUnbounded<DesktopRequest>();
    private readonly Task? _listener;

    public bool IsPrimary { get; }
    public ChannelReader<DesktopRequest> Reader => _requests.Reader;

    public DesktopRequests(string dataDirectory, DesktopRequest request = default)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory));
        if (OperatingSystem.IsWindows())
            path = path.ToUpperInvariant();
        var key = Encoding.UTF8.GetBytes($"{Environment.UserName}\n{path}");
        _name = "hyprism-" + Convert.ToHexString(SHA256.HashData(key).AsSpan(0, 12));
        // On Unix, different terminals can have different session IDs.
        var scope = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false };
        _owner = new Mutex(false, _name, scope, out var primary);
        IsPrimary = primary;
        if (primary)
        {
            if (request != default)
                _requests.Writer.TryWrite(request);
            _listener = ListenAsync(_shutdown.Token);
        }
    }

    public async Task ForwardAsync(DesktopRequest request)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        using var client = new NamedPipeClientStream(".", _name, PipeDirection.InOut, Options);
        await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
        // Keep both IDs in one request. Two empty fields only activate the window.
        var instance = Encoding.ASCII.GetBytes(request.InstanceId ?? string.Empty);
        var profile = Encoding.ASCII.GetBytes(request.ProfileId ?? string.Empty);
        byte[] message = [(byte)instance.Length, (byte)profile.Length, .. instance, .. profile];
        await client.WriteAsync(message, timeout.Token).ConfigureAwait(false);
        await client.ReadExactlyAsync(new byte[1], timeout.Token).ConfigureAwait(false);
    }

    private async Task ListenAsync(CancellationToken shutdown)
    {
        using var server = new NamedPipeServerStream(_name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
        var buffer = new byte[2 * byte.MaxValue];
        while (!shutdown.IsCancellationRequested)
        {
            var connected = false;
            try
            {
                await server.WaitForConnectionAsync(shutdown).ConfigureAwait(false);
                connected = true;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
                timeout.CancelAfter(Timeout);
                await server.ReadExactlyAsync(buffer.AsMemory(0, 2), timeout.Token).ConfigureAwait(false);
                var instanceLength = buffer[0];
                var profileLength = buffer[1];
                await server.ReadExactlyAsync(buffer.AsMemory(0, instanceLength + profileLength), timeout.Token)
                    .ConfigureAwait(false);
                var instance = instanceLength == 0 ? null : Encoding.ASCII.GetString(buffer, 0, instanceLength);
                var profile = profileLength == 0 ? null : Encoding.ASCII.GetString(buffer, instanceLength, profileLength);
                if ((instance is null || DesktopRequest.IsValidId(instance)) &&
                    (profile is null || DesktopRequest.IsValidId(profile)))
                {
                    _requests.Writer.TryWrite(new DesktopRequest(instance, profile));
                    await server.WriteAsync(new byte[] { 1 }, timeout.Token).ConfigureAwait(false);
                    // Let the client read the acknowledgement before Disconnect discards buffered data.
                    await server.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                // A disconnected or stalled client must not prevent the next request.
            }
            finally
            {
                // Windows also requires Disconnect after a read detects a broken pipe.
                if (connected)
                    server.Disconnect();
            }
        }
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        _listener?.GetAwaiter().GetResult();
        _requests.Writer.TryComplete();
        _shutdown.Dispose();
        _owner.Dispose();
    }
}
