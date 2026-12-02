// Loading a drop's 3D model (glTF/GLB): a ready-made object from the website, or
// the business's upload. Used by the AR reveal, the bag's preview and its tiles.
// Each file is kept on the phone for a few days (and in memory while the app runs),
// so a model seen once comes back at once.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using GLTFast;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;
using Object = UnityEngine.Object;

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
        /// With a `deferAgent` the work is spread over frames (the bag's tiles), else it goes
        /// as fast as it can.
        /// </summary>
        public static async Task<float> LoadInto(string url, Transform parent, float size, int layer, IDeferAgent deferAgent = null)
        {
            var bytes = await Fetch(url);
            if (bytes == null || parent == null) return -1;
            var root = new GameObject("model") { layer = layer }.transform;
            var inner = new GameObject("geometry") { layer = layer }.transform;
            inner.SetParent(root, false);
            var import = new GltfImport(deferAgent: deferAgent);
            var ok = await import.Load(bytes, new Uri(url)) && await import.InstantiateMainSceneAsync(inner);
            if (!ok) Forget(url); // a bad copy: download it again next time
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

        static readonly Dictionary<string, byte[]> kept = new();
        static long keptBytes;
        /// <summary>How much of the files to keep in memory while the app runs.</summary>
        const long KeepInMemory = 24L << 20;
        /// <summary>How long a file on the phone is used before it's downloaded again.</summary>
        static readonly TimeSpan KeepOnPhone = TimeSpan.FromDays(3);

        /// <summary>A model's file: from memory, from the phone, or downloaded (and kept).</summary>
        static async Task<byte[]> Fetch(string url)
        {
            if (kept.TryGetValue(url, out var bytes)) return bytes;
            var path = PathFor(url);
            try
            {
                if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < KeepOnPhone)
                    bytes = await Task.Run(() => File.ReadAllBytes(path));
            }
            catch (Exception)
            {
                bytes = null; // read it from the web instead
            }
            if (bytes == null)
            {
                using var request = UnityWebRequest.Get(url);
                var op = request.SendWebRequest();
                while (!op.isDone) await Task.Yield();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogWarning($"HOLOLOCO couldn't download {url}: {request.error}");
                    return null;
                }
                bytes = request.downloadHandler.data;
                var save = bytes;
                _ = Task.Run(() =>
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        File.WriteAllBytes(path, save);
                    }
                    catch (Exception)
                    {
                        // No room: it's downloaded again next time.
                    }
                });
            }
            if (!kept.ContainsKey(url) && keptBytes + bytes.Length <= KeepInMemory)
            {
                kept[url] = bytes;
                keptBytes += bytes.Length;
            }
            return bytes;
        }

        static void Forget(string url)
        {
            if (kept.Remove(url, out var bytes)) keptBytes -= bytes.Length;
            try
            {
                File.Delete(PathFor(url));
            }
            catch (Exception)
            {
                // Nothing kept.
            }
        }

        static string PathFor(string url)
        {
            using var sha = SHA1.Create();
            var hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(url))).Replace("-", "");
            return Path.Combine(Application.temporaryCachePath, "models", hash + ".glb");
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
