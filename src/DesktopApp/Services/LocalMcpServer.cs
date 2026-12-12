using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AndroidXYD.SharedContracts;
using AndroidXYD.SharedContracts.Services;
using Microsoft.Extensions.Logging;

namespace AndroidXYD.DesktopApp.Services;

/// <summary>
/// Localhost-only HTTP JSON-RPC 2.0 MCP server allowing AI clients to control Android XYD and the running Android device.
/// </summary>
public sealed class LocalMcpServer : IDisposable
{
    private readonly IAdbService _adbService;
    private readonly IEmulatorEngine _emulatorEngine;
    private readonly IDeviceManager _deviceManager;
    private readonly IFileTransferService _fileTransferService;
    private readonly IDiagnosticService _diagnosticService;
    private readonly IConfigurationService _configurationService;
    private readonly ILogger<LocalMcpServer> _logger;

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;

    public bool IsRunning => _listener?.IsListening == true;
    public int Port { get; private set; } = 3773;
    public string EndpointUrl => $"http://127.0.0.1:{Port}/mcp/";

    public event EventHandler<string>? LogMessage;
    public Func<string, Task>? NavigateAction { get; set; }
    public Func<Task>? QuickStartAction { get; set; }
    public Func<Task>? StopActiveAction { get; set; }

    public LocalMcpServer(
        IAdbService adbService,
        IEmulatorEngine emulatorEngine,
        IDeviceManager deviceManager,
        IFileTransferService fileTransferService,
        IDiagnosticService diagnosticService,
        IConfigurationService configurationService,
        ILogger<LocalMcpServer> logger)
    {
        _adbService = adbService;
        _emulatorEngine = emulatorEngine;
        _deviceManager = deviceManager;
        _fileTransferService = fileTransferService;
        _diagnosticService = diagnosticService;
        _configurationService = configurationService;
        _logger = logger;
    }

    public void Start(int port = 3773)
    {
        if (IsRunning) return;
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "Port must be between 1 and 65535.");
        }

        Port = port;
        var cts = new CancellationTokenSource();
        var listener = new HttpListener();
        try
        {
            listener.Prefixes.Add(EndpointUrl);
            listener.Start();

            _cts = cts;
            _listener = listener;
            var token = cts.Token;

            EmitLog($"MCP Server listening on {EndpointUrl}");
            _ = Task.Run(() => ListenLoopAsync(listener, token), CancellationToken.None);
        }
        catch
        {
            try { listener.Stop(); } catch { }
            try { listener.Close(); } catch { }
            try { cts.Dispose(); } catch { }
            _listener = null;
            _cts = null;
            throw;
        }
    }

    public void Stop()
    {
        var cts = _cts;
        var listener = _listener;
        _cts = null;
        _listener = null;

        try { cts?.Cancel(); } catch { }
        if (listener is not null)
        {
            try { listener.Stop(); } catch { }
            try { listener.Close(); } catch { }
        }
        try { cts?.Dispose(); } catch { }

        EmitLog("MCP Server stopped.");
    }

    private async Task ListenLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            try
            {
                var ctx = await listener.GetContextAsync().WaitAsync(ct);
                _ = Task.Run(() => HandleRequestAsync(ctx, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "MCP listener error");
            }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            ctx.Response.ContentType = "application/json";
            ctx.Response.AddHeader("Access-Control-Allow-Origin", "*");
            ctx.Response.AddHeader("Access-Control-Allow-Headers", "Content-Type");

            if (ctx.Request.HttpMethod.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = 204;
                return;
            }

            if (ctx.Request.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                var health = JsonSerializer.Serialize(new
                {
                    name = "Android XYD MCP Server",
                    version = ProductConstants.AppVersion,
                    endpoint = EndpointUrl,
                    status = "running"
                });
                await WriteResponseAsync(ctx.Response, 200, health, ct);
                return;
            }

            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync(ct);
            JsonNode? request;
            try
            {
                request = JsonNode.Parse(body);
            }
            catch
            {
                await WriteResponseAsync(ctx.Response, 400, "{\"jsonrpc\":\"2.0\",\"error\":{\"code\":-32700,\"message\":\"Parse error\"}}", ct);
                return;
            }

            var id = request?["id"]?.DeepClone();
            var method = request?["method"]?.GetValue<string>() ?? string.Empty;
            var @params = request?["params"] as JsonObject;

            EmitLog($"<- {method}");

            JsonObject responseObj = method switch
            {
                "initialize" => BuildResult(id, new JsonObject
                {
                    ["protocolVersion"] = "2024-11-05",
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject
                    {
                        ["name"] = "android-xyd-mcp",
                        ["version"] = ProductConstants.AppVersion
                    }
                }),
                "notifications/initialized" => BuildResult(id, new JsonObject()),
                "tools/list" => BuildResult(id, new JsonObject { ["tools"] = GetToolDefinitions() }),
                "tools/call" => await ExecuteToolCallAsync(id, @params, ct),
                _ => BuildError(id, -32601, $"Method not found: {method}")
            };

            await WriteResponseAsync(ctx.Response, 200, responseObj.ToJsonString(), ct);
        }
        catch (OperationCanceledException)
        {
            // Server shutting down
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
        {
            _logger.LogDebug(ex, "MCP client disconnected or response stream error");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unhandled error processing MCP request");
            try
            {
                var errJson = BuildError(null, -32603, "Internal server error").ToJsonString();
                await WriteResponseAsync(ctx.Response, 500, errJson, ct);
            }
            catch { }
        }
        finally
        {
            try { ctx.Response.Close(); } catch { }
        }
    }

    private async Task<JsonObject> ExecuteToolCallAsync(JsonNode? id, JsonObject? @params, CancellationToken ct)
    {
        var toolName = @params?["name"]?.GetValue<string>() ?? string.Empty;
        var args = @params?["arguments"] as JsonObject ?? new JsonObject();
        EmitLog($"   call: {toolName}");

        try
        {
            string textResult = toolName switch
            {
                "android_status" => await ToolStatusAsync(ct),
                "android_boot" => await ToolBootAsync(),
                "android_stop" => await ToolStopAsync(),
                "android_shell" => await ToolShellAsync(args, ct),
                "android_install_apk" => await ToolInstallApkAsync(args, ct),
                "android_push_file" => await ToolPushFileAsync(args, ct),
                "android_pull_file" => await ToolPullFileAsync(args, ct),
                "android_keyevent" => await ToolKeyEventAsync(args, ct),
                "android_tap" => await ToolTapAsync(args, ct),
                "android_text" => await ToolInputTextAsync(args, ct),
                "android_screenshot" => await ToolScreenshotAsync(ct),
                "app_navigate" => await ToolNavigateAsync(args),
                _ => throw new InvalidOperationException($"Unknown tool: {toolName}")
            };

            return BuildResult(id, new JsonObject
            {
                ["content"] = new JsonArray
                {
                    new JsonObject { ["type"] = "text", ["text"] = textResult }
                }
            });
        }
        catch (Exception ex)
        {
            EmitLog($"   error: {ex.Message}");
            return BuildResult(id, new JsonObject
            {
                ["isError"] = true,
                ["content"] = new JsonArray
                {
                    new JsonObject { ["type"] = "text", ["text"] = ex.Message }
                }
            });
        }
    }

    private async Task<string> ToolStatusAsync(CancellationToken ct)
    {
        var diag = await _diagnosticService.CollectAsync(ct);
        var serials = await _adbService.GetConnectedSerialsAsync(ct);
        var devices = await _deviceManager.GetDevicesAsync(ct);
        return JsonSerializer.Serialize(new
        {
            product = ProductConstants.ProductName,
            version = ProductConstants.AppVersion,
            acceleration = diag.AccelerationStatus,
            connectedSerials = serials,
            devices = devices.Select(d => new { d.Id, d.Name, d.ApiLevel, running = _emulatorEngine.IsDeviceRunning(d.Id) })
        });
    }

    private async Task<string> ToolBootAsync()
    {
        if (QuickStartAction is null) throw new InvalidOperationException("Boot action unavailable.");
        await QuickStartAction();
        return "Android XYD boot initiated.";
    }

    private async Task<string> ToolStopAsync()
    {
        if (StopActiveAction is null) throw new InvalidOperationException("Stop action unavailable.");
        await StopActiveAction();
        return "Android XYD emulator stopped.";
    }

    private async Task<string> ToolShellAsync(JsonObject args, CancellationToken ct)
    {
        var serial = await RequireSerialAsync(ct);
        var command = args["command"]?.GetValue<string>() ?? throw new ArgumentException("command is required");
        return await _adbService.ExecuteShellAsync(serial, command, ct);
    }

    private async Task<string> ToolInstallApkAsync(JsonObject args, CancellationToken ct)
    {
        var serial = await RequireSerialAsync(ct);
        var apkPath = args["apkPath"]?.GetValue<string>() ?? throw new ArgumentException("apkPath is required");
        await _adbService.InstallApkAsync(serial, apkPath, ct);
        return $"Installed {apkPath} on {serial}.";
    }

    private async Task<string> ToolPushFileAsync(JsonObject args, CancellationToken ct)
    {
        var serial = await RequireSerialAsync(ct);
        var localPath = args["localPath"]?.GetValue<string>() ?? throw new ArgumentException("localPath is required");
        var remotePath = args["remotePath"]?.GetValue<string>() ?? $"/sdcard/Download/{Path.GetFileName(localPath)}";
        await _fileTransferService.PushFileAsync(serial, localPath, remotePath, null, ct);
        return $"Pushed {localPath} -> {remotePath}";
    }

    private async Task<string> ToolPullFileAsync(JsonObject args, CancellationToken ct)
    {
        var serial = await RequireSerialAsync(ct);
        var remotePath = args["remotePath"]?.GetValue<string>() ?? throw new ArgumentException("remotePath is required");
        var localPath = args["localPath"]?.GetValue<string>()
            ?? Path.Combine(_configurationService.Current.ExportsPath, Path.GetFileName(remotePath));
        await _fileTransferService.PullFileAsync(serial, remotePath, localPath, null, ct);
        return $"Pulled {remotePath} -> {localPath}";
    }

    private async Task<string> ToolKeyEventAsync(JsonObject args, CancellationToken ct)
    {
        var serial = await RequireSerialAsync(ct);
        var keyCode = args["keyCode"]?.GetValue<int>() ?? throw new ArgumentException("keyCode is required");
        await _adbService.ExecuteShellAsync(serial, $"input keyevent {keyCode}", ct);
        return $"Sent keyevent {keyCode}.";
    }

    private async Task<string> ToolTapAsync(JsonObject args, CancellationToken ct)
    {
        var serial = await RequireSerialAsync(ct);
        var x = args["x"]?.GetValue<int>() ?? throw new ArgumentException("x is required");
        var y = args["y"]?.GetValue<int>() ?? throw new ArgumentException("y is required");
        await _adbService.ExecuteShellAsync(serial, $"input tap {x} {y}", ct);
        return $"Tapped ({x}, {y}).";
    }

    private async Task<string> ToolInputTextAsync(JsonObject args, CancellationToken ct)
    {
        var serial = await RequireSerialAsync(ct);
        var text = args["text"]?.GetValue<string>() ?? throw new ArgumentException("text is required");
        var escaped = text.Replace(" ", "%s");
        await _adbService.ExecuteShellAsync(serial, $"input text \"{escaped}\"", ct);
        return "Text sent.";
    }

    private async Task<string> ToolScreenshotAsync(CancellationToken ct)
    {
        var serial = await RequireSerialAsync(ct);
        var dir = Path.Combine(_configurationService.Current.SharedFolderPath, "Screenshots");
        var path = Path.Combine(dir, $"AndroidXYD_MCP_{DateTime.Now:yyyyMMdd_HHmmss}.png");
        await _adbService.CaptureScreenshotAsync(serial, path, ct);
        return path;
    }

    private async Task<string> ToolNavigateAsync(JsonObject args)
    {
        var tab = args["tab"]?.GetValue<string>() ?? throw new ArgumentException("tab is required");
        if (NavigateAction is not null) await NavigateAction(tab);
        return $"Navigated to {tab}.";
    }

    private async Task<string> RequireSerialAsync(CancellationToken ct)
    {
        var serials = await _adbService.GetConnectedSerialsAsync(ct);
        return serials.FirstOrDefault()
            ?? throw new InvalidOperationException("No running Android device connected.");
    }

    private static JsonArray GetToolDefinitions() => new()
    {
        MakeTool("android_status", "Get Android XYD status, WHPX acceleration, and connected devices.", new JsonObject()),
        MakeTool("android_boot", "Boot the default Android 17 virtual device inside Android XYD.", new JsonObject()),
        MakeTool("android_stop", "Stop the currently running Android virtual device.", new JsonObject()),
        MakeTool("android_shell", "Execute an ADB shell command on the running Android device.", new JsonObject
        {
            ["command"] = new JsonObject { ["type"] = "string", ["description"] = "Shell command to execute" }
        }, ["command"]),
        MakeTool("android_install_apk", "Install an APK file onto the running Android device.", new JsonObject
        {
            ["apkPath"] = new JsonObject { ["type"] = "string", ["description"] = "Local path to .apk file" }
        }, ["apkPath"]),
        MakeTool("android_push_file", "Push a local file to the Android device.", new JsonObject
        {
            ["localPath"] = new JsonObject { ["type"] = "string" },
            ["remotePath"] = new JsonObject { ["type"] = "string" }
        }, ["localPath"]),
        MakeTool("android_pull_file", "Pull a file from the Android device to PC.", new JsonObject
        {
            ["remotePath"] = new JsonObject { ["type"] = "string" },
            ["localPath"] = new JsonObject { ["type"] = "string" }
        }, ["remotePath"]),
        MakeTool("android_keyevent", "Send an Android keyevent code (e.g., 3=Home, 4=Back, 26=Power).", new JsonObject
        {
            ["keyCode"] = new JsonObject { ["type"] = "integer" }
        }, ["keyCode"]),
        MakeTool("android_tap", "Tap screen coordinates (x, y) on the running Android device.", new JsonObject
        {
            ["x"] = new JsonObject { ["type"] = "integer" },
            ["y"] = new JsonObject { ["type"] = "integer" }
        }, ["x", "y"]),
        MakeTool("android_text", "Type text into the focused Android input field.", new JsonObject
        {
            ["text"] = new JsonObject { ["type"] = "string" }
        }, ["text"]),
        MakeTool("android_screenshot", "Capture a PNG screenshot of the Android screen and return its file path.", new JsonObject()),
        MakeTool("app_navigate", "Switch tabs inside the Android XYD desktop app (Home, Android, Devices, FileTransfer, ApkManager, DeveloperTools, MCP, Settings, About).", new JsonObject
        {
            ["tab"] = new JsonObject { ["type"] = "string" }
        }, ["tab"])
    };

    private static JsonObject MakeTool(string name, string description, JsonObject properties, string[]? required = null)
    {
        var reqArr = new JsonArray();
        if (required is not null)
        {
            foreach (var r in required) reqArr.Add(r);
        }
        return new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = properties,
                ["required"] = reqArr
            }
        };
    }

    private static JsonObject BuildResult(JsonNode? id, JsonObject result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["result"] = result
    };

    private static JsonObject BuildError(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
    };

    private static async Task WriteResponseAsync(HttpListenerResponse response, int statusCode, string json, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        response.StatusCode = statusCode;
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, ct);
    }

    private void EmitLog(string msg) => LogMessage?.Invoke(this, $"[{DateTime.Now:HH:mm:ss}] {msg}");

    public void Dispose() => Stop();
}
