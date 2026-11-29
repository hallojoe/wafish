namespace Wafish.Plugins;

/// <summary>
/// Marks an authenticated visitor request. Contains no credentials or claims.
/// </summary>
/// <param name="SiteId">The configured site that authenticated the visitor.</param>
public sealed record GatewayVisitorIdentityFeature(string SiteId);
