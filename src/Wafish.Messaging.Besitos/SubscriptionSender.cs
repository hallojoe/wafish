using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Besitos;
using Besitos.Email;
using MailKit.Net.Smtp;
using MimeKit;
using MimeKit.Cryptography;

namespace Wafish.Messaging.Besitos;

/// <summary>
/// Signs recipient-specific unsubscribe headers and protects the SMTP attempt with the shared Besitos journal.
/// </summary>
internal static class SubscriptionSender
{
    /// <summary>
    /// Signs the unsubscribe headers and records the SMTP outcome for this recipient.
    /// </summary>
    /// <param name="delivery">The immutable delivery to submit.</param>
    /// <param name="smtpOptions">The resolved SMTP transport settings.</param>
    /// <param name="signingKey">The DKIM signing key material.</param>
    /// <param name="batchKey">The protected operation key.</param>
    /// <param name="journal">The protected recipient journal.</param>
    /// <param name="deliveries">The current website delivery and consent records.</param>
    /// <param name="ct">The operation cancellation token.</param>
    internal static async Task<bool> SendAsync(EmailDelivery delivery, SmtpOptions smtpOptions, string signingKey,
        OperationKey batchKey, IEmailDeliveryJournal journal, MessagingDeliveryStore deliveries, CancellationToken ct)
    {
        if (delivery.UnsubscribeUrl == null || delivery.Provider.DkimSelector == null)
        {
            throw new PermanentCommandException("The subscription has no unsubscribe URL or signing selector.");
        }
        var recipient = ProtectedMailKitBatchSender.RecipientKey(batchKey, delivery.Id.ToString("N"));
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            delivery.Provider.FromAddress,
            delivery.Provider.FromName,
            delivery.Content,
            delivery.Recipient,
            delivery.UnsubscribeUrl
        })));
        var records = await journal.PrepareAsync(batchKey, fingerprint, ct);
        if (records.SingleOrDefault()?.State == EmailDeliveryState.Accepted)
        {
            return true;
        }
        if (records.SingleOrDefault()?.State is EmailDeliveryState.Sending or EmailDeliveryState.Rejected)
        {
            throw new PermanentCommandException("The recipient journal blocks submission.");
        }
        using var message = new MimeMessage();
        var sender = new MailboxAddress(smtpOptions.FromName, smtpOptions.FromAddress);
        message.From.Add(sender);
        message.To.Add(MailboxAddress.Parse(delivery.Recipient));
        message.Subject = delivery.Content.Subject;
        message.Body = new BodyBuilder { TextBody = delivery.Content.Text, HtmlBody = delivery.Content.Html }.ToMessageBody();
        message.MessageId = recipient.Value.ToLowerInvariant() + "@" + sender.Domain;
        message.Headers.Add("List-Unsubscribe", "<" + delivery.UnsubscribeUrl + ">");
        message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        message.Prepare(EncodingConstraint.SevenBit);
        using var key = new MemoryStream(Encoding.UTF8.GetBytes(signingKey));
        var signer = new DkimSigner(key, sender.Domain, delivery.Provider.DkimSelector, DkimSignatureAlgorithm.RsaSha256);
        signer.Sign(message, new[] { "From", "To", "Subject", "Date", "Message-ID", "List-Unsubscribe", "List-Unsubscribe-Post" });

        using var smtp = new SmtpClient();
        await smtp.ConnectAsync(smtpOptions.Host, smtpOptions.Port, smtpOptions.Security, ct);
        if (smtpOptions.Username != null)
        {
            await smtp.AuthenticateAsync(smtpOptions.Username, smtpOptions.Password!, ct);
        }
        // Check the live audience after the SMTP handshake, immediately before reserving the recipient.
        if (!await deliveries.BeginSendAsync(delivery.Id, ct))
        {
            return false;
        }
        var claim = await journal.TryClaimAsync(batchKey, recipient, ct);
        if (!claim.Acquired)
        {
            if (claim.Record.State == EmailDeliveryState.Accepted)
            {
                return true;
            }
            throw new PermanentCommandException("The recipient journal blocks submission.");
        }

        async Task RecordAsync(EmailDeliveryState state)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (!await journal.CompleteAsync(batchKey, recipient, claim.Record.AttemptId, state, timeout.Token))
            {
                throw new PermanentCommandException("The SMTP outcome requires review.");
            }
        }

        try
        {
            await smtp.SendAsync(message, ct);
        }
        catch (SmtpCommandException error) when ((int)error.StatusCode is >= 400 and < 600 &&
            error.ErrorCode is SmtpErrorCode.SenderNotAccepted or SmtpErrorCode.RecipientNotAccepted or SmtpErrorCode.MessageNotAccepted)
        {
            await RecordAsync((int)error.StatusCode >= 500 ? EmailDeliveryState.Rejected : EmailDeliveryState.Ready);
            throw;
        }
        await RecordAsync(EmailDeliveryState.Accepted);
        return true;
    }
}
