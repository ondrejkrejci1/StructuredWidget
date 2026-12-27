using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace StructuredWidget;

/// <summary>
/// Local OAuth session metadata. Secret values are populated only by the authorization server.
/// </summary>
public sealed class OAuthSession {
    public string AccessToken {get;set;}="";
    public string? RefreshToken {get;set;}
    public DateTimeOffset ExpiresAt {get;set;}
    public string ClientId {get;set;}="";
    public string TokenEndpoint {get;set;}="";
    public string Resource {get;set;}="";
    public string Scope {get;set;}="";
}
/// <summary>
/// Independent public OAuth client and MCP JSON-RPC transport for the Structured service.
/// </summary>
public sealed class StructuredClient : IDisposable {
    static readonly Uri Endpoint=new("https://mcp.structured.app/mcp");
    readonly HttpClient http=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(25)};
    OAuthSession? auth=Store.ReadSecret<OAuthSession>("oauth.bin");
    string? sessionId;
    string protocol="2025-03-26";
    long requestId;
    readonly HashSet<string> tools=new(StringComparer.Ordinal);
    public bool HasSession=>auth!=null;
    /// <summary>
    /// Remove local authentication and cached plans, without modifying remote account records.
    /// </summary>
    public void SignOut(){auth=null; sessionId=null;tools.Clear();Store.Remove("oauth.bin");Store.ClearCache();}
    static string? Str(JsonElement e,string k)=> e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    static string B64(byte[] b)=>Convert.ToBase64String(b).TrimEnd('=').Replace('+','-').Replace('/','_');
    static string Query(IEnumerable<KeyValuePair<string,string>> p)=>string.Join("&",p.Select(x=>Uri.EscapeDataString(x.Key)+"="+Uri.EscapeDataString(x.Value)));
    /// <summary>
    /// Validate discovered service URLs before using them for authentication traffic.
    /// </summary>
    static Uri Https(string? url) {
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||uri.Scheme!="https"||!string.IsNullOrEmpty(uri.UserInfo))throw new InvalidOperationException("Neplatný HTTPS endpoint OAuth.");
        return uri;
    }
    static string? ErrorCode(JsonElement json)=>Str(json,"error");
    static JsonElement Parse(string input)=>JsonDocument.Parse(input).RootElement.Clone();
    async Task<JsonElement> GetJson(Uri uri,CancellationToken ct) {
        using var r=await http.GetAsync(uri,ct);
        r.EnsureSuccessStatusCode();return Parse(await r.Content.ReadAsStringAsync(ct));
    }
    /// <summary>
    /// Discover the resource and authorization server metadata, verifying issuer identity before relying on endpoints.
    /// </summary>
    async Task<(JsonElement resource,JsonElement issuer)> Discover(CancellationToken ct) {
        var candidates=new List<Uri>();
        using(var req=new HttpRequestMessage(HttpMethod.Post,Endpoint)) {
            req.Headers.Accept.ParseAdd("application/json");req.Headers.Accept.ParseAdd("text/event-stream");
            req.Content=new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"Structured Widget\",\"version\":\"1.0\"}}}",Encoding.UTF8,"application/json");
            using var response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
            foreach(var value in response.Headers.WwwAuthenticate) {
                var m=Regex.Match(value.Parameter??"","resource_metadata=\"([^\"]+)\"");
                if(m.Success)candidates.Add(Https(m.Groups[1].Value));
            }
        }
        candidates.Add(new Uri("https://mcp.structured.app/.well-known/oauth-protected-resource/mcp"));
        candidates.Add(new Uri("https://mcp.structured.app/.well-known/oauth-protected-resource"));
        JsonElement meta=default;
        foreach(var c in candidates.Distinct())try{meta=await GetJson(c,ct);if(meta.TryGetProperty("authorization_servers",out _))break;}catch(HttpRequestException){}
        if(meta.ValueKind!=JsonValueKind.Object||!meta.TryGetProperty("authorization_servers",out var servers)||servers.GetArrayLength()==0)throw new InvalidOperationException("Structured neposkytl metadata OAuth. Ověř přístup k internetu nebo požádej Structured o konfiguraci vlastního klienta.");
        var issuer=Https(servers[0].GetString());var baseUrl=issuer.GetLeftPart(UriPartial.Authority);
        var path=issuer.AbsolutePath.TrimEnd('/');
        foreach(var candidate in new[]{baseUrl+"/.well-known/oauth-authorization-server"+path,issuer.AbsoluteUri.TrimEnd('/')+"/.well-known/openid-configuration",baseUrl+"/.well-known/openid-configuration"+path}) {
            try { var a=await GetJson(Https(candidate),ct);
                if(Str(a,"issuer")?.TrimEnd('/')!=issuer.AbsoluteUri.TrimEnd('/')) continue;
                if(Str(a,"authorization_endpoint")!=null&&Str(a,"token_endpoint")!=null)return(meta,a);
            } catch(HttpRequestException){}
        }
        throw new InvalidOperationException("Autorizační server Structured neposkytl podporovaná OAuth metadata.");
    }
    static Dictionary<string,string> ReadQuery(string raw) {
        return raw.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Split('=',2)).GroupBy(x=>Uri.UnescapeDataString(x[0])).ToDictionary(g=>g.Key,g=>Uri.UnescapeDataString(g.First().Length==2?g.First()[1].Replace("+"," "):""));
    }
    /// <summary>
    /// Listen for the browser redirect, validate the callback path and state, and return the authorization code.
    /// </summary>
    static async Task<string> Callback(TcpListener listener,Uri redirect,string state,CancellationToken ct) {
        while(true) {
            using var client=await listener.AcceptTcpClientAsync(ct);
            using var stream=client.GetStream();using var reader=new StreamReader(stream,Encoding.ASCII,false,4096,true);
            var first=await reader.ReadLineAsync(ct);
            for(int i=0;i<100;i++){var line=await reader.ReadLineAsync(ct);if(string.IsNullOrEmpty(line))break;}
            var parts=first?.Split(' ')??Array.Empty<string>();
            var parsed=parts.Length>1&&Uri.TryCreate(redirect.GetLeftPart(UriPartial.Authority)+parts[1],UriKind.Absolute,out var url)?url:null;
            var query=parsed!=null?ReadQuery(parsed.Query):new();
            var valid=parsed?.AbsolutePath==redirect.AbsolutePath&&query.TryGetValue("state",out var returned)&&CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(returned),Encoding.UTF8.GetBytes(state));
            var body=valid?"<html><meta charset=utf-8><body><h2>Structured Widget</h2>Odpověď přijata. Vraťte se do aplikace.</body></html>":"<html><body>Invalid callback.</body></html>";
            var bytes=Encoding.UTF8.GetBytes(body);var header=Encoding.ASCII.GetBytes("HTTP/1.1 "+(valid?"200 OK":"400 Bad Request")+"\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: "+bytes.Length+"\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header,ct);await stream.WriteAsync(bytes,ct);
            if(!valid)continue;
            if(query.TryGetValue("error",out var error))throw new InvalidOperationException("Přihlášení bylo odmítnuto: "+error);
            if(query.TryGetValue("code",out var code))return code;
        }
    }
    /// <summary>
    /// Exchange or refresh authorization credentials and store the resulting session using Windows DPAPI.
    /// </summary>
    async Task<OAuthSession> RequestToken(OAuthSession config,Dictionary<string,string> fields,CancellationToken ct) {
        using var content=new FormUrlEncodedContent(fields);
        using var response=await http.PostAsync(Https(config.TokenEndpoint),content,ct);
        var raw=await response.Content.ReadAsStringAsync(ct);
        JsonElement token;try{token=Parse(raw);}catch{throw new InvalidOperationException("OAuth server vrátil neplatnou odpověď.");}
        if(!response.IsSuccessStatusCode||ErrorCode(token)!=null)throw new InvalidOperationException("OAuth přihlášení se nezdařilo ("+(ErrorCode(token)??response.StatusCode.ToString())+").");
        var access=Str(token,"access_token");if(string.IsNullOrEmpty(access))throw new InvalidOperationException("OAuth odpověď neobsahuje přístupový token.");
        var expires=token.TryGetProperty("expires_in",out var x)&&x.TryGetInt32(out int n)?n:3600;
        config.AccessToken=access;config.RefreshToken=Str(token,"refresh_token")??config.RefreshToken;config.ExpiresAt=DateTimeOffset.UtcNow.AddSeconds(expires);
        Store.SaveSecret("oauth.bin",config);return config;
    }
    /// <summary>
    /// Run browser-based OAuth authorization with a loopback redirect, PKCE S256 and random state.
    /// </summary>
    public async Task Login(Settings settings,CancellationToken ct) {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromMinutes(8));ct=timeout.Token;
        var (resource,issuer)=await Discover(ct);
        var authorize=Https(Str(issuer,"authorization_endpoint"));var token=Https(Str(issuer,"token_endpoint"));
        var clientId=settings.ClientId.Trim();var resourceUri=Str(resource,"resource")??Endpoint.AbsoluteUri;
        if(!Uri.TryCreate(settings.RedirectUri,UriKind.Absolute,out var redirect)||redirect.Scheme!="http"||!redirect.IsLoopback||redirect.Port<1024||!string.IsNullOrEmpty(redirect.Query)||!string.IsNullOrEmpty(redirect.Fragment))throw new InvalidOperationException("Redirect URI musí být lokální HTTP adresa s portem nad 1023.");
        if(clientId.Length==0) {
            // Use public-client DCR when advertised. Never reuse another application's ID.
            var registration=Str(issuer,"registration_endpoint");
            if(registration==null)throw new InvalidOperationException("Structured neumožňuje automatickou registraci klienta. Je potřeba vlastní Client ID od Structured; viz Nastavení.");
            using var registrationContent=new StringContent(JsonSerializer.Serialize(new{client_name="Structured Widget",redirect_uris=new[]{redirect.AbsoluteUri},grant_types=new[]{"authorization_code","refresh_token"},response_types=new[]{"code"},token_endpoint_auth_method="none",scope=settings.Scope}),Encoding.UTF8,"application/json");
            using var r=await http.PostAsync(Https(registration),registrationContent,ct);
            if(!r.IsSuccessStatusCode)throw new InvalidOperationException("Structured odmítl automatickou registraci klienta. Pro vlastní aplikaci vyžaduje schválené Client ID.");
            clientId=Str(Parse(await r.Content.ReadAsStringAsync(ct)),"client_id")??throw new InvalidOperationException("Registrace nevrátila Client ID.");
        }
        var state=B64(RandomNumberGenerator.GetBytes(32));var verifier=B64(RandomNumberGenerator.GetBytes(48));
        var challenge=B64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var listener=new TcpListener(IPAddress.Loopback,redirect.Port);listener.Start();
        try {
            var parameters=new Dictionary<string,string>{{"response_type","code"},{"client_id",clientId},{"redirect_uri",redirect.AbsoluteUri},{"code_challenge",challenge},{"code_challenge_method","S256"},{"state",state},{"resource",resourceUri}};
            if(!string.IsNullOrWhiteSpace(settings.Scope))parameters["scope"]=settings.Scope;
            Process.Start(new ProcessStartInfo(authorize.AbsoluteUri+(string.IsNullOrEmpty(authorize.Query)?"?":"&")+Query(parameters)){UseShellExecute=true});
            var code=await Callback(listener,redirect,state,ct);
            var session=new OAuthSession{ClientId=clientId,TokenEndpoint=token.AbsoluteUri,Resource=resourceUri,Scope=settings.Scope};
            auth=await RequestToken(session,new(){{"grant_type","authorization_code"},{"client_id",clientId},{"code",code},{"redirect_uri",redirect.AbsoluteUri},{"code_verifier",verifier},{"resource",resourceUri}},ct);
            sessionId=null;tools.Clear();
        } finally { listener.Stop(); }
    }
    /// <summary>
    /// Refresh expiring credentials before requests; require reconnect when no refresh token is available.
    /// </summary>
    async Task EnsureToken(CancellationToken ct,bool force=false) {
        if(auth==null)throw new InvalidOperationException("Nejsi připojen ke Structured.");
        if(!force&&auth.ExpiresAt>DateTimeOffset.UtcNow.AddMinutes(1))return;
        if(string.IsNullOrEmpty(auth.RefreshToken))throw new InvalidOperationException("Přihlášení vypršelo. Připoj Structured znovu.");
        auth=await RequestToken(auth,new(){{"grant_type","refresh_token"},{"refresh_token",auth.RefreshToken},{"client_id",auth.ClientId},{"resource",auth.Resource}},ct);
        sessionId=null;tools.Clear();
    }
    /// <summary>
    /// Read JSON or server-sent events and return the matching request response, skipping notifications.
    /// </summary>
    public static async Task<JsonElement> ReadRpcResponseAsync(HttpResponseMessage response,long id,CancellationToken ct) {
        if(response.Content.Headers.ContentType?.MediaType=="text/event-stream") {
            using var stream=await response.Content.ReadAsStreamAsync(ct);using var reader=new StreamReader(stream);var buffer=new StringBuilder();
            while(true) {
                var line=await reader.ReadLineAsync(ct);
                if(line==null)break;
                if(line.StartsWith("data:")) { if(buffer.Length>0)buffer.Append('\n');buffer.Append(line[5..].TrimStart()); }
                if(line.Length==0&&buffer.Length>0) {
                    var json=Parse(buffer.ToString());buffer.Clear();
                    if(json.TryGetProperty("id",out var i)&&i.TryGetInt64(out long value)&&value==id)return json;
                }
            }
            throw new InvalidOperationException("MCP stream neobsahuje odpověď na požadavek.");
        }
        return Parse(await response.Content.ReadAsStringAsync(ct));
    }
    /// <summary>
    /// Send an MCP request with a unique request ID, negotiated protocol and session header.
    /// </summary>
    async Task<JsonElement> Rpc(string method,object data,CancellationToken ct,bool notify=false) {
        var id=Interlocked.Increment(ref requestId);
        using var req=new HttpRequestMessage(HttpMethod.Post,Endpoint);
        req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",auth!.AccessToken);
        req.Headers.Accept.ParseAdd("application/json");req.Headers.Accept.ParseAdd("text/event-stream");
        req.Headers.TryAddWithoutValidation("MCP-Protocol-Version",protocol);
        if(sessionId!=null)req.Headers.TryAddWithoutValidation("Mcp-Session-Id",sessionId);
        object body=notify?new{jsonrpc="2.0",method,@params=data}:new{jsonrpc="2.0",id,method,@params=data};
        req.Content=new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json");
        using var time=CancellationTokenSource.CreateLinkedTokenSource(ct);time.CancelAfter(TimeSpan.FromSeconds(25));
        using var response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,time.Token);
        if(response.StatusCode==HttpStatusCode.Unauthorized)throw new UnauthorizedAccessException("Structured vyžaduje přihlášení.");
        if(response.StatusCode==HttpStatusCode.NotFound){sessionId=null;tools.Clear();throw new InvalidOperationException("MCP relace vypršela. Obnov plán.");}
        response.EnsureSuccessStatusCode();
        if(response.Headers.TryGetValues("Mcp-Session-Id",out var ids))sessionId=ids.FirstOrDefault();
        if(notify)return default;
        var json=await ReadRpcResponseAsync(response,id,time.Token);
        if(json.TryGetProperty("error",out var error))throw new InvalidOperationException("MCP: "+(Str(error,"message")??"chyba protokolu"));
        if(!json.TryGetProperty("result",out var result))throw new InvalidOperationException("MCP odpověď neobsahuje výsledek.");
        return result;
    }
    /// <summary>
    /// Negotiate the MCP session and collect all available tool names, including paginated responses.
    /// </summary>
    async Task Init(CancellationToken ct) {
        await EnsureToken(ct);
        if(tools.Count>0)return;
        JsonElement result;
        try{result=await Rpc("initialize",new{protocolVersion=protocol,capabilities=new{},clientInfo=new{name="Structured Widget",version="1.0.0"}},ct);}
        catch(UnauthorizedAccessException){await EnsureToken(ct,true);result=await Rpc("initialize",new{protocolVersion=protocol,capabilities=new{},clientInfo=new{name="Structured Widget",version="1.0.0"}},ct);}
        protocol=Str(result,"protocolVersion")??protocol;
        await Rpc("notifications/initialized",new{},ct,true);
        string? cursor=null;
        do { var response=await Rpc("tools/list",cursor==null?new{}:(object)new{cursor},ct);
            foreach(var t in response.GetProperty("tools").EnumerateArray())if(Str(t,"name") is string name)tools.Add(name);
            cursor=Str(response,"nextCursor");
        }while(cursor!=null);
    }
    /// <summary>
    /// Extract structured or text-encoded tool results and reject tool errors or unknown response formats.
    /// </summary>
    public static JsonElement Unwrap(JsonElement result) {
        if(result.TryGetProperty("isError",out var isError)&&isError.ValueKind==JsonValueKind.True)throw new InvalidOperationException("Structured odmítl požadavek: "+(result.TryGetProperty("content",out var e)?e.GetRawText():"bez podrobností"));
        if(result.TryGetProperty("structuredContent",out var data)&&data.ValueKind==JsonValueKind.Object)return data;
        if(result.TryGetProperty("content",out var blocks)&&blocks.ValueKind==JsonValueKind.Array)
            foreach(var b in blocks.EnumerateArray())if(Str(b,"text") is string text)try{var json=Parse(text);if(json.ValueKind==JsonValueKind.Object)return json;}catch(JsonException){}
        throw new InvalidOperationException("Structured vrátil neznámý formát dat.");
    }
    /// <summary>
    /// Invoke only a tool advertised by the server; do not retry an uncertain mutation.
    /// </summary>
    async Task<JsonElement> Call(string name,object args,CancellationToken ct) {
        await Init(ct);
        if(!tools.Contains(name))throw new InvalidOperationException("Structured MCP neposkytuje nástroj "+name+".");
        try{return Unwrap(await Rpc("tools/call",new{name,arguments=args},ct));}
        catch(UnauthorizedAccessException){sessionId=null;tools.Clear();throw;}
    }
    /// <summary>
    /// Request exactly the selected day in the system timezone and normalize its returned tasks.
    /// </summary>
    public async Task<DaySnapshot> GetDay(string day,CancellationToken ct) {
        var local=TimeZoneInfo.Local;
        var zone=local.HasIanaId?local.Id:TimeZoneInfo.TryConvertWindowsIdToIanaId(local.Id,out var iana)?iana:
            throw new InvalidOperationException("Časové pásmo systému nelze převést na IANA identifikátor.");
        var data=await Call("get_tasks_for_day",new{day,timezone=zone},ct);
        var snapshot=data.Deserialize<DaySnapshot>(Store.Json)??throw new InvalidOperationException("Neplatný denní plán.");
        if(snapshot.Day!=day||!data.TryGetProperty("tasks",out _))throw new InvalidOperationException("Structured vrátil jiný den nebo neplatný plán.");
        snapshot.FetchedAt=DateTime.Now;snapshot.Normalize();return snapshot;
    }
    /// <summary>
    /// Update completion for a standalone task or a specific recurring occurrence.
    /// </summary>
    public async Task SetDone(PlanTask task,bool done,CancellationToken ct) {
        var args=task.Target();
        args["is_completed"]=done;
        await Call("update_task",args,ct);
    }
    /// <summary>
    /// Update only the named subtask through the edit_subtasks API.
    /// </summary>
    public async Task SetSubtask(PlanTask task,Subtask sub,bool done,CancellationToken ct) {
        var args=task.Target();
        args["operations"]=new[]{new{op="set_completed",id=sub.Id,is_completed=done}};
        await Call("edit_subtasks",args,ct);
    }
    public void Dispose()=>http.Dispose();
}

