using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using eWeb.Core;
using Microsoft.Extensions.Logging;

namespace eWeb.Chromium;

/// <summary>
/// Choices that WebView2 offers no interface for, but that Chromium reads from its own files when it starts. They are the same
/// entries that the settings page of a Chromium browser writes. Only called while no process of this profile is running.
/// </summary>
internal static class EnginePreferences
{
    private const int NeverPredict = 2;

    public static void Apply(string engineFolder, ISettingsService settings, ILogger logger)
    {
        var root = Path.Combine(engineFolder, "EBWebView");
        var mode = settings.Get(BrowserSettings.SecureDns) switch { SecureDnsMode.Off => "off", SecureDnsMode.Prefer => "automatic", SecureDnsMode.Only => "secure", _ => null };
        var server = mode is "automatic" or "secure" ? settings.Get(BrowserSettings.SecureDnsServer) : "";
        Change(Path.Combine(root, "Local State"), "dns_over_https", mode is null ? null : new JsonObject { ["mode"] = mode, ["templates"] = server }, logger);
        Change(Path.Combine(root, "Default", "Preferences"), "net", settings.Get(BrowserSettings.PredictNavigation) ? null : new JsonObject { ["network_prediction_options"] = NeverPredict }, logger);
    }

    /// <param name="values">What the part should contain, or null to take these entries away again.</param>
    internal static void Change(string path, string part, JsonObject? values, ILogger logger)
    {
        try
        {
            var exists = File.Exists(path);
            if (!exists && values is null) return;
            // This file also holds the key of the cookies, so it is left alone unless all of it could be read.
            if ((exists ? JsonNode.Parse(File.ReadAllText(path)) : new JsonObject()) is not JsonObject root) return;
            var before = root.ToJsonString();
            if (values is null) RemoveOwn(root, part);
            else
            {
                if (root[part] is not JsonObject target) root[part] = target = [];
                foreach (var (name, value) in values) target[name] = value?.DeepClone();
            }
            if (root.ToJsonString() != before) AtomicFile.WriteAllText(path, root.ToJsonString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { logger.LogWarning("The engine's {Part} could not be changed: {Reason}", part, ex.GetType().Name); }
    }

    private static void RemoveOwn(JsonObject root, string part)
    {
        if (root[part] is not JsonObject target) return;
        foreach (var name in new[] { "mode", "templates", "network_prediction_options" }) target.Remove(name);
        if (target.Count == 0) root.Remove(part);
    }
}