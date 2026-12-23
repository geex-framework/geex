using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Identity.Core.Entities;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.ClientNotification;
using Geex.Extensions.Requests.MultiTenant;
using Geex.Extensions.MultiTenant.Core;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public class SubscriptionSessionTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static readonly string Password = "Password123!".ToMd5();

    [Fact]
    public async Task MissingBearer_IsRejectedAtConnectionInit()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var socket = await Connect(null, timeout.Token);
        (await Receive(socket, timeout.Token)).ShouldBeNull();
        socket.CloseStatus.ShouldBe((WebSocketCloseStatus)4401);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpgradeBearer_CannotAuthorizeRevokedOrDifferentTokenAtConnectionInit(bool revoked)
    {
        var (tenant, id, bearer) = await CreateSession();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var socket = await Open(timeout.Token, bearer);
        if (revoked) await Login(tenant, id);
        await Initialize(socket, revoked ? bearer : "invalid", timeout.Token);
        (await Receive(socket, timeout.Token)).ShouldBeNull();
        socket.CloseStatus.ShouldBe((WebSocketCloseStatus)4401);
    }

    private async Task<(string Tenant, string Id, string Bearer)> CreateSession()
    {
        var tenant = $"ws_{ObjectId.GenerateNewId()}";
        var uow = ScopedService.GetRequiredService<IUnitOfWork>();
        uow.Create(new CreateTenantRequest { Code = tenant, Name = tenant });
        await uow.SaveChanges();
        using var current = ScopedService.GetRequiredService<ICurrentTenant>().Change(tenant);
        var user = uow.Create(new CreateUserRequest { Username = tenant, Password = Password });
        await uow.SaveChanges();
        using var oidc = await OidcTestClient.CreateAsync(factory, await Login(tenant, user.Id));
        return (tenant, user.Id, await oidc.GetAccessTokenAsync());
    }

    [Fact]
    public async Task DataChangeUsesTheAuthenticatedTenantAndContainsOnlyAReadHint()
    {
        var (tenant, _, bearer) = await CreateSession();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        using var socket = await Connect(bearer, token);
        ((await Receive(socket, token))?["type"]?.ToString()).ShouldBe("connection_ack");
        await Send(socket, new
        {
            id = "changes", type = "subscribe", payload = new
            {
                query = "subscription { onDataChange { __typename ... on DataChangeClientNotify { eventId dataChangeType } } }"
            }
        }, token);
        var ready = await Receive(socket, token);
        (ready?["payload"]?["data"]?["onDataChange"]?["__typename"]?.ToString())
            .ShouldBe("SubscriptionReadyClientNotify", ready?.ToString());
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (current.Change(""))
        {
            work.Attach(new Role(ObjectId.GenerateNewId().ToString()));
            await work.SaveChanges();
        }
        using (current.Change(tenant))
        {
            work.Attach(new Org(ObjectId.GenerateNewId().ToString(), "Changed"));
            await work.SaveChanges();
        }
        var frame = await Receive(socket, token);
        var data = frame?["payload"]?["data"]?["onDataChange"];
        data?["dataChangeType"]?.ToString().ShouldBe("Org", frame?.ToString());
        (data?["eventId"]?.ToString()).ShouldNotBeNullOrWhiteSpace();

        var sender = scope.ServiceProvider.GetRequiredService<HotChocolate.Subscriptions.ITopicEventSender>();
        var custom = new DataChangeClientNotify(DataChangeType.FromValue("BusinessOrder"));
        await sender.SendAsync($"OnDataChange:{tenant}", ClientNotifyEnvelope.From(custom), token);
        var next = await Receive(socket, token);
        var change = next?["payload"]?["data"]?["onDataChange"];
        change?["dataChangeType"]?.ToString().ShouldBe("BusinessOrder", next?.ToString());
        change?["eventId"]?.ToString().ShouldBe(custom.EventId);
    }

    [Theory]
    [InlineData("replaced", false)]
    [InlineData("replaced", true)]
    [InlineData("logout", true)]
    [InlineData("user-disabled", true)]
    [InlineData("tenant-disabled", true)]
    public async Task RevokedBearer_CannotStartOrContinueSubscription(string reason, bool subscribed)
    {
        var (tenant, id, bearer) = await CreateSession();
        var uow = ScopedService.GetRequiredService<IUnitOfWork>();
        using var current = ScopedService.GetRequiredService<ICurrentTenant>().Change(tenant);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        using var socket = await Connect(bearer, token);
        ((await Receive(socket, token))?["type"]?.ToString()).ShouldBe("connection_ack");
        if (subscribed)
        {
            await Subscribe(socket, token);
            var ready = await Receive(socket, token);
            (ready?["payload"]?["data"]?["onPrivateNotify"]?["__typename"]?.ToString())
                .ShouldBe("SubscriptionReadyClientNotify", ready?.ToString());
            await uow.ClientNotify(new DataChangeClientNotify(DataChangeType.User), token, id);
            var data = await Receive(socket, token);
            (data?["payload"]?["data"]?["onPrivateNotify"]?["dataChangeType"]?.ToString()).ShouldBe("User", data?.ToString());
        }

        switch (reason)
        {
            case "replaced":
                await Login(tenant, id);
                break;
            case "logout":
                using (var client = AnonymousClient)
                {
                    client.BaseAddress = new Uri("https://tests.api.geex.tech");
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                    var (response, _) = await client.PostGqlRequest("mutation { cancelAuthentication }");
                    response["data"]!["cancelAuthentication"]!.GetValue<bool>().ShouldBeTrue();
                }
                break;
            case "user-disabled":
                await uow.Request(new EditUserRequest { Id = id, Revision = uow.Query<Geex.Extensions.Identity.IUser>().Single(x => x.Id == id).Revision, IsEnable = false });
                await uow.SaveChanges();
                break;
            case "tenant-disabled":
                await uow.Request(new SetTenantAvailabilityRequest(tenant, false, TenantImpact.Read(uow, tenant).Version));
                await uow.SaveChanges();
                break;
        }

        if (subscribed)
            await uow.ClientNotify(new DataChangeClientNotify(DataChangeType.Role), token, id);
        else
            await Subscribe(socket, token);
        (await Receive(socket, token)).ShouldBeNull();
        socket.CloseStatus.ShouldBe((WebSocketCloseStatus)4401);
        using var retry = await Connect(bearer, token);
        (await Receive(retry, token)).ShouldBeNull();
        retry.CloseStatus.ShouldBe((WebSocketCloseStatus)4401);
    }

    private async Task<string> Login(string tenant, string id)
    {
        using var client = AnonymousClient;
        client.DefaultRequestHeaders.Add("__tenant", tenant);
        var (result, _) = await client.PostGqlRequest(
            "mutation($id: String!, $password: String!) { authenticate(request: { userIdentifier: $id, password: $password }) { token } }",
            new { id, password = Password });
        return result["data"]!["authenticate"]!["token"]!.GetValue<string>();
    }

    private async Task<WebSocket> Connect(string? bearer, CancellationToken token)
    {
        var socket = await Open(token);
        await Initialize(socket, bearer, token);
        return socket;
    }

    private Task<WebSocket> Open(CancellationToken token, string? bearer = null)
    {
        var client = factory.Server.CreateWebSocketClient();
        client.SubProtocols.Add("graphql-transport-ws");
        if (bearer != null) client.ConfigureRequest = request => request.Headers.Authorization = $"Bearer {bearer}";
        return client.ConnectAsync(new Uri("wss://tests.api.geex.tech/graphql"), token);
    }

    private static Task Initialize(WebSocket socket, string? bearer, CancellationToken token) =>
        Send(socket, new { type = "connection_init", payload = new { authorization = bearer == null ? null : $"Bearer {bearer}" } }, token);

    private static Task Subscribe(WebSocket socket, CancellationToken token) => Send(socket, new
    {
        id = "private", type = "subscribe", payload = new
        {
            query = "subscription { onPrivateNotify { __typename ... on DataChangeClientNotify { dataChangeType } } }"
        }
    }, token);

    private static Task Send(WebSocket socket, object message, CancellationToken token) =>
        socket.SendAsync(new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(message)), WebSocketMessageType.Text, true, token);

    private static async Task<JsonNode?> Receive(WebSocket socket, CancellationToken token)
    {
        var buffer = new ArraySegment<byte>(new byte[4096]);
        while (true)
        {
            var frame = await socket.ReceiveAsync(buffer, token);
            if (frame.MessageType == WebSocketMessageType.Close)
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, token);
                return null;
            }
            frame.EndOfMessage.ShouldBeTrue();
            var message = JsonNode.Parse(buffer.AsSpan(0, frame.Count))!;
            if (message["type"]?.ToString() != "ping") return message;
            await Send(socket, new { type = "pong" }, token);
        }
    }
}
