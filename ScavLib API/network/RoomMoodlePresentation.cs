using Newtonsoft.Json.Linq;
using ScavLib.status;
using System;
using UnityEngine;

namespace ScavLib.network
{
    internal static class RoomMoodlePresentation
    {
        internal static JObject Write(string owner, StatusMoodle moodle)
        {
            if (string.IsNullOrWhiteSpace(moodle.Title) || moodle.Title.Length > 200 ||
                moodle.Description.Length > 1000 || moodle.Severity > 100) return null;
            return new JObject
            {
                ["title"] = moodle.Title,
                ["description"] = moodle.Description,
                ["severity"] = moodle.Severity,
                ["glow"] = moodle.Glow,
                ["sidebar"] = moodle.Sidebar,
                ["chippedOnly"] = moodle.ChippedOnly,
                ["animation"] = RoomDefinition.WriteArtClip(owner, moodle.Animation)
            };
        }

        internal static StatusMoodle Read(string owner, string id, RoomFields fields, Sprite sprite, Func<string, Sprite> image)
        {
            string title = fields.Text("title", 200);
            string description = fields.Text("description", 1000, empty: true);
            var moodle = fields.Has("animation")
                ? new StatusMoodle(RoomDefinition.ReadArtClip(owner, id, new RoomFields(fields.Object("animation")), image), title, description)
                : new StatusMoodle(sprite ? sprite : throw RoomFields.Invalid("image"), title, description);
            return moodle.WithStyle(fields.Has("severity") ? (int?)fields.Integer("severity", 0, 100) : null,
                fields.Has("glow") && fields.Flag("glow"), fields.Has("sidebar") && fields.Flag("sidebar"),
                fields.Has("chippedOnly") && fields.Flag("chippedOnly"));
        }
    }
}
