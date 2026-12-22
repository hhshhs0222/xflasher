using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Net.Http;

namespace Xflasher.Core;

public class Account
{
    public string Name { get; set; } = "Player";
    public string Uuid { get; set; } = "";
    public string AccessToken { get; set; } = "0";
    public string UserType { get; set; } = "offline"; // offline / msa / authlib
    public string Xuid { get; set; }
    public string ClientId { get; set; }
    public string AuthServer { get; set; }
    public string RefreshToken { get; set; }
    public DateTime Expires { get; set; } = DateTime.MinValue;

    public string TypeText => UserType switch
    {
        "msa" => "微软账户",
        "authlib" => "外置登录",
        _ => "离线登录"
    };
    public string UuidText => string.IsNullOrEmpty(Uuid) ? "无 UUID" : Uuid;

    public static Account Offline(string name) => new()
    {
        Name = name,
        Uuid = Hashes.OfflineUuid(name),
        AccessToken = "0",
        UserType = "offline"
    };
}

public class DeviceCodeSession
{
    public string DeviceCode { get; set; }
    public string UserCode { get; set; }
    public string VerificationUri { get; set; }
    public int Interval { get; set; } = 5;
    public DateTime Expires { get; set; }
}

/// <summary>三种登录：微软账户（设备码）、外置登录（authlib-injector）、离线。</summary>
public class AuthService
{
    // 微软公开的 Minecraft 启动器客户端 ID，走设备码流程，不需要用户输密码
    private const string ClientId = "00000000402b5328";
    private const string Scope = "XboxLive.signin offline_access";

    public async Task<DeviceCodeSession> StartMicrosoftAsync()
    {
        var body = new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["scope"] = Scope
        };
        using var resp = await Http.C.PostAsync(
            "https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode",
            new FormUrlEncodedContent(body));
        var text = await resp.Content.ReadAsStringAsync();
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(text);
        var r = doc.RootElement;
        return new DeviceCodeSession
        {
            DeviceCode = r.GetProperty("device_code").GetString(),
            UserCode = r.GetProperty("user_code").GetString(),
            VerificationUri = r.TryGetProperty("verification_uri", out var v) ? v.GetString() : "https://microsoft.com/link",
            Interval = r.TryGetProperty("interval", out var i) ? i.GetInt32() : 5,
            Expires = DateTime.Now.AddMinutes(15)
        };
    }

    /// <summary>轮询直到用户在网页上完成登录。取消即停止。</summary>
    public async Task<Account> WaitMicrosoftAsync(DeviceCodeSession session, CancellationToken ct, Action<string> status = null)
    {
        var body = new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["client_id"] = ClientId,
            ["device_code"] = session.DeviceCode
        };

        while (DateTime.Now < session.Expires)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(2, session.Interval)), ct);
            using var resp = await Http.C.PostAsync(
                "https://login.microsoftonline.com/consumers/oauth2/v2.0/token",
                new FormUrlEncodedContent(body), ct);
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                if (text.Contains("authorization_pending")) { status?.Invoke("等待在网页上确认…"); continue; }
                if (text.Contains("slow_down")) { await Task.Delay(3000, ct); continue; }
                if (text.Contains("expired_token")) throw new Exception("设备码已过期，请重新获取");
                if (text.Contains("authorization_declined")) throw new Exception("登录被拒绝");
                throw new Exception("登录失败：" + Trim(text));
            }

            using var doc = JsonDocument.Parse(text);
            var msToken = doc.RootElement.GetProperty("access_token").GetString();
            var refresh = doc.RootElement.TryGetProperty("refresh_token", out var rf) ? rf.GetString() : null;

            status?.Invoke("正在换取 Xbox 令牌…");
            var xbl = await XblAsync(msToken);
            status?.Invoke("正在换取 XSTS 令牌…");
            var xsts = await XstsAsync(xbl.Token);
            status?.Invoke("正在登录 Minecraft…");
            var mc = await MinecraftAsync(xsts.Token, xsts.Uhs);
            var profile = await ProfileAsync(mc);

            return new Account
            {
                Name = profile.Name,
                Uuid = profile.Id,
                AccessToken = mc,
                UserType = "msa",
                Xuid = xsts.Xuid,
                ClientId = ClientId,
                RefreshToken = refresh,
                Expires = DateTime.Now.AddHours(20)
            };
        }
        throw new Exception("超时，未完成登录");
    }

    private async Task<(string Token, string Uhs)> XblAsync(string msAccessToken)
    {
        var payload = new
        {
            Properties = new { AuthMethod = "RPS", SiteName = "user.auth.xboxlive.com", RpsTicket = "d=" + msAccessToken },
            RelyingParty = "http://auth.xboxlive.com",
            TokenType = "JWT"
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://user.auth.xboxlive.com/user/authenticate")
        { Content = JsonBody(payload) };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var resp = await Http.C.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new Exception("Xbox Live 认证失败：" + Trim(text));
        using var doc = JsonDocument.Parse(text);
        var token = doc.RootElement.GetProperty("Token").GetString();
        var uhs = doc.RootElement.GetProperty("DisplayClaims").GetProperty("xui")[0].GetProperty("uhs").GetString();
        return (token, uhs);
    }

    private async Task<(string Token, string Uhs, string Xuid)> XstsAsync(string xblToken)
    {
        var payload = new
        {
            Properties = new { SandboxId = "RETAIL", UserTokens = new[] { xblToken } },
            RelyingParty = "rp://api.minecraftservices.com/",
            TokenType = "JWT"
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://xsts.auth.xboxlive.com/xsts/authorize")
        { Content = JsonBody(payload) };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var resp = await Http.C.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            if (text.Contains("2148916233")) throw new Exception("该微软账号还没有 Xbox 档案，请先登录 xbox.com 创建");
            if (text.Contains("2148916238")) throw new Exception("未成年账号需要家长同意才能登录 Xbox");
            throw new Exception("XSTS 认证失败：" + Trim(text));
        }
        using var doc = JsonDocument.Parse(text);
        var token = doc.RootElement.GetProperty("Token").GetString();
        var xui = doc.RootElement.GetProperty("DisplayClaims").GetProperty("xui")[0];
        var uhs = xui.GetProperty("uhs").GetString();
        var xid = xui.TryGetProperty("xid", out var x) ? x.GetString() : null;
        return (token, uhs, xid);
    }

    private async Task<string> MinecraftAsync(string xstsToken, string uhs)
    {
        var payload = new { identityToken = $"XBL3.0 x={uhs};{xstsToken}" };
        using var resp = await Http.C.PostAsync("https://api.minecraftservices.com/authentication/login_with_xbox", JsonBody(payload));
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new Exception("Minecraft 登录失败：" + Trim(text));
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.GetProperty("access_token").GetString();
    }

    private async Task<(string Id, string Name)> ProfileAsync(string mcToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", mcToken);
        using var resp = await Http.C.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new Exception("这个微软账号没有购买 Minecraft: Java Edition");
        if (!resp.IsSuccessStatusCode) throw new Exception("读取玩家档案失败：" + Trim(text));
        using var doc = JsonDocument.Parse(text);
        return (doc.RootElement.GetProperty("id").GetString(), doc.RootElement.GetProperty("name").GetString());
    }

    /// <summary>外置登录（authlib-injector 兼容的 Yggdrasil 服务端）。</summary>
    public async Task<Account> LoginAuthlibAsync(string server, string email, string password)
    {
        var url = server.TrimEnd('/') + "/authserver/authenticate";
        var payload = new
        {
            username = email,
            password,
            clientToken = Guid.NewGuid().ToString("N"),
            agent = new { name = "Minecraft", version = 1 },
            requestUser = true
        };
        using var resp = await Http.C.PostAsync(url, JsonBody(payload));
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new Exception("外置登录失败：" + Trim(text));
        using var doc = JsonDocument.Parse(text);
        var r = doc.RootElement;
        var profile = r.GetProperty("selectedProfile");
        return new Account
        {
            Name = profile.GetProperty("name").GetString(),
            Uuid = profile.GetProperty("id").GetString(),
            AccessToken = r.GetProperty("accessToken").GetString(),
            UserType = "authlib",
            AuthServer = server.TrimEnd('/'),
            ClientId = r.TryGetProperty("clientToken", out var ct) ? ct.GetString() : null,
            Expires = DateTime.Now.AddHours(12)
        };
    }

    /// <summary>下载 authlib-injector，外置登录启动时必须带上。</summary>
    public async Task<string> EnsureAuthlibInjectorAsync(DownloadQueue queue)
    {
        var dest = Path.Combine(Paths.Root, "authlib-injector.jar");
        if (File.Exists(dest) && new FileInfo(dest).Length > 100_000) return dest;

        var meta = await Http.GetJsonAsync<Dictionary<string, JsonElement>>(
            "https://authlib-injector.yushi.moe/artifact/latest.json");
        var url = meta["download_url"].GetString();
        var sha = meta.TryGetValue("checksum", out var c) ? c.GetString() : null;
        await queue.EnqueueAsync("authlib-injector", url, dest, sha);
        return dest;
    }

    private static StringContent JsonBody(object o) =>
        new(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json");

    private static string Trim(string s) => s.Length > 200 ? s[..200] : s;
}
