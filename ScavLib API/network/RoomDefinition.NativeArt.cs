using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using ScavLib.item;
using UnityEngine;

namespace ScavLib.network
{
    internal sealed partial class RoomDefinition
    {
        private JObject CaptureItemArt(NativeItemArt art)
        {
            if (art == null) return null;
            var result = new JObject();
            AddClip("icon", art.Icon);
            AddClip("world", art.World);
            AddClip("worn", art.Worn);
            AddClip("liquidMask", art.LiquidMask);
            if (art.IconSize.HasValue) result["iconSize"] = WriteItemVector(art.IconSize);
            if (art.HandOffset.HasValue) result["handOffset"] = WriteItemVector(art.HandOffset);
            if (art.IconScale.HasValue) result["iconScale"] = art.IconScale.Value;
            if (art.WeightFloor.HasValue) result["minimumWeight"] = art.WeightFloor.Value;
            if (art.SecondarySortOffset.HasValue) result["secondarySortOffset"] = art.SecondarySortOffset.Value;
            if (art.PrimarySortOrder.HasValue) result["primarySortOrder"] = art.PrimarySortOrder.Value;
            if (art.SecondarySortOrder.HasValue) result["secondarySortOrder"] = art.SecondarySortOrder.Value;
            var parts = new JArray();
            foreach (var part in art.Parts)
                if (WriteArtClip(part.Value) is JObject clip)
                    parts.Add(new JObject { ["limb"] = (int)part.Key, ["clip"] = clip });
            if (parts.Count != 0) result["parts"] = parts;
            return result.Count == 0 ? null : result;

            void AddClip(string key, SpriteAnimation animation)
            {
                if (WriteArtClip(animation) is JObject clip) result[key] = clip;
            }
        }

        private JObject WriteArtClip(SpriteAnimation animation) => WriteArtClip(Owner, animation);

        internal static JObject WriteArtClip(string owner, SpriteAnimation animation)
        {
            if (animation == null) return null;
            var frames = new JArray();
            foreach (var frame in animation.Frames)
            {
                string key = RoomContent.GetPublishedImageKey(owner, frame.Sprite);
                if (key == null) return null;
                var value = new JObject { ["image"] = key };
                if (frame.Milliseconds > 0) value["milliseconds"] = frame.Milliseconds;
                else value["seconds"] = frame.Duration;
                frames.Add(value);
            }
            return new JObject { ["loop"] = animation.Loop, ["frames"] = frames };
        }

        private NativeItemArt ReadItemArt(RoomFields definition, Func<string, Sprite> image)
        {
            if (!definition.Has("art")) return null;
            var fields = new RoomFields(definition.Object("art"));
            var art = new NativeItemArt
            {
                Icon = ReadOptionalClip("icon"),
                World = ReadOptionalClip("world"),
                Worn = ReadOptionalClip("worn"),
                LiquidMask = ReadOptionalClip("liquidMask"),
                IconSize = ReadOptionalVector(fields, "iconSize"),
                HandOffset = ReadOptionalVector(fields, "handOffset"),
                IconScale = ReadOptionalNumber(fields, "iconScale"),
                WeightFloor = ReadOptionalNumber(fields, "minimumWeight"),
                SecondarySortOffset = ReadOptionalInt(fields, "secondarySortOffset", int.MinValue, int.MaxValue),
                PrimarySortOrder = ReadOptionalInt(fields, "primarySortOrder", int.MinValue, int.MaxValue),
                SecondarySortOrder = ReadOptionalInt(fields, "secondarySortOrder", int.MinValue, int.MaxValue)
            };
            if (fields.Has("parts"))
            {
                foreach (var token in fields.Array("parts", Enum.GetValues(typeof(VanillaLimb)).Length))
                {
                    var part = new RoomFields(token);
                    var limb = (VanillaLimb)part.Integer("limb", 0, (int)VanillaLimb.FootB);
                    art.Parts.Add(limb, ReadArtClip(new RoomFields(part.Object("clip")), limb.ToString(), image));
                }
            }
            return art;

            SpriteAnimation ReadOptionalClip(string key) =>
                fields.Has(key) ? ReadArtClip(new RoomFields(fields.Object(key)), key, image) : null;
        }

        private SpriteAnimation ReadArtClip(RoomFields clip, string key, Func<string, Sprite> image) =>
            ReadArtClip(Owner, Id + "." + key, clip, image);

        internal static SpriteAnimation ReadArtClip(string owner, string id, RoomFields clip, Func<string, Sprite> image)
        {
            var frames = clip.Array("frames", 512).Select(token =>
            {
                var frame = new RoomFields(token);
                var sprite = image(ModData.Address(owner, frame.Id("image")));
                if (!sprite) throw RoomFields.Invalid("art.frames.image");
                return frame.Has("milliseconds")
                    ? new SpriteAnimationFrame(sprite, frame.Integer("milliseconds", 1, int.MaxValue))
                    : new SpriteAnimationFrame(sprite, frame.Number("seconds", float.Epsilon, float.MaxValue));
            }).ToArray();
            if (frames.Length == 0 || frames.Any(frame => (frame.Milliseconds > 0) != (frames[0].Milliseconds > 0)))
                throw RoomFields.Invalid("art.frames");
            return new SpriteAnimation(owner, id, clip.Flag("loop"), frames);
        }
    }
}
