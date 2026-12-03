using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using ScavLib.compat.casmp;
using ScavLib.i18n;

namespace ScavLib.network
{
    public readonly struct ModSnapshotContext
    {
        public uint PeerId { get; }
        public string Language { get; }

        internal ModSnapshotContext(uint peerId, string language)
        {
            PeerId = peerId;
            Language = NormalizeLanguage(language);
        }

        internal static string NormalizeLanguage(string code) => !string.IsNullOrEmpty(code) && code.Length <= 32 &&
            code.All(value => char.IsLetterOrDigit(value) || value == '-' || value == '_') ? code : "EN";
    }

    public readonly struct ModLoadingProgress
    {
        public string Label { get; }
        public int Current { get; }
        public int Total { get; }

        internal ModLoadingProgress(string label, int current, int total)
        {
            Label = label;
            Current = current;
            Total = total;
        }

        internal static bool Valid(string label, int current, int total) =>
            !string.IsNullOrWhiteSpace(label) && label.Length <= 160 && current >= 0 && total > 0 && current <= total;
    }

    public static partial class ModNetwork
    {
        private const string ProgressRoute = "sla.mods.progress.v1";
        private const int SnapshotBundleVersion = 1;

        /// <summary>Captures all registered snapshots on the host or in single-player.</summary>
        /// <remarks>Each entry retains its provider version. Capture errors are reported per provider.</remarks>
        public static bool TryCaptureSnapshots(out JObject bundle, string language = null, uint peerId = ModPlayers.HostId)
        {
            ModAssets.RequireGameThread();
            bundle = null;
            if (TogetherSession.IsRemoteClient || !ReadyWorld()) return false;
            var context = new ModSnapshotContext(peerId, language ?? LocaleManager.GetGameLanguageCode());
            var entries = new JObject();
            foreach (var snapshot in Snapshots.Values.ToArray())
                if (TryCaptureLocal(snapshot, context, out var value))
                    entries[snapshot.Address] = new JObject { ["version"] = snapshot.Version, ["value"] = value };
            bundle = new JObject { ["format"] = SnapshotBundleVersion, ["entries"] = entries };
            return true;
        }

        /// <summary>Applies a captured bundle locally and returns the number of module snapshots applied.</summary>
        /// <remarks>Use on the host or in single-player. Providers handle their own stored version.</remarks>
        public static int ApplySnapshots(JObject bundle)
        {
            ModAssets.RequireGameThread();
            if (TogetherSession.IsRemoteClient || !ReadyWorld() ||
                !ModBodyChange.TryInt(bundle?["format"], out int format) || format != SnapshotBundleVersion ||
                !(bundle["entries"] is JObject entries)) return 0;
            int applied = 0;
            foreach (var entry in entries.Properties().ToArray())
                if (entry.Value is JObject record && Snapshots.TryGetValue(entry.Name, out var snapshot) &&
                    ModBodyChange.TryInt(record["version"], out int version) && ApplyLocal(snapshot, version, record["value"]))
                    applied++;
            return applied;
        }

        internal static bool Refresh(ModSnapshot snapshot, Action<ModReplyStatus> complete)
        {
            if (!ReadyClientWorld()) return false;
            UpdateView();
            long view = _view;
            JToken request = snapshot.Localized
                ? (JToken)new JObject { ["address"] = snapshot.Address, ["language"] = LocaleManager.GetGameLanguageCode() }
                : new JValue(snapshot.Address);
            return SendRequest(SnapshotRoute, request, reply =>
            {
                if (reply.Status != ModReplyStatus.Received) { complete(reply.Status); return; }
                if (ReadyClientWorld()) UpdateView();
                complete(view == _view && ReadSnapshot(reply.Data as JObject, snapshot) ? ModReplyStatus.Received : ModReplyStatus.Rejected);
            }, true);
        }

        internal static bool TryCaptureLocal(ModSnapshot snapshot, out JToken value)
        {
            value = null;
            if (TogetherSession.IsRemoteClient || !ReadyWorld()) return false;
            return TryCaptureLocal(snapshot, new ModSnapshotContext(ModPlayers.HostId, LocaleManager.GetGameLanguageCode()), out value);
        }

        private static bool TryCaptureLocal(ModSnapshot snapshot, ModSnapshotContext context, out JToken value)
        {
            value = null;
            try
            {
                value = ModData.Decode(new JValue(ModData.Encode(snapshot.Capture(context))));
                return true;
            }
            catch (Exception ex) { LogFailure(snapshot.Address, ex); return false; }
        }

        internal static bool ApplyLocal(ModSnapshot snapshot, int version, JToken value)
        {
            if (TogetherSession.IsRemoteClient || !ReadyWorld() || version < 1 || value == null) return false;
            try { snapshot.Apply(version, value.DeepClone()); return true; }
            catch (Exception ex) { LogFailure(snapshot.Address, ex); return false; }
        }

        internal static bool ReportProgress(ModSnapshot snapshot, string label, int current, int total)
        {
            if (!IsHost || !ModLoadingProgress.Valid(label, current, total)) return false;
            var packet = new JObject { ["address"] = snapshot.Address, ["label"] = label, ["current"] = current, ["total"] = total };
            return TogetherMessages.Broadcast(ProgressRoute, packet, false, true);
        }

        /// <summary>Reports progress on the active vanilla loading screen, locally and for SLA peers.</summary>
        public static bool ReportNativeLoadingProgress(string label, int current, int total)
        {
            if (TogetherSession.IsRemoteClient || !ModLoadingProgress.Valid(label, current, total)) return false;
            bool displayed = PresentNativeProgress(new ModLoadingProgress(label, current, total));
            return (IsHost && TogetherMessages.Broadcast(ProgressRoute,
                new JObject { ["label"] = label, ["current"] = current, ["total"] = total }, false, true)) || displayed;
        }

        /// <summary>Reads the current text when the game's loading screen is visible.</summary>
        public static bool TryGetNativeLoadingText(out string text)
        {
            text = null;
            var world = WorldGeneration.world;
            if (!world || !world.loadingObject || !world.loadingObject.activeInHierarchy || !world.loadingText) return false;
            text = world.loadingText.text;
            return true;
        }

        internal static bool PresentNativeProgress(ModLoadingProgress progress)
        {
            if (!TryGetNativeLoadingText(out _)) return false;
            WorldGeneration.world.SetLoadingTextNoLocale($"{progress.Label} ({progress.Current}/{progress.Total})");
            return true;
        }

        private static void ReceiveProgress(JToken payload)
        {
            if (!IsClient || !(payload is JObject packet) || !Fits(packet) || packet["label"]?.Type != JTokenType.String ||
                !TryReadInt(packet["current"], out int current) || !TryReadInt(packet["total"], out int total)) return;
            string label = (string)packet["label"];
            if (!ModLoadingProgress.Valid(label, current, total)) return;
            var progress = new ModLoadingProgress(label, current, total);
            if (packet["address"] == null) PresentNativeProgress(progress);
            else if (packet["address"].Type == JTokenType.String && Snapshots.TryGetValue((string)packet["address"], out var snapshot))
                snapshot.ReceiveProgress(progress);
        }
    }

    public sealed partial class ModSnapshot
    {
        /// <summary>The configured version of this snapshot's local capture.</summary>
        public int SchemaVersion => Version;

        /// <summary>Reports progress sent by the host to this snapshot's registered clients.</summary>
        public event Action<ModLoadingProgress> LoadingProgressChanged;

        /// <summary>Requests and applies the latest host data for the current layer.</summary>
        public bool RequestRefresh(Action<ModReplyStatus> complete)
        {
            if (complete == null) throw new ArgumentNullException(nameof(complete));
            return ModNetwork.Refresh(this, complete);
        }

        public bool SendToClient(uint peerId) => ModNetwork.Publish(this, peerId);

        /// <summary>Copies the locally captured snapshot on the host or in single-player.</summary>
        public bool TryCapture(out JToken value) => ModNetwork.TryCaptureLocal(this, out value);

        /// <summary>Applies a locally supplied snapshot on the host or in single-player. Publish separately to sync it.</summary>
        public bool TryApply(int version, JToken value) => ModNetwork.ApplyLocal(this, version, value);

        public bool ReportLoadingProgress(string label, int current, int total) => ModNetwork.ReportProgress(this, label, current, total);

        internal void ReceiveProgress(ModLoadingProgress progress)
        {
            if (LoadingProgressChanged == null) return;
            foreach (Action<ModLoadingProgress> subscriber in LoadingProgressChanged.GetInvocationList())
            {
                try { subscriber(progress); }
                catch (Exception ex) { ModNetwork.LogFailure(Address, ex); }
            }
        }
    }
}
