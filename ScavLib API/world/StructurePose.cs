using System.Collections.Generic;
using UnityEngine;

namespace ScavLib.world
{
    /// <summary>Offsets an entity by a fraction of a cell and applies a local rotation, scale and flips.</summary>
    public readonly struct StructurePose
    {
        private readonly float? _scale;

        public StructurePose(Vector2 offset, float rotation = 0f, float scale = 1f, bool flipX = false, bool flipY = false)
        {
            Offset = offset;
            Rotation = rotation;
            _scale = scale;
            FlipX = flipX;
            FlipY = flipY;
        }

        /// <summary>The offset in structure axes, measured from the cell center or the normal mount position.</summary>
        public Vector2 Offset { get; }
        /// <summary>Counterclockwise degrees, relative to the default orientation of the item or mounting face.</summary>
        public float Rotation { get; }
        public float Scale => _scale ?? 1f;
        public bool FlipX { get; }
        public bool FlipY { get; }
        internal bool Specified => _scale.HasValue;

        internal static bool ValidOffset(float value) => value >= -.5f && value <= .5f;
        internal static bool ValidRotation(float value) => value >= -360f && value <= 360f;
        internal static bool ValidScale(float value) => value >= .01f && value <= 10f;

        internal IEnumerable<(string Code, string Path, string Message)> Validate(string path)
        {
            if (!ValidOffset(Offset.x) || !ValidOffset(Offset.y))
                yield return ("InvalidPose", path + ".offset", "Use offsets between -0.5 and 0.5 cells.");
            if (!ValidRotation(Rotation))
                yield return ("InvalidPose", path + ".rotation", "Use a rotation between -360 and 360 degrees.");
            if (!ValidScale(Scale))
                yield return ("InvalidPose", path + ".scale", "Use a scale between 0.01 and 10.");
        }

        internal MountPlacement Transform(StructureRotation rotation, bool mirror, bool mount)
        {
            float x = mirror ? -Offset.x : Offset.x;
            float y = Offset.y;
            float turns = 0f;
            switch (rotation)
            {
                case StructureRotation.Clockwise90: (x, y) = (y, -x); turns = -90f; break;
                case StructureRotation.HalfTurn: (x, y) = (-x, -y); turns = 180f; break;
                case StructureRotation.CounterClockwise90: (x, y) = (-y, x); turns = 90f; break;
            }
            return new MountPlacement
            {
                X = x, Y = y, Angle = (mirror ? -Rotation : Rotation) + (mount ? 0f : turns),
                ScaleX = (FlipX ^ mirror) ? -Scale : Scale, ScaleY = FlipY ? -Scale : Scale
            };
        }
    }

    internal sealed class MountPlacement
    {
        public float X, Y, Angle, ScaleX, ScaleY;
        public bool FreeStanding;
        internal bool IsValid => StructurePose.ValidOffset(X) && StructurePose.ValidOffset(Y) &&
            StructurePose.ValidRotation(Angle) && StructurePose.ValidScale(Mathf.Abs(ScaleX)) &&
            StructurePose.ValidScale(Mathf.Abs(ScaleY));
    }
}
