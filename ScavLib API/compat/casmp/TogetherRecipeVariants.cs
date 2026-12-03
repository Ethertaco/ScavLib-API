using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using ScavLib.compat.ccl;
using Newtonsoft.Json.Linq;
using ScavLib.recipe;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    /// <summary>Routes named SLA recipe variants to the host's current recipe through Together's crafting attempt.</summary>
    internal sealed class TogetherRecipeVariants
    {
        private const string Module = "scavlib.recipe.variants.v1";
        // Keep variant tokens separate from the native recipe list indices in Together's ushort request field.
        private const int FirstToken = 32768;
        private const ushort Rejected = ushort.MaxValue;

        private static TogetherRecipeVariants _instance;
        private readonly Func<bool> _isServer;
        private readonly Func<bool> _isClient;
        private readonly Action _queueSnapshot;
        private readonly FieldInfo _peerId;
        private float _nextNativeRequest;
        private readonly List<string> _hostIds = new List<string>();
        private readonly Dictionary<string, ushort> _hostTokens = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (ushort token, JObject definition)> _remote =
            new Dictionary<string, (ushort, JObject)>(StringComparer.OrdinalIgnoreCase);

        internal static bool Available => !TogetherSession.IsLoaded || _instance != null;

        internal static void Initialize()
        {
            if (TogetherMessages.Request == null) return;

            var harmony = new Harmony("com.kanisuko.scavlib.ccl.together.recipes");
            try
            {
                var ccl = CclContentBackend.ApiAssembly;
                _instance = new TogetherRecipeVariants(harmony, TogetherSession.Assembly, ccl);
                ScavLibPlugin.Log.LogInfo("[ScavLib] Together recipe variant routing enabled.");
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogError($"[ScavLib] Together recipe variants unavailable: {ex.GetBaseException().Message}");
            }
        }

        private TogetherRecipeVariants(Harmony harmony, Assembly together, Assembly ccl)
        {
            var net = together.GetType("Together.Net", true);
            var craft = together.GetType("Together.CraftCommit", true);
            var peer = together.GetType("Together.knetid", true);
            _peerId = AccessTools.Field(peer, "id") ?? throw new MissingFieldException(peer.FullName, "id");
            _isServer = (Func<bool>)net.GetProperty("IsServer").GetMethod.CreateDelegate(typeof(Func<bool>));
            _isClient = (Func<bool>)net.GetProperty("IsClient").GetMethod.CreateDelegate(typeof(Func<bool>));
            harmony.Patch(RequireMethod(craft, "HandleServer", peer, typeof(uint), typeof(uint), typeof(ushort), typeof(ushort[])),
                prefix: Patch(nameof(MapServerRecipe)));
            harmony.Patch(RequireMethod(net, "ShutdownReset"), postfix: Patch(nameof(ClearRemote)));
            if (ccl == null)
            {
                var attempt = craft.GetNestedType("Attempt", BindingFlags.NonPublic);
                harmony.Patch(RequireMethod(craft, "SendAttempt", attempt), transpiler: Patch(nameof(MapNativeAttempt)));
                TogetherMessages.RegisterRequest(Module, _ => Capture());
                return;
            }

            var snapshots = ccl.GetType("CUCoreLib.Networking.MultiplayerSyncRegistry", true);
            var recipes = ccl.GetType("CUCoreLib.Registries.RecipeRegistry", true);
            _queueSnapshot = (Action)RequireMethod(snapshots, "QueueHostSnapshotBroadcast").CreateDelegate(typeof(Action));
            var register = (Action<string, Func<JObject>, Action<JObject>>)RequireMethod(snapshots, "RegisterModule",
                typeof(string), typeof(Func<JObject>), typeof(Action<JObject>))
                .CreateDelegate(typeof(Action<string, Func<JObject>, Action<JObject>>));
            harmony.Patch(RequireMethod(recipes, "TryGetHostRecipeIndex", typeof(int), typeof(ushort).MakeByRefType()),
                prefix: Patch(nameof(MapClientRecipe)));
            harmony.Patch(RequireMethod(snapshots, "MarkNewTransportSession"), postfix: Patch(nameof(ClearRemote)));
            register(Module, Capture, Apply);
        }

        internal static void Tick()
        {
            var bridge = _instance;
            if (bridge == null || bridge._queueSnapshot != null || !TogetherSession.IsRemoteClient ||
                !TogetherSession.IsConnected || Recipes.recipes == null || Time.unscaledTime < bridge._nextNativeRequest)
                return;
            bridge._nextNativeRequest = Time.unscaledTime + 2f;
            TogetherMessages.Request(Module, null, value => bridge.Apply(value as JObject), true);
        }

        internal static void PublishChanges()
        {
            var transport = _instance;
            if (transport == null || !transport._isServer()) return;
            try { transport._queueSnapshot?.Invoke(); }
            catch (Exception ex) { ScavLibPlugin.Log.LogWarning($"[ScavLib] Could not queue recipe variant snapshot: {ex.Message}"); }
        }

        private static MethodInfo RequireMethod(Type type, string name, params Type[] parameters) =>
            AccessTools.DeclaredMethod(type, name, parameters) ?? throw new MissingMethodException(type.FullName, name);

        private static HarmonyMethod Patch(string name) => new HarmonyMethod(typeof(TogetherRecipeVariants), name);

        private JObject Capture()
        {
            var entries = new JObject();
            if (!_isServer() || Recipes.recipes == null || Recipes.recipes.Count >= FirstToken) return entries;
            foreach (var entry in CustomRecipeRegistry.TogetherRecipes)
            {
                if (!Recipes.recipes.Contains(entry.Recipe)) continue;
                if (!_hostTokens.TryGetValue(entry.Id, out var token))
                {
                    if (_hostIds.Count >= Rejected - FirstToken) continue;
                    token = (ushort)(FirstToken + _hostIds.Count);
                    _hostIds.Add(entry.Id);
                    _hostTokens.Add(entry.Id, token);
                }
                entries[entry.Id] = new JObject { ["token"] = token, ["definition"] = Describe(entry) };
            }
            return entries;
        }

        private void Apply(JObject entries)
        {
            _remote.Clear();
            if (!_isClient() || _isServer() || entries == null) return;
            foreach (var property in entries.Properties())
            {
                if (property.Value is JObject value && value["token"]?.Type == JTokenType.Integer &&
                    ushort.TryParse(value["token"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var token) &&
                    token >= FirstToken && token != Rejected && value["definition"] is JObject definition)
                    _remote[property.Name] = (token, definition);
            }
        }

        private static JObject Describe(CustomRecipeRegistry.NamedRecipe entry)
        {
            var recipe = entry.Recipe;
            var result = recipe.result;
            var description = new JObject
            {
                ["owner"] = entry.Owner.ToUpperInvariant(),
                ["result"] = new JArray(result.id, result.isLiquid, result.amount, RoundTrip(result.resultCondition), result.dontDrainResultLiquid),
                ["rules"] = new JArray(recipe.INT, recipe.isRepair, recipe.specialKnown, (int)recipe.category),
                ["ingredients"] = new JArray(recipe.items.Select(item => new JArray(item.specific, item.specificId,
                    item.isLiquid, item.destroyItem, RoundTrip(item.minimumCondition), item.quality?.id,
                    item.quality == null ? null : RoundTrip(item.quality.amount))))
            };
            var access = RecipeAccess.Get(recipe);
            if (access?.TabId != null) description["tab"] = access.TabId.ToUpperInvariant();
            if (access?.Unlock != null) description["conditional"] = true;
            return description;
        }

        private static string RoundTrip(float value) => value.ToString("R", CultureInfo.InvariantCulture);

        private static bool MapClientRecipe(int __0, ref ushort __1, ref bool __result)
        {
            var transport = _instance;
            var recipes = Recipes.recipes;
            if (transport == null || !transport._isClient() || transport._isServer() ||
                recipes == null || __0 < 0 || __0 >= recipes.Count ||
                !CustomRecipeRegistry.TryGetTogetherRecipe(recipes[__0], out var entry)) return true;

            __1 = transport.ResolveRemoteIndex(entry);
            __result = true;
            return false;
        }

        private ushort ResolveRemoteIndex(CustomRecipeRegistry.NamedRecipe entry) =>
            _remote.TryGetValue(entry.Id, out var mapping) && JToken.DeepEquals(mapping.definition, Describe(entry))
                ? mapping.token : Rejected;

        private static ushort NativeWireIndex(ushort localIndex)
        {
            var recipes = Recipes.recipes;
            if (_instance == null || !TogetherSession.IsRemoteClient || recipes == null || localIndex >= recipes.Count ||
                !CustomRecipeRegistry.TryGetTogetherRecipe(recipes[localIndex], out var entry)) return localIndex;
            return _instance.ResolveRemoteIndex(entry);
        }

        private static IEnumerable<CodeInstruction> MapNativeAttempt(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var field = AccessTools.Field(__originalMethod.GetParameters()[0].ParameterType, "recipe");
            var remap = RequireMethod(typeof(TogetherRecipeVariants), nameof(NativeWireIndex), typeof(ushort));
            int replacements = 0;
            foreach (var instruction in instructions)
            {
                yield return instruction;
                if (instruction.opcode != OpCodes.Ldfld || !Equals(instruction.operand, field)) continue;
                yield return new CodeInstruction(OpCodes.Call, remap);
                replacements++;
            }
            if (replacements != 1) throw new InvalidOperationException("Together's craft packet has no unique recipe field.");
        }

        private static void MapServerRecipe(object __0, ref ushort __3)
        {
            var transport = _instance;
            var recipes = Recipes.recipes;
            if (transport == null || !transport._isServer() || recipes == null || __3 == Rejected) return;

            bool identified = __3 >= FirstToken;
            if (identified)
            {
                // Tokens are never recycled. Resolve the current index even after a recipe table rebuild.
                int offset = __3 - FirstToken;
                __3 = Rejected;
                if (recipes.Count >= FirstToken || offset >= transport._hostIds.Count ||
                    !CustomRecipeRegistry.TryGetTogetherRecipe(transport._hostIds[offset], out var entry)) return;
                int index = recipes.IndexOf(entry.Recipe);
                if (index < 0) return;
                __3 = (ushort)index;
            }
            if (__3 >= recipes.Count) return;
            var recipe = recipes[__3];
            if (!identified && VanillaRecipeEdits.TryGet(recipe, out _)) { __3 = Rejected; return; }

            if (RecipeAccess.HasUnlock(recipe))
            {
                uint id = (ushort)transport._peerId.GetValue(__0);
                // Let Together send its normal rejection receipt before any ingredients are spent.
                if (!RecipeAccess.CanCraft(recipe, TogetherSession.GetPlayerBody(id), out _)) __3 = Rejected;
            }
        }

        private static void ClearRemote()
        {
            if (_instance == null) return;
            _instance._remote.Clear();
            _instance._nextNativeRequest = 0f;
        }
    }
}
