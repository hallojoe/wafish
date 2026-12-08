# Website messaging

Wafish stores the audience, consent, template versions, immutable deliveries, and outbox in its SQLite business database.
The adapter pins Besitos `1.0.1-pre` and uses PostgreSQL for queued work and its recipient journal. SMTP providers transport the email.

## Run locally

Start the [Meetup Aspire profile](../samples/Meetup/README.md). Open the Meetup homepage and Mailpit inbox from the Aspire dashboard.
Open `/console/settings/messaging` on the website. Use the generated `<topology>-meetup-<edition>-console-key` parameter to sign in.

The overview shows the transactional sender, recent deliveries, and uncertain outcomes.
Select **Send test email** and choose **booking.notification**. Enter a subject, details, and a test recipient.
Check the rendered preview and select **Send test**. Use **View delivery** for its status or **Open Mailpit** for the inbox.
Bookings and waitlist promotions use the trusted API. The booking transaction commits its own pending notification before submission.

To test newsletters, select **Providers**, then **Subscription**. Use the SMTP host and port from Aspire.
Select **Loopback** and enter a sender such as `newsletter@example.test`.
Use `meetup` as the DKIM selector and `mail-signing` as the key reference. The sample generates a separate local signing key.
Create a list and publish a localized template. Confirm a signup through Mailpit, then schedule a campaign.

## Compose a host

Install the optional Messaging packages. Select a dedicated PostgreSQL database for this installation.
Workers using the same queue database must share the same Wafish business data, recipient journal, and website configuration.
The first release runs workers inside the gateway. A shared PostgreSQL queue alone cannot distribute a local SQLite business database.

```csharp
builder.Services.AddWafishStorage().AddWafishRuntime();
builder.Services.AddWafishMessaging().AddWafishMessagingBesitos(
    builder.Configuration.GetConnectionString("messaging")
    ?? throw new InvalidOperationException("Set the messaging queue connection."));
builder.Services.AddWafishReactUi();

var app = builder.Build();
app.MapWafishMessaging();
app.MapWafishAdministration();
app.MapWafishMessagingAdministration();
app.MapWafishReactUi();
app.UseWafishGateway();
```

Enable websites by canonical HTTPS origin. Define separate credentials for trusted clients, SMTP authentication, and DKIM signing.

```json
{
  "Gateway": {
    "Messaging": {
      "Websites": {
        "shop": {
          "Origin": "https://shop.example.com",
          "Clients": {
            "bookings": {
              "SecretReference": "Secrets:BookingClient",
              "Templates": ["booking.confirmation"]
            }
          },
          "CredentialReferences": {
            "transactional-smtp": "Secrets:TransactionalSmtp",
            "newsletter-signing": "Secrets:NewsletterSigning"
          },
          "TransactionalPerSecond": 25,
          "BulkPerSecond": 25
        }
      },
      "Retention": { "DeliveryContentDays": 90, "ConsentHistoryDays": 730 }
    }
  }
}
```

Supply secrets from the host secret provider. Trusted client keys require at least 32 characters.
Provider setup accepts credential aliases. Use StartTLS or TLS for remote SMTP. Loopback mode serves local Mailpit.
Marketing sends require a DKIM selector and RSA private key. Publish the matching DNS key under the sender domain.
The console supports website restrictions through authenticated `wafish.messaging.site` claims. Standard dashboard permissions govern operations within that scope.

## Submit a transactional email

Send a server-side `POST /_wafish/messaging/transactional/` to the configured website origin.
Set `Authorization: Bearer <application-key>`, `X-Wafish-Client: bookings`, and `Content-Type: application/json`.

```json
{
  "template": "booking.confirmation",
  "recipient": "visitor@example.test",
  "locale": "en",
  "variables": { "bookingId": "BK-1042" },
  "idempotencyKey": "booking-BK-1042-confirmed"
}
```

HTTP 202 returns the durable delivery ID and status URL. Identify each business event with the same retry key.
Conflicting reuse returns HTTP 409. Submitted messages keep their selected template version and sender.
HTML variables receive HTML escaping. Use trusted templates and validate application-supplied URLs before rendering them as links.

## Subscribe from a static website

```javascript
await fetch("/_wafish/messaging/subscribe", {
  method: "POST",
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email, lists: ["newsletter"], locale: "en" })
});
```

Read public lists from `GET /_wafish/messaging/lists`. Confirmation links open a read-only page. The visitor submits the confirmation form.
Redact token-bearing query strings from gateway, proxy, and telemetry logs.
The confirmation response supplies the preference token. Use it with `GET /_wafish/messaging/preferences?token=...`.
Send `{ token, lists, marketingOptOut }` to the same path with POST to change preferences.
Link a contact through `POST /_wafish/messaging/preferences/link`. Supply the mailbox preference token, signed-in visitor session, origin, and session CSRF proof.
Backend imports require `CanImportContacts` on the trusted client. Send `{ email, lists, permission }` to `POST /_wafish/messaging/transactional/contacts`.

## Operate deliveries

- **Queued** means the business transaction committed. Publication to PostgreSQL can follow after recovery.
- **Sending** means a worker claimed the delivery. **Accepted** means the SMTP submission succeeded.
- **Rejected** means SMTP returned a permanent rejection. **Failed** indicates exhausted retries.
- **Uncertain** means the worker cannot prove whether SMTP accepted the message. Inspect the provider record before reconciliation.
- Inspect the journal attempt in **Deliveries**. Record the attempt ID, actor, evidence, and verified outcome.
- Confirmed acceptance closes the operation. Confirmed non-acceptance creates another queue publication with the original operation ID.
- A campaign freezes its audience and content. Workers recheck suppression, opt-out, list membership, and cancellation before submitting.
- A verified complaint suppresses marketing. A bounce or operator block suppresses both purposes. Enter the report evidence in **Suppression**.
- Retention removes expired tokens, stale request limits, old consent evidence, and terminal message content. Uncertain deliveries remain available for investigation.
- Retention uses each delivery’s creation date. It preserves campaign counts after removing recipient addresses, links, sender profiles, and content.
- Contact memberships, withdrawals, and suppression records persist across campaigns. They prevent imports from restoring withdrawn consent.
- Keep recipient reservations and idempotency receipts throughout replay. Back up the Wafish database, PostgreSQL queue, and journal together.
- Restore a consistent backup with workers stopped. Reconcile ambiguous provider outcomes before permitting another submission.

## Verify

Run the executable messaging regression on both targets. Add `-- --volume` to exercise a synthetic 50,000-recipient campaign.

```bash
dotnet run --project tests/Wafish.Messaging.Regression -c Release -f net10.0
dotnet run --project tests/Wafish.Messaging.Regression -c Release -f net11.0
```

The [integration runner](../tests/Wafish.Messaging.Integration/Program.cs) uses a dedicated test database and the Aspire Mailpit endpoints.
Set `ConnectionStrings__messaging`, `MessagingTest__Smtp`, and `MessagingTest__Inbox` from the isolated topology.
Pass the same operation GUID to two consecutive processes for each target. Each process checks one journal acceptance and one captured message.
Pass `workflow` to exercise the App, signed campaign email, a lost SMTP acknowledgement, and operator reconciliation.

Run [the browser check](../scripts/check-messaging.mjs) with the Meetup verification topology settings, `MEETUP_INBOX`, and `MEETUP_SMTP`. Use the inbox and SMTP endpoint URLs from Aspire.
See [implementation evidence](../MESSAGING_PLAN.md) and the [Meetup browser setup](../samples/Meetup/README.md#browser-verification).
