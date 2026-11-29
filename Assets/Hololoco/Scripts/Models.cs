// Loading a drop's 3D model (glTF/GLB): a ready-made object from the website, or
// the business's upload. Used by the AR reveal and the bag's preview.

using System.Threading.Tasks;
using GLTFast;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Hololoco
{
    public static class Models
    {
        /// <summary>The GLB for a drop as drop_to_json shows it (a nearby drop, or an item's snapshot).</summary>
        public static string UrlFor(JToken drop)
        {
            var asset = (string)drop.At("asset").At("model");
            var objectId = (string)drop.At("objectId") ?? "gift";
            return asset != null
                ? $"{Config.SupabaseUrl}/storage/v1/object/public/drop-assets/{asset}"
                : $"{Config.SiteUrl}/library/{objectId}.glb";
        }

        /// <summary>
        /// Loads a model under `parent`, centred, standing on its base, scaled so its
        /// widest side is `size` metres. Puts it on `layer`. Returns its height, or -1 if it failed.
        /// </summary>
        public static async Task<float> LoadInto(string url, Transform parent, float size, int layer)
        {
            var root = new GameObject("model") { layer = layer }.transform;
            var inner = new GameObject("geometry") { layer = layer }.transform;
            inner.SetParent(root, false);
            var import = new GltfImport();
            var ok = await import.Load(url) && await import.InstantiateMainSceneAsync(inner);
            if (parent == null)
            {
                Object.Destroy(root.gameObject);
                import.Dispose();
                return -1;
            }
            if (!ok)
            {
                Debug.LogWarning($"HOLOLOCO couldn't load {url}");
                Object.Destroy(root.gameObject);
                import.Dispose();
                return -1;
            }

            var bounds = new Bounds();
            var first = true;
            foreach (var r in root.GetComponentsInChildren<Renderer>())
            {
                r.gameObject.layer = layer;
                var b = BoundsOf(r);
                if (first) { bounds = b; first = false; }
                else bounds.Encapsulate(b);
            }
            var widest = Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z);
            var scale = size / Mathf.Max(widest, 0.001f);
            inner.localPosition = new Vector3(-bounds.center.x, -bounds.min.y, -bounds.center.z);
            root.localScale = Vector3.one * scale;
            root.SetParent(parent, false);
            Animate(root);
            // The import owns the meshes and textures: free them with the model.
            root.gameObject.AddComponent<ImportOwner>().Import = import;
            return bounds.size.y * scale;
        }

        /// <summary>
        /// A model with an animation (an upload that kept its FBX's or GLB's first one) plays it
        /// round and round. glTFast gives it a legacy Animation set to play once. Its skinned
        /// meshes are drawn even when their bounds from the first pose say they're out of view.
        /// </summary>
        static void Animate(Transform root)
        {
            foreach (var animation in root.GetComponentsInChildren<Animation>(true))
            {
                if (animation.clip == null) continue;
                animation.wrapMode = WrapMode.Loop;
                foreach (AnimationState state in animation) state.wrapMode = WrapMode.Loop;
                animation.cullingType = AnimationCullingType.AlwaysAnimate;
                animation.Play(animation.clip.name);
            }
            foreach (var skinned in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                skinned.updateWhenOffscreen = true;
        }

        /// <summary>
        /// Where a renderer's shape is in the world. A skinned mesh is measured as its skeleton
        /// poses it (its renderer's bounds aren't reliable before it's first drawn).
        /// </summary>
        static Bounds BoundsOf(Renderer r)
        {
            if (r is not SkinnedMeshRenderer skinned || skinned.sharedMesh == null) return r.bounds;
            var baked = new Mesh();
            skinned.BakeMesh(baked);
            var local = baked.bounds;
            Object.Destroy(baked);
            var toWorld = Matrix4x4.TRS(skinned.transform.position, skinned.transform.rotation, Vector3.one);
            var world = new Bounds(toWorld.MultiplyPoint3x4(local.center), Vector3.zero);
            for (var i = 0; i < 8; i++)
                world.Encapsulate(toWorld.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
            return world;
        }

        class ImportOwner : MonoBehaviour
        {
            public GltfImport Import;
            void OnDestroy() => Import?.Dispose();
        }
    }
}
