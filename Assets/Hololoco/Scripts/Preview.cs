// The bag's 3D preview: the selected item turning slowly on a turntable, rendered
// by its own camera far from everything else into a texture the bag screen shows.
// The bag's tiles get one too: each offer, object and collectible turning in its own
// small picture (see "the bag's tiles" below).

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using GLTFast;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Hololoco
{
    public class Preview : MonoBehaviour
    {
        public const int Layer = 9;
        public RenderTexture Texture { get; private set; }

        Camera cam;
        Transform stage;
        Transform current;
        string currentUrl;

        void Awake()
        {
            transform.position = new Vector3(0, -2000, 0);
            Texture = new RenderTexture(512, 512, 24) { antiAliasing = 2 };
            var camObject = new GameObject("preview camera");
            camObject.transform.SetParent(transform, false);
            // Looking down a little at the middle of the item, far enough back to see all of the
            // turntable and an item as tall as it is wide.
            camObject.transform.localPosition = new Vector3(0, 0.98f, -2.09f);
            camObject.transform.localRotation = Quaternion.Euler(18, 0, 0);
            cam = camObject.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.07f, 0.1f, 0.16f, 1f);
            cam.cullingMask = 1 << Layer;
            cam.targetTexture = Texture;
            cam.fieldOfView = 35;
            cam.farClipPlane = 10f;
            cam.enabled = false;
            stage = new GameObject("stage").transform;
            stage.SetParent(transform, false);
            SetUpTiles();

            // The turntable: a low, smooth disc, lighter on top, turning with the item.
            AddTurntable(stage);
        }

        static Mesh discMesh;
        static Material discLook;

        /// <summary>The turntable under an item: a low, smooth disc, lighter on top, turning with it.</summary>
        static void AddTurntable(Transform under)
        {
            if (discMesh == null)
            {
                discMesh = DiscMesh();
                discLook = new Material(Resources.Load<Material>("Materials/Building"));
                discLook.SetColor("_Color", new Color(0.1f, 0.13f, 0.2f, 1f));
                discLook.SetColor("_Top", new Color(0.18f, 0.24f, 0.34f, 1f));
            }
            var disc = new GameObject("turntable") { layer = Layer };
            disc.transform.SetParent(under, false);
            disc.AddComponent<MeshFilter>().sharedMesh = discMesh;
            disc.AddComponent<MeshRenderer>().sharedMaterial = discLook;
        }

        /// <summary>A disc 1.1 across and 0.04 high, its top at 0 (the item's feet): a top and a rim.</summary>
        static Mesh DiscMesh()
        {
            const int sides = 72;
            const float radius = 0.55f, height = 0.04f;
            var vertices = new List<Vector3> { Vector3.zero };
            var normals = new List<Vector3> { Vector3.up };
            var triangles = new List<int>();
            for (var i = 0; i <= sides; i++)
            {
                var a = i * Mathf.PI * 2f / sides;
                vertices.Add(new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius);
                normals.Add(Vector3.up);
            }
            for (var i = 1; i <= sides; i++) triangles.AddRange(new[] { 0, i + 1, i });
            var rim = vertices.Count;
            for (var i = 0; i <= sides; i++)
            {
                var a = i * Mathf.PI * 2f / sides;
                var outward = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                vertices.Add(outward * radius);
                normals.Add(outward);
                vertices.Add(outward * radius + Vector3.down * height);
                normals.Add(outward);
            }
            for (var i = 0; i < sides; i++)
            {
                var k = rim + i * 2;
                triangles.AddRange(new[] { k, k + 2, k + 1, k + 1, k + 2, k + 3 });
            }
            var mesh = new Mesh { name = "turntable" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// Gives the picture the shape of the box it shows in (true when it changed, and the
        /// box needs the new texture), so the turntable fills the box without bands.
        /// </summary>
        public bool Fit(float width, float height)
        {
            if (width < 1f || height < 1f) return false;
            const int h = 640;
            var w = Mathf.Clamp(Mathf.RoundToInt(h * width / height), 256, 2048);
            if (Texture != null && Texture.width == w && Texture.height == h) return false;
            var old = Texture;
            Texture = new RenderTexture(w, h, 24) { antiAliasing = 2 };
            cam.targetTexture = Texture;
            cam.ResetAspect();
            if (old != null)
            {
                old.Release();
                Destroy(old);
            }
            return true;
        }

        public void SetVisible(bool visible) => cam.enabled = visible;

        public async void Show(JToken drop)
        {
            var url = Models.UrlFor(drop);
            if (url == currentUrl) return;
            currentUrl = url;
            if (current != null) Destroy(current.gameObject);
            var holder = new GameObject("item") { layer = Layer }.transform;
            holder.SetParent(stage, false);
            current = holder;
            await Models.LoadInto(url, holder, 0.8f, Layer);
        }

        void Update()
        {
            if (cam.enabled) stage.Rotate(Vector3.up, 35f * Time.deltaTime, Space.Self);
        }

        void OnDestroy()
        {
            if (Texture != null) Texture.Release();
            foreach (var tile in tiles.Values) tile.Texture?.Release();
        }

        // ------------------------------------------------------------------ the bag's tiles

        // Each offer, object and collectible in the bag turns on its own little turntable, drawn
        // by one more camera into a small picture per tile. The words and the taps come first:
        // a tile shows its icon until its model is in, the models load one at a time once the
        // bag has drawn, a few milliseconds a frame, and only pictures on screen are drawn, a
        // few a frame.

        class Tile
        {
            public string Url;
            public int Slot;
            public Transform Stage;
            public RenderTexture Texture;
            public bool Loading, Ready, Failed, Gone;
            /// <summary>The tile's picture box, while it's on a page.</summary>
            public VisualElement Box;
            public Action<RenderTexture> OnReady;
        }

        /// <summary>The scrolling page the tiles sit in: only tiles inside it are drawn.</summary>
        public VisualElement TileViewport;

        const int TileSize = 256, TilesPerFrame = 4;
        readonly Dictionary<string, Tile> tiles = new();
        readonly List<Tile> drawing = new();
        Transform tileRoot;
        Camera tileCam;
        TimeBudgetPerFrameDeferAgent tileAgent;
        int nextSlot, tileTurn;
        bool loadingTiles;

        void SetUpTiles()
        {
            tileRoot = new GameObject("tiles").transform;
            tileRoot.SetParent(transform, false);
            tileRoot.localPosition = new Vector3(0, -1000, 0);
            var camObject = new GameObject("tile camera");
            camObject.transform.SetParent(transform, false);
            camObject.transform.localRotation = Quaternion.Euler(18, 0, 0);
            tileCam = camObject.AddComponent<Camera>();
            tileCam.clearFlags = CameraClearFlags.SolidColor;
            tileCam.backgroundColor = new Color(0, 0, 0, 0); // see-through: the tile's colour shows around it
            tileCam.cullingMask = 1 << Layer;
            tileCam.fieldOfView = 35;
            tileCam.nearClipPlane = 0.1f;
            tileCam.farClipPlane = 6f; // the next tile's stage is 10 m along
            tileCam.enabled = false;
            // A few milliseconds of each frame for loading a tile's model, so scrolling and taps stay smooth.
            tileAgent = gameObject.AddComponent<TimeBudgetPerFrameDeferAgent>();
            tileAgent.SetFrameBudget(0.12f);
        }

        /// <summary>
        /// An item's turning picture for a bag tile. `ready` gets it as soon as its model is in
        /// (at once if it already is); until then the tile keeps its icon.
        /// </summary>
        public void TileFor(string key, JToken drop, VisualElement box, Action<RenderTexture> ready)
        {
            if (!tiles.TryGetValue(key, out var tile))
            {
                tile = new Tile { Url = Models.UrlFor(drop), Slot = nextSlot++ };
                tiles[key] = tile;
            }
            tile.Box = box;
            tile.OnReady = ready;
            if (tile.Ready)
            {
                RenderTile(tile);
                ready(tile.Texture);
            }
            else if (!tile.Failed) LoadTiles();
        }

        /// <summary>Lets go of the tiles of items no longer in the bag.</summary>
        public void KeepTiles(ICollection<string> keys)
        {
            var gone = new List<string>();
            foreach (var pair in tiles)
                if (!keys.Contains(pair.Key)) gone.Add(pair.Key);
            foreach (var key in gone)
            {
                var tile = tiles[key];
                tiles.Remove(key);
                tile.Gone = true;
                if (tile.Stage != null) Destroy(tile.Stage.gameObject);
                if (tile.Texture != null)
                {
                    tile.Texture.Release();
                    Destroy(tile.Texture);
                }
            }
        }

        /// <summary>Loads the tiles' models one at a time: on-screen tiles first, then the rest of the page's.</summary>
        async void LoadTiles()
        {
            if (loadingTiles) return;
            loadingTiles = true;
            try
            {
                // The bag draws and takes its first taps before any model.
                var start = Time.realtimeSinceStartup + 0.3f;
                while (Time.realtimeSinceStartup < start) await Task.Yield();
                while (true)
                {
                    Tile next = null;
                    foreach (var tile in tiles.Values)
                    {
                        if (tile.Ready || tile.Failed || tile.Loading || !OnPage(tile.Box)) continue;
                        if (OnScreen(tile.Box))
                        {
                            next = tile;
                            break;
                        }
                        next ??= tile;
                    }
                    if (next == null) break;
                    await LoadTile(next);
                }
            }
            finally
            {
                loadingTiles = false;
            }
        }

        async Task LoadTile(Tile tile)
        {
            tile.Loading = true;
            var stage = new GameObject("tile") { layer = Layer }.transform;
            stage.SetParent(tileRoot, false);
            stage.localPosition = new Vector3(tile.Slot * 10f, 0, 0);
            AddTurntable(stage);
            var holder = new GameObject("item") { layer = Layer }.transform;
            holder.SetParent(stage, false);
            var height = await Models.LoadInto(tile.Url, holder, 0.8f, Layer, tileAgent);
            tile.Loading = false;
            if (tile.Gone || stage == null)
            {
                if (stage != null) Destroy(stage.gameObject);
                return;
            }
            if (height < 0)
            {
                tile.Failed = true; // it keeps its icon
                Destroy(stage.gameObject);
                return;
            }
            tile.Stage = stage;
            tile.Texture = new RenderTexture(TileSize, TileSize, 16) { antiAliasing = 2 };
            tile.Ready = true;
            RenderTile(tile);
            tile.OnReady?.Invoke(tile.Texture);
        }

        /// <summary>Draws a few of the on-screen tiles each frame, taking turns.</summary>
        void LateUpdate()
        {
            // The open item's sheet covers the bag.
            if (tiles.Count == 0 || cam.enabled) return;
            drawing.Clear();
            foreach (var tile in tiles.Values)
                if (tile.Ready && OnScreen(tile.Box)) drawing.Add(tile);
            if (drawing.Count == 0) return;
            var count = Mathf.Min(drawing.Count, TilesPerFrame);
            for (var i = 0; i < count; i++) RenderTile(drawing[(tileTurn + i) % drawing.Count]);
            tileTurn = (tileTurn + count) % drawing.Count;
        }

        void RenderTile(Tile tile)
        {
            tile.Stage.localRotation = Quaternion.Euler(0, Time.time * 35f, 0);
            tileCam.transform.position = tile.Stage.position + new Vector3(0, 0.98f, -2.09f);
            tileCam.targetTexture = tile.Texture;
            tileCam.Render();
        }

        /// <summary>On the page that's open (shown, though maybe scrolled away).</summary>
        static bool OnPage(VisualElement box)
        {
            if (box?.panel == null) return false;
            for (var e = box; e != null; e = e.parent)
                if (e.resolvedStyle.display == DisplayStyle.None) return false;
            return true;
        }

        /// <summary>On the page and inside its scrolling view.</summary>
        bool OnScreen(VisualElement box) =>
            OnPage(box) && (TileViewport == null || box.worldBound.Overlaps(TileViewport.worldBound));
    }
}
