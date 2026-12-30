using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Nas.Tests;

/// <summary>The NAS's own certificate is remembered at the first connection; another one stops the connection before anything is sent, until the owner says to trust it. Against a small TLS server on this machine with throwaway certificates.</summary>
public class CertificateTests
{
    private const string Password = "throwaway-certificate-test-1";

    /// <summary>A server that refuses every login and counts the requests that reached it.</summary>
    private sealed class TlsNas : IAsyncDisposable
    {
        private WebApplication _app = null!;
        public int Port { get; private set; }
        public int Requests;
        public string Fingerprint { get; private set; } = "";

        public static async Task<TlsNas> StartAsync(int port = 0)
        {
            var nas = new TlsNas();
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var made = new CertificateRequest("CN=nas.example", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            var certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
            nas.Fingerprint = NasCertificate.FingerprintOf(certificate);
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrelHttpsConfiguration().ConfigureKestrel(o => o.Listen(IPAddress.Loopback, port, l => l.UseHttps(certificate)));
            nas._app = builder.Build();
            nas._app.Run(ctx =>
            {
                Interlocked.Increment(ref nas.Requests);
                return ctx.Response.WriteAsync("{\"success\":false,\"error\":{\"code\":400}}");
            });
            await nas._app.StartAsync();
            nas.Port = new Uri(nas._app.Urls.First()).Port;
            return nas;
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }

    private static async Task<Result<None>> Check(AppKit kit, string token)
    {
        await using var scope = kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        await request.ResolveCallerAsync(token, default);
        return await request.Run(scope.ServiceProvider.GetRequiredService<CheckNasConnection>(), default(None), default);
    }

    private static async Task SetUp(AppKit kit, int port)
    {
        var store = kit.App.Services.GetRequiredService<NasStore>();
        await kit.App.Services.GetRequiredService<NpgsqlDataSource>().InTransactionAsync(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            await NasStore.SavePlaceAsync(t, new NasInput.Place("127.0.0.1", "", "", port, true, true, [], []), default);
            await store.SaveAccessAsync(t, new NasInput.Access("nas-app", Password), default);
        });
    }

    [Fact]
    public async Task The_first_certificate_is_remembered_another_one_gets_nothing_until_the_owner_trusts_it()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        Task<string> Column(string name) => db.ScalarAsync<string>($"select {name} from nas where id = 1", default)!;

        var first = await TlsNas.StartAsync();
        var port = first.Port;
        await SetUp(kit, port);
        Assert.Equal("nas.auth_failed", (await Check(kit, admin.Token)).Error!.Code);          // reached the NAS
        Assert.True(first.Requests > 0);
        Assert.Equal(first.Fingerprint, await Column("cert_pin"));
        await first.DisposeAsync();

        await using var second = await TlsNas.StartAsync(port);
        Assert.Equal(NasErrors.CertificateChanged, (await Check(kit, admin.Token)).Error!.Code);
        Assert.Equal(0, second.Requests);                                                       // not one request, so no password
        Assert.Equal(first.Fingerprint, await Column("cert_pin"));
        Assert.Equal(second.Fingerprint, await Column("cert_seen"));

        // the question names both
        var question = WebUtility.HtmlDecode(await (await kit.Client.SendAsync(kit.Get(NasCertificatePage.Address, admin.Token))).Content.ReadAsStringAsync());
        Assert.Contains(first.Fingerprint, question);
        Assert.Contains(second.Fingerprint, question);
        Assert.Contains(TrustNasCertificate.Purpose, question);          // the button is the confirming press

        // an answer to a certificate that is not the one seen last changes nothing
        await kit.PostAsync(NasCertificatePage.Address, admin.Token, NasCertificatePage.Address, ("_confirms", TrustNasCertificate.Purpose), ("fingerprint", first.Fingerprint));
        Assert.Equal(first.Fingerprint, await Column("cert_pin"));
        Assert.Equal(second.Fingerprint, await Column("cert_seen"));

        await kit.PostAsync(NasCertificatePage.Address, admin.Token, NasCertificatePage.Address, ("_confirms", TrustNasCertificate.Purpose), ("fingerprint", second.Fingerprint));
        Assert.Equal(second.Fingerprint, await Column("cert_pin"));
        Assert.Equal("", await Column("cert_seen"));
        Assert.Equal("nas.auth_failed", (await Check(kit, admin.Token)).Error!.Code);
        Assert.True(second.Requests > 0);
    }

    [Theory]
    [InlineData("192.0.2.21", 5001, true, false)]          // another machine
    [InlineData("192.0.2.20", 5002, true, false)]          // another port
    [InlineData("192.0.2.20", 5001, false, false)]         // without https
    [InlineData("192.0.2.20", 5001, true, true)]           // nothing that changes where the password goes
    public async Task A_new_place_takes_the_stored_password_away(string address, int port, bool https, bool kept)
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        await SetUp(kit, 5001);
        await using (var cmd = db.CreateCommand("update nas set address = '192.0.2.20'")) await cmd.ExecuteNonQueryAsync();

        await using var scope = kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        await request.ResolveCallerAsync(admin.Token, default);
        var saved = await request.Run(scope.ServiceProvider.GetRequiredService<SaveNasPlace>(), new NasPlaceInput(address, "", "", port, https, true, ""), default);

        Assert.True(saved.Ok, saved.Error?.Message);
        Assert.Equal(kept, await db.ScalarAsync<bool>("select password_sealed is not null from nas where id = 1", default));
    }
}
