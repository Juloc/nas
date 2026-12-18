using System.Net;
using Base.Core;
using Base.Web;
using Base.Web.Net;

namespace Nas.Tests;

/// <summary>The waker that asks the JulOS host agent through the hub (PLAN 5): what it sends, what each answer of the hub and the agent becomes, and that nothing of the other side or the key is ever in an error.</summary>
public class JulosAgentWakerTests
{
    private const string Key = "hub-key-throwaway-0123456789abcdef", Host = "00000000-0000-7000-8000-0000000000b1", Person = "00000000-0000-7000-8000-0000000000a1", Leak = "TEXT-OF-THE-OTHER-SIDE";

    private static readonly WakeTarget Target = new(Host, Person, "nas");

    private static JulosAgentWaker Make(FakeHub hub, HubLink? link = null, bool noHub = false) =>
        new(new FixedHub(noHub ? null : link ?? new HubLink("https://hub.example.com", Key, ["ai", "agent"])), new JulosHttp(new HttpClient(hub)));

    private static FakeHub Answer(HttpStatusCode status, string body) => new((_, _) => (status, body));

    [Fact]
    public async Task It_sends_the_request_of_the_agent_door_and_a_sent_packet_is_a_wake()
    {
        var hub = Answer(HttpStatusCode.OK, "{\"status\":200,\"body\":{\"sent\":true,\"target\":\"nas\",\"mac\":\"aa:bb:cc:dd:ee:ff\"}}");
        var r = await Make(hub).WakeAsync(Target, default);
        Assert.True(r.Ok);
        var asked = Assert.Single(hub.Requests);
        Assert.Equal($"https://hub.example.com/api/agent/v1/hosts/{Host}/request", asked.Url);
        Assert.Equal("Bearer " + Key, asked.Authorization);
        Assert.Equal(Person, asked.Person);
        Assert.Equal("{\"method\":\"POST\",\"path\":\"/v1/host/wol\",\"body\":{\"target\":\"nas\"},\"timeout\":10}", asked.Body);
    }

    [Fact]
    public async Task Without_the_machine_the_person_the_target_or_a_hub_it_sends_nothing_and_says_there_is_no_waker()
    {
        var hub = Answer(HttpStatusCode.OK, "{}");
        foreach (var target in new[] { Target with { HostId = "" }, Target with { Person = "" }, Target with { Target = "" } })
            Assert.Equal(NasErrors.NoWaker, (await Make(hub).WakeAsync(target, default)).Error!.Code);
        Assert.Equal(NasErrors.NoWaker, (await Make(hub, noHub: true).WakeAsync(Target, default)).Error!.Code);
        Assert.Equal(NasErrors.NoWaker, (await new NoWaker().WakeAsync(Target, default)).Error!.Code);
        Assert.Empty(hub.Requests);
    }

    [Fact]
    public async Task A_connection_without_the_right_for_the_agent_sends_nothing()
    {
        var hub = Answer(HttpStatusCode.OK, "{}");
        var r = await Make(hub, new HubLink("https://hub.example.com", Key, ["ai", "signin"])).WakeAsync(Target, default);
        Assert.Equal(NasErrors.NoAgentRight, r.Error!.Code);
        Assert.Empty(hub.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "", NasErrors.HubDenied)]
    [InlineData(HttpStatusCode.NotFound, "{\"error\":{\"code\":\"not_found\"}}", NasErrors.HostNotFound)]
    [InlineData(HttpStatusCode.NotFound, "{\"error\":{\"code\":\"unknown_person\"}}", NasErrors.UnknownPerson)]
    [InlineData(HttpStatusCode.Conflict, "{\"error\":{\"code\":\"agent_offline\"}}", NasErrors.AgentOffline)]
    [InlineData(HttpStatusCode.Conflict, "{\"error\":{\"code\":\"no_agent\"}}", NasErrors.NoAgent)]
    [InlineData(HttpStatusCode.Conflict, "not json at all", NasErrors.AgentOffline)]
    [InlineData(HttpStatusCode.TooManyRequests, "{\"error\":{\"code\":\"busy\"}}", NasErrors.HubBusy)]
    [InlineData(HttpStatusCode.BadGateway, "{\"error\":{\"code\":\"agent_bad_answer\"}}", NasErrors.AgentBadAnswer)]
    [InlineData(HttpStatusCode.GatewayTimeout, "{\"error\":{\"code\":\"agent_timeout\"}}", NasErrors.AgentTimeout)]
    [InlineData(HttpStatusCode.InternalServerError, "oops", NasErrors.UnknownAnswer)]
    [InlineData(HttpStatusCode.OK, "{\"status\":403,\"body\":{\"error\":\"not allowed\"}}", NasErrors.WakerRefused)]
    [InlineData(HttpStatusCode.OK, "{\"status\":429,\"body\":{}}", NasErrors.WakerBusy)]
    [InlineData(HttpStatusCode.OK, "{\"status\":200,\"body\":{\"sent\":false}}", NasErrors.WakerFailed)]
    [InlineData(HttpStatusCode.OK, "{\"status\":500,\"body\":{}}", NasErrors.WakerFailed)]
    [InlineData(HttpStatusCode.OK, "<html>", NasErrors.UnknownAnswer)]
    [InlineData(HttpStatusCode.OK, "{\"body\":{\"sent\":true}}", NasErrors.UnknownAnswer)]
    public async Task Every_answer_of_the_hub_and_the_agent_becomes_a_clear_code_and_never_a_crash(HttpStatusCode status, string body, string code)
    {
        var r = await Make(Answer(status, body.StartsWith('{') ? body[..^1] + ",\"leak\":\"" + Leak + "\"}" : body)).WakeAsync(Target, default);
        Assert.False(r.Ok);
        Assert.Equal(code, r.Error!.Code);
        Assert.Equal(ErrorKind.Unavailable, r.Error.Kind);
        // nothing of the other side's text and not the key
        Assert.DoesNotContain(Leak, r.Error.Message + r.Error.Code);
        Assert.DoesNotContain(Key, r.Error.Message + r.Error.Code + r.Error);
    }

    [Fact]
    public async Task A_hub_that_cannot_be_reached_is_an_error_not_an_exception()
    {
        var down = new FakeHub((_, _) => throw new HttpRequestException("connection refused to " + Key));
        var r = await Make(down).WakeAsync(Target, default);
        Assert.Equal(NasErrors.HubUnreachable, r.Error!.Code);
        Assert.DoesNotContain(Key, r.Error.Message);
        // a too big answer is refused as well
        var big = Answer(HttpStatusCode.OK, new string('x', 70_000));
        Assert.Equal(NasErrors.HubUnreachable, (await Make(big).WakeAsync(Target, default)).Error!.Code);
    }

    [Theory]
    [InlineData("ftp://hub.example.com")]
    [InlineData("not a url")]
    public async Task A_hub_address_that_is_no_web_address_is_not_called(string hubBase)
    {
        var hub = Answer(HttpStatusCode.OK, "{\"status\":200,\"body\":{\"sent\":true}}");
        var r = await Make(hub, new HubLink(hubBase, Key, ["agent"])).WakeAsync(Target, default);
        Assert.Equal(NasErrors.HubUnreachable, r.Error!.Code);
        Assert.Empty(hub.Requests);
    }

    [Theory]
    [InlineData("http://203.0.113.9")]          // the key never travels in clear to a public address: the base's guard refuses at the connection, before any byte
    [InlineData("http://192.0.2.9")]
    public async Task The_key_is_not_sent_in_clear_to_a_public_http_hub(string hubBase)
    {
        using var client = new HttpClient(Outbound.CreateHandler(JulosHttp.Rules));
        var waker = new JulosAgentWaker(new FixedHub(new HubLink(hubBase, Key, ["agent"])), new JulosHttp(client));
        var r = await waker.WakeAsync(Target, default);
        Assert.Equal(NasErrors.HubUnreachable, r.Error!.Code);
    }

    [Theory]
    [InlineData("http://192.168.1.5:8080")]
    [InlineData("http://10.0.0.2")]
    [InlineData("http://localhost:8080")]
    [InlineData("http://julos:8080")]
    [InlineData("https://hub.example.com/")]
    public async Task Plain_http_is_allowed_only_inside_the_own_network_and_https_anywhere(string hubBase)
    {
        var hub = Answer(HttpStatusCode.OK, "{\"status\":200,\"body\":{\"sent\":true}}");
        Assert.True((await Make(hub, new HubLink(hubBase, Key, ["agent"])).WakeAsync(Target, default)).Ok);
    }

    [Fact]
    public void The_text_of_the_link_never_shows_the_key()
    {
        Assert.DoesNotContain(Key, new HubLink("https://hub.example.com", Key, ["agent"]).ToString());
    }

    [Fact]
    public async Task Setting_the_target_puts_the_mac_and_broadcast_on_the_agent_and_a_saved_answer_is_set()
    {
        var hub = Answer(HttpStatusCode.OK, "{\"status\":200,\"body\":{\"saved\":true,\"target\":\"nas\",\"mac\":\"aa:bb:cc:dd:ee:ff\"}}");
        var r = await Make(hub).SetTargetAsync(Target, "aa:bb:cc:dd:ee:ff", "192.0.2.255", default);
        Assert.Equal("set", r.Value);
        var asked = Assert.Single(hub.Requests);
        Assert.Equal($"https://hub.example.com/api/agent/v1/hosts/{Host}/request", asked.Url);
        Assert.Equal("Bearer " + Key, asked.Authorization);
        Assert.Equal(Person, asked.Person);
        Assert.Equal("{\"method\":\"PUT\",\"path\":\"/v1/host/wol/targets/nas\",\"body\":{\"mac\":\"aa:bb:cc:dd:ee:ff\",\"broadcast\":\"192.0.2.255\"},\"timeout\":10}", asked.Body);
    }

    [Fact]
    public async Task Without_a_broadcast_only_the_mac_is_sent_and_without_the_waker_nothing_is_sent()
    {
        var hub = Answer(HttpStatusCode.OK, "{\"status\":200,\"body\":{\"saved\":true}}");
        Assert.True((await Make(hub).SetTargetAsync(Target, "aa:bb:cc:dd:ee:ff", "", default)).Ok);
        Assert.Equal("{\"method\":\"PUT\",\"path\":\"/v1/host/wol/targets/nas\",\"body\":{\"mac\":\"aa:bb:cc:dd:ee:ff\"},\"timeout\":10}", Assert.Single(hub.Requests).Body);
        Assert.Equal(NasErrors.NoWaker, (await Make(hub).SetTargetAsync(Target with { HostId = "" }, "aa:bb:cc:dd:ee:ff", "", default)).Error!.Code);
        Assert.Equal(NasErrors.NoAgentRight, (await Make(hub, new HubLink("https://hub.example.com", Key, ["signin"])).SetTargetAsync(Target, "aa:bb:cc:dd:ee:ff", "", default)).Error!.Code);
        Assert.Single(hub.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "{\"status\":409,\"body\":{\"error\":\"fixed_target\"}}", "fixed")]
    [InlineData(HttpStatusCode.OK, "{\"status\":409,\"body\":{\"error\":\"too_many_targets\"}}", NasErrors.WolTooMany)]
    [InlineData(HttpStatusCode.OK, "{\"status\":400,\"body\":{\"error\":\"invalid_request\"}}", NasErrors.WolInvalid)]
    [InlineData(HttpStatusCode.OK, "{\"status\":404,\"body\":{}}", NasErrors.AgentTooOld)]
    [InlineData(HttpStatusCode.OK, "{\"status\":400,\"body\":{\"error\":\"ungueltig\"}}", NasErrors.AgentTooOld)]
    [InlineData(HttpStatusCode.OK, "{\"status\":403,\"body\":{\"error\":\"not_permitted\"}}", NasErrors.WakerRefused)]
    [InlineData(HttpStatusCode.OK, "{\"status\":200,\"body\":{\"saved\":false}}", NasErrors.WakerFailed)]
    [InlineData(HttpStatusCode.OK, "{\"status\":409,\"body\":{\"error\":\"something_new\"}}", NasErrors.WakerFailed)]
    [InlineData(HttpStatusCode.OK, "not json", NasErrors.UnknownAnswer)]
    [InlineData(HttpStatusCode.NotFound, "{\"error\":{\"code\":\"unknown_person\"}}", NasErrors.UnknownPerson)]
    [InlineData(HttpStatusCode.Conflict, "{\"error\":{\"code\":\"agent_offline\"}}", NasErrors.AgentOffline)]
    public async Task Every_answer_to_setting_the_target_is_set_fixed_or_a_clear_code_and_never_text_of_the_other_side(HttpStatusCode status, string body, string expected)
    {
        var r = await Make(Answer(status, body.StartsWith('{') ? body[..^1] + ",\"leak\":\"" + Leak + "\"}" : body)).SetTargetAsync(Target, "aa:bb:cc:dd:ee:ff", "", default);
        if (r.Ok) Assert.Equal(expected, r.Value);
        else { Assert.Equal(expected, r.Error!.Code); Assert.DoesNotContain(Leak, r.Error.Message + r.Error.Code); }
    }
}
