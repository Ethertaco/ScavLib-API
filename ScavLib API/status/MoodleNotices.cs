using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;
using ScavLib.network;
using UnityEngine;

namespace ScavLib.status
{
    /// <summary>Shows a temporary icon in the native moodle bar without creating a saved status.</summary>
    public static class MoodleNotices
    {
        private const int MaxRoomNotices = 32;
        private static readonly ConditionalWeakTable<Body, Dictionary<string, Notice>> Notices =
            new ConditionalWeakTable<Body, Dictionary<string, Notice>>();
        private static readonly ConditionalWeakTable<Body, Dictionary<string, Notice>> Received =
            new ConditionalWeakTable<Body, Dictionary<string, Notice>>();

        /// <summary>Replaces the notice with the same mod and ID. Optionally uses the game's immediate alert.</summary>
        public static bool Show(string owner, string id, StatusMoodle moodle, float seconds = 3f, bool alert = false)
            => ShowLocal("scavlib.notice." + StatusBuilder.QualifyId(id, owner) + "/", moodle, seconds, alert);

        /// <summary>Shows a notice locally and includes it in the host's room snapshots while it is active.</summary>
        /// <remarks>Publish the icon or register and share its animation frames before opening the room.</remarks>
        public static bool ShowInRoom(string owner, string id, StatusMoodle moodle, float seconds = 3f, bool alert = false)
        {
            string key = "scavlib.notice." + StatusBuilder.QualifyId(id, owner) + "/";
            if (!(seconds > 0f && seconds <= 3600f)) throw new ArgumentOutOfRangeException(nameof(seconds));
            if (TogetherSession.IsRemoteClient) return false;
            var display = RoomMoodlePresentation.Write(owner, moodle);
            string image = RoomContent.GetPublishedImageKey(owner, moodle.Icon);
            if (display == null || (!(display["animation"] is JObject) && image == null)) return false;
            display["image"] = image;
            var body = PlayerCamera.main?.body;
            if (ActiveNotices(Notices, body).Count(notice => notice.Wire != null && notice.Id != key) >= MaxRoomNotices) return false;
            var wire = new JObject { ["owner"] = owner, ["id"] = id, ["display"] = display };
            return ShowLocal(key, moodle, seconds, alert, wire);
        }

        private static bool ShowLocal(string key, StatusMoodle moodle, float seconds, bool alert, JObject wire = null)
        {
            if (!(seconds > 0f && seconds <= float.MaxValue)) throw new ArgumentOutOfRangeException(nameof(seconds));
            var camera = PlayerCamera.main;
            if (!camera || !camera.body || !camera.body.alive || !WorldGeneration.world || !WorldGeneration.world.worldExists ||
                (!moodle.Icon && moodle.Animation == null)) return false;
            var items = Notices.GetOrCreateValue(camera.body);
            items[key] = new Notice(key, moodle, Time.unscaledTimeAsDouble + seconds, wire);
            if (alert) camera.DoAlert(moodle.Title, moodle.Glow);
            return true;
        }

        public static bool Remove(string owner, string id)
        {
            string key = "scavlib.notice." + StatusBuilder.QualifyId(id, owner) + "/";
            var body = PlayerCamera.main?.body;
            return body && Notices.TryGetValue(body, out var items) && items.Remove(key);
        }

        internal static IEnumerable<Notice> Active(Body body)
            => ActiveNotices(Notices, body).Concat(ActiveNotices(Received, body));

        private static IEnumerable<Notice> ActiveNotices(ConditionalWeakTable<Body, Dictionary<string, Notice>> source, Body body)
        {
            if (!body || !source.TryGetValue(body, out var items)) return Array.Empty<Notice>();
            double now = Time.unscaledTimeAsDouble;
            foreach (var expired in items.Values.Where(value => value.Until <= now).ToArray()) items.Remove(expired.Id);
            return items.Values;
        }

        internal static JArray CaptureRoom()
        {
            double now = Time.unscaledTimeAsDouble;
            var rows = new JArray();
            foreach (var notice in ActiveNotices(Notices, PlayerCamera.main?.body))
                if (notice.Wire != null)
                {
                    var row = (JObject)notice.Wire.DeepClone();
                    row["seconds"] = notice.Until - now;
                    rows.Add(row);
                }
            return rows;
        }

        internal static void ApplyRoom(Body body, JArray rows)
        {
            if (!body) return;
            Received.TryGetValue(body, out var previous);
            Received.Remove(body);
            if (rows == null || rows.Count == 0 || rows.Count > MaxRoomNotices) return;
            double now = Time.unscaledTimeAsDouble;
            var items = Received.GetOrCreateValue(body);
            foreach (var row in rows)
            {
                try
                {
                    var fields = new RoomFields(row);
                    string owner = fields.Id("owner"), id = fields.Id("id");
                    string key = "scavlib.room.notice." + StatusBuilder.QualifyId(id, owner) + "/";
                    float seconds = fields.Number("seconds", float.Epsilon, 3600f);
                    var display = fields.Object("display");
                    if (previous != null && previous.TryGetValue(key, out var prior) && JToken.DeepEquals(prior.Wire, display))
                    {
                        items[key] = new Notice(key, prior.Moodle, now + seconds, display);
                        continue;
                    }
                    var presentation = new RoomFields(display);
                    string image = presentation.Id("image", optional: true);
                    Sprite icon = image == null ? null : GetSprite(image);
                    var moodle = RoomMoodlePresentation.Read(owner, id, presentation, icon,
                        address => GetSprite(address.Substring(owner.Length + 1)));
                    items[key] = new Notice(key, moodle, now + seconds, display);

                    Sprite GetSprite(string name) => RoomContent.TryGetSprite(owner, name, out var value) ? value : null;
                }
                catch (InvalidDataException) { /* The referenced image may arrive with the room package. */ }
            }
        }

        internal readonly struct Notice
        {
            internal readonly string Id;
            internal readonly StatusMoodle Moodle;
            internal readonly double Until;
            internal readonly JObject Wire;

            internal Notice(string id, StatusMoodle moodle, double until, JObject wire)
            { Id = id; Moodle = moodle; Until = until; Wire = wire; }
        }
    }
}
