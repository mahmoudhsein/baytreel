using BaytReel.Assistant.Data;
using BaytReel.Assistant.Settings;
using BaytReel.Assistant.WhatsApp;
using BaytReel.Core.Jobs;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Assistant.Leads;

public sealed record SendWhatsAppMessage(Guid MessageId);

/// <summary>
/// What BaytReel says to a WhatsApp lead on its own (docs/assistant-plan.md, step 6): the matching list, and a short
/// notice when a person takes over. It only ever answers a lead who wrote first, never to someone who opted out or
/// after a person took the conversation, and never discusses price or promises anything.
/// </summary>
public sealed class AutoReplies(AssistantDbContext assistant, LeadRouter router, IJobQueue jobs, TimeProvider time)
{
    public const string DefaultHandoffEn = "Thank you! A member of our team will contact you shortly to take it from here.";

    public const string DefaultHandoffAr = "شكرًا لك! سيتواصل معك أحد أفراد فريقنا قريبًا لإكمال الأمر.";

    public const string DefaultClosedEn = "Thank you! Our office is closed right now. A member of our team will contact you when we open.";

    public const string DefaultClosedAr = "شكرًا لك! مكتبنا مغلق حاليًا. سيتواصل معك أحد أفراد فريقنا عند فتح المكتب.";

    /// <summary>Whether BaytReel may write to this lead on its own at all.</summary>
    public static bool MayAnswer(Lead lead) => lead.Channel == LeadChannel.Whatsapp && lead.Phone is not null && !lead.OptedOut && !lead.HandedOff;

    /// <summary>Adds the list as a message from BaytReel; the caller saves, then calls <see cref="EnqueueSendAsync"/>.</summary>
    public LeadMessage AddList(Lead lead, string text) => Add(lead, text);

    /// <summary>
    /// A person takes over: the lead is flagged for follow-up, given an owner by the agency's rules, and told so in one
    /// short message (the office-closed wording outside office hours). The caller saves, then calls <see cref="EnqueueSendAsync"/>.
    /// </summary>
    public async Task<LeadMessage?> HandOffAsync(Lead lead, LeadWants? wants, string? requestText, string? shownRef, CancellationToken cancellationToken)
    {
        lead.HandedOff = true;
        lead.Status = LeadStatus.Waiting;
        lead.OwnerUserId ??= await router.OwnerForAsync(wants, requestText, shownRef, cancellationToken);
        if (lead.OptedOut || lead.Channel != LeadChannel.Whatsapp || lead.Phone is null)
        {
            return null;
        }

        var settings = await SettingsStore.GetAsync(assistant, cancellationToken);
        var arabic = settings.ReplyLanguage switch
        {
            "ar" => true,
            "en" => false,
            _ => IsArabic(requestText),
        };
        var open = SettingsStore.IsOpen(settings, time.GetUtcNow());
        var text = open
            ? (arabic ? settings.HandoffAr ?? DefaultHandoffAr : settings.HandoffEn ?? DefaultHandoffEn)
            : (arabic ? settings.OutOfHoursAr ?? DefaultClosedAr : settings.OutOfHoursEn ?? DefaultClosedEn);
        return Add(lead, text);
    }

    public Task EnqueueSendAsync(LeadMessage message, CancellationToken cancellationToken) =>
        jobs.EnqueueAsync(
            new SendWhatsAppMessage(message.Id),
            new EnqueueOptions { IdempotencyKey = $"assistant-wa-send:{message.Id:N}", Priority = JobPriority.Interactive },
            cancellationToken);

    /// <summary>True when most of the letters are Arabic.</summary>
    public static bool IsArabic(string? text)
    {
        var letters = (text ?? string.Empty).Where(char.IsLetter).ToList();
        return letters.Count > 0 && letters.Count(c => c is >= '؀' and <= 'ۿ') * 2 >= letters.Count;
    }

    /// <summary>Adds a listing's details and then its photos, in order; the caller saves, then sends each.</summary>
    public List<LeadMessage> AddDetails(Lead lead, string text, IReadOnlyList<string> photoUrls, string? photoCaption)
    {
        var messages = new List<LeadMessage> { Add(lead, text, 0) };
        for (var i = 0; i < photoUrls.Count; i++)
        {
            var photo = Add(lead, i == 0 ? photoCaption ?? string.Empty : string.Empty, i + 1);
            photo.MediaUrl = photoUrls[i];
            messages.Add(photo);
        }

        return messages;
    }

    private LeadMessage Add(Lead lead, string text, int offset = 0)
    {
        var now = time.GetUtcNow().AddTicks(offset * 10_000); // whole milliseconds apart: the database keeps microseconds, and order matters
        var message = new LeadMessage { Id = Guid.CreateVersion7(now), LeadId = lead.Id, Side = MessageSide.Team, Text = text, Automated = true, CreatedAt = now };
        assistant.LeadMessages.Add(message);
        lead.LastActivityAt = now;
        lead.UpdatedAt = now;
        return message;
    }
}

/// <summary>Sends a message BaytReel or staff wrote to the lead's WhatsApp (job <c>assistant.send_whatsapp</c>); safe to run twice.</summary>
public sealed class SendWhatsAppHandler(AssistantDbContext assistant, IMessagingChannel channel, TimeProvider time) : IJobHandler<SendWhatsAppMessage>
{
    public const string JobType = "assistant.send_whatsapp";

    /// <summary>WhatsApp allows free-form text only this long after the lead's last message.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    public async Task HandleAsync(SendWhatsAppMessage payload, JobContext context, CancellationToken cancellationToken)
    {
        var message = await assistant.LeadMessages.SingleOrDefaultAsync(m => m.Id == payload.MessageId, cancellationToken);
        if (message is null || message.ExternalId is not null || message.SendError is not null)
        {
            return;
        }

        var lead = await assistant.Leads.SingleAsync(l => l.Id == message.LeadId, cancellationToken);
        var lastFromLead = await assistant.LeadMessages.Where(m => m.LeadId == lead.Id && m.Side == MessageSide.Lead)
            .OrderByDescending(m => m.CreatedAt).Select(m => (DateTimeOffset?)m.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (lead.Phone is null || lead.Channel != LeadChannel.Whatsapp)
        {
            message.SendError = "not_whatsapp";
        }
        else if (lead.OptedOut && message.Automated)
        {
            message.SendError = "opted_out";
        }
        else if (lastFromLead is not { } last || time.GetUtcNow() - last > Window)
        {
            message.SendError = "window_closed";
        }
        else
        {
            try
            {
                message.ExternalId = message.MediaUrl is null
                    ? await channel.SendTextAsync(lead.Phone, message.Text, cancellationToken)
                    : await channel.SendImageAsync(lead.Phone, message.MediaUrl, string.IsNullOrWhiteSpace(message.Text) ? null : message.Text, cancellationToken);
            }
            catch (ChannelSendException e) when (!e.Transient || context.Attempt >= context.MaxAttempts)
            {
                message.SendError = e.Code;
            }
        }

        await assistant.SaveChangesAsync(cancellationToken);
    }
}
