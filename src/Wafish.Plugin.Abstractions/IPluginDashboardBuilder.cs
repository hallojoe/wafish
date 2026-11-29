namespace Wafish.Plugins;

/// <summary>
/// Describes a navigation menu item contributed by a plugin.
/// </summary>
/// <param name="Id">The unique identifier of the navigation entry.</param>
/// <param name="LabelKey">The localization key for the navigation label.</param>
/// <param name="Url">The path the dashboard opens when the user selects this entry.</param>
/// <param name="Icon">The icon to show beside the navigation label, if supplied.</param>
/// <param name="SortOrder">The position of the entry relative to other navigation entries.</param>
public sealed record PluginNavItem(
    string Id,
    string LabelKey,
    string Url,
    string? Icon = null,
    int SortOrder = 500);

/// <summary>
/// Describes a dashboard widget (card/panel) contributed by a plugin.
/// </summary>
/// <param name="Id">The unique identifier of the dashboard widget.</param>
/// <param name="TitleKey">The localization key for the widget title.</param>
/// <param name="PartialView">The partial view that renders the widget.</param>
/// <param name="SortOrder">The position of the widget relative to other widgets.</param>
public sealed record PluginDashboardWidget(
    string Id,
    string TitleKey,
    string PartialView,
    int SortOrder = 500);

/// <summary>
/// Builder interface that plugins use to contribute Dashboard navigation items
/// and widgets during <see cref="IGatewayPlugin.ConfigureDashboard"/>.
/// </summary>
public interface IPluginDashboardBuilder
{
    /// <summary>
    /// Add a navigation menu item.
    /// </summary>
    /// <param name="item">The navigation entry supplied by the plugin.</param>
    void AddNavItem(PluginNavItem item);

    /// <summary>
    /// Add a dashboard widget for the overview page.
    /// </summary>
    /// <param name="widget">The overview widget supplied by the plugin.</param>
    void AddWidget(PluginDashboardWidget widget);

    /// <summary>
    /// Gets all collected navigation items.
    /// </summary>
    IReadOnlyList<PluginNavItem> NavItems { get; }

    /// <summary>
    /// Gets all collected dashboard widgets.
    /// </summary>
    IReadOnlyList<PluginDashboardWidget> Widgets { get; }
}
