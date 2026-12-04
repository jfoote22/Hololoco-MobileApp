// Loading a drop's 3D model (glTF/GLB): a ready-made object from the website, or
// the business's upload. Used by the AR reveal, the bag's preview and its tiles.
// Each file is kept on the phone for a few days (and in memory while the app runs),
// so a model seen once comes back at once. Copies of one model on screen share its
// meshes and textures, which are freed when the last copy goes.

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
            var (import, shared) = await Acquire(url, deferAgent);
            if (import == null) return -1;
            if (parent == null)
            {
                Release(shared);
                return -1;
            }
            var root = new GameObject("model") { layer = layer }.transform;
            var inner = new GameObject("geometry") { layer = layer }.transform;
            inner.SetParent(root, false);
            // The copy holds its share of the import from here, and gives it back when it goes.
            root.gameObject.AddComponent<ImportOwner>().Shared = shared;
            var ok = await import.InstantiateMainSceneAsync(inner);
            if (!ok) Debug.LogWarning($"HOLOLOCO couldn't show {url}");
            if (!ok || parent == null)
            {
                Object.Destroy(root.gameObject);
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
            return bounds.size.y * scale;
        }

        /// <summary>A file's import (its meshes, materials and textures) and how many copies on screen use it.</summary>
        class Shared
        {
            public string Url;
            public Task<GltfImport> Loading;
            public int Holders;
        }

        static readonly Dictionary<string, Shared> imports = new();

        /// <summary>
        /// The file's import, loading it if no copy on screen has it: a bag of ten pizzas holds
        /// one set of textures, not ten. Null if it couldn't be loaded. Give it back with Release.
        /// </summary>
        static async Task<(GltfImport, Shared)> Acquire(string url, IDeferAgent deferAgent)
        {
            if (!imports.TryGetValue(url, out var shared))
                imports[url] = shared = new Shared { Url = url, Loading = LoadImport(url, deferAgent) };
            shared.Holders++;
            var import = await shared.Loading;
            if (import == null) Release(shared);
            return (import, shared);
        }

        /// <summary>One copy is done with the import; the last one frees it.</summary>
        static void Release(Shared shared)
        {
            if (--shared.Holders > 0) return;
            if (imports.TryGetValue(shared.Url, out var now) && now == shared) imports.Remove(shared.Url);
            if (shared.Loading.IsCompletedSuccessfully) shared.Loading.Result?.Dispose();
        }

        static async Task<GltfImport> LoadImport(string url, IDeferAgent deferAgent)
        {
            var bytes = await Fetch(url);
            if (bytes == null) return null;
            var import = new GltfImport(deferAgent: deferAgent);
            if (await import.Load(bytes, new Uri(url))) return import;
            Debug.LogWarning($"HOLOLOCO couldn't load {url}");
            import.Dispose();
            Forget(url); // a bad copy: download it again next time
            return null;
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

        /// <summary>On a copy of a model: gives its share of the import back when the copy goes.</summary>
        class ImportOwner : MonoBehaviour
        {
            public Shared Shared;

            void OnDestroy()
            {
                if (Shared != null) Release(Shared);
                Shared = null;
            }
        }
    }
}
