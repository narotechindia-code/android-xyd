using System.Security.Cryptography;
using System.Text;
using AndroidXYD.SharedContracts.Services;
using Microsoft.Extensions.Logging;

namespace AndroidXYD.ClipboardService;

/// <summary>
/// Bidirectional host-guest clipboard synchronization with SHA-256 loop prevention.
/// Never logs clipboard contents.
/// </summary>
public sealed class HostGuestClipboardService : IClipboardService, IDisposable
{
    private readonly IAdbService _adbService;
    private readonly ILogger<HostGuestClipboardService> _logger;
    private string? _lastHostHash;
    private string? _lastGuestHash;
    private CancellationTokenSource? _pollCts;
    private string? _activeSerial;

    public bool IsEnabled { get; set; } = true;
    public bool IsConnected => !string.IsNullOrWhiteSpace(_activeSerial);

    public event EventHandler<string>? GuestClipboardUpdated;

    public HostGuestClipboardService(IAdbService adbService, ILogger<HostGuestClipboardService> logger)
    {
        _adbService = adbService;
        _logger = logger;
    }

    public void AttachDevice(string serial, Func<string?> readHostClipboard, Action<string> writeHostClipboard)
    {
        Detach();
        _activeSerial = serial;
        _pollCts = new CancellationTokenSource();
        var ct = _pollCts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (IsEnabled)
                    {
                        var hostText = readHostClipboard();
                        if (!string.IsNullOrEmpty(hostText))
                        {
                            var hostHash = ComputeHash(hostText);
                            if (hostHash != _lastHostHash && hostHash != _lastGuestHash)
                            {
                                _lastHostHash = hostHash;
                                await PushToGuestAsync(serial, hostText, ct);
                            }
                        }

                        var guestText = await PullFromGuestAsync(serial, ct);
                        if (!string.IsNullOrEmpty(guestText))
                        {
                            var guestHash = ComputeHash(guestText);
                            if (guestHash != _lastGuestHash && guestHash != _lastHostHash)
                            {
                                _lastGuestHash = guestHash;
                                writeHostClipboard(guestText);
                                GuestClipboardUpdated?.Invoke(this, guestText);
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug("Clipboard sync cycle encountered a transient error: {Type}", ex.GetType().Name);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(1200), ct);
            }
        }, ct);
    }

    public async Task PushToGuestAsync(string serial, string text, CancellationToken cancellationToken = default)
    {
        if (!IsEnabled || string.IsNullOrEmpty(text)) return;

        // Base64-encode to safely transport multiline and large text without shell-escaping issues
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        if (b64.Length <= 32768)
        {
            await _adbService.ExecuteShellAsync(
                serial,
                $"cmd clipboard set text \"$(echo '{b64}' | base64 -d)\"",
                cancellationToken);
        }
        else
        {
            // Chunked fallback via temp file on guest for very large clipboard payloads
            const string tmpRemote = "/data/local/tmp/xyd_clip.txt";
            await _adbService.ExecuteShellAsync(serial, $"rm -f {tmpRemote}", cancellationToken);
            const int chunkSize = 16384;
            for (int i = 0; i < b64.Length; i += chunkSize)
            {
                var chunk = b64.Substring(i, Math.Min(chunkSize, b64.Length - i));
                await _adbService.ExecuteShellAsync(serial, $"echo -n '{chunk}' >> {tmpRemote}.b64", cancellationToken);
            }
            await _adbService.ExecuteShellAsync(
                serial,
                $"base64 -d {tmpRemote}.b64 > {tmpRemote} && cmd clipboard set text \"$(cat {tmpRemote})\" && rm -f {tmpRemote} {tmpRemote}.b64",
                cancellationToken);
        }
    }

    public async Task<string?> PullFromGuestAsync(string serial, CancellationToken cancellationToken = default)
    {
        if (!IsEnabled) return null;
        var output = await _adbService.ExecuteShellAsync(serial, "cmd clipboard get", cancellationToken);
        return string.IsNullOrWhiteSpace(output) ? null : output.TrimEnd('\r', '\n');
    }

    public void Detach()
    {
        _pollCts?.Cancel();
        _pollCts?.Dispose();
        _pollCts = null;
        _activeSerial = null;
        _lastHostHash = null;
        _lastGuestHash = null;
    }

    public void Dispose() => Detach();

    private static string ComputeHash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes);
    }
}
