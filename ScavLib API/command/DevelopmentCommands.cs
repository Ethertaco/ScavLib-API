using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using BepInEx.Bootstrap;
using ScavLib.bootstrap;
using ScavLib.development;

namespace ScavLib.command
{
    internal sealed class TogetherTestSubCommand : BaseCommand
    {
        public override string Name => "together-test";
        public override string Description => "Open the prepared Together test pair.";

        public override void Execute(string[] args)
        {
            if (args.Length > 3) { LogLine("Usage: scavlib together-test [profile]"); return; }
            if (!TogetherTestLauncher.TryStart(args.Length == 3 ? args[2] : "local", result =>
                LogLine(result.Error ?? $"Together test host={result.Host.Id} client={result.Client.Id}"), out string error))
                LogLine(error);
        }
    }

    internal sealed class WatchSubCommand : BaseCommand
    {
        public override string Name => "watch";
        public override string Description => "Read live fields and display the runtime watch overlay.";

        public override void Execute(string[] args)
        {
            string action = args.Length > 2 ? args[2].ToLowerInvariant() : "list";
            if (args.Length <= 3)
            {
                switch (action)
                {
                    case "list":
                        var values = RuntimeWatches.Sample();
                        if (values.Count == 0) LogLine("There are no runtime watches.");
                        foreach (var value in values) LogLine($"{value.Owner}/{value.Key}: {value.Value}");
                        return;
                    case "show":
                    case "hide":
                        RuntimeWatches.ShowOverlay(action == "show");
                        return;
                }
            }
            if (args.Length == 5 && (action == "add" || action == "remove"))
            {
                string target = args[3].ToLowerInvariant();
                if (action == "add")
                {
                    RuntimeWatches.AddConsoleField(target, args[4]);
                    LogLine($"Watching {target}.{args[4]}.");
                }
                else if (!RuntimeWatches.RemoveConsoleField(target, args[4]))
                    LogLine($"No console watch for {target}.{args[4]}.");
                return;
            }
            if (args.Length == 4 && action == "fields")
            {
                foreach (string field in RuntimeWatches.GetStaticFields(args[3])) LogLine(field);
                return;
            }
            if (args.Length == 6 && (action == "add" || action == "remove") && args[3].Equals("static", StringComparison.OrdinalIgnoreCase))
            {
                if (action == "add") RuntimeWatches.AddConsoleStatic(args[4], args[5]);
                else if (!RuntimeWatches.RemoveConsoleStatic(args[4], args[5])) LogLine($"No console watch for {args[4]}/{args[5]}.");
                return;
            }
            LogLine("Usage: scavlib watch [list|show|hide|fields <mod>] or scavlib watch <add|remove> <player|held|world> <field>");
            LogLine("Static fields: scavlib watch <add|remove> static <mod> <type.field>");
        }
    }

    internal sealed class DiagnoseSubCommand : BaseCommand
    {
        private DiagnosticExportResult _lastExport;
        public override string Name => "diagnose";
        public override string Description => "Export a diagnostic ZIP or send the latest export to a selected URL.";

        public override void Execute(string[] args)
        {
            if (args.Length == 4 && string.Equals(args[2], "send", StringComparison.OrdinalIgnoreCase))
            {
                if (_lastExport == null) { LogLine("Export a diagnostic ZIP first."); return; }
                if (!Uri.TryCreate(args[3], UriKind.Absolute, out var endpoint)) { LogLine("Enter a diagnostic destination URL."); return; }
                DevelopmentHost.Run(WaitForSend(DiagnosticReports.SendAsync(_lastExport, endpoint)));
                return;
            }
            bool screenshot = args.Length == 3 && string.Equals(args[2], "screenshot", StringComparison.OrdinalIgnoreCase);
            if (args.Length > 2 && !screenshot)
            {
                LogLine("Usage: scavlib diagnose [screenshot] or scavlib diagnose send <url>");
                return;
            }
            DiagnosticReports.Export(result =>
            {
                if (result.Error != null) LogLine("Diagnostic export failed: " + result.Error);
                else
                {
                    _lastExport = result;
                    LogLine("Diagnostic archive: " + result.Path);
                    if (result.ScreenshotError != null) LogLine("Screenshot: " + result.ScreenshotError);
                }
            }, screenshot);
        }

        private static IEnumerator WaitForSend(Task<DiagnosticSendResult> upload)
        {
            while (!upload.IsCompleted) yield return null;
            if (upload.IsFaulted) LogLine("Diagnostic send failed: " + upload.Exception.GetBaseException().Message);
            else if (upload.IsCanceled) LogLine("Diagnostic send was canceled.");
            else LogLine(upload.Result.Succeeded ? $"Diagnostic sent (HTTP {(int)upload.Result.Status.Value})." : upload.Result.Error);
        }
    }

    internal sealed class VersionSubCommand : BaseCommand
    {
        public override string Name => "version";
        public override string Description => "List installed plugin versions or query one plugin's release manifest.";

        public override void Execute(string[] args)
        {
            if (args.Length == 2)
            {
                foreach (var plugin in Chainloader.PluginInfos.Values.OrderBy(info => info.Metadata.GUID, StringComparer.Ordinal))
                    LogLine($"{plugin.Metadata.GUID} {plugin.Metadata.Version}");
                return;
            }
            if (args.Length != 3)
            {
                LogLine("Usage: scavlib version [plugin-guid]");
                return;
            }
            DevelopmentHost.Run(WaitForVersion(ModVersions.CheckAsync(args[2])));
        }

        private static IEnumerator WaitForVersion(Task<ModVersionResult> request)
        {
            while (!request.IsCompleted) yield return null;
            if (request.IsFaulted)
            {
                LogLine("Version query failed: " + request.Exception.GetBaseException().Message);
                yield break;
            }
            var result = request.Result;
            if (result.Status == ModVersionStatus.NotInstalled) LogLine($"Plugin '{result.Id}' is not installed.");
            else if (result.Status == ModVersionStatus.NoSource) LogLine($"{result.Id} {result.Installed} has no release manifest.");
            else if (result.Error != null) LogLine($"Version query for '{result.Id}' failed: {result.Error}");
            else LogLine($"{result.Id} {result.Installed} → {result.Available} ({result.Status}).");
        }
    }
}
