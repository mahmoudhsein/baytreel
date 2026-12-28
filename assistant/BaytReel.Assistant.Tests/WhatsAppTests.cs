using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Assistant.Leads;
using BaytReel.Assistant.Settings;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Speech;
using BaytReel.Assistant.WhatsApp;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Search;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Assistant.Tests;

[Collection(AssistantCollection.Name)]
public sealed class WhatsAppTests(ApiFixture fixture)
{
    private const string Secret = "app-secret-123";
    private const string Token = "EAAB-very-secret-token";

    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private sealed class FakeChannel : IMessagingChannel
    {
        public List<(string To, string Text)> Sent { get; } = [];

        public ChannelSendException? Fail { get; set; }

        public List<string> Typing { get; } = [];
        public bool FailTyping { get; set; }

        public Task SendTypingAsync(string inboundMessageId, string? providerConversationId, CancellationToken cancellationToken)
        {
            Typing.Add(inboundMessageId);
            if (FailTyping) throw new ChannelSendException("typing_rejected", false, "not supported");
            return Task.CompletedTask;
        }

        public Task<string> SendTextAsync(string to, string text, CancellationToken cancellationToken)
        {
            if (Fail is not null)
            {
                throw Fail;
            }

            Sent.Add((to, text));
            return Task.FromResult($"wamid.out{Sent.Count}");
        }

        public InboundMedia? Media { get; set; }

        public Task<InboundMedia?> DownloadMediaAsync(string mediaId, int maxBytes, CancellationToken cancellationToken) => Task.FromResult(Media);

        public List<(string To, string? Image, string Body, string Url)> Cards { get; } = [];

        public ChannelSendException? FailCards { get; set; }

        public Task<string> SendCardAsync(string to, string? imageUrl, string body, string buttonLabel, string buttonUrl, CancellationToken cancellationToken)
        {
            if (FailCards is not null)
            {
                throw FailCards;
            }

            Cards.Add((to, imageUrl, body, buttonUrl));
            return Task.FromResult($"wamid.card{Cards.Count}");
        }

        public List<(string To, string Body, IReadOnlyList<CarouselCard> Cards, string Key)> Carousels { get; } = [];
        public ChannelSendException? FailCarousel { get; set; }

        public Task<string> SendCarouselAsync(string to, string body, IReadOnlyList<CarouselCard> cards, string idempotencyKey, CancellationToken cancellationToken)
        {
            if (FailCarousel is not null) throw FailCarousel;
            Carousels.Add((to, body, cards, idempotencyKey));
            return Task.FromResult("wamid.carousel");
        }

        public List<IReadOnlyList<CarouselVisitOption>> VisitPickers { get; } = [];
        public List<string> VisitPickerBodies { get; } = [];
        public Task<string> SendVisitPickerAsync(string to, string body, string button, IReadOnlyList<CarouselVisitOption> choices, CancellationToken cancellationToken)
        {
            VisitPickers.Add(choices);
            VisitPickerBodies.Add(body);
            return Task.FromResult("wamid.picker");
        }

        public List<(string To, string Template, IReadOnlyList<string> Params)> Templates { get; } = [];

        public ChannelSendException? FailTemplates { get; set; }

        public Task<string> SendTemplateAsync(string to, string templateName, string language, IReadOnlyList<string> bodyParams, CancellationToken cancellationToken)
        {
            if (FailTemplates is not null)
            {
                throw FailTemplates;
            }

            Templates.Add((to, templateName, bodyParams));
            return Task.FromResult($"wamid.tpl{Templates.Count}");
        }

        public List<(string To, string Url, string? Caption)> Images { get; } = [];

        public Task<string> SendImageAsync(string to, string imageUrl, string? caption, CancellationToken cancellationToken)
        {
            Images.Add((to, imageUrl, caption));
            return Task.FromResult($"wamid.img{Images.Count}");
        }
    }

    private static string PhoneId() => Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString();

    private static string AdminPath(TestAgency agency) => $"/api/admin/agencies/{agency.Id}/whatsapp";

    private async Task<WhatsAppStatus> ConnectAsync(TestAgency agency, string phoneId)
    {
        var admin = await _factory.AdminClientAsync();
        var response = await admin.PutAsJsonAsync(AdminPath(agency), new { phoneNumberId = phoneId, businessAccountId = "1234567890", accessToken = Token, appSecret = Secret });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<WhatsAppStatus>(JsonDefaults.Options))!;
    }

    private static string Payload(string phoneId, string wamid, string from, string? text, string type = "text", string? profileName = null) => JsonSerializer.Serialize(new
    {
        entry = new[]
        {
            new
            {
                changes = new[]
                {
                    new
                    {
                        value = new
                        {
                            metadata = new { phone_number_id = phoneId },
                            contacts = profileName is null ? null : new[] { new { wa_id = "96103999999", profile = new { name = "Wrong Contact" } }, new { wa_id = from.TrimStart('+'), profile = new { name = profileName } } },
                            messages = new[] { new { id = wamid, from, type, text = text is null ? null : new { body = text } } },
                        },
                    },
                },
            },
        },
    });

    private static string Sign(string body) => "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    private static async Task<HttpResponseMessage> PostWebhookAsync(HttpClient client, WhatsAppStatus status, string body, string? signature)
    {
        var path = new Uri(status.WebhookUrl!).AbsolutePath;
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (signature is not null)
        {
            request.Headers.Add("X-Hub-Signature-256", signature);
        }

        return await client.SendAsync(request);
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
        var key = StorageKeys.For(agency.Id, "assistant", "whatsapp", $"{Guid.NewGuid():N}.json");
        await InScopeAsync(agency.Id, async sp =>
        {
            await sp.GetRequiredService<IObjectStorage>().PutAsync(key, new MemoryStream(Encoding.UTF8.GetBytes(body)), "application/json", default);
            await sp.GetRequiredService<WhatsAppInboundHandler>().HandleAsync(new WhatsAppInbound(key), new JobContext(Guid.NewGuid(), WhatsAppInboundHandler.JobType, agency.Id, 1, 3), default);
            return 0;
        });
        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
    }

    private async Task<(Lead Lead, List<LeadMessage> Messages)> ReadLeadAsync(TestAgency agency, string phone) =>
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<AssistantDbContext>();
            var lead = await db.Leads.AsNoTracking().SingleAsync(l => l.Phone == phone);
            var messages = await db.LeadMessages.AsNoTracking().Where(m => m.LeadId == lead.Id).OrderBy(m => m.CreatedAt).ToListAsync();
            return (lead, messages);
        });

    [Fact]
    public async Task Connecting_StoresSecretsEncrypted_NeverReturnsThem_AndAuditsWithoutThem()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var status = await ConnectAsync(agency, PhoneId());

        Assert.True(status.Connected);
        Assert.Contains("/api/assistant/whatsapp/webhook/", status.WebhookUrl);
        Assert.False(string.IsNullOrEmpty(status.VerifyToken));
        var raw = await (await _factory.AdminClientAsync()).GetStringAsync(AdminPath(agency));
        Assert.DoesNotContain(Token, raw);
        Assert.DoesNotContain(Secret, raw);

        await InScopeAsync(agency.Id, async sp =>
        {
            var account = await sp.GetRequiredService<AssistantDbContext>().WhatsAppAccounts.AsNoTracking().SingleAsync();
            Assert.DoesNotContain(Token, account.AccessTokenProtected);
            Assert.DoesNotContain(Secret, account.AppSecretProtected);
            return 0;
        });

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var entries = await db.AuditLog.AsNoTracking().Where(a => a.AgencyId == agency.Id && a.Action.StartsWith("assistant.whatsapp")).ToListAsync();
        Assert.NotEmpty(entries);
        Assert.DoesNotContain(entries, e => JsonSerializer.Serialize(e).Contains(Token) || JsonSerializer.Serialize(e).Contains(Secret));
    }

    [Fact]
    public async Task TheFirstConnection_NeedsTheTokenAndTheSecret()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);

        var response = await (await _factory.AdminClientAsync()).PutAsJsonAsync(AdminPath(agency), new { phoneNumberId = PhoneId() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MetaVerifiesTheWebhook_WithTheVerifyToken_Only()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var status = await ConnectAsync(agency, PhoneId());
        var path = new Uri(status.WebhookUrl!).AbsolutePath;
        var anonymous = _factory.CreateClient();

        var bad = await anonymous.GetAsync($"{path}?hub.mode=subscribe&hub.verify_token=wrong&hub.challenge=abc");
        var good = await anonymous.GetAsync($"{path}?hub.mode=subscribe&hub.verify_token={status.VerifyToken}&hub.challenge=abc");

        Assert.Equal(HttpStatusCode.Forbidden, bad.StatusCode);
        Assert.Equal("abc", await good.Content.ReadAsStringAsync());
        var after = await (await _factory.AdminClientAsync()).GetFromJsonAsync<WhatsAppStatus>(AdminPath(agency), JsonDefaults.Options);
        Assert.NotNull(after!.WebhookVerifiedAt);
    }

    [Fact]
    public async Task TheWebhook_RefusesABadSignature_AndAnUnknownKey_AndStoresAGoodOne()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        var status = await ConnectAsync(agency, phoneId);
        var anonymous = _factory.CreateClient();
        var body = Payload(phoneId, "wamid.1", "96103123456", "hello");

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostWebhookAsync(anonymous, status, body, "sha256=00")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostWebhookAsync(anonymous, status, body, null)).StatusCode);
        var unknown = new HttpRequestMessage(HttpMethod.Post, "/api/assistant/whatsapp/webhook/nope") { Content = new StringContent(body) };
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.SendAsync(unknown)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(anonymous, status, body, Sign(body))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(anonymous, status, body, Sign(body))).StatusCode);
    }

    [Fact]
    public async Task ADisconnectedAgency_StopsAnsweringTheWebhook()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var status = await ConnectAsync(agency, PhoneId());
        (await (await _factory.AdminClientAsync()).DeleteAsync(AdminPath(agency))).EnsureSuccessStatusCode();
        var body = Payload("1", "wamid.x", "96103123456", "hello");

        var response = await PostWebhookAsync(_factory.CreateClient(), status, body, Sign(body));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AnotherAgency_CannotSeeTheWhatsAppConnection()
    {
        var one = await _factory.CreateAgencyAsync(Product.Assistant);
        var two = await _factory.CreateAgencyAsync(Product.Assistant);
        await ConnectAsync(one, PhoneId());

        var seenByTwo = await (await _factory.AdminClientAsync()).GetFromJsonAsync<WhatsAppStatus>(AdminPath(two), JsonDefaults.Options);

        Assert.False(seenByTwo!.Connected);
    }

    [Fact]
    public async Task AgencyStaff_CannotReadOrChangeTheMetaConnection()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await ConnectAsync(agency, PhoneId());
        var staffPaths = new[] { "/api/assistant/whatsapp", AdminPath(agency) };

        foreach (var path in staffPaths)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.PutAsJsonAsync(path, new { phoneNumberId = PhoneId(), accessToken = Token, appSecret = Secret })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.DeleteAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.PostAsJsonAsync($"{path}/check", new { })).StatusCode);
        }
    }

    [Fact]
    public async Task TheMetaConnection_OfAnAgencyWithoutAssistant_Answers404()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);

        var response = await (await _factory.AdminClientAsync()).GetAsync(AdminPath(agency));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AMessage_FromANewNumber_BecomesALead_AndIsStoredOnce()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        var body = Payload(phoneId, "wamid.a", "96103555111", "3ayez shi2a bel Achrafieh");

        await ReceiveAsync(agency, body);
        await ReceiveAsync(agency, body);

        var (lead, messages) = await ReadLeadAsync(agency, "+9613555111");
        Assert.Equal((LeadChannel.Whatsapp, LeadSearchState.Searching, true), (lead.Channel, lead.SearchState, lead.AutoReplyPending));
        Assert.Equal(["3ayez shi2a bel Achrafieh"], messages.Select(m => m.Text));
        Assert.Equal(MessageSide.Lead, messages.Single().Side);
    }

    [Fact]
    public async Task AMessage_ForAnotherNumber_IsIgnored()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await ConnectAsync(agency, PhoneId());

        await ReceiveAsync(agency, Payload("999", "wamid.z", "96103777000", "hello"));

        var overview = await agency.Owner.GetFromJsonAsync<LeadsOverview>("/api/assistant/leads", JsonDefaults.Options);
        Assert.Empty(overview!.Items);
    }

    [Fact]
    public async Task TheAutomaticList_IsSent_WhenTheRequestIsASearch()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await ReceiveAsync(agency, Payload(phoneId, "wamid.c", "96103555333", "apartment for sale in Achrafieh"));
        var (lead, messages) = await ReadLeadAsync(agency, "+9613555333");
        _factory.Ai.Answer(JsonSerializer.Serialize(new { intent = "search", dealType = "sale", category = "Apartment", area = "Achrafieh", maxPrice = (long?)null, bedrooms = (int?)null }));

        await InScopeAsync(agency.Id, sp => sp.GetRequiredService<FindMatchesHandler>()
            .HandleAsync(new FindMatches(lead.Id, messages[0].Id), new JobContext(Guid.NewGuid(), FindMatchesHandler.JobType, agency.Id, 1, 3), default).ContinueWith(_ => 0));

        var (after, all) = await ReadLeadAsync(agency, "+9613555333");
        var sent = all.Single(m => m.Side == MessageSide.Team);
        Assert.Equal((true, false), (sent.Automated, after.HandedOff));
        Assert.Contains("bedrooms", sent.Text); // nothing in stock: it asks for what is still missing instead of repeating the request
        Assert.DoesNotContain("Achrafieh", sent.Text);
    }

    [Theory]
    [InlineData("Can I have more details about the first one?", "CS1083: Apartment for sale", "Bathrooms: 2", "Size: 180 m²", false, false)]
    [InlineData("fek t3tene details aktr 3n awal we7de", "CS1083: She2a lal be3", "7ammamet: 2", "Mese7a: 180 m²", false, false)]
    [InlineData("فيني أعرف تفاصيل أكتر عن أول شقة؟", "شقة للبيع", "الحمامات: \u20682\u2069", "المساحة: \u2068180 m²\u2069", false, false)]
    [InlineData("Just send the price and website link for that one, please. No photos or extra details.", "CS1083: Apartment for sale", "Bathrooms: 2", "Size: 180 m²", true, true)]
    [InlineData("bde bas se3ra w link bala souwar", "CS1083: She2a lal be3", "7ammamet: 2", "Mese7a: 180 m²", true, true)]
    [InlineData("بدي بس السعر والرابط، بلا صور", "شقة للبيع", "الحمامات: \u20682\u2069", "المساحة: \u2068180 m²\u2069", true, true)]
    [InlineData("Can I have more details about the first one? No photos.", "CS1083: Apartment for sale", "Bathrooms: 2", "Size: 180 m²", false, true)]
    public async Task AskingForMoreAboutAListedProperty_SendsOnlyRequestedDetails_FromTheRecordOnly(
        string request, string expectedTitle, string expectedBathrooms, string expectedSize, bool priceAndLinkOnly, bool noPhotos)
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<CoreDbContext>();
            var now = DateTimeOffset.UtcNow;
            var source = new ListingSource { Id = Guid.NewGuid(), Kind = ListingSourceKind.Website, Name = $"Website {Guid.NewGuid():N}", CreatedAt = now };
            var listing = new Listing
            {
                Id = Guid.NewGuid(), Vertical = "real_estate", Ref = "CS1083", Status = ListingStatus.Active, DealType = "sale", Category = "Apartment",
                Title = "Apartment in Achrafieh", Description = "Bright flat with a sea view.", PriceAmount = 380_000, PriceCurrency = "USD", Location = "Achrafieh, Beirut",
                ContentHash = Guid.NewGuid().ToString("N"), FirstSeenAt = now, LastSeenAt = now, UpdatedAt = now,
                Attributes = new() { ["bedrooms"] = JsonSerializer.SerializeToElement(3), ["bathrooms"] = JsonSerializer.SerializeToElement(2), ["size_sqm"] = JsonSerializer.SerializeToElement(180) },
            };
            for (var i = 0; i < 4; i++)
            {
                listing.Photos.Add(new ListingPhoto { Id = Guid.NewGuid(), AgencyId = agency.Id, ListingId = listing.Id, Position = i, SourceUrl = $"https://cdn.example.com/CS1083-{i}.jpg" });
            }

            db.ListingSources.Add(source);
            db.Listings.Add(listing);
            await db.SaveChangesAsync();
            db.SourceListings.Add(new SourceListing { Id = Guid.NewGuid(), SourceId = source.Id, ExternalId = "CS1083", ListingId = listing.Id, SourceUrl = "https://agency.example/property/CS1083", FirstSeenAt = now, LastSeenAt = now });
            await db.SaveChangesAsync();
            return 0;
        });
        await ReceiveAsync(agency, Payload(phoneId, "wamid.f1", "96103555666", "apartment for sale in Achrafieh"));
        var (lead, messages) = await ReadLeadAsync(agency, "+9613555666");
        _factory.Ai.Answer(JsonSerializer.Serialize(new { intent = "search", dealType = "sale", category = "Apartment", area = "Achrafieh", maxPrice = 400_000L, bedrooms = 3 }));
        _factory.Ai.Answer(JsonSerializer.Serialize(new { text = "Here is CS1083 for $380,000." }));
        await InScopeAsync(agency.Id, sp => sp.GetRequiredService<FindMatchesHandler>()
            .HandleAsync(new FindMatches(lead.Id, messages[0].Id), new JobContext(Guid.NewGuid(), FindMatchesHandler.JobType, agency.Id, 1, 3), default).ContinueWith(_ => 0));

        await ReceiveAsync(agency, Payload(phoneId, "wamid.f2", "96103555666", request));
        var (_, afterAsk) = await ReadLeadAsync(agency, "+9613555666");
        var ask = afterAsk.Last(m => m.Side == MessageSide.Lead);
        // Even when the understanding model labels the request English, the reply follows the actual request script.
        _factory.Ai.Answer(JsonSerializer.Serialize(new { intent = "details", position = 1, language = "english", dealType = (string?)null, category = (string?)null, area = (string?)null, maxPrice = (long?)null, bedrooms = (int?)null, detailFields = priceAndLinkOnly ? new[] { "price", "link" } : Array.Empty<string>(), omitPhotos = false })); // exercise the explicit no-photo guard even if the model misses it
        await InScopeAsync(agency.Id, sp => sp.GetRequiredService<FindMatchesHandler>()
            .HandleAsync(new FindMatches(lead.Id, ask.Id), new JobContext(Guid.NewGuid(), FindMatchesHandler.JobType, agency.Id, 1, 3), default).ContinueWith(_ => 0));

        var (after, all) = await ReadLeadAsync(agency, "+9613555666");
        var sent = all.Where(m => m.Side == MessageSide.Team).Skip(2).ToList(); // after the lead-in and the listing card
        Assert.False(after.HandedOff);
        Assert.Equal(noPhotos ? 1 : 1 + FindMatchesHandler.MaxPhotos, sent.Count);
        Assert.Contains("CS1083", sent[0].Text);
        Assert.Contains(expectedTitle, sent[0].Text);
        Assert.Contains("$380,000", sent[0].Text);
        Assert.Contains("https://agency.example/property/CS1083", sent[0].Text);
        Assert.DoesNotContain("arrange a visit", sent[0].Text);
        Assert.Null(sent[0].MediaUrl);
        if (priceAndLinkOnly)
        {
            Assert.Equal(3, sent[0].Text.Split('\n').Length); // localized REF/title, price, URL only
            Assert.DoesNotContain(expectedBathrooms, sent[0].Text);
            Assert.DoesNotContain(expectedSize, sent[0].Text);
            Assert.DoesNotContain("Bright flat with a sea view.", sent[0].Text);
        }
        else
        {
            Assert.Contains(expectedBathrooms, sent[0].Text);
            Assert.Contains(expectedSize, sent[0].Text);
            if (request.StartsWith("Can I", StringComparison.Ordinal))
                Assert.Contains("Bright flat with a sea view.", sent[0].Text);
            else
                Assert.DoesNotContain("Bright flat with a sea view.", sent[0].Text);
        }
        if (!noPhotos)
        {
            Assert.Equal(
                new List<string> { "https://cdn.example.com/CS1083-0.jpg", "https://cdn.example.com/CS1083-1.jpg", "https://cdn.example.com/CS1083-2.jpg" },
                sent.Skip(1).Select(m => m.MediaUrl ?? string.Empty).ToList());
        }
    }

    [Theory]
    [InlineData("More details, no pictures please", false, false)]
    [InlineData("فيني أعرف تفاصيل بلا صور", false, false)]
    [InlineData("details aktar bala souwar", false, false)]
    [InlineData("Please share more information", true, false)]
    [InlineData("Please share more information", false, true)]
    public void DetailSelection_ExplicitNoPhotosOverridesTheGeneralDetailsDefault(string text, bool omitPhotos, bool expectedPhotos)
    {
        var selection = ListingDetailSelection.From(new UnderstoodRequest(null, null, null, null, null, OmitPhotos: omitPhotos), text);
        Assert.Null(selection.Fields);
        Assert.Equal(expectedPhotos, selection.IncludePhotos);
    }

    [Theory]
    [InlineData("price", false)]
    [InlineData("link", false)]
    [InlineData("photos", true)]
    public void DetailSelection_OnlyRequestedFields_AndPhotosOnlyWhenRequested(string field, bool expectedPhotos)
    {
        var selection = ListingDetailSelection.From(new UnderstoodRequest(null, null, null, null, null, DetailFields: [field]), "Information please");
        Assert.Contains(field, Assert.IsAssignableFrom<IReadOnlySet<string>>(selection.Fields));
        Assert.Equal(expectedPhotos, selection.IncludePhotos);
    }

    [Fact]
    public async Task AGreetingWithNoRequest_IsAskedWhatTheyLookFor_NotHandedToAPerson()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await ReceiveAsync(agency, Payload(phoneId, "wamid.g1", "96103555777", "hi"));
        var (lead, messages) = await ReadLeadAsync(agency, "+9613555777");
        _factory.Ai.Answer(JsonSerializer.Serialize(new { intent = "greeting", language = "english", dealType = (string?)null, category = (string?)null, area = (string?)null, maxPrice = (long?)null, bedrooms = (int?)null }));

        await InScopeAsync(agency.Id, sp => sp.GetRequiredService<FindMatchesHandler>()
            .HandleAsync(new FindMatches(lead.Id, messages[0].Id), new JobContext(Guid.NewGuid(), FindMatchesHandler.JobType, agency.Id, 1, 3), default).ContinueWith(_ => 0));

        var (after, all) = await ReadLeadAsync(agency, "+9613555777");
        Assert.False(after.HandedOff);
        Assert.Contains("buy or rent", all.Single(m => m.Side == MessageSide.Team).Text);
    }

    private async Task<(Lead Lead, List<LeadMessage> Messages)> AskAsync(TestAgency agency, string phoneId, string wamid, string from, string text, object understood, string? draft = null, string? profileName = null)
    {
        await ReceiveAsync(agency, Payload(phoneId, wamid, from, text, profileName: profileName));
        var (lead, messages) = await ReadLeadAsync(agency, Normalized(from));
        _factory.Ai.Answer(JsonSerializer.Serialize(understood));
        if (draft is not null)
        {
            _factory.Ai.Answer(JsonSerializer.Serialize(new { text = draft }));
        }

        await InScopeAsync(agency.Id, sp => sp.GetRequiredService<FindMatchesHandler>()
            .HandleAsync(new FindMatches(lead.Id, messages.Last(m => m.Side == MessageSide.Lead).Id), new JobContext(Guid.NewGuid(), FindMatchesHandler.JobType, agency.Id, 1, 3), default).ContinueWith(_ => 0));
        _factory.Ai.Clear();
        return await ReadLeadAsync(agency, Normalized(from));
    }

    private async Task<List<Lead>> LeadsOfAsync(TestAgency agency, string phone) =>
        await InScopeAsync(agency.Id, sp => sp.GetRequiredService<AssistantDbContext>().Leads.AsNoTracking()
            .Where(l => l.Phone == phone).OrderBy(l => l.CreatedAt).ToListAsync());

    private async Task CloseAsync(TestAgency agency, Guid leadId)
    {
        var response = await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{leadId}/status", new { status = "closed" });
        response.EnsureSuccessStatusCode();
        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
    }

    [Fact]
    public async Task ANewMessage_AfterTheLeadWasClosed_StartsANewLead_WithNoOldSearch_AndKeepsTheOldHistory()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        var first = await AskAsync(agency, phoneId, "wamid.d1", "96103555701", "apartment to buy in Achrafieh, 3 bedrooms up to 500k",
            new { intent = "search", language = "english", dealType = "sale", category = "Apartment", area = "Achrafieh", maxPrice = 500_000L, bedrooms = 3 });
        Assert.NotNull(first.Lead.WantsJson);
        await CloseAsync(agency, first.Lead.Id);

        await ReceiveAsync(agency, Payload(phoneId, "wamid.d2", "96103555701", "office to rent in Jounieh"));

        var leads = await LeadsOfAsync(agency, "+9613555701");
        Assert.Equal(2, leads.Count);
        var (old, fresh) = (leads[0], leads[1]);
        Assert.Equal(LeadStatus.Closed, old.Status);
        Assert.NotNull(old.WantsJson);
        Assert.Equal((LeadStatus.New, old.Id, (string?)null), (fresh.Status, fresh.PreviousLeadId, fresh.WantsJson));
        Assert.Equal(old.Number + 1, fresh.Number);
        var counts = await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<AssistantDbContext>();
            return (await db.LeadMessages.CountAsync(m => m.LeadId == old.Id), await db.LeadMessages.CountAsync(m => m.LeadId == fresh.Id));
        });
        Assert.Equal(1, counts.Item2);
        Assert.True(counts.Item1 >= 1);
        var shown = await agency.Owner.GetFromJsonAsync<LeadResponse>($"/api/assistant/leads/{fresh.Id}", JsonDefaults.Options);
        Assert.Equal(old.Id, shown!.PreviousLeadId);
        Assert.Equal(LeadStatus.Closed, (await agency.Owner.GetFromJsonAsync<LeadResponse>($"/api/assistant/leads/{old.Id}", JsonDefaults.Options))!.Status);
    }

    [Fact]
    public async Task ANewLead_AfterAClose_KeepsTheOptOut_AndDoesNotInheritTheHandOver()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await ReceiveAsync(agency, Payload(phoneId, "wamid.o1", "96103555702", "STOP"));
        var stopped = (await LeadsOfAsync(agency, "+9613555702")).Single();
        Assert.True(stopped.OptedOut);
        await CloseAsync(agency, stopped.Id);

        await ReceiveAsync(agency, Payload(phoneId, "wamid.o2", "96103555702", "apartment in Hamra"));

        var fresh = (await LeadsOfAsync(agency, "+9613555702")).Last();
        Assert.Equal((true, false, LeadSearchState.None), (fresh.OptedOut, fresh.HandedOff, fresh.SearchState));
    }

    [Fact]
    public async Task AnOpenLead_AfterALongSilence_ForgetsTheOldSearch_ButStaysTheSameLead()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        var first = await AskAsync(agency, phoneId, "wamid.l1", "96103555703", "apartment to buy in Achrafieh",
            new { intent = "search", language = "english", dealType = "sale", category = "Apartment", area = "Achrafieh", maxPrice = (long?)null, bedrooms = (int?)null });
        Assert.NotNull(first.Lead.WantsJson);

        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<AssistantDbContext>();
            foreach (var m in await db.LeadMessages.ToListAsync())
            {
                m.CreatedAt -= FindMatchesHandler.ConversationWindow + TimeSpan.FromHours(1);
            }

            var lead = await db.Leads.SingleAsync();
            lead.LastActivityAt -= FindMatchesHandler.ConversationWindow + TimeSpan.FromHours(1);
            await db.SaveChangesAsync();
            return 0;
        });

        await ReceiveAsync(agency, Payload(phoneId, "wamid.l2", "96103555703", "hello again"));

        var lead = Assert.Single(await LeadsOfAsync(agency, "+9613555703"));
        Assert.Equal((first.Lead.Id, (string?)null, LeadSearchState.Searching), (lead.Id, lead.WantsJson, lead.SearchState));
    }

    [Fact]
    public async Task SwitchingBetweenSaleAndRent_ClearsEverythingFromTheOldRequest()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        var first = await AskAsync(agency, phoneId, "wamid.s1", "96103555704", "apartment to buy in Achrafieh, 3 bedrooms up to 500k",
            new { intent = "search", language = "english", dealType = "sale", category = "Apartment", area = "Achrafieh", maxPrice = 500_000L, bedrooms = 3 });
        Assert.NotNull(first.Lead.WantsJson);

        var second = await AskAsync(agency, phoneId, "wamid.s2", "96103555704", "actually I want to rent",
            new { intent = "search", language = "english", dealType = "rent", category = (string?)null, area = (string?)null, maxPrice = (long?)null, bedrooms = (int?)null });

        var wants = JsonSerializer.Deserialize<LeadWants>(second.Lead.WantsJson!, JsonDefaults.Options);
        Assert.Equal(new LeadWants("rent", null, null, null, null), wants);
        Assert.Equal(first.Lead.Id, second.Lead.Id);
        var shown = await InScopeAsync(agency.Id, sp => sp.GetRequiredService<AssistantDbContext>().LeadMatches.CountAsync(m => m.LeadId == first.Lead.Id));
        Assert.Equal(0, shown);
    }

    [Fact]
    public void DbayehAndDibbiyeh_AreDifferentPlaces_InEverySpelling()
    {
        Assert.Equal("Dbayeh", AreaNames.Resolve("Dibbiyeh", "بدي شقة بضبيه"));
        Assert.Equal("Dibbiyeh", AreaNames.Resolve("Dbayeh", "بدي شقة بدبيه"));
        Assert.Equal("Dbayeh", AreaNames.Resolve("Dbayeh", "apartment in Dbayeh"));
        Assert.Equal("Dbayeh", AreaNames.Resolve("Dbayeh", "شقة في الضبية"));
        Assert.Equal("Dibbiyeh", AreaNames.Resolve(null, "شقة في الدبية"));

        // Neither one's search spellings reach the other.
        var dbayeh = BaytReel.Core.Search.PropertySearchService.AreaSpellings("Dbayeh");
        var dibbiyeh = BaytReel.Core.Search.PropertySearchService.AreaSpellings("Dibbiyeh");
        Assert.DoesNotContain(dibbiyeh, s => s.Contains("dbay"));
        Assert.DoesNotContain(dbayeh, s => s.Contains("dibb"));
    }

    [Fact]
    public async Task AnAreaThatCouldBeTwoPlaces_MakesTheAssistantAsk_InsteadOfGuessing()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);

        var (lead, messages) = await AskAsync(agency, phoneId, "wamid.a1", "96103555705", "apartment to rent in dbieh",
            new { intent = "search", language = "english", dealType = "rent", category = "Apartment", area = "Dbayeh", areaAlternative = "Dibbiyeh", maxPrice = (long?)null, bedrooms = (int?)null });

        Assert.Equal(LeadSearchState.None, lead.SearchState);
        Assert.Contains(messages, m => m.Side == MessageSide.Team && m.Text.Contains("Dbayeh or Dibbiyeh"));
    }

    [Fact]
    public void AMessage_ThatMovesToAnotherAreaOrDeal_IsANewSearch_NotAMerge()
    {
        var earlier = new LeadWants("sale", "Apartment", "Achrafieh", 500_000, 3);

        Assert.Equal(new LeadWants(null, null, "Jounieh", null, null), FindMatchesHandler.Merge(earlier, new LeadWants(null, null, "Jounieh", null, null)));
        Assert.Equal(new LeadWants("rent", null, null, null, null), FindMatchesHandler.Merge(earlier, new LeadWants("rent", null, null, null, null)));
        Assert.Equal(new LeadWants("sale", "Apartment", "Achrafieh", 400_000, 3), FindMatchesHandler.Merge(earlier, new LeadWants(null, null, null, 400_000, null)));
    }

    /// <summary>The number as stored: 96103555881 is +9613555881.</summary>
    private static string Normalized(string from) => "+961" + from[4..];

    private static object Understood(string intent, string language = "english", string? area = null) =>
        new { intent, language, dealType = (string?)null, category = (string?)null, area, maxPrice = (long?)null, bedrooms = (int?)null };

    [Fact]
    public async Task AClearRequestToStop_IsConfirmedOnce_ThenNothingAutomaticIsSent()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);

        var (lead, messages) = await AskAsync(agency, phoneId, "wamid.h1", "96103555881", "please stop messaging me", Understood("optout"));

        Assert.True(lead.OptedOut);
        var confirmation = messages.Single(m => m.Side == MessageSide.Team);
        Assert.Equal((AutoReplies.OptOutEn, true), (confirmation.Text, confirmation.ConfirmsOptOut));

        // The confirmation goes out although the lead has opted out; anything else automatic would not.
        var channel = new FakeChannel();
        await RunSendAsync(agency, confirmation.Id, channel);
        Assert.Single(channel.Sent);

        // Later messages get nothing, and the lead can bring the messages back with START.
        await ReceiveAsync(agency, Payload(phoneId, "wamid.h2", "96103555881", "hello"));
        Assert.Single((await ReadLeadAsync(agency, Normalized("96103555881"))).Messages, m => m.Side == MessageSide.Team);
    }

    [Fact]
    public async Task AMessageThatOnlyMentionsStopping_IsNotAnOptOut_AndGetsNoGreetingTwice()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);

        var (lead, messages) = await AskAsync(agency, phoneId, "wamid.i1", "96103555882", "hi", Understood("greeting"));
        Assert.Single(messages, m => m.Side == MessageSide.Team);

        var (after, all) = await AskAsync(agency, phoneId, "wamid.i2", "96103555882", "don't stop sending me listings in Dbayeh", Understood("greeting", area: "Dbayeh"));

        Assert.False(after.OptedOut);
        // The agency's greeting wraps only the first reply.
        Assert.Equal(2, all.Count(m => m.Side == MessageSide.Team));
        Assert.DoesNotContain("Welcome!\nWelcome", string.Join("\n", all.Select(m => m.Text)));
    }

    [Fact]
    public async Task TheAutomaticList_GoesAsCards_WithAButtonToTheListing_AndFallsBackToText()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<CoreDbContext>();
            var now = DateTimeOffset.UtcNow;
            var source = new ListingSource { Id = Guid.NewGuid(), Kind = ListingSourceKind.Website, Name = $"Website {Guid.NewGuid():N}", CreatedAt = now };
            var listing = new Listing
            {
                Id = Guid.NewGuid(), Vertical = "real_estate", Ref = "CS2001", Status = ListingStatus.Active, DealType = "sale", Category = "Apartment",
                Title = "Apartment in Zalka", PriceAmount = 250_000, PriceCurrency = "USD", Location = "Zalka, Metn",
                ContentHash = Guid.NewGuid().ToString("N"), FirstSeenAt = now, LastSeenAt = now, UpdatedAt = now,
                Attributes = new() { ["bedrooms"] = JsonSerializer.SerializeToElement(2) },
            };
            listing.Photos.Add(new ListingPhoto { Id = Guid.NewGuid(), AgencyId = agency.Id, ListingId = listing.Id, Position = 0, SourceUrl = "https://cdn.example.com/CS2001.jpg" });
            db.ListingSources.Add(source);
            db.Listings.Add(listing);
            await db.SaveChangesAsync();
            db.SourceListings.Add(new SourceListing { Id = Guid.NewGuid(), SourceId = source.Id, ExternalId = "CS2001", ListingId = listing.Id, SourceUrl = "https://agency.example/property/CS2001", FirstSeenAt = now, LastSeenAt = now });
            await db.SaveChangesAsync();
            return 0;
        });

        var (lead, all) = await AskAsync(agency, phoneId, "wamid.j1", "96103555883", "apartment for sale in Zalka", Wants("search", "sale", "Apartment", "Zalka", 300_000, 2), "Here is one in Zalka.");

        var team = all.Where(m => m.Side == MessageSide.Team).ToList();
        Assert.Equal(2, team.Count);
        Assert.Equal((null, null), (team[0].ButtonUrl, team[0].MediaUrl));
        Assert.Equal(("https://agency.example/property/CS2001", "View details", "https://cdn.example.com/CS2001.jpg"), (team[1].ButtonUrl, team[1].ButtonLabel, team[1].MediaUrl));
        Assert.Equal("Apartment for sale\n2 bedrooms · $250,000\nZalka, Metn\nREF CS2001", team[1].Text);

        var channel = new FakeChannel();
        await RunSendAsync(agency, team[1].Id, channel);
        Assert.Equal("https://agency.example/property/CS2001", Assert.Single(channel.Cards).Url);

        // An app that can't show the card gets the same facts as text, with the link.
        var failing = new FakeChannel { FailCards = new ChannelSendException("rejected", false, "no cards") };
        var other = await AskAsync(agency, phoneId, "wamid.j2", "96103555883", "and in Zalka?", Wants("search", "sale", "Apartment", "Zalka", 300_000, 2), "Same one.");
        var second = other.Messages.Where(m => m.Side == MessageSide.Team && m.ButtonUrl != null).Last();
        await RunSendAsync(agency, second.Id, failing);
        Assert.Contains("https://agency.example/property/CS2001", Assert.Single(failing.Sent).Text);
    }

    [Theory]
    [InlineData(false, false, "View listing", "View details")]
    [InlineData(true, false, "View listing", "View details")]
    [InlineData(false, true, "View listing", "View details")]
    [InlineData(true, true, "View listing", "View details")]
    [InlineData(false, false, "شوف التفاصيل", "شوف التفاصيل")]
    [InlineData(false, false, "Shuf details", "Shuf details")]
    public async Task MultipleListings_SendOneCarousel_OrFallBackWithoutLosingCards(bool rejected, bool missingImage, string label, string expectedLabel)
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await ReceiveAsync(agency, Payload(phoneId, "wamid.carousel-in", "96103555876", "apartments"));
        var (lead, _) = await ReadLeadAsync(agency, "+9613555876");
        var ids = await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<AssistantDbContext>();
            var now = _factory.Time.GetUtcNow();
            var head = new LeadMessage { Id = Guid.NewGuid(), LeadId = lead.Id, Side = MessageSide.Team, Text = "Here are two options:", Automated = true, CreatedAt = now };
            var cards = Enumerable.Range(1, missingImage ? 3 : 2).Select(i => new LeadMessage
            {
                Id = Guid.NewGuid(), LeadId = lead.Id, Side = MessageSide.Team, Text = $"Apartment for sale\nREF CS200{i}",
                Automated = true, CreatedAt = now.AddMilliseconds(i), MediaUrl = i == 3 ? null : $"https://cdn.example.com/{i}.jpg",
                ButtonUrl = $"https://agency.example/{i}", ButtonLabel = label,
            }).ToArray();
            db.LeadMessages.Add(head);
            db.LeadMessages.AddRange(cards);
            await db.SaveChangesAsync();
            return (Head: head.Id, Cards: cards.Select(c => c.Id).ToArray());
        });
        var channel = new FakeChannel
        {
            FailCarousel = rejected ? new ChannelSendException("rejected", false, "unsupported") : null,
        };
        await RunSendAsync(agency, ids.Head, channel, carouselIds: ids.Cards);
        await RunSendAsync(agency, ids.Head, channel, carouselIds: ids.Cards);
        if (rejected)
        {
            Assert.Single(channel.Sent);
            Assert.Equal(missingImage ? 3 : 2, channel.Cards.Count);
            Assert.Empty(channel.Carousels);
        }
        else
        {
            var sent = Assert.Single(channel.Carousels);
            Assert.Equal(2, sent.Cards.Count);
            Assert.Contains("CS2001", sent.Cards[0].Body);
            Assert.Contains("CS2002", sent.Cards[1].Body);
            Assert.All(sent.Cards, c =>
            {
                Assert.Null(c.ReplyButtons);
                Assert.Equal(expectedLabel, c.ButtonLabel);
            });
            Assert.Equal("https://agency.example/2", sent.Cards[1].ButtonUrl);
            Assert.Contains(label == "شوف التفاصيل" ? "المرجعي" : "REF", sent.Body);
            Assert.DoesNotContain("below", sent.Body);
            Assert.DoesNotContain("تحت", sent.Body);
            Assert.DoesNotContain("ta7t", sent.Body);
            var picker = Assert.Single(channel.VisitPickerBodies);
            Assert.Equal(CarouselActions.Locale(label).Pick("Interested in a visit? Select a property here.", "إذا حابب تزور عقار، اختاره من هون.", "Eza 7abeb tzour 3a2ar, ekhtaro men hon."), picker);
            var options = Assert.Single(channel.VisitPickers);
            Assert.Equal(CarouselActions.Id(ids.Cards[1], true), options[1].Id);
            Assert.Equal(CarouselActions.Title(ids.Cards[1], "CS2002", CarouselActions.Locale(label), true), options[1].Title);
            Assert.NotEqual(options[0].Title, options[1].Title);
            Assert.Empty(channel.Sent);
            Assert.Equal(missingImage ? 1 : 0, channel.Cards.Count);
        }
        var (_, messages) = await ReadLeadAsync(agency, "+9613555876");
        Assert.All(messages.Where(m => m.Side == MessageSide.Team), m => Assert.NotNull(m.ExternalId));
        Assert.Equal((missingImage ? 4 : 3) + (rejected ? 0 : 1), messages.Count(m => m.Side == MessageSide.Team));
    }

    [Fact]
    public async Task OnlyOneFollowUp_KeepsCriteriaAndDoesNotReplayShownListing()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await SeedZalkaAsync(agency, "MO1234");
        const string from = "96103555875";
        await AskAsync(agency, phoneId, "wamid.more1", from, "bde she2a lal be3 b Zalka 2 nom max 300k",
            Wants("search", "sale", "Apartment", "Zalka", 300_000, 2, "arabizi"), "Akid, hayde el khiyarat:");
        // Even when the understanding misclassifies the follow-up as chat, maintain the existing search.
        var second = await AskAsync(agency, phoneId, "wamid.more2", from, "Bs we7de 3ndk?", Understood("chat", "english"));
        Assert.Contains("Ma fi khiyarat zeyde", second.Messages.Last(m => m.Side == MessageSide.Team).Text);
        Assert.Equal(new LeadWants("sale", "Apartment", "Zalka", 300_000, 2),
            JsonSerializer.Deserialize<LeadWants>(second.Lead.WantsJson!, JsonDefaults.Options));
        Assert.Single(second.Messages, m => m.Side == MessageSide.Team && m.Text.Contains("MO1234"));
    }

    [Fact]
    public async Task MoreOptions_PaginatesBeyondSearchLimitAndConversationHistory_WithoutRepeatingCards()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        const string from = "96103555874";
        for (var i = 1; i <= 13; i++)
            await SeedSearchListingAsync(agency, $"PZ{1000 + i}", "Zalka, Metn", "sale", "Apartment", 100_000 + i * 1000, 2);

        var first = await AskAsync(agency, phoneId, "wamid.pages0", from, "2-bedroom apartment for sale in Zalka up to $300,000",
            Wants("search", "sale", "Apartment", "Zalka", 300_000, 2), "Here are some options.");
        Assert.Equal(3, first.Messages.Count(m => m.Side == MessageSide.Team && CarouselActions.Reference(m.Text) is not null));

        // Simulate delivery of the first page. An explicit REF may still be requested after later pages replace LeadMatches.
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<AssistantDbContext>();
            foreach (var card in await db.LeadMessages.Where(m => m.LeadId == first.Lead.Id && m.Side == MessageSide.Team).ToListAsync())
                if (CarouselActions.Reference(card.Text) is not null) card.ExternalId = "wamid.page-" + card.Id.ToString("N");
            await db.SaveChangesAsync();
            return 0;
        });

        for (var page = 1; page <= 4; page++)
        {
            _factory.Time.Advance(TimeSpan.FromMilliseconds(20));
            var next = await AskAsync(agency, phoneId, $"wamid.pages{page}", from, "Any more options?", Understood("more"), "Here are more options.");
            Assert.False(next.Lead.HandedOff);
        }
        _factory.Time.Advance(TimeSpan.FromMilliseconds(20));
        var exhausted = await AskAsync(agency, phoneId, "wamid.pages5", from, "Any more options?", Understood("more"));
        var refs = exhausted.Messages.Where(m => m.Side == MessageSide.Team).Select(m => CarouselActions.Reference(m.Text)).OfType<string>().ToArray();
        Assert.Equal(Enumerable.Range(1001, 13).Select(i => $"PZ{i}"), refs);
        Assert.Contains("no additional matching listings", exhausted.Messages.Last(m => m.Side == MessageSide.Team).Text);

        _factory.Time.Advance(TimeSpan.FromMilliseconds(20));
        var earlier = await AskAsync(agency, phoneId, "wamid.pages6", from, "What is the price of PZ1001?",
            new { intent = "details", language = "english", reference = "PZ1001", detailFields = new[] { "price" } });
        var detail = earlier.Messages.Last(m => m.Side == MessageSide.Team);
        Assert.Contains("PZ1001", detail.Text);
        Assert.Contains("$101,000", detail.Text);
        Assert.False(earlier.Lead.HandedOff);
    }

    [Fact]
    public async Task MoreOptions_AfterExplicitNewSearch_DoesNotExcludeCardsFromThePreviousSearch()
    {
        // Live regression: four Batroun listings were displayed across two pages, then an independent search
        // with the same criteria displayed page one again. Its next page must still include the fourth property.
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        const string from = "96103555871";
        for (var i = 1; i <= 4; i++)
            await SeedSearchListingAsync(agency, $"PX{1100 + i}", "Batroun Town, Batroun", "sale", "Apartment", 100_000 + i * 1000, 2);

        var criteria = new { intent = "search", language = "english", dealType = "sale", category = "Apartment",
            area = "Batroun", maxPrice = 300_000L, bedrooms = 2, newSearch = true };
        var original = await AskAsync(agency, phoneId, "wamid.newpages0", from,
            "New search: 2-bedroom apartments for sale in Batroun up to $300,000", criteria, "Here are some options.");
        Assert.Equal(3, original.Messages.Count(m => m.Side == MessageSide.Team && CarouselActions.Reference(m.Text) is not null));

        _factory.Time.Advance(TimeSpan.FromMilliseconds(20));
        var fourth = await AskAsync(agency, phoneId, "wamid.newpages1", from, "Any more options?", Understood("more"), "Here is another option.");
        Assert.Single(fourth.Messages, m => m.Side == MessageSide.Team && CarouselActions.Reference(m.Text) == "PX1104");

        _factory.Time.Advance(TimeSpan.FromMilliseconds(20));
        var restart = await AskAsync(agency, phoneId, "wamid.newpages2", from,
            "New search: 2-bedroom apartments for sale in Batroun up to $300,000", criteria, "Here are some options.");
        Assert.Equal(6, restart.Messages.Count(m => m.Side == MessageSide.Team && CarouselActions.Reference(m.Text) is "PX1101" or "PX1102" or "PX1103"));

        // A detail request in between pages must not reset the boundary.
        _factory.Time.Advance(TimeSpan.FromMilliseconds(20));
        await AskAsync(agency, phoneId, "wamid.newpages3", from, "What is the price of PX1102?",
            new { intent = "details", language = "english", reference = "PX1102", detailFields = new[] { "price" } });

        _factory.Time.Advance(TimeSpan.FromMilliseconds(20));
        var next = await AskAsync(agency, phoneId, "wamid.newpages4", from, "Any more options?", Understood("more"), "Here is another option.");
        Assert.Equal(2, next.Messages.Count(m => m.Side == MessageSide.Team && CarouselActions.Reference(m.Text) == "PX1104"));
        Assert.Equal(6, next.Messages.Count(m => m.Side == MessageSide.Team && CarouselActions.Reference(m.Text) is "PX1101" or "PX1102" or "PX1103"));

        _factory.Time.Advance(TimeSpan.FromMilliseconds(20));
        var exhausted = await AskAsync(agency, phoneId, "wamid.newpages5", from, "Any more options?", Understood("more"));
        Assert.Contains("no additional matching listings", exhausted.Messages.Last(m => m.Side == MessageSide.Team).Text);
    }

    [Theory]
    [InlineData("What are the details?", null, null)]
    [InlineData("Details about ZX9999", "ZX9999", null)]
    [InlineData("Details about PA1001 and PA1002", "PA1001", null)]
    [InlineData("Details about the fourth one", null, 4)]
    public async Task AmbiguousOrUnknownDetailSelection_AsksForAReferenceWithoutHandingOff(string question, string? reference, int? position)
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        const string from = "96103555873";
        await SeedSearchListingAsync(agency, "PA1001", "Zalka, Metn", "sale", "Apartment", 210_000, 2);
        await SeedSearchListingAsync(agency, "PA1002", "Zalka, Metn", "sale", "Apartment", 220_000, 2);
        await AskAsync(agency, phoneId, "wamid.ambiguous0", from, "2-bedroom apartment for sale in Zalka up to $300,000",
            Wants("search", "sale", "Apartment", "Zalka", 300_000, 2), "Here are two options.");
        _factory.Time.Advance(TimeSpan.FromMilliseconds(20));
        var result = await AskAsync(agency, phoneId, "wamid.ambiguous1", from, question, new { intent = "details", language = "english", reference, position });
        Assert.False(result.Lead.HandedOff);
        Assert.Contains("Which property do you mean?", result.Messages.Last(m => m.Side == MessageSide.Team).Text);
        Assert.Contains("REF", result.Messages.Last(m => m.Side == MessageSide.Team).Text);
    }

    [Fact]
    public async Task RemovedListing_DoesNotRenumberTheLastCards()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        const string from = "96103555872";
        for (var i = 1; i <= 3; i++)
            await SeedSearchListingAsync(agency, $"PS{1000 + i}", "Zalka, Metn", "sale", "Apartment", 100_000 + i * 1000, 2);
        await AskAsync(agency, phoneId, "wamid.stale0", from, "2-bedroom apartment for sale in Zalka up to $300,000",
            Wants("search", "sale", "Apartment", "Zalka", 300_000, 2), "Here are three options.");
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<CoreDbContext>();
            var removed = await db.Listings.SingleAsync(l => l.Ref == "PS1001");
            removed.Status = ListingStatus.Removed;
            await db.SaveChangesAsync();
            return 0;
        });
        _factory.Time.Advance(TimeSpan.FromMilliseconds(20));
        var second = await AskAsync(agency, phoneId, "wamid.stale1", from, "Price of the second one?",
            new { intent = "details", language = "english", position = 2, detailFields = new[] { "price" } });
        Assert.Contains("PS1002", second.Messages.Last(m => m.Side == MessageSide.Team).Text);
        Assert.Contains("$102,000", second.Messages.Last(m => m.Side == MessageSide.Team).Text);
        _factory.Time.Advance(TimeSpan.FromMilliseconds(20));
        var first = await AskAsync(agency, phoneId, "wamid.stale2", from, "What about the first one?",
            new { intent = "details", language = "english", position = 1 });
        Assert.False(first.Lead.HandedOff);
        Assert.Contains("Which property do you mean?", first.Messages.Last(m => m.Side == MessageSide.Team).Text);
    }

    [Theory]
    [InlineData("arabic", "bde she2a", null, ReplyLocale.Arabizi)]
    [InlineData("english", "Bs we7de 3ndk?", null, ReplyLocale.Arabizi)]
    [InlineData("english", "Open", "arabizi", ReplyLocale.Arabizi)]
    [InlineData("english", "120k", "arabic", ReplyLocale.Arabic)]
    [InlineData("english", "بدي شقة", "english", ReplyLocale.Arabic)]
    [InlineData("english", "I want an apartment", "arabizi", ReplyLocale.English)]
    [InlineData("english", "apartment under 300k", null, ReplyLocale.English)]
    [InlineData("arabic", "Please send the website link and price", "arabizi", ReplyLocale.English)]
    [InlineData("arabizi", "Actually, I want to rent", "arabizi", ReplyLocale.English)]
    [InlineData("english", "Fene shuf details?", "english", ReplyLocale.Arabizi)]
    [InlineData("english", "بدي apartment for rent ببيروت", "english", ReplyLocale.Arabic)]
    [InlineData("english", "CS1026", "arabic", ReplyLocale.Arabic)]
    [InlineData("english", "REF CS1026", "arabizi", ReplyLocale.Arabizi)]
    [InlineData("english", "ok thanks", "arabizi", ReplyLocale.Arabizi)]
    [InlineData("english", "That's fine", "english", ReplyLocale.English)]
    public void ReplyLanguage_MirrorsScriptAndKeepsNeutralFollowUps(string detected, string input, string? prior, ReplyLocale expected) =>
        Assert.Equal(expected, ReplyLanguage.Resolve(detected, input, prior));

    [Theory]
    [InlineData(ReplyLocale.Arabic, "أكيد، هيدي الخيارات. Here are two apartments.", false)]
    [InlineData(ReplyLocale.Arabic, "هيدي شقة ببيروت.", true)]
    [InlineData(ReplyLocale.Arabizi, "Akid! Here are two apartments.", false)]
    [InlineData(ReplyLocale.Arabizi, "Akid, hayde el khiyarat li l2ayta:", true)]
    [InlineData(ReplyLocale.English, "Here's one. شقة للبيع", false)]
    [InlineData(ReplyLocale.English, "Here is one apartment in Hamra.", true)]
    public void ReplyLanguage_RejectsMixedLanguageProse(ReplyLocale locale, string text, bool expected) =>
        Assert.Equal(expected, ReplyLanguage.Matches(locale, text));

    [Theory]
    [InlineData(ReplyLocale.English, "Apartment for rent", false)]
    [InlineData(ReplyLocale.Arabic, "شقة للإيجار", true)]
    [InlineData(ReplyLocale.Arabizi, "She2a lal ajar", false)]
    public void ListingDetails_LocalizesTheTitleAndDoesNotCopyForeignLanguageDescription(ReplyLocale locale, string expectedTitle, bool keepDescription)
    {
        const string description = "شقة من غرفتي نوم قريبة من الجامعة الأميركية.";
        const string url = "https://agency.example/property/CS1026";
        var match = new PropertyMatch(Guid.NewGuid(), "CS1026", "شقة للإيجار في الحمرا", "rent", "Apartment", "Hamra, Beirut",
            900, "USD", PricePeriod.Monthly, 2, null, url, 100);
        var text = ListingDetailsText.Build(new PropertyDetails(match, description, 1, 100, []), locale);
        Assert.Contains(expectedTitle, text);
        Assert.Contains("CS1026", text);
        Assert.Contains("$900", text);
        Assert.Contains(url, text);
        Assert.Equal(keepDescription, text.Contains(description, StringComparison.Ordinal));
        Assert.Equal(locale == ReplyLocale.Arabic, ReplyLanguage.HasArabic(text));
    }

    [Theory]
    [InlineData("Flexible Payment Plan/Fully Furnished/Sea view/البترون", null, "Listed as furnished.", "mentions a sea view.")]
    [InlineData("Unfurnished apartment", "No sea view", "Listed as unfurnished.", "there is no sea view.")]
    [InlineData("Semi-furnished", "Possible sea view", "Listed as partially furnished.", "Not confirmed in the listing.")]
    [InlineData("Apartment", "Can be furnished on request", "Not confirmed in the listing.", "Not confirmed in the listing.")]
    [InlineData("Fully furnished", "Unfurnished; no sea view", "Not confirmed in the listing.", "there is no sea view.")]
    [InlineData("مفروشة وإطلالة على البحر", null, "Listed as furnished.", "mentions a sea view.")]
    public void ListingDetails_AnswersRequestedAmenitiesWithoutInventingFacts(string title, string? description, string furnishing, string view)
    {
        var match = new PropertyMatch(Guid.NewGuid(), "CD143282", title, "sale", "Apartment", "Batroun",
            260_000, "USD", null, 3, null, "https://agency.example/property/52265", 175);
        var selection = ListingDetailSelection.From(new UnderstoodRequest(null, null, null, null, null,
            DetailFields: ["furnished", "sea_view"]), "Is it furnished and does it have a sea view?");
        Assert.False(selection.IncludePhotos);
        var text = ListingDetailsText.Build(new PropertyDetails(match, description, 3, 175, []), ReplyLocale.English, selection.Fields);
        Assert.Contains("CD143282", text);
        Assert.Contains("Furnishing: " + furnishing, text);
        Assert.Contains("Sea view: " + (view.StartsWith("Not") ? view : view.StartsWith("mentions") ? "The listing " + view : "The listing says " + view), text);
        Assert.DoesNotContain("$260,000", text);
        Assert.DoesNotContain("https://", text);
        Assert.False(ReplyLanguage.HasArabic(text));
    }

    [Theory]
    [InlineData(ReplyLocale.Arabic, "العقار مفروش بحسب الإعلان", "إطلالة على البحر")]
    [InlineData(ReplyLocale.Arabizi, "mafrush 7asab l i3len", "etlele 3al ba7er")]
    public void ListingDetails_LocalizesAmenityEvidence(ReplyLocale locale, string furnishing, string view)
    {
        var match = new PropertyMatch(Guid.NewGuid(), "CD143282", "Fully furnished / Sea view", "sale", "Apartment", "Batroun",
            260_000, "USD", null, 3, null, null, 175);
        var text = ListingDetailsText.Build(new PropertyDetails(match, null, 3, 175, []), locale,
            new HashSet<string> { "furnished", "sea_view" });
        Assert.Contains(furnishing, text);
        Assert.Contains(view, text);
        Assert.Equal(locale == ReplyLocale.Arabic, ReplyLanguage.HasArabic(text));
    }

    [Theory]
    [InlineData("Unknown specific category", ReplyLocale.Arabic, "عقار للبيع")]
    [InlineData("منشأة خاصة", ReplyLocale.English, "Property for sale")]
    [InlineData("منشأة خاصة", ReplyLocale.Arabizi, "3a2ar lal be3")]
    public void UnmappedCardCategories_DoNotLeakTheWrongScript(string category, ReplyLocale locale, string expected)
    {
        var match = new PropertyMatch(Guid.NewGuid(), "CS2040", null, "sale", category, "Hamra, Beirut",
            100_000, "USD", null, null, null, null);
        Assert.Equal(expected, AutoReplies.CardTitle(match, locale));
        Assert.StartsWith(expected, AutoReplies.CarouselBody(match, locale));
    }

    [Theory]
    [InlineData(ReplyLocale.English, "Apartment for sale")]
    [InlineData(ReplyLocale.Arabic, "شقة للبيع")]
    [InlineData(ReplyLocale.Arabizi, "She2a lal be3")]
    public void CardTitle_UsesOneLanguage(ReplyLocale locale, string expected)
    {
        var match = new PropertyMatch(Guid.NewGuid(), "BD139473", "Long portal title", "sale", "Apartment", "Ras Maska, Koura",
            79_000, "USD", null, 3, null, null, 150);
        Assert.Equal(expected, AutoReplies.CardTitle(match, locale));
    }

    [Theory]
    [InlineData("Office Space", "Office for sale in Achrafieh", ReplyLocale.Arabizi, "Maktab lal be3")]
    [InlineData("Commercial", "Warehouse for sale in Hamra", ReplyLocale.Arabizi, "Mestawda3 lal be3")]
    [InlineData("Other", "Apartment for sale in Beirut", ReplyLocale.Arabizi, "She2a lal be3")]
    [InlineData("Shop / Retail", "Shop for sale", ReplyLocale.Arabic, "محل للبيع")]
    [InlineData("Commercial", "Office for sale", ReplyLocale.English, "Office for sale")]
    public void CardTitle_UsesSpecificPropertyType(string category, string title, ReplyLocale locale, string expected)
    {
        var match = new PropertyMatch(Guid.NewGuid(), "HJ142607", title, "sale", category, "Achrafieh, Beirut", 127_000, "USD", null, null, null, null, 70);
        Assert.Equal(expected, AutoReplies.CardTitle(match, locale));
        var body = AutoReplies.CarouselBody(match, locale);
        Assert.Equal(3, body.Split('\n').Length);
        Assert.Contains("REF HJ142607", body);
        Assert.Contains("$127,000", body);
        Assert.True(body.Length <= 160);
    }

    [Theory]
    [InlineData(false, "meta-interactive", null)]
    [InlineData(true, "meta-interactive", null)]
    [InlineData(true, "meta-button", null)]
    [InlineData(true, "zernio-postback", null)]
    [InlineData(true, "zernio-title", null)]
    [InlineData(false, "zernio-title", null)]
    [InlineData(true, "zernio-v2", null)]
    [InlineData(true, "zernio-picker-title", null)]
    [InlineData(true, "meta-list", null)]
    [InlineData(true, "zernio-picker-title", "english")]
    [InlineData(false, "meta-interactive", "arabic")]
    public async Task CarouselSelection_UsesTheExactSecondPropertyWithoutAi(bool visit, string format, string? currentLanguage)
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        (await SetAgentsAsync(agency, [new { code = "AB", name = "Ali", phone = "+9613111222" }, new { code = "CD", name = "Karim", phone = "+9613111223" }])).EnsureSuccessStatusCode();
        const string from = "96103555874";
        await ReceiveAsync(agency, Payload(phoneId, "wamid.action-in", from, "apartments in Beirut"));
        var (lead, _) = await ReadLeadAsync(agency, Normalized(from));
        var seeded = await InScopeAsync(agency.Id, async sp =>
        {
            var core = sp.GetRequiredService<CoreDbContext>();
            var db = sp.GetRequiredService<AssistantDbContext>();
            var now = _factory.Time.GetUtcNow();
            var source = new ListingSource { Id = Guid.NewGuid(), Name = "Selection test", Kind = ListingSourceKind.Website, CreatedAt = now };
            core.ListingSources.Add(source);
            if (currentLanguage is not null)
            {
                var currentLead = await db.Leads.SingleAsync(l => l.Id == lead.Id);
                currentLead.WantsJson = JsonSerializer.Serialize(new { _language = currentLanguage });
            }
            var references = new[] { "AB123", "CD456" };
            var cards = new List<LeadMessage>();
            var listingIds = new List<Guid>();
            var batchId = Guid.NewGuid();
            for (var i = 0; i < references.Length; i++)
            {
                var reference = references[i];
                var listingId = Guid.NewGuid();
                var url = $"https://agency.example/{reference}";
                core.Listings.Add(new Listing
                {
                    Id = listingId, Vertical = "real_estate", Ref = reference, Status = ListingStatus.Active, DealType = "sale", Category = "Apartment",
                    Title = "Apartment for sale", Location = i == 0 ? "Achrafieh" : "Hamra", PriceAmount = 200_000, PriceCurrency = "USD",
                    ContentHash = Guid.NewGuid().ToString("N"), FirstSeenAt = now, LastSeenAt = now, UpdatedAt = now,
                });
                core.SourceListings.Add(new SourceListing { Id = Guid.NewGuid(), SourceId = source.Id, ExternalId = reference, ListingId = listingId, SourceUrl = url, FirstSeenAt = now, LastSeenAt = now });
                db.LeadMatches.Add(new LeadMatch { Id = Guid.NewGuid(), LeadId = lead.Id, ListingId = listingId, Position = i + 1 });
                var card = new LeadMessage
                {
                    Id = Guid.NewGuid(), LeadId = lead.Id, Side = MessageSide.Team, Automated = true, CreatedAt = now,
                    ExternalId = $"carousel:{batchId:N}:{i}", Text = $"Apartment for sale\nREF {reference}",
                    ButtonUrl = url, ButtonLabel = format == "zernio-title" ? "Shuf l 3a2ar" : format == "zernio-picker-title" ? "Shuf details" : "View listing", MediaUrl = $"https://cdn.example.com/{reference}.jpg",
                };
                db.LeadMessages.Add(card);
                cards.Add(card);
                listingIds.Add(listingId);
            }
            await core.SaveChangesAsync();
            await db.SaveChangesAsync();
            return (CardId: cards[1].Id, ListingId: listingIds[1]);
        });
        var actionId = CarouselActions.Id(seeded.CardId, visit);
        if (format.StartsWith("meta", StringComparison.Ordinal))
        {
            object callback = format == "meta-button"
                ? new { id = "wamid.action-choice", from, type = "button", button = new { payload = actionId, text = "Request visit" } }
                : format == "meta-list"
                    ? new { id = "wamid.action-choice", from, type = "interactive", interactive = new
                        { type = "list_reply", list_reply = new { id = actionId, title = "Request visit CD456" } } }
                    : new { id = "wamid.action-choice", from, type = "interactive", interactive = new
                        { type = "button_reply", button_reply = new { id = actionId, title = visit ? "Request visit" : "View details" } } };
            var interactive = JsonSerializer.Serialize(new
            {
                entry = new[] { new { changes = new[] { new { value = new
                {
                    metadata = new { phone_number_id = phoneId },
                    messages = new[] { callback },
                } } } } },
            });
            await ReceiveAsync(agency, interactive);
        }
        else
        {
            // Exercise the actual provider parser and shared inbound job. For the observed failure, the webhook has
            // only the visible action text, with no interactive ID at all; the property REF travels in that label.
            var title = CarouselActions.Title(seeded.CardId, "CD456", ReplyLocale.Arabizi, visit);
            object callback = format == "zernio-v2"
                ? new { type = "message.received", data = new
                    { @object = new { id = "wamid.action-choice", accountId = "a1", conversationId = "c1", platform = "whatsapp", direction = "incoming",
                        message = "Request visit", senderId = from, metadata = new { buttonPayload = actionId } } } }
                : new { @event = "message.received", account = new { accountId = "a1" },
                    message = new { id = "wamid.action-choice", conversationId = "c1", platform = "whatsapp", direction = "incoming",
                        sender = new { id = from }, text = format is "zernio-title" or "zernio-picker-title" ? title : "Request visit",
                        metadata = format == "zernio-postback" ? new { postbackPayload = actionId } : null } };
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(callback));
            var inbound = ZernioPayload.Parse(doc.RootElement)!.Message!;
            await InScopeAsync(agency.Id, sp => sp.GetRequiredService<WhatsAppInboundHandler>().ProcessAsync(inbound, 0, _ => { }, default));
            _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
        }
        var (_, messages) = await ReadLeadAsync(agency, Normalized(from));
        var selected = messages.Single(m => m.ExternalId == "wamid.action-choice");
        Assert.Contains("REF CD456", selected.Text);
        await InScopeAsync(agency.Id, async sp =>
        {
            var core = sp.GetRequiredService<CoreDbContext>();
            var job = await core.Jobs.SingleAsync(j => j.IdempotencyKey == $"assistant-find:{selected.Id:N}:wa");
            var payload = JsonSerializer.Deserialize<FindMatches>(job.Payload, JsonDefaults.Options)!;
            Assert.Equal(new CarouselSelection(seeded.CardId, visit), payload.CardSelection);
            await sp.GetRequiredService<FindMatchesHandler>().HandleAsync(payload with { ShowTyping = false }, new JobContext(Guid.NewGuid(), FindMatchesHandler.JobType, agency.Id, 1, 3), default);
            if (visit)
            {
                var alertJob = await core.Jobs.SingleAsync(j => j.IdempotencyKey == $"assistant-agent-alert:{lead.Id:N}:listing:{seeded.ListingId:N}");
                var alert = JsonSerializer.Deserialize<AgentAlert>(alertJob.Payload, JsonDefaults.Options)!;
                Assert.Equal("CD", alert.AgentCode);
                Assert.Equal("CD456", alert.Reference);
                Assert.Equal(seeded.ListingId, alert.ListingId);
            }
            return 0;
        });
        var (after, all) = await ReadLeadAsync(agency, Normalized(from));
        Assert.Equal(visit, after.HandedOff);
        var reply = all.Last(m => m.Side == MessageSide.Team).Text;
        var expectedLocale = currentLanguage is not null ? ReplyLanguage.From(currentLanguage)
            : format is "zernio-title" or "zernio-picker-title" ? ReplyLocale.Arabizi : ReplyLocale.English;
        if (visit) Assert.Equal(expectedLocale.Pick(AutoReplies.VisitEn, AutoReplies.VisitAr, AutoReplies.VisitArabizi), reply);
        else
        {
            Assert.Contains("https://agency.example/CD456", reply);
            Assert.Contains(expectedLocale.Pick("Apartment for sale", "شقة للبيع", "She2a lal be3"), reply);
        }
        if (currentLanguage is not null)
        {
            using var state = JsonDocument.Parse(after.WantsJson!);
            Assert.Equal(currentLanguage, state.RootElement.GetProperty("_language").GetString());
        }
    }

    [Fact]
    public async Task AVisitRequest_IsHandedToAPerson_WithAShortNotice()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await ReceiveAsync(agency, Payload(phoneId, "wamid.d", "96103555444", "can I visit it tomorrow?"));
        var (lead, messages) = await ReadLeadAsync(agency, "+9613555444");
        _factory.Ai.Answer(JsonSerializer.Serialize(new { intent = "visit", dealType = (string?)null, category = (string?)null, area = (string?)null, maxPrice = (long?)null, bedrooms = (int?)null }));

        await InScopeAsync(agency.Id, sp => sp.GetRequiredService<FindMatchesHandler>()
            .HandleAsync(new FindMatches(lead.Id, messages[0].Id), new JobContext(Guid.NewGuid(), FindMatchesHandler.JobType, agency.Id, 1, 3), default).ContinueWith(_ => 0));

        var (after, all) = await ReadLeadAsync(agency, "+9613555444");
        Assert.Equal((true, LeadStatus.Waiting, "visit"), (after.HandedOff, after.Status, after.HandOffReason));
        Assert.Equal(AutoReplies.VisitEn, all.Single(m => m.Side == MessageSide.Team).Text);
    }

    [Fact]
    public async Task OptingOut_StopsAutomaticMessages_AndStartBringsThemBack()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await ReceiveAsync(agency, Payload(phoneId, "wamid.e1", "96103555555", "STOP"));
        Assert.True((await ReadLeadAsync(agency, "+9613555555")).Lead.OptedOut);
        Assert.Equal(LeadSearchState.None, (await ReadLeadAsync(agency, "+9613555555")).Lead.SearchState);

        await ReceiveAsync(agency, Payload(phoneId, "wamid.e2", "96103555555", "start"));

        Assert.False((await ReadLeadAsync(agency, "+9613555555")).Lead.OptedOut);
    }

    [Fact]
    public async Task APicture_IsHandedToAPerson()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);

        await ReceiveAsync(agency, Payload(phoneId, "wamid.f", "96103555666", null, "image"));

        var (lead, messages) = await ReadLeadAsync(agency, "+9613555666");
        Assert.True(lead.HandedOff);
        Assert.Single(messages); // flagged for staff, and nothing is sent to the lead
    }

    private sealed class FakeSpeech(string? words) : ISpeechTranscriber
    {
        public Task<string> TranscribeAsync(Stream audio, string contentType, CancellationToken cancellationToken) =>
            words is null ? throw new SpeechUnavailableException("rejected", false, "no") : Task.FromResult(words);
    }

    private async Task ReceiveVoiceAsync(TestAgency agency, string phoneId, string wamid, string from, FakeChannel channel, ISpeechTranscriber speech)
    {
        var body = JsonSerializer.Serialize(new
        {
            entry = new[] { new { changes = new[] { new { value = new
            {
                metadata = new { phone_number_id = phoneId },
                messages = new[] { new { id = wamid, from, type = "audio", audio = new { id = "media-1", voice = true } } },
            } } } } },
        });
        var key = StorageKeys.For(agency.Id, "assistant", "whatsapp", $"{Guid.NewGuid():N}.json");
        await InScopeAsync(agency.Id, async sp =>
        {
            await sp.GetRequiredService<IObjectStorage>().PutAsync(key, new MemoryStream(Encoding.UTF8.GetBytes(body)), "application/json", default);
            var handler = ActivatorUtilities.CreateInstance<WhatsAppInboundHandler>(sp, channel, speech);
            await handler.HandleAsync(new WhatsAppInbound(key), new JobContext(Guid.NewGuid(), WhatsAppInboundHandler.JobType, agency.Id, 1, 3), default);
            return 0;
        });
        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
    }

    [Fact]
    public async Task AVoiceNote_IsReadAsText_AndTheNormalFlowFollows()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        var channel = new FakeChannel { Media = new InboundMedia([1, 2, 3], "audio/ogg") };

        await ReceiveVoiceAsync(agency, phoneId, "wamid.v1", "96103555887", channel, new FakeSpeech("bde she2a lal ajar b dbaye"));

        var (lead, messages) = await ReadLeadAsync(agency, "+9613555887");
        var said = messages.Single(m => m.Side == MessageSide.Lead);
        Assert.Equal(("bde she2a lal ajar b dbaye", true), (said.Text, said.Transcribed));
        Assert.Equal((LeadSearchState.Searching, false), (lead.SearchState, lead.HandedOff));
    }

    [Fact]
    public async Task AVoiceNoteThatCantBeRead_AsksForText_WithoutAHandOver()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);

        await ReceiveVoiceAsync(agency, phoneId, "wamid.v2", "96103555888", new FakeChannel { Media = new InboundMedia([1], "audio/ogg") }, new FakeSpeech(null));
        await ReceiveVoiceAsync(agency, phoneId, "wamid.v3", "96103555889", new FakeChannel(), new FakeSpeech("never used"));

        foreach (var number in new[] { "+9613555888", "+9613555889" })
        {
            var (lead, messages) = await ReadLeadAsync(agency, number);
            Assert.False(lead.HandedOff);
            Assert.Equal(AutoReplies.VoiceFailed, messages.Single(m => m.Side == MessageSide.Team).Text);
            Assert.Equal("[voice note could not be transcribed]", messages.Single(m => m.Side == MessageSide.Lead).Text);
        }
    }

    [Fact]
    public async Task AfterAHandOver_TheLeadIsStillAnswered_UntilAPersonReplies_ThenBaytReelStaysSilent()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await ReceiveAsync(agency, Payload(phoneId, "wamid.g1", "96103555777", null, "image"));

        // BaytReel's own hand-over doesn't silence the chat: a later message is searched again.
        await ReceiveAsync(agency, Payload(phoneId, "wamid.g2", "96103555777", "hello again"));
        var (lead, messages) = await ReadLeadAsync(agency, "+9613555777");
        Assert.Equal(("unsupported_message", LeadSearchState.Searching), (lead.HandOffReason, lead.SearchState));
        Assert.Equal(0, messages.Count(m => m.Side == MessageSide.Team)); // no notice to the lead

        // Once a person has replied on the chat, nothing new is searched or sent.
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<AssistantDbContext>();
            var row = await db.Leads.SingleAsync(l => l.Id == lead.Id);
            row.HandOffReason = "staff";
            row.SearchState = LeadSearchState.Done;
            await db.SaveChangesAsync();
            return 0;
        });
        await ReceiveAsync(agency, Payload(phoneId, "wamid.g3", "96103555777", "anyone there?"));
        var (after, all) = await ReadLeadAsync(agency, "+9613555777");
        Assert.Equal((LeadStatus.Waiting, LeadSearchState.Done), (after.Status, after.SearchState));
        Assert.Equal(0, all.Count(m => m.Side == MessageSide.Team));
    }

    [Fact]
    public async Task AfterAVisitHandOver_NormalQuestionsStillGetAnswers_AndTheNoticeIsNotRepeated()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await AskAsync(agency, phoneId, "wamid.m1", "96103555886", "can I visit tomorrow?", Understood("visit"), "ok");

        // A normal question afterwards is answered.
        var (lead, messages) = await AskAsync(agency, phoneId, "wamid.m2", "96103555886", "apartment in Hamra", Understood("search", area: "Hamra"));
        Assert.Equal(("visit", 2), (lead.HandOffReason, messages.Count(m => m.Side == MessageSide.Team)));

        // Asking for a visit again says nothing more: the team has it.
        var (_, again) = await AskAsync(agency, phoneId, "wamid.m3", "96103555886", "so can we visit?", Understood("visit"), "ok");
        Assert.Equal(2, again.Count(m => m.Side == MessageSide.Team));
    }

    [Fact]
    public async Task TheHandOffNotice_FollowsTheLeadsScript_LatinLettersForArabizi_ArabicLettersForArabic()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);

        var (lead, messages) = await AskAsync(agency, phoneId, "wamid.k1", "96103555884", "badde zour el she2a bokra", Understood("visit", "arabic"), "ok");

        Assert.Equal("visit", lead.HandOffReason);
        Assert.Equal(AutoReplies.VisitArabizi, messages.Single(m => m.Side == MessageSide.Team).Text);

        var (arabicLead, arabicMessages) = await AskAsync(agency, phoneId, "wamid.k2", "96103555885", "بدي شوف الشقة بكرا", Understood("visit", "arabic"), "ok");
        Assert.Equal("visit", arabicLead.HandOffReason);
        Assert.Equal(AutoReplies.VisitAr, arabicMessages.Single(m => m.Side == MessageSide.Team).Text);
    }

    [Fact]
    public async Task AShortFollowUp_InAnOngoingChat_ContinuesTheSearch_AndIsNotHandedOver()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await AskAsync(agency, phoneId, "wamid.l1", "96103555885", "house for rent in Kfarmelki", Understood("search", area: "Kfarmelki"));

        var (lead, messages) = await AskAsync(agency, phoneId, "wamid.l2", "96103555885", "tayeb bisayda?", Understood("chat", "arabic"));

        Assert.False(lead.HandedOff);
        Assert.Equal(2, messages.Count(m => m.Side == MessageSide.Team));
    }

    [Fact]
    public async Task TheClosingLine_IsSentOnce_WhenTheLeadWrapsUp_AfterSeeingListings_AndNeverAgain()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<CoreDbContext>();
            var now = DateTimeOffset.UtcNow;
            db.Listings.Add(new Listing
            {
                Id = Guid.NewGuid(), Vertical = "real_estate", Ref = "CL1", Status = ListingStatus.Active, DealType = "sale", Category = "Apartment",
                Title = "Apartment in Zalka", PriceAmount = 200_000, PriceCurrency = "USD", Location = "Zalka, Metn",
                ContentHash = Guid.NewGuid().ToString("N"), FirstSeenAt = now, LastSeenAt = now, UpdatedAt = now,
                Attributes = new() { ["bedrooms"] = JsonSerializer.SerializeToElement(2) },
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var (afterList, listed) = await AskAsync(agency, phoneId, "wamid.c1", "96103555706", "apartment for sale in Zalka",
            new { intent = "search", language = "english", dealType = "sale", category = "Apartment", area = "Zalka", maxPrice = 250_000L, bedrooms = 2 }, "Here is CL1.");
        Assert.DoesNotContain(listed, m => m.Text == AutoReplies.ClosingEn);
        Assert.False(afterList.ClosingSent);

        var (afterThanks, thanked) = await AskAsync(agency, phoneId, "wamid.c2", "96103555706", "thanks, ok",
            new { intent = "thanks", language = "english", dealType = (string?)null, category = (string?)null, area = (string?)null, maxPrice = (long?)null, bedrooms = (int?)null });
        Assert.True(afterThanks.ClosingSent);
        Assert.Equal(1, thanked.Count(m => m.Text == AutoReplies.ClosingEn));

        var (_, again) = await AskAsync(agency, phoneId, "wamid.c3", "96103555706", "ok thanks again",
            new { intent = "thanks", language = "english", dealType = (string?)null, category = (string?)null, area = (string?)null, maxPrice = (long?)null, bedrooms = (int?)null });
        Assert.Equal(1, again.Count(m => m.Text == AutoReplies.ClosingEn));
    }

    private static object Wants(string intent, string? deal = null, string? category = null, string? area = null, long? price = null, int? bedrooms = null, string language = "english") =>
        new { intent, language, dealType = deal, category, area, maxPrice = price, bedrooms };

    [Fact]
    public async Task WithOnlyPartOfTheDetailsAndNothingFound_TheAssistantAsksForTheRest_WithoutEchoingOrPromisingACheck()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);

        var (_, messages) = await AskAsync(agency, phoneId, "wamid.n1", "96103555707", "I want a house in saida", Wants("search", category: "House", area: "Saida"));

        var reply = messages.Last(m => m.Side == MessageSide.Team).Text;
        Assert.Contains("buy or rent", reply);
        Assert.Contains("bedrooms", reply);
        Assert.Contains("budget", reply);
        Assert.DoesNotContain("team will check", reply);
        Assert.DoesNotContain("Saida", reply);
        Assert.DoesNotContain("house", reply, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AnOpenBudget_QualifiesTheLead_AndThanksDoesNotSearchAgain()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        const string from = "96103555733";
        var initial = await AskAsync(agency, phoneId, "wamid.open1", from, "bde she2a lal be3 b Batroun 3 nom",
            Wants("search", "sale", "Apartment", "Batroun", bedrooms: 3, language: "arabic"));
        Assert.Contains("budget", initial.Messages.Last(m => m.Side == MessageSide.Team).Text);

        // Even a misclassified neutral "Open" directly answers the one remaining budget question.
        var opened = await AskAsync(agency, phoneId, "wamid.open2", from, "Open", Understood("greeting"));
        var wants = JsonSerializer.Deserialize<LeadWants>(opened.Lead.WantsJson!, JsonDefaults.Options)!;
        Assert.Null(wants.MaxPrice);
        Assert.True(wants.IsUnrestricted("budget"));
        Assert.Empty(NoResultReplies.Missing(wants));
        Assert.Equal(NoResultReplies.TeamWillCheckArabizi, opened.Messages.Last(m => m.Side == MessageSide.Team).Text);

        var thanked = await AskAsync(agency, phoneId, "wamid.open3", from, "Shukran", Understood("thanks", "arabic"));
        Assert.Equal("3afwan, bi ayya wa2et!", thanked.Messages.Last(m => m.Side == MessageSide.Team).Text);
        var after = JsonSerializer.Deserialize<LeadWants>(thanked.Lead.WantsJson!, JsonDefaults.Options)!;
        Assert.True(after.IsUnrestricted("budget"));

        var budget = await AskAsync(agency, phoneId, "wamid.open4", from, "120k", Wants("search", price: 120_000));
        var final = JsonSerializer.Deserialize<LeadWants>(budget.Lead.WantsJson!, JsonDefaults.Options)!;
        Assert.Equal(120_000L, final.MaxPrice);
        Assert.False(final.IsUnrestricted("budget"));
        Assert.Equal("Batroun", final.Area);
        Assert.Equal(NoResultReplies.TeamWillCheckArabizi, budget.Messages.Last(m => m.Side == MessageSide.Team).Text);
    }

    [Fact]
    public async Task RapidMessages_AreReadTogetherByTheNewestJob()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        const string from = "96103555734";
        await ReceiveAsync(agency, Payload(phoneId, "wamid.batch1", from, "bde she2a lal be3"));
        await ReceiveAsync(agency, Payload(phoneId, "wamid.batch2", from, "b Batroun 3 nom"));
        await ReceiveAsync(agency, Payload(phoneId, "wamid.batch3", from, "max 200k"));
        var (lead, messages) = await ReadLeadAsync(agency, Normalized(from));

        await InScopeAsync(agency.Id, async sp =>
        {
            var handler = sp.GetRequiredService<FindMatchesHandler>();
            await handler.HandleAsync(new FindMatches(lead.Id, messages[0].Id),
                new JobContext(Guid.NewGuid(), FindMatchesHandler.JobType, agency.Id, 1, 3), default);
            return 0;
        });
        _factory.Ai.Answer(JsonSerializer.Serialize(Wants("search", "sale", "Apartment", "Batroun", 200_000, 3, "arabic")));
        await InScopeAsync(agency.Id, async sp =>
        {
            await sp.GetRequiredService<FindMatchesHandler>().HandleAsync(new FindMatches(lead.Id, messages[^1].Id),
                new JobContext(Guid.NewGuid(), FindMatchesHandler.JobType, agency.Id, 1, 3), default);
            return 0;
        });
        var request = JsonSerializer.Serialize(_factory.Ai.Requests.ToArray().Last());
        Assert.Contains("pending_lead_messages", request);
        Assert.Contains("bde she2a lal be3", request);
        Assert.Contains("b Batroun 3 nom", request);
        Assert.Contains("max 200k", request);
        var (saved, all) = await ReadLeadAsync(agency, Normalized(from));
        Assert.Equal(new LeadWants("sale", "Apartment", "Batroun", 200_000, 3),
            JsonSerializer.Deserialize<LeadWants>(saved.WantsJson!, JsonDefaults.Options));
        Assert.Single(all, m => m.Side == MessageSide.Team);
    }

    [Fact]
    public async Task WithEverythingKnownAndNothingFound_TheAssistantSaysTheTeamWillCheck_OnlyThen()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);

        var (_, messages) = await AskAsync(agency, phoneId, "wamid.n2", "96103555708", "house for rent in saida, 3 bedrooms, 1000",
            Wants("search", "rent", "House", "Saida", 1000, 3));

        Assert.Contains(messages, m => m.Side == MessageSide.Team && m.Text.EndsWith(NoResultReplies.TeamWillCheckEn));
    }

    [Fact]
    public void TheQuestionsForMissingDetails_AreFixedText_InTheLeadsLanguage()
    {
        Assert.Equal(["deal", "bedrooms", "budget"], NoResultReplies.Missing(new LeadWants(null, "House", "Saida", null, null)));
        Assert.Equal(["deal", "area", "budget"], NoResultReplies.Missing(new LeadWants(null, null, null, null, 2))); // bedrooms imply a home: the kind is not asked
        Assert.Equal(["deal", "category", "area", "bedrooms", "budget"], NoResultReplies.Missing(new LeadWants(null, null, null, null, null)));
        Assert.DoesNotContain("bedrooms", NoResultReplies.Missing(new LeadWants("sale", "Land", "Saida", null, null)));
        Assert.Equal("How many bedrooms?", NoResultReplies.Ask(["bedrooms"], false));
        Assert.Equal("How many bedrooms do you need?", NoResultReplies.Ask(["bedrooms"], false, 1));
        Assert.Equal("كم غرفة نوم بدك؟", NoResultReplies.Ask(["bedrooms"], true));
        Assert.Equal("A few quick things so I can help: buy or rent, how many bedrooms and your budget?", NoResultReplies.Ask(["deal", "bedrooms", "budget"], false));
    }

    [Theory]
    [InlineData("hi kefak", "arabizi", "Mneeh el hamdella")]
    [InlineData("marhaba kifik", "arabizi", "Mneeh el hamdella")]
    [InlineData("مرحبا كيفك", "arabic", "منيح الحمدلله")]
    [InlineData("hi, how are you?", "english", "Doing great, thanks! And you?")]
    public async Task AGreetingWithHowAreYou_IsAnsweredInKind_BeforeTheUsualQuestions(string hello, string language, string expected)
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        var from = $"961035{Random.Shared.Next(10000, 99999)}";

        var (_, messages) = await AskAsync(agency, phoneId, $"wamid.g{from}", from, hello, Understood("greeting", language));

        var reply = messages.Single(m => m.Side == MessageSide.Team).Text;
        Assert.StartsWith(expected, reply);
        Assert.Contains(language == "english" ? "what you're looking for" : language == "arabizi" ? "sho 3am tdawwer" : "شو بتدور عليه", reply);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TypingIndicator_IsBestEffort_AndDoesNotPreventTheAssistantReply(bool fail)
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        const string from = "96103555719";
        await ReceiveAsync(agency, Payload(phoneId, "wamid.typing", from, "hi"));
        var (lead, messages) = await ReadLeadAsync(agency, Normalized(from));
        var channel = new FakeChannel { FailTyping = fail };
        _factory.Ai.Answer(JsonSerializer.Serialize(Understood("greeting")));
        await InScopeAsync(agency.Id, async sp =>
        {
            var handler = ActivatorUtilities.CreateInstance<FindMatchesHandler>(sp, channel);
            await handler.HandleAsync(new FindMatches(lead.Id, messages.Single().Id, ShowTyping: true),
                new JobContext(Guid.NewGuid(), FindMatchesHandler.JobType, agency.Id, 1, 3), default);
            return 0;
        });
        Assert.Equal("wamid.typing", Assert.Single(channel.Typing));
        var (_, after) = await ReadLeadAsync(agency, Normalized(from));
        Assert.Single(after, m => m.Side == MessageSide.Team);
    }

    [Theory]
    [InlineData("hi", "english", "Mahmoud Hussein", "Hi Mahmoud!")]
    [InlineData("مرحبا", "arabic", "محمود حسين", "أهلًا محمود!")]
    [InlineData("marhaba", "arabizi", "Mahmoud Hussein", "Ahla Mahmoud!")]
    public async Task ProfileName_IsStoredAndUsedOncePerSession(string hello, string language, string profileName, string expected)
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        const string from = "96103555715";

        var (lead, first) = await AskAsync(agency, phoneId, "wamid.name1", from, hello, Understood("greeting", language), profileName: profileName);
        Assert.Equal(profileName, lead.Name);
        Assert.StartsWith(expected, first.Single(m => m.Side == MessageSide.Team).Text);

        var (same, second) = await AskAsync(agency, phoneId, "wamid.name2", from, hello, Understood("greeting", language), profileName: "Other Person");
        Assert.Equal(profileName, same.Name);
        Assert.DoesNotContain(expected, second.Last(m => m.Side == MessageSide.Team).Text);
        await CloseAsync(agency, lead.Id);
        await ReceiveAsync(agency, Payload(phoneId, "wamid.name3", from, hello));
        var fresh = (await LeadsOfAsync(agency, Normalized(from))).Last();
        Assert.Equal(profileName, fresh.Name);
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<AssistantDbContext>();
            var inbound = await db.LeadMessages.AsNoTracking().SingleAsync(m => m.LeadId == fresh.Id);
            _factory.Ai.Answer(JsonSerializer.Serialize(Understood("greeting", language)));
            await sp.GetRequiredService<FindMatchesHandler>().HandleAsync(new FindMatches(fresh.Id, inbound.Id),
                new JobContext(Guid.NewGuid(), FindMatchesHandler.JobType, agency.Id, 1, 3), default);
            return 0;
        });
        var third = await InScopeAsync(agency.Id, sp => sp.GetRequiredService<AssistantDbContext>().LeadMessages.AsNoTracking()
            .SingleAsync(m => m.LeadId == fresh.Id && m.Side == MessageSide.Team));
        Assert.Contains(CustomerGreeting.FirstName(profileName)!, third.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Unknown")]
    [InlineData("+96103555715")]
    [InlineData("🙋")]
    [InlineData("Bad\nName")]
    public void UnusableProfileNames_FallBackToTheOrdinaryGreeting(string? name)
    {
        Assert.Null(CustomerGreeting.ProfileName(name));
        Assert.Equal("Welcome!", CustomerGreeting.Personalize("Welcome!", CustomerGreeting.ProfileName(name), ReplyLocale.English));
    }

    [Fact]
    public async Task FirstDirectRequest_UsesNameWithoutDiscardingQualification()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        var (_, messages) = await AskAsync(agency, phoneId, "wamid.name4", "96103555716", "Apartment for sale in Beirut",
            new { intent = "search", language = "english", dealType = "sale", category = "Apartment", area = "Beirut", maxPrice = (long?)null, bedrooms = (int?)null },
            profileName: "Mahmoud Hussein");
        var reply = messages.Single(m => m.Side == MessageSide.Team).Text;
        Assert.StartsWith("Hi Mahmoud!", reply);
        Assert.Contains("bedrooms", reply);
        Assert.Contains("budget", reply);
    }

    [Fact]
    public async Task APlainGreeting_GetsNoSmallTalk_AndSmallTalkIsNotRepeated()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);

        var (_, first) = await AskAsync(agency, phoneId, "wamid.g1", "96103555709", "hi", Understood("greeting"));
        Assert.StartsWith("Welcome!", first.Single(m => m.Side == MessageSide.Team).Text);

        var (_, second) = await AskAsync(agency, phoneId, "wamid.g2", "96103555709", "kifak?", Understood("greeting", "arabic"));
        Assert.DoesNotContain(second.Where(m => m.Side == MessageSide.Team), m => m.Text.Contains("Mneeh"));
    }

    [Fact]
    public async Task AskingIfItIsABot_GetsAnHonestAnswer_AndIsNotHandedOver()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);

        var (lead, messages) = await AskAsync(agency, phoneId, "wamid.b1", "96103555710", "are you a real person or a bot?", Understood("identity"));

        Assert.False(lead.HandedOff);
        var reply = messages.Single(m => m.Side == MessageSide.Team).Text;
        Assert.Contains("virtual assistant, not a person", reply);
        Assert.DoesNotContain("Bayt", reply, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ANewSessionAfterAClosedDeal_SaysSo_ToTheLeadAndToStaff()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        var (first, firstMessages) = await AskAsync(agency, phoneId, "wamid.ns0", "96103555711", "hi", Understood("greeting"));
        Assert.False(firstMessages.Single(m => m.Side == MessageSide.Lead).NewSession);
        await CloseAsync(agency, first.Id);

        await ReceiveAsync(agency, Payload(phoneId, "wamid.ns1", "96103555711", "hi"));
        var fresh = (await LeadsOfAsync(agency, "+9613555711")).Last();
        var storedMessages = await InScopeAsync(agency.Id, sp => sp.GetRequiredService<AssistantDbContext>().LeadMessages.AsNoTracking().Where(m => m.LeadId == fresh.Id).ToListAsync());
        Assert.True(storedMessages.Single().NewSession);
        _factory.Ai.Answer(JsonSerializer.Serialize(Understood("greeting")));
        await InScopeAsync(agency.Id, sp => sp.GetRequiredService<FindMatchesHandler>()
            .HandleAsync(new FindMatches(fresh.Id, storedMessages.Single().Id), new JobContext(Guid.NewGuid(), FindMatchesHandler.JobType, agency.Id, 1, 3), default).ContinueWith(_ => 0));

        var reply = (await InScopeAsync(agency.Id, sp => sp.GetRequiredService<AssistantDbContext>().LeadMessages.AsNoTracking().Where(m => m.LeadId == fresh.Id && m.Side == MessageSide.Team).ToListAsync())).Single();
        Assert.StartsWith(AutoReplies.FreshStartEn, reply.Text);
        Assert.Contains("what you're looking for", reply.Text);
        var shown = await agency.Owner.GetFromJsonAsync<LeadResponse>($"/api/assistant/leads/{fresh.Id}", JsonDefaults.Options);
        Assert.True(shown!.Messages.First().NewSession);
    }

    [Fact]
    public async Task ANewSessionAfterALongSilence_IsMarkedForStaff_ButABrandNewLeadIsNot()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await ReceiveAsync(agency, Payload(phoneId, "wamid.ns2", "96103555712", "hello"));
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<AssistantDbContext>();
            (await db.Leads.SingleAsync()).LastActivityAt -= FindMatchesHandler.ConversationWindow + TimeSpan.FromHours(1);
            await db.SaveChangesAsync();
            return 0;
        });

        await ReceiveAsync(agency, Payload(phoneId, "wamid.ns3", "96103555712", "hello again"));

        var (_, messages) = await ReadLeadAsync(agency, "+9613555712");
        Assert.Equal([false, true], messages.Where(m => m.Side == MessageSide.Lead).Select(m => m.NewSession));
    }

    private async Task SetAssistantNameAsync(TestAgency agency, string? name)
    {
        var response = await agency.Owner.PutAsJsonAsync("/api/assistant/settings", new { assistantName = name });
        response.EnsureSuccessStatusCode();
    }

    [Theory]
    [InlineData("shu esmak?", "arabizi", "Ana Nour, el mosa3ed el iftiradi la ")]
    [InlineData("شو اسمك؟", "arabic", "أنا Nour، المساعد الافتراضي لـ")]
    [InlineData("what's your name?", "english", "I'm Nour, ")]
    public async Task AskedItsName_TheAssistantAnswersWithTheDefaultName_AndTheTruth_ThenTheUsualQuestions(string question, string language, string start)
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await SetAssistantNameAsync(agency, null);
        var from = $"961035{Random.Shared.Next(10000, 99999)}";

        var (lead, messages) = await AskAsync(agency, phoneId, $"wamid.nm{from}", from, question, Understood("other", language));

        var reply = messages.Single(m => m.Side == MessageSide.Team).Text;
        Assert.StartsWith(start, reply);
        Assert.Contains(language == "english" ? "what you're looking for" : language == "arabizi" ? "sho 3am tdawwer" : "شو بتدور عليه", reply);
        Assert.DoesNotContain("Bayt", reply, StringComparison.OrdinalIgnoreCase);
        Assert.False(lead.HandedOff);
    }

    [Fact]
    public async Task TheAgencyCanChooseTheAssistantsName_AndTheReplyNamesTheAgency()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await SetAssistantNameAsync(agency, "  Layla ");
        var settings = await agency.Owner.GetFromJsonAsync<BaytReel.Assistant.Settings.SettingsResponse>("/api/assistant/settings", JsonDefaults.Options);
        Assert.Equal("Layla", settings!.AssistantName);

        var (_, messages) = await AskAsync(agency, phoneId, "wamid.nm2", "96103555713", "what is your name", Understood("chat"));

        var reply = messages.Single(m => m.Side == MessageSide.Team).Text;
        Assert.StartsWith("I'm Layla, ", reply);
        Assert.Contains("virtual assistant", reply);
        Assert.DoesNotContain("Nour", reply);
    }

    [Fact]
    public void TheDefaultAssistantName_HasNoBrandWordInIt()
    {
        Assert.Equal("Nour", BaytReel.Assistant.Settings.AssistantSettings.DefaultAssistantName);
        Assert.DoesNotContain("bayt", BaytReel.Assistant.Settings.AssistantSettings.DefaultAssistantName, StringComparison.OrdinalIgnoreCase);
    }

    private Task SeedZalkaAsync(TestAgency agency, string reference) =>
        SeedSearchListingAsync(agency, reference, "Zalka, Metn", "sale", "Apartment", 200_000, 2);

    private async Task SeedSearchListingAsync(TestAgency agency, string reference, string location, string deal, string category, long price, int bedrooms)
    {
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<CoreDbContext>();
            var now = DateTimeOffset.UtcNow;
            db.Listings.Add(new Listing
            {
                Id = Guid.NewGuid(), Vertical = "real_estate", Ref = reference, Status = ListingStatus.Active, DealType = deal, Category = category,
                Title = $"{category} in {location}", PriceAmount = price, PriceCurrency = "USD", Location = location,
                PricePeriod = deal == "rent" ? PricePeriod.Monthly : null,
                ContentHash = Guid.NewGuid().ToString("N"), FirstSeenAt = now, LastSeenAt = now, UpdatedAt = now,
                Attributes = new() { ["bedrooms"] = JsonSerializer.SerializeToElement(bedrooms) },
            });
            await db.SaveChangesAsync();
            return 0;
        });
    }

    [Fact]
    public async Task HamraSearch_DoesNotSendQornetElHamra_EvenAfterACorrection()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await SeedSearchListingAsync(agency, "QH1001", "Qornet El Hamra, Metn", "sale", "Apartment", 150_000, 3);
        await SeedSearchListingAsync(agency, "QH1002", "Qornet El Hamra, Metn", "sale", "Apartment", 250_000, 3);
        const string from = "96103555817";

        var initial = await AskAsync(agency, phoneId, "wamid.hamra1", from, "Three bedroom apartment to buy in Hamra, max 250k",
            Wants("search", "sale", "Apartment", "Hamra", 250_000, 3));
        Assert.EndsWith(NoResultReplies.TeamWillCheckEn, Assert.Single(initial.Messages, m => m.Side == MessageSide.Team).Text);
        Assert.Equal(0, await InScopeAsync(agency.Id, sp => sp.GetRequiredService<AssistantDbContext>().LeadMatches.CountAsync(m => m.LeadId == initial.Lead.Id)));

        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
        var corrected = await AskAsync(agency, phoneId, "wamid.hamra2", from, "No, Hamra Beirut, not Qornet El Hamra. Same budget and 3 bedrooms.",
            new { intent = "search", language = "english", area = "Hamra, Beirut", newSearch = false });
        Assert.Equal(new LeadWants("sale", "Apartment", "Hamra, Beirut", 250_000, 3),
            JsonSerializer.Deserialize<LeadWants>(corrected.Lead.WantsJson!, JsonDefaults.Options));
        Assert.EndsWith(NoResultReplies.TeamWillCheckEn, corrected.Messages.Last(m => m.Side == MessageSide.Team).Text);
        Assert.DoesNotContain(corrected.Messages, m => m.Side == MessageSide.Team && (m.Text.Contains("QH1001") || m.Text.Contains("QH1002")));
        Assert.Equal(0, await InScopeAsync(agency.Id, sp => sp.GetRequiredService<AssistantDbContext>().LeadMatches.CountAsync(m => m.LeadId == corrected.Lead.Id)));
    }

    [Theory]
    [InlineData("Batroun", "بدي شقة بمدينة البترون نفسها فقط", "Batroun Town")]
    [InlineData("Batroun", "I want an apartment in Batroun town only", "Batroun Town")]
    [InlineData("Batroun", "Bde she2a b madinet l Batroun bas", "Batroun Town")]
    [InlineData("Batroun City", "Apartments in the city", "Batroun Town")]
    [InlineData("Batroun", "Apartments in Batroun", "Batroun")]
    [InlineData("Batroun", "Not only in Batroun town; nearby villages are fine", "Batroun")]
    [InlineData("Batroun", "مش بس بمدينة البترون نفسها، بكل القضاء", "Batroun")]
    [InlineData("Wajh El Hajar", "Not Batroun town only; I want Wajh El Hajar", "Wajh El Hajar")]
    public void TownScope_KeepsOnlyExplicitlyRequestedTown(string area, string text, string expected)
        => Assert.Equal(expected, AreaNames.Resolve(area, text));

    [Fact]
    public async Task BatrounTownOnly_DoesNotReturnOtherDistrictListings_WhenModelDropsQualifier()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await SeedSearchListingAsync(agency, "BT9001", "Batroun Town, Batroun", "sale", "Apartment", 260_000, 3);
        await SeedSearchListingAsync(agency, "BT9002", "Other in Batroun, Batroun", "sale", "Apartment", 295_000, 3);
        const string from = "96103555873";

        // Reproduce the observed understanding mistake: the explicit town restriction gets reduced to the district.
        var strict = await AskAsync(agency, phoneId, "wamid.town1", from,
            "خلينا نبلش بحث جديد: بدي شقة للبيع بمدينة البترون نفسها فقط، ٣ غرف نوم، ميزانيتي ٣٠٠ ألف دولار. ما بدي مناطق ثانية.",
            Wants("search", "sale", "Apartment", "Batroun", 300_000, 3, "arabic"), "هيدي شقة بتناسب طلبك.");
        Assert.Equal(new LeadWants("sale", "Apartment", "Batroun Town", 300_000, 3),
            JsonSerializer.Deserialize<LeadWants>(strict.Lead.WantsJson!, JsonDefaults.Options));
        Assert.Contains(strict.Messages, m => m.Side == MessageSide.Team && CarouselActions.Reference(m.Text) == "BT9001");
        Assert.DoesNotContain(strict.Messages, m => m.Side == MessageSide.Team && CarouselActions.Reference(m.Text) == "BT9002");

        _factory.Time.Advance(TimeSpan.FromMilliseconds(20));
        var broadened = await AskAsync(agency, phoneId, "wamid.town2", from,
            "طيب بكل قضاء البترون، القرى كمان مقبولة.",
            new { intent = "search", language = "arabic", area = "Batroun", newSearch = false }, "في خيارات تانية.");
        Assert.Equal(new LeadWants("sale", "Apartment", "Batroun", 300_000, 3),
            JsonSerializer.Deserialize<LeadWants>(broadened.Lead.WantsJson!, JsonDefaults.Options));
        Assert.Contains(broadened.Messages, m => m.Side == MessageSide.Team && CarouselActions.Reference(m.Text) == "BT9002");
    }

    [Fact]
    public async Task WhatsAppSearch_RespectsAllCriteria_AndOnlyBroadensWhenTheLeadAsks()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await SeedSearchListingAsync(agency, "WQ1001", "Achrafieh, Beirut", "rent", "Apartment", 5_000, 4);
        await SeedSearchListingAsync(agency, "WQ1002", "Achrafieh, Beirut", "rent", "Apartment", 1_500, 2);
        await SeedSearchListingAsync(agency, "WQ1003", "Achrafieh, Beirut", "rent", "Apartment", 800, 1);
        await SeedSearchListingAsync(agency, "WQ1004", "Achrafieh, Beirut", "sale", "Apartment", 900, 2);
        await SeedSearchListingAsync(agency, "WQ1005", "Achrafieh, Beirut", "rent", "Villa", 900, 2);
        await SeedSearchListingAsync(agency, "WQ1006", "Hamra, Beirut", "rent", "Apartment", 900, 2);
        const string from = "96103555818";

        var initial = await AskAsync(agency, phoneId, "wamid.strict1", from, "Rent a two-bedroom apartment in Achrafieh, max $1000 per month",
            Wants("search", "rent", "Apartment", "Achrafieh", 1_000, 2));
        Assert.EndsWith(NoResultReplies.TeamWillCheckEn, Assert.Single(initial.Messages, m => m.Side == MessageSide.Team).Text);
        Assert.Equal(0, await InScopeAsync(agency.Id, sp => sp.GetRequiredService<AssistantDbContext>().LeadMatches.CountAsync(m => m.LeadId == initial.Lead.Id)));

        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
        var broadened = await AskAsync(agency, phoneId, "wamid.strict2", from, "Other neighborhoods around Beirut are okay, but same budget and bedrooms.",
            new { intent = "search", language = "english", area = "Beirut", newSearch = false }, "Here's one option.");
        Assert.Equal(new LeadWants("rent", "Apartment", "Beirut", 1_000, 2),
            JsonSerializer.Deserialize<LeadWants>(broadened.Lead.WantsJson!, JsonDefaults.Options));
        Assert.Contains(broadened.Messages, m => m.Side == MessageSide.Team && m.Text.Contains("WQ1006"));
        Assert.DoesNotContain(broadened.Messages, m => m.Side == MessageSide.Team && new[] { "WQ1001", "WQ1002", "WQ1003", "WQ1004", "WQ1005" }.Any(r => m.Text.Contains(r)));
        Assert.Equal(1, await InScopeAsync(agency.Id, sp => sp.GetRequiredService<AssistantDbContext>().LeadMatches.CountAsync(m => m.LeadId == broadened.Lead.Id)));
    }

    [Fact]
    public async Task MixedArabicScript_KeepsItsLanguageForNeutralFollowUps_AndEnglishSwitchOverridesModelLabel()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        const string from = "96103555819";

        // A short Arabic request with Latin property terminology is still Arabic, even if the model says English.
        var first = await AskAsync(agency, phoneId, "wamid.lang1", from, "بدي apartment for rent ببيروت 2 bedrooms",
            Wants("search", "rent", "Apartment", "Beirut", bedrooms: 2));
        Assert.True(ReplyLanguage.HasArabic(first.Messages.Last(m => m.Side == MessageSide.Team).Text));

        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
        var opened = await AskAsync(agency, phoneId, "wamid.lang2", from, "Open", Understood("greeting"));
        Assert.Equal(NoResultReplies.TeamWillCheckAr, opened.Messages.Last(m => m.Side == MessageSide.Team).Text);

        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
        var switched = await AskAsync(agency, phoneId, "wamid.lang3", from, "Can you help me with something else?", Understood("chat", "arabic"));
        Assert.Equal("Of course. How can I help you further?", switched.Messages.Last(m => m.Side == MessageSide.Team).Text);
        using var state = JsonDocument.Parse(switched.Lead.WantsJson!);
        Assert.Equal("english", state.RootElement.GetProperty("_language").GetString());
    }

    [Fact]
    public async Task WhileADetailIsMissing_TheLeadGetsOnlyThatQuestion_EvenWhenListingsExist()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await SeedZalkaAsync(agency, "MX1");

        var (lead, messages) = await AskAsync(agency, phoneId, "wamid.mx1", "96103555714", "apartment for sale in Zalka under 300k",
            Wants("search", "sale", "Apartment", "Zalka", 300_000, null));

        var team = messages.Where(m => m.Side == MessageSide.Team).ToList();
        var reply = Assert.Single(team);
        Assert.Contains("bedrooms", reply.Text);
        Assert.Null(reply.ButtonUrl);
        Assert.DoesNotContain("MX1", reply.Text);
        Assert.Equal(0, await InScopeAsync(agency.Id, sp => sp.GetRequiredService<AssistantDbContext>().LeadMatches.CountAsync(m => m.LeadId == lead.Id)));
    }

    [Fact]
    public async Task WhenEverythingIsKnown_TheLeadGetsTheListings_WithALeadInThatAsksNothing()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await SeedZalkaAsync(agency, "MX2");

        var (_, messages) = await AskAsync(agency, phoneId, "wamid.mx2", "96103555715", "2 bedroom apartment for sale in Zalka under 300k",
            Wants("search", "sale", "Apartment", "Zalka", 300_000, 2), "Here is a match. Which one do you prefer? Details are coming now.");

        var team = messages.Where(m => m.Side == MessageSide.Team).ToList();
        Assert.Equal(2, team.Count);
        Assert.DoesNotContain("?", team[0].Text);
        Assert.Contains("MX2", team[1].Text);
    }

    [Fact]
    public void ALeadIn_LosesAnySentenceThatAsksSomething()
    {
        Assert.Equal("Here are two options.", FindMatchesHandler.StripQuestions("Here are two options. Which do you prefer?"));
        Assert.Equal("هي خياراتك.", FindMatchesHandler.StripQuestions("هي خياراتك. قديش غرفة نوم حابب؟"));
        Assert.Equal(string.Empty, FindMatchesHandler.StripQuestions("How many bedrooms?"));
    }

    private const string Batroun = "bde shuf she lal ajar b batroun, 3 nom b7dud 800$";

    [Fact]
    public async Task ABedroomCount_MeansAHome_SoTheKindOfPropertyIsNotAsked_AndNothingFoundSaysTheTeamWillCheck()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);

        var (lead, messages) = await AskAsync(agency, phoneId, "wamid.bt1", "96103555716", Batroun, Wants("search", "rent", null, "Batroun", 800, 3, "arabic"));

        var reply = messages.Single(m => m.Side == MessageSide.Team).Text;
        Assert.Equal(NoResultReplies.TeamWillCheckArabizi, reply);
        Assert.DoesNotContain("نوع العقار", reply);
        Assert.Equal(new LeadWants("rent", null, "Batroun", 800, 3), JsonSerializer.Deserialize<LeadWants>(lead.WantsJson!, JsonDefaults.Options));
    }

    [Fact]
    public async Task ABedroomCount_WithListingsAvailable_ShowsThem_WithoutAskingTheKind()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<CoreDbContext>();
            var now = DateTimeOffset.UtcNow;
            db.Listings.Add(new Listing
            {
                Id = Guid.NewGuid(), Vertical = "real_estate", Ref = "BT1", Status = ListingStatus.Active, DealType = "rent", Category = "Apartment",
                Title = "Apartment in Batroun", PriceAmount = 750, PriceCurrency = "USD", PricePeriod = PricePeriod.Monthly, Location = "Batroun",
                ContentHash = Guid.NewGuid().ToString("N"), FirstSeenAt = now, LastSeenAt = now, UpdatedAt = now,
                Attributes = new() { ["bedrooms"] = JsonSerializer.SerializeToElement(3) },
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var (_, messages) = await AskAsync(agency, phoneId, "wamid.bt2", "96103555717", Batroun, Wants("search", "rent", null, "Batroun", 800, 3, "arabic"), "هي خيار مناسب.");

        var team = messages.Where(m => m.Side == MessageSide.Team).ToList();
        Assert.Equal(2, team.Count);
        Assert.False(ReplyLanguage.HasArabic(team[0].Text));
        Assert.StartsWith("She2a lal ajar", team[1].Text);
        Assert.Contains("BT1", team[1].Text);
    }

    [Fact]
    public async Task WhenStaffAreNeeded_TheLeadGetsNoNotice_UnlessTheyAskedForSomethingDirectly()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);

        // Something unclear: flagged for staff, and the lead is told nothing.
        var (other, otherMessages) = await AskAsync(agency, phoneId, "wamid.hn1", "96103555718", "I have a complaint about my last rental", Understood("other"), "ok");
        Assert.Equal((true, LeadStatus.Waiting, "other"), (other.HandedOff, other.Status, other.HandOffReason));
        Assert.DoesNotContain(otherMessages, m => m.Side == MessageSide.Team);

        // A direct request for a person: one short, natural line, once.
        var (person, personMessages) = await AskAsync(agency, phoneId, "wamid.hn2", "96103555719", "can someone call me?", Understood("person"), "ok");
        Assert.Equal("person", person.HandOffReason);
        Assert.Equal(AutoReplies.PersonEn, personMessages.Single(m => m.Side == MessageSide.Team).Text);
        Assert.DoesNotContain("contact you shortly", AutoReplies.PersonEn);
    }

    [Fact]
    public async Task Sending_FailsInsideNoWindow_AndSucceedsInside()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await ReceiveAsync(agency, Payload(phoneId, "wamid.h", "96103555888", "hello"));
        var (lead, _) = await ReadLeadAsync(agency, "+9613555888");
        var channel = new FakeChannel();

        var response = await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{lead.Id}/send", new { text = "Hello, how can I help?" });
        response.EnsureSuccessStatusCode();
        var sentId = (await response.Content.ReadFromJsonAsync<LeadResponse>(JsonDefaults.Options))!.Messages.Single(m => m.Side == MessageSide.Team).Id;
        await RunSendAsync(agency, sentId, channel);

        Assert.Equal([("+9613555888", "Hello, how can I help?")], channel.Sent);
        var (after, messages) = await ReadLeadAsync(agency, "+9613555888");
        Assert.Equal(("wamid.out1", true), (messages.Single(m => m.Side == MessageSide.Team).ExternalId, after.HandedOff));

        // A day and an hour later the window is shut.
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<AssistantDbContext>();
            await db.LeadMessages.Where(m => m.LeadId == lead.Id).ExecuteUpdateAsync(u => u.SetProperty(m => m.CreatedAt, m => m.CreatedAt - TimeSpan.FromHours(25)));
            return 0;
        });
        // Past the window only the approved template can go out, and only once staff confirm the lead agreed.
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{lead.Id}/send", new { text = "Late" })).StatusCode);
    }

    [Fact]
    public async Task FirstMessageToACallLead_GoesAsATemplate_AndTheAssistantTakesOverWhenTheyReply()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        var created = await (await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { name = "Nadine Haddad", phone = "03 555 444", channel = "call", message = "apartment in Achrafieh" }))
            .Content.ReadFromJsonAsync<LeadResponse>(JsonDefaults.Options);
        var send = $"/api/assistant/leads/{created!.Id}/send";

        // Notes logged by staff never open the 24-hour window, so there is no free-form send, and consent is needed.
        Assert.Null(created.WindowClosesAt);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync(send, new { text = "Here are two apartments:\nAB1 - $300,000" })).StatusCode);

        var response = await agency.Owner.PostAsJsonAsync(send, new { text = "Here are two apartments:\nAB1 - $300,000", consent = true });
        response.EnsureSuccessStatusCode();
        var sent = (await response.Content.ReadFromJsonAsync<LeadResponse>(JsonDefaults.Options))!;
        Assert.Equal(LeadChannel.Whatsapp, sent.Channel);
        Assert.False(sent.HandedOff);
        Assert.True(sent.WhatsAppConsent);

        var channel = new FakeChannel();
        await RunSendAsync(agency, sent.Messages.Single(m => m.Side == MessageSide.Team).Id, channel);
        var (to, template, values) = Assert.Single(channel.Templates);
        Assert.Equal(("+9613555444", "lead_first_message"), (to, template));
        Assert.Equal("Nadine", values[0]);
        Assert.Equal("Here are two apartments: AB1 - $300,000", values[2]); // one line
        Assert.Empty(channel.Sent);

        // The reply opens the window and goes through the Assistant like any WhatsApp lead.
        await ReceiveAsync(agency, Payload(phoneId, "wamid.first1", "9613555444", "thanks, show me"));
        var (after, messages) = await ReadLeadAsync(agency, "+9613555444");
        Assert.Equal(created.Id, after.Id);
        Assert.True(AutoReplies.MayAnswer(after));
        Assert.Equal(LeadSearchState.Searching, after.SearchState);
        Assert.Contains(messages, m => m.Side == MessageSide.Lead && m.ExternalId == "wamid.first1");
    }

    [Fact]
    public async Task FirstMessage_IsRefusedForAnOptedOutLead_AndNeverCrossesAgencies()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var other = await _factory.CreateAgencyAsync(Product.Assistant);
        await ConnectAsync(agency, PhoneId());
        var created = await (await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { phone = "03 555 777", channel = "call", message = "rent in Hamra" }))
            .Content.ReadFromJsonAsync<LeadResponse>(JsonDefaults.Options);
        await (await other.Owner.PostAsJsonAsync($"/api/assistant/leads/{created!.Id}/send", new { text = "Hi", consent = true }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await InScopeAsync(agency.Id, async sp =>
        {
            (await sp.GetRequiredService<AssistantDbContext>().Leads.SingleAsync()).OptedOut = true;
            await sp.GetRequiredService<AssistantDbContext>().SaveChangesAsync();
            return 0;
        });
        await (await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/send", new { text = "Hi", consent = true }))
            .AssertProblemAsync(HttpStatusCode.Conflict, LeadErrorCodes.OptedOut);
    }

    [Fact]
    public async Task ASendThatFailsForGood_IsMarked_AndATransientOneIsRetried()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await ReceiveAsync(agency, Payload(phoneId, "wamid.i", "96103555999", "hello"));
        var (lead, _) = await ReadLeadAsync(agency, "+9613555999");
        var response = await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{lead.Id}/send", new { text = "Hi" });
        var id = (await response.Content.ReadFromJsonAsync<LeadResponse>(JsonDefaults.Options))!.Messages.Single(m => m.Side == MessageSide.Team).Id;

        var transient = new FakeChannel { Fail = new ChannelSendException("provider_error", true, "later") };
        await Assert.ThrowsAsync<ChannelSendException>(() => RunSendAsync(agency, id, transient, attempt: 1));
        var permanent = new FakeChannel { Fail = new ChannelSendException("invalid_token", false, "no") };
        await RunSendAsync(agency, id, permanent, attempt: 2);

        var (_, messages) = await ReadLeadAsync(agency, "+9613555999");
        Assert.Equal("invalid_token", messages.Single(m => m.Side == MessageSide.Team).SendError);
    }

    [Fact]
    public async Task StaffCannotSend_ToAnOptedOutLead_OrToAnotherAgencysLead()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var other = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        await ReceiveAsync(agency, Payload(phoneId, "wamid.j", "96103556000", "stop"));
        var (lead, _) = await ReadLeadAsync(agency, "+9613556000");

        await (await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{lead.Id}/send", new { text = "Hi" }))
            .AssertProblemAsync(HttpStatusCode.Conflict, LeadErrorCodes.OptedOut);
        await (await other.Owner.PostAsJsonAsync($"/api/assistant/leads/{lead.Id}/send", new { text = "Hi" }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    private async Task<HttpResponseMessage> SetAgentsAsync(TestAgency agency, object[] agents, string? alertPhone = null) =>
        await agency.Owner.PutAsJsonAsync("/api/agency/profile", new { agents, alertPhone });

    private Task RunAlertAsync(TestAgency agency, Guid leadId, string? code, IMessagingChannel channel, string reason = "person", int attempt = 1, string? note = null) =>
        InScopeAsync(agency.Id, async sp =>
        {
            var handler = new AgentAlertHandler(
                sp.GetRequiredService<AssistantDbContext>(), sp.GetRequiredService<CoreDbContext>(), sp.GetRequiredService<IPropertySearchService>(), channel, Microsoft.Extensions.Options.Options.Create(new WhatsAppOptions()), _factory.Time);
            await handler.HandleAsync(new AgentAlert(leadId, reason, code, "AB123", "Apartment for sale in Achrafieh, 2 bedrooms, up to $300000", note),
                new JobContext(Guid.NewGuid(), AgentAlertHandler.JobType, agency.Id, attempt, 2), default);
            return 0;
        });

    private async Task<Lead> HandedOffLeadAsync(TestAgency agency, string phoneId, string wamid, string from)
    {
        var (lead, _) = await AskAsync(agency, phoneId, wamid, from, "can someone call me?", Understood("person"), "ok");
        return lead;
    }

    [Fact]
    public async Task TheAgentOnTheRef_GetsATemplateOnTheirOwnPhone_WithOnlyWhatTheyNeed()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        (await SetAgentsAsync(agency, [new { code = "ab", name = "Ali", phone = "+9613111222" }])).EnsureSuccessStatusCode();
        var lead = await HandedOffLeadAsync(agency, phoneId, "wamid.aa1", "96103555720");

        var channel = new FakeChannel();
        await RunAlertAsync(agency, lead.Id, "AB", channel);
        await RunAlertAsync(agency, lead.Id, "AB", channel); // runs twice: alerts once

        var (to, template, values) = Assert.Single(channel.Templates);
        Assert.Equal(("+9613111222", "agent_lead_alert"), (to, template));
        Assert.Equal(5, values.Count);
        Assert.Equal("AB123", values[2]); // client, property, ref, request, phone digits
        Assert.Equal("Asked to speak with a person", values[3]);
        Assert.StartsWith("Apartment for sale", values[1]);
        Assert.Equal("9613555720", values[4]);
        Assert.All(values, v => Assert.DoesNotContain('\n', v));
        var (after, _) = await ReadLeadAsync(agency, "+9613555720");
        Assert.Equal(("sent", "Ali"), (after.AgentAlertStatus, after.AgentAlertName));
        Assert.NotNull(after.AgentAlertAt);
    }

    [Fact]
    public async Task WithNoListedAgent_TheLeadWaitsUnassigned_UntilStaffPickAnAgent()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var other = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        (await SetAgentsAsync(agency, [new { code = "AB", name = "Ali", phone = "+9613111222" }], "+9613222333")).EnsureSuccessStatusCode();
        var lead = await HandedOffLeadAsync(agency, phoneId, "wamid.aa2", "96103555721");

        var channel = new FakeChannel();
        await RunAlertAsync(agency, lead.Id, null, channel);
        Assert.Empty(channel.Templates); // not even a saved office number is alerted any more
        Assert.Equal("no_agent", (await ReadLeadAsync(agency, "+9613555721")).Lead.AgentAlertStatus);
        var overview = await agency.Owner.GetFromJsonAsync<LeadsOverview>("/api/assistant/leads", JsonDefaults.Options);
        Assert.True(overview!.Items.Single(i => i.Id == lead.Id).NeedsAgent);

        await (await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{lead.Id}/agent", new { code = "ZZ" })).AssertValidationErrorAsync("code", ValidationCodes.NotAllowed);
        await (await other.Owner.PostAsJsonAsync($"/api/assistant/leads/{lead.Id}/agent", new { code = "AB" })).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);

        var assigned = await (await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{lead.Id}/agent", new { code = "ab" }))
            .Content.ReadFromJsonAsync<LeadResponse>(JsonDefaults.Options);
        Assert.Equal(("pending", "Ali"), (assigned!.AgentAlertStatus, assigned.AgentAlertName));
        overview = await agency.Owner.GetFromJsonAsync<LeadsOverview>("/api/assistant/leads", JsonDefaults.Options);
        Assert.False(overview!.Items.Single(i => i.Id == lead.Id).NeedsAgent);

        await RunAlertAsync(agency, lead.Id, "AB", channel);
        Assert.Equal("+9613111222", Assert.Single(channel.Templates).To);
        Assert.Equal(("sent", "Ali"), ((await ReadLeadAsync(agency, "+9613555721")).Lead.AgentAlertStatus, (await ReadLeadAsync(agency, "+9613555721")).Lead.AgentAlertName));
    }

    [Fact]
    public async Task StaffCanSendALeadToAnotherConsultant_WithANote_AfterItWasSent()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        (await SetAgentsAsync(agency, [new { code = "AB", name = "Ali", phone = "+9613111222" }, new { code = "CD", name = "Rita", phone = "+9613444555" }])).EnsureSuccessStatusCode();
        var lead = await HandedOffLeadAsync(agency, phoneId, "wamid.aa4", "96103555723");
        var channel = new FakeChannel();

        (await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{lead.Id}/agent", new { code = "AB" })).EnsureSuccessStatusCode();
        await RunAlertAsync(agency, lead.Id, "AB", channel);
        Assert.Equal("sent", (await ReadLeadAsync(agency, "+9613555723")).Lead.AgentAlertStatus);

        var rerouted = await (await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{lead.Id}/agent", new { code = "cd", note = "Prefers mornings" }))
            .Content.ReadFromJsonAsync<LeadResponse>(JsonDefaults.Options);
        Assert.Equal(("pending", "Rita", "CD"), (rerouted!.AgentAlertStatus, rerouted.AgentAlertName, rerouted.OwnerAgentCode));
        await RunAlertAsync(agency, lead.Id, "CD", channel, note: "Prefers mornings");

        Assert.Equal("+9613444555", channel.Templates.Last().To);
        var values = channel.Templates.Last().Params;
        Assert.Equal(5, values.Count);
        Assert.Equal("AB123", values[2]);
        Assert.Equal("Asked to speak with a person. Prefers mornings", values[3]);
        Assert.Equal("9613555723", values[4]);
        Assert.Equal("sent", (await ReadLeadAsync(agency, "+9613555723")).Lead.AgentAlertStatus);
    }

    [Fact]
    public async Task AnAgentWhoSendsStop_IsNotAlertedAgain_AndTheirMessageNeverBecomesALead()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        (await SetAgentsAsync(agency, [new { code = "AB", name = "Ali", phone = "+9613111222" }])).EnsureSuccessStatusCode();
        var lead = await HandedOffLeadAsync(agency, phoneId, "wamid.aa3", "96103555722");

        await ReceiveAsync(agency, Payload(phoneId, "wamid.agent1", "96103111222", "STOP"));
        await InScopeAsync(agency.Id, async sp =>
        {
            var db = sp.GetRequiredService<AssistantDbContext>();
            Assert.False(await db.Leads.AnyAsync(l => l.Phone == "+9613111222"));
            Assert.True((await sp.GetRequiredService<CoreDbContext>().AgencyProfiles.AsNoTracking().SingleAsync()).Agents().Single().OptedOut);
            return 0;
        });

        var channel = new FakeChannel();
        await RunAlertAsync(agency, lead.Id, "AB", channel);
        Assert.Empty(channel.Templates);
        Assert.Equal("agent_opted_out", (await ReadLeadAsync(agency, "+9613555722")).Lead.AgentAlertStatus);

        // Saving the list again keeps the opt-out; START turns alerts back on.
        (await SetAgentsAsync(agency, [new { code = "AB", name = "Ali", phone = "03 111222" }])).EnsureSuccessStatusCode();
        await InScopeAsync(agency.Id, async sp =>
        {
            Assert.True((await sp.GetRequiredService<CoreDbContext>().AgencyProfiles.AsNoTracking().SingleAsync()).Agents().Single().OptedOut);
            return 0;
        });
        await ReceiveAsync(agency, Payload(phoneId, "wamid.agent2", "96103111222", "START"));
        await RunAlertAsync(agency, lead.Id, "AB", channel);
        Assert.Single(channel.Templates);
    }

    [Fact]
    public async Task AFailedAlert_IsRecordedAsFailed_AndBadAgentDetailsAreRefused()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var phoneId = PhoneId();
        await ConnectAsync(agency, phoneId);
        (await SetAgentsAsync(agency, [new { code = "AB", name = (string?)null, phone = "+9613111222" }])).EnsureSuccessStatusCode();
        var lead = await HandedOffLeadAsync(agency, phoneId, "wamid.aa4", "96103555723");

        await RunAlertAsync(agency, lead.Id, "AB", new FakeChannel { FailTemplates = new ChannelSendException("rejected", false, "no") });
        var (after, _) = await ReadLeadAsync(agency, "+9613555723");
        Assert.Equal(("failed", "AB"), (after.AgentAlertStatus, after.AgentAlertName));

        Assert.Equal(HttpStatusCode.BadRequest, (await SetAgentsAsync(agency, [new { code = "AB", name = "Ali", phone = "123" }])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SetAgentsAsync(agency, [new { code = "", name = "Ali", phone = "+9613111222" }])).StatusCode);

        // A profile saved without the agents (an older client) leaves them as they are.
        (await agency.Owner.PutAsJsonAsync("/api/agency/profile", new { displayNameEn = "Demo" })).EnsureSuccessStatusCode();
        var profile = await agency.Owner.GetFromJsonAsync<AgencyProfileDto>("/api/agency/profile");
        Assert.Equal("AB", Assert.Single(profile!.Agents!).Code);
    }

    private Task RunSendAsync(TestAgency agency, Guid messageId, IMessagingChannel channel, int attempt = 1, Guid[]? carouselIds = null) =>
        InScopeAsync(agency.Id, async sp =>
        {
            var handler = new SendWhatsAppHandler(
                sp.GetRequiredService<AssistantDbContext>(), sp.GetRequiredService<CoreDbContext>(), channel,
                Microsoft.Extensions.Options.Options.Create(new WhatsAppOptions()), _factory.Time);
            await handler.HandleAsync(new SendWhatsAppMessage(messageId, carouselIds), new JobContext(Guid.NewGuid(), SendWhatsAppHandler.JobType, agency.Id, attempt, 2), default);
            return 0;
        });
}
