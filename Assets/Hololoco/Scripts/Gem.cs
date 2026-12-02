// A drop's gem: a hexagonal crystal in its rarity colour that turns and bobs,
// and breaks apart along the old Coupemon rarity pattern when collected or left.

using System.Collections;
using UnityEngine;

namespace Hololoco
{
    public class Gem : MonoBehaviour
    {
        public float Spin = 45f;
        public float Bob = 0.06f;
        [Tooltip("The crystal itself, which turns and bobs. Its renderer's material is tinted per drop.")]
        public Transform Body;

        Material material;
        float phase;

        static Mesh mesh;

        /// <summary>Colour for a rarity, or for a drop that isn't an offer, in the current skin.</summary>
        public static Color ColourFor(DropInfo drop) => drop.Type switch
        {
            "offer" => Skin.Current.RarityColour(drop.Rarity),
            _ when drop.Collectible != null => Skin.Current.RarityColour(drop.Collectible.Rarity),
            "message" => Skin.Current.Message,
            _ => Skin.Current.Object,
        };

        public void SetColour(Color colour)
        {
            if (material != null) material.SetColor("_Color", colour);
        }

        static string PatternFor(DropInfo drop) => drop.Rarity switch
        {
            "rare" or "ultra_rare" or "legendary" => "Art/dissolve_rare",
            "uncommon" => "Art/dissolve_uncommon",
            _ => "Art/dissolve_common",
        };

        /// <summary>Makes a gem for a drop, `height` metres tall, on the given layer.</summary>
        public static Gem Create(DropInfo drop, Transform parent, float height, int layer)
        {
            var go = new GameObject("gem " + drop.Id) { layer = layer };
            go.transform.SetParent(parent, false);
            var gem = go.AddComponent<Gem>();
            var bodyObject = new GameObject("body") { layer = layer };
            bodyObject.transform.SetParent(go.transform, false);
            bodyObject.transform.localScale = Vector3.one * height;
            bodyObject.AddComponent<MeshFilter>().sharedMesh = CrystalMesh();
            var renderer = bodyObject.AddComponent<MeshRenderer>();
            gem.material = new Material(Resources.Load<Material>("Materials/Gem"));
            renderer.sharedMaterial = gem.material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            var collider = go.AddComponent<SphereCollider>();
            collider.radius = height * 0.6f;
            collider.center = new Vector3(0, height * 0.5f, 0);
            gem.Body = bodyObject.transform;
            gem.Setup(drop);
            return gem;
        }

        /// <summary>Tints the gem for a drop and gives it that rarity's break pattern. Works on a Gem.prefab copy too.</summary>
        public void Setup(DropInfo drop)
        {
            if (material == null && Body != null && Body.TryGetComponent<Renderer>(out var renderer)) material = renderer.material;
            if (material == null) return;
            material.SetColor("_Color", ColourFor(drop));
            material.SetTexture("_DissolveTex", Resources.Load<Texture2D>(PatternFor(drop)));
            material.SetFloat("_Dissolve", 0);
        }

        void Awake() => phase = Random.value * 10f;

        void Update()
        {
            if (Body == null) return;
            Body.Rotate(Vector3.up, Spin * Time.deltaTime, Space.Self);
            Body.localPosition = new Vector3(0, Mathf.Sin(Time.time * 2f + phase) * Bob * Body.localScale.y, 0);
        }

        /// <summary>Breaks the gem apart over `seconds`, then (if asked) removes it.</summary>
        public IEnumerator Dissolve(float seconds, bool destroy)
        {
            if (material == null)
            {
                if (destroy) Destroy(gameObject);
                yield break;
            }
            for (var t = 0f; t < seconds; t += Time.deltaTime)
            {
                material.SetFloat("_Dissolve", t / seconds);
                Spin = 45f + 400f * (t / seconds);
                yield return null;
                // Removed part-way (the encounter was closed): stop quietly.
                if (this == null || material == null) yield break;
            }
            material.SetFloat("_Dissolve", 1f);
            if (destroy) Destroy(gameObject);
        }

        void OnDestroy()
        {
            if (material != null) Destroy(material);
        }

        /// <summary>A hexagonal bipyramid, 1 unit tall, standing on its point, with UVs that wrap around it.</summary>
        public static Mesh CrystalMesh()
        {
            if (mesh != null) return mesh;
            const int sides = 6;
            const float waist = 0.62f, radius = 0.42f;
            var vertices = new System.Collections.Generic.List<Vector3>();
            var uvs = new System.Collections.Generic.List<Vector2>();
            var triangles = new System.Collections.Generic.List<int>();
            var bottom = new Vector3(0, 0, 0);
            var top = new Vector3(0, 1, 0);
            for (var i = 0; i < sides; i++)
            {
                float a0 = i * Mathf.PI * 2 / sides, a1 = (i + 1) * Mathf.PI * 2 / sides;
                var p0 = new Vector3(Mathf.Cos(a0) * radius, waist, Mathf.Sin(a0) * radius);
                var p1 = new Vector3(Mathf.Cos(a1) * radius, waist, Mathf.Sin(a1) * radius);
                float u0 = (float)i / sides, u1 = (float)(i + 1) / sides;
                // Upper face (flat shaded: own vertices).
                var v = vertices.Count;
                vertices.AddRange(new[] { p0, top, p1 });
                uvs.AddRange(new[] { new Vector2(u0, waist), new Vector2((u0 + u1) / 2, 1), new Vector2(u1, waist) });
                triangles.AddRange(new[] { v, v + 1, v + 2 });
                // Lower face.
                v = vertices.Count;
                vertices.AddRange(new[] { p1, bottom, p0 });
                uvs.AddRange(new[] { new Vector2(u1, waist), new Vector2((u0 + u1) / 2, 0), new Vector2(u0, waist) });
                triangles.AddRange(new[] { v, v + 1, v + 2 });
            }
            mesh = new Mesh { name = "Gem" };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
