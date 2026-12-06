using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Reflection;

namespace FluentBrowser.Shared;

internal static class BrowserScriptLoader
{
    private static readonly Assembly ScriptAssembly =
        typeof(BrowserScriptLoader).Assembly;

    private static readonly ConcurrentDictionary<string, string> Cache = new(
        StringComparer.Ordinal);

    public static string Load(string resourcePath)
    {
        if (string.IsNullOrWhiteSpace(resourcePath))
        {
            throw new ArgumentException(
                "A resource path is required.",
                nameof(resourcePath));
        }

        return Cache.GetOrAdd(resourcePath, static path =>
        {
            string suffix = "." +
                path.Replace('/', '.').Replace('\\', '.');

            string? resourceName =
                ScriptAssembly.GetManifestResourceNames()
                    .FirstOrDefault(name =>
                        name.EndsWith(
                            suffix,
                            StringComparison.Ordinal));

            if (resourceName is null)
            {
                throw new InvalidOperationException(
                    $"Embedded JavaScript resource '{path}' was not found.");
            }

            using Stream stream =
                ScriptAssembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException(
                    $"Unable to read embedded resource '{resourceName}'.");

            using var reader = new StreamReader(stream);

            return reader.ReadToEnd();
        });
    }
}