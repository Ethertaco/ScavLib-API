using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using BepInEx;
using ScavLib.assets;
using ScavLib.compat.ccl;
using ScavLib.recipe;

namespace ScavLib.content
{
    /// <summary>The declaration entry point in a hot-reloadable content assembly.</summary>
    public interface IHotReloadContent
    {
        /// <summary>Adds content builders to the batch. Use the batch instead of registering directly.</summary>
        void Define(ContentReloadBatch content);
    }

    /// <summary>Includes a parameterless static registration method in the plugin's hot reload batch.</summary>
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class HotReloadRegistrationAttribute : Attribute
    {
        public HotReloadRegistrationAttribute(int order = 0) => Order = order;

        /// <summary>Lower values run first. Methods at the same order are sorted by name.</summary>
        public int Order { get; }
    }

    internal sealed class HotReloadAssembly : HotReloadSource
    {
        private readonly string _entryType;
        private readonly string _pluginMethod;
        private readonly bool _replayRegistrations;
        private bool IsPluginEntry => _pluginMethod != null || _replayRegistrations;
        private string _committedHash;
        private string[] _committedIds = Array.Empty<string>();

        internal HotReloadAssembly(string owner, string path, string entryType, bool automatic, string pluginMethod = null,
            bool replayRegistrations = false)
            : base(owner, "assembly", path, automatic)
        {
            if (string.IsNullOrWhiteSpace(entryType)) throw new ArgumentException("Provide the full content entry type name.", nameof(entryType));
            _entryType = entryType;
            _pluginMethod = pluginMethod;
            _replayRegistrations = replayRegistrations;
        }

        internal override bool Ready => CustomRecipeRegistry.IsReady &&
            (CclContentBackend.Initialized || CclContentBackend.UnavailableReason != null);

        internal override bool Reload(byte[] bytes)
        {
            string hash;
            using (var sha = SHA256.Create()) hash = Convert.ToBase64String(sha.ComputeHash(bytes));
            if (hash == _committedHash) return false;
            if (CclContentBackend.UnavailableReason is string reason) throw new InvalidOperationException(reason);

            ContentReloadBatch manifest;
            using (ContentReloadTransaction.BeginDeclaration())
            {
                var assembly = Assembly.Load(bytes);
                var type = assembly.GetType(_entryType, throwOnError: true);
                manifest = new ContentReloadBatch(Owner, ModAssets.For(Owner, Path.GetDirectoryName(FilePath), assembly));
                if (IsPluginEntry)
                {
                    var metadata = type.GetCustomAttribute<BepInPlugin>();
                    if (type.Assembly != assembly || metadata?.GUID != Owner)
                        throw new InvalidOperationException($"'{_entryType}' does not declare the original plugin GUID '{Owner}'.");
                    if (_replayRegistrations)
                    {
                        var methods = _pluginMethod == null
                            ? FindMarkedPluginEntries(type) : new[] { FindPluginEntry(type, _pluginMethod, true) };
                        ContentReloadTransaction.GatherRegistrations(manifest, () =>
                        {
                            foreach (var method in methods) method.Invoke(null, null);
                        });
                    }
                    else
                        FindPluginEntry(type, _pluginMethod, false).Invoke(null, new object[] { manifest });
                }
                else
                {
                    if (type.Assembly != assembly || !type.IsVisible || type.IsAbstract || type.ContainsGenericParameters ||
                        !typeof(IHotReloadContent).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) == null)
                        throw new InvalidOperationException($"'{_entryType}' must be a public content entry with a parameterless constructor.");
                    ((IHotReloadContent)Activator.CreateInstance(type)).Define(manifest);
                }
            }

            _committedIds = manifest.Commit(_committedIds, removeObsolete: IsPluginEntry);
            _committedHash = hash;
            return true;
        }

        internal static MethodInfo FindPluginEntry(Type type, string name, bool replayRegistrations)
        {
            var parameters = replayRegistrations ? Type.EmptyTypes : new[] { typeof(ContentReloadBatch) };
            var method = type.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.DeclaredOnly, null, parameters, null);
            if (!typeof(BaseUnityPlugin).IsAssignableFrom(type) || method == null || method.ContainsGenericParameters ||
                method.ReturnType != typeof(void))
                throw new InvalidOperationException($"'{type.FullName}.{name}' must be a static void method " +
                    (replayRegistrations ? "without parameters." : "taking ContentReloadBatch."));
            return method;
        }

        internal static MethodInfo[] FindMarkedPluginEntries(Type type)
        {
            var entries = type.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Select(method => (Method: method, Marker: method.GetCustomAttribute<HotReloadRegistrationAttribute>()))
                .Where(entry => entry.Marker != null)
                .OrderBy(entry => entry.Marker.Order)
                .ThenBy(entry => entry.Method.Name, StringComparer.Ordinal)
                .Select(entry => entry.Method).ToArray();
            if (entries.Length == 0)
                throw new InvalidOperationException($"'{type.FullName}' has no methods marked with [HotReloadRegistration].");
            foreach (var method in entries)
                if (!method.IsStatic || method.ContainsGenericParameters || method.ReturnType != typeof(void) ||
                    method.GetParameters().Length != 0)
                    throw new InvalidOperationException($"'{type.FullName}.{method.Name}' must be static void without parameters.");
            return entries;
        }

        internal override void Release() { }
    }
}
