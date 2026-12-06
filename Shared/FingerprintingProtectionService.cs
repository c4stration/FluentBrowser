using Microsoft.Web.WebView2.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace FluentBrowser.Shared;

internal sealed class FingerprintingProtectionService
{
    public const string SettingName = "FingerprintingProtection";
    public const string CanvasProtectionSettingName = "CanvasProtection";
    public const string AudioProtectionSettingName = "AudioProtection";
    public const string HardwareConcurrencyProtectionSettingName = "HardwareConcurrencyProtection";
    public const string GeometryProtectionSettingName = "GeometryProtection";
    public const string BrowserIdentitySettingName = "BrowserIdentity";
    public const string EdgeBrowserIdentity = "Edge";
    public const string ChromeBrowserIdentity = "Chrome";
    public const string DefaultBrowserIdentity = EdgeBrowserIdentity;
    public const string TimezoneSettingName = "TimezoneSpoofing";
    public const string DefaultTimezoneId = "UTC";

    private static readonly string ProtectionScriptTemplate =
        BrowserScriptLoader.Load("Scripts.Privacy.fingerprinting-protection.js");

    private sealed class CoreState
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public Task<string?> OriginalUserAgentMetadataTask { get; set; } =
            Task.FromResult<string?>(null);

        public string? ScriptId { get; set; }

        public bool ScriptCanvasProtection { get; set; }

        public bool ScriptAudioProtection { get; set; }

        public bool ScriptHardwareConcurrencyProtection { get; set; }

        public bool ScriptGeometryProtection { get; set; }

        public bool NavigationProtected { get; set; }

        public bool DocumentProtected { get; set; }

        public bool NavigationCanvasProtected { get; set; }

        public bool DocumentCanvasProtected { get; set; }

        public bool NavigationAudioProtected { get; set; }

        public bool DocumentAudioProtected { get; set; }

        public bool NavigationHardwareConcurrencyProtected { get; set; }

        public bool DocumentHardwareConcurrencyProtected { get; set; }

        public bool NavigationGeometryProtected { get; set; }

        public bool DocumentGeometryProtected { get; set; }

        public string? TimezoneOverrideId { get; set; }

        public string? NavigationTimezoneOverrideId { get; set; }

        public string? DocumentTimezoneOverrideId { get; set; }

        public bool TimezoneOverrideInitialized { get; set; }

        public bool? UserAgentOverrideEnabled { get; set; }

        public bool UserAgentChromeIdentity { get; set; }

        public bool NavigationUserAgentChromeIdentity { get; set; }

        public bool DocumentUserAgentChromeIdentity { get; set; }

        public bool NavigationUserAgentOverridden { get; set; }

        public bool DocumentUserAgentOverridden { get; set; }

        public string? OriginalUserAgent { get; set; }
    }

    private readonly ConditionalWeakTable<CoreWebView2, CoreState> _states = new();

    private readonly Dictionary<
        (bool Canvas, bool Audio, bool HardwareConcurrency, bool Geometry),
        string> _protectionScripts = new();

    private volatile bool _enabled;

    public FingerprintingProtectionService()
    {
        string seed = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        foreach (bool canvas in new[] { true, false })
        {
            foreach (bool audio in new[] { true, false })
            {
                foreach (bool hardware in new[] { true, false })
                {
                    foreach (bool geometry in new[] { true, false })
                    {
                        _protectionScripts[(canvas, audio, hardware, geometry)] =
                            BuildProtectionScript(
                                seed,
                                canvas,
                                audio,
                                hardware,
                                geometry);
                    }
                }
            }
        }

        _enabled = GetEnabled();
    }

    private static string BuildProtectionScript(
        string seed,
        bool canvasProtection,
        bool audioProtection,
        bool hardwareConcurrencyProtection,
        bool geometryProtection) =>
        ProtectionScriptTemplate
            .Replace(
                "__SESSION_SEED__",
                JsonSerializer.Serialize(seed),
                StringComparison.Ordinal)
            .Replace(
                "__CANVAS_PROTECTION__",
                canvasProtection ? "true" : "false",
                StringComparison.Ordinal)
            .Replace(
                "__AUDIO_PROTECTION__",
                audioProtection ? "true" : "false",
                StringComparison.Ordinal)
            .Replace(
                "__HARDWARE_CONCURRENCY_PROTECTION__",
                hardwareConcurrencyProtection ? "true" : "false",
                StringComparison.Ordinal)
            .Replace(
                "__GEOMETRY_PROTECTION__",
                geometryProtection ? "true" : "false",
                StringComparison.Ordinal);

    public bool Enabled => _enabled;

    public static bool GetEnabled() =>
        ApplicationData.Current.LocalSettings.Values[SettingName]
            as bool? ?? false;

    public static bool GetCanvasProtectionEnabled() =>
        ApplicationData.Current.LocalSettings.Values[CanvasProtectionSettingName]
            as bool? ?? true;

    public static bool GetAudioProtectionEnabled() =>
        ApplicationData.Current.LocalSettings.Values[AudioProtectionSettingName]
            as bool? ?? true;

    public static bool GetHardwareConcurrencyProtectionEnabled() =>
        ApplicationData.Current.LocalSettings.Values[HardwareConcurrencyProtectionSettingName]
            as bool? ?? true;

    public static bool GetGeometryProtectionEnabled() =>
        ApplicationData.Current.LocalSettings.Values[GeometryProtectionSettingName]
            as bool? ?? true;

    public static string GetBrowserIdentity() =>
        ApplicationData.Current.LocalSettings.Values[BrowserIdentitySettingName]
            as string == ChromeBrowserIdentity
                ? ChromeBrowserIdentity
                : EdgeBrowserIdentity;

    private static bool UsesChromeIdentity() =>
        GetBrowserIdentity() == ChromeBrowserIdentity;

    public void SetEnabled(bool enabled) => _enabled = enabled;

    private static string GetConfiguredTimezoneId()
    {
        var settings = ApplicationData.Current.LocalSettings;
        string? timezoneId = settings.Values[TimezoneSettingName] as string;

        if (!string.IsNullOrWhiteSpace(timezoneId))
            return timezoneId.Trim();

        settings.Values[TimezoneSettingName] = DefaultTimezoneId;
        return DefaultTimezoneId;
    }

    public Task AttachAsync(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);

        bool created = false;

        CoreState state = _states.GetValue(core, _ =>
        {
            created = true;
            return new CoreState();
        });

        if (created)
        {
            state.OriginalUserAgent = core.Settings.UserAgent;
            state.OriginalUserAgentMetadataTask =
                ReadUserAgentMetadataAsync(core);

            core.PermissionRequested += OnPermissionRequested;

            core.NavigationStarting += (_, _) =>
            {
                state.NavigationProtected = state.ScriptId is not null;
                state.NavigationCanvasProtected = state.ScriptCanvasProtection;
                state.NavigationAudioProtected = state.ScriptAudioProtection;
                state.NavigationHardwareConcurrencyProtected =
                    state.ScriptHardwareConcurrencyProtection;
                state.NavigationGeometryProtected =
                    state.ScriptGeometryProtection;
                state.NavigationUserAgentOverridden =
                    state.UserAgentOverrideEnabled == true;
                state.NavigationUserAgentChromeIdentity =
                    state.UserAgentChromeIdentity;
                state.NavigationTimezoneOverrideId =
                    state.TimezoneOverrideId;
            };

            core.ContentLoading += (_, _) =>
            {
                state.DocumentProtected = state.NavigationProtected;
                state.DocumentCanvasProtected = state.NavigationCanvasProtected;
                state.DocumentAudioProtected = state.NavigationAudioProtected;
                state.DocumentHardwareConcurrencyProtected =
                    state.NavigationHardwareConcurrencyProtected;
                state.DocumentGeometryProtected =
                    state.NavigationGeometryProtected;
                state.DocumentUserAgentOverridden =
                    state.NavigationUserAgentOverridden;
                state.DocumentUserAgentChromeIdentity =
                    state.NavigationUserAgentChromeIdentity;
                state.DocumentTimezoneOverrideId =
                    state.NavigationTimezoneOverrideId;
            };
        }

        return SynchronizeAsync(core, state);
    }

    public bool NeedsReload(CoreWebView2 core) =>
        _states.TryGetValue(core, out CoreState? state) &&
        ((state.ScriptId is not null) != state.DocumentProtected ||
         (state.ScriptId is not null &&
          (state.ScriptCanvasProtection != state.DocumentCanvasProtected ||
           state.ScriptAudioProtection != state.DocumentAudioProtected ||
           state.ScriptHardwareConcurrencyProtection !=
               state.DocumentHardwareConcurrencyProtected ||
           state.ScriptGeometryProtection != state.DocumentGeometryProtected)) ||
         (state.UserAgentOverrideEnabled == true) != state.DocumentUserAgentOverridden ||
         state.UserAgentChromeIdentity != state.DocumentUserAgentChromeIdentity ||
         !string.Equals(
             state.TimezoneOverrideId,
             state.DocumentTimezoneOverrideId,
             StringComparison.Ordinal));

    private async Task SynchronizeAsync(CoreWebView2 core, CoreState state)
    {
        await state.Gate.WaitAsync();

        try
        {
            while (true)
            {
                bool desired = _enabled;
                bool desiredCanvas = desired && GetCanvasProtectionEnabled();
                bool desiredAudio = desired && GetAudioProtectionEnabled();
                bool desiredHardware = desired &&
                    GetHardwareConcurrencyProtectionEnabled();
                bool desiredGeometry = desired &&
                    GetGeometryProtectionEnabled();
                bool desiredChromeIdentity = desired && UsesChromeIdentity();
                string? desiredTimezoneId = desired
                    ? GetConfiguredTimezoneId()
                    : null;

                bool timezoneDone = state.TimezoneOverrideInitialized &&
                    state.TimezoneOverrideId == desiredTimezoneId;

                if (!timezoneDone)
                {
                    try
                    {
                        await core.CallDevToolsProtocolMethodAsync(
                            "Emulation.setTimezoneOverride",
                            JsonSerializer.Serialize(new
                            {
                                timezoneId = desiredTimezoneId ?? ""
                            }));

                        state.TimezoneOverrideId = desiredTimezoneId;
                        state.TimezoneOverrideInitialized = true;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine(
                            $"Failed to set timezone override: {ex}");
                    }
                }

                bool userAgentDone =
                    desired == (state.UserAgentOverrideEnabled == true) &&
                    state.UserAgentChromeIdentity == desiredChromeIdentity;

                if (!userAgentDone)
                {
                    try
                    {
                        await core.CallDevToolsProtocolMethodAsync(
                            "Emulation.setUserAgentOverride",
                            BuildUserAgentOverrideParameters(
                                state.OriginalUserAgent,
                                await state.OriginalUserAgentMetadataTask,
                                useChromeIdentity: desiredChromeIdentity));

                        state.UserAgentOverrideEnabled = desired;
                        state.UserAgentChromeIdentity = desiredChromeIdentity;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine(
                            $"Failed to set the user-agent override: {ex}");
                    }
                }

                bool scriptDone = desired == (state.ScriptId is not null) &&
                    (!desired ||
                     (state.ScriptCanvasProtection == desiredCanvas &&
                      state.ScriptAudioProtection == desiredAudio &&
                      state.ScriptHardwareConcurrencyProtection == desiredHardware &&
                      state.ScriptGeometryProtection == desiredGeometry));

                if (!scriptDone)
                {
                    if (desired)
                    {
                        string? previousScriptId = state.ScriptId;

                        string protectionScript = _protectionScripts[
                            (desiredCanvas, desiredAudio, desiredHardware, desiredGeometry)];

                        state.ScriptId =
                            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                                protectionScript);
                        state.ScriptCanvasProtection = desiredCanvas;
                        state.ScriptAudioProtection = desiredAudio;
                        state.ScriptHardwareConcurrencyProtection = desiredHardware;
                        state.ScriptGeometryProtection = desiredGeometry;

                        if (previousScriptId is not null)
                        {
                            core.RemoveScriptToExecuteOnDocumentCreated(
                                previousScriptId);
                        }
                    }
                    else
                    {
                        core.RemoveScriptToExecuteOnDocumentCreated(
                            state.ScriptId!);
                        state.ScriptId = null;
                        state.ScriptCanvasProtection = false;
                        state.ScriptAudioProtection = false;
                        state.ScriptHardwareConcurrencyProtection = false;
                        state.ScriptGeometryProtection = false;
                    }
                }

                if (timezoneDone && userAgentDone && scriptDone)
                    return;
                if (_enabled == desired &&
                    (!desired ||
                     (GetConfiguredTimezoneId() == desiredTimezoneId &&
                      GetCanvasProtectionEnabled() == desiredCanvas &&
                      GetAudioProtectionEnabled() == desiredAudio &&
                      GetHardwareConcurrencyProtectionEnabled() == desiredHardware &&
                      GetGeometryProtectionEnabled() == desiredGeometry &&
                      UsesChromeIdentity() == desiredChromeIdentity)))
                    return;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to synchronize fingerprinting protection: {ex}");
        }
        finally
        {
            state.Gate.Release();
        }
    }

    private sealed class UserAgentBrand
    {
        public string brand { get; set; } = "";

        public string version { get; set; } = "";
    }

    private sealed class UserAgentMetadataValues
    {
        public UserAgentBrand[] brands { get; set; } = [];

        public UserAgentBrand[] fullVersionList { get; set; } = [];

        public string platform { get; set; } = "Windows";

        public string platformVersion { get; set; } = "10.0.0";

        public string architecture { get; set; } = "x86";

        public string model { get; set; } = "";

        public bool mobile { get; set; }

        public string bitness { get; set; } = "64";

        public bool wow64 { get; set; }
    }

    private static async Task<string?> ReadUserAgentMetadataAsync(
        CoreWebView2 core)
    {
        const string script = """
            (() => {
              const data = navigator.userAgentData;
              if (!data)
                return null;

              return {
                brands: Array.from(data.brands),
                platform: data.platform,
                mobile: data.mobile
              };
            })()
            """;

        try
        {
            string result = await core.ExecuteScriptAsync(script);
            return string.IsNullOrWhiteSpace(result) || result == "null"
                ? null
                : result;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to read the original User-Agent Client Hints: {ex}");
            return null;
        }
    }

    private static string BuildUserAgentOverrideParameters(
        string? originalUserAgent,
        string? originalMetadataJson,
        bool useChromeIdentity)
    {
        string fullVersion = GetBrowserVersion(originalUserAgent);
        string majorVersion = fullVersion.Split('.')[0];
        string original = string.IsNullOrWhiteSpace(originalUserAgent)
            ? BuildFallbackEdgeUserAgent(fullVersion)
            : originalUserAgent;

        string userAgent = useChromeIdentity
            ? BuildChromeUserAgent(original, majorVersion)
            : original;

        UserAgentMetadataValues metadata = ParseUserAgentMetadata(
            originalMetadataJson,
            fullVersion,
            majorVersion);

        if (useChromeIdentity)
        {
            metadata.brands = ReplaceEdgeBrand(metadata.brands);
            metadata.fullVersionList = ReplaceEdgeBrand(metadata.fullVersionList);
        }

        var parameters = new
        {
            userAgent,
            platform = "Win32",
            userAgentMetadata = new
            {
                brands = metadata.brands,
                fullVersionList = metadata.fullVersionList,
                platform = metadata.platform,
                platformVersion = metadata.platformVersion,
                architecture = metadata.architecture,
                model = metadata.model,
                mobile = metadata.mobile,
                bitness = metadata.bitness,
                wow64 = metadata.wow64
            }
        };

        return JsonSerializer.Serialize(parameters);
    }

    private static UserAgentMetadataValues ParseUserAgentMetadata(
        string? metadataJson,
        string fullVersion,
        string majorVersion)
    {
        if (!string.IsNullOrWhiteSpace(metadataJson))
        {
            try
            {
                UserAgentMetadataValues? metadata =
                    JsonSerializer.Deserialize<UserAgentMetadataValues>(metadataJson,
                        new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        });

                if (metadata?.brands is { Length: > 0 })
                {
                    metadata.fullVersionList = BuildFullVersionList(
                        metadata.brands,
                        fullVersion);
                    return metadata;
                }
            }
            catch (JsonException ex)
            {
                Debug.WriteLine(
                    $"Failed to parse original User-Agent Client Hints: {ex}");
            }
        }

        string architecture = RuntimeInformation.ProcessArchitecture is
            Architecture.Arm or Architecture.Arm64
                ? "arm"
                : "x86";
        string bitness = Environment.Is64BitProcess ? "64" : "32";

        return new UserAgentMetadataValues
        {
            brands =
            [
                new() { brand = "Not_A Brand", version = "99" },
                new() { brand = "Chromium", version = majorVersion },
                new() { brand = "Microsoft Edge", version = majorVersion }
            ],
            fullVersionList =
            [
                new() { brand = "Not_A Brand", version = "99.0.0.0" },
                new() { brand = "Chromium", version = fullVersion },
                new() { brand = "Microsoft Edge", version = fullVersion }
            ],
            platform = "Windows",
            platformVersion = "10.0.0",
            architecture = architecture,
            model = "",
            mobile = false,
            bitness = bitness,
            wow64 = false
        };
    }

    private static UserAgentBrand[] BuildFullVersionList(
        UserAgentBrand[] brands,
        string fullVersion) =>
        brands.Select(item => new UserAgentBrand
        {
            brand = item.brand,
            version = item.brand.Contains("Brand", StringComparison.Ordinal)
                ? $"{item.version}.0.0.0"
                : fullVersion
        }).ToArray();

    private static UserAgentBrand[] ReplaceEdgeBrand(
        UserAgentBrand[] brands) =>
        brands.Select(item => new UserAgentBrand
        {
            brand = string.Equals(
                item.brand,
                "Microsoft Edge",
                StringComparison.Ordinal)
                    ? "Google Chrome"
                    : item.brand,
            version = item.version
        }).ToArray();

    private static string GetBrowserVersion(string? userAgent)
    {
        string version = App.WebViewEnvironment?.BrowserVersionString ?? "";
        int suffix = version.IndexOf(' ');
        if (suffix >= 0)
            version = version[..suffix];

        if (!Version.TryParse(version, out Version? parsed))
        {
            foreach (string marker in new[] { "Edg/", "Chrome/" })
            {
                int markerIndex = userAgent?.IndexOf(marker, StringComparison.Ordinal) ?? -1;
                if (markerIndex < 0)
                    continue;

                int versionStart = markerIndex + marker.Length;
                int versionEnd = userAgent!.IndexOf(' ', versionStart);
                version = versionEnd < 0
                    ? userAgent[versionStart..]
                    : userAgent[versionStart..versionEnd];

                if (Version.TryParse(version, out parsed))
                    break;
            }
        }

        if (parsed is null)
            return "0.0.0.0";

        int build = Math.Max(0, parsed.Build);
        int revision = Math.Max(0, parsed.Revision);
        return $"{parsed.Major}.{Math.Max(0, parsed.Minor)}.{build}.{revision}";
    }

    private static string BuildChromeUserAgent(
        string originalUserAgent,
        string majorVersion)
    {
        string result = originalUserAgent;
        string chromeMarker = "Chrome/";
        int chromeIndex = result.IndexOf(chromeMarker, StringComparison.Ordinal);

        if (chromeIndex >= 0)
        {
            int end = result.IndexOf(' ', chromeIndex);
            if (end < 0)
                end = result.Length;

            result = result[..chromeIndex] +
                $"Chrome/{majorVersion}.0.0.0" +
                result[end..];
        }

        int edgeIndex = result.IndexOf(" Edg/", StringComparison.Ordinal);
        if (edgeIndex >= 0)
            result = result[..edgeIndex];

        if (!result.Contains("Chrome/", StringComparison.Ordinal))
            return BuildFallbackChromeUserAgent(majorVersion);

        return result;
    }

    private static string BuildFallbackEdgeUserAgent(string version) =>
        $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
        $"(KHTML, like Gecko) Chrome/{version} Safari/537.36 Edg/{version}";

    private static string BuildFallbackChromeUserAgent(string majorVersion) =>
        $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
        $"(KHTML, like Gecko) Chrome/{majorVersion}.0.0.0 Safari/537.36";

    private void OnPermissionRequested(
        object? sender,
        CoreWebView2PermissionRequestedEventArgs args)
    {
        if (!_enabled || !IsFingerprintingPermission(args.PermissionKind))
            return;

        args.State = CoreWebView2PermissionState.Deny;
        args.SavesInProfile = false;
    }

    private static bool IsFingerprintingPermission(
        CoreWebView2PermissionKind kind) =>
        kind is CoreWebView2PermissionKind.LocalFonts
            or CoreWebView2PermissionKind.WindowManagement
            or CoreWebView2PermissionKind.OtherSensors;
}