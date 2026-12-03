using System;
using Newtonsoft.Json.Linq;
using ScavLib.world;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace ScavLib.network
{
    internal sealed partial class RoomDefinition
    {
        private JObject CaptureTile()
        {
            if (!TileRuntime.TryGetDefinition(Id, out var tile)) return null;
            var data = new JObject
            {
                ["name"] = tile.Name, ["tint"] = RoomFields.WriteColor(tile.Tint), ["noVariation"] = tile.Info.noVariation,
                ["collider"] = (int)tile.Collider, ["fallback"] = tile.Fallback,
                ["health"] = tile.Health, ["metallic"] = tile.Info.metallic, ["slippery"] = tile.Info.slippery,
                ["toxicity"] = tile.Info.toxicity, ["sleep"] = (int)tile.Info.sleep,
                ["metadata"] = JObject.FromObject(tile.Data)
            };
            var typed = tile.CopyTypedMetadata();
            if (typed.HasValues) data["typedMetadata"] = typed;
            return data;
        }

        private Action InstallTile(RoomFields fields, Sprite sprite)
        {
            if (TileRuntime.TryGetDefinition(Id, out _)) return null;
            var sleep = (Body.SleepQuality)fields.Integer("sleep", 0, 100);
            if (!Enum.IsDefined(typeof(Body.SleepQuality), sleep)) throw RoomFields.Invalid("sleep");
            var builder = WorldTileBuilder.Create(Key, Owner)
                .Display(fields.Text("name", 200), sprite, fields.Color("tint"), fields.Flag("noVariation"))
                .Collision((Tile.ColliderType)fields.Integer("collider", 0, 2), fields.Integer("fallback", 0, TileRuntime.NativeTileCount - 1))
                .Durability(fields.Number("health", .001f), fields.Flag("metallic"))
                .Surface(fields.Flag("slippery"), fields.Number("toxicity"), sleep);
            var metadata = fields.Object("metadata");
            var typed = fields.Has("typedMetadata") ? fields.Object("typedMetadata") : new JObject();
            if (metadata.Count + typed.Count > 32) throw RoomFields.Invalid("metadata");
            foreach (var property in metadata.Properties())
            {
                if (!TileRuntime.ValidKey(property.Name) || property.Value.Type != JTokenType.String ||
                    ((string)property.Value).Length > 1000) throw RoomFields.Invalid("metadata");
                builder.WithData(property.Name, (string)property.Value);
            }
            foreach (var property in typed.Properties())
            {
                if (!TileRuntime.ValidKey(property.Name) || metadata.Property(property.Name) != null)
                    throw RoomFields.Invalid($"typedMetadata[{property.Name}]");
                builder.WithTypedData(property.Name, property.Value);
            }
            if (!builder.Register(out var definition)) throw new InvalidOperationException(builder.RegistrationResult.Error);
            return () => TileRuntime.RemoveRoomDefinition(definition);
        }

        private JObject CaptureBuilding()
        {
            if (!PlaceableRuntime.TryGetDefinition(Id, out var value)) return null;
            var data = new JObject
            {
                ["name"] = value.Name, ["surfaces"] = (int)value.Surfaces, ["health"] = value.MaxHealth,
                ["toggle"] = value.OnSprite != null,
                ["prompt"] = value.Interaction?.Prompt, ["reach"] = value.Interaction?.Reach
            };
            if (value.Collision is PlaceableCollision box)
                data["box"] = new JObject
                {
                    ["width"] = box.Size.x, ["height"] = box.Size.y, ["x"] = box.Offset.x, ["y"] = box.Offset.y,
                    ["trigger"] = box.IsTrigger
                };
            if (value.Building?.Rigidbody is BuildingRigidbody body)
                data["body"] = new JObject
                {
                    ["type"] = (int)body.Type, ["mass"] = body.Mass, ["gravity"] = body.GravityScale,
                    ["constraints"] = (int)body.Constraints
                };
            if (value.Building?.ImpactDamage == true) data["impactDamage"] = true;
            if (value.Building?.Heat is BuildingHeat heat)
                data["heat"] = new JObject
                {
                    ["radius"] = heat.Radius, ["rate"] = heat.DegreesPerSecond, ["temperature"] = heat.TargetTemperature,
                    ["whileOn"] = heat.OnlyWhileOn
                };
            return data;
        }

        private Action InstallBuilding(RoomFields fields, Sprite sprite, Sprite alternate)
        {
            if (PlaceableRuntime.TryGetDefinition(Id, out _)) return null;
            var builder = PlaceableObjectBuilder.Create(Key, Owner).Display(fields.Text("name", 200), sprite)
                .OnSurfaces((PlaceableSurface)fields.Integer("surfaces", 1, 15));
            if (fields.Has("box"))
            {
                var box = new RoomFields(fields.Object("box"));
                builder.WithCollision(new Vector2(box.Number("width", .001f, 100f), box.Number("height", .001f, 100f)),
                    new Vector2(box.Number("x", -100f, 100f), box.Number("y", -100f, 100f)), box.Flag("trigger"));
            }
            if (fields.Has("health")) builder.WithDurability(fields.Number("health", .001f));
            if (fields.Flag("toggle")) builder.AsToggle(alternate ? alternate : sprite);
            if (fields.Has("prompt"))
                builder.OnUse((_, __) => { }, fields.Text("prompt", 200), fields.Number("reach", .001f, 100f));
            if (fields.Has("body"))
            {
                var body = new RoomFields(fields.Object("body"));
                builder.WithRigidbody((RigidbodyType2D)body.Integer("type", 0, 2), body.Number("mass", .001f),
                    body.Number("gravity"), (RigidbodyConstraints2D)body.Integer("constraints", 0, 7));
            }
            if (fields.Has("impactDamage") && fields.Flag("impactDamage")) builder.WithImpactDamage();
            if (fields.Has("heat"))
            {
                var heat = new RoomFields(fields.Object("heat"));
                builder.WithHeat(heat.Number("radius", .001f, 100f), heat.Number("rate", .001f),
                    heat.Number("temperature"), heat.Flag("whileOn"));
            }
            if (!builder.Register(out var definition)) throw new InvalidOperationException(builder.RegistrationResult.Error);
            return () => PlaceableRuntime.RemoveRoomDefinition(definition);
        }

        private JObject CaptureLiquidTile()
        {
            if (!WorldLiquidRuntime.TryGetDefinition(Id, out var definition)) return null;
            var value = definition.Options;
            return new JObject
            {
                ["liquid"] = definition.LiquidId, ["fillLiquid"] = value.FillLiquidId, ["volume"] = value.Capacity,
                ["inexhaustible"] = value.Inexhaustible, ["name"] = value.Name ?? Id, ["description"] = value.Description ?? "",
                ["tint"] = value.Tint.HasValue ? RoomFields.WriteColor(value.Tint.Value) : null,
                ["buoyancy"] = value.Buoyancy, ["drag"] = value.Drag, ["wet"] = value.Wet, ["drink"] = value.Drink,
                ["fill"] = value.Fill, ["wetness"] = value.Wetness, ["temperature"] = value.Temperature,
                ["sickness"] = value.Sickness, ["dirt"] = value.Dirt,
                ["drinkAmount"] = value.DrinkAmount, ["fillAmount"] = value.FillAmount,
                ["consumeDrink"] = value.ConsumeDrink, ["consumeFill"] = value.ConsumeFill,
                ["pushBodies"] = value.PushBodies, ["disinfect"] = value.Disinfect,
                ["slip"] = value.Slip, ["balanceDrain"] = value.BalanceDrain, ["flows"] = value.Flows
            };
        }

        private Action InstallLiquidTile(RoomFields fields, Sprite sprite)
        {
            if (WorldLiquidRuntime.TryGetDefinition(Id, out _)) return null;
            var builder = WorldLiquidBuilder.Create(Key, Owner, fields.Id("liquid"))
                .Surface(fields.Text("name", 200), fields.Text("description", 1000, empty: true),
                    fields.Has("tint") ? fields.Color("tint") : (Color?)null, sprite)
                .Volume(fields.Number("volume", .001f, 100000f), fields.Flag("inexhaustible"))
                .WithFlow(fields.Has("flows") && fields.Flag("flows"))
                .Physics(fields.Number("buoyancy", 0f, 10f), fields.Number("drag", 0f, 1f), fields.Flag("wet"))
                .Interaction(fields.Flag("drink"), fields.Flag("fill"), fields.Id("fillLiquid", optional: true))
                .NativeConsumption(OptionalVolume("drinkAmount"), OptionalVolume("fillAmount"))
                .Depletion(!fields.Has("consumeDrink") || fields.Flag("consumeDrink"),
                    !fields.Has("consumeFill") || fields.Flag("consumeFill"))
                .PushBodies(!fields.Has("pushBodies") || fields.Flag("pushBodies"))
                .MedicalExposure(OptionalRate("disinfect"), OptionalRate("slip"), OptionalRate("balanceDrain"))
                .Exposure(fields.Number("wetness"), fields.Number("temperature"), fields.Number("sickness"), fields.Number("dirt"));
            if (!builder.Register(out var definition)) throw new InvalidOperationException(builder.RegistrationResult.Error);
            return () => WorldLiquidRuntime.RemoveRoomDefinition(definition);

            float OptionalVolume(string key) => fields.Has(key) ? fields.Number(key, float.Epsilon, 100000f) : 200f;
            float OptionalRate(string key) => fields.Has(key) ? fields.Number(key, 0f) : 0f;
        }
    }
}
