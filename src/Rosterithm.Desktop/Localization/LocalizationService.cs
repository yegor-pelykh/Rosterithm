using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Windows;
using System.Windows.Markup;
using Rosterithm.Application.Settings;

namespace Rosterithm.Desktop.Localization;

public sealed class LocalizationService : INotifyPropertyChanged
{
    private readonly ResourceManager _resourceManager = new(
        "Rosterithm.Desktop.Resources.Strings",
        typeof(LocalizationService).Assembly
    );

    public static LocalizationService Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public CultureInfo Culture { get; private set; } = ResolveCulture(AppSettingsPolicy.DetectSystemLanguage());

    public string this[string key]
    {
        get
        {
            if (string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }

            return GetString(key, Culture);
        }
    }

    public string GetString(string key, string languageCode)
    {
        return GetString(key, ResolveCulture(languageCode));
    }

    public string GetString(string key, CultureInfo culture)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        return _resourceManager.GetString(key, culture) ?? key;
    }

    public string Format(string key, params object?[] args)
    {
        return Format(key, Culture, args);
    }

    public string Format(string key, CultureInfo culture, params object?[] args)
    {
        return string.Format(culture, GetString(key, culture), args);
    }

    public void SetLanguage(string? languageCode)
    {
        Culture = ResolveCulture(languageCode);
        CultureInfo.DefaultThreadCurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.CurrentCulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
        if (System.Threading.Thread.CurrentThread.GetApartmentState() != ApartmentState.Unknown)
        {
            System.Threading.Thread.CurrentThread.CurrentCulture = Culture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = Culture;
        }

        ApplyCultureToOpenWindows();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));
    }

    public void ApplyCultureToOpenWindows()
    {
        var application = System.Windows.Application.Current;
        if (application is null)
        {
            return;
        }

        var language = XmlLanguage.GetLanguage(Culture.IetfLanguageTag);
        foreach (Window window in application.Windows)
        {
            window.Language = language;
        }
    }

    public static string NormalizeLanguageCode(string? languageCode)
    {
        var code = (languageCode ?? string.Empty).Trim().ToLowerInvariant();
        return code switch
        {
            "ru" => "ru",
            "uk" => "uk",
            "en" => "en",
            _ => AppSettingsPolicy.FallbackLanguage,
        };
    }

    public static CultureInfo ResolveCulture(string? languageCode)
    {
        return NormalizeLanguageCode(languageCode) switch
        {
            "ru" => new CultureInfo("ru-RU"),
            "uk" => new CultureInfo("uk-UA"),
            _ => new CultureInfo("en-US"),
        };
    }
}
