# Wafish.Administration

[README](README.md) · [Agent notes](AGENTS.md) · [GitHub issues](https://github.com/hallojoe/wafish/issues) · [Project index](../../docs/projects.md)

## Intro

This project provides administration APIs, authentication, realtime updates, and optional AI and MCP services.

```mermaid
flowchart LR
    P0["Authenticated operator client"]
    P1["Administration APIs and hubs"]
    P2["Runtime configuration services"]
    P3["Storage repositories"]
    P0 --> P1
    P1 --> P2
    P2 --> P3
```

## Real-world example

An operator changes a route, checks the resulting revision, and inspects its request logs through an authenticated client.

## Real-world value

Operators get one management boundary that can support different user interfaces.

## What it does

- Manage routes, clusters, bindings, presets, logs, history, and settings.
- Protect administration endpoints and realtime hubs.
- Register AI and MCP only through their explicit feature methods.

## What it does not do

- Embed React pages or depend on the removed Razor dashboard.
- Provide independent remote control of another gateway process.

## Start here

Source project: [Wafish.Administration.csproj](Wafish.Administration.csproj).
Direct project references: [Wafish.Runtime](../Wafish.Runtime/README.md).

Build and verification commands are in [AGENTS.md](AGENTS.md). Future work is in [GitHub issues](https://github.com/hallojoe/wafish/issues).

## Review safety limits

Authentication attempts use bounded source and account windows. Exhaustion returns HTTP 429 with Retry-After.
See [resource limits and consumer changes](../../docs/security.md#request-resource-limits-and-retry-behavior).

## Atomic binding publication

Single and batch binding writes share the runtime publication gate.
Batches commit through revision-checked SQLite transactions. Partial failures leave active state unchanged.
Activation compensation cannot overwrite a newer successful storage revision.

## Notification accounting

`NotificationDispatcher.GetSnapshot()` reports submitted, queued, active, delivered, failed, discarded, and suppressed events.
The webhook settings GET response adds a top-level `dispatch` snapshot beside the existing `data` field.
Queue overflow counts the discarded oldest event. Shutdown counts abandoned queued and active events.
Rejected submissions after shutdown also count as discarded.
Missing subscriptions and cooldown filtering count as suppressed.
Partial endpoint delivery counts as one failed event. Counters measure events, not endpoint attempts.
Snapshots can change during active dispatch. At rest, every submitted event has one accounting category.

[Verification for review items 8–10](../../ARCHIVE.md#archive-tests-wafish-regression-evidence-review8910-readme-md).

Plugin mutations await asynchronous snapshot refresh after commit.
Install, uninstall, and upgrade controller methods now return `Task<IActionResult>`. Their HTTP contracts remain unchanged.
The authorization filter uses the corrected `Wafish.Dashboard` namespace.
See [verification](../../ARCHIVE.md#archive-tests-wafish-regression-evidence-async-retry-readme-md).

## Session lifecycle

Dashboard JWT sessions belong to the current host. Sign in through the login endpoint to obtain a usable token.
A signed token alone no longer authorizes administration access. Custom authorization delegates retain their own policy.
Sessions expire after eight hours. The registry permits at most 10,000 active sessions.
A full registry returns 503 for new logins without evicting active sessions.
Sign-out revokes presented bearer and cookie sessions. It closes their existing realtime connections.
Successful two-factor changes revoke every JWT session. Sign in again after changing two-factor settings.
Restarting the host invalidates its sessions, including deployments with a configured signing secret.
JWT sessions remain local to one host. Deployments with multiple hosts require session affinity.
Basic authentication and API keys remain request credentials. Their existing hub connections are rechecked each second.
Credential changes take effect during the next check; in-progress requests can finish.

Authorization covers built-in plugin controllers, including circuit-breaker actions.
Password login, logout, and WebAuthn login ceremonies bypass credential checks. Control-plane access checks still apply.
See [verification](../../ARCHIVE.md#archive-tests-wafish-regression-evidence-administration-lifecycle-readme-md).

## Shutdown verification

Real overview and traffic connections close during host shutdown.
Queued and in-flight notification counts remain balanced, including cancelled deliveries.
Tests verify credential exclusion and reject success audit records before persistence commits.
See [shutdown evidence](../../ARCHIVE.md#archive-tests-wafish-regression-evidence-lifetime-stress-readme-md).

## Shared mutation responses

Configuration and plugin writes return shared status, outcome, and nullable revision fields.
Failures use Problem Details. Endpoint-specific fields retain their locations.
HTTP `status` is now numeric; read `outcome` for the application result.
See [consumer migration and error mappings](../../docs/mutation-contracts.md).

## Operation permissions

Authentication runs before operation permissions. Existing hosts retain all four permissions by default.
Set `DashboardOptions.Auth.Permissions` to restrict shared credentials.
An omitted or null setting preserves administrator access. An empty array grants no permissions.
For configuration files, use `Gateway:Dashboard:Auth:Permissions`, for example `["Read"]`.
Supported values are `Read`, `ConfigurationWrite`, `PluginManagement`, and `CredentialManagement`.
Authenticated principals can supply `wafish.permission` claims with these exact names.
When present, these claims replace the shared permissions.
`Auth.AuthorizeOperation` overrides both policies and receives the request cancellation token.
Custom authentication must set an authenticated principal with a stable name for per-user rules.

Read permits inspection, configuration previews, and realtime subscriptions.
Configuration writes require `ConfigurationWrite`; plugin changes and activation previews require `PluginManagement`.
Credential management includes two-factor setup, AI connection settings, webhook secrets, and database downloads.
Denied operations record their actor, target operation, and required permission in the audit log.
Realtime permissions are rechecked each second and at subscription changes.
AI tools and MCP requests use the same policy. Direct in-process tool calls remain trusted.
Login and logout retain their public authentication behavior.

The new endpoints are `POST api/config/changes/preview`, `POST api/config/changes`, and `POST api/plugins/preview`.
The configured administration prefix applies. See [request examples](../../docs/configuration-changes.http) and [workflow](../../docs/configuration-changes.md).

## Operational controls

Protected endpoints expose latency buckets, cache purge, plugin drain progress, and redacted diagnostic bundles.
Binding previews expose WAF exclusions. Binding mutations audit exclusion changes, including batch operations.
Backup downloads use the provider-owned backup contract.

See [registration and operations](../../docs/registration-operations-contracts.md) for limits, configuration, and compatibility.

## Atomic change sets

Versioned change sets combine routes, clusters, and plugin bindings in one transaction.
See [change-set contracts](../../docs/configuration-policy-contracts.md) for API examples, revisions, permissions, and recovery.

## AI token limits

Select provider `openai` for OpenAI chat-completion endpoints, including endpoints reached through a proxy.
Connection tests, chat streams, and notification completions use `max_completion_tokens` for this provider.
Other providers, including `custom`, retain `max_tokens` for compatibility.
The `AI:MaxTokens` setting and saved configuration remain unchanged. Connection tests retain their five-token limit.
OpenAI counts reasoning tokens within this limit. See the [OpenAI parameter reference](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create).

## OpenAI tools and reasoning

Some models reject function tools with reasoning on the Chat Completions endpoint.
For that specific OpenAI HTTP 400 response, the Assistant retries once with `reasoning_effort: none`.
The retry and its tool-result follow-up keep reasoning disabled for that exchange. Saved settings remain unchanged.
Other errors and providers do not trigger this fallback. A failed retry remains visible.
Using reasoning together with tools on those models requires a Responses API integration.
See the [OpenAI Chat Completions reference](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create).

Tool-result requests include their originating assistant tool calls and matching call IDs.
Write tools remain pending until user confirmation. Mixed batches report that pending status to the model.

## Route redirects

The `redirect` plugin supports fixed targets, path and host templates, and HTTPS enforcement.
Routes can omit clusters. Active redirects run before YARP requires a backend.
Other requests on routes without clusters return `503`.
Manage bindings and preview sample requests through the existing plugin editor.
See the [redirect reference](../Wafish.Plugin.Redirect/README.md) for validation, policies, and setup.

## WebAuthn authenticators

Opt-in passkeys and FIDO2 security keys support the configured JWT account.
Enrollment and removal require credential-management permission and fresh password/TOTP proof.
Successful credential changes revoke JWT sessions. Password/TOTP login remains available for recovery.
See [configuration, limits, and recovery](../../docs/administration-webauthn.md).

## Private operator views

Authenticated account owners can save named filters and columns through `/api/operator-views`.
Read permission allows personal preference writes. Shared API keys and anonymous access have no private preference owner.
Writes require an explicit request header and enforce supplied origins. Ownership never comes from client input.
See [ownership, storage, API examples, and limits](../../docs/operator-views.md).

## Managed deployment

See [controller and gateway deployment](../../docs/managed-deployment.md) for enrollment, rollout, recovery, and storage boundaries.

Visitor provider management is explicit through `AddWafishVisitorProviderAdministration()`.
It supports combined hosts and dedicated controllers. See [provider management](../../docs/visitor-provider-management.md).

Controller account read/change endpoints require enrolled client certificates and assigned website scope.
See [visitor account linking](../../docs/visitor-account-linking.md).

## Console discovery

The console reads sign-in settings from `api/console/v1/bootstrap` under the administration prefix. After sign-in, `api/console/v1/capabilities` returns the target identity, role, and installed features. Set `Gateway:Console:DisplayName` to label a target.
