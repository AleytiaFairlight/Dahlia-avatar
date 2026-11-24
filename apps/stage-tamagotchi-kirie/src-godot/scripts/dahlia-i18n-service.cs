using System.Text.Json;
using System.Text.Json.Serialization;
using Eventa;
using GdKirie.EventaAdapter;
using Godot;

/// <summary>
/// AIRI locale contracts. Mirrors i18nGetLocale and i18nSetLocale in the shared
/// eventa module: the renderer owns translations, the host persists the choice.
/// AiriDesktopContracts.cs is frozen, so these live here instead of beside it.
/// </summary>
internal static class KirieI18nEvents
{
    public const string DefaultLocale = "en";

    public static readonly InvokeEventDefinition<EmptyPayload, string> SetLocale =
        new("eventa:invoke:electron:i18n:set-locale");
    public static readonly InvokeEventDefinition<string, EmptyPayload> GetLocale =
        new("eventa:invoke:electron:i18n:get-locale");

    public static KirieEventaJsonRegistry Register(KirieEventaJsonRegistry registry)
    {
        return registry
            .RegisterInvoke(
                SetLocale,
                AiriDesktopJsonContext.Default.EmptyPayload,
                KirieI18nJsonContext.Default.String)
            .RegisterInvoke(
                GetLocale,
                KirieI18nJsonContext.Default.String,
                AiriDesktopJsonContext.Default.EmptyPayload);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
internal sealed partial class KirieI18nJsonContext : JsonSerializerContext;

/// <summary>
/// Persisted app-level choices shared by the locale and app-icon services.
/// Mirrors the global app config in apps/stage-tamagotchi/src/main/configs/global.ts
/// (options.json: language, hideAppIcon). Engine-free: the directory is injected
/// so the shared test harness can point at a temp folder.
/// </summary>
internal sealed record DahliaAppPreferencesData(string Language, bool HideAppIcon);

internal sealed class DahliaAppPreferences
{
    public const string FileName = "app-options.json";
    public const string DefaultLanguage = "en";

    private readonly string _path;

    public DahliaAppPreferences(string directory)
    {
        _path = Path.Combine(directory, FileName);
        Current = Load();
    }

    public DahliaAppPreferencesData Current { get; private set; }

    public void Update(string? language = null, bool? hideAppIcon = null)
    {
        Current = new DahliaAppPreferencesData(
            NormalizeLanguage(language) ?? Current.Language,
            hideAppIcon ?? Current.HideAppIcon);
        Save();
    }

    internal static string? NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return null;
        }

        return language.Trim();
    }

    private DahliaAppPreferencesData Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(_path));
                var root = doc.RootElement;
                var language = root.TryGetProperty("language", out var languageElement)
                    && languageElement.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(languageElement.GetString())
                    ? languageElement.GetString()!.Trim()
                    : DefaultLanguage;
                var hidden = root.TryGetProperty("hideAppIcon", out var hiddenElement)
                    && (hiddenElement.ValueKind == JsonValueKind.True
                        || hiddenElement.ValueKind == JsonValueKind.False)
                    && hiddenElement.GetBoolean();
                return new DahliaAppPreferencesData(language, hidden);
            }
        }
        catch (Exception)
        {
            // A corrupt options file falls back to defaults, like the Electron autoHeal config.
        }

        return new DahliaAppPreferencesData(DefaultLanguage, false);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path) ?? ".");
            File.WriteAllText(_path, JsonSerializer.Serialize(new
            {
                language = Current.Language,
                hideAppIcon = Current.HideAppIcon,
            }));
        }
        catch (Exception error)
        {
            GD.Print($"Could not save the app preferences: {error.Message}.");
        }
    }
}

/// <summary>
/// Answers the renderer locale invokes and persists the choice.
/// Mirrors createI18nService in
/// apps/stage-tamagotchi/src/main/services/airi/i18n/index.ts.
/// </summary>
internal sealed class I18nService : IDisposable
{
    private readonly DahliaAppPreferences _preferences;
    private bool _disposed;

    public I18nService(string configDirectory)
    {
        _preferences = new DahliaAppPreferences(configDirectory);
        GD.Print($"[i18n] Locale: {_preferences.Current.Language}.");
    }

    internal I18nService(DahliaAppPreferences preferences)
    {
        _preferences = preferences;
    }

    public string Locale => _preferences.Current.Language;

    public IDisposable Attach(IEventContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var getLocale = context.RegisterInvokeHandler(
            KirieI18nEvents.GetLocale,
            (EmptyPayload _, CancellationToken _) => Task.FromResult(Locale));
        var setLocale = context.RegisterInvokeHandler(
            KirieI18nEvents.SetLocale,
            (string locale, CancellationToken _) =>
            {
                SetLocale(locale);
                return Task.FromResult(new EmptyPayload());
            });
        return new Binding(getLocale, setLocale);
    }

    public void Dispose()
    {
        _disposed = true;
    }

    internal void SetLocale(string locale)
    {
        var normalized = DahliaAppPreferences.NormalizeLanguage(locale);
        if (normalized is null)
        {
            return;
        }

        _preferences.Update(language: normalized);
        GD.Print($"[i18n] Locale set to {normalized}.");
    }

    private sealed class Binding(IDisposable first, IDisposable second) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            second.Dispose();
            first.Dispose();
        }
    }
}
