# Community meetups

The default Aspire profile runs a community website behind Wafish. PostgreSQL stores bookings.
Astro publishes Markdown. A worker submits booking notifications to Wafish Messaging. Besitos delivers them to Mailpit.

## Start the sample

Install the .NET 11 SDK, ASP.NET Core 10 runtime, Node.js 24 with npm, Aspire CLI, and Docker or Podman.
Trust the ASP.NET Core development certificate. The gateway and identity provider use HTTPS.

```bash
aspire start --apphost Wafish.AppHost/Wafish.AppHost.csproj --non-interactive
aspire wait meetup-gateway --apphost Wafish.AppHost/Wafish.AppHost.csproj
```

Open **Meetup homepage** and **Mailpit inbox** from the Aspire dashboard.
Use `ASPIRE_CONTAINER_RUNTIME=podman` for Podman.

| Edition | Start from the repository root | Gateway |
|---|---|---|
| Food Club (default) | `aspire start` | `https://foodclub.dev.localhost:7443` |
| Developer Group | `Community=DeveloperGroup aspire start` | `https://developergroup.dev.localhost:7443` |

Stop the active AppHost before switching editions. Both editions use port 7443 by default.
Use a trusted .NET 10 development certificate covering `*.dev.localhost`.
Both the browser and the signup API need to resolve the selected hostname to loopback.
If local resolution fails, add this entry to your hosts file:

```text
127.0.0.1 foodclub.dev.localhost developergroup.dev.localhost
```

Each edition has separate content, account records, bookings, credentials, and session keys.

Use the dashboard parameter resources for local passwords.
The parameter name is `<TopologyId>-meetup-<lowercase edition>-<username>-password`.
The default topology ID is `default`. The two attendees are `sam` and `alex`. The host is `host`.

## Book the last seat

1. Open the workshop as Sam. Reserve its last seat using a contact email.
2. Open a separate browser profile as Alex. Join the waitlist.
3. Check Alex's position in **My events**.
4. Cancel Sam's booking. Open Alex's **My events** again. Download the calendar invitation.
5. Find the promotion email in Mailpit. Inspect the booking request and delivery trace in Aspire.
6. Sign in as the host. Open **Account**, then **Manage your events**. Update the venue and check the inbox.

The signup API serializes changes per event. Its PostgreSQL transaction saves both the reservation and pending notifications.
The booking worker retries with the pending notification ID. Besitos protects SMTP attempts with a durable recipient journal.
Open the [Messaging console and verification guide](../../docs/messaging.md) for provider setup and recovery.

## Content and identities

Edit Markdown under `Site/src/content/<edition>`. Each event has a stable ID.
Set a quoted calendar date such as `date: "2027-05-04"` or a positive `dayOffset`.
The seeded sample uses day offsets from its first catalog import. This keeps first-run workshops bookable.
Restart the AppHost to rebuild content and import changes. Host schedule overrides survive imports.
Use host cancellation for published events with bookings. Stop and start the same topology to preserve data.

Local OIDC login works with generated credentials. For GitHub or Google, use the
[direct-provider credential setup](../SampleExternalLogin/README.md).
Start with `SampleProfile=Meetup` and `EnableGitHubLogin=true` or `EnableGoogleLogin=true`.
Register the exact callback URL using the gateway origin and `/_wafish/auth/callback/website/github` or `/_wafish/auth/callback/website/google`.
For a provider registration or existing visitor accounts tied to `https://localhost:7443`, start with `ExternalLogin__GatewayHost=localhost`.
Wafish scopes visitor account IDs to the website origin. Switching hostnames requires a new sign-in.
Select **Community demo** for the local host account. External visitors can book and manage their reservations.
The developer edition lists up to ten recently pushed public repositories for GitHub visitors.

## Routes

| Route | Access |
|---|---|
| `GET /api/events` | Public schedule and availability |
| `GET /api/me/` | Current attendee's reservations |
| `POST /api/me/{event}` | Reserve with email, optional answer, and explicit waitlist consent |
| `DELETE /api/me/{event}` | Withdraw current attendee's reservation |
| `GET /api/host/` | Assigned events |
| `GET /api/host/{event}` | Assigned event roster |
| `PUT /api/host/{event}` | Change venue, start, deadline, or cancel |

Unsafe methods require the visitor session's CSRF proof.
The API validates Wafish-issued tokens. Provider tokens stay outside the signup service.
The lightweight gateway sample remains available through `SampleProfile=Gateway`.

## Browser verification

Run against a fresh topology ID starting with `meetup-verification-`.
Install the repository browser dependencies under `src/Wafish.ReactUi/ClientApp`.
Set `WAFISH_TOPOLOGY_ID` and the active `Community`. Override `WAFISH_VISITOR_ORIGIN` for a different port or the legacy localhost origin.
Set `MEETUP_INBOX` to the dashboard's Mailpit URL to check delivery.

```bash
node --use-system-ca scripts/check-meetup.mjs
```

Restart the same topology. Add `--restart` to verify stored overrides and bookings.
Stop Mailpit and run with `--mail-offline` to exercise the outbox. Restart Mailpit and check for the waitlist email.
