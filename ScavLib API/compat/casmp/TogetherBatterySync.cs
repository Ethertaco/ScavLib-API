using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Newtonsoft.Json;
using ScavLib.compat.ccl;
using Newtonsoft.Json.Linq;
using ScavLib.item;
using ScavLib.item.patches;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    /// <summary>Synchronizes the identity of SLA batteries installed in native Together devices.</summary>
    internal sealed class TogetherBatterySync
    {
        private const string HarmonyId = "com.kanisuko.scavlib.ccl.together.battery";
        private const string StateChannel = "scavlib.devicebattery.state.v1";
        private const string SnapshotChannel = "scavlib.devicebattery.snapshot.v1";

        private static TogetherBatterySync _instance;
        private readonly Func<bool> _isServer;
        private readonly Func<bool> _isClient;
        private readonly bool _nativeTransport;
        private readonly Func<string, object, bool, bool, bool> _broadcast;
        private readonly Func<string, object, Action<JToken>, bool, bool> _request;
        private readonly Dictionary<uint, string> _hostStates = new Dictionary<uint, string>();
        private readonly Dictionary<uint, string> _remoteStates = new Dictionary<uint, string>();
        private readonly Dictionary<uint, (float condition, int light)> _hostPower = new Dictionary<uint, (float, int)>();
        private readonly Dictionary<uint, (float condition, int light)> _remotePower = new Dictionary<uint, (float, int)>();
        private readonly Dictionary<uint, WeakReference<BatteryItem>> _remoteFlashlights =
            new Dictionary<uint, WeakReference<BatteryItem>>();
        private bool _snapshotRequested;
        private float _retrySnapshotAt;
        private int _session;

        internal static void Initialize()
        {
            if (TogetherMessages.Request == null) return;

            var harmony = new Harmony(HarmonyId);
            try
            {
                var togetherAssembly = TogetherSession.Assembly;
                _instance = new TogetherBatterySync(harmony, togetherAssembly);
                ScavLibPlugin.Log.LogInfo("[ScavLib] Together custom battery synchronization enabled.");
                RegisterFlashlightAim(togetherAssembly);
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogError($"[ScavLib] Together battery synchronization could not start: {ex.GetBaseException().Message}");
            }
        }

        private static void RegisterFlashlightAim(Assembly together)
        {
            var harmony = new Harmony(HarmonyId + ".aim");
            try
            {
                var behavior = together.GetType("Together.CustomItemBehaviour_Update_MultiplayerPatch", throwOnError: true);
                // Use Together's existing holder aim without changing the registered item ID.
                harmony.Patch(RequireMethod(behavior, "Postfix", typeof(CustomItemBehaviour)),
                    transpiler: new HarmonyMethod(typeof(NativeFlashlightPatch), nameof(NativeFlashlightPatch.MapBehaviorId)));
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogError($"[ScavLib] Together flashlight aiming could not start: {ex.GetBaseException().Message}");
            }
        }

        private TogetherBatterySync(Harmony harmony, Assembly together)
        {
            var network = together.GetType("Together.Net", throwOnError: true);
            var syncInfo = together.GetType("Together.SyncInfo", throwOnError: true);
            _isServer = (Func<bool>)network.GetProperty("IsServer").GetMethod.CreateDelegate(typeof(Func<bool>));
            _isClient = (Func<bool>)network.GetProperty("IsClient").GetMethod.CreateDelegate(typeof(Func<bool>));
            _nativeTransport = !CclContentBackend.Selected;
            _broadcast = TogetherMessages.Broadcast;
            _request = TogetherMessages.Request;

            // Together's existing byte stays compatible with peers using the native battery tiers.
            harmony.Patch(RequireMethod(syncInfo, "InactiveChanged"), postfix: PatchMethod(nameof(CheckIdentityChanged)),
                transpiler: PatchMethod(nameof(UseNativeBatteryOnWire)));
            harmony.Patch(RequireMethod(syncInfo, "WriteObjectIntoPacket"), postfix: PatchMethod(nameof(PublishIdentity)),
                transpiler: PatchMethod(nameof(UseNativeBatteryOnWire)));
            harmony.Patch(RequireMethod(syncInfo, "DoBattery", typeof(BatteryItem)), postfix: PatchMethod(nameof(ApplyIdentity)));
            harmony.Patch(RequireMethod(syncInfo, "CreateObject"), postfix: PatchMethod(nameof(TrackRemoteFlashlight)));
            harmony.Patch(RequireMethod(syncInfo, "OnDestroy"), postfix: PatchMethod(nameof(RemoveIdentity)));
            harmony.Patch(RequireMethod(network, "ShutdownReset"), postfix: PatchMethod(nameof(ResetSession)));
            var inventory = together.GetType("Together.PlayerCamera_TryPerformInventoryAction_MultiplayerPatch", throwOnError: true);
            var batteryAction = AccessTools.DeclaredMethod(inventory, "Server_ItemBatteryManipulation");
            harmony.Patch(batteryAction ?? throw new MissingMethodException(inventory.FullName, "Server_ItemBatteryManipulation"),
                transpiler: new HarmonyMethod(typeof(BatteryUnloadPatch), nameof(BatteryUnloadPatch.Transpiler)));
            var itemSync = together.GetType("Together.ItemSync", throwOnError: true);
            harmony.Patch(RequireMethod(itemSync, "CustomItemBehaviourStateCanBeJustByte", typeof(Item)),
                postfix: new HarmonyMethod(typeof(NativeFlashlightPatch), nameof(NativeFlashlightPatch.AllowTogetherLightState)));

            TogetherMessages.RegisterRequest(SnapshotChannel, _ => CaptureHostStates());
            TogetherMessages.RegisterClient(StateChannel, ReceiveStates);
        }

        private static MethodInfo RequireMethod(Type type, string name, params Type[] parameters) =>
            AccessTools.DeclaredMethod(type, name, parameters) ?? throw new MissingMethodException(type.FullName, name);

        private static bool TryGetBatteryTemplate(string id, out string template)
        {
            if (!CustomItemRegistry.TryGetRuntime(id, out var item) || !(item.Info is BatteryInfo))
                return CclContentBackend.TryGetBatteryTemplate(id, out template);
            template = item.TemplateId;
            return true;
        }

        private static HarmonyMethod PatchMethod(string name) => new HarmonyMethod(typeof(TogetherBatterySync), name);

        private static IEnumerable<CodeInstruction> UseNativeBatteryOnWire(IEnumerable<CodeInstruction> instructions)
        {
            var batteryType = AccessTools.Field(typeof(BatteryItem), nameof(BatteryItem.batteryType));
            var replacement = RequireMethod(typeof(TogetherBatterySync), nameof(NetworkBatteryType), typeof(BatteryItem));
            bool replaced = false;
            foreach (var instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Ldfld && Equals(instruction.operand, batteryType))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = replacement;
                    replaced = true;
                }
                yield return instruction;
            }
            if (!replaced)
                throw new InvalidOperationException("Together no longer reads the native battery ID in this method.");
        }

        private static string NetworkBatteryType(BatteryItem device) =>
            TryGetBatteryTemplate(device.batteryType, out string template) ? template : device.batteryType;

        private static uint DeviceKey(ushort id, byte version) => ((uint)version << 16) | id;

        private static string SupplementalBatteryId(Item item)
        {
            string id = item.battery.batteryType;
            if (NativeFlashlightPatch.IsCustomFlashlight(item))
                return id ?? string.Empty;
            return TryGetBatteryTemplate(id, out _) ? id : null;
        }

        private static void CheckIdentityChanged(Item ____item, ushort ___Id, byte ___Version, ref bool __result)
        {
            if (__result || _instance == null || ____item == null || ____item.battery == null || !_instance._isServer())
                return;
            _instance._hostStates.TryGetValue(DeviceKey(___Id, ___Version), out var previous);
            __result = !string.Equals(previous, SupplementalBatteryId(____item), StringComparison.Ordinal);
        }

        private static void PublishIdentity(Item ____item, ushort ___Id, byte ___Version)
        {
            if (_instance == null || ___Id == 0 || ____item == null || ____item.battery == null || !_instance._isServer())
                return;
            _instance.SetHostState(DeviceKey(___Id, ___Version), SupplementalBatteryId(____item), ____item);
        }

        private void SetHostState(uint key, string batteryId, Item item = null)
        {
            bool powerChanged = false;
            if (_nativeTransport)
            {
                if (batteryId != null && NativeFlashlightPatch.IsCustomFlashlight(item))
                {
                    float condition = Mathf.Round(Mathf.Clamp01(item.condition) * 1000f) / 1000f;
                    int light = item.GetComponent<CustomItemBehaviour>().state == 1 ? 1 : 0;
                    var power = (condition, light);
                    powerChanged = !_hostPower.TryGetValue(key, out var lastPower) || lastPower != power;
                    _hostPower[key] = power;
                }
                else
                {
                    powerChanged = _hostPower.Remove(key);
                }
            }

            _hostStates.TryGetValue(key, out var previous);
            if (!powerChanged && string.Equals(previous, batteryId, StringComparison.Ordinal))
                return;
            if (batteryId == null)
                _hostStates.Remove(key);
            else
                _hostStates[key] = batteryId;
            _broadcast(StateChannel, new JObject { [WireKey(key)] = EncodeState(key, batteryId) }, false, true);
        }

        private static void RemoveIdentity(ushort ___Id, byte ___Version)
        {
            if (_instance == null) return;
            uint key = DeviceKey(___Id, ___Version);
            if (_instance._isServer())
                _instance.SetHostState(key, null);
            else
            {
                _instance._remoteFlashlights.Remove(key);
                _instance._remoteStates.Remove(key);
                _instance._remotePower.Remove(key);
            }
        }

        private JObject CaptureHostStates()
        {
            var payload = new JObject();
            foreach (var state in _hostStates)
                payload[WireKey(state.Key)] = EncodeState(state.Key, state.Value);
            return payload;
        }

        private JToken EncodeState(uint key, string id) => _hostPower.TryGetValue(key, out var power)
            ? (JToken)new JObject { ["id"] = id, ["condition"] = power.condition, ["light"] = power.light }
            : new JValue(id);

        private static string WireKey(uint key) => key.ToString(CultureInfo.InvariantCulture);

        private void ReceiveStates(JToken payload)
        {
            if (!_isClient() || !(payload is JObject states))
                return;
            foreach (var entry in states.Properties())
            {
                if (!uint.TryParse(entry.Name, NumberStyles.None, CultureInfo.InvariantCulture, out uint key) ||
                    key > 0xFFFFFF || (key & 0xFFFF) == 0)
                    continue;
                if (entry.Value.Type == JTokenType.Null)
                {
                    _remoteStates.Remove(key);
                    _remotePower.Remove(key);
                    continue;
                }
                string id;
                if (entry.Value.Type == JTokenType.String)
                {
                    id = (string)entry.Value;
                    _remotePower.Remove(key);
                }
                else if (_nativeTransport && entry.Value is JObject state && state["id"]?.Type == JTokenType.String &&
                    float.TryParse(state["condition"]?.ToString(Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture, out float condition) &&
                    condition >= 0f && condition <= 1f && state["light"]?.Type == JTokenType.Integer &&
                    int.TryParse(state["light"].ToString(), out int light) && (light == 0 || light == 1))
                {
                    id = (string)state["id"];
                    _remotePower[key] = (condition, light);
                }
                else continue;

                _remoteStates[key] = id;
                if (_remoteFlashlights.TryGetValue(key, out var reference) &&
                    reference.TryGetTarget(out var device) && device != null)
                    ApplyFlashlightState(device, key, id);
            }
        }

        private static void ApplyIdentity(BatteryItem battery, ushort ___Id, byte ___Version)
        {
            if (_instance == null || !_instance._isClient())
                return;

            uint key = DeviceKey(___Id, ___Version);
            if (battery.hasBattery)
                _instance.RequestSnapshot();
            if (_instance._remoteStates.TryGetValue(key, out var batteryId))
            {
                // The native packet may still contain the prefab's original battery tier.
                if (NativeFlashlightPatch.IsCustomFlashlight(battery.GetComponent<Item>()))
                    _instance.ApplyFlashlightState(battery, key, batteryId);
                else if (TryGetBatteryTemplate(batteryId, out var template) && battery.batteryType == template)
                    ApplyBatteryModel(battery, batteryId);
            }
        }

        private static void TrackRemoteFlashlight(bool __result, GameObject ___go, ushort ___Id, byte ___Version)
        {
            var bridge = _instance;
            if (!__result || bridge == null || !bridge._isClient() || ___go == null ||
                !___go.TryGetComponent<Item>(out var item) || !NativeFlashlightPatch.IsCustomFlashlight(item) || item.battery == null)
                return;

            uint key = DeviceKey(___Id, ___Version);
            if (bridge._remoteFlashlights.TryGetValue(key, out var existing) &&
                existing.TryGetTarget(out var tracked) && tracked == item.battery)
                return;

            bridge._remoteFlashlights[key] = new WeakReference<BatteryItem>(item.battery);
            if (bridge._remoteStates.TryGetValue(key, out var id))
                bridge.ApplyFlashlightState(item.battery, key, id);
            bridge.RequestSnapshot();
        }

        private void ApplyFlashlightState(BatteryItem battery, uint key, string id)
        {
            if (id.Length == 0)
            {
                battery.UnloadBattery(skipSpawn: true);
                return;
            }
            ApplyBatteryModel(battery, id);
            if (_remotePower.TryGetValue(key, out var power))
            {
                var item = battery.GetComponent<Item>();
                item.condition = power.condition;
                item.GetComponent<CustomItemBehaviour>().state = power.light;
            }
        }

        private static void ApplyBatteryModel(BatteryItem battery, string batteryId)
        {
            if (battery.batteryType != batteryId && Item.GlobalItems.TryGetValue(batteryId, out var info) && info is BatteryInfo native)
            {
                battery.batteryType = batteryId;
                battery.maxCharge = native.maxCharge;
            }
        }

        private void RequestSnapshot()
        {
            if (_snapshotRequested || Time.unscaledTime < _retrySnapshotAt)
                return;

            int session = _session;
            _retrySnapshotAt = Time.unscaledTime + 1f;
            _snapshotRequested = _request(SnapshotChannel, null, data =>
            {
                if (session == _session)
                    ReceiveStates(data);
            }, true);
        }

        private static void ResetSession()
        {
            if (_instance == null)
                return;
            _instance._hostStates.Clear();
            _instance._remoteStates.Clear();
            _instance._hostPower.Clear();
            _instance._remotePower.Clear();
            _instance._remoteFlashlights.Clear();
            _instance._snapshotRequested = false;
            _instance._retrySnapshotAt = 0f;
            _instance._session++;
        }
    }
}
