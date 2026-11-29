using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Plugins;

namespace Wafish.Plugin.ClaimsTransform;

/// <summary>
/// Registers the services and pipeline hooks for the claims transform plugin.
/// </summary>
public sealed class ClaimsTransformPlugin : IGatewayPlugin
{
    public string PluginId => "claims-transform";
    public string DisplayName => "Claims transform";
    public string Version => "1.0";
    public PluginManifest Manifest => new(PluginId, DisplayName, Version, [PluginScope.Route],
        [PluginCapability.RequestMiddleware], 150, new(RequestMiddleware: true),
        [new(1, "builtin://plugins/claims-transform/schemas/config-v1.json", """
        {"type":"object","additionalProperties":false,"required":["mappings"],"properties":{
          "pathTemplate":{"type":"string","maxLength":8192,"title":"Downstream path template"},
          "mappings":{"type":"array","minItems":1,"maxItems":32,"items":{"type":"object","additionalProperties":false,"required":["claim","target","name"],"properties":{
            "claim":{"type":"string","minLength":1,"maxLength":256},
            "target":{"type":"string","enum":["Header","Query","Path"],"default":"Header"},
            "name":{"type":"string","minLength":1,"maxLength":256},
            "required":{"type":"boolean","default":true}
          }}}
        }}
        """), new(2, "builtin://plugins/claims-transform/schemas/config-v2.json", """
        {"type":"object","additionalProperties":false,"required":["principalRules"],"properties":{
          "pathTemplate":{"type":"string","maxLength":8192},
          "mappings":{"type":"array","maxItems":32,"items":{"type":"object","additionalProperties":false,"required":["claim","target","name"],"properties":{
            "claim":{"type":"string","minLength":1,"maxLength":256},"target":{"type":"string","enum":["Header","Query","Path"]},
            "name":{"type":"string","minLength":1,"maxLength":256},"required":{"type":"boolean","default":true}}}},
          "principalRules":{"type":"array","minItems":1,"maxItems":32,"items":{"type":"object","additionalProperties":false,"required":["action","authenticationType","claim"],"properties":{
            "action":{"type":"string","enum":["Add","Replace","Remove"]},"authenticationType":{"type":"string","minLength":1,"maxLength":256},
            "claim":{"type":"string","minLength":1,"maxLength":256},"value":{"type":"string","minLength":1,"maxLength":4096},
            "sourceClaim":{"type":"string","minLength":1,"maxLength":256},"issuer":{"type":"string","minLength":1,"maxLength":256},
            "sourceIssuer":{"type":"string","minLength":1,"maxLength":256},"required":{"type":"boolean","default":true}}}}
        }}
        """)], "Transform request-owned principals before authorization and map claims into downstream requests.")
    { RequiredHostCapabilities = [new("wafish.claims-transform", 2)] };

    /// <inheritdoc/>
    public void ConfigureServices(IServiceCollection services, object? pluginOptions = null)
    {
    }

    /// <inheritdoc/>
    public void ConfigureMiddleware(IApplicationBuilder app)
    {
    }

    /// <inheritdoc/>
    public void ConfigureProxyPipeline(IReverseProxyApplicationBuilder proxyPipeline)
    {
    }
}
