using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace NInferAutorun;

/// <summary>
/// TCP HTTP proxy in front of NInfer. Inspects the requested "model" — a runner
/// preset's alias (wire id), unique per runner even when several runners share
/// one artifact — launches the mapped runner when the loaded server does not
/// match, then streams the request through (rewriting the model to the
/// server-reported id) to the internal NInfer port.
/// </summary>
public sealed class ProxyEngine
{
    private readonly Func<StoreData> _store;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Process? _spawnedRunner;
    private readonly object _stateLock = new();
    private int _inFlight; // chat requests currently being forwarded to the loaded server
    private readonly object _loadSync = new();
    private Task<string?>? _loadTask; // in-flight LoadCoreAsync, joined by concurrent same-model requests
    private string _loadWire = "";
    private DateTime _lastSwitchUtc = DateTime.MinValue; // last model switch (cooldown anchor)
    // Fingerprint of the runner file last spawned by this process. --max-context
    // is a startup flag, so a runner edited since the spawn (e.g. only its
    // context changed) must restart the server even for the same wire id.
    private bool _hasSpawnedRunner;
    private string _spawnedWire = "";
    private string _spawnedRunnerPath = "";
    private DateTime _spawnedRunnerWriteUtc;
    private long _spawnedRunnerLength;

    private bool RunnerFileChanged(string wireId, string runnerPath)
    {
        if (!_hasSpawnedRunner) return false;
        if (!string.Equals(_spawnedWire, wireId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(_spawnedRunnerPath, runnerPath, StringComparison.OrdinalIgnoreCase))
            return true;
        try
        {
            var fi = new FileInfo(runnerPath);
            return fi.Exists && (fi.LastWriteTimeUtc != _spawnedRunnerWriteUtc || fi.Length != _spawnedRunnerLength);
        }
        catch { return false; }
    }

    public bool IsListening { get; private set; }
    public string LoadedWireId { get; private set; } = "";
    public string LoadedServerId { get; private set; } = ""; // model id reported by ninfer /v1/models
    public string LoadingTarget { get; private set; } = "";
    public event Action<string, string>? StateChanged; // (loadedWireId, loadingTarget)

    public ProxyEngine(Func<StoreData> store, Action<string> log)
    {
        _store = store;
        _log = log;
    }

    private void RaiseState()
    {
        lock (_stateLock) { }
        StateChanged?.Invoke(LoadedWireId, LoadingTarget);
    }

    public void Start()
    {
        if (IsListening) return;
        var s = _store().Settings;
        var addr = s.BindAllInterfaces ? IPAddress.Any : IPAddress.Loopback;
        _listener = new TcpListener(addr, s.ListenPort);
        _cts = new CancellationTokenSource();
        _listener.Start();
        IsListening = true;
        _log($"Proxy listening on {(s.BindAllInterfaces ? "0.0.0.0" : "127.0.0.1")}:{s.ListenPort} -> 127.0.0.1:{s.InternalPort}");
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(token); }
                catch { break; }
                _ = Task.Run(() => HandleClient(client));
            }
        });
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        IsListening = false;
        _log("Proxy stopped.");
    }

    // ---------- internal NInfer helpers ----------

    // Probe outcomes are kept distinct: collapsing "still loading" and "busy
    // serving" into "" made callers treat them as "a different model is
    // loaded" and reload the very model that was already serving/loading.
    private enum ProbeState { Ok, Loading, Busy, Unreachable }

    private async Task<(string Id, ProbeState State)> ProbeAsync(int internalPort)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var resp = await http.GetAsync($"http://127.0.0.1:{internalPort}/v1/models");
            if ((int)resp.StatusCode == 503)
            {
                var body = await resp.Content.ReadAsStringAsync();
                return body.Contains("model_loading") ? ("", ProbeState.Loading) : ("", ProbeState.Busy);
            }
            if (!resp.IsSuccessStatusCode) return ("", ProbeState.Busy);
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0)
                return (data[0].TryGetProperty("id", out var id) ? id.GetString() ?? "" : "", ProbeState.Ok);
            return ("", ProbeState.Busy);
        }
        catch (TaskCanceledException) { return ("", ProbeState.Busy); } // 2s timeout: server busy on its single lane
        catch (HttpRequestException) { return ("", ProbeState.Unreachable); }
        catch { return ("", ProbeState.Unreachable); }
    }

    private async Task<string> GetInternalModelIdAsync(int internalPort, CancellationToken ct = default)
        => (await ProbeAsync(internalPort)).Id;

    /// <summary>Polls until wireId is served (Found), a different model is served (OtherId), or timeout.</summary>
    private async Task<(bool Found, string? OtherId)> WaitForWireAsync(int internalPort, string wireId, int timeoutSec)
    {
        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(1, timeoutSec));
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(1000);
            var (id, state) = await ProbeAsync(internalPort);
            if (state == ProbeState.Ok)
                return string.Equals(id, wireId, StringComparison.OrdinalIgnoreCase) ? (true, null) : (false, id);
        }
        return (false, null);
    }

    public async Task RefreshLoadedAsync()
    {
        var s = _store().Settings;
        var id = await GetInternalModelIdAsync(s.InternalPort);
        if (id != LoadedWireId) { LoadedWireId = id; RaiseState(); }
    }

    /// <summary>Ensures the server for wireId is loaded. Returns null on success, error text on failure.</summary>
    public async Task<string?> EnsureLoadedAsync(string wireId, bool bypassCooldown = false, bool forceReload = false)
    {
        var store = _store();
        var s = store.Settings;
        var entry = store.Models.FirstOrDefault(m => m.Enabled && string.Equals(m.WireId, wireId, StringComparison.OrdinalIgnoreCase));
        if (entry == null)
            return $"unknown model '{wireId}'. Known: {string.Join(", ", store.Models.Where(m => m.Enabled).Select(m => m.WireId))}";

        // A changed runner file (or an explicit manual reload) invalidates the
        // fast paths below: startup flags such as --max-context only take
        // effect when the server process restarts.
        var staleRunner = forceReload || RunnerFileChanged(wireId, entry.RunnerPath);

        var probe = await ProbeAsync(s.InternalPort);
        if (!staleRunner && probe.State == ProbeState.Ok && (string.Equals(probe.Id, wireId, StringComparison.OrdinalIgnoreCase) || string.Equals(LoadedWireId, wireId, StringComparison.OrdinalIgnoreCase)))
        {
            LoadedServerId = probe.Id;
            if (!string.Equals(LoadedWireId, wireId, StringComparison.OrdinalIgnoreCase)) { LoadedWireId = wireId; RaiseState(); }
            return null;
        }
        // Probe timed out because the server is busy serving and we last loaded
        // this model: forward instead of reloading. (A busy probe used to read
        // as "" and trigger a reload of the model already serving.)
        if (!staleRunner && probe.State == ProbeState.Busy && string.Equals(LoadedWireId, wireId, StringComparison.OrdinalIgnoreCase))
            return null;
        if (probe.State == ProbeState.Loading && string.Equals(LoadingTarget, wireId, StringComparison.OrdinalIgnoreCase))
        {
            var waited = await WaitForWireAsync(s.InternalPort, wireId, Math.Max(10, s.LoadTimeoutSeconds));
            if (waited.Found) { LoadedWireId = wireId; RaiseState(); return null; }
            if (waited.OtherId == null) return $"timed out waiting for '{wireId}' to finish loading.";
        }

        // Join an in-flight load for the same model instead of spawning a duplicate runner.
        Task<string?> task;
        lock (_loadSync)
        {
            if (_loadTask is { IsCompleted: false } existing && string.Equals(_loadWire, wireId, StringComparison.OrdinalIgnoreCase))
                task = existing;
            else
            {
                _loadWire = wireId;
                _loadTask = LoadCoreAsync(wireId, entry, s, bypassCooldown, forceReload);
                task = _loadTask;
            }
        }
        return await task;
    }

    private async Task<string?> LoadCoreAsync(string wireId, ModelEntry entry, AppSettings s, bool bypassCooldown, bool forceReload = false)
    {
        await _loadLock.WaitAsync();
        try
        {
            var staleRunner = forceReload || RunnerFileChanged(wireId, entry.RunnerPath);
            // Re-check inside the lock: another request may have loaded it meanwhile.
            var probe = await ProbeAsync(s.InternalPort);
            string current;
            if (!staleRunner && probe.State == ProbeState.Ok && (string.Equals(probe.Id, wireId, StringComparison.OrdinalIgnoreCase) || string.Equals(LoadedWireId, wireId, StringComparison.OrdinalIgnoreCase)))
            {
                LoadedServerId = probe.Id;
                LoadedWireId = wireId; RaiseState();
                return null;
            }
            if (!staleRunner && probe.State == ProbeState.Busy && string.Equals(LoadedWireId, wireId, StringComparison.OrdinalIgnoreCase))
                return null;
            if (probe.State == ProbeState.Loading)
            {
                // Something (our joined load, or a manually started runner) is loading:
                // wait for it to settle instead of killing it with a duplicate spawn.
                var waited = await WaitForWireAsync(s.InternalPort, wireId, Math.Max(10, s.LoadTimeoutSeconds));
                if (waited.Found) { LoadedWireId = wireId; RaiseState(); return null; }
                if (waited.OtherId == null) return $"timed out waiting for '{wireId}' to finish loading.";
                current = waited.OtherId;
            }
            else current = probe.Id;

            // Drain: never kill the loaded server mid-response for another request.
            var drainDeadline = DateTime.UtcNow.AddSeconds(120);
            while (Volatile.Read(ref _inFlight) > 0 && DateTime.UtcNow < drainDeadline)
            {
                _log($"Waiting for {_inFlight} in-flight request(s) to finish before switching to '{wireId}'...");
                await Task.Delay(500);
                current = await GetInternalModelIdAsync(s.InternalPort);
                if (!staleRunner && !string.IsNullOrEmpty(current) && (string.Equals(current, wireId, StringComparison.OrdinalIgnoreCase) || string.Equals(LoadedWireId, wireId, StringComparison.OrdinalIgnoreCase)))
                { LoadedServerId = current; LoadedWireId = wireId; RaiseState(); return null; }
            }

            // Final recheck after the drain: never reload the model already serving
            // (the drain wait can outlast the deadline on long generations),
            // unless the runner file changed / a reload was forced.
            current = await GetInternalModelIdAsync(s.InternalPort);
            if (!staleRunner && !string.IsNullOrEmpty(current) && (string.Equals(current, wireId, StringComparison.OrdinalIgnoreCase) || string.Equals(LoadedWireId, wireId, StringComparison.OrdinalIgnoreCase)))
            {
                LoadedServerId = current; LoadedWireId = wireId; RaiseState();
                return null;
            }
            if (!staleRunner && string.IsNullOrEmpty(current) && string.Equals(LoadedWireId, wireId, StringComparison.OrdinalIgnoreCase))
            {
                var probeNow = await ProbeAsync(s.InternalPort);
                if (probeNow.State is ProbeState.Loading or ProbeState.Busy) return null;
            }

            // Switch cooldown: space out switches to different models by waiting out
            // the remainder here instead of failing the request. The caller's prompt
            // simply proceeds once the cooldown expires and the load completes.
            // Requests for the currently loaded model never reach here (fast paths
            // above) and are not delayed. Manual loads (dashboard/tray) bypassCooldown.
            if (!bypassCooldown && s.ModelSwitchCooldownSeconds > 0 && _lastSwitchUtc != DateTime.MinValue)
            {
                var cooldownEnd = _lastSwitchUtc.AddSeconds(s.ModelSwitchCooldownSeconds);
                var remaining = cooldownEnd - DateTime.UtcNow;
                if (remaining > TimeSpan.Zero)
                {
                    _log($"Switch cooldown active: waiting {remaining.TotalSeconds:0}s before switching to '{wireId}' (last switch {_lastSwitchUtc:HH:mm:ss} UTC, cooldown {s.ModelSwitchCooldownSeconds}s)...");
                    await Task.Delay(remaining.Add(TimeSpan.FromMilliseconds(250)));
                }
            }

            if (!File.Exists(entry.RunnerPath))
                return $"runner not found for '{wireId}': {entry.RunnerPath}";

            try
            {
                var fi = new FileInfo(entry.RunnerPath);
                _hasSpawnedRunner = true;
                _spawnedWire = wireId;
                _spawnedRunnerPath = entry.RunnerPath;
                _spawnedRunnerWriteUtc = fi.LastWriteTimeUtc;
                _spawnedRunnerLength = fi.Length;
            }
            catch { }

            LoadingTarget = wireId; RaiseState();
            _log($"Loading '{wireId}' via {Path.GetFileName(entry.RunnerPath)} (currently: {(string.IsNullOrEmpty(current) ? "none" : current)}) ...");

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{entry.RunnerPath}\"\"",
                WorkingDirectory = s.NinferRoot,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            // Sanitize: inherited NINFER_* from the app's own launch environment must not
            // leak into run.bat (it forwards any defined var to ninfer-serve).
            foreach (var key in psi.Environment.Keys.Where(k => k.StartsWith("NINFER_", StringComparison.OrdinalIgnoreCase)).ToList())
                psi.Environment.Remove(key);
            psi.Environment["NINFER_PORT"] = s.InternalPort.ToString();
            psi.Environment["NINFER_STOP_PORT"] = s.InternalPort.ToString();
            psi.Environment["NINFER_HOST"] = "127.0.0.1";

            var logPath = Path.Combine(s.SaveRunnersFolder, "..", "autorun", $"runner-{RunnerTemplate.Slug(wireId)}.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            using (var logWriter = new StreamWriter(logPath, append: true) { AutoFlush = true })
            {
                logWriter.WriteLine($"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss} launching {entry.RunnerPath} for {wireId}");

                _spawnedRunner = new Process { StartInfo = psi };
                _spawnedRunner.OutputDataReceived += (_, e) => { if (e.Data != null) { _log($"[{wireId}] {e.Data}"); try { logWriter.WriteLine(e.Data); } catch { } } };
                _spawnedRunner.ErrorDataReceived += (_, e) => { if (e.Data != null) { _log($"[{wireId}] {e.Data}"); try { logWriter.WriteLine(e.Data); } catch { } } };
                _spawnedRunner.Start();
                try { _spawnedRunner.StandardInput.Close(); } catch { } // EOF: a runner stuck on `pause` after failure exits instead of hanging
                _spawnedRunner.BeginOutputReadLine();
                _spawnedRunner.BeginErrorReadLine();

                var deadline = DateTime.UtcNow.AddSeconds(Math.Max(10, s.LoadTimeoutSeconds));
                while (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(1000);
                    current = await GetInternalModelIdAsync(s.InternalPort);
                    if (!string.IsNullOrEmpty(current))
                    {
                        // Server is up. Accept it: the reported id can differ from our wire id
                        // (e.g. glimmer15 reports "Muse-Glimmer-1.5-30B-NInfer-3090").
                        LoadedWireId = wireId;
                        LoadedServerId = current;
                        LoadingTarget = "";
                        _lastSwitchUtc = DateTime.UtcNow;
                        RaiseState();
                        _log($"Loaded '{wireId}' (server reports '{current}').");
                        return null;
                    }
                    if (_spawnedRunner.HasExited)
                    {
                        // The runner bat ended without the server coming up: fail fast.
                        // (cmd may exit right after spawning a detached child in exotic cases;
                        // the models check above already had its chance this iteration.)
                        var err = $"runner for '{wireId}' exited (code {_spawnedRunner.ExitCode}) before becoming ready. See {logPath}";
                        _log(err);
                        LoadingTarget = ""; RaiseState();
                        return err;
                    }
                }
                try { if (!_spawnedRunner.HasExited) _spawnedRunner.Kill(entireProcessTree: true); } catch { }
                var timeoutErr = $"timed out after {s.LoadTimeoutSeconds}s loading '{wireId}'. See {logPath}";
                _log(timeoutErr);
                LoadingTarget = ""; RaiseState();
                return timeoutErr;
            }
        }
        catch (Exception ex)
        {
            _log($"loading '{wireId}' failed: {ex.Message}");
            LoadingTarget = ""; RaiseState();
            return $"load failed for '{wireId}': {ex.Message}";
        }
        finally
        {
            _loadLock.Release();
        }
    }

    /// <summary>Stops whatever NInfer serves on the given port (only if it is ninfer-serve.exe).</summary>
    public void StopNinferOnPort(int port)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -Command \"$p=(Get-NetTCPConnection -LocalPort " + port + " -State Listen -ErrorAction SilentlyContinue).OwningProcess | Select-Object -Unique; foreach($id in $p){ $proc=Get-Process -Id $id -ErrorAction SilentlyContinue; if($proc -and $proc.ProcessName -like 'ninfer*'){ Write-Host ('Stopping ' + $proc.ProcessName + ' pid ' + $id); Stop-Process -Id $id -Force } }\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var proc = Process.Start(psi);
            proc!.WaitForExit(15000);
            _log($"Stop-ninfer on port {port}: done.");
        }
        catch (Exception ex) { _log($"Stop-ninfer on port {port} failed: {ex.Message}"); }
        LoadedWireId = "";
        RaiseState();
    }

    // ---------- HTTP handling ----------

    private async Task HandleClient(TcpClient client)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var headerBytes = await ReadUntilAsync(stream, new byte[] { 13, 10, 13, 10 }, 64 * 1024);
                if (headerBytes == null) return;
                var headerText = Encoding.ASCII.GetString(headerBytes);
                var lines = headerText.Split("\r\n");
                if (lines.Length == 0) return;
                var first = lines[0].Split(' ');
                if (first.Length < 2) return;
                var method = first[0];
                var rawPath = first[1];
                var path = rawPath.Split('?')[0];
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in lines.Skip(1))
                {
                    var i = line.IndexOf(':');
                    if (i > 0) headers[line[..i].Trim()] = line[(i + 1)..].Trim();
                }
                if (headers.TryGetValue("Expect", out var expect) && expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
                    await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"));

                byte[] body = Array.Empty<byte>();
                Stream bodyStream = PrefixedStream.Wrap(stream);
                if (headers.TryGetValue("Transfer-Encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
                    body = await ReadChunkedAsync(bodyStream);
                else if (headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var len) && len > 0)
                    body = await ReadExactAsync(bodyStream, len);

                var store = _store();
                var internalPort = store.Settings.InternalPort;

                if (path == "/autorun/status" && method == "GET")
                {
                    var payload = JsonSerializer.Serialize(new
                    {
                        listening = IsListening,
                        listenPort = store.Settings.ListenPort,
                        internalPort,
                        loaded = LoadedWireId,
                        loading = LoadingTarget,
                    });
                    await WriteJsonAsync(stream, 200, payload);
                    return;
                }

                if (path == "/autorun/load" && method == "POST")
                {
                    string model = "";
                    try { using var doc = JsonDocument.Parse(body); model = doc.RootElement.TryGetProperty("model", out var m) ? m.GetString() ?? "" : ""; } catch { }
                    if (string.IsNullOrWhiteSpace(model)) { await WriteJsonAsync(stream, 400, "{\"error\":{\"message\":\"autorun: missing model field\"}}"); return; }
                    var err = await EnsureLoadedAsync(model);
                    await WriteJsonAsync(stream, err == null ? 200 : 503,
                        err == null ? $"{{\"loaded\":\"{model}\"}}" : $"{{\"error\":{{\"message\":\"autorun: {EscapeJson(err)}\"}}}}");
                    return;
                }

                bool isChat = path is "/v1/chat/completions" or "/v1/responses" or "/v1/completions";
                if (isChat && method == "POST")
                {
                    string model = "";
                    try { using var doc = JsonDocument.Parse(body); model = doc.RootElement.TryGetProperty("model", out var m) ? m.GetString() ?? "" : ""; } catch { }
                    if (string.IsNullOrWhiteSpace(model)) { await WriteJsonAsync(stream, 400, "{\"error\":{\"message\":\"autorun: missing model field\"}}"); return; }
                    var err = await EnsureLoadedAsync(model);
                    if (err != null) { await WriteJsonAsync(stream, 503, $"{{\"error\":{{\"message\":\"autorun: {EscapeJson(err)}\"}}}}"); return; }
                    // The proxy wire id (e.g. "glimmer15") may differ from the server's actual
                    // model id (e.g. "Muse-Glimmer-1.5-30B-NInfer-3090"); rewrite so ninfer accepts it.
                    var serverId = LoadedServerId;
                    if (!string.IsNullOrWhiteSpace(serverId) && !string.Equals(model, serverId, StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            var node = System.Text.Json.Nodes.JsonNode.Parse(body);
                            if (node is System.Text.Json.Nodes.JsonObject obj) { obj["model"] = serverId; body = Encoding.UTF8.GetBytes(obj.ToJsonString()); }
                        }
                        catch { }
                    }
                }
                else if (path == "/v1/models" && method == "GET")
                {
                    var current = await GetInternalModelIdAsync(internalPort);
                    if (string.IsNullOrEmpty(current))
                    {
                        // Nothing loaded yet: return the known catalog so client discovery works.
                        var items = string.Join(",", store.Models.Where(m => m.Enabled).Select(m =>
                            $"{{\"id\":\"{EscapeJson(m.WireId)}\",\"object\":\"model\",\"owned_by\":\"ninfer-autorun\"}}"));
                        await WriteJsonAsync(stream, 200, $"{{\"object\":\"list\",\"data\":[{items}]}}");
                        return;
                    }
                }

                if (isChat)
                {
                    Interlocked.Increment(ref _inFlight);
                    try { await ForwardAsync(stream, method, rawPath, headers, body, internalPort); }
                    finally { Interlocked.Decrement(ref _inFlight); }
                }
                else
                {
                    await ForwardAsync(stream, method, rawPath, headers, body, internalPort);
                }
            }
        }
        catch (Exception ex)
        {
            _log($"proxy client error: {ex.Message}");
        }
    }

    private async Task ForwardAsync(NetworkStream clientStream, string method, string rawPath,
        Dictionary<string, string> headers, byte[] body, int internalPort)
    {
        using var upstream = new TcpClient();
        try { await upstream.ConnectAsync(IPAddress.Loopback, internalPort); }
        catch (SocketException ex)
        {
            _log($"upstream connect to 127.0.0.1:{internalPort} failed ({ex.Message}) for {method} {rawPath}");
            await WriteJsonAsync(clientStream, 503, $"{{\"error\":{{\"message\":\"autorun: internal NInfer not reachable on port {internalPort}\" }} }}");
            return;
        }
        var up = upstream.GetStream();
        var sb = new StringBuilder();
        sb.Append($"{method} {rawPath} HTTP/1.1\r\n");
        sb.Append($"Host: 127.0.0.1:{internalPort}\r\n");
        foreach (var kv in headers)
        {
            if (kv.Key.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("Expect", StringComparison.OrdinalIgnoreCase))
                continue;
            sb.Append($"{kv.Key}: {kv.Value}\r\n");
        }
        sb.Append("Connection: close\r\n");
        if (body.Length > 0 || method is "POST" or "PUT" or "PATCH")
            sb.Append($"Content-Length: {body.Length}\r\n");
        sb.Append("\r\n");
        await up.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()));
        if (body.Length > 0) await up.WriteAsync(body);
        // Relay the whole response (headers + streamed body) until upstream closes.
        var buf = new byte[64 * 1024];
        int n;
        while ((n = await up.ReadAsync(buf)) > 0)
        {
            await clientStream.WriteAsync(buf.AsMemory(0, n));
            await clientStream.FlushAsync();
        }
    }

    // ---------- low-level helpers ----------

    private static string EscapeJson(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static async Task WriteJsonAsync(NetworkStream stream, int status, string json)
    {
        var reason = status == 200 ? "OK" : status == 400 ? "Bad Request" : "Service Unavailable";
        var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(json)}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
        await stream.WriteAsync(Encoding.UTF8.GetBytes(json));
        await stream.FlushAsync();
    }

    private static async Task<byte[]?> ReadUntilAsync(NetworkStream stream, byte[] terminator, int max)
    {
        var ms = new MemoryStream();
        var buf = new byte[4096];
        while (ms.Length < max)
        {
            int n = await stream.ReadAsync(buf);
            if (n == 0) break;
            ms.Write(buf, 0, n);
            var data = ms.ToArray();
            for (int i = 0; i + terminator.Length <= data.Length; i++)
            {
                bool hit = true;
                for (int j = 0; j < terminator.Length; j++) if (data[i + j] != terminator[j]) { hit = false; break; }
                if (hit)
                {
                    // Any bytes past the terminator belong to the body; push them back via a buffered wrapper is
                    // complex, and OpenAI clients wait for 100-continue / send body after headers, so in practice
                    // the terminator is the last byte of the read. Handle the general case by returning the head
                    // and stashing leftover in a prepend stream is avoided by reading byte-wise below if needed.
                    var head = data[..(i + terminator.Length)];
                    var leftover = data[(i + terminator.Length)..];
                    if (leftover.Length > 0) PrefixedStream.PushBack(stream, leftover);
                    return head;
                }
            }
        }
        return ms.Length > 0 ? ms.ToArray() : null;
    }

    private static async Task<byte[]> ReadExactAsync(Stream stream, int len)
    {
        var buf = new byte[len];
        int off = 0;
        while (off < len)
        {
            int n = await stream.ReadAsync(buf.AsMemory(off));
            if (n == 0) break;
            off += n;
        }
        return off == len ? buf : buf[..off];
    }

    private static async Task<byte[]> ReadChunkedAsync(Stream stream)
    {
        using var ms = new MemoryStream();
        var lineBuf = new byte[1024];
        while (true)
        {
            var sizeLine = await ReadLineAsync(stream, lineBuf);
            if (string.IsNullOrEmpty(sizeLine)) break;
            var semi = sizeLine.IndexOf(';');
            if (semi >= 0) sizeLine = sizeLine[..semi];
            if (!int.TryParse(sizeLine.Trim(), System.Globalization.NumberStyles.HexNumber, null, out var size) || size == 0)
            {
                // consume trailers up to blank line (best effort, then done)
                while (true) { var t = await ReadLineAsync(stream, lineBuf); if (string.IsNullOrEmpty(t)) break; }
                break;
            }
            var chunk = await ReadExactAsync(stream, size);
            ms.Write(chunk);
            await ReadLineAsync(stream, lineBuf); // trailing CRLF
        }
        return ms.ToArray();
    }

    private static async Task<string> ReadLineAsync(Stream stream, byte[] buf)
    {
        var sb = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            int n = await stream.ReadAsync(one);
            if (n == 0) break;
            if (one[0] == (byte)'\n') break;
            if (one[0] != (byte)'\r') sb.Append((char)one[0]);
        }
        return sb.ToString();
    }

    /// <summary>Minimal push-back wrapper so header-read leftovers reach the body reader.</summary>
    private sealed class PrefixedStream : Stream
    {
        private static readonly Dictionary<Stream, byte[]> Leftovers = new();
        public static void PushBack(Stream inner, byte[] data)
        {
            if (!Leftovers.TryGetValue(inner, out var cur)) cur = Array.Empty<byte>();
            Leftovers[inner] = cur.Concat(data).ToArray();
        }
        public static Stream Wrap(Stream inner) => Leftovers.ContainsKey(inner) ? new PrefixedStream(inner) : inner;
        private readonly Stream _inner;
        private PrefixedStream(Stream inner) { _inner = inner; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Leftovers.TryGetValue(_inner, out var left) && left.Length > 0)
            {
                int take = Math.Min(count, left.Length);
                Array.Copy(left, 0, buffer, offset, take);
                Leftovers[_inner] = left[take..];
                return take;
            }
            return _inner.Read(buffer, offset, count);
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Leftovers.TryGetValue(_inner, out var left) && left.Length > 0)
            {
                int take = Math.Min(buffer.Length, left.Length);
                left.AsSpan(0, take).CopyTo(buffer.Span);
                Leftovers[_inner] = left[take..];
                return take;
            }
            return await _inner.ReadAsync(buffer, ct);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
