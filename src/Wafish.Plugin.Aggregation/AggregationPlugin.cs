using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Plugins;

namespace Wafish.Plugin.Aggregation;

/// <summary>
/// Registers the services and pipeline hooks for the aggregation plugin.
/// </summary>
public sealed class AggregationPlugin : IGatewayPlugin
{
    public string PluginId => "request-aggregation";
    public string DisplayName => "JSON request aggregation";
    public string Version => "1.0";
    public PluginManifest Manifest => new(PluginId, DisplayName, Version, [PluginScope.Route],
        [PluginCapability.RequestMiddleware], 60, new(RequestMiddleware: true),
        [new(1, "builtin://plugins/request-aggregation/schemas/config-v1.json", """
        {"type":"object","additionalProperties":false,"required":["children"],"properties":{
          "maxChildren":{"type":"integer","minimum":1,"maximum":8,"default":4},
          "parallelism":{"type":"integer","minimum":1,"maximum":8,"default":4},
          "timeoutSeconds":{"type":"integer","minimum":1,"maximum":60,"default":10},
          "maxChildBytes":{"type":"integer","minimum":1,"maximum":4194304,"default":1048576},
          "maxCombinedBytes":{"type":"integer","minimum":1,"maximum":16777216,"default":4194304},
          "children":{"type":"array","minItems":1,"maxItems":8,"default":[],"items":{"type":"object","additionalProperties":false,"required":["name","routeUid","path"],"properties":{
            "name":{"type":"string","minLength":1,"maxLength":64},
            "routeUid":{"type":"string","title":"Child route","format":"wafish-route-uid","minLength":1,"maxLength":256},
            "path":{"type":"string","title":"Child path","description":"Local path. Use {route.name} or {query.name} for parent values.","minLength":1,"maxLength":4096},
            "query":{"type":"array","maxItems":32,"default":[],"items":{"type":"object","additionalProperties":false,"required":["name","value"],"properties":{
              "name":{"type":"string","minLength":1,"maxLength":64},"value":{"type":"string","minLength":1,"maxLength":4096}
            }}},
            "forwardHeaders":{"type":"array","maxItems":32,"uniqueItems":true,"default":[],"items":{"type":"string"}}
          }}}
        }}
        """), new(2, "builtin://plugins/request-aggregation/schemas/config-v2.json", """
        {"type":"object","additionalProperties":false,"required":["children"],"properties":{
          "maxChildren":{"type":"integer","minimum":1,"maximum":8,"default":4},
          "parallelism":{"type":"integer","minimum":1,"maximum":8,"default":4},
          "timeoutSeconds":{"type":"integer","minimum":1,"maximum":60,"default":10},
          "maxChildBytes":{"type":"integer","minimum":1,"maximum":4194304,"default":1048576},
          "maxCombinedBytes":{"type":"integer","minimum":1,"maximum":16777216,"default":4194304},
          "allowPartial":{"type":"boolean","default":false},
          "cacheSeconds":{"type":"integer","minimum":1,"maximum":300},
          "allowWrites":{"type":"boolean","default":false},
          "stream":{"type":"boolean","default":false},
          "maxRequestBytes":{"type":"integer","minimum":1,"maximum":1048576,"default":262144},
          "composer":{"type":"string","minLength":1,"maxLength":64},
          "composition":{"type":"object","maxProperties":32,"additionalProperties":{"type":"object","additionalProperties":false,"required":["child"],"properties":{
            "child":{"type":"string","minLength":1,"maxLength":64},"pointer":{"type":"string","maxLength":1024,"default":""}}}},
          "children":{"type":"array","minItems":1,"maxItems":8,"items":{"type":"object","additionalProperties":false,"required":["name","routeUid","path"],"properties":{
            "name":{"type":"string","minLength":1,"maxLength":64},
            "routeUid":{"type":"string","format":"wafish-route-uid","minLength":1,"maxLength":256},
            "path":{"type":"string","minLength":1,"maxLength":4096},
            "optional":{"type":"boolean","default":false},
            "method":{"type":"string","enum":["GET","POST","PUT","PATCH","DELETE"],"default":"GET"},
            "body":{"type":"object","additionalProperties":false,"required":["source"],"properties":{
              "source":{"type":"string","enum":["parent","result"]},"child":{"type":"string","minLength":1,"maxLength":64},
              "pointer":{"type":"string","maxLength":1024,"default":""}}},
            "dependsOn":{"type":"array","maxItems":8,"uniqueItems":true,"items":{"type":"string","minLength":1,"maxLength":64}},
            "inputs":{"type":"array","maxItems":32,"items":{"type":"object","additionalProperties":false,"required":["name","child","pointer"],"properties":{
              "name":{"type":"string","minLength":1,"maxLength":64},"child":{"type":"string","minLength":1,"maxLength":64},"pointer":{"type":"string","maxLength":1024}}}},
            "query":{"type":"array","maxItems":32,"items":{"type":"object","additionalProperties":false,"required":["name","value"],"properties":{
              "name":{"type":"string","minLength":1,"maxLength":64},"value":{"type":"string","minLength":1,"maxLength":4096}}}},
            "forwardHeaders":{"type":"array","maxItems":32,"uniqueItems":true,"items":{"type":"string"}}
          }}}
        }}
        """)], "Combine bounded JSON reads with dependencies, explicit writes, partial results, and NDJSON output.")
    { RequiredHostCapabilities = [new("wafish.request-aggregation", 4)] };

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
