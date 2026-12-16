using System.Text.Json;
using System.Text.Json.Serialization;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;
using Nas.Backup;

namespace Nas.Wake;

/// <summary>What the body of <c>POST /leases</c> says (PLAN 8). The app is never in it: the door takes the app from the key.</summary>
public sealed record LeaseBody(string? Reason = null, int? Minutes = null, bool Confirmed = false, string? Person = null);

/// <summary>The body of <c>POST /leases/{id}/renew</c>; may be left out.</summary>
public sealed record RenewBody(int? Minutes = null);

/// <summary>
/// The door <c>/api/nas/v1</c> for other apps (PLAN 8, SEC-07): the key of a connected app with the scope <c>nas.status</c> (GET /status), <c>nas.backup</c> (/backup-target) or <c>nas.wake</c> (everything else) opens it, a wrong, revoked or too weak key is a 401 before anything
/// else; the calling app is what <see cref="ConnectedApps.Current"/> says, never what the body says. The routes call services of the area Door and turn the result into the status of PLAN 8: 202 (the NAS is waking), 200, 204, 429 with
/// <c>retryAfter</c>, 403 with a <c>code</c>, 409 paused. Every answer, a refusal too, is <c>{"code","message"}</c> (plus <c>retryAfter</c>) and never carries a key or a text of another server.
/// </summary>
public static class NasDoor
{
    public const string Prefix = "/api/nas/v1", StatusScope = "nas.status", WakeScope = "nas.wake", BackupScope = "nas.backup";

    private const string BackupPath = "/backup-target";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static ApiDoor Door => new(Prefix, Check, 4096) { Refuse = WriteErrorAsync };

    private static ValueTask<bool> Check(HttpContext ctx)
    {
        var status = HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Path.Equals(Prefix + "/status", StringComparison.OrdinalIgnoreCase);
        var backup = ctx.Request.Path.Equals(Prefix + BackupPath, StringComparison.OrdinalIgnoreCase);          // both methods: a key that may make the target may read it, and no other scope may
        return ctx.RequestServices.GetRequiredService<ConnectedApps>().PassAsync(ctx, status ? StatusScope : backup ? BackupScope : WakeScope);
    }

    public static IEndpointRouteBuilder MapNasDoor(this IEndpointRouteBuilder routes)
    {
        var g = routes.MapGroup(Prefix);
        g.MapGet("/status", (HttpContext ctx) => Serve(ctx, ctx.RequestServices.GetRequiredService<DoorNasStatus>(), new None(), v => (200, v)));
        g.MapPost("/leases", async (HttpContext ctx) =>
        {
            if (await ReadAsync(ctx, new LeaseBody(), optional: false) is not { } b) return;
            if (!Caller(ctx, out var app, out var owner)) return;
            var person = (b.Person ?? "").Trim();
            var input = new LeaseRequest(app, owner, person, (b.Reason ?? "").Trim(), b.Minutes, b.Confirmed, ByPerson: b.Confirmed && person.Length > 0);
            // 202: the NAS is waking and the lease holds from now; 200: it is up
            await Serve(ctx, ctx.RequestServices.GetRequiredService<DoorRequestLease>(), input, a => (a.State == NasStates.Awake ? 200 : 202, new { leaseId = a.LeaseId, state = a.State, readyInSeconds = a.ReadyInSeconds, until = a.Until }));
        });
        g.MapPost("/leases/{id:guid}/renew", async (HttpContext ctx, Guid id) =>
        {
            if (await ReadAsync(ctx, new RenewBody(), optional: true) is not { } b) return;
            if (!Caller(ctx, out var app, out var owner)) return;
            await Serve(ctx, ctx.RequestServices.GetRequiredService<DoorRenewLease>(), new LeaseRenew(app, owner, id, b.Minutes), a => (200, new { leaseId = a.LeaseId, until = a.Until }));
        });
        g.MapDelete("/leases/{id:guid}", async (HttpContext ctx, Guid id) =>
        {
            if (!Caller(ctx, out var app, out var owner)) return;
            await Serve(ctx, ctx.RequestServices.GetRequiredService<DoorEndLease>(), new LeaseEnd(app, owner, id), _ => (204, null));
        });
        // the backup target (STATE 3b): the scope nas.backup opens exactly these two; the caller chooses no name, the door takes the app from the key
        g.MapPost(BackupPath, async (HttpContext ctx) =>
        {
            if (!Caller(ctx, out var app, out _)) return;
            await Serve(ctx, ctx.RequestServices.GetRequiredService<DoorMakeBackupTarget>(), new BackupAsk(app), a => (200, a));
        });
        g.MapGet(BackupPath, (HttpContext ctx) => Serve(ctx, ctx.RequestServices.GetRequiredService<DoorReadBackupTarget>(), new None(), a => (200, a)));
        return routes;
    }

    // the app and the connection the key belongs to; the door's check has put them there, so a request without them never got here
    private static bool Caller(HttpContext ctx, out string app, out Guid owner)
    {
        var c = ConnectedApps.Current(ctx);
        app = c is null ? "?" : LeaseInput.AppKey(c.Name);
        owner = c?.Id ?? Guid.Empty;
        if (c is null) ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return c is not null;
    }

    private static async Task Serve<TIn, TOut>(HttpContext ctx, Service<TIn, TOut> service, TIn input, Func<TOut, (int Status, object? Body)> answer)
    {
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        ctx.Response.Headers.CacheControl = "no-store";
        var result = await scope.Run(service, input, ctx.RequestAborted);
        if (!result.Ok)
        {
            ctx.Response.StatusCode = result.Error!.Status;
            await WriteErrorAsync(ctx, result.Error);
            return;
        }
        var (status, body) = answer(result.Value);
        ctx.Response.StatusCode = status;
        if (body is null) return;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(ctx.Response.Body, body, Json, ctx.RequestAborted);
    }

    // a JSON object (or nothing, when optional); anything else is a 400 with a code, written here, and null is returned
    private static async Task<T?> ReadAsync<T>(HttpContext ctx, T empty, bool optional) where T : class
    {
        var request = ctx.Request;
        if (optional && request.ContentLength is null or 0 && request.ContentType is null) return empty;
        if (request.ContentType is not { } type || !type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) return await Bad<T>(ctx);
        try { return await JsonSerializer.DeserializeAsync<T>(request.Body, Json, ctx.RequestAborted) ?? await Bad<T>(ctx); }
        catch (Exception e) when (e is JsonException or BadHttpRequestException or InvalidDataException or NotSupportedException) { return await Bad<T>(ctx); }
    }

    private static async Task<T?> Bad<T>(HttpContext ctx) where T : class
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        await WriteErrorAsync(ctx, Error.Invalid("invalid", "The body is not a JSON object of the expected shape."));
        return null;
    }

    /// <summary>The body of every refusal of this door: <c>{"code","message"}</c> and, for a wait, <c>retryAfter</c> (seconds, also as the header). The status is set by the caller; the guard's own refusals (401, 413) come here too.</summary>
    public static Task WriteErrorAsync(HttpContext ctx, Error error)
    {
        ctx.Response.ContentType = "application/json; charset=utf-8";
        if (error.RetryAfter > 0) ctx.Response.Headers.RetryAfter = error.RetryAfter.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return JsonSerializer.SerializeAsync(ctx.Response.Body, new { code = error.Code, message = error.Message, retryAfter = error.RetryAfter > 0 ? error.RetryAfter : (int?)null }, Json, ctx.RequestAborted);
    }
}
