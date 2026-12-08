# Wafish Messaging implementation plan

**Status:** All eleven email milestones are complete. The optional Messaging App is ready for local use and review.

The first release lets a trusted application send transactional email through Wafish. The second adds subscriptions and campaigns.

## Architecture

- Hosts opt into Messaging. Operators enable it for individual websites. Runtime-only gateways keep their existing dependencies.
- Wafish owns contacts, consent, campaigns, templates, provider settings, and delivery history.
- Store Wafish business records and their outbox entries in the same SQLite transaction.
- Use PostgreSQL for Besitos queues and the protected recipient journal. Start with embedded workers.
- Use generic SMTP for email. Keep producer contracts independent of the delivery channel and provider.
- Reuse the Meetup Aspire topology. It already provides PostgreSQL, Mailpit, and a booking workflow that generates email.

See the [Wafish package boundaries](docs/architecture.md), [Meetup walkthrough](samples/Meetup/README.md), and [Besitos protected SMTP contract](https://github.com/hallojoe/besitos/blob/main/.github/docs/protected-email.md).

## Milestones

Complete milestones in order. Check each item when its acceptance tests pass. Add the commit and test evidence under the item.

- [x] **M01 — Verify the integration.** Pin compatible Besitos packages. Exercise PostgreSQL queues, the protected SMTP sender, and its journal on .NET 10 and 11.
  - NuGet packages: Besitos, Delivery, Storage, Worker, Postgres, and Email all resolved at `1.0.1-pre` on both frameworks.
  - Executable: [Wafish.Messaging.Integration](tests/Wafish.Messaging.Integration/Program.cs). Topology: `meetup-verification-messaging-01`.
  - .NET 10 operation `12b80231-f875-4308-a056-b29e40c1448c` and .NET 11 operation `ff6dea45-ee92-4cd3-88e6-bfaa2ef4d9b6` passed.
  - Each operation ran in two processes with distinct queue item IDs. Each process verified one accepted journal recipient and one matching Mailpit email.
- [x] **M02 — Add the optional App.** Register Messaging explicitly. Add website enablement, SQLite migrations, and distinct transactional and subscription message types.
  - Test enabled and disabled hosts, two isolated website origins, and an existing database upgrade.
  - Verify the runtime-only consumer package graph excludes Besitos and MailKit.
  - Evidence: The dual-target regression upgraded an existing gateway database and isolated two origins. Runtime-only package graph inspection passed.
- [x] **M03 — Configure providers and templates.** Store website-specific SMTP profiles, sender identities, and credential references. Allow separate transactional and marketing profiles.
  - Add versioned HTML and plain-text templates, locale selection, escaped variables, and preview.
  - Use the same template key on two websites. Verify each sender, preview, and rendered message. Check credential redaction.
  - Evidence: Both App workflow targets verified separate website senders and HTML/text preview parity against Mailpit. The provider query regression checked credential redaction.
- [x] **M04 — Accept trusted submissions.** Accept a template, recipient, locale, variables, and caller idempotency key. Authorize the website and template.
  - Commit the immutable delivery record and pending outbox entry together. Return HTTP 202 and the delivery ID after commit.
  - Test rollback, identical concurrent requests, conflicting reuse, unauthorized requests, and delivery history. Identical retries return the original ID.
  - Evidence: Both regression targets passed concurrent retry, conflict, authorization, history isolation, and injected outbox rollback tests. Meetup exercised HTTP submission.
- [x] **M05 — Deliver transactional email.** Dispatch stable identifiers to `messaging.transactional`. Keep rendered content and sender identity stable across retries.
  - Use Besitos recipient reservations. Distinguish SMTP acceptance, permanent rejection, temporary failure, and uncertain submission.
  - Interrupt dispatch after enqueue. Interrupt delivery after SMTP acceptance. Verify replay, bounded retries, and recovery of Wafish delivery history.
  - Hold uncertain attempts for review. Require evidence, an authorized operator, and an audit record before allowing another attempt.
  - Evidence: Both targets replayed an interrupted outbox publication and recovered history after journal acceptance without a duplicate. The SMTP fixture verified permanent rejection and both operator review decisions. The SMTP fixture dropped the final acknowledgement. Reconciliation required the matching attempt and evidence. Stopping and restarting Mailpit recovered delivery `80ef6ec0-b3b4-4c7e-b1d1-387fa26a0f94` with one captured message.
- [x] **M06 — Connect the Meetup sample.** Have its notification worker submit booking messages through the trusted API. Preserve the booking transaction.
  - Reuse the pending notification ID as the caller idempotency key. Restart after Wafish accepts and before the worker records success.
  - Book, cancel, and promote a waitlisted visitor. Verify one expected email per event in Mailpit.
  - Evidence: Meetup browser verification passed on topology `meetup-verification-msg02`. All 13 expected messages reached Mailpit. Restarting the booking worker and resubmitting notification 1 preserved the inbox count.
- [x] **M07 — Add contacts and subscriptions.** Support anonymous signup, confirmed list membership, permission-backed imports, and trusted backend registration.
  - Add consent history, visitor-authorized account linking, preferences, list unsubscribe, and website-wide marketing opt-out.
  - Under `/_wafish/messaging/`, expose public lists, subscribe, confirm, preferences, and unsubscribe. Scope tokens by website, contact, and action.
  - Rate-limit signup. Return the same public response for existing and new addresses. Keep GET requests read-only.
  - Test static-site signup, repeated confirmation, expired tokens, cross-site requests, and opt-outs. A matching email alone cannot link accounts.
  - Evidence: The static-site browser flow confirmed a signup and updated preferences. The runner verified token expiry, reuse, origin isolation, list withdrawals, permission-backed imports, and account linking. An unauthenticated link attempt returned HTTP 403.
- [x] **M08 — Run campaigns.** Freeze template versions and audience snapshots. Deduplicate overlapping lists and persist one delivery per eligible recipient.
  - Add scheduling, bounded dispatch, cancellation, progress, and independent capacity for `messaging.bulk`. Recheck eligibility immediately before submission.
  - Test overlapping lists, unsubscribe after scheduling, and cancellation during processing. Distinguish submitted messages from cancelled work.
  - Verify transactional progress during a 50,000-recipient synthetic backlog. Use a controlled transport for volume and Mailpit for a small campaign.
  - Evidence: The volume runner accepted transactional work while 50,000 unique bulk deliveries remained queued. Dispatch selected at most 100 records. Both real Besitos runtimes delivered transactional email while the bulk worker was paused. Mailpit captured the small campaign after resume.
- [x] **M09 — Protect recipients and limit retention.** Apply destination suppression before submission. Record permanent rejection and verified bounce or complaint reports.
  - Add recipient-specific one-click unsubscribe headers to protected SMTP sends. Verify DKIM coverage and the HTTPS POST flow. [RFC 8058](https://www.rfc-editor.org/rfc/rfc8058)
  - Test read-only link previews, repeated unsubscribe requests, and late suppression. Preserve journal protection throughout the supported replay window.
  - Apply documented retention rules to message content, personal data, consent evidence, and journal records. Exercise expiry and replay together.
  - Evidence: MimeKit verified the DKIM signature against the generated public key on both targets. The browser retrieved the unsubscribe link without a membership change. Two HTTPS one-click POST requests removed the membership once. Retention tests preserved campaign totals after redaction.
- [x] **M10 — Complete the administration workspace.** Cover providers, templates, contacts, lists, campaigns, queue status, deliveries, and uncertain attempts.
  - Verify an authorized operator can configure SMTP, preview a template, send a test, schedule a campaign, and cancel pending deliveries.
  - Test read-only access, website isolation, denied actions, credential redaction, and audited reconciliation.
  - Evidence: The browser created a list through the console, configured SMTP, sent a test, and scheduled and cancelled a campaign. The packaged read-only host returned HTTP 403 for writes on both frameworks. The real journal test exercised reconciliation. The messaging workspace reached 93.24% line coverage.
  - Overview and test-send follow-up: the operator can select a published template, fill its variables, preview it, and follow its delivery receipt. The Aspire browser check opened Mailpit and found the matching subject and body. Both .NET targets verified version pinning and website isolation.
- [x] **M11 — Verify and document the release.** Document host setup, trusted submission, static signup, operational recovery, and local testing.
  - Run the Release solution build, executable regression suites, React checks, browser tests, and package consumer checks.
  - Test runtime-only and Messaging-enabled consumers on .NET 10 and 11. Complete the documented Aspire walkthrough from a fresh checkout.

  - Release build: zero warnings and errors. The core runner passed 409 checks. The administration runner passed 71 checks.
  - Packages: six consumer profiles passed on .NET 10 and 11. Both target frameworks passed API compatibility checks. All seven negative package checks passed.
  - Messaging: both executable runners passed on .NET 10 and 11. The SMTP fixture exhausted five temporary failures and verified protected retry after operator review.
  - Coverage: the merged .NET 11 runs covered 91.0% of core lines, 84.7% of adapter lines, and 83.3% of administration lines.
  - Aspire: the Meetup and Messaging browser walkthroughs passed from a fresh checkout of `0570f4d` on topology `meetup-verification-msg05`. The verification AppHost was stopped.
  - Browser suite: 39 of 41 cases passed on the first run. The two timed-out cases passed on an isolated rerun.
  - React: build and 129 unit tests passed. Lint reported one existing immutability warning in `App.tsx`.

Implementation commits: `0570f4d` implements M01–M10. `0b7e606` improves large-audience selection and extends SMTP and retention verification.

## Local verification and release gates

1. Use an isolated Meetup verification topology. Get the SMTP and inbox endpoints from Aspire. [AppHost setup](Wafish.AppHost/README.md)
2. Correlate each test with a unique identifier. Assert recipient, sender, subject, rendered content, and message count. [Mailpit API](https://mailpit.axllent.org/docs/api-v1/)
3. Stop Mailpit to test connection failure. Use a controlled SMTP fixture to simulate a lost acknowledgement after acceptance.
4. Record SMTP acceptance separately from confirmed inbox delivery. Verify retries, restarts, and operator decisions against the recipient journal.
5. Mark transactional email ready after M06. Mark the full email feature ready after M11 and review the evidence for every milestone.

## Later integrations

Keep extension points for other trusted message sources, native email providers, signed provider events, SMS, and push.
The first implementation and its acceptance tests use email.
