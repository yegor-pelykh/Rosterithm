using System.Globalization;
using System.IO;

namespace Rosterithm.Application.Settings;

public sealed record AppSettings
{
    public string Language { get; init; } = string.Empty;

    public string? ModelPath { get; init; }

    public int ContextSize { get; init; } = 8192;

    public int Threads { get; init; } = 8;

    public InferenceBackendPreference Backend { get; init; } = InferenceBackendPreference.Auto;

    public AppearanceSettings Appearance { get; init; } = AppearanceSettingsPolicy.CreateLight();
}

public static class AppSettingsPolicy
{
    public const string FallbackLanguage = "en";
    public const int DefaultContextSize = 8192;
    public const int DefaultThreads = 8;

    public static readonly string[] SupportedLanguages = ["ru", "uk", "en"];
    public static readonly int[] SupportedContextSizes = [4096, 8192, 16384];

    /// <summary>
    /// Maps a system/UI language name to a supported interface language; unsupported languages fall back to English.
    /// </summary>
    public static string ResolveSupportedLanguage(string? languageName)
    {
        var code = (languageName ?? string.Empty).Trim().ToLowerInvariant();
        if (code.StartsWith("ru", StringComparison.Ordinal))
        {
            return "ru";
        }

        if (code.StartsWith("uk", StringComparison.Ordinal))
        {
            return "uk";
        }

        return code.StartsWith("en", StringComparison.Ordinal) ? "en" : FallbackLanguage;
    }

    public static string DetectSystemLanguage()
    {
        try
        {
            var uiLanguage = CultureInfo.CurrentUICulture.Name;
            if (!string.IsNullOrWhiteSpace(uiLanguage))
            {
                return ResolveSupportedLanguage(uiLanguage);
            }
        }
        catch (Exception)
        {
            // Fall through to the installed UI culture or the English fallback.
        }

        try
        {
            return ResolveSupportedLanguage(CultureInfo.InstalledUICulture.Name);
        }
        catch (Exception)
        {
            return FallbackLanguage;
        }
    }

    public static AppSettings CreateDefaults(int logicalProcessors, string? systemLanguage = null)
    {
        var threads = Math.Min(DefaultThreads, Math.Max(1, logicalProcessors));
        return new AppSettings
        {
            Language = ResolveSupportedLanguage(systemLanguage ?? DetectSystemLanguage()),
            ModelPath = null,
            ContextSize = DefaultContextSize,
            Threads = threads,
            Backend = InferenceBackendPreference.Auto,
            Appearance = AppearanceSettingsPolicy.CreateLight(),
        };
    }

    /// <summary>
    /// Lenient normalization for settings loaded from disk. Invalid fields are replaced with defaults.
    /// </summary>
    public static AppSettings Normalize(AppSettings? settings, int logicalProcessors, string? systemLanguage = null)
    {
        var defaults = CreateDefaults(logicalProcessors, systemLanguage);
        if (settings is null)
        {
            return defaults;
        }

        var maxThreads = Math.Max(1, logicalProcessors);
        var language = SupportedLanguages.Contains(settings.Language, StringComparer.OrdinalIgnoreCase)
            ? settings.Language.ToLowerInvariant()
            : defaults.Language;
        var contextSize = SupportedContextSizes.Contains(settings.ContextSize)
            ? settings.ContextSize
            : defaults.ContextSize;
        var threads = settings.Threads is >= 1 && settings.Threads <= maxThreads ? settings.Threads : defaults.Threads;
        var backend = Enum.IsDefined(settings.Backend) ? settings.Backend : InferenceBackendPreference.Auto;
        var modelPath = string.IsNullOrWhiteSpace(settings.ModelPath) ? null : settings.ModelPath.Trim();

        return new AppSettings
        {
            Language = language,
            ModelPath = modelPath,
            ContextSize = contextSize,
            Threads = threads,
            Backend = backend,
            Appearance = AppearanceSettingsPolicy.Normalize(settings.Appearance),
        };
    }

    public static bool TryValidate(
        AppSettings settings,
        int logicalProcessors,
        out SettingsErrorCode error,
        out AppSettings normalized
    )
    {
        // A corrupt or manually edited null must not pass as the implicit record default.
        var appearance = settings.Appearance ?? AppearanceSettingsPolicy.CreateLight();
        var maxThreads = Math.Max(1, logicalProcessors);

        if (!SupportedLanguages.Contains(settings.Language, StringComparer.Ordinal))
        {
            error = SettingsErrorCode.InvalidLanguage;
            normalized = settings;
            return false;
        }

        if (!SupportedContextSizes.Contains(settings.ContextSize))
        {
            error = SettingsErrorCode.InvalidContextSize;
            normalized = settings;
            return false;
        }

        if (settings.Threads < 1 || settings.Threads > maxThreads)
        {
            error = SettingsErrorCode.InvalidThreads;
            normalized = settings;
            return false;
        }

        if (!Enum.IsDefined(settings.Backend))
        {
            error = SettingsErrorCode.InvalidBackend;
            normalized = settings;
            return false;
        }

        if (!AppearanceSettingsPolicy.TryValidate(appearance))
        {
            error = SettingsErrorCode.InvalidAppearance;
            normalized = settings;
            return false;
        }

        string? modelPath = null;
        if (!string.IsNullOrWhiteSpace(settings.ModelPath))
        {
            try
            {
                var fullPath = Path.GetFullPath(settings.ModelPath.Trim());
                if (!File.Exists(fullPath))
                {
                    error = SettingsErrorCode.ModelFileNotFound;
                    normalized = settings;
                    return false;
                }

                modelPath = fullPath;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                error = SettingsErrorCode.ModelFileNotFound;
                normalized = settings;
                return false;
            }
        }

        normalized = new AppSettings
        {
            Language = settings.Language,
            ModelPath = modelPath,
            ContextSize = settings.ContextSize,
            Threads = settings.Threads,
            Backend = settings.Backend,
            Appearance = AppearanceSettingsPolicy.Normalize(appearance),
        };
        error = default;
        return true;
    }
}
