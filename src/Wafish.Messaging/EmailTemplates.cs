using System.Globalization;
using System.Net.Mail;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Wafish.Messaging;

/// <summary>
/// Describes a sender and transport. Credential names refer to host-approved secret references.
/// </summary>
/// <param name="Host">The SMTP server name.</param>
/// <param name="Port">The SMTP server port.</param>
/// <param name="Security">The SMTP transport security mode.</param>
/// <param name="FromAddress">The sender mailbox.</param>
/// <param name="FromName">The sender display name.</param>
/// <param name="Username">The optional authentication username.</param>
/// <param name="Credential">The approved SMTP secret alias.</param>
/// <param name="DkimSelector">The DNS selector for the signing key.</param>
/// <param name="DkimCredential">The approved DKIM key alias.</param>
public sealed record EmailProvider(string Host, int Port, string Security, string FromAddress, string FromName,
    string? Username = null, string? Credential = null, string? DkimSelector = null, string? DkimCredential = null);

/// <summary>
/// Contains immutable email content for one template version and locale.
/// </summary>
/// <param name="Subject">The email subject.</param>
/// <param name="Text">The plain-text message.</param>
/// <param name="Html">The optional HTML message.</param>
public sealed record EmailContent(string Subject, string Text, string? Html = null);

/// <summary>
/// Identifies the selected version and its rendered content.
/// </summary>
/// <param name="Version">The immutable template version.</param>
/// <param name="Content">The email subject and bodies.</param>
public sealed record EmailPreview(long Version, EmailContent Content);

/// <summary>
/// Maintains per-website SMTP profiles and immutable template versions.
/// </summary>
/// <param name="store">The website messaging store.</param>
public sealed partial class EmailTemplates(MessagingStore store)
{
    internal static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    /// <summary>
    /// Reads the current SMTP profile for host initialization. Secrets stay in host configuration.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="purpose">The policy or action used for this operation.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<EmailProvider?> GetProviderAsync(string website, MessagePurpose purpose, CancellationToken ct = default)
    {
        using var db = await store.OpenAsync(ct);
        using var query = MessagingStore.Command(db, null, "SELECT profile FROM messaging_providers WHERE site=$p0 AND purpose=$p1",
            store.Site(website).Origin, purpose.ToString());
        var profile = await query.ExecuteScalarAsync(ct) as string;
        return profile == null ? null : JsonSerializer.Deserialize<EmailProvider>(profile, Json);
    }

    /// <summary>
    /// Gets the latest version for a website and locale, or zero when no version exists.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="name">The website template or list identifier.</param>
    /// <param name="locale">The template language tag.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<long> LatestVersionAsync(string website, string name, string locale, CancellationToken ct = default)
    {
        using var db = await store.OpenAsync(ct);
        using var query = MessagingStore.Command(db, null,
            "SELECT coalesce(max(version),0) FROM messaging_templates WHERE site=$p0 AND name=$p1 AND locale=$p2",
            store.Site(website).Origin, name, Locale(locale));
        return (long)(await query.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// Saves the sender profile for one purpose. Jobs keep their original profile snapshot.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="purpose">The policy or action used for this operation.</param>
    /// <param name="profile">The SMTP sender and credential references.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task SetProviderAsync(string website, MessagePurpose purpose, EmailProvider profile, CancellationToken ct = default)
    {
        var site = store.Site(website);
        if (!Enum.IsDefined(purpose) || Uri.CheckHostName(profile.Host) == UriHostNameType.Unknown || profile.Port is < 1 or > 65535 ||
            profile.Security is not ("StartTls" or "Tls" or "Loopback") ||
            profile.Security == "Loopback" && !(Uri.TryCreate("http://" + profile.Host, UriKind.Absolute, out var host) && host.IsLoopback) ||
            !Mailbox(profile.FromAddress) || profile.FromName is not { Length: > 0 and <= 200 } || profile.FromName.Any(char.IsControl) ||
            purpose == MessagePurpose.Subscription && (!MessagingRules.Key(profile.DkimSelector) ||
                profile.DkimCredential == null || !site.CredentialReferences.ContainsKey(profile.DkimCredential)) ||
            (profile.Username is null) != (profile.Credential is null) ||
            profile.Credential != null && (!site.CredentialReferences.ContainsKey(profile.Credential) || profile.Security == "Loopback"))
        {
            throw new ArgumentException("Invalid SMTP profile.");
        }

        using var db = await store.OpenAsync(ct);
        using var save = MessagingStore.Command(db, null, """
            INSERT INTO messaging_providers VALUES($p0,$p1,$p2)
            ON CONFLICT(site,purpose) DO UPDATE SET profile=excluded.profile
            """, site.Origin, purpose.ToString(), JsonSerializer.Serialize(profile, Json));
        await save.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Appends a template version under its website, template name, and locale.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="name">The website template or list identifier.</param>
    /// <param name="locale">The template language tag.</param>
    /// <param name="content">The email subject and bodies.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<long> PublishAsync(string website, string name, string locale, EmailContent content, CancellationToken ct = default)
    {
        var origin = store.Site(website).Origin;
        if (!MessagingRules.Key(name))
        {
            throw new ArgumentException("Invalid template name.");
        }

        ValidateContent(content);
        using var db = await store.OpenAsync(ct);
        using var save = MessagingStore.Command(db, null, """
            INSERT INTO messaging_templates(site,name,locale,version,subject,plain,html)
            SELECT $p0,$p1,$p2,coalesce(max(version),0)+1,$p3,$p4,$p5 FROM messaging_templates
            WHERE site=$p0 AND name=$p1 AND locale=$p2 RETURNING version
            """, origin, name, Locale(locale), content.Subject, content.Text, content.Html);
        return (long)(await save.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// Renders the current version using the same code as delivery submission.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="name">The website template or list identifier.</param>
    /// <param name="locale">The template language tag.</param>
    /// <param name="variables">The named template substitutions.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<EmailPreview> PreviewAsync(string website, string name, string locale, Dictionary<string, string> variables, CancellationToken ct = default)
    {
        return await PreviewAsync(website, name, locale, variables, null, ct);
    }

    /// <summary>
    /// Renders the same published version that the operator selected for the test.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="name">The published template name.</param>
    /// <param name="locale">The template language tag.</param>
    /// <param name="variables">The values used for template substitutions.</param>
    /// <param name="version">The selected version, or null for the latest.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<EmailPreview> PreviewAsync(string website, string name, string locale, Dictionary<string, string> variables, long? version, CancellationToken ct)
    {
        using var db = await store.OpenAsync(ct);
        return await RenderAsync(db, null, store.Site(website).Origin, name, Locale(locale), variables, ct, version);
    }

    /// <summary>
    /// Reads the source and variable names for an immutable website template.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="name">The template name.</param>
    /// <param name="locale">The template language tag.</param>
    /// <param name="version">The published version to display.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<(EmailContent Content, string[] Variables)> ReadVersionAsync(string website, string name, string locale, long version, CancellationToken ct)
    {
        using var db = await store.OpenAsync(ct);
        var source = await ReadSourceAsync(db, null, store.Site(website).Origin, name, Locale(locale), version, ct);
        var content = source.Content;
        var variables = new[] { content.Subject, content.Text, content.Html ?? "" }
            .SelectMany(part => Variable().Matches(part).Select(match => match.Groups[1].Value))
            .Distinct(StringComparer.Ordinal).ToArray();
        return (content, variables);
    }

    /// <summary>
    /// Renders the selected locale and encodes substitutions in HTML.
    /// </summary>
    /// <param name="db">The open business database connection.</param>
    /// <param name="tx">The business transaction.</param>
    /// <param name="origin">The canonical website origin.</param>
    /// <param name="name">The website template or list identifier.</param>
    /// <param name="locale">The template language tag.</param>
    /// <param name="variables">The named template substitutions.</param>
    /// <param name="ct">The operation cancellation token.</param>
    /// <param name="version">The selected version, or null for the latest.</param>
    internal static async Task<EmailPreview> RenderAsync(SqliteConnection db, SqliteTransaction? tx, string origin,
        string name, string locale, Dictionary<string, string> variables, CancellationToken ct, long? version = null)
    {
        var source = await ReadSourceAsync(db, tx, origin, name, locale, version, ct);
        ArgumentNullException.ThrowIfNull(variables);
        string Expand(string source, int limit, bool html = false)
        {
            var result = new StringBuilder(source.Length);
            var position = 0;
            foreach (Match match in Variable().Matches(source))
            {
                if (!variables.TryGetValue(match.Groups[1].Value, out var value) || value is null || value.Length > limit)
                {
                    throw new ArgumentException("Missing or invalid template variable.");
                }
                var replacement = html ? HtmlEncoder.Default.Encode(value) : value;
                if (result.Length + match.Index - position + replacement.Length > limit)
                {
                    throw new ArgumentException("Rendered email exceeds its size limit.");
                }
                result.Append(source, position, match.Index - position).Append(replacement);
                position = match.Index + match.Length;
            }
            if (result.Length + source.Length - position > limit)
            {
                throw new ArgumentException("Rendered email exceeds its size limit.");
            }
            return result.Append(source, position, source.Length - position).ToString();
        }

        var content = new EmailContent(Expand(source.Content.Subject, 200), Expand(source.Content.Text, 16000),
            source.Content.Html == null ? null : Expand(source.Content.Html, 16000, html: true));
        ValidateContent(content);
        return new(source.Version, content);
    }

    /// <summary>
    /// Loads a published version, selecting the newest when the caller omits its number.
    /// </summary>
    /// <param name="db">The open business database.</param>
    /// <param name="tx">The current transaction, when present.</param>
    /// <param name="origin">The canonical website origin.</param>
    /// <param name="name">The published template name.</param>
    /// <param name="locale">The template language tag.</param>
    /// <param name="version">The selected version, or null for the latest.</param>
    /// <param name="ct">The operation cancellation token.</param>
    private static async Task<EmailPreview> ReadSourceAsync(SqliteConnection db, SqliteTransaction? tx, string origin,
        string name, string locale, long? version, CancellationToken ct)
    {
        using var query = MessagingStore.Command(db, tx, """
            SELECT version,subject,plain,html FROM messaging_templates WHERE site=$p0 AND name=$p1 AND locale=$p2
            AND ($p3 IS NULL OR version=$p3) ORDER BY version DESC LIMIT 1
            """, origin, name, locale, version);
        using var row = await query.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct))
        {
            throw new KeyNotFoundException("No matching published template.");
        }
        return new(row.GetInt64(0), new(row.GetString(1), row.GetString(2), row.IsDBNull(3) ? null : row.GetString(3)));
    }

    /// <summary>
    /// Checks that the input contains one mailbox address without a display name.
    /// </summary>
    /// <param name="email">The destination mailbox.</param>
    internal static bool Mailbox(string? email) => email is { Length: > 0 and <= 254 } && !email.Any(char.IsControl) &&
        MailAddress.TryCreate(email, out var address) && address.Address == email && email.Contains('@');

    /// <summary>
    /// Validates and normalizes a template language tag.
    /// </summary>
    /// <param name="locale">The template language tag.</param>
    internal static string Locale(string locale)
    {
        if (locale is not { Length: > 0 and <= 35 } || !locale.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            throw new ArgumentException("Invalid template locale.");
        }

        return CultureInfo.GetCultureInfo(locale).Name;
    }

    /// <summary>
    /// Checks email body sizes and rejects invalid header text.
    /// </summary>
    /// <param name="content">The email subject and bodies.</param>
    private static void ValidateContent(EmailContent content)
    {
        if (content.Subject is not { Length: > 0 and <= 200 } || content.Subject.Any(char.IsControl) ||
            content.Text is not { Length: > 0 and <= 16000 } || content.Html?.Length > 16000)
        {
            throw new ArgumentException("Invalid email content.");
        }
    }

    /// <summary>
    /// Matches a named template variable.
    /// </summary>
    [GeneratedRegex(@"\{\{\s*([A-Za-z][A-Za-z0-9_]*)\s*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex Variable();
}
