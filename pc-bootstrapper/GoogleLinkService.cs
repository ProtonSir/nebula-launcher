using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PvPPractice;

/// <summary>
/// Google OAuth 2.0 (Authorization Code + PKCE) for the "Link with Google" button.
/// The browser returns to a loopback listener on http://127.0.0.1:&lt;port&gt;/callback.
/// </summary>
public sealed class GoogleLinkService : IDisposable
{
    /// <summary>The website's Google OAuth client ID (same value as GOOGLE_CLIENT_ID on the site).</summary>
    public const string DefaultClientId = "802215642585-b6pqij8t5j1b594ir5umqqr2gq47g1v4.apps.googleusercontent.com";

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private string _verifier = "";
    private string _redirect = "";
    private string _clientId = "";
    private string _clientSecret = "";
    private string _state = "";
    private string _accountId = "";

    public string? AuthUrl { get; private set; }
    public string AccountId => _accountId;

    /// <summary>Raised after the callback: (accountId, ok, message). Message is the email on success or an error.</summary>
    public event Action<string, bool, string>? Completed;

    public string Begin(string accountId, string? clientId, string? clientSecret)
    {
        Cancel();
        _clientId = string.IsNullOrWhiteSpace(clientId) ? DefaultClientId : clientId!.Trim();
        _clientSecret = clientSecret?.Trim() ?? "";
        _accountId = accountId;

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _redirect = $"http://127.0.0.1:{port}/callback";
        _verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(_verifier)));
        _state = Base64Url(RandomNumberGenerator.GetBytes(16));

        AuthUrl = "https://accounts.google.com/o/oauth2/v2/auth?" +
                  "client_id=" + Uri.EscapeDataString(_clientId) +
                  "&redirect_uri=" + Uri.EscapeDataString(_redirect) +
                  "&response_type=code" +
                  "&scope=" + Uri.EscapeDataString("openid email profile") +
                  "&code_challenge=" + challenge +
                  "&code_challenge_method=S256" +
                  "&state=" + _state +
                  "&prompt=select_account";

        _cts = new CancellationTokenSource();
        TcpListener listener = _listener;
        CancellationToken token = _cts.Token;
        _ = Task.Run(() => AcceptLoopAsync(listener, token));
        Log.Info("Google link started. Loopback callback: " + _redirect);
        return AuthUrl;
    }

    public void Cancel()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _cts?.Dispose();
        _cts = null;
        _listener = null;
        AuthUrl = null;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // Listener stopped.
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 5000;
                using NetworkStream stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
                string? requestLine = await reader.ReadLineAsync(ct);
                while (true)
                {
                    string? line = await reader.ReadLineAsync(ct);
                    if (string.IsNullOrEmpty(line))
                        break;
                }
                if (string.IsNullOrEmpty(requestLine))
                    return;

                // "GET /callback?code=...&state=... HTTP/1.1"
                string[] parts = requestLine.Split(' ');
                string target = parts.Length > 1 ? parts[1] : "/";
                var uri = new Uri("http://127.0.0.1" + target);
                Dictionary<string, string> query = ParseQuery(uri.Query);
                query.TryGetValue("state", out string? state);
                query.TryGetValue("code", out string? code);
                query.TryGetValue("error", out string? error);

                string title = "PvP Practice - Google link";
                string message = "You can close this window and return to the launcher.";

                if (!string.IsNullOrEmpty(error))
                {
                    await WriteResponseAsync(stream, title, "Sign-in was cancelled or failed (" + WebUtility.HtmlEncode(error) + ").", ct);
                    Complete(false, "Google sign-in failed: " + error);
                }
                else if (string.IsNullOrEmpty(code) || state != _state)
                {
                    await WriteResponseAsync(stream, title, "This sign-in link is not valid. Start the link again from the launcher.", ct);
                }
                else
                {
                    await WriteResponseAsync(stream, title, message, ct);
                    await ExchangeAsync(code, ct);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Google callback error: " + ex.Message);
            }
        }
    }

    private async Task ExchangeAsync(string code, CancellationToken ct)
    {
        try
        {
            var form = new Dictionary<string, string>
            {
                ["code"] = code,
                ["client_id"] = _clientId,
                ["redirect_uri"] = _redirect,
                ["grant_type"] = "authorization_code",
                ["code_verifier"] = _verifier,
            };
            if (!string.IsNullOrEmpty(_clientSecret))
                form["client_secret"] = _clientSecret;

            using var cts = Net.WithTimeout(TimeSpan.FromSeconds(30), ct);
            using HttpResponseMessage response = await Net.Client.PostAsync(
                "https://oauth2.googleapis.com/token", new FormUrlEncodedContent(form), cts.Token);
            string body = await response.Content.ReadAsStringAsync(cts.Token);

            if (!response.IsSuccessStatusCode)
            {
                string detail = "HTTP " + (int)response.StatusCode;
                try
                {
                    using JsonDocument err = JsonDocument.Parse(body);
                    if (err.RootElement.TryGetProperty("error_description", out JsonElement d))
                        detail = d.GetString() ?? detail;
                    else if (err.RootElement.TryGetProperty("error", out JsonElement e))
                        detail = e.GetString() ?? detail;
                }
                catch { }
                Log.Warn("Google token exchange failed: " + detail);
                Complete(false, "Google sign-in could not finish: " + detail);
                return;
            }

            string email = "";
            using (JsonDocument doc = JsonDocument.Parse(body))
            {
                if (doc.RootElement.TryGetProperty("id_token", out JsonElement idToken))
                    email = ReadEmailFromIdToken(idToken.GetString());
            }
            Complete(true, string.IsNullOrWhiteSpace(email) ? "Google account" : email);
        }
        catch (Exception ex)
        {
            Log.Warn("Google token exchange error: " + ex.Message);
            Complete(false, "Google sign-in could not finish: " + ex.Message);
        }
    }

    private void Complete(bool ok, string message)
    {
        string accountId = _accountId;
        Cancel();
        Completed?.Invoke(accountId, ok, message);
    }

    private static string ReadEmailFromIdToken(string? jwt)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(jwt))
                return "";
            string[] parts = jwt.Split('.');
            if (parts.Length < 2)
                return "";
            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using JsonDocument doc = JsonDocument.Parse(Convert.FromBase64String(payload));
            return doc.RootElement.TryGetProperty("email", out JsonElement email) ? email.GetString() ?? "" : "";
        }
        catch
        {
            return "";
        }
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        query = query.TrimStart('?');
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = eq >= 0 ? pair[..eq] : pair;
            string value = eq >= 0 ? pair[(eq + 1)..] : "";
            result[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        return result;
    }

    private static async Task WriteResponseAsync(NetworkStream stream, string title, string body, CancellationToken ct)
    {
        string html = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>" + title + "</title></head>" +
                      "<body style=\"background:#070a12;color:#eef2f8;font-family:Segoe UI,sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0\">" +
                      "<div style=\"text-align:center;max-width:420px\"><h2 style=\"color:#e5394f\">PVP PRACTICE</h2><p>" + body + "</p></div></body></html>";
        byte[] bodyBytes = Encoding.UTF8.GetBytes(html);
        string headers = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + bodyBytes.Length + "\r\nConnection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes, ct);
        await stream.WriteAsync(bodyBytes, ct);
        await stream.FlushAsync(ct);
    }

    private static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public void Dispose() => Cancel();
}
