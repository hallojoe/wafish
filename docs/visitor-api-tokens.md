# Wafish-issued API tokens

ExternalLogin supports two API token modes. `ProviderForwarding` remains the default.
`WafishIssued` converts a verified visitor session into an application JWT inside the gateway.
GitHub access tokens remain discarded. The browser receives only its opaque session cookie.

## Configure a website

Add these fields to the existing website profile:

```json
{
  "id": "website",
  "origin": "https://example.com",
  "apiTokens": {
    "signingKeyReference": "Secrets:VisitorSigningKey",
    "verificationKeyReferences": ["Secrets:PreviousVisitorPublicKey"],
    "lifetimeSeconds": 300
  },
  "apiTargets": [{
    "id": "support",
    "tokenMode": "WafishIssued",
    "applicationPolicy": "support-user",
    "audience": "support-api",
    "origins": ["https://support.internal"],
    "requiredScopes": ["support:write"]
  }]
}
```

Keep the website's existing provider definitions. The example shows only the added token settings.
Remove `verificationKeyReferences` when there is no previous key.
The signing reference resolves to an RSA private PEM key from host configuration. Use a deployment secret provider.
Keys must contain 2048–8192 bits. Signing uses RS256. Never store private keys in controller payloads or static assets.

Register an application authorization policy:

```csharp
builder.Services.AddAuthorization(options =>
    options.AddPolicy("support-user", policy => policy.RequireAuthenticatedUser()));
```

This example permits every authenticated visitor. Add application claims or authorization requirements for restricted operations.
The configured policy must pass before issuance. Granted scopes come from the target configuration, not provider OAuth grants.
Bind the API route with `site`, `mode: api`, and `apiTarget: support`.
Existing unsafe-method CSRF checks remain mandatory.

Tokens contain the website account ID as `sub`, the configured audience, explicit scopes, a unique `jti`, and bounded timestamps.
The issuer is exactly `https://example.com/_wafish/auth`. Token lifetime is 30–300 seconds.
The proxy injects the bearer token only for an allowed HTTPS destination origin.
Visitor cookies, incoming authorization, and CSRF headers are removed before forwarding.
There is no browser token-export endpoint.

## Durable accounts

`AddWafishStorage()` registers the SQLite implementation of `IVisitorAccountRepository`.
Accounts are keyed by canonical website origin, provider ID, validated issuer, and verified provider subject.
Email addresses never identify or merge accounts. Concurrent first logins resolve to the same opaque account ID.
Existing provider-forwarding profiles do not require account resolution.

Resolution happens during login. The encrypted Redis session retains the account ID and website origin.
A failed resolution returns HTTP 503 without creating a visitor cookie.
Existing sessions can issue tokens while the account service is unavailable.
Sessions created before enabling this mode require another login.

Managed gateways use the controller account service over their authenticated certificate connection.
The deployment configuration must explicitly include the website origin in `visitorSites`:

```json
"visitorSites": ["https://example.com"]
```

The controller checks enrollment, certificate validity, revocation, group assignment, and the assigned website allowlist.
Private signing keys remain on gateways. Managed gateways never fall back to independent local accounts during controller outages.
The same website identity therefore keeps one account ID across gateway replicas.

## Validate tokens in an API

Reference `Microsoft.AspNetCore.Authentication.JwtBearer` and configure strict issuer and audience validation:

```csharp
builder.Services.AddAuthentication("Bearer").AddJwtBearer("Bearer", options =>
{
    options.MetadataAddress = "https://example.com/_wafish/auth/token-metadata";
    options.MapInboundClaims = false;
    options.Audience = "support-api";
    options.TokenValidationParameters.ValidIssuer = "https://example.com/_wafish/auth";
    options.TokenValidationParameters.ValidAlgorithms = ["RS256"];
    options.TokenValidationParameters.ValidateIssuer = true;
    options.TokenValidationParameters.ValidateAudience = true;
    options.TokenValidationParameters.ValidateLifetime = true;
    options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);
});
builder.Services.AddAuthorization(options => options.AddPolicy("support", policy =>
    policy.RequireAuthenticatedUser().RequireAssertion(context =>
        context.User.FindAll("scope").SelectMany(claim => claim.Value.Split(' ')).Contains("support:write"))));
```

Apply the `support` policy to the API endpoint.
JWT metadata provides the issuer and JWKS location. It does not make Wafish an OIDC authorization server.
JWKS contains public RSA verification parameters only.

## Key rotation and logout

Use the same signing configuration across replicas. Key IDs derive from public key material.

1. Add the next public key reference to every replica's verification references.
2. Replace the private key at the existing signing reference on each replica.
3. Keep the previous public key reference for at least six minutes after the final replica stops signing with it.
4. Remove the previous reference after that interval.

The issuer retains recently observed public keys for six minutes. Configured public references preserve verification across restarts.
At most eight verification keys are retained per website. Rapid rotation fails closed when this bound is reached.
Changes to signing references do not invalidate visitor cookies.

Logout prevents subsequent requests from issuing tokens. In-flight requests can complete.
Already issued API tokens expire normally, within five minutes plus the API's configured clock skew.
This delivery does not add immediate JWT revocation or export tokens for browser-managed API calls.

## GitHub sample

The Aspire GitHub profile now starts the support API without Keycloak.
It creates a development-only RSA key in the topology's private data directory.
The support API validates issuer, audience, RS256 signatures, lifetime, and the application scope.
Production deployments must supply their own signing-key secret references.
GitHub client ID, client secret, and callback URL remain unchanged.
