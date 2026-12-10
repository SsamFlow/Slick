using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Slick.Services;

public enum RelayConnectionState
{
    Disabled,
    Connecting,
    Connected,
    Reconnecting,
    FatalError
}

public sealed record RemoteCommand(string Action, string FromClientId);

public sealed class SsamFlowRelayService : IDisposable
{
    private const string AppId = "slick";

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private CancellationTokenSource? _cts;
    private ClientWebSocket? _ws;
    private Task? _loopTask;

    private string _relayBaseUrl = "https://relay.ssamflow.com";
    private string _originHeader = "https://slick.ssamflow.com";
    private string _room = "";
    private string _clientId = "";
    private string _hostKey = "";

    public RelayConnectionState State { get; private set; } = RelayConnectionState.Disabled;
    public int ConnectedRemotesCount { get; private set; }
    public string? LastError { get; private set; }

    private readonly HashSet<string> _onlineMembers = new(StringComparer.Ordinal);

    public event Action<RelayConnectionState, int, string?>? StateChanged;
    public event Action<RemoteCommand>? CommandReceived;

    internal static string ConnectionLabel(bool enabled, bool paired, RelayConnectionState state, int count)
    {
        if (!enabled) return "리모컨이 꺼져 있어요";
        if (!paired) return "QR 창을 열면 연결돼요";
        return state switch
        {
            RelayConnectionState.Connected when count > 0 => $"휴대폰 {count}대가 연결됐어요",
            RelayConnectionState.Connected => "휴대폰 연결을 기다려요",
            RelayConnectionState.Connecting => "중계 서버에 연결 중이에요",
            RelayConnectionState.Reconnecting => "다시 연결 중이에요",
            _ => "연결을 확인해 주세요"
        };
    }

    public void ConfigureAndStart(bool enabled, string relayBaseUrl, string remoteWebBaseUrl, string room, string clientId, string hostKey)
    {
        StopInternal();
        bool canConnect = enabled && !string.IsNullOrWhiteSpace(room) && !string.IsNullOrWhiteSpace(hostKey);
        UpdateState(canConnect ? RelayConnectionState.Connecting : RelayConnectionState.Disabled, 0, null);

        // Let the outgoing receive loop release the socket and member list before changing rooms.
        Task? previous = _loopTask;
        _cts = new CancellationTokenSource();
        CancellationToken token = _cts.Token;
        _loopTask = Task.Run(async () =>
        {
            if (previous is not null)
                await previous;
            if (token.IsCancellationRequested)
                return;

            _ws = null;
            _onlineMembers.Clear();
            LastError = null;
            if (!canConnect)
            {
                UpdateState(RelayConnectionState.Disabled, 0, null);
                return;
            }

            _relayBaseUrl = relayBaseUrl.Trim().TrimEnd('/');
            _originHeader = ExtractOrigin(remoteWebBaseUrl);
            _room = room.Trim();
            _clientId = clientId.Trim();
            _hostKey = hostKey.Trim();
            await RunLoopAsync(token);
        });
    }

    public void PublishRoomStatus(JsonObject statusObj) => _ = SendRoomStateAsync("status", statusObj);

    /// <summary>짧은 연결이 3번 이어지면 2초부터 두 배씩, 최대 60초(웹 앱의 공통 중계 클라이언트와 같은 규칙).</summary>
    internal static int ShortLivedDelay(int shortStreak) =>
        shortStreak < 3 ? 0 : Math.Min(60, 2 << Math.Min(shortStreak - 3, 5));

    private async Task RunLoopAsync(CancellationToken ct)
    {
        int attempt = 0;
        int shortStreak = 0; // 붙자마자(5초 안에) 끊긴 횟수. 이어지면 다시 붙는 간격을 늘려 서버를 두드리지 않아요.

        while (!ct.IsCancellationRequested)
        {
            UpdateState(attempt == 0 ? RelayConnectionState.Connecting : RelayConnectionState.Reconnecting, _onlineMembers.Count, LastError);

            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.SetRequestHeader("Origin", _originHeader);
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

                Uri socketUri = BuildSocketIoUri(_relayBaseUrl);
                await ws.ConnectAsync(socketUri, ct);
                _ws = ws;
                var connectedAt = DateTime.UtcNow;

                bool fatal = await ReceiveLoopAsync(ws, ct);
                _ws = null;
                _onlineMembers.Clear();
                if (ct.IsCancellationRequested)
                    return;

                if (fatal)
                {
                    UpdateState(RelayConnectionState.FatalError, 0, LastError);
                    return;
                }

                attempt = 0;
                shortStreak = DateTime.UtcNow - connectedAt < TimeSpan.FromSeconds(5) ? shortStreak + 1 : 0;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _ws = null;
                _onlineMembers.Clear();
                if (ct.IsCancellationRequested)
                    return;
                LastError = ex.Message;
                attempt++;
            }

            int delaySec = Math.Max(Math.Min(15, 1 << Math.Min(attempt, 4)), ShortLivedDelay(shortStreak));
            UpdateState(RelayConnectionState.Reconnecting, 0, LastError);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySec), ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<bool> ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new System.IO.MemoryStream();

        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            ms.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                    return false;
                ms.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text)
                continue;

            string msg = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            if (string.IsNullOrEmpty(msg))
                continue;

            // Engine.IO ping -> pong
            if (msg == "2")
            {
                await SendRawAsync(ws, "3", ct);
                continue;
            }

            // Engine.IO open -> send Socket.IO CONNECT with ssamflow-relay auth
            if (msg.StartsWith('0'))
            {
                var auth = new JsonObject
                {
                    ["app"] = AppId,
                    ["room"] = _room,
                    ["role"] = "host",
                    ["clientId"] = _clientId,
                    ["hostKey"] = _hostKey,
                    ["name"] = "Slick PC"
                };
                await SendRawAsync(ws, "40" + auth.ToJsonString(), ct);
                continue;
            }

            // Socket.IO connect_error (44{...})
            if (msg.StartsWith("44", StringComparison.Ordinal))
            {
                LastError = msg.Length > 2 ? msg[2..] : "인증 오류";
                if (LastError.Contains("room_taken", StringComparison.OrdinalIgnoreCase) ||
                    LastError.Contains("bad_request", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                return false;
            }

            // Socket.IO EVENT (42[...], or 42<ackId>[...])
            if (msg.StartsWith("42", StringComparison.Ordinal))
            {
                await HandleSocketIoEventAsync(ws, msg[2..], ct);
            }
        }

        return false;
    }

    private async Task HandleSocketIoEventAsync(ClientWebSocket ws, string body, CancellationToken ct)
    {
        int arrayStart = body.IndexOf('[');
        if (arrayStart < 0) return;

        string ackId = body[..arrayStart];
        string jsonArray = body[arrayStart..];

        JsonArray? arr;
        try
        {
            arr = JsonNode.Parse(jsonArray)?.AsArray();
        }
        catch
        {
            return;
        }

        if (arr is null || arr.Count == 0 || ct.IsCancellationRequested) return;
        string? eventName = arr[0]?.GetValue<string>();
        JsonNode? payload = arr.Count > 1 ? arr[1] : null;

        switch (eventName)
        {
            case "welcome":
                _onlineMembers.Clear();
                if (payload?["members"] is JsonArray members)
                {
                    foreach (JsonNode? m in members)
                    {
                        string? id = m?["clientId"]?.GetValue<string>();
                        bool online = m?["online"]?.GetValue<bool>() ?? true;
                        if (!string.IsNullOrEmpty(id) && online)
                            _onlineMembers.Add(id);
                    }
                }
                LastError = null;
                UpdateState(RelayConnectionState.Connected, _onlineMembers.Count, null);
                break;

            case "presence":
                string? memberId = payload?["clientId"]?.GetValue<string>();
                bool isOnline = payload?["online"]?.GetValue<bool>() ?? false;
                if (!string.IsNullOrEmpty(memberId))
                {
                    if (isOnline) _onlineMembers.Add(memberId);
                    else _onlineMembers.Remove(memberId);
                    UpdateState(State, _onlineMembers.Count, LastError);
                }
                break;

            case "msg":
                string? type = payload?["type"]?.GetValue<string>();
                string? from = payload?["from"]?.GetValue<string>() ?? "mobile";
                if (type == "cmd")
                {
                    string? action = payload?["data"]?["action"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(action))
                        CommandReceived?.Invoke(new RemoteCommand(action, from));
                }
                if (!string.IsNullOrEmpty(ackId) && ackId.All(char.IsDigit))
                {
                    await SendRawAsync(ws, $"43{ackId}[true]", ct);
                }
                break;

            case "kicked":
            case "room:closed":
                LastError = eventName;
                break;
        }
    }

    private async Task SendRoomStateAsync(string key, JsonObject value)
    {
        ClientWebSocket? ws = _ws;
        if (State != RelayConnectionState.Connected || ws is null || ws.State != WebSocketState.Open)
            return;

        var packet = new JsonArray
        {
            "state:set",
            new JsonObject
            {
                ["scope"] = "room",
                ["key"] = key,
                ["value"] = value.DeepClone()
            }
        };

        try
        {
            await SendRawAsync(ws, "42" + packet.ToJsonString(), CancellationToken.None);
        }
        catch
        {
            // 다음 연결이나 상태 갱신 때 현재 상태를 다시 보내요.
        }
    }

    private async Task SendRawAsync(ClientWebSocket ws, string text, CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        await _sendLock.WaitAsync(ct);
        try
        {
            if (ws.State == WebSocketState.Open)
                await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private void UpdateState(RelayConnectionState state, int count, string? error)
    {
        State = state;
        ConnectedRemotesCount = count;
        LastError = error;
        StateChanged?.Invoke(state, count, error);
    }

    private static Uri BuildSocketIoUri(string relayBaseUrl)
    {
        var uri = new Uri(relayBaseUrl);
        string scheme = uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ? "ws" : "wss";
        string path = uri.AbsolutePath.TrimEnd('/');
        string socketPath = string.IsNullOrEmpty(path) ? "/socket.io/" : $"{path}/socket.io/";
        return new Uri($"{scheme}://{uri.Authority}{socketPath}?EIO=4&transport=websocket");
    }

    private static string ExtractOrigin(string url)
    {
        try
        {
            var u = new Uri(url);
            return $"{u.Scheme}://{u.Authority}";
        }
        catch
        {
            return "https://slick.ssamflow.com";
        }
    }

    private void StopInternal()
    {
        _cts?.Cancel();
        try { _ws?.Abort(); } catch { }
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose()
    {
        StopInternal();
    }
}
