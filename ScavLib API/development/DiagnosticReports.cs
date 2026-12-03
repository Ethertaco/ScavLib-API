using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Bootstrap;
using Newtonsoft.Json.Linq;
using ScavLib.bootstrap;
using ScavLib.compat.ccl;
using ScavLib.content;
using UnityEngine;
using UnityEngine.Rendering;

namespace ScavLib.development
{
    public sealed class DiagnosticExportResult
    {
        internal DiagnosticExportResult(string path, string error, string screenshotError)
        {
            Path = path;
            Error = error;
            ScreenshotError = screenshotError;
        }

        public string Path { get; }
        public string Error { get; }
        public string ScreenshotError { get; }
    }

    public readonly struct DiagnosticSendResult
    {
        public HttpStatusCode? Status { get; }
        public string Error { get; }
        public bool Succeeded => Error == null && Status.HasValue;

        internal DiagnosticSendResult(HttpStatusCode? status, string error) { Status = status; Error = error; }
    }

    /// <summary>Exports local diagnostic archives from game and mod reports.</summary>
    public static class DiagnosticReports
    {
        private const int MaxLogBytes = 256 * 1024;
        private static readonly HttpClient Sender = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        private static readonly Dictionary<string, Func<ContentPreflightReport>> Preflight =
            new Dictionary<string, Func<ContentPreflightReport>>(StringComparer.OrdinalIgnoreCase);

        public static string DirectoryPath => Path.Combine(Application.persistentDataPath, "ScavLibDiagnostics");

        /// <summary>Registers a mod's read-only preflight report for later exports.</summary>
        public static void RegisterPreflight(string owner, Func<ContentPreflightReport> report)
        {
            HotReload.RequireMainThread();
            if (string.IsNullOrWhiteSpace(owner)) throw new ArgumentException("Provide the mod GUID.", nameof(owner));
            Preflight.Add(owner, report ?? throw new ArgumentNullException(nameof(report)));
        }

        /// <summary>Writes a ZIP locally and returns the result on Unity's main thread.</summary>
        public static void Export(Action<DiagnosticExportResult> completed, bool includeScreenshot = false)
        {
            if (completed == null) throw new ArgumentNullException(nameof(completed));
            DevelopmentHost.Run(ExportAtFrameEnd(completed, includeScreenshot));
        }

        /// <summary>Sends an already exported ZIP to an explicitly supplied diagnostic endpoint.</summary>
        public static async Task<DiagnosticSendResult> SendAsync(DiagnosticExportResult report, Uri endpoint,
            CancellationToken cancellationToken = default)
        {
            if (report == null || report.Error != null || string.IsNullOrEmpty(report.Path))
                throw new ArgumentException("Provide a successful diagnostic export.", nameof(report));
            if (endpoint == null || !endpoint.IsAbsoluteUri || !string.IsNullOrEmpty(endpoint.UserInfo) ||
                (endpoint.Scheme != Uri.UriSchemeHttps && (endpoint.Scheme != Uri.UriSchemeHttp || !endpoint.IsLoopback)))
                throw new ArgumentException("Provide an HTTPS destination or an HTTP loopback destination.", nameof(endpoint));
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                budget.CancelAfter(TimeSpan.FromSeconds(20));
                try
                {
                    using (var file = File.OpenRead(report.Path))
                    using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint))
                    {
                        request.Content = new StreamContent(file);
                        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
                        request.Content.Headers.ContentLength = file.Length;
                        request.Headers.ExpectContinue = false;
                        using (var response = await Sender.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, budget.Token).ConfigureAwait(false))
                            return new DiagnosticSendResult(response.StatusCode,
                                response.IsSuccessStatusCode ? null : $"Destination returned HTTP {(int)response.StatusCode}.");
                    }
                }
                catch (OperationCanceledException)
                {
                    return new DiagnosticSendResult(null, cancellationToken.IsCancellationRequested ? "Canceled." : "Diagnostic upload timed out.");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is HttpRequestException)
                { return new DiagnosticSendResult(null, ex.GetBaseException().Message); }
            }
        }

        private static IEnumerator ExportAtFrameEnd(Action<DiagnosticExportResult> completed, bool includeScreenshot)
        {
            byte[] screenshot = null;
            string screenshotError = null;
            string screenshotNote = null;
            if (includeScreenshot)
            {
                yield return new WaitForEndOfFrame();
                try { screenshot = Screenshot(out screenshotNote); }
                catch (Exception ex) { screenshotError = ex.GetBaseException().Message; }
            }

            DiagnosticExportResult result;
            try { result = new DiagnosticExportResult(WriteArchive(screenshot, screenshotError ?? screenshotNote), null, screenshotError); }
            catch (Exception ex) { result = new DiagnosticExportResult(null, ex.GetBaseException().Message, screenshotError); }
            completed(result);
        }

        private static string WriteArchive(byte[] screenshot, string screenshotNote)
        {
            Directory.CreateDirectory(DirectoryPath);
            string path = Path.Combine(DirectoryPath, $"scavlib-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");
            string temporary = path + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    var notes = new JObject();
                    AddLog(archive, "BepInEx.log", Path.Combine(Paths.BepInExRootPath, "LogOutput.log"), notes);
                    AddLog(archive, "Player.log", Application.consoleLogPath, notes);
                    if (screenshot != null) AddFile(archive, "screen.png", screenshot);
                    if (screenshotNote != null) notes["screen.png"] = screenshotNote;
                    AddFile(archive, "preflight.txt", Encoding.UTF8.GetBytes(PreflightText()));
                    AddFile(archive, "report.json", Encoding.UTF8.GetBytes(BuildReport(notes).ToString()));
                }
                File.Move(temporary, path);
                return path;
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        private static JObject BuildReport(JObject notes) => new JObject
        {
            ["format"] = 1,
            ["capturedUtc"] = DateTime.UtcNow.ToString("o"),
            ["gameVersion"] = Application.version,
            ["unityVersion"] = Application.unityVersion,
            ["scavLibVersion"] = ScavLibPlugin.Version,
            ["contentBackend"] = CclContentBackend.Description,
            ["plugins"] = new JArray(Chainloader.PluginInfos.Values.OrderBy(info => info.Metadata.GUID, StringComparer.Ordinal)
                .Select(info => new JObject
                {
                    ["id"] = info.Metadata.GUID,
                    ["name"] = info.Metadata.Name,
                    ["version"] = info.Metadata.Version.ToString(),
                })),
            ["patches"] = new JObject(ScavLibPlugin.PatchStatus.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new JProperty(pair.Key, pair.Value))),
            ["patchErrors"] = new JObject(ScavLibPlugin.PatchErrors.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new JProperty(pair.Key, pair.Value))),
            ["watches"] = new JArray(RuntimeWatches.Sample().Select(watch => new JObject
            {
                ["owner"] = watch.Owner,
                ["key"] = watch.Key,
                ["status"] = watch.Status.ToString(),
                ["value"] = watch.Value,
            })),
            ["attachments"] = notes,
        };

        private static string PreflightText()
        {
            var text = new StringBuilder();
            if (Preflight.Count == 0) return "No mod has registered a preflight report.";
            foreach (var entry in Preflight.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray())
            {
                text.Append('[').Append(entry.Key).AppendLine("]");
                try { text.AppendLine(entry.Value()?.ToString() ?? "Preflight was unavailable."); }
                catch (Exception ex) { text.AppendLine("Preflight failed: " + ex.GetBaseException().Message); }
            }
            return text.ToString();
        }

        private static byte[] Screenshot(out string note)
        {
            note = null;
            var screen = ScreenCapture.CaptureScreenshotAsTexture();
            if (screen)
            {
                try
                {
                    if (HasImage(screen)) return Encode(screen);
                }
                finally { UnityEngine.Object.Destroy(screen); }
            }

            var camera = Camera.main;
            if (!camera) throw new InvalidOperationException("The window did not render a frame and no game camera is active.");
            note = "Captured from the game camera because the window did not render a frame.";
            var target = RenderTexture.GetTemporary(Screen.width, Screen.height, 24, RenderTextureFormat.ARGB32);
            var previousActive = RenderTexture.active;
            var previousTarget = camera.targetTexture;
            try
            {
                var request = new RenderPipeline.StandardRequest { destination = target };
                if (RenderPipeline.SupportsRenderRequest(camera, request)) RenderPipeline.SubmitRenderRequest(camera, request);
                else
                {
                    camera.targetTexture = target;
                    camera.Render();
                }
                RenderTexture.active = target;
                var image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
                try
                {
                    image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
                    if (!HasImage(image)) throw new InvalidOperationException("The game camera did not render a frame.");
                    return Encode(image);
                }
                finally { UnityEngine.Object.Destroy(image); }
            }
            finally
            {
                camera.targetTexture = previousTarget;
                RenderTexture.active = previousActive;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        private static bool HasImage(Texture2D image) =>
            image.GetPixels32().Any(pixel => pixel.r != 0 || pixel.g != 0 || pixel.b != 0);

        private static byte[] Encode(Texture2D image)
        {
            byte[] png = image.EncodeToPNG();
            if (png == null || png.Length == 0) throw new InvalidOperationException("The screenshot could not be encoded.");
            return png;
        }

        private static void AddLog(ZipArchive archive, string name, string path, JObject notes)
        {
            if (!File.Exists(path))
            {
                notes[name] = "Log file unavailable.";
                return;
            }
            byte[] tail;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new BinaryReader(stream))
                {
                    long length = stream.Length;
                    stream.Position = Math.Max(0, length - MaxLogBytes);
                    if (stream.Position > 0) notes[name] = $"Last {MaxLogBytes} bytes.";
                    tail = reader.ReadBytes((int)Math.Min(length, MaxLogBytes));
                }
            }
            catch (IOException ex) { notes[name] = ex.Message; return; }
            catch (UnauthorizedAccessException ex) { notes[name] = ex.Message; return; }
            AddFile(archive, name, tail);
        }

        private static void AddFile(ZipArchive archive, string name, byte[] bytes)
        {
            using (var entry = archive.CreateEntry(name, System.IO.Compression.CompressionLevel.Fastest).Open())
                entry.Write(bytes, 0, bytes.Length);
        }
    }
}
