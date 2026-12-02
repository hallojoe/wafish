# Wafish.Console

Run this ASP.NET Core host to administer multiple trusted gateways and controllers. Publish it with `dotnet publish tools/Wafish.Console -c Release`. The host serves the same compiled UI as the embedded console.

Configure one dedicated HTTPS browser hostname per target. Route those DNS names to this host and configure its Kestrel certificate. Give the host network access to each administration endpoint. The target validates operator credentials. The proxy preserves the public host for origin checks and upstream TLS. The upstream certificate must cover the public console hostname. Include the internal hostname when gateways also connect there. Trust the issuing CA on the console host.

```json
{
  "Console": {
    "Targets": {
      "east": {
        "Origin": "https://east-console.example.com",
        "Address": "https://east.internal.example.com/wafish"
      },
      "fleet": {
        "Origin": "https://fleet-console.example.com",
        "Address": "https://controller.internal.example.com/ops"
      }
    }
  }
}
```

Open either configured origin to select a target. Each target has its own sign-in, cookies, and browser storage. The proxy preserves the selected public host for origin checks. Configure that host in the target's allowed hosts and WebAuthn settings. Configure host-only session cookies. Terminate HTTPS at Kestrel or forward HTTPS to Kestrel from an authenticated edge.

The development AppHost registers one loopback console and gateway. HTTP is accepted only for development loopback addresses.
