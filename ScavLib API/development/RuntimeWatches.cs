using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using ScavLib.content;
using ScavLib.util;
using UnityEngine;

namespace ScavLib.development
{
    public enum RuntimeWatchStatus { Available, Missing, Error }

    /// <summary>A read-only observation of a value in the current game session.</summary>
    public sealed class RuntimeWatchValue
    {
        internal RuntimeWatchValue(string owner, string key, RuntimeWatchStatus status, string value)
        {
            Owner = owner;
            Key = key;
            Status = status;
            Value = value;
        }

        public string Owner { get; }
        public string Key { get; }
        public RuntimeWatchStatus Status { get; }
        public string Value { get; }
    }

    /// <summary>Samples mod-supplied values and local game fields on Unity's main thread.</summary>
    public static class RuntimeWatches
    {
        private const string ConsoleOwner = "scavlib.console";
        private static readonly Dictionary<(string Owner, string Key), Watch> Watches =
            new Dictionary<(string Owner, string Key), Watch>();
        private static IReadOnlyList<RuntimeWatchValue> _overlay = Array.Empty<RuntimeWatchValue>();
        private static float _nextSample;
        private static Vector2 _scroll;

        public static bool OverlayVisible { get; private set; }

        /// <summary>Registers a scalar reader. Return null while the target is unavailable.</summary>
        public static IDisposable Register(string owner, string key, Func<object> read)
        {
            HotReload.RequireMainThread();
            if (string.IsNullOrWhiteSpace(owner)) throw new ArgumentException("Provide the mod GUID.", nameof(owner));
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Provide a watch key.", nameof(key));
            if (read == null) throw new ArgumentNullException(nameof(read));

            var address = (owner, key);
            if (Watches.ContainsKey(address)) throw new InvalidOperationException($"The watch '{owner}/{key}' is already registered.");
            var watch = new Watch(address, read);
            Watches.Add(address, watch);
            return watch;
        }

        public static IReadOnlyList<RuntimeWatchValue> Sample()
        {
            HotReload.RequireMainThread();
            return Array.AsReadOnly(Watches.Values.ToArray()
                .OrderBy(watch => watch.Address.Owner, StringComparer.Ordinal)
                .ThenBy(watch => watch.Address.Key, StringComparer.Ordinal)
                .Select(watch => watch.Sample()).ToArray());
        }

        /// <summary>Lists scalar static field paths from the specified loaded plugin assembly.</summary>
        public static IReadOnlyList<string> GetStaticFields(string pluginGuid)
        {
            HotReload.RequireMainThread();
            var assembly = AssemblyFor(pluginGuid);
            var result = new List<string>();
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types; }
            foreach (var type in types)
                if (type != null && !type.ContainsGenericParameters)
                    foreach (var field in type.GetFields(StaticFields))
                        if (IsScalar(field.FieldType)) result.Add(type.FullName + "." + field.Name);
            result.Sort(StringComparer.Ordinal);
            return result.AsReadOnly();
        }

        /// <summary>Registers a read-only watch for a plugin type's static scalar field.</summary>
        public static IDisposable RegisterStatic(string owner, string key, string pluginGuid, string path)
        {
            HotReload.RequireMainThread();
            int split = path?.LastIndexOf('.') ?? -1;
            if (split <= 0 || split == path.Length - 1) throw new ArgumentException("Use the full type name followed by its static field.", nameof(path));
            var type = AssemblyFor(pluginGuid).GetType(path.Substring(0, split), throwOnError: false);
            var field = type?.GetField(path.Substring(split + 1), StaticFields);
            if (type == null || type.ContainsGenericParameters || field == null || !IsScalar(field.FieldType))
                throw new ArgumentException($"'{path}' is not a static scalar field in '{pluginGuid}'.", nameof(path));
            return Register(owner, key, () => field.GetValue(null));
        }

        private const BindingFlags StaticFields = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        private static Assembly AssemblyFor(string pluginGuid)
        {
            if (string.IsNullOrWhiteSpace(pluginGuid) || !Chainloader.PluginInfos.TryGetValue(pluginGuid, out var plugin) || !plugin.Instance)
                throw new ArgumentException($"'{pluginGuid}' is not a loaded plugin.", nameof(pluginGuid));
            return plugin.Instance.GetType().Assembly;
        }

        public static void ShowOverlay(bool visible)
        {
            HotReload.RequireMainThread();
            OverlayVisible = visible;
            _nextSample = 0f;
            if (!visible) _overlay = Array.Empty<RuntimeWatchValue>();
        }

        internal static void AddConsoleField(string target, string path)
        {
            Func<object> resolve;
            Type type;
            switch (target)
            {
                case "player":
                    type = typeof(Body);
                    resolve = () => GameUtil.GetBody();
                    break;
                case "held":
                    type = typeof(Item);
                    resolve = () => GameUtil.GetBody() is Body body && body ? body.GetItem(body.handSlot) : null;
                    break;
                case "world":
                    type = typeof(WorldGeneration);
                    resolve = () => GameUtil.GetWorld();
                    break;
                default: throw new ArgumentException("Use player, held, or world as the watch target.");
            }

            var fields = new List<FieldInfo>();
            foreach (string name in path.Split('.'))
            {
                var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public);
                if (field == null) throw new ArgumentException($"'{type.Name}' has no public instance field '{name}'.");
                fields.Add(field);
                type = field.FieldType;
            }
            if (!IsScalar(type)) throw new ArgumentException($"'{path}' must end at a scalar field.");

            Register(ConsoleOwner, target + "." + path, () =>
            {
                object value = resolve();
                foreach (var field in fields)
                {
                    if (IsMissing(value)) return null;
                    value = field.GetValue(value);
                }
                return value;
            });
        }

        internal static bool RemoveConsoleField(string target, string path) =>
            Watches.Remove((ConsoleOwner, target + "." + path));

        internal static void AddConsoleStatic(string pluginGuid, string path) =>
            RegisterStatic(ConsoleOwner, StaticKey(pluginGuid, path), pluginGuid, path);

        internal static bool RemoveConsoleStatic(string pluginGuid, string path) =>
            Watches.Remove((ConsoleOwner, StaticKey(pluginGuid, path)));

        private static string StaticKey(string pluginGuid, string path) => $"static.{pluginGuid}/{path}";

        internal static void Tick()
        {
            if (!OverlayVisible || Time.realtimeSinceStartup < _nextSample) return;
            _nextSample = Time.realtimeSinceStartup + .25f;
            _overlay = Sample();
        }

        internal static void Draw()
        {
            if (!OverlayVisible || Event.current == null) return;
            var header = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, richText = false };
            var row = new GUIStyle(GUI.skin.label) { wordWrap = true, richText = false };
            GUILayout.BeginArea(new Rect(12f, 12f, Mathf.Clamp(Screen.width * .4f, 200f, 500f),
                Mathf.Clamp(Screen.height * .4f, 80f, 360f)), GUI.skin.box);
            GUILayout.Label("Runtime watches", header);
            _scroll = GUILayout.BeginScrollView(_scroll);
            foreach (var value in _overlay)
                GUILayout.Label($"{value.Owner}/{value.Key}  {value.Value}", row);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private static bool IsMissing(object value) => value == null || value is UnityEngine.Object unity && !unity;
        private static bool IsScalar(Type type) => type.IsEnum || type == typeof(string) ||
            (type.IsPrimitive && type != typeof(IntPtr) && type != typeof(UIntPtr)) || type == typeof(decimal);

        private static string OneLine(string value)
        {
            if (value.Length > 240) value = value.Substring(0, 240) + "…";
            return value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        }

        private sealed class Watch : IDisposable
        {
            internal readonly (string Owner, string Key) Address;
            private readonly Func<object> _read;

            internal Watch((string, string) address, Func<object> read)
            {
                Address = address;
                _read = read;
            }

            internal RuntimeWatchValue Sample()
            {
                try
                {
                    object value = _read();
                    if (IsMissing(value)) return Result(RuntimeWatchStatus.Missing, "(unavailable)");
                    if (!IsScalar(value.GetType())) return Result(RuntimeWatchStatus.Error, "Expected a scalar value.");
                    return Result(RuntimeWatchStatus.Available, OneLine(Convert.ToString(value, CultureInfo.InvariantCulture)));
                }
                catch (Exception ex)
                {
                    return Result(RuntimeWatchStatus.Error, OneLine(ex.GetBaseException().Message));
                }
            }

            private RuntimeWatchValue Result(RuntimeWatchStatus status, string text) =>
                new RuntimeWatchValue(Address.Owner, Address.Key, status, text);

            public void Dispose()
            {
                HotReload.RequireMainThread();
                if (Watches.TryGetValue(Address, out var current) && current == this) Watches.Remove(Address);
            }
        }
    }
}
