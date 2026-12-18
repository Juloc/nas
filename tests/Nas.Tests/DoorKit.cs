using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Nas.Tests;

/// <summary>A TCP probe the test switches: "the NAS is up" is both ports answering. It counts every ask, so a test can say that nothing probed.</summary>
internal sealed class SwitchTcp : ITcpProbe
{
    public bool Up { get; set; }
    public int Asks;

    public Task<bool> CanConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        Interlocked.Increment(ref Asks);
        return Task.FromResult(Up);
    }
}

/// <summary>A waker that records and answers what the test says; it never touches a network.</summary>
internal sealed class FakeWaker : IWaker
{
    public List<WakeTarget> Sent { get; } = [];
    public Error? Fail { get; set; }

    public Task<Result<None>> WakeAsync(WakeTarget target, CancellationToken ct)
    {
        lock (Sent) Sent.Add(target);
        return Task.FromResult(Fail is { } e ? (Result<None>)e : new None());
    }

    public List<(WakeTarget Target, string Mac, string Broadcast)> Targets { get; } = [];

    public Task<Result<string>> SetTargetAsync(WakeTarget target, string mac, string broadcast, CancellationToken ct)
    {
        lock (Targets) Targets.Add((target, mac, broadcast));
        return Task.FromResult(Fail is { } e ? (Result<string>)e : "set");
    }
}

/// <summary>A host key reader that answers what the test says and records what it was asked; it never touches a network.</summary>
internal sealed class FakeHostKeyReader : IHostKeyReader
{
    public static readonly HostKey Key = new("ssh-ed25519", "SHA256:" + new string('A', 43));
    public List<(string Address, int Port)> Asked { get; } = [];
    public Error? Fail { get; set; }

    public Task<Result<HostKey>> ReadAsync(string address, int port, CancellationToken ct)
    {
        lock (Asked) Asked.Add((address, port));
        return Task.FromResult(Fail is { } e ? (Result<HostKey>)e : Key);
    }
}

/// <summary>A logger that keeps every line it is given, so a test can say what was never written to a log.</summary>
internal sealed class CaptureLogs : ILoggerProvider
{
    public List<string> Lines { get; } = [];

    public ILogger CreateLogger(string categoryName) => new Sink(this);
    public void Dispose() { }

    private sealed class Sink(CaptureLogs owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (owner.Lines) owner.Lines.Add(formatter(state, exception) + (exception is null ? "" : " " + exception));
        }
    }
}

/// <summary>
/// The app as a server in memory with a clock, a probe and a waker the test holds, a NAS that is set up (address, automatics on), and connected apps with keys. Everything is made-up: the addresses are 192.0.2.x, the keys are random throwaway values.
/// </summary>
internal sealed class DoorKit : IAsyncDisposable
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);          // a Monday noon, UTC

    public const string HostId = "00000000-0000-7000-8000-0000000000b1";

    public AppKit Kit { get; private set; } = null!;
    public ManualTime Clock { get; } = new(T0);
    public SwitchTcp Tcp { get; } = new();
    public FakeWaker Waker { get; } = new();
    public FakeDsm Dsm { get; } = new();          // one fake NAS for the whole test, so it can say what was asked of it
    public FakeHostKeyReader HostKeys { get; } = new();
    public CaptureLogs Logs { get; } = new();
    public NpgsqlDataSource Db => Kit.App.Services.GetRequiredService<NpgsqlDataSource>();

    public static async Task<DoorKit> StartAsync(Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? more = null, bool useFakeWaker = true)
    {
        var kit = new DoorKit();
        kit.Kit = await AppKit.StartAsync(background: false, configure: b =>
        {
            b.Services.AddSingleton<TimeProvider>(kit.Clock);
            b.Services.AddSingleton(new NasAdapters(_ => kit.Dsm, kit.Tcp));
            b.Services.AddSingleton<IHostKeyReader>(kit.HostKeys);
            if (useFakeWaker) b.Services.AddSingleton<IWaker>(kit.Waker);
            b.Logging.AddProvider(kit.Logs);
            more?.Invoke(b);
        });
        await kit.SqlAsync($"update nas set address = '192.0.2.20', automatics = true, julos_host = '{HostId}', julos_person = '{HostId[..^1]}2', wol_target = 'nas', mac = '00:11:32:aa:bb:cc'");
        return kit;
    }

    /// <summary>The NAS as the backup target needs it: the DSM account saved (sealed, as the app saves it), two shares, and the NAS up.</summary>
    public async Task SetUpBackupAsync(bool up = true)
    {
        var sealedPassword = Kit.App.Services.GetRequiredService<NasStore>().SealPassword(FakeDsm.Password);
        await SqlAsync("update nas set account_name = 'nas-app', password_sealed = $1, shares = '{media,paperless}'", sealedPassword);
        Tcp.Up = up;
    }

    public async Task<int> SqlAsync(string sql, params object[] args)
    {
        await using var cmd = Db.CreateCommand(sql);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        return await cmd.ExecuteNonQueryAsync();
    }

    public async Task<T?> ScalarAsync<T>(string sql, params object[] args)
    {
        await using var cmd = Db.CreateCommand(sql);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        var v = await cmd.ExecuteScalarAsync();
        if (v is DateTime d) v = new DateTimeOffset(d.ToUniversalTime());
        return v is null or DBNull ? default : (T)v;
    }

    private int _origin;

    /// <summary>A connected app of this installation, as the connect protocol leaves it: a row with the SHA-256 of a random key, the name it gave and its scopes. Returns the key.</summary>
    public async Task<(string Key, Guid Id)> ConnectAsync(string name, params string[] scopes)
    {
        var key = ConnectRules.NewKey();
        var id = Guid.NewGuid();
        await SqlAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at) values ($1, $2, $3, $4, $5, $6, now())",
            id, $"https://app{++_origin}.example.com", name, $"https://app{_origin}.example.com/connect/back", scopes, ConnectRules.Hash(key));
        return (key, id);
    }

    public async Task RevokeAsync(Guid id) => await SqlAsync("update connected_apps set key_hash = null, revoked_at = now() where id = $1", id);

    public async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseHeaders Headers)> SendAsync(HttpMethod method, string path, string? key, object? body = null)
    {
        var req = new HttpRequestMessage(method, "/api/nas/v1" + path);
        if (key is not null) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        if (body is not null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var res = await Kit.Client.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), res.Headers);
    }

    public async Task<List<(string Kind, string App, string Person, string Detail)>> EventsAsync()
    {
        var rows = new List<(string, string, string, string)>();
        await using var cmd = Db.CreateCommand("select kind, app, person, detail from events order by id");
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) rows.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        return rows;
    }

    /// <summary>The access token of the person who talks to the tool door (set by the test).</summary>
    public string ToolToken { get; set; } = "";

    private async Task<JsonElement> RpcAsync(string method, object? parameters)
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters });
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + ToolToken);
        var res = await Kit.Client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    /// <summary>A tool call: whether it failed and the text of its answer.</summary>
    public async Task<(bool Error, string Text)> CallAsync(string tool, object? arguments = null)
    {
        var reply = await RpcAsync("tools/call", new { name = tool, arguments = arguments ?? new { } });
        if (reply.TryGetProperty("error", out var rpc)) return (true, rpc.ToString());
        var result = reply.GetProperty("result");
        return (result.GetProperty("isError").GetBoolean(), result.GetProperty("content")[0].GetProperty("text").GetString()!);
    }

    public async Task<Dictionary<string, JsonElement>> ToolsAsync(bool all) =>
        (await RpcAsync("tools/list", new { all })).GetProperty("result").GetProperty("tools").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);

    public async ValueTask DisposeAsync() => await Kit.DisposeAsync();
}
