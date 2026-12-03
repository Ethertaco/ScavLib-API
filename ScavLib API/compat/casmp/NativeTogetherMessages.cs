using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    /// <summary>Sends versioned SLA messages through Together's own session and delivery methods.</summary>
    internal static class NativeTogetherMessages
    {
        // Together's built-in message enum starts at 50. Check for collisions again when a room starts.
        private const byte MessageId = 42;
        private const string Protocol = "scavlib/1";
        internal const int MaxMessageBytes = 16 * 1024 * 1024;
        private const int ChunkBytes = 24 * 1024;
        private const int ChunkHeader = 13;
        private const int MaxTransferBytes = 3 * MaxMessageBytes;
        private const float RequestTimeout = 12f;
        private const int MaxPendingRequests = 32;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Dictionary<string, Func<uint, JToken, JToken>> ServerHandlers =
            new Dictionary<string, Func<uint, JToken, JToken>>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Action<JToken>> ClientHandlers =
            new Dictionary<string, Action<JToken>>(StringComparer.Ordinal);
        private static readonly Dictionary<long, PendingRequest> Pending = new Dictionary<long, PendingRequest>();
        private static readonly List<long> Expired = new List<long>();
        private static readonly Queue<Outgoing> OutgoingTransfers = new Queue<Outgoing>();
        private static readonly Dictionary<(ushort Peer, int Id), Incoming> IncomingTransfers =
            new Dictionary<(ushort, int), Incoming>();
        private static int _outgoingBytes, _incomingBytes, _nextTransfer;

        private static FieldInfo _serverHandlers;
        private static FieldInfo _clientHandlers;
        private static FieldInfo _peerId;
        private static ConstructorInfo _makePeer;
        private static Func<byte, object> _createWriter;
        private static Action<object, byte[]> _write;
        private static Action<object, object> _sendUp;
        private static Action<object, object, object> _sendDown;
        private static object _reliable;
        private static object _unreliable;
        private static Delegate _serverReceiver;
        private static Delegate _clientReceiver;
        private static bool _installed;
        internal static bool IsInstalled => _installed;
        private static long _nextRequest;

        internal static void Initialize()
        {
            var harmony = new Harmony("com.kanisuko.scavlib.together.native");
            try
            {
                var assembly = TogetherSession.Assembly;
                var net = TogetherSession.Net;
                var peer = assembly.GetType("Together.knetid", true);
                var messageIds = assembly.GetType("Together.NetmsgId", true);
                if (Enum.IsDefined(messageIds, MessageId))
                    throw new InvalidOperationException($"Together already reserves SLA message ID {MessageId}.");
                _peerId = AccessTools.Field(peer, "id") ?? throw new MissingFieldException(peer.FullName, "id");
                _makePeer = AccessTools.Constructor(peer, new[] { typeof(ushort) }) ??
                    throw new MissingMethodException(peer.FullName, ".ctor(ushort)");
                var writer = Required(net, "CreateWriter", typeof(byte));
                var writerType = writer.ReturnType;
                var delivery = writerType.Assembly.GetType("LiteNetLib.DeliveryMethod", true);
                _reliable = Enum.Parse(delivery, "ReliableOrdered");
                _unreliable = Enum.Parse(delivery, "Unreliable");
                _createWriter = (Func<byte, object>)BuildCall(writer, typeof(Func<byte, object>), typeof(byte));
                _write = (Action<object, byte[]>)BuildCall(
                    Required(writerType, "Put", typeof(byte[])), typeof(Action<object, byte[]>), typeof(object), typeof(byte[]));
                var writeSignature = new[] { delivery.MakeByRefType(), writerType.MakeByRefType() };
                _sendUp = (Action<object, object>)BuildCall(Required(net, "Client_Send", writeSignature),
                    typeof(Action<object, object>), typeof(object), typeof(object));
                _sendDown = (Action<object, object, object>)BuildCall(
                    Required(net, "Server_SendTo", writeSignature[0], writeSignature[1], peer.MakeByRefType()),
                    typeof(Action<object, object, object>), typeof(object), typeof(object), typeof(object));

                _serverHandlers = RequiredField(net, "SERVER_MESSAGE_HANDLERS");
                _clientHandlers = RequiredField(net, "CLIENT_MESSAGE_HANDLERS");
                var receiver = assembly.GetType("Together.Multiplayer+HandleMessageDelegate", true);
                _serverReceiver = CreateReceiver(receiver, nameof(ReceiveServer));
                _clientReceiver = CreateReceiver(receiver, nameof(ReceiveClient));

                harmony.Patch(Required(net, "TransportCreated", assembly.GetType("Together.Net+NetType", true), typeof(bool)),
                    postfix: Patch(nameof(InstallReceivers)));
                harmony.Patch(Required(net, "ShutdownReset"), postfix: Patch(nameof(Reset)));
            }
            catch
            {
                harmony.UnpatchSelf();
                throw;
            }
        }

        private static MethodInfo Required(Type type, string name, params Type[] signature) =>
            AccessTools.DeclaredMethod(type, name, signature) ?? throw new MissingMethodException(type.FullName, name);

        private static FieldInfo RequiredField(Type type, string name) =>
            AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);

        private static HarmonyMethod Patch(string name) => new HarmonyMethod(typeof(NativeTogetherMessages), name);

        // Together's in parameters use by-reference signatures. Stage each typed value before the call.
        private static Delegate BuildCall(MethodInfo method, Type delegateType, params Type[] inputTypes)
        {
            var parameters = Array.ConvertAll(inputTypes, type => Expression.Parameter(type));
            var arguments = new List<Expression>();
            var variables = new List<ParameterExpression>();
            var statements = new List<Expression>();
            var instance = method.IsStatic ? null : Expression.Convert(parameters[0], method.DeclaringType);
            var signature = method.GetParameters();
            for (int i = 0; i < signature.Length; i++)
            {
                Type type = signature[i].ParameterType;
                var input = parameters[i + (method.IsStatic ? 0 : 1)];
                if (!type.IsByRef)
                {
                    arguments.Add(Expression.Convert(input, type));
                    continue;
                }
                var value = Expression.Variable(type.GetElementType());
                variables.Add(value);
                statements.Add(Expression.Assign(value, Expression.Convert(input, value.Type)));
                arguments.Add(value);
            }
            Expression call = Expression.Call(instance, method, arguments);
            if (method.ReturnType != typeof(void)) call = Expression.Convert(call, typeof(object));
            statements.Add(call);
            return Expression.Lambda(delegateType, Expression.Block(variables, statements), parameters).Compile();
        }

        private static Delegate CreateReceiver(Type receiver, string methodName)
        {
            var signature = receiver.GetMethod("Invoke").GetParameters();
            var peer = Expression.Parameter(signature[0].ParameterType);
            var reader = Expression.Parameter(signature[1].ParameterType);
            var method = Required(typeof(NativeTogetherMessages), methodName, typeof(ushort), typeof(int), typeof(Func<byte[]>));
            var readBytes = Expression.Lambda<Func<byte[]>>(Expression.Call(reader, Required(reader.Type, "GetRemainingBytes")));
            var call = Expression.Call(method, Expression.Field(peer, _peerId), Expression.Property(reader, "AvailableBytes"), readBytes);
            return Expression.Lambda(receiver, call, peer, reader).Compile();
        }

        private static void InstallReceivers()
        {
            var server = (IDictionary)_serverHandlers.GetValue(null);
            var client = (IDictionary)_clientHandlers.GetValue(null);
            if (server.Contains(MessageId) || client.Contains(MessageId))
            {
                ScavLibPlugin.Log.LogError($"[ScavLib] Another mod has registered Together message ID {MessageId}.");
                return;
            }
            server.Add(MessageId, _serverReceiver);
            client.Add(MessageId, _clientReceiver);
            _installed = true;
        }

        private static void Reset()
        {
            _installed = false;
            Pending.Clear();
            _nextRequest = 0;
            OutgoingTransfers.Clear();
            IncomingTransfers.Clear();
            _outgoingBytes = _incomingBytes = _nextTransfer = 0;
            TogetherMessages.Reset();
        }

        internal static void RegisterServer(string channel, Func<uint, JToken, JToken> handler) =>
            ServerHandlers.Add(channel, handler);

        internal static void RegisterClient(string channel, Action<JToken> handler) => ClientHandlers.Add(channel, handler);

        internal static bool SendToServer(string channel, object payload, bool reliable) =>
            SendUp(Encode("request", channel, 0, payload), reliable);

        internal static bool RequestServer(string channel, object payload, Action<JToken> callback, bool reliable)
        {
            ExpireRequests();
            if (callback == null || Pending.Count >= MaxPendingRequests) return false;
            long id = ++_nextRequest;
            if (!SendUp(Encode("request", channel, id, payload), reliable)) return false;
            Pending.Add(id, new PendingRequest(channel, callback));
            return true;
        }

        internal static bool SendToClient(uint peer, string channel, object payload, bool reliable) =>
            SendDown(peer, Encode("event", channel, 0, payload), reliable);

        private static bool SendUp(byte[] data, bool reliable)
        {
            if (!_installed || !TogetherSession.IsRemoteClient || !TogetherSession.IsConnected || data == null)
                return false;
            if (data.Length > ChunkBytes) return Enqueue(0, data, null);
            _sendUp(reliable ? _reliable : _unreliable, Write(data));
            return true;
        }

        private static bool SendDown(uint peer, byte[] data, bool reliable)
        {
            if (!_installed || !TogetherSession.IsRunning || TogetherSession.IsRemoteClient ||
                peer == 0 || peer > ushort.MaxValue || data == null) return false;
            var player = TogetherSession.GetPlayer(peer);
            if (player == null) return false;
            if (data.Length > ChunkBytes) return Enqueue((ushort)peer, data, player);
            WriteDown((ushort)peer, data, reliable);
            return true;
        }

        private static void WriteDown(ushort peer, byte[] data, bool reliable)
        {
            var key = _makePeer.Invoke(new object[] { peer });
            _sendDown(reliable ? _reliable : _unreliable, Write(data), key);
        }

        private static object Write(byte[] data)
        {
            object writer = _createWriter(MessageId);
            _write(writer, data);
            return writer;
        }

        private static JToken ToToken(object payload) => payload as JToken ??
            (payload == null ? JValue.CreateNull() : JToken.FromObject(payload));

        private static byte[] Encode(string kind, string channel, long id, object payload)
        {
            string json = new JArray(Protocol, kind, channel, id, ToToken(payload)).ToString(Formatting.None);
            if (Utf8.GetByteCount(json) <= MaxMessageBytes) return Utf8.GetBytes(json);
            ScavLibPlugin.Log.LogWarning($"[ScavLib] Together message '{channel}' exceeded the size limit.");
            return null;
        }

        private static void ReceiveServer(ushort peer, int length, Func<byte[]> read)
        {
            if (peer == 0 || TogetherSession.IsRemoteClient ||
                !TryDecode(ReadFrame(peer, length, read), out string kind, out string channel, out long id, out var payload) ||
                kind != "request" || !ServerHandlers.TryGetValue(channel, out var handler)) return;
            JToken result = handler(peer, payload);
            if (id != 0) SendDown(peer, Encode("response", channel, id, result), true);
        }

        private static void ReceiveClient(ushort peer, int length, Func<byte[]> read)
        {
            if (peer != 0 || !TogetherSession.IsRemoteClient ||
                !TryDecode(ReadFrame(peer, length, read), out string kind, out string channel, out long id, out var payload)) return;
            if (kind == "event" && id == 0 && ClientHandlers.TryGetValue(channel, out var handler))
                handler(payload);
            if (kind != "response" || !Pending.TryGetValue(id, out var request) || request.Channel != channel) return;
            Pending.Remove(id);
            if (Time.unscaledTime <= request.Deadline) request.Deliver(payload);
        }

        private static bool TryDecode(byte[] data, out string kind, out string channel,
            out long id, out JToken payload)
        {
            kind = channel = null;
            id = 0;
            payload = null;
            if (data == null) return false;
            try
            {
                using (var reader = new JsonTextReader(new StringReader(Utf8.GetString(data))) { MaxDepth = 32, DateParseHandling = DateParseHandling.None })
                {
                    var packet = JArray.Load(reader);
                    if (packet.Count != 5 || packet[0]?.Type != JTokenType.String || (string)packet[0] != Protocol ||
                        packet[1]?.Type != JTokenType.String || packet[2]?.Type != JTokenType.String ||
                        packet[3]?.Type != JTokenType.Integer || !long.TryParse(packet[3].ToString(), out id) || id < 0)
                        return false;
                    kind = (string)packet[1];
                    channel = (string)packet[2];
                    payload = packet[4];
                    return channel.Length > 0 && channel.Length <= 128;
                }
            }
            catch (JsonException) { return false; }
            catch (DecoderFallbackException) { return false; }
        }

        internal static void Tick()
        {
            if (!_installed) return;
            for (int i = 0; i < 4 && OutgoingTransfers.Count != 0; i++) SendChunk();
            if (IncomingTransfers.Count != 0)
                foreach (var pair in IncomingTransfers.Where(pair => Time.unscaledTime > pair.Value.Deadline).ToArray())
                    DropTransfer(pair.Key, pair.Value);
            ExpireRequests();
        }

        private static bool Enqueue(ushort peer, byte[] data, object player)
        {
            if (_outgoingBytes + data.Length > MaxTransferBytes) return false;
            OutgoingTransfers.Enqueue(new Outgoing(peer, player, ++_nextTransfer, data));
            _outgoingBytes += data.Length;
            return true;
        }

        private static void SendChunk()
        {
            var next = OutgoingTransfers.Dequeue();
            try
            {
                bool current = next.Peer == 0 ? TogetherSession.IsRemoteClient && TogetherSession.IsConnected :
                    ReferenceEquals(next.Player, TogetherSession.GetPlayer(next.Peer));
                if (current)
                {
                    int count = Math.Min(ChunkBytes, next.Data.Length - next.Offset);
                    var frame = new byte[ChunkHeader + count];
                    // A zero byte distinguishes a binary fragment from the JSON envelope.
                    Array.Copy(BitConverter.GetBytes(next.Id), 0, frame, 1, 4);
                    Array.Copy(BitConverter.GetBytes(next.Data.Length), 0, frame, 5, 4);
                    Array.Copy(BitConverter.GetBytes(next.Offset), 0, frame, 9, 4);
                    Buffer.BlockCopy(next.Data, next.Offset, frame, ChunkHeader, count);
                    if (next.Peer == 0) _sendUp(_reliable, Write(frame));
                    else WriteDown(next.Peer, frame, reliable: true);
                    next.Offset += count;
                    if (next.Offset < next.Data.Length)
                    {
                        OutgoingTransfers.Enqueue(next);
                        return;
                    }
                }
            }
            catch (Exception ex) { ScavLibPlugin.Log.LogWarning($"[ScavLib] Together large transfer stopped: {ex.GetBaseException().Message}"); }
            _outgoingBytes -= next.Data.Length;
        }

        private static byte[] ReadFrame(ushort peer, int length, Func<byte[]> read)
        {
            if (length <= 0 || length > MaxMessageBytes) return null;
            byte[] frame = read();
            if (frame.Length != length) return null;
            if (frame[0] != 0) return frame;
            if (length <= ChunkHeader || length > ChunkHeader + ChunkBytes) return null;
            int id = BitConverter.ToInt32(frame, 1);
            int total = BitConverter.ToInt32(frame, 5);
            int offset = BitConverter.ToInt32(frame, 9);
            int bytes = frame.Length - ChunkHeader;
            if (total <= ChunkBytes || total > MaxMessageBytes || offset < 0 || offset >= total ||
                bytes != Math.Min(ChunkBytes, total - offset)) return null;
            var key = (peer, id);
            if (!IncomingTransfers.TryGetValue(key, out var pending))
            {
                if (offset != 0 || total + _incomingBytes > MaxTransferBytes) return null;
                var player = peer == 0 ? null : TogetherSession.GetPlayer(peer);
                if (peer != 0 && player == null) return null;
                pending = new Incoming(total, player);
                IncomingTransfers.Add(key, pending);
                _incomingBytes += total;
            }
            if (pending.Data.Length != total || pending.Offset != offset ||
                (peer != 0 && !ReferenceEquals(pending.Player, TogetherSession.GetPlayer(peer))))
            {
                DropTransfer(key, pending);
                return null;
            }
            Buffer.BlockCopy(frame, ChunkHeader, pending.Data, offset, bytes);
            pending.Offset += bytes;
            pending.Deadline = Time.unscaledTime + RequestTimeout;
            if (pending.Offset != total) return null;
            DropTransfer(key, pending);
            return pending.Data;
        }

        private static void DropTransfer((ushort Peer, int Id) key, Incoming pending)
        {
            IncomingTransfers.Remove(key);
            _incomingBytes -= pending.Data.Length;
        }

        private static void ExpireRequests()
        {
            foreach (var entry in Pending)
                if (Time.unscaledTime > entry.Value.Deadline) Expired.Add(entry.Key);
            foreach (long id in Expired) Pending.Remove(id);
            Expired.Clear();
        }

        private sealed class Outgoing
        {
            internal readonly ushort Peer;
            internal readonly object Player;
            internal readonly int Id;
            internal readonly byte[] Data;
            internal int Offset;

            internal Outgoing(ushort peer, object player, int id, byte[] data)
            { Peer = peer; Player = player; Id = id; Data = data; }
        }

        private sealed class Incoming
        {
            internal readonly byte[] Data;
            internal readonly object Player;
            internal int Offset;
            internal float Deadline;

            internal Incoming(int bytes, object player)
            { Data = new byte[bytes]; Player = player; }
        }

        private sealed class PendingRequest
        {
            internal readonly string Channel;
            internal readonly Action<JToken> Deliver;
            internal readonly float Deadline = Time.unscaledTime + RequestTimeout;

            internal PendingRequest(string channel, Action<JToken> deliver)
            {
                Channel = channel;
                Deliver = deliver;
            }
        }
    }
}
