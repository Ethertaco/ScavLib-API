using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ScavLib.compat.casmp;

namespace ScavLib.compat.ccl
{
    /// <summary>Receives CCL 1.2 multipart envelopes on the CCL 1.1 Together bridge.</summary>
    internal sealed class CclLegacyFrames
    {
        private const ushort MultipartMarker = 65534;
        private const int MaxPartLength = 250000;
        private const int MaxMessageLength = 16 * 1024 * 1024;
        private const int MaxPartCount = (MaxMessageLength + MaxPartLength - 1) / MaxPartLength;
        private const int HeaderLength = 10;
        private const int MaxPending = 32;

        private static CclLegacyFrames _instance;
        [ThreadStatic] private static uint _sender;

        private readonly Func<object, string> _readLegacy;
        private readonly MethodInfo _peekShort, _getShort, _getInt;
        private readonly PropertyInfo _available;
        private readonly Dictionary<(uint Sender, uint Id), Transfer> _pending = new Dictionary<(uint, uint), Transfer>();

        private sealed class Transfer
        {
            internal readonly string[] Parts;
            internal int Remaining;
            internal int Length;
            internal DateTime Expires;

            internal Transfer(int count)
            {
                Parts = new string[count];
                Remaining = count;
            }
        }

        internal static void Initialize(Type bridge)
        {
            var harmony = new Harmony("com.kanisuko.scavlib.ccl.legacy-frames");
            try { _instance = new CclLegacyFrames(bridge, harmony); }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogWarning($"[ScavLib] CCL 1.2 multipart receive is unavailable: {ex.GetBaseException().Message}");
            }
        }

        private CclLegacyFrames(Type bridge, Harmony harmony)
        {
            var reader = TogetherSession.Assembly.GetReferencedAssemblies().Single(name => name.Name == "LiteNetLib");
            var readerType = Assembly.Load(reader).GetType("LiteNetLib.Utils.NetDataReader", throwOnError: true);
            _peekShort = Required(readerType, "PeekUShort");
            _getShort = Required(readerType, "GetUShort");
            _getInt = Required(readerType, "GetUInt");
            _available = readerType.GetProperty("AvailableBytes") ?? throw new MissingMemberException(readerType.FullName, "AvailableBytes");

            var read = Required(bridge, "ReadString", typeof(object));
            _readLegacy = (Func<object, string>)read.CreateDelegate(typeof(Func<object, string>));
            // The legacy reader handles the nested frame; the scope identifies the sending peer.
            harmony.Patch(Required(bridge, "HandleEnvelope", typeof(uint), typeof(object), typeof(bool)),
                prefix: Patch(nameof(EnterEnvelope)), finalizer: Patch(nameof(ExitEnvelope)));
            harmony.Patch(read, prefix: Patch(nameof(ReadMultipart)));
            harmony.Patch(Required(TogetherSession.Net, "ShutdownReset"), postfix: Patch(nameof(Reset)));
        }

        private static MethodInfo Required(Type type, string name, params Type[] parameters) =>
            AccessTools.Method(type, name, parameters) ?? throw new MissingMethodException(type.FullName, name);

        private static HarmonyMethod Patch(string name) => new HarmonyMethod(typeof(CclLegacyFrames), name);

        private static void EnterEnvelope(uint __0, out uint __state)
        {
            __state = _sender;
            _sender = __0;
        }

        private static void ExitEnvelope(uint __state) => _sender = __state;

        private static void Reset() => _instance?._pending.Clear();

        private static bool ReadMultipart(object __0, ref string __result)
        {
            var bridge = _instance;
            if (bridge == null || __0 == null || (int)bridge._available.GetValue(__0) < 2 ||
                (ushort)bridge._peekShort.Invoke(__0, null) != MultipartMarker) return true;

            __result = bridge.Assemble(__0);
            return false;
        }

        private string Assemble(object reader)
        {
            int bytes = (int)_available.GetValue(reader);
            if (bytes < HeaderLength + 2 || bytes > HeaderLength + MaxPartLength + 32) return null;
            _getShort.Invoke(reader, null);
            var key = (_sender, (uint)_getInt.Invoke(reader, null));
            int index = (ushort)_getShort.Invoke(reader, null);
            int count = (ushort)_getShort.Invoke(reader, null);
            if (count < 2 || count > MaxPartCount || index >= count ||
                (ushort)_peekShort.Invoke(reader, null) == MultipartMarker) return null;

            string part = _readLegacy(reader);
            if (string.IsNullOrEmpty(part) || part.Length > MaxPartLength ||
                (index + 1 < count && part.Length != MaxPartLength) || (int)_available.GetValue(reader) != 0) return null;

            DateTime now = DateTime.UtcNow;
            foreach (var expired in _pending.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToArray())
                _pending.Remove(expired);
            if (!_pending.TryGetValue(key, out var transfer))
            {
                if (_pending.Count >= MaxPending) return null;
                _pending.Add(key, transfer = new Transfer(count));
            }
            if (transfer.Parts.Length != count || transfer.Parts[index] != null) return null;
            if (transfer.Length + part.Length > MaxMessageLength ||
                _pending.Values.Sum(value => value.Length) + part.Length > 2 * MaxMessageLength)
            {
                _pending.Remove(key);
                return null;
            }

            transfer.Parts[index] = part;
            transfer.Length += part.Length;
            transfer.Expires = now.AddSeconds(20);
            if (--transfer.Remaining != 0) return null;
            _pending.Remove(key);
            return string.Concat(transfer.Parts);
        }
    }
}
