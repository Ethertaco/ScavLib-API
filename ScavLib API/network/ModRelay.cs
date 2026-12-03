using System;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;

namespace ScavLib.network
{
    public readonly struct ModRelayContext
    {
        public uint SenderId { get; }
        /// <summary>The recipient's room ID, or null when the message is for the whole room.</summary>
        public uint? RecipientId { get; }

        internal ModRelayContext(uint senderId, uint? recipientId)
        {
            SenderId = senderId;
            RecipientId = recipientId;
        }
    }

    public static partial class ModNetwork
    {
        private const string RelayRoute = "sla.mods.relay.v1";

        internal static bool Relay(ModChannel channel, uint? target, JToken data, bool reliable,
            Action<ModReplyStatus> complete = null)
        {
            if ((!IsHost && !IsClient) || (target.HasValue && target.Value > ushort.MaxValue)) return false;
            return SendPacket(channel, data, packet =>
            {
                if (IsHost) return DeliverRelay(channel, ModPlayers.HostId, target, packet, data ?? JValue.CreateNull(), reliable);
                packet["target"] = target.HasValue ? new JValue(target.Value) : JValue.CreateNull();
                packet["reliable"] = reliable;
                return complete == null ? SendHostEnvelope(RelayRoute, packet, null, reliable) :
                    SendRequest(RelayRoute, packet, reply => complete(reply.Status), reliable);
            });
        }

        private static JToken ReceiveRelay(uint sender, JToken packet)
        {
            bool accepted = false;
            if (TryChannel(packet, out var channel, out var value) && channel.AuthorizeRelay != null &&
                TogetherSession.HasPlayer(sender) && packet["reliable"]?.Type == JTokenType.Boolean &&
                packet["target"] is JToken targetValue && (targetValue.Type == JTokenType.Null || TryPeerId(targetValue, out _)))
            {
                uint? target = targetValue.Type == JTokenType.Null ? (uint?)null : (uint)targetValue;
                try
                {
                    if ((!target.HasValue || TogetherSession.HasPlayer(target.Value)) &&
                        channel.AuthorizeRelay(new ModRelayContext(sender, target), value.DeepClone()))
                    {
                        var outgoing = new JObject { ["address"] = channel.Address, ["data"] = packet["data"] };
                        accepted = DeliverRelay(channel, sender, target, outgoing, value, (bool)packet["reliable"]);
                    }
                }
                catch (Exception ex) { LogFailure(channel.Address, ex); }
            }
            return new JObject { ["ok"] = accepted };
        }

        private static bool DeliverRelay(ModChannel channel, uint sender, uint? target, JObject packet, JToken value, bool reliable)
        {
            if (target.HasValue && !TogetherSession.HasPlayer(target.Value)) return false;
            packet["sender"] = sender;
            if (!Fits(packet)) return false;
            if (target == ModPlayers.HostId) return InvokeRelayed(channel, sender, value);
            if (target.HasValue) return TogetherMessages.SendToClient(target.Value, RelayRoute, packet, reliable);
            bool sent = TogetherMessages.Broadcast(RelayRoute, packet, false, reliable);
            return InvokeRelayed(channel, sender, value) || sent;
        }

        private static void ReceiveRelayed(JToken packet)
        {
            if (IsClient && TryChannel(packet, out var channel, out var value) && TryPeerId(packet["sender"], out uint sender))
                InvokeRelayed(channel, sender, value);
        }

        private static bool InvokeRelayed(ModChannel channel, uint sender, JToken value)
        {
            if (channel.OnRelayed == null) return false;
            try { channel.OnRelayed(sender, value); return true; }
            catch (Exception ex) { LogFailure(channel.Address, ex); return false; }
        }

        internal static bool TryPeerId(JToken value, out uint id)
        {
            id = 0;
            return value?.Type == JTokenType.Integer && uint.TryParse(value.ToString(), out id) && id <= ushort.MaxValue;
        }
    }

    public sealed partial class ModChannel
    {
        internal readonly Func<ModRelayContext, JToken, bool> AuthorizeRelay;
        internal readonly Action<uint, JToken> OnRelayed;

        /// <summary>Sends on the host, or asks the host to relay on the client. Host and client can both be recipients.</summary>
        public bool SendToPeer(uint peerId, JToken data, bool reliable = true) =>
            ModNetwork.Relay(this, peerId, data, reliable);

        /// <summary>Delivers through the host to the whole room, including the host and the sender.</summary>
        public bool BroadcastToRoom(JToken data, bool reliable = true) => ModNetwork.Relay(this, null, data, reliable);

        /// <summary>Requests a relay from a client and reports whether the host accepted it.</summary>
        public bool RequestRelay(uint? peerId, JToken data, Action<ModReplyStatus> complete, bool reliable = true)
        {
            if (complete == null) throw new ArgumentNullException(nameof(complete));
            return ModNetwork.IsClient && ModNetwork.Relay(this, peerId, data, reliable, complete);
        }
    }
}
