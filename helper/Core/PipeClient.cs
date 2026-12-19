using System.Text;
using System.Text.Json;
using System.IO;

namespace DshSelectionHelper.Core;

/// <summary>
/// Authenticated, newline-delimited JSON channel to the Host over the private
/// stdin/stdout pipes inherited from the process that launched this helper.
/// </summary>
internal sealed class PipeClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private Stream? _input;
    private Stream? _output;
    private int _disconnected;
    private int _disposed;

    /// <summary>Raised on a worker thread for every non-empty incoming line.</summary>
    public event Action<string>? LineReceived;

    /// <summary>Raised once on a worker thread when the Host pipe ends or fails.</summary>
    public event Action? Disconnected;

    public async Task ConnectAndSendHelloAsync(
        string token,
        TimeSpan connectTimeout,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _ = connectTimeout;
        cancellationToken.ThrowIfCancellationRequested();
        _input = Console.OpenStandardInput();
        _output = Console.OpenStandardOutput();

        // hello must be the first line the Host receives.
        await SendAsync(new { type = "hello", protocol = 1, token }, cancellationToken).ConfigureAwait(false);
        _ = Task.Run(ReadLoopAsync);
    }

    public Task SendAsync(object message, CancellationToken cancellationToken = default)
    {
        var line = JsonSerializer.Serialize(message, JsonOptions);
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        return SendBytesAsync(bytes, cancellationToken);
    }

    private async Task SendBytesAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        var output = _output ?? throw new InvalidOperationException("Helper channel is not connected.");
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            var input = _input;
            if (input is null)
            {
                return;
            }

            using var reader = new StreamReader(
                input,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
                detectEncodingFromByteOrderMarks: false,
                bufferSize: 16 * 1024,
                leaveOpen: true);

            while (true)
            {
                var line = await reader.ReadLineAsync(_lifetime.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (line.Length == 0 || string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    LineReceived?.Invoke(line);
                }
                catch (Exception exception)
                {
                    Diagnostics.LogException("pipe line handler", exception);
                }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // Normal local disposal.
        }
        catch (Exception exception)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                Diagnostics.LogException("pipe read loop", exception);
            }
        }
        finally
        {
            RaiseDisconnectedOnce();
        }
    }

    private void RaiseDisconnectedOnce()
    {
        if (Interlocked.Exchange(ref _disconnected, 1) == 0)
        {
            try
            {
                Disconnected?.Invoke();
            }
            catch (Exception exception)
            {
                Diagnostics.LogException("pipe disconnect handler", exception);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _lifetime.Cancel();
        }
        catch
        {
        }

        try
        {
            _input?.Dispose();
            _output?.Dispose();
        }
        catch
        {
        }

        Interlocked.Exchange(ref _disconnected, 1);
        _lifetime.Dispose();
        _writeGate.Dispose();
    }
}
