using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Bootstrap;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.content;

namespace ScavLib.development
{
    public enum ModVersionStatus { Current, UpdateAvailable, Ahead, NotInstalled, NoSource, Failed, Canceled }
    public enum ModVersionSourceKind { Manifest, GitHubRelease }

    public sealed class ModVersionResult
    {
        internal ModVersionResult(string id, ModVersionStatus status, Version installed = null, Version available = null, string error = null)
        {
            Id = id;
            Status = status;
            Installed = installed;
            Available = available;
            Error = error;
        }

        public string Id { get; }
        public ModVersionStatus Status { get; }
        public Version Installed { get; }
        public Version Available { get; }
        public string Error { get; }
    }

    /// <summary>Reads installed plugin versions and compares them with an opt-in release manifest.</summary>
    public static class ModVersions
    {
        private const int MaxManifestBytes = 32 * 1024;
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        private static readonly Dictionary<string, (Uri Address, ModVersionSourceKind Kind)> Sources =
            new Dictionary<string, (Uri, ModVersionSourceKind)>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Uri> Presets = new Dictionary<string, Uri>(StringComparer.OrdinalIgnoreCase)
        {
            ["net.cucorelib"] = GitHubRelease("jimmyking9999999", "CUCoreLib"),
            ["CasualtiesMP"] = GitHubRelease("creaturefeaturelarry", "casualties-together")
        };

        static ModVersions() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("ScavLib/" + ScavLibPlugin.Version);

        /// <summary>Registers a direct endpoint returning a version string or a JSON map from plugin GUID to version.</summary>
        public static void RegisterSource(string pluginId, Uri source) => RegisterSource(pluginId, source, ModVersionSourceKind.Manifest);

        public static void RegisterSource(string pluginId, Uri source, ModVersionSourceKind kind)
        {
            HotReload.RequireMainThread();
            if (string.IsNullOrWhiteSpace(pluginId)) throw new ArgumentException("Provide the BepInEx plugin GUID.", nameof(pluginId));
            if (source == null || !source.IsAbsoluteUri || !string.IsNullOrEmpty(source.UserInfo) ||
                (source.Scheme != Uri.UriSchemeHttps && (source.Scheme != Uri.UriSchemeHttp || !source.IsLoopback)))
                throw new ArgumentException("Provide an HTTPS manifest URL or an HTTP loopback URL.", nameof(source));
            if (!Enum.IsDefined(typeof(ModVersionSourceKind), kind)) throw new ArgumentOutOfRangeException(nameof(kind));
            Sources.Add(pluginId, (source, kind));
        }

        public static void RegisterGitHubRelease(string pluginId, string account, string repository) =>
            RegisterSource(pluginId, GitHubRelease(account, repository), ModVersionSourceKind.GitHubRelease);

        public static bool TryGetSource(string pluginId, out Uri source, out ModVersionSourceKind kind)
        {
            HotReload.RequireMainThread();
            source = null;
            kind = default;
            if (string.IsNullOrWhiteSpace(pluginId)) return false;
            if (Sources.TryGetValue(pluginId, out var custom))
            { source = custom.Address; kind = custom.Kind; return true; }
            if (!Presets.TryGetValue(pluginId, out source)) return false;
            kind = ModVersionSourceKind.GitHubRelease;
            return true;
        }

        private static Uri GitHubRelease(string account, string repository)
        {
            if (!ContentRegistrationResult.IsSimpleId(account) || !ContentRegistrationResult.IsSimpleId(repository))
                throw new ArgumentException("Provide a GitHub account and repository name.");
            return new Uri($"https://api.github.com/repos/{account}/{repository}/releases/latest");
        }

        /// <summary>Starts a bounded version query from the game thread.</summary>
        public static Task<ModVersionResult> CheckAsync(string pluginId, CancellationToken cancellationToken = default)
        {
            HotReload.RequireMainThread();
            if (string.IsNullOrWhiteSpace(pluginId)) throw new ArgumentException("Provide the BepInEx plugin GUID.", nameof(pluginId));
            var plugin = Chainloader.PluginInfos.Values.FirstOrDefault(info => string.Equals(info.Metadata.GUID, pluginId, StringComparison.OrdinalIgnoreCase));
            if (plugin == null) return Task.FromResult(new ModVersionResult(pluginId, ModVersionStatus.NotInstalled));
            string id = plugin.Metadata.GUID;
            Version installed = plugin.Metadata.Version;
            if (!TryGetSource(id, out var source, out var kind))
                return Task.FromResult(new ModVersionResult(id, ModVersionStatus.NoSource, installed));
            return FetchAsync(id, installed, source, kind, cancellationToken);
        }

        private static async Task<ModVersionResult> FetchAsync(string id, Version installed, Uri source,
            ModVersionSourceKind kind, CancellationToken cancellationToken)
        {
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                budget.CancelAfter(TimeSpan.FromSeconds(8));
                try
                {
                    bool release = kind == ModVersionSourceKind.GitHubRelease;
                    string text = await DownloadManifest(source, release ? 256 * 1024 : MaxManifestBytes, budget.Token).ConfigureAwait(false);
                    if (release || text.StartsWith("{", StringComparison.Ordinal))
                    {
                        var values = JObject.Parse(text);
                        if (!values.TryGetValue(release ? "tag_name" : id, StringComparison.OrdinalIgnoreCase, out var version) || version.Type != JTokenType.String)
                            throw new FormatException($"The manifest has no version string for '{id}'.");
                        text = (string)version;
                    }
                    text = text.Trim();
                    if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase)) text = text.Substring(1);
                    if (!Version.TryParse(text, out var available))
                        throw new FormatException("The manifest does not contain a numeric version.");
                    int change = Normalize(available).CompareTo(Normalize(installed));
                    var status = change > 0 ? ModVersionStatus.UpdateAvailable : change < 0 ? ModVersionStatus.Ahead : ModVersionStatus.Current;
                    return new ModVersionResult(id, status, installed, available);
                }
                catch (Exception ex) when (ex is OperationCanceledException || budget.IsCancellationRequested)
                {
                    return cancellationToken.IsCancellationRequested
                        ? new ModVersionResult(id, ModVersionStatus.Canceled, installed)
                        : new ModVersionResult(id, ModVersionStatus.Failed, installed, error: "The version query timed out.");
                }
                catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is JsonException || ex is FormatException)
                {
                    return new ModVersionResult(id, ModVersionStatus.Failed, installed, error: ex.GetBaseException().Message);
                }
            }
        }

        private static Version Normalize(Version version) =>
            new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

        private static async Task<string> DownloadManifest(Uri source, int maxBytes, CancellationToken token)
        {
            using (var response = await Client.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > maxBytes)
                    throw new IOException($"The version manifest exceeds {maxBytes / 1024} KiB.");
                // Disposing the response interrupts a stalled body read on transports that ignore ReadAsync cancellation.
                using (token.Register(response.Dispose))
                using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var output = new MemoryStream())
                {
                    var buffer = new byte[4096];
                    int count;
                    while ((count = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
                    {
                        if (output.Length + count > maxBytes) throw new IOException($"The version manifest exceeds {maxBytes / 1024} KiB.");
                        output.Write(buffer, 0, count);
                    }
                    token.ThrowIfCancellationRequested();
                    return Encoding.UTF8.GetString(output.ToArray()).TrimStart('\uFEFF').Trim();
                }
            }
        }
    }
}
