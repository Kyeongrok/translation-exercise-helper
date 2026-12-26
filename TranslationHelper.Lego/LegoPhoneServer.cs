using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TranslationHelper.Lego;

/// <summary>휴대폰이 보낸 부품 한 줄. Color 는 키즈 한글의 한글 색 이름(모르면 null).</summary>
public sealed record PhonePart(string Part, string Name, string? Color, int Qty);

/// <summary>휴대폰이 Claude 에게 부탁한 것. Kind 는 ideas(아이디어 추천) 또는 design(설계), Items 는 휴대폰 목록의 부품.</summary>
public sealed record PhoneAsk(string Id, string Kind, string Title, string Request, string From, IReadOnlyList<PhonePart> Items);

/// <summary>휴대폰에 보여 줄 아이디어 하나.</summary>
public sealed record PhoneIdea(string Title, string? Description, string? Difficulty);

/// <summary>부탁의 결과. State 는 running, done, error. Problems 는 설계 검사에서 나온 문제 수(모르면 null).</summary>
public sealed record PhoneAskResult(
    string State, IReadOnlyList<PhoneIdea>? Ideas = null, string? DesignId = null, int? Problems = null, string? Error = null);

/// <summary>
/// 휴대폰(키즈 한글)과 주고받는 작은 서버. 켜 둔 동안만 같은 Wi-Fi 에서 열린다.
///   GET  /lego/designs        → [{id, title, parts, createdAt}]  설계 목록
///   GET  /lego/designs/{id}   → 부품까지 담은 도면(.mpd). 화면(packDesign)이 만든다.
///   POST /lego/inventory      ← {from, items:[{part, name, color, qty}]}  휴대폰 목록 → 내 부품(화면이 더할지 바꿀지 묻는다)
///   POST /lego/ask            ← {kind, title, request, from, items}  Claude 에게 부탁(추천·설계) → {id}. 몇 분 걸려서 결과는 따로 묻는다.
///   GET  /lego/ask/{id}       → {state, ideas, designId, problems, error}
///   POST /lego/ask/{id}/cancel
///   UDP <see cref="DiscoveryPort"/>: 휴대폰이 "KIDSHANGUL-LEGO?" 를 방송하면 "TEH-LEGO {HttpPort} {컴퓨터 이름}" 으로 답한다.
/// HttpListener 는 0.0.0.0 에 묶으려면 관리자 권한(URL ACL)이 필요해서 TcpListener 로 직접 받는다.
/// </summary>
public sealed class LegoPhoneServer : IDisposable
{
    public const int HttpPort = 47810;
    public const int DiscoveryPort = 47811;
    private const string DiscoveryAsk = "KIDSHANGUL-LEGO?";
    private const int MaxBody = 2 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly LegoStore _store;
    private readonly Func<string, Task<string?>> _pack;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, PhoneAskResult> _asks = new();
    private CancellationTokenSource? _stop;
    private TcpListener? _tcp;
    private UdpClient? _udp;

    /// <param name="pack">설계 id → 부품까지 담은 .mpd 본문(없거나 못 만들면 null).</param>
    public LegoPhoneServer(LegoStore store, Func<string, Task<string?>> pack)
    {
        _store = store;
        _pack = pack;
    }

    public bool IsRunning => _stop is not null;

    /// <summary>휴대폰이 설계를 받아 갔다(설계 이름).</summary>
    public event Action<string>? DesignServed;

    /// <summary>휴대폰이 부품 목록을 보냈다(목록 이름, 부품들). 다른 스레드에서 불린다.</summary>
    public event Action<string, List<PhonePart>>? InventoryReceived;

    /// <summary>휴대폰이 Claude 에게 추천·설계를 부탁했다. 끝나면 <see cref="FinishAsk"/>. 다른 스레드에서 불린다.</summary>
    public event Action<PhoneAsk>? AskReceived;

    /// <summary>휴대폰이 부탁을 그만두었다(부탁 id). 다른 스레드에서 불린다.</summary>
    public event Action<string>? AskCancelled;

    public void FinishAsk(string id, PhoneAskResult result)
    {
        if (_asks.ContainsKey(id))
            _asks[id] = result;
    }

    public void Start()
    {
        if (_stop is not null)
            return;
        var stop = new CancellationTokenSource();
        try
        {
            _tcp = new TcpListener(IPAddress.Any, HttpPort);
            _tcp.Start();
            _udp = new UdpClient(new IPEndPoint(IPAddress.Any, DiscoveryPort)) { EnableBroadcast = true };
        }
        catch
        {
            _tcp?.Stop();
            _udp?.Dispose();
            _tcp = null;
            _udp = null;
            throw;
        }
        _stop = stop;
        _ = Task.Run(() => AcceptLoopAsync(_tcp, stop.Token));
        _ = Task.Run(() => DiscoveryLoopAsync(_udp, stop.Token));
    }

    public void Stop()
    {
        _stop?.Cancel();
        _stop?.Dispose();
        _stop = null;
        _tcp?.Stop();
        _tcp = null;
        _udp?.Dispose();
        _udp = null;
    }

    /// <summary>이 컴퓨터의 같은 망 주소들(휴대폰에 직접 적을 때). 가상 어댑터는 뺀다.</summary>
    public static List<string> LocalAddresses()
    {
        var result = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up
                || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel
                || Regex.IsMatch(nic.Description, "virtual|hyper-v|vmware|virtualbox|wsl|loopback|vpn|tap-", RegexOptions.IgnoreCase))
                continue;
            var props = nic.GetIPProperties();
            if (props.GatewayAddresses.Count == 0)
                continue;
            foreach (var address in props.UnicastAddresses)
                if (address.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address.Address))
                    result.Add(address.Address.ToString());
        }
        return result;
    }

    private async Task DiscoveryLoopAsync(UdpClient udp, CancellationToken token)
    {
        var reply = Encoding.UTF8.GetBytes($"TEH-LEGO {HttpPort} {Environment.MachineName}");
        while (!token.IsCancellationRequested)
        {
            try
            {
                var received = await udp.ReceiveAsync(token);
                if (Encoding.UTF8.GetString(received.Buffer).Trim() == DiscoveryAsk)
                    await udp.SendAsync(reply, received.RemoteEndPoint, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                // 다른 쪽이 끊은 것 등. 계속 듣는다.
            }
        }
    }

    private async Task AcceptLoopAsync(TcpListener tcp, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await tcp.AcceptTcpClientAsync(token);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleAsync(client, token), token);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken token)
    {
        using var _ = client;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var stream = client.GetStream();
            var (method, path, body) = await ReadRequestAsync(stream, timeout.Token);
            var (status, type, content) = await RouteAsync(method, path, body);
            await WriteAsync(stream, status, type, content, timeout.Token);
            // 쓰자마자 닫으면 휴대폰이 본문을 다 못 받고 끊기기도 한다. 다 보냈다고 알리고 휴대폰이 닫기를 잠깐 기다린다.
            client.Client.Shutdown(SocketShutdown.Send);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var rest = new byte[256];
            while (await stream.ReadAsync(rest, timeout.Token) > 0) { }
        }
        catch
        {
            // 연결이 끊겼거나 이상한 요청. 무시한다.
        }
    }

    private async Task<(string Status, string Type, string Content)> RouteAsync(string method, string path, byte[] body)
    {
        const string text = "text/plain; charset=utf-8", json = "application/json; charset=utf-8";
        if (method == "GET" && path == "/lego/designs")
        {
            var list = _store.Designs.ToList().Select(d => new
            {
                id = d.Id,
                title = d.Title,
                parts = d.Ldraw.Split('\n').Count(l => l.TrimStart().StartsWith("1 ")),
                createdAt = new DateTimeOffset(d.CreatedAt).ToUnixTimeMilliseconds(),
            });
            return ("200 OK", json, JsonSerializer.Serialize(list, Json));
        }
        if (method == "GET" && path.StartsWith("/lego/designs/", StringComparison.Ordinal))
        {
            var id = Uri.UnescapeDataString(path["/lego/designs/".Length..]);
            var design = _store.Designs.ToList().FirstOrDefault(d => d.Id == id);
            if (design is null)
                return ("404 Not Found", text, "그 설계가 없어요.");
            var mpd = await _pack(id);
            if (mpd is null)
                return ("503 Service Unavailable", text, "도면을 만들지 못했어요. 컴퓨터에 부품 라이브러리가 있는지 봐 주세요.");
            DesignServed?.Invoke(design.Title);
            return ("200 OK", "text/plain; charset=utf-8", mpd);
        }
        if (method == "POST" && path == "/lego/inventory")
        {
            var sent = JsonSerializer.Deserialize<InventoryPost>(body, Json);
            var items = ReadItems(sent?.Items);
            if (items.Count == 0)
                return ("400 Bad Request", text, "보낸 부품이 없어요.");
            InventoryReceived?.Invoke(string.IsNullOrWhiteSpace(sent?.From) ? "휴대폰" : sent!.From!, items);
            return ("200 OK", json, JsonSerializer.Serialize(new { ok = true, count = items.Count }, Json));
        }
        if (method == "POST" && path == "/lego/ask")
        {
            var sent = JsonSerializer.Deserialize<AskPost>(body, Json);
            var items = ReadItems(sent?.Items);
            if (sent?.Kind is not ("ideas" or "design"))
                return ("400 Bad Request", text, "무엇을 부탁하는지 모르겠어요.");
            if (items.Count == 0)
                return ("400 Bad Request", text, "보낸 부품이 없어요.");
            // 끝난 부탁은 조금만 남겨 둔다.
            if (_asks.Count >= 20)
                foreach (var old in _asks.Where(a => a.Value.State != "running").Select(a => a.Key).ToList())
                    _asks.TryRemove(old, out _);
            var id = Guid.NewGuid().ToString("N");
            _asks[id] = new PhoneAskResult("running");
            AskReceived?.Invoke(new PhoneAsk(id, sent.Kind, Cut(sent.Title, 100), Cut(sent.Request, 500),
                string.IsNullOrWhiteSpace(sent.From) ? "휴대폰" : Cut(sent.From, 40), items));
            return ("200 OK", json, JsonSerializer.Serialize(new { id }, Json));
        }
        if (path.StartsWith("/lego/ask/", StringComparison.Ordinal))
        {
            var rest = path["/lego/ask/".Length..].Split('/');
            if (!_asks.TryGetValue(rest[0], out var result))
                return ("404 Not Found", text, "컴퓨터가 그 부탁을 잊어버렸어요. 다시 부탁해 주세요.");
            if (method == "GET" && rest.Length == 1)
                return ("200 OK", json, JsonSerializer.Serialize(result, Json));
            if (method == "POST" && rest is [_, "cancel"])
            {
                if (result.State == "running")
                    AskCancelled?.Invoke(rest[0]);
                return ("200 OK", json, "{}");
            }
        }
        if (method == "GET" && path == "/")
            return ("200 OK", text, "번역 연습 도우미 레고: 키즈 한글 앱과 설계·부품 목록을 주고받습니다.");
        return ("404 Not Found", text, "not found");
    }

    private static List<PhonePart> ReadItems(List<InventoryPostItem>? items) => (items ?? [])
        .Where(i => !string.IsNullOrWhiteSpace(i.Part) && i.Qty > 0)
        .Select(i => new PhonePart(i.Part!.Trim(), i.Name ?? "", string.IsNullOrWhiteSpace(i.Color) ? null : i.Color, i.Qty))
        .ToList();

    private static string Cut(string? text, int max)
    {
        var trimmed = (text ?? "").Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    private sealed class AskPost
    {
        public string? Kind { get; set; }
        public string? Title { get; set; }
        public string? Request { get; set; }
        public string? From { get; set; }
        public List<InventoryPostItem>? Items { get; set; }
    }

    private sealed class InventoryPost
    {
        public string? From { get; set; }
        public List<InventoryPostItem>? Items { get; set; }
    }

    private sealed class InventoryPostItem
    {
        public string? Part { get; set; }
        public string? Name { get; set; }
        public string? Color { get; set; }
        public int Qty { get; set; }
    }

    /// <summary>요청 줄·머리글을 읽고, Content-Length 만큼 본문을 읽는다.</summary>
    private static async Task<(string Method, string Path, byte[] Body)> ReadRequestAsync(NetworkStream stream, CancellationToken token)
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (head.Count < 16 * 1024)
        {
            if (await stream.ReadAsync(one, token) == 0)
                break;
            head.Add(one[0]);
            var n = head.Count;
            if (n >= 4 && head[n - 4] == '\r' && head[n - 3] == '\n' && head[n - 2] == '\r' && head[n - 1] == '\n')
                break;
        }
        var lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n");
        var first = lines[0].Split(' ');
        var method = first[0];
        var path = first.Length > 1 ? first[1].Split('?')[0] : "";
        var length = 0;
        // 브라우저로 연 웹 페이지가 몰래 부르는 것을 막는다(앱은 Origin 을 보내지 않는다).
        if (lines.Skip(1).Any(l => l.StartsWith("Origin:", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("browser request");
        foreach (var line in lines.Skip(1))
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                int.TryParse(line[15..].Trim(), out length);
        if (length < 0 || length > MaxBody)
            throw new InvalidDataException("too large");
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, token);
        return (method, path, body);
    }

    private static async Task WriteAsync(NetworkStream stream, string status, string contentType, string body, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
        await stream.WriteAsync((byte[])[.. head, .. bytes], token);
        await stream.FlushAsync(token);
    }

    public void Dispose() => Stop();
}
