using Microsoft.Web.WebView2.Core;
using Windows.Storage;

namespace FluentBrowser.Shared;

internal static class TrackingPreventionService
{
    public const string SettingName = "TrackingPreventionLevel";
    public const string Basic = "Basic";
    public const string Balanced = "Balanced";
    public const string Strict = "Strict";
    public const string DefaultLevel = Balanced;

    public static string GetLevel()
    {
        return ApplicationData.Current.LocalSettings.Values[SettingName] as string switch
        {
            Basic => Basic,
            Strict => Strict,
            _ => Balanced
        };
    }

    public static CoreWebView2TrackingPreventionLevel GetCoreLevel(string? level = null)
    {
        return ((level ?? GetLevel())) switch
        {
            Basic => CoreWebView2TrackingPreventionLevel.Basic,
            Strict => CoreWebView2TrackingPreventionLevel.Strict,
            _ => CoreWebView2TrackingPreventionLevel.Balanced
        };
    }

    public static void Apply(CoreWebView2Profile profile, string? level = null)
    {
        profile.PreferredTrackingPreventionLevel = GetCoreLevel(level);
    }
}
