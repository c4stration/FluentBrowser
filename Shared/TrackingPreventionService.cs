using Microsoft.Web.WebView2.Core;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Storage;

namespace FluentBrowser.Shared;

internal static class TrackingPreventionService
{
    public const string SettingName = "TrackingPreventionLevel";
    public const string None = "None";
    public const string Basic = "Basic";
    public const string Balanced = "Balanced";
    public const string Strict = "Strict";
    public const string DefaultLevel = Balanced;

    public static string GetLevel()
    {
        return (ApplicationData.Current.LocalSettings.Values[SettingName] as string) switch
        {
            None => None,
            Basic => Basic,
            Strict => Strict,
            _ => Balanced
        };
    }

    public static CoreWebView2TrackingPreventionLevel GetCoreLevel(string? level = null)
    {
        return (level ?? GetLevel()) switch
        {
            None => CoreWebView2TrackingPreventionLevel.None,
            Basic => CoreWebView2TrackingPreventionLevel.Basic,
            Strict => CoreWebView2TrackingPreventionLevel.Strict,
            _ => CoreWebView2TrackingPreventionLevel.Balanced
        };
    }

    public static bool Apply(CoreWebView2Profile profile, string? level = null)
    {
        try
        {
            profile.PreferredTrackingPreventionLevel = GetCoreLevel(level);
            return true;
        }
        catch (COMException ex)
        {
            Debug.WriteLine($"failed to apply tracking prevention level: {ex}");
            return false;
        }
    }
}
