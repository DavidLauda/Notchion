using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;

namespace Notchion;

// A calendar grant belongs to a user, independently of the workspace task token.
internal sealed class CalendarClient
{
    private const string Target = "Notchion/Calendar";
    private const string Issuer = "https://mcp.notion.com";
    private const string Resource = Issuer + "/mcp";
    private const string Version = "2026-07-28";
    private const string ListTool = "notion-calendar-list-events";
    private const string CreateTool = "notion-calendar-create-events";
    private const string UpdateTool = "notion-calendar-update-events";
    internal const string Unconfirmed = "Couldn’t confirm the event. Check Notion Calendar before adding it again.";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(35) };
    private sealed record Grant(string ClientId, int Port, string? RefreshToken);
    private Grant? grant;
    private string? access;
    private DateTime expires;
    private readonly HttpClient transport;

    public CalendarClient(HttpClient? transport = null) => this.transport = transport ?? Http;

    public bool Connected => access != null || grant?.RefreshToken != null;

    public void Load() => grant = CredentialStore.Load<Grant>(Target);

    public void Disconnect()
    {
        CredentialStore.Clear(Target);
        grant = null;
        access = null;
    }

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public async Task ConnectAsync(CancellationToken cancel)
    {
        using var listener = new TcpListener(IPAddress.Loopback, grant?.Port ?? 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string redirect = $"http://127.0.0.1:{port}/callback";
        if (grant == null)
        {
            using var registered = await Http.PostAsJsonAsync(Issuer + "/register", new
            {
                client_name = "Notchion",
                redirect_uris = new[] { redirect },
                grant_types = new[] { "authorization_code", "refresh_token" },
                response_types = new[] { "code" },
                token_endpoint_auth_method = "none"
            }, cancel);
            if (!registered.IsSuccessStatusCode)
                throw new NotionException($"Notion couldn’t register the calendar connection ({(int)registered.StatusCode}).");
            var result = await registered.Content.ReadFromJsonAsync<JsonElement>(cancel);
            grant = new Grant(result.GetProperty("client_id").GetString()!, port, null);
            CredentialStore.Save(Target, grant);
        }
        string state = Base64Url(RandomNumberGenerator.GetBytes(32));
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        using var form = new FormUrlEncodedContent(new Dictionary<string,string>
        {
            ["response_type"] = "code", ["client_id"] = grant.ClientId,
            ["redirect_uri"] = redirect, ["resource"] = Resource, ["scope"] = "default",
            ["state"] = state, ["code_challenge_method"] = "S256",
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
        });
        var url = Issuer + "/authorize?" + await form.ReadAsStringAsync(cancel);
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        string code = await ReadCallback(listener, redirect, state, timeout.Token);
        listener.Stop();
        await ExchangeAsync(new()
        {
            ["grant_type"] = "authorization_code", ["code"] = code,
            ["code_verifier"] = verifier, ["redirect_uri"] = redirect
        }, cancel);
    }

    private static async Task<string> ReadCallback(TcpListener listener, string redirect, string state, CancellationToken cancel)
    {
        while (true)
        {
            using var connection = await listener.AcceptTcpClientAsync(cancel);
            using var stream = connection.GetStream();
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            wait.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                // Only accept the registered loopback URL, with this attempt's random state.
                byte[] data = new byte[16384];
                int length = 0;
                while (length < data.Length)
                {
                    int n = await stream.ReadAsync(data.AsMemory(length), wait.Token);
                    if (n == 0) break;
                    length += n;
                    if (data.AsSpan(0, length).IndexOf("\r\n\r\n"u8) >= 0) break;
                }
                var request = Encoding.ASCII.GetString(data, 0, length).Split("\r\n");
                var parts = request[0].Split(' ');
                if (parts.Length != 3 || parts[0] != "GET" || !parts[1].StartsWith("/callback?", StringComparison.Ordinal)
                    || !request.Contains("Host: " + new Uri(redirect).Authority, StringComparer.OrdinalIgnoreCase))
                    continue;
                var query = HttpUtility.ParseQueryString(parts[1]["/callback?".Length..]);
                if (query["state"] != state || (query["iss"] is string iss && iss.TrimEnd('/') != Issuer))
                    continue;
                string? code = query["code"];
                bool valid = !string.IsNullOrEmpty(code) && query["error"] == null;
                var message = valid ? "Return to Notchion to finish connecting your calendar." : "Connection canceled. Return to Notchion.";
                var response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n" + message);
                await stream.WriteAsync(response, wait.Token);
                if (!valid) throw new NotionException("Calendar sign-in canceled.");
                return code!;
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
            catch (IOException) { }
        }
    }

    private async Task ExchangeAsync(Dictionary<string,string> values, CancellationToken cancel)
    {
        values["client_id"] = grant!.ClientId;
        values["resource"] = Resource;
        using var body = new FormUrlEncodedContent(values);
        using var response = await Http.PostAsync(Issuer + "/token", body, cancel);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancel);
        if (!response.IsSuccessStatusCode)
        {
            if (result.TryGetProperty("error", out var error) && error.GetString() is "invalid_grant" or "invalid_client")
            {
                Disconnect();
                throw new NotionException("Your calendar session expired. Connect again.");
            }
            throw new NotionException("Notion couldn’t complete sign-in. Try again.");
        }

        access = result.GetProperty("access_token").GetString() ?? throw new JsonException();
        expires = DateTime.UtcNow.AddSeconds(result.TryGetProperty("expires_in", out var ttl) ? ttl.GetInt32() : 3600);
        if (result.TryGetProperty("refresh_token", out var token) && token.GetString() is { Length: > 0 } rotated)
        {
            grant = grant with { RefreshToken = rotated };
            CredentialStore.Save(Target, grant);
        }
    }

    private static string LocalZone => TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var iana)
        ? iana : "UTC";

    public async Task<CalendarWeek> GetWeekAsync(DateTime monday, CancellationToken cancel)
    {
        var arguments = new
        {
            timeMin = new DateTimeOffset(monday.Date).ToString("o", CultureInfo.InvariantCulture),
            timeMax = new DateTimeOffset(monday.Date.AddDays(7).AddHours(1)).ToString("o", CultureInfo.InvariantCulture),
            timeZone = LocalZone, includeDeclinedInvites = false
        };
        string text = await CallAsync(ListTool, arguments, cancel);
        return CalendarWeek.Read(ReadPayload(text, false), monday);
    }

    public async Task<bool> SaveEventAsync(CalendarEntry item, CalendarEntry? original, CancellationToken cancel)
    {
        if (!item.Source.CanWrite || string.IsNullOrWhiteSpace(item.Source.CalendarId) ||
            string.IsNullOrWhiteSpace(item.Source.AccountId))
            throw new NotionException("Choose a writable calendar.");
        if (item.End <= item.Start || string.IsNullOrWhiteSpace(item.Title))
            throw new NotionException("Enter an event title and an end after the start.");
        string zone = LocalZone;
        object When(DateTime value) => item.AllDay
            ? new { date = value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }
            : new { dateTime = new DateTimeOffset(value).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture), timeZone = zone };
        var calendar = new { accountId = item.Source.AccountId, calendarId = item.Source.CalendarId };
        var period = new { type = item.AllDay ? "DATE" : "DATE_TIME", start = When(item.Start), end = When(item.End) };
        string text;
        if (original != null)
        {
            if (!original.Editable || original.Source.Key != item.Source.Key)
                throw new NotionException("This event can’t be edited in this calendar.");
            var update = new Dictionary<string, object>();
            if (item.Title != original.Title) update["summary"] = item.Title;
            if (item.Start != original.Start || item.End != original.End || item.AllDay != original.AllDay)
                update["period"] = period;
            if (update.Count == 0) return true;
            var change = new { @event = new { calendar, eventId = original.EventId }, updateType = "UPDATE", update };
            text = await CallAsync(UpdateTool, new { updates = new[] { change }, timeZone = zone }, cancel);
        }
        else
        {
            var entry = new { calendar, summary = item.Title, period };
            text = await CallAsync(CreateTool, new { events = new[] { entry }, timeZone = zone }, cancel);
        }
        var payload = ReadPayload(text, true);
        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("errors", out var errors)
            && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
            throw new NotionException("Notion reported an error. Check the calendar and its permissions before retrying.");
        return HasEventId(payload);
    }

    // Some providers return a receipt instead of an event. Confirm those against the refreshed agenda.
    private static bool HasEventId(JsonElement node) => node.ValueKind switch
    {
        JsonValueKind.Array => node.EnumerateArray().Any(HasEventId),
        JsonValueKind.Object => node.EnumerateObject().Any(p =>
            p.NameEquals("eventId") && p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(p.Value.GetString())
            || HasEventId(p.Value)),
        _ => false
    };

    private async Task<string> CallAsync(string tool, object arguments, CancellationToken cancel)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (access == null || expires <= DateTime.UtcNow.AddMinutes(1))
            {
                if (grant?.RefreshToken is not { } refresh)
                {
                    access = null;
                    throw new NotionException("Connect Notion Calendar to see your events.");
                }
                await ExchangeAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh }, cancel);
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, Resource);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            request.Headers.Add("Accept", "application/json, text/event-stream");
            request.Headers.Add("MCP-Protocol-Version", Version);
            request.Headers.Add("Mcp-Method", "tools/call");
            request.Headers.Add("Mcp-Name", tool);
            request.Content = JsonContent.Create(new
            {
                jsonrpc = "2.0", id = 1, method = "tools/call",
                @params = new
                {
                    name = tool, arguments,
                    _meta = new Dictionary<string,object>
                    {
                        ["io.modelcontextprotocol/protocolVersion"] = Version,
                        ["io.modelcontextprotocol/clientCapabilities"] = new { },
                        ["io.modelcontextprotocol/clientInfo"] = new { name = "Notchion", version = "1.0" }
                    }
                }
            });
            using var response = await transport.SendAsync(request, cancel);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                access = null;
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new NotionException(tool != ListTool ? Unconfirmed :
                    $"Calendar request failed ({(int)response.StatusCode}). Try refreshing.");
            return await response.Content.ReadAsStringAsync(cancel);
        }
        Disconnect();
        throw new NotionException("Reconnect Notion Calendar to continue.");
    }

    private static JsonElement ReadPayload(string text, bool creating)
    {
        // Notion supports both plain JSON and request-scoped SSE.
        var messages = text.TrimStart().StartsWith('{') ? new[] { text }
            : text.Replace("\r\n", "\n").Split("\n\n").Select(block =>
                string.Join("\n", block.Split('\n').Where(line => line.StartsWith("data:")).Select(line => line[5..].TrimStart())));
        foreach (var message in messages)
        {
            if (string.IsNullOrWhiteSpace(message)) continue;
            using var document = JsonDocument.Parse(message);
            var rpc = document.RootElement;
            if (!rpc.TryGetProperty("id", out _)) continue;
            if (!rpc.TryGetProperty("result", out var result) ||
                (result.TryGetProperty("isError", out var failed) && failed.GetBoolean()))
                throw new NotionException(creating ? "Notion couldn’t save this event. Check the calendar and your write access." :
                    "Notion couldn’t load events. Check your calendar access and refresh.");
            if (result.TryGetProperty("structuredContent", out var obj) && obj.ValueKind == JsonValueKind.Object
                && (creating || obj.TryGetProperty("accounts", out _)))
                return obj.Clone();
            foreach (var part in result.GetProperty("content").EnumerateArray())
                if (part.TryGetProperty("text", out var content) && content.GetString()?.TrimStart() is { } json
                    && (json.StartsWith('{') || creating && json.StartsWith('[')))
                {
                    using var parsed = JsonDocument.Parse(json);
                    if (creating || parsed.RootElement.TryGetProperty("accounts", out _))
                        return parsed.RootElement.Clone();
                }
            if (creating) return default;
        }
        throw new JsonException();
    }
}
