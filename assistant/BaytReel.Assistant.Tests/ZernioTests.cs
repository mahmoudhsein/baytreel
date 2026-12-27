using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Assistant.Leads;
using BaytReel.Assistant.WhatsApp;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BaytReel.Assistant.Tests;

/// <summary>WhatsApp through Zernio: one webhook for all agencies, found by the Zernio account id.</summary>
[Collection(AssistantCollection.Name)]
public sealed class ZernioTests(ApiFixture fixture)
{
    private const string Webhook = "/api/assistant/zernio/webhook";

    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private static string AccountId() => Guid.NewGuid().ToString("N")[..24];

    private static string AdminPath(TestAgency agency) => $"/api/admin/agencies/{agency.Id}/zernio";

    private async Task<ZernioStatus> ConnectAsync(TestAgency agency, string accountId)
    {
        var response = await (await _factory.AdminClientAsync()).PutAsJsonAsync(AdminPath(agency), new { zernioAccountId = accountId, phoneNumber = "+961 81 056 225" });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ZernioStatus>(JsonDefaults.Options))!;
    }

    private static string Payload(string accountId, string messageId, string from, string? text, string direction = "incoming", object[]? attachments = null, string platform = "whatsapp", string? profileName = null) =>
        JsonSerializer.Serialize(new
        {
            id = Guid.NewGuid().ToString(),
            @event = "message.received",
            message = new
            {
                id = messageId,
                conversationId = "conversation-1",
                platform,
                platformMessageId = "wamid." + messageId,
                direction,
                text,
                attachments = attachments ?? [],
                sender = new { id = from.TrimStart('+'), phoneNumber = from, name = profileName },
            },
            account = new { accountId, platform = "whatsapp" },
            timestamp = "2026-12-21T10:00:00Z",
        });

    private static string SignV1(string body) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(BaytReelApiFactory.ZernioWebhookSecret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    private static HttpRequestMessage Post(string body, string? signature)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Webhook) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (signature is not null)
        {
            request.Headers.Add("X-Zernio-Signature", signature);
        }

        return request;
    }

    private async Task<T> InScopeAsync<T>(Guid agencyId, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        return await action(scope.ServiceProvider);
    }

    /// <summary>Stores the payload like the webhook does and runs the inbound handler.</summary>
    private async Task ReceiveAsync(TestAgency agency, string body)
    {
        var key = StorageKeys.For(agency.Id, "assistant", "zernio", $"{Guid.NewGuid():N}.json");
        await InScopeAsync(agency.Id, async sp =>
        {
            await sp.GetRequiredService<IObjectStorage>().PutAsync(key, new MemoryStream(Encoding.UTF8.GetBytes(body)), "application/json", default);
            await sp.GetRequiredService<ZernioInboundHandler>().HandleAsync(new ZernioInbound(key), new JobContext(Guid.NewGuid(), ZernioInboundHandler.JobType, agency.Id, 1, 3), default);
            return 0;
        });
        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
    }

    private Task<List<Lead>> LeadsAsync(TestAgency agency) =>
        InScopeAsync(agency.Id, sp => sp.GetRequiredService<AssistantDbContext>().Leads.AsNoTracking().ToListAsync());

    [Fact]
    public async Task Connecting_SavesTheAccount_AndGivesOneWebhookAddress()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);

        var status = await ConnectAsync(agency, AccountId());

        Assert.True(status.Connected);
        Assert.Equal("+96181056225", status.PhoneNumber);
        Assert.EndsWith(Webhook, status.WebhookUrl);
        Assert.True(status.WebhookConfigured);
        var staff = await agency.Owner.GetFromJsonAsync<StaffWhatsAppStatus>("/api/assistant/whatsapp/status", JsonDefaults.Options);
        Assert.True(staff!.Connected);
    }

    [Fact]
    public async Task Connecting_NeedsAValidAccountId_AndOneAgencyPerAccount()
    {
        var one = await _factory.CreateAgencyAsync(Product.Assistant);
        var two = await _factory.CreateAgencyAsync(Product.Assistant);
        var admin = await _factory.AdminClientAsync();
        var taken = AccountId();
        await ConnectAsync(one, taken);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(AdminPath(two), new { zernioAccountId = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(AdminPath(two), new { zernioAccountId = "bad id!" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync(AdminPath(two), new { zernioAccountId = taken })).StatusCode);
    }

    [Fact]
    public async Task TheWebhook_RefusesABadSignature_AndAcceptsV1AndV2Signatures()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);
        var anonymous = _factory.CreateClient();
        var body = Payload(accountId, "m1", "+96103555111", "hello");

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(Post(body, "00"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(Post(body, null))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.SendAsync(Post(body, SignV1(body)))).StatusCode);

        var v2 = Post(body, null);
        const string id = "msg_1";
        const string timestamp = "1766300000";
        var signature = Convert.ToBase64String(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(BaytReelApiFactory.ZernioWebhookSecret), Encoding.UTF8.GetBytes($"{id}.{timestamp}.{body}")));
        v2.Headers.Add("webhook-id", id);
        v2.Headers.Add("webhook-timestamp", timestamp);
        v2.Headers.Add("webhook-signature", $"v1,{signature}");
        Assert.Equal(HttpStatusCode.OK, (await anonymous.SendAsync(v2)).StatusCode);
    }

    [Fact]
    public async Task TheWebhook_AnswersAnUnknownAccount404_AndOtherEventsOk()
    {
        var anonymous = _factory.CreateClient();
        var unknown = Payload(AccountId(), "m2", "+96103555111", "hello");
        var test = JsonSerializer.Serialize(new { id = "x", @event = "webhook.test", message = "This is a test webhook from Zernio" });

        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.SendAsync(Post(unknown, SignV1(unknown)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.SendAsync(Post(test, SignV1(test)))).StatusCode);
    }

    [Fact]
    public async Task ADisconnectedAgency_StopsAnsweringTheWebhook()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);
        (await (await _factory.AdminClientAsync()).DeleteAsync(AdminPath(agency))).EnsureSuccessStatusCode();
        var body = Payload(accountId, "m3", "+96103555111", "hello");

        Assert.Equal(HttpStatusCode.NotFound, (await _factory.CreateClient().SendAsync(Post(body, SignV1(body)))).StatusCode);
    }

    [Fact]
    public async Task AMessage_RoutesToItsOwnAgency_AndBecomesALead_StoredOnce()
    {
        var one = await _factory.CreateAgencyAsync(Product.Assistant);
        var two = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountOne = AccountId();
        await ConnectAsync(one, accountOne);
        await ConnectAsync(two, AccountId());
        var body = Payload(accountOne, "m4", "+96103555222", "3ayez shi2a bel Achrafieh");

        await ReceiveAsync(one, body);
        await ReceiveAsync(one, body);

        var leads = await LeadsAsync(one);
        var lead = Assert.Single(leads);
        Assert.Equal((LeadChannel.Whatsapp, "+9613555222"), (lead.Channel, lead.Phone));
        Assert.Empty(await LeadsAsync(two));
        var status = await (await _factory.AdminClientAsync()).GetFromJsonAsync<ZernioStatus>(AdminPath(one), JsonDefaults.Options);
        Assert.NotNull(status!.LastInboundAt);
    }

    [Fact]
    public async Task AMessage_TheBusinessSent_OrFromAnotherPlatform_OrForAnotherAccount_IsIgnored()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);

        await ReceiveAsync(agency, Payload(accountId, "m5", "+96103555333", "hi", direction: "outgoing"));
        await ReceiveAsync(agency, Payload(accountId, "m6", "+96103555333", "hi", platform: "instagram"));
        await ReceiveAsync(agency, Payload(AccountId(), "m7", "+96103555333", "hi"));

        Assert.Empty(await LeadsAsync(agency));
    }

    [Fact]
    public async Task AVoiceNote_IsReadFromTheAttachment_AndAPicture_IsHandedOff()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);
        using var doc = JsonDocument.Parse(Payload(accountId, "m8", "+96103555444", null, attachments:
            [new { type = "audio", url = "https://api.zernio.com/v1/whatsapp/media/abc", payload = new { voice = true } }]));
        var parsed = ZernioPayload.Parse(doc.RootElement);

        Assert.Equal(("audio", "https://api.zernio.com/v1/whatsapp/media/abc"), (parsed!.Message!.Type, parsed.Message.AudioRef));
        using var picture = JsonDocument.Parse(Payload(accountId, "m9", "+96103555444", "look", attachments: [new { type = "image", url = "https://api.zernio.com/x" }]));
        var image = ZernioPayload.Parse(picture.RootElement)!.Message!;
        Assert.Equal(("image", null), (image.Type, image.Text));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task VoiceNote_DownloadsThroughV1AndContinuesAsText(bool v2, bool payloadHasId)
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);
        const string words = "بدي شقة للبيع ببيروت تلات غرف نوم";
        var stub = new ZernioStub(audio: "OggS-voice-note"u8.ToArray());
        var attachment = new
        {
            type = "audio",
            url = "https://api.example.test/v1/whatsapp/media/123456",
            payload = new { id = payloadHasId ? "123456" : null, mime_type = "audio/ogg", voice = true },
        };
        var body = v2 ? JsonSerializer.Serialize(new
        {
            type = "message.received",
            data = new { @object = new { id = "wamid.voice1", accountId, conversationId = "c1",
                platform = "whatsapp", direction = "incoming", senderId = "96103555444",
                attachments = new[] { attachment } } },
        }) : Payload(accountId, "voice1", "+96103555444", null, attachments: [attachment]);
        var key = StorageKeys.For(agency.Id, "assistant", "zernio", $"{Guid.NewGuid():N}.json");
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<AssistantDbContext>();
            var storage = sp.GetRequiredService<IObjectStorage>();
            var channel = new ZernioChannel(db, stub,
                Options.Create(new ZernioOptions { ApiKey = "sk_test_key", ApiBaseUrl = "https://api.example.test/v2", ConnectBaseUrl = "https://api.example.test/v1" }), _factory.Time);
            var speech = new FakeSpeechTranscriber { Transcript = words };
            var shared = ActivatorUtilities.CreateInstance<WhatsAppInboundHandler>(sp, channel, speech);
            await storage.PutAsync(key, new MemoryStream(Encoding.UTF8.GetBytes(body)), "application/json", default);
            await new ZernioInboundHandler(db, storage, shared).HandleAsync(new ZernioInbound(key),
                new JobContext(Guid.NewGuid(), ZernioInboundHandler.JobType, agency.Id, 1, 3), default);
            var message = await db.LeadMessages.SingleAsync(m => m.ExternalId == "wamid.voice1");
            Assert.Equal(words, message.Text);
            Assert.True(message.Transcribed);
            var lead = await db.Leads.SingleAsync();
            Assert.False(lead.HandedOff);
            Assert.Equal(LeadSearchState.Searching, lead.SearchState);
            var core = sp.GetRequiredService<CoreDbContext>();
            Assert.True(await core.Jobs.AnyAsync(j => j.IdempotencyKey == $"assistant-find:{message.Id:N}:wa"));
            return 0;
        });
        var request = Assert.Single(stub.Requests);
        Assert.Equal($"https://api.example.test/v1/whatsapp/media/123456?accountId={accountId}", request.Url);
        Assert.Equal("Bearer sk_test_key", request.Authorization);
    }

    [Theory]
    [InlineData("voice_note")]
    [InlineData("voice")]
    [InlineData("audio")]
    public void VoiceAttachment_WithMediaIdentifierAndNoUrl_IsStillReadable(string type)
    {
        using var doc = JsonDocument.Parse(Payload("account1", "m1", "+96103555444", null,
            attachments: [new { type, payload = new { id = "123456", mime_type = "audio/ogg" } }]));
        var message = ZernioPayload.Parse(doc.RootElement)!.Message!;
        Assert.Equal("audio", message.Type);
        Assert.Equal("123456", message.AudioRef);
    }

    [Fact]
    public async Task ASenderWithoutAPhoneNumber_IsNotALead()
    {
        using var doc = JsonDocument.Parse("""
            {"event":"message.received","account":{"accountId":"a1"},"message":{"id":"1","platform":"whatsapp","text":"hi","sender":{"id":"US.13491208655302741918"}}}
            """);

        Assert.Null(ZernioPayload.Parse(doc.RootElement)!.Message);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ProfileName_IsReadFromBothZernioWebhookFormats_AndBackfillsAnExistingLead()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);
        await ReceiveAsync(agency, Payload(accountId, "name1", "+96103555717", "hello"));
        Assert.Null(Assert.Single(await LeadsAsync(agency)).Name);
        await ReceiveAsync(agency, Payload(accountId, "name2", "+96103555717", "hello", profileName: "Mahmoud Hussein"));
        Assert.Equal("Mahmoud Hussein", Assert.Single(await LeadsAsync(agency)).Name);

        var v2 = JsonSerializer.Serialize(new
        {
            type = "message.received",
            apiVersion = 2,
            data = new
            {
                @object = new { id = "wamid.name3", accountId, conversationId = "c1", platform = "whatsapp", direction = "incoming",
                    message = "hi", senderId = "96103555718", senderPhoneNumber = "+96103555718", senderName = "Sara Ali" },
                conversation = new { id = "c1" },
            },
        });
        using var doc = JsonDocument.Parse(v2);
        Assert.Equal("Sara Ali", ZernioPayload.Parse(doc.RootElement)!.Message!.ProfileName);
        await ReceiveAsync(agency, v2);
        Assert.Contains(await LeadsAsync(agency), l => l.Name == "Sara Ali" && l.Phone == "+9613555718");
    }

    [Fact]
    public async Task Typing_UsesTheV2ConversationEndpoint_WithoutSendingAChatMessage()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await ConnectAsync(agency, AccountId());
        var stub = new ZernioStub(answer: """{"sent":true}""");
        await InScopeAsync(agency.Id, async sp =>
        {
            var channel = new ZernioChannel(sp.GetRequiredService<AssistantDbContext>(), stub,
                Options.Create(new ZernioOptions { ApiKey = "sk_test_key", ApiBaseUrl = "https://api.example.test/v2" }), _factory.Time);
            await channel.SendTypingAsync("wamid.in", "conversation-1", default);
            await channel.SendTypingAsync("wamid.in", null, default);
            return 0;
        });
        var request = Assert.Single(stub.Requests);
        Assert.Equal("https://api.example.test/v2/conversations/conversation-1/typing-indicators", request.Url);
        Assert.Equal("Bearer sk_test_key", request.Authorization);
        Assert.Empty(request.Body);
    }

    [Fact]
    public async Task Typing_FallsBackToTheLegacyInbox_WhenV2RouteIsUnavailable()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);
        var stub = new ZernioStub(HttpStatusCode.NotFound);
        await InScopeAsync(agency.Id, async sp =>
        {
            var channel = new ZernioChannel(sp.GetRequiredService<AssistantDbContext>(), stub,
                Options.Create(new ZernioOptions { ApiKey = "sk_test_key", ApiBaseUrl = "https://api.example.test/v2", ConnectBaseUrl = "https://api.example.test/v1" }), _factory.Time);
            await Assert.ThrowsAsync<ChannelSendException>(() => channel.SendTypingAsync("wamid.in", "conversation-1", default));
            return 0;
        });
        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal("https://api.example.test/v1/inbox/conversations/conversation-1/typing", stub.Requests[1].Url);
        using var body = JsonDocument.Parse(stub.Requests[1].Body);
        Assert.Equal(accountId, body.RootElement.GetProperty("accountId").GetString());
    }

    [Fact]
    public async Task Sending_GoesThroughZernio_WithTheKeyFromConfiguration()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);
        var stub = new ZernioStub();

        await InScopeAsync(agency.Id, async sp =>
        {
            var channel = new ZernioChannel(
                sp.GetRequiredService<AssistantDbContext>(), stub, Options.Create(new ZernioOptions { ApiKey = "sk_test_key", ApiBaseUrl = "https://api.example.test/v2" }), _factory.Time);
            var id = await channel.SendTextAsync("+96181056225", "hello", default);
            Assert.Equal("m-1", id);
            await channel.SendTemplateAsync("+96181056225", "agent_lead_alert", "en", ["a", "b"], default);
            return 0;
        });

        Assert.Equal(2, stub.Requests.Count);
        var afterSend = await (await _factory.AdminClientAsync()).GetFromJsonAsync<ZernioStatus>(AdminPath(agency), JsonDefaults.Options);
        Assert.Equal("sent", afterSend!.LastSendResult);
        Assert.NotNull(afterSend.LastSendAt);
        var (text, template) = (stub.Requests[0], stub.Requests[1]);
        Assert.Equal("https://api.example.test/v2/messages", text.Url);
        Assert.Equal("Bearer sk_test_key", text.Authorization);
        Assert.False(string.IsNullOrEmpty(text.IdempotencyKey));
        using var textJson = JsonDocument.Parse(text.Body);
        Assert.Equal(accountId, textJson.RootElement.GetProperty("accountId").GetString());
        Assert.Equal("96181056225", textJson.RootElement.GetProperty("to").GetString());
        Assert.Equal("hello", textJson.RootElement.GetProperty("message").GetString());
        using var templateJson = JsonDocument.Parse(template.Body);
        var element = templateJson.RootElement.GetProperty("template").GetProperty("elements")[0];
        Assert.Equal("agent_lead_alert", element.GetProperty("name").GetString());
        Assert.Equal("b", element.GetProperty("components")[0].GetProperty("parameters")[1].GetProperty("text").GetString());
    }

    [Fact]
    public async Task SendingCarousel_UsesNativeInteractivePayloadAndStableIdempotencyKey()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await ConnectAsync(agency, AccountId());
        var stub = new ZernioStub();
        await InScopeAsync(agency.Id, async sp =>
        {
            var channel = new ZernioChannel(sp.GetRequiredService<AssistantDbContext>(), stub,
                Options.Create(new ZernioOptions { ApiKey = "sk_test_key", ApiBaseUrl = "https://api.example.test/v2" }), _factory.Time);
            await channel.SendCarouselAsync("+96181056225", "Hayde el khiyarat:", [
                new("https://cdn.test/1.jpg", "She2a lal be3", "Shuf l 3a2ar", "https://agency.test/1"),
                new("https://cdn.test/2.jpg", "She2a lal be3", "Shuf l 3a2ar", "https://agency.test/2"),
            ], "carousel-test-key", default);
            return 0;
        });
        var request = Assert.Single(stub.Requests);
        Assert.Equal("carousel-test-key", request.IdempotencyKey);
        using var json = JsonDocument.Parse(request.Body);
        var interactive = json.RootElement.GetProperty("interactive");
        Assert.Equal("carousel", interactive.GetProperty("type").GetString());
        Assert.Equal("Hayde el khiyarat:", interactive.GetProperty("body").GetProperty("text").GetString());
        var cards = interactive.GetProperty("action").GetProperty("cards");
        Assert.Equal(2, cards.GetArrayLength());
        Assert.Equal(0, cards[0].GetProperty("card_index").GetInt32());
        Assert.Equal(1, cards[1].GetProperty("card_index").GetInt32());
        Assert.Equal("https://agency.test/2", cards[1].GetProperty("action").GetProperty("parameters").GetProperty("url").GetString());
        Assert.Equal("https://cdn.test/1.jpg", cards[0].GetProperty("header").GetProperty("image").GetProperty("link").GetString());
    }

    [Fact]
    public void CarouselQuickReplyPayload_UsesTwoUniqueActionsAndReadsZernioCallback()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var cards = new[] { first, second }.Select(id => new CarouselCard("https://cdn.test/photo.jpg", "Apartment", "View listing", "https://agency.test/1",
            [new(CarouselActions.Id(id, false), "View details"), new(CarouselActions.Id(id, true), "Request visit")])).ToArray();
        using var payload = JsonDocument.Parse(JsonSerializer.Serialize(CarouselPayload.Build("Listings", cards)));
        var buttons = payload.RootElement.GetProperty("action").GetProperty("cards")[1].GetProperty("action").GetProperty("buttons");
        Assert.Equal(2, buttons.GetArrayLength());
        Assert.Equal("quick_reply", buttons[1].GetProperty("type").GetString());
        var id = buttons[1].GetProperty("quick_reply").GetProperty("id").GetString();
        Assert.Equal(CarouselActions.Id(second, true), id);
        Assert.Equal(20, id!.Length);

        var inbound = JsonSerializer.Serialize(new
        {
            @event = "message.received", account = new { accountId = "a1" },
            message = new { id = "m1", platform = "whatsapp", direction = "incoming", conversationId = "c1", sender = new { id = "96181056225" } },
            metadata = new { interactiveType = "button_reply", interactiveId = id },
        });
        using var doc = JsonDocument.Parse(inbound);
        var parsed = ZernioPayload.Parse(doc.RootElement)!.Message!;
        Assert.Equal("text", parsed.Type);
        Assert.Equal(id, parsed.CardActionId);
        Assert.Equal("c1", parsed.ProviderConversationId);
        Assert.Equal("Request visit", parsed.Text);
    }

    [Theory]
    [InlineData("HJ142607", ReplyLocale.Arabizi, true, "Bde ziyara HJ142607")]
    [InlineData("HJ142607", ReplyLocale.Arabizi, false, "Details HJ142607")]
    [InlineData("HJ142607", ReplyLocale.English, true, "Visit HJ142607")]
    [InlineData("HJ142607", ReplyLocale.Arabic, true, "طلب زيارة HJ142607")]
    public void CarouselButtons_KeepThePropertyReferenceInTheVisibleLabel(string reference, ReplyLocale locale, bool visit, string expected)
    {
        var title = CarouselActions.Title(Guid.NewGuid(), reference, locale, visit);
        Assert.Equal(expected, title);
        Assert.True(title.Length <= 20);
        Assert.True(CarouselActions.TryParseTitle(title, out var isVisit));
        Assert.Equal(visit, isVisit);
        Assert.False(CarouselActions.TryParseTitle(CarouselActions.Label(locale, visit), out _));
    }

    [Fact]
    public void CarouselButtons_UseShortCardCodesWhenReferenceCannotFit()
    {
        var first = CarouselActions.Title(Guid.Parse("a1234567-1234-1234-1234-000012345678"), null, ReplyLocale.Arabizi, true);
        var second = CarouselActions.Title(Guid.Parse("a1234567-1234-1234-1234-000087654321"), "LONG-REFERENCE-123456789012", ReplyLocale.Arabizi, true);
        Assert.NotEqual(first, second);
        Assert.True(first.Length <= 20 && second.Length <= 20);
        Assert.True(CarouselActions.TryParseTitle(first, out var visit) && visit);
        Assert.True(CarouselActions.TryParseTitle(second, out visit) && visit);
        Assert.False(CarouselActions.TryParseTitle("Visit tomorrow", out _));
    }

    [Fact]
    public async Task CarouselWithConversation_UsesV1InboxAndReadsWrappedMessageId()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);
        var stub = new ZernioStub(answer: """{"success":true,"data":{"messageId":"wamid.carousel"}}""");
        await InScopeAsync(agency.Id, async sp =>
        {
            var channel = new ZernioChannel(sp.GetRequiredService<AssistantDbContext>(), stub,
                Options.Create(new ZernioOptions { ApiKey = "sk_test_key", ApiBaseUrl = "https://api.example.test/v2", ConnectBaseUrl = "https://api.example.test/v1" }), _factory.Time);
            var id = await channel.SendCarouselInConversationAsync("+96181056225", "Hayde el khiyarat:", [
                new("https://cdn.test/1.jpg", "She2a lal be3", "Shuf l 3a2ar", "https://agency.test/1"),
                new("https://cdn.test/2.jpg", "She2a lal be3", "Shuf l 3a2ar", "https://agency.test/2"),
            ], "carousel-test-key", "conversation-1", default);
            Assert.Equal("wamid.carousel", id);
            return 0;
        });
        var request = Assert.Single(stub.Requests);
        Assert.Equal("https://api.example.test/v1/inbox/conversations/conversation-1/messages", request.Url);
        Assert.Equal("carousel-test-key", request.IdempotencyKey);
        using var json = JsonDocument.Parse(request.Body);
        Assert.Equal(accountId, json.RootElement.GetProperty("accountId").GetString());
        Assert.False(json.RootElement.TryGetProperty("to", out _));
        var interactive = json.RootElement.GetProperty("interactive");
        Assert.Equal("carousel", interactive.GetProperty("type").GetString());
        Assert.Equal(2, interactive.GetProperty("action").GetProperty("cards").GetArrayLength());
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "rejected")]
    [InlineData(HttpStatusCode.BadGateway, "carousel_delivery_unknown")]
    public async Task InboxCarousel_DistinguishesRejectionFromUnknownDelivery(HttpStatusCode status, string expectedCode)
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await ConnectAsync(agency, AccountId());
        var stub = new ZernioStub(status, """{"platformError":{"code":131056},"error":"not logged"}""");
        await InScopeAsync(agency.Id, async sp =>
        {
            var channel = new ZernioChannel(sp.GetRequiredService<AssistantDbContext>(), stub,
                Options.Create(new ZernioOptions { ApiKey = "sk_test_key", ConnectBaseUrl = "https://api.example.test/v1" }), _factory.Time);
            var error = await Assert.ThrowsAsync<ChannelSendException>(() => channel.SendCarouselInConversationAsync("+96181056225", "Listings:", [
                new("https://cdn.test/1.jpg", "Apartment", "View", "https://agency.test/1"),
                new("https://cdn.test/2.jpg", "Apartment", "View", "https://agency.test/2"),
            ], "carousel-test-key", "conversation-1", default));
            Assert.Equal(expectedCode, error.Code);
            Assert.False(error.Transient);
            return 0;
        });
        var afterSend = await (await _factory.AdminClientAsync()).GetFromJsonAsync<ZernioStatus>(AdminPath(agency), JsonDefaults.Options);
        Assert.Equal($"failed:{(int)status}:131056", afterSend!.LastSendResult);
    }

    [Fact]
    public async Task Sending_Failures_AreTransientOnlyWhenWorthRetrying()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await ConnectAsync(agency, AccountId());

        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<AssistantDbContext>();
            var options = Options.Create(new ZernioOptions { ApiKey = "sk_test_key" });
            var limited = await Assert.ThrowsAsync<ChannelSendException>(() =>
                new ZernioChannel(db, new ZernioStub(HttpStatusCode.TooManyRequests), options, _factory.Time).SendTextAsync("+96181056225", "x", default));
            var closed = await Assert.ThrowsAsync<ChannelSendException>(() =>
                new ZernioChannel(db, new ZernioStub(HttpStatusCode.BadRequest), options, _factory.Time).SendTextAsync("+96181056225", "x", default));
            var unconfigured = await Assert.ThrowsAsync<ChannelSendException>(() =>
                new ZernioChannel(db, new ZernioStub(), Options.Create(new ZernioOptions()), _factory.Time).SendTextAsync("+96181056225", "x", default));
            Assert.True(limited.Transient);
            Assert.StartsWith("failed:400:", (await db.ZernioAccounts.AsNoTracking().SingleAsync()).LastSendResult);
            Assert.False(closed.Transient);
            Assert.Equal("not_connected", unconfigured.Code);
            return 0;
        });
    }

    [Fact]
    public async Task MediaFromAnotherHost_NeverGetsTheKey()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await ConnectAsync(agency, AccountId());
        var stub = new ZernioStub(audio: "OggS-test"u8.ToArray());

        await InScopeAsync(agency.Id, async sp =>
        {
            var channel = new ZernioChannel(
                sp.GetRequiredService<AssistantDbContext>(), stub, Options.Create(new ZernioOptions { ApiKey = "sk_test_key", ApiBaseUrl = "https://api.example.test/v2", ConnectBaseUrl = "https://api.example.test/v1" }), _factory.Time);
            Assert.Null(await channel.DownloadMediaAsync("https://evil.example/steal", 1000, default));
            Assert.Null(await channel.DownloadMediaAsync("https://api.example.test/v1/accounts", 1000, default));
            Assert.Null(await channel.DownloadMediaAsync("../accounts", 1000, default));
            Assert.Empty(stub.Requests);
            var media = await channel.DownloadMediaAsync("https://api.example.test/v1/whatsapp/media/abc?accountId=wrong-account", 1000, default);
            Assert.NotNull(media);
            Assert.Equal("audio/ogg", media.ContentType);
            Assert.Equal("OggS-test"u8.ToArray(), media.Bytes);
            return 0;
        });
        Assert.Equal("Bearer sk_test_key", stub.Requests.Single().Authorization);
        Assert.DoesNotContain("wrong-account", stub.Requests.Single().Url);
        Assert.Matches(@"^https://api\.example\.test/v1/whatsapp/media/abc\?accountId=[a-f0-9]{24}$", stub.Requests.Single().Url);
    }

    [Fact]
    public async Task TheConnectLink_NeedsTheServerConfiguration_AndAWebAddress()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var admin = await _factory.AdminClientAsync();

        // The test server has a webhook secret and web address but no API key.
        var unconfigured = await admin.PostAsJsonAsync($"{AdminPath(agency)}/connect-link", new { redirectUrl = "https://app.example.test/admin" });

        Assert.Equal(HttpStatusCode.Conflict, unconfigured.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.PostAsJsonAsync($"{AdminPath(agency)}/connect-link", new { redirectUrl = "https://app.example.test/admin" })).StatusCode);
    }

    [Fact]
    public async Task AgencyStaff_CannotReadOrChangeTheZernioConnection_AndAnotherAgencyCannotSeeIt()
    {
        var one = await _factory.CreateAgencyAsync(Product.Assistant);
        var two = await _factory.CreateAgencyAsync(Product.Assistant);
        await ConnectAsync(one, AccountId());

        Assert.Equal(HttpStatusCode.NotFound, (await one.Owner.GetAsync(AdminPath(one))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await one.Owner.PutAsJsonAsync(AdminPath(one), new { zernioAccountId = AccountId() })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await one.Owner.DeleteAsync(AdminPath(one))).StatusCode);
        var seenByTwo = await (await _factory.AdminClientAsync()).GetFromJsonAsync<ZernioStatus>(AdminPath(two), JsonDefaults.Options);
        Assert.False(seenByTwo!.Connected);
    }

    [Fact]
    public async Task TheProviderChannel_UsesZernio_WhenTheAgencyHasAZernioAccount()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await ConnectAsync(agency, AccountId());

        await InScopeAsync(agency.Id, sp =>
        {
            Assert.IsType<ProviderChannel>(sp.GetRequiredService<IMessagingChannel>());
            return Task.FromResult(0);
        });
    }

    [Fact]
    public async Task TheAgency_CanSeeItsOwnStatus_AndNeverTheAccountId()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        var before = await agency.Owner.GetFromJsonAsync<StaffZernioStatus>("/api/assistant/zernio/status", JsonDefaults.Options);
        Assert.False(before!.Connected);

        await ConnectAsync(agency, accountId);
        var raw = await agency.Owner.GetStringAsync("/api/assistant/zernio/status");

        Assert.DoesNotContain(accountId, raw);
        Assert.Contains("\"connected\":true", raw);
        Assert.Contains("+96181056225", raw);
    }

    [Fact]
    public async Task TheAgencyConnectLink_NeedsTheServerConfiguration_AndAWebAddress()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);

        // The test server has no Zernio API key, so the link cannot be made.
        var response = await agency.Owner.PostAsJsonAsync("/api/assistant/zernio/connect-link", new { redirectUrl = "https://app.example.test/assistant/settings" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task TheAgency_SavesTheAccountZernioReturned_OnlyWithATokenItWasGiven()
    {
        var one = await _factory.CreateAgencyAsync(Product.Assistant);
        var two = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        var state = await StateForAsync(one, 60);

        // No token, a token that is not ours, and another agency's token are all refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await one.Owner.PostAsJsonAsync("/api/assistant/zernio/connect", new { zernioAccountId = accountId })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await one.Owner.PostAsJsonAsync("/api/assistant/zernio/connect", new { state = "nope", zernioAccountId = accountId })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await two.Owner.PostAsJsonAsync("/api/assistant/zernio/connect", new { state, zernioAccountId = accountId })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await one.Owner.PostAsJsonAsync("/api/assistant/zernio/connect", new { state = await StateForAsync(one, -1), zernioAccountId = accountId })).StatusCode);

        var ok = await one.Owner.PostAsJsonAsync("/api/assistant/zernio/connect", new { state, zernioAccountId = accountId, phoneNumber = "+961 81 056 225" });

        Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());
        var staff = await one.Owner.GetFromJsonAsync<StaffZernioStatus>("/api/assistant/zernio/status", JsonDefaults.Options);
        Assert.Equal((true, "+96181056225"), (staff!.Connected, staff.PhoneNumber));
        var admin = await (await _factory.AdminClientAsync()).GetFromJsonAsync<ZernioStatus>(AdminPath(one), JsonDefaults.Options);
        Assert.Equal(accountId, admin!.ZernioAccountId);
        // The webhook now finds the agency by that account.
        var body = Payload(accountId, "m20", "+96103555999", "hello");
        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClient().SendAsync(Post(body, SignV1(body)))).StatusCode);
    }

    [Fact]
    public async Task TheAgency_CannotTakeAnAccountAnotherAgencyHas()
    {
        var one = await _factory.CreateAgencyAsync(Product.Assistant);
        var two = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(one, accountId);

        var response = await two.Owner.PostAsJsonAsync("/api/assistant/zernio/connect", new { state = await StateForAsync(two, 60), zernioAccountId = accountId });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task TheAgency_CanDisconnect_AndTheWebhookStops()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);

        (await agency.Owner.DeleteAsync("/api/assistant/zernio")).EnsureSuccessStatusCode();

        var staff = await agency.Owner.GetFromJsonAsync<StaffZernioStatus>("/api/assistant/zernio/status", JsonDefaults.Options);
        Assert.False(staff!.Connected);
        var body = Payload(accountId, "m21", "+96103555999", "hello");
        Assert.Equal(HttpStatusCode.NotFound, (await _factory.CreateClient().SendAsync(Post(body, SignV1(body)))).StatusCode);
    }

    [Fact]
    public async Task TheAgencyZernioEndpoints_AnswerAnAgencyWithoutAssistant404()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);

        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.GetAsync("/api/assistant/zernio/status")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.DeleteAsync("/api/assistant/zernio")).StatusCode);
    }

    /// <summary>The sealed token the connect link would carry, made like the server makes it.</summary>
    private Task<string> StateForAsync(TestAgency agency, int minutes) =>
        InScopeAsync(agency.Id, sp =>
        {
            var expires = _factory.Time.GetUtcNow().AddMinutes(minutes).ToUnixTimeSeconds();
            return Task.FromResult(sp.GetRequiredService<BaytReel.Core.Security.SecretProtector>().Protect($"{agency.Id:N}|{expires}"));
        });

    [Fact]
    public async Task AV2Payload_WithTypeAndDataObject_IsRoutedAndRead()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);
        var v1 = JsonDocument.Parse(Payload(accountId, "m30", "+96103555777", "hello from v2")).RootElement;
        var v2 = JsonSerializer.Serialize(new { id = "evt_1", type = "message.received", apiVersion = 2, createdAt = "2026-12-21T10:00:00Z", data = new { @object = v1 } });
        // v2 signing: a whsec_ secret keys the HMAC with its decoded bytes.
        var secret = "whsec_" + Convert.ToBase64String(Encoding.UTF8.GetBytes("raw-key-bytes-for-v2"));
        const string id = "msg_v2";
        const string timestamp = "1766300001";
        var signature = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes("raw-key-bytes-for-v2"), Encoding.UTF8.GetBytes($"{id}.{timestamp}.{v2}")));
        var headers = new Microsoft.AspNetCore.Http.HeaderDictionary
        {
            ["webhook-id"] = id,
            ["webhook-timestamp"] = timestamp,
            ["webhook-signature"] = $"v1,{signature}",
        };

        Assert.True(ZernioEndpoints.ValidSignature(headers, Encoding.UTF8.GetBytes(v2), secret));
        Assert.False(ZernioEndpoints.ValidSignature(headers, Encoding.UTF8.GetBytes(v2), "whsec_" + Convert.ToBase64String("other"u8.ToArray())));
        using var doc = JsonDocument.Parse(v2);
        Assert.Equal(ZernioPayload.MessageReceived, ZernioPayload.EventOf(doc.RootElement));
        Assert.Equal("conversation-1", ZernioPayload.Parse(doc.RootElement)!.Message!.ProviderConversationId);
        Assert.Equal("conversation-1", ZernioPayload.Parse(v1)!.Message!.ProviderConversationId);
        await ReceiveAsync(agency, v2);
        var lead = Assert.Single(await LeadsAsync(agency));
        Assert.Equal("+9613555777", lead.Phone);
    }

    [Fact]
    public async Task TheAdminSeesWhatBecameOfTheLastCall()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);
        var admin = await _factory.AdminClientAsync();
        var anonymous = _factory.CreateClient();

        var other = JsonSerializer.Serialize(new { id = "e", @event = "message.delivered", account = new { accountId } });
        Assert.Equal(HttpStatusCode.OK, (await anonymous.SendAsync(Post(other, SignV1(other)))).StatusCode);
        Assert.Equal("ignored_event", (await admin.GetFromJsonAsync<ZernioStatus>(AdminPath(agency), JsonDefaults.Options))!.LastWebhookResult);

        var echo = Payload(accountId, "m40", "+96103555123", "hi", direction: "outgoing");
        Assert.Equal(HttpStatusCode.OK, (await anonymous.SendAsync(Post(echo, SignV1(echo)))).StatusCode);
        Assert.Equal("ignored_from_business", (await admin.GetFromJsonAsync<ZernioStatus>(AdminPath(agency), JsonDefaults.Options))!.LastWebhookResult);

        var real = Payload(accountId, "m41", "+96103555123", "hello");
        Assert.Equal(HttpStatusCode.OK, (await anonymous.SendAsync(Post(real, SignV1(real)))).StatusCode);
        Assert.Equal("accepted", (await admin.GetFromJsonAsync<ZernioStatus>(AdminPath(agency), JsonDefaults.Options))!.LastWebhookResult);

        await ReceiveAsync(agency, real);
        Assert.Equal("stored", (await admin.GetFromJsonAsync<ZernioStatus>(AdminPath(agency), JsonDefaults.Options))!.LastWebhookResult);
        await ReceiveAsync(agency, real);
        Assert.Equal("duplicate", (await admin.GetFromJsonAsync<ZernioStatus>(AdminPath(agency), JsonDefaults.Options))!.LastWebhookResult);
    }

    [Fact]
    public async Task TheAdminSeesWhyASendFailed_WithZernioErrorCode_AndTheNewestLead()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);
        await ReceiveAsync(agency, Payload(accountId, "m50", "+96103555888", "apartment for sale in Achrafieh"));

        await InScopeAsync(agency.Id, async sp =>
        {
            var channel = new ZernioChannel(
                sp.GetRequiredService<AssistantDbContext>(),
                new ZernioStub(HttpStatusCode.BadRequest, """{"error":{"code":"template_required","message":"to +96103555888 needs a template"}}"""),
                Options.Create(new ZernioOptions { ApiKey = "sk_test_key" }),
                _factory.Time);
            await Assert.ThrowsAsync<ChannelSendException>(() => channel.SendTextAsync("+96103555888", "x", default));
            return 0;
        });

        var raw = await (await _factory.AdminClientAsync()).GetStringAsync(AdminPath(agency));
        Assert.Contains("failed:400:template_required", raw);
        Assert.DoesNotContain("96103555888", raw);
        var status = await (await _factory.AdminClientAsync()).GetFromJsonAsync<ZernioStatus>(AdminPath(agency), JsonDefaults.Options);
        Assert.Equal("searching", status!.LastLead!.SearchState);
        Assert.Equal("none", status.LastLead.Reply);
        Assert.Equal("pending", status.LastLead.Why);
    }

    [Fact]
    public async Task AMessage_WhoseWordsAreInAnotherField_IsStillRead_AndAnUnreadableOneShowsItsShape()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var accountId = AccountId();
        await ConnectAsync(agency, accountId);
        using var other = JsonDocument.Parse("""
            {"event":"message.received","account":{"accountId":"a1"},"message":{"id":"1","platform":"whatsapp","sender":{"id":"96103555001"},"body":"apartment in Achrafieh"}}
            """);
        Assert.Equal("text", ZernioPayload.Parse(other.RootElement)!.Message!.Type);
        Assert.Equal("apartment in Achrafieh", ZernioPayload.Parse(other.RootElement)!.Message!.Text);

        var unreadable = JsonSerializer.Serialize(new
        {
            @event = "message.received",
            account = new { accountId },
            message = new { id = "m60", platform = "whatsapp", direction = "incoming", content = new { kind = "x" }, sender = new { id = "96103555002", phoneNumber = "+96103555002" } },
        });
        await ReceiveAsync(agency, unreadable);

        var status = await (await _factory.AdminClientAsync()).GetFromJsonAsync<ZernioStatus>(AdminPath(agency), JsonDefaults.Options);
        Assert.Equal("stored_unsupported", status!.LastWebhookResult);
        Assert.Contains("content:object", status.LastPayloadShape);
        Assert.DoesNotContain("96103555002", status.LastPayloadShape);
    }

    private sealed class ZernioStub(HttpStatusCode status = HttpStatusCode.OK, string? answer = null, byte[]? audio = null) : HttpMessageHandler, IHttpClientFactory
    {
        public List<(string Url, string? Authorization, string? IdempotencyKey, string Body)> Requests { get; } = [];

        public HttpClient CreateClient(string name) => new(this);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((
                request.RequestUri!.ToString(),
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("Idempotency-Key", out var key) ? key.Single() : null,
                request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken)));
            if (audio is not null)
            {
                var media = new ByteArrayContent(audio);
                media.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                return new HttpResponseMessage(status) { Content = media };
            }
            return new HttpResponseMessage(status) { Content = new StringContent(answer ?? """{"conversationId":"c-1","messageId":"m-1"}""") };
        }
    }
}
