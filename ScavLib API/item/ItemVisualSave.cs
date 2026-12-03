using System;
using System.IO;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using ScavLib.save;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ScavLib.item
{
    internal static class ItemVisualSave
    {
        private static readonly System.Reflection.FieldInfo ParametricRadius =
            AccessTools.Field(typeof(Light2D), "m_ShapeLightParametricRadius");
        private static readonly System.Reflection.FieldInfo ParametricSides =
            AccessTools.Field(typeof(Light2D), "m_ShapeLightParametricSides");
        private static readonly System.Reflection.FieldInfo ParametricAngle =
            AccessTools.Field(typeof(Light2D), "m_ShapeLightParametricAngleOffset");
        internal static void Initialize() => ModSave.Register("com.kanisuko.scavlib", "item-visuals", ModSaveScope.Item, 1,
            context => Capture(context.Item), (context, version, data) => { if (version == 1) Restore(context.Item, (JObject)data); });

        private static JObject Capture(Item item)
        {
            if (!item.TryGetComponent<ItemVisualOverrides>(out var visuals)) return null;
            var data = new JObject();
            if (visuals.Icon) data["icon"] = CaptureSprite(visuals.Icon);
            var lights = new JObject();
            foreach (var entry in visuals.Lights)
            {
                var node = entry.Value.Node;
                if (!node || !node.TryGetComponent<Light2D>(out var light)) continue;
                var color = light.color;
                lights[entry.Key] = new JObject
                {
                    ["type"] = (int)light.lightType, ["position"] = Vector(node.transform.localPosition),
                    ["rotation"] = Vector(node.transform.localEulerAngles), ["scale"] = Vector(node.transform.localScale),
                    ["visibleInContainer"] = entry.Value.VisibleInContainer, ["enabled"] = light.enabled,
                    ["color"] = new JArray(color.r, color.g, color.b, color.a),
                    ["intensity"] = light.intensity, ["falloff"] = light.falloffIntensity,
                    ["innerRadius"] = light.pointLightInnerRadius, ["outerRadius"] = light.pointLightOuterRadius,
                    ["innerAngle"] = light.pointLightInnerAngle, ["outerAngle"] = light.pointLightOuterAngle,
                    ["shapeFalloff"] = light.shapeLightFalloffSize, ["radius"] = light.shapeLightParametricRadius,
                    ["sides"] = light.shapeLightParametricSides, ["angle"] = light.shapeLightParametricAngleOffset,
                    ["shape"] = light.lightType == Light2D.LightType.Freeform ? new JArray(light.shapePath.Select(Vector)) : null,
                    ["cookie"] = light.lightCookieSprite ? CaptureSprite(light.lightCookieSprite) : null,
                    ["blend"] = light.blendStyleIndex, ["order"] = light.lightOrder, ["overlap"] = (int)light.overlapOperation,
                    ["shadows"] = light.shadowsEnabled, ["shadowIntensity"] = light.shadowIntensity,
                    ["volume"] = light.volumeIntensity, ["useVolume"] = light.volumeIntensityEnabled,
                    ["volumeShadows"] = light.volumetricShadowsEnabled, ["volumeShadowIntensity"] = light.shadowVolumeIntensity,
                    ["layers"] = ItemVisuals.LightLayers?.GetValue(light) is int[] layers ? new JArray(layers) : null
                };
            }
            if (lights.HasValues) data["lights"] = lights;
            return data.HasValues ? data : null;
        }

        private static void Restore(Item item, JObject data)
        {
            if (data["icon"] is JObject icon)
            {
                var sprite = RestoreSprite(icon);
                ItemVisuals.Get(item).SetIcon(sprite, sprite.texture);
            }
            if (data["lights"] is JObject lights)
                foreach (var entry in lights.Properties())
                    RestoreLight(item, entry.Name, (JObject)entry.Value);
        }

        private static Sprite RestoreSprite(JObject data)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            try
            {
                if (!texture.LoadImage(Convert.FromBase64String(data.Value<string>("png"))))
                    throw new InvalidDataException("Invalid saved item sprite PNG.");
                return Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
                    ReadVector(data["pivot"]), data.Value<float>("ppu"));
            }
            catch
            {
                Object.Destroy(texture);
                throw;
            }
        }

        private static JObject CaptureSprite(Sprite sprite)
        {
            var size = sprite.rect.size;
            return new JObject
            {
                ["png"] = Convert.ToBase64String(AssetCache.EncodeSpritePng(sprite)), ["ppu"] = sprite.pixelsPerUnit,
                ["pivot"] = Vector(sprite.pivot / size)
            };
        }

        private static void RestoreLight(Item item, string id, JObject data)
        {
            ItemVisuals.SetLight(item, id, light =>
            {
                light.transform.localPosition = ReadVector(data["position"]);
                light.transform.localEulerAngles = ReadVector(data["rotation"]);
                light.transform.localScale = ReadVector(data["scale"]);
                light.lightType = (Light2D.LightType)data.Value<int>("type");
                var color = data["color"];
                light.color = new Color((float)color[0], (float)color[1], (float)color[2], (float)color[3]);
                light.intensity = data.Value<float>("intensity");
                light.falloffIntensity = data.Value<float>("falloff");
                light.pointLightInnerRadius = data.Value<float>("innerRadius");
                light.pointLightOuterRadius = data.Value<float>("outerRadius");
                light.pointLightInnerAngle = data.Value<float>("innerAngle");
                light.pointLightOuterAngle = data.Value<float>("outerAngle");
                light.shapeLightFalloffSize = data.Value<float>("shapeFalloff");
                ParametricRadius?.SetValue(light, data.Value<float>("radius"));
                ParametricSides?.SetValue(light, data.Value<int>("sides"));
                ParametricAngle?.SetValue(light, data.Value<float>("angle"));
                if (data["shape"] is JArray shape) light.SetShapePath(shape.Select(ReadVector).ToArray());
                light.blendStyleIndex = data.Value<int>("blend");
                light.lightOrder = data.Value<int>("order");
                light.overlapOperation = (Light2D.OverlapOperation)data.Value<int>("overlap");
                light.shadowsEnabled = data.Value<bool>("shadows");
                light.shadowIntensity = data.Value<float>("shadowIntensity");
                light.volumeIntensity = data.Value<float>("volume");
                light.volumeIntensityEnabled = data.Value<bool>("useVolume");
                light.volumetricShadowsEnabled = data.Value<bool>("volumeShadows");
                light.shadowVolumeIntensity = data.Value<float>("volumeShadowIntensity");
                if (data["layers"] is JArray layers)
                    ItemVisuals.LightLayers?.SetValue(light, layers.ToObject<int[]>());
                if (data["cookie"] is JObject cookie)
                {
                    var resource = light.gameObject.AddComponent<SavedLightSprite>();
                    light.lightCookieSprite = resource.Sprite = RestoreSprite(cookie);
                }
                light.enabled = data.Value<bool>("enabled");
            }, visibleInContainer: data.Value<bool>("visibleInContainer"));
        }

        private static JArray Vector(Vector3 value) => new JArray(value.x, value.y, value.z);
        private static Vector3 ReadVector(JToken data) => new Vector3((float)data[0], (float)data[1], (float)data[2]);

        private sealed class SavedLightSprite : MonoBehaviour
        {
            internal Sprite Sprite;

            private void OnDestroy()
            {
                if (!Sprite) return;
                Destroy(Sprite.texture);
                Destroy(Sprite);
            }
        }
    }
}
