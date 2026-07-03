using System.Collections.Generic;
using UnityEngine;

namespace ScavLib.shader.visibility
{
    /// <summary>
    /// Renders a visibility fan as a mesh, so it can act as a light/vision mask fed from
    /// <see cref="LineOfSightBaker"/> output. Rebuilds a triangle fan from the viewpoint
    /// to each boundary point every time it is updated.
    /// </summary>
    /// <remarks>
    /// This owns only mesh construction — material and sorting are configured by the
    /// caller on the attached renderer — keeping it a pure rendering primitive rather
    /// than a game-specific effect.
    /// </remarks>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class VisibilityMaskRenderer : MonoBehaviour
    {
        private Mesh _mesh;
        private readonly List<Vector3> _vertices = new List<Vector3>();
        private readonly List<int> _triangles = new List<int>();

        private void Awake()
        {
            _mesh = new Mesh { name = "ScavLibVisibilityMask" };
            _mesh.MarkDynamic();
            GetComponent<MeshFilter>().mesh = _mesh;
        }

        /// <summary>Clears the mask so nothing is drawn until the next update.</summary>
        public void Clear()
        {
            if (_mesh != null)
                _mesh.Clear();
        }

        /// <summary>
        /// Rebuilds the mask as a triangle fan centered on <paramref name="origin"/>,
        /// with the supplied boundary points forming its outer edge.
        /// </summary>
        /// <param name="origin">Fan center, in the same space as the boundary points.</param>
        /// <param name="boundary">Ordered boundary points from a line-of-sight bake.</param>
        public void UpdateMask(Vector2 origin, IReadOnlyList<Vector2> boundary)
        {
            if (_mesh == null || boundary == null || boundary.Count < 3)
                return;

            _mesh.Clear();
            _vertices.Clear();
            _triangles.Clear();

            // Vertex 0 is the center; boundary points follow, expressed relative to the
            // transform so the mesh can be positioned by moving the GameObject.
            Vector3 local = transform.position;
            _vertices.Add((Vector3)origin - local);
            for (int i = 0; i < boundary.Count; i++)
                _vertices.Add((Vector3)boundary[i] - local);

            // Fan triangles, wrapping the last boundary point back to the first.
            for (int i = 1; i <= boundary.Count; i++)
            {
                int next = i % boundary.Count + 1;
                _triangles.Add(0);
                _triangles.Add(i);
                _triangles.Add(next);
            }

            _mesh.SetVertices(_vertices);
            _mesh.SetTriangles(_triangles, 0);
            _mesh.RecalculateBounds();
        }
    }
}
