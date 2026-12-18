using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace Rosterithm.Desktop.Localization;

public sealed class LocalizationService : INotifyPropertyChanged
{
    private readonly ResourceManager _resourceManager = new(
        "Rosterithm.Desktop.Resources.Strings",
        typeof(LocalizationService).Assembly
    );

    public static LocalizationService Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public CultureInfo Culture { get; private set; } = ResolveCulture(null);

    public string this[string key]
    {
        get
        {
            if (string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }

            return _resourceManager.GetString(key, Culture) ?? key;
        }
    }

    public string Format(string key, params object?[] args)
    {
        return string.Format(Culture, this[key], args);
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

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));
    }

    public static string NormalizeLanguageCode(string? languageCode)
    {
        var code = (languageCode ?? string.Empty).Trim().ToLowerInvariant();
        return code switch
        {
            "uk" => "uk",
            "en" => "en",
            _ => "ru",
        };
    }

    public static CultureInfo ResolveCulture(string? languageCode)
    {
        return NormalizeLanguageCode(languageCode) switch
        {
            "uk" => new CultureInfo("uk-UA"),
            "en" => new CultureInfo("en-US"),
            _ => new CultureInfo("ru-RU"),
        };
    }
}
