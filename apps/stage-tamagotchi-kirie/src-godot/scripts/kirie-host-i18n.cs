/// <summary>
/// Minimal host-side translator with locale fallback.
///
/// Port of the host needs of Electron's
/// <c>src/main/libs/i18n/index.ts</c> (<c>createI18n</c>): translated
/// locales hold only the strings that are translated, so a missing key
/// shows English, as it does in the renderers; a wholly unknown key
/// returns the key itself. The full intlify machinery (plural rules, list
/// interpolation, locale detection, reactivity) stays in the renderers —
/// the host only needs stable strings for things like tray menus, so this
/// covers the lookup chain plus simple <c>{named}</c> interpolation.
/// </summary>
internal sealed class KirieHostI18n
{
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> _messages;
    private readonly string _fallbackLocale;
    private readonly Action<string, string>? _onMissing;
    private string? _locale;

    /// <param name="messages">Per-locale tables, keyed by locale then message key.</param>
    /// <param name="locale">Active locale; null means the fallback locale.</param>
    /// <param name="fallbackLocale">Locale used when the active one has no translation (English, like Electron).</param>
    public KirieHostI18n(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> messages,
        string? locale,
        string fallbackLocale = "en",
        Action<string, string>? onMissing = null)
    {
        _messages = messages ?? throw new ArgumentNullException(nameof(messages));
        _locale = locale;
        _fallbackLocale = fallbackLocale ?? throw new ArgumentNullException(nameof(fallbackLocale));
        _onMissing = onMissing;
    }

    /// <summary>Active locale. Setting it switches every later lookup, like Electron's locale signal.</summary>
    public string? Locale
    {
        get => _locale;
        set => _locale = value;
    }

    /// <summary>Translates a key, falling back to English and then to the key itself.</summary>
    public string T(string key)
    {
        return T(key, null);
    }

    /// <summary>Translates a key and fills <c>{named}</c> placeholders.</summary>
    public string T(string key, IReadOnlyDictionary<string, string>? named)
    {
        ArgumentNullException.ThrowIfNull(key);
        var template = Lookup(_locale, key) ?? Lookup(_fallbackLocale, key);
        if (template is null)
        {
            // A key that English lacks is reported the same way, in the fallback locale.
            _onMissing?.Invoke(_fallbackLocale, key);
            template = key;
        }
        if (named is null)
        {
            return template;
        }

        foreach (var pair in named)
        {
            template = template.Replace($"{{{pair.Key}}}", pair.Value, StringComparison.Ordinal);
        }

        return template;
    }

    private string? Lookup(string? locale, string key)
    {
        if (locale is null)
        {
            return null;
        }

        return _messages.TryGetValue(locale, out var table) && table.TryGetValue(key, out var text)
            ? text
            : null;
    }
}
