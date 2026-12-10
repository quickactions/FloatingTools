using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;
using System.Security.Principal;
using System.Text.Json;

namespace FloatingTools.App.Services.Controller;

/// <summary>
/// The local Controller endpoint: a named pipe that only the current Windows user can open, and
/// never from another computer or through the network path (PIPE_REJECT_REMOTE_CLIENTS, and the
/// NETWORK logon is denied). One request per connection: a 4-byte little-endian length, then
/// that many bytes of UTF-8 JSON; the answer is framed the same way.
///
/// The first pipe instance is created with FILE_FLAG_FIRST_PIPE_INSTANCE, so if any process
/// already owns the name the server does not start (it never shares a name with another
/// endpoint). The server keeps one instance listening while it answers, so the name stays owned
/// for as long as it runs.
/// </summary>
public sealed class ControllerPipeServer : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly Func<ParsedControllerRequest, ControllerPeer, Task<ControllerResponse>> _execute;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _connections = [];
    private Task? _acceptLoop;

    public ControllerPipeServer(string pipeName, Func<ParsedControllerRequest, Task<ControllerResponse>> execute)
        : this(pipeName, execute is null ? null! : (request, _) => execute(request))
    {
    }

    /// <summary>Answers with the client process as Windows reports it (instruction binding uses it).</summary>
    public ControllerPipeServer(string pipeName, Func<ParsedControllerRequest, ControllerPeer, Task<ControllerResponse>> execute)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
    }

    public string PipeName => _pipeName;

    /// <summary>
    /// Starts listening. False when the name is already owned (another FloatingTools, or anything
    /// else): then nothing listens and <paramref name="problem"/> says why.
    /// </summary>
    public bool TryStart(out string? problem)
    {
        if (_acceptLoop is not null) throw new InvalidOperationException("The Controller endpoint is already running.");
        NamedPipeServerStream first;
        try
        {
            first = CreateInstance(firstInstance: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problem = "Another program already answers on the Controller endpoint.";
            return false;
        }

        _acceptLoop = Task.Run(() => AcceptLoopAsync(first, _stop.Token));
        problem = null;
        return true;
    }

    /// <summary>Stops listening and waits for requests in progress to finish answering.</summary>
    public async Task StopAsync()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        if (_acceptLoop is { } loop)
        {
            try { await loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        Task[] pending;
        lock (_connections) pending = _connections.ToArray();
        await Task.WhenAll(pending).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _stop.Dispose();
    }

    /// <summary>Only the current user, never over the network.</summary>
    internal static PipeSecurity CreateSecurity()
    {
        var user = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("The current Windows user has no SID.");
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(user,
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance | PipeAccessRights.Synchronize,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        return security;
    }

    /// <summary>
    /// Creates one pipe instance with CreateNamedPipe directly: .NET's own pipe server does not set
    /// PIPE_REJECT_REMOTE_CLIENTS, and without it a client on the same computer could still connect
    /// through the network path (\\127.0.0.1\pipe\…), as the endpoint tests showed.
    /// </summary>
    private NamedPipeServerStream CreateInstance(bool firstInstance)
    {
        var descriptor = CreateSecurity().GetSecurityDescriptorBinaryForm();
        var pinned = GCHandle.Alloc(descriptor, GCHandleType.Pinned);
        SafePipeHandle handle;
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = pinned.AddrOfPinnedObject(),
                InheritHandle = 0
            };
            handle = CreateNamedPipe(
                @"\\.\pipe\" + _pipeName,
                PipeAccessDuplex | FileFlagOverlapped | (firstInstance ? FileFlagFirstPipeInstance : 0),
                PipeTypeByte | PipeReadModeByte | PipeWait | PipeRejectRemoteClients,
                ControllerProtocol.MaximumConnections,
                outBufferSize: 0,
                inBufferSize: 0,
                defaultTimeout: 0,
                ref attributes);
        }
        finally
        {
            pinned.Free();
        }

        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            // ERROR_ACCESS_DENIED: the name is owned already (first instance); ERROR_PIPE_BUSY: all instances in use.
            throw new IOException($"The Controller pipe could not be created (Win32 error {error}).", error);
        }

        return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
    }

    private const uint PipeAccessDuplex = 0x00000003;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint FileFlagFirstPipeInstance = 0x00080000;
    private const uint PipeTypeByte = 0x00000000;
    private const uint PipeReadModeByte = 0x00000000;
    private const uint PipeWait = 0x00000000;
    private const uint PipeRejectRemoteClients = 0x00000008;

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipe(
        string name,
        uint openMode,
        uint pipeMode,
        int maxInstances,
        int outBufferSize,
        int inBufferSize,
        uint defaultTimeout,
        ref SecurityAttributes securityAttributes);

    private async Task AcceptLoopAsync(NamedPipeServerStream first, CancellationToken cancellationToken)
    {
        NamedPipeServerStream? listening = first;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await listening!.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                Track(AnswerAsync(listening, cancellationToken));
                listening = null;
                // Keep the name owned: listen again as soon as an instance is free. While every
                // instance is busy, waiting clients queue in Windows (ERROR_PIPE_BUSY) until one
                // of the answers finishes; nothing is answered on this loop, so a slow answer never
                // delays listening once capacity is back.
                while (listening is null && !cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        listening = CreateInstance(firstInstance: false);
                    }
                    catch (IOException)
                    {
                        await WhenAnyAnswerFinishesAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            Trace.TraceWarning($"FloatingTools Controller endpoint stopped: {exception.GetType().Name}");
        }
        finally
        {
            listening?.Dispose();
        }
    }

    private async Task WhenAnyAnswerFinishesAsync(CancellationToken cancellationToken)
    {
        Task[] active;
        lock (_connections) active = [.. _connections.Where(task => !task.IsCompleted)];
        // An instance can also be released a moment after its answer completes; poll briefly as a backstop.
        var backstop = Task.Delay(25, cancellationToken);
        await Task.WhenAny([.. active, backstop]).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private void Track(Task connection)
    {
        lock (_connections)
        {
            _connections.RemoveAll(task => task.IsCompleted);
            _connections.Add(connection);
        }
    }

    private async Task AnswerAsync(NamedPipeServerStream pipe, CancellationToken stopping)
    {
        await using (pipe.ConfigureAwait(false))
        {
            ControllerResponse response;
            try
            {
                using var read = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                read.CancelAfter(ControllerProtocol.RequestReadTimeout);
                var request = await ReadFrameAsync(pipe, ControllerProtocol.MaximumRequestBytes, read.Token).ConfigureAwait(false);
                response = request is null
                    ? ControllerRequestParser.Error(null, ControllerStatus.InvalidInput, "request_size", "The request is empty or too large.")
                    : ControllerRequestParser.TryParse(request, out var parsed) ?? await _execute(parsed!, PipePeers.Client(pipe)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
            {
                response = ControllerRequestParser.Error(null, ControllerStatus.InvalidInput, "request_timeout", "The request did not arrive in time.");
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                return; // the client went away
            }
            catch (Exception exception)
            {
                // Never let one request stop the endpoint; never log its content.
                Trace.TraceError($"FloatingTools Controller request failed: {exception.GetType().Name}");
                response = ControllerRequestParser.Error(null, ControllerStatus.Failed, "internal_error", "FloatingTools could not complete the request.");
            }

            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(response, ControllerProtocol.Json);
                if (bytes.Length > ControllerProtocol.MaximumResponseBytes)
                    bytes = JsonSerializer.SerializeToUtf8Bytes(ControllerRequestParser.Error(response.RequestId,
                        ControllerStatus.Failed, "response_too_large", "The answer was too large."), ControllerProtocol.Json);
                // A deadline, never an unbounded wait: a client that stops reading cannot keep this
                // instance (or FloatingTools' exit) waiting. Delivered once the client has read the
                // answer and closed its end.
                // Not tied to stopping: a request already answered still gets its answer while FloatingTools closes.
                using var write = new CancellationTokenSource(ControllerProtocol.ResponseWriteTimeout);
                await WriteFrameAsync(pipe, bytes, write.Token).ConfigureAwait(false);
                await WaitForClientToCloseAsync(pipe, write.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Too slow: the connection is closed. The request may still
                // have completed (the client reports an unknown outcome and does not repeat it).
            }
            catch (IOException)
            {
                // The client stopped waiting; the request may still have completed (it reports "unknown").
            }
        }
    }

    /// <summary>Reads one frame; null when its declared length is zero or above <paramref name="maximum"/>.</summary>
    /// <summary>Waits until the client closes its end (it reads one answer, then closes), or the token ends.</summary>
    public static async Task WaitForClientToCloseAsync(Stream stream, CancellationToken cancellationToken)
    {
        var scratch = new byte[256];
        while (await stream.ReadAsync(scratch, cancellationToken).ConfigureAwait(false) > 0)
        {
            // Nothing more is expected after a request; anything sent is ignored.
        }
    }

    public static async Task<byte[]?> ReadFrameAsync(Stream stream, int maximum, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > maximum) return null;
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        return body;
    }

    public static async Task WriteFrameAsync(Stream stream, byte[] body, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// The process on the other end of a local pipe, as Windows reports it: its id and full image
/// path. This identifies a running process; it does not prove what that program is (a process of
/// the same user can be replaced or driven), see docs/controller-permissions.md.
/// </summary>
public static class PipePeers
{
    public static ControllerPeer Client(PipeStream pipe) =>
        GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var id) && id > 0 ? new((int)id, ImageOf(id)) : ControllerPeer.Unknown;

    public static ControllerPeer Server(PipeStream pipe) =>
        GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var id) && id > 0 ? new((int)id, ImageOf(id)) : ControllerPeer.Unknown;

    private static string? ImageOf(uint processId)
    {
        const uint QueryLimitedInformation = 0x1000;
        var process = OpenProcess(QueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero) return null;
        try
        {
            var buffer = new char[1024];
            var length = buffer.Length;
            return QueryFullProcessImageName(process, 0, buffer, ref length) ? new string(buffer, 0, length) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, char[] name, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
