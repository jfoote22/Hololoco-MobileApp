// The home screen's map: a tilted Mapbox map of the streets around the player,
// coloured by the skin, with 3D buildings, the player's avatar and a pulsing ring.
// Drops are shown by the app as pins over the map (ScreenOf says where). One finger
// slides the map; two fingers twist to turn it, move up and down together to tilt it,
// and pinch to zoom. Quick flicks on the top of the
// app's card are passed to the app (Swiped, SwipedUp), which goes to the next pin and has
// the camera glide to it (LookAt). Everything here is on the map layer, seen only by the
// map camera.
//
// Coordinates: metres east (x) and north (z) of an origin near the player, from
// Web Mercator scaled by cos(latitude), which is accurate over a few kilometres.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace Hololoco
{
    public class MapView : MonoBehaviour
    {
        public const int Layer = 8;
        /// <summary>
        /// The tiles' zoom level: 16 up close, coarser as the camera pulls back (SetZoomForDistance), so
        /// the same 9 x 9 tiles cover more ground and the fog, worked out from the tile size, moves out with them.
        /// </summary>
        int Zoom = 16;
        const double EarthRadius = 6378137.0;
        /// <summary>Mapbox's classic look for light skins; the dark navigation map for dark ones.</summary>
        const string LightStyle = "mapbox/streets-v12", DarkStyle = "mapbox/navigation-night-v1";
        public bool GameMap { get; private set; }
        Color ringColour = new(0f, 0.47f, 0.54f);
        Gem avatarGem;
        string Style => Config.MapStyle(GameMap, ShowBusinessNames, ShowStreetNames) ?? (GameMap ? DarkStyle : LightStyle);

        /// <summary>Business and street names on the map (switches in Me); off, a label-free style.</summary>
        public bool ShowBusinessNames { get; private set; } = true;
        public bool ShowStreetNames { get; private set; } = true;

        public void SetNames(bool businessNames, bool streetNames)
        {
            if (businessNames == ShowBusinessNames && streetNames == ShowStreetNames) return;
            ShowBusinessNames = businessNames;
            ShowStreetNames = streetNames;
            ReloadGround();
        }

        public Camera Camera;
        public bool ShowBuildings = true;
        /// <summary>Set by the app: whether a screen point is over its interface.</summary>
        public Func<Vector2, bool> IsOverUi = _ => false;
        /// <summary>
        /// Set by the app: a quick flick sideways on its interface where SwipesOverUi says one
        /// can start, -1 to the left and 1 to the right. It says whether it did something with it.
        /// </summary>
        public Func<int, bool> Swiped = _ => false;
        /// <summary>Set by the app: whether a flick can start here on its interface (the top of a pin's card). Never on the map.</summary>
        public Func<Vector2, bool> SwipesOverUi = _ => false;
        /// <summary>
        /// Set by the app: a quick flick up that started where SwipesOverUi says one can, with
        /// where it started. Says whether it did something.
        /// </summary>
        public Func<Vector2, bool> SwipedUp = _ => false;
        /// <summary>Where on screen a spot the camera glides to ends up, from 0 at the bottom to 1 at the top.</summary>
        public float LookHeight = 0.5f;
        /// <summary>Where on screen the player sits while the map follows them (0 bottom, 1 top): higher when a sheet covers the bottom.</summary>
        public float FollowHeight = 0.5f;

        // Camera
        public float Distance = 320f;
        /// <summary>How far the player can see drops, in metres. The pulse shows it.</summary>
        public float SightRadius = 300f;
        /// <summary>The pulsing ring out to SightRadius. Lyte shows every pin, so it has none.</summary>
        public bool ShowSightRing = true;
        public float Pitch = 52f;
        public float Bearing;
        bool following = true;
        Vector3 focus;
        // The spot the app last sent the map to, until the map goes back to the player or is panned.
        // A share link can ask for one before the first fix, when there's no map to move yet.
        (double lat, double lng)? lookingAt;

        // The world
        bool hasOrigin;
        double originX, originY, scale;
        // Where GPS and the compass say the player is, and the smoothed values the map shows.
        Vector3 player, playerTarget;
        float heading, headingTarget;
        bool hasPlayer;
        Transform avatar, pointer;
        readonly List<Transform> rings = new();
        /// <summary>Ground tiles by (zoom level, x, y): level 16 around you always, 15 and 14 farther out when zoomed out.</summary>
        readonly Dictionary<(int z, int x, int y), GameObject> ground = new();
        readonly Dictionary<(int, int), GameObject> buildings = new();
        /// <summary>Whether each ground tile is (or is being fetched) at full resolution.</summary>
        readonly Dictionary<(int z, int x, int y), bool> groundSharp = new();
        /// <summary>When each coarse level stopped being needed (zoomed back in); it's dropped a while later.</summary>
        readonly Dictionary<int, float> levelLeftAt = new();
        /// <summary>The level the rings were last loaded for, so a change loads the new rings.</summary>
        int loadedZoom = 16;
        /// <summary>How far the buildings have risen: 0 flat (zoomed out), 1 standing.</summary>
        float buildingsRise = 0f;
        /// <summary>Each map style's land colour, taken from its tiles: the background and fog, in place of black.</summary>
        readonly Dictionary<string, Color> landColours = new();
        /// <summary>How fast the camera's spot moves (m/s, smoothed): detailed tiles wait while it flies past.</summary>
        float focusSpeed;
        Vector3 lastFocus;
        /// <summary>
        /// Rings of tiles around the one the camera looks at. Ground: 9 x 9 tiles (about 4.8 km
        /// across in Austin), sharp in the middle 5 x 5. Buildings: the middle 5 x 5.
        /// </summary>
        const int GroundRings = 4, SharpRings = 2, BuildingRings = 2;
        /// <summary>Goes up when the origin or the look changes, so older downloads are thrown away.</summary>
        int generation;
        float retryAt = float.MaxValue, retryDelay = 8f;
        readonly Dictionary<string, DropInfo> drops = new();
        LineRenderer route;
        /// <summary>The route's points (lat, lng) and look, kept so it's drawn again when the origin moves.</summary>
        IList<Vector2> routePoints;
        bool routeDotted;
        Material lineMaterial, dotsMaterial;
        (int, int) centreTile = (-1, -1);

        // Gestures
        Vector2 gestureStart;
        float gestureStartTime;
        bool gestureOnUi, gestureSwipes, twoFingers, moved;
        /// <summary>A flick is quicker than this, mostly sideways, and at least this share of the screen's width.</summary>
        const float FlickSeconds = 0.35f, FlickWidth = 0.12f;

        // Gliding to a spot (LookAt).
        bool gliding;
        Vector3 glideTo;

        Material groundMaterial, buildingMaterial, glowMaterial, avatarMaterial;
        string token;

        void Awake()
        {
            groundMaterial = Resources.Load<Material>("Materials/Tile");
            buildingMaterial = new Material(Resources.Load<Material>("Materials/Building"));
            glowMaterial = new Material(Resources.Load<Material>("Materials/Glow"));
            token = Config.MapboxToken;
            BuildAvatar();
        }

        // ------------------------------------------------------------------ positions

        static (double, double) Mercator(double lat, double lng) =>
            (lng * Math.PI / 180.0 * EarthRadius,
             Math.Log(Math.Tan(Math.PI / 4.0 + lat * Math.PI / 360.0)) * EarthRadius);

        public Vector3 World(double lat, double lng)
        {
            var (mx, my) = Mercator(lat, lng);
            return new Vector3((float)((mx - originX) * scale), 0, (float)((my - originY) * scale));
        }

        (double, double) MercatorOf(Vector3 world) => (originX + world.x / scale, originY + world.z / scale);

        (int, int) TileOf(double mx, double my, int z)
        {
            var n = 1 << z;
            var x = (int)Math.Floor((mx + Math.PI * EarthRadius) / (2 * Math.PI * EarthRadius) * n);
            var y = (int)Math.Floor((Math.PI * EarthRadius - my) / (2 * Math.PI * EarthRadius) * n);
            return (x, y);
        }

        (double minX, double minY, double size) TileBounds(int x, int y, int z)
        {
            var size = 2 * Math.PI * EarthRadius / (1 << z);
            var minX = -Math.PI * EarthRadius + x * size;
            var maxY = Math.PI * EarthRadius - y * size;
            return (minX, maxY - size, size);
        }

        // ------------------------------------------------------------------ the player and drops

        public void SetPlayer(double lat, double lng, float compassHeading)
        {
            if (!hasOrigin)
            {
                hasOrigin = true;
                (originX, originY) = Mercator(lat, lng);
                scale = Math.Cos(lat * Math.PI / 180.0);
                focus = Vector3.zero;
                if (lookingAt is { } spot) LookAt(spot.lat, spot.lng);
            }
            playerTarget = World(lat, lng);
            // Ignore the compass's small wobbles; follow real turns.
            if (Mathf.Abs(Mathf.DeltaAngle(headingTarget, compassHeading)) > 3f) headingTarget = compassHeading;
            if (!hasPlayer)
            {
                hasPlayer = true;
                player = playerTarget;
                heading = headingTarget = compassHeading;
            }
            if (playerTarget.magnitude > 5000f) Reorigin(lat, lng);
        }

        void Reorigin(double lat, double lng)
        {
            hasOrigin = false;
            generation++;
            foreach (var g in ground.Values) if (g != null) Destroy(g);
            foreach (var b in buildings.Values) if (b != null) Destroy(b);
            ground.Clear();
            groundSharp.Clear();
            buildings.Clear();
            centreTile = (-1, -1);
            hasPlayer = false;
            gliding = false; // its spot was in the old coordinates
            SetPlayer(lat, lng, headingTarget);
            DrawRoute(); // its points again, from the new origin
        }

        /// <summary>The drops the app shows as pins.</summary>
        public void ShowDrops(IList<DropInfo> list)
        {
            drops.Clear();
            foreach (var drop in list) drops[drop.Id] = drop;
        }

        /// <summary>
        /// Where a drop's spot is on screen, in pixels from the bottom left, with its distance
        /// from the camera in z. False when the map isn't showing or the spot is behind the camera.
        /// </summary>
        public bool ScreenOf(DropInfo drop, out Vector3 screen)
        {
            screen = default;
            if (!hasOrigin || Camera == null || !Camera.enabled) return false;
            screen = Camera.WorldToScreenPoint(World(drop.Lat, drop.Lng) + Vector3.up * 1.5f);
            return screen.z > 0;
        }

        /// <summary>
        /// The spot on the ground at a screen point (pixels from the bottom left). False when the
        /// map isn't ready or the point is at or above the horizon.
        /// </summary>
        public bool LatLngAt(Vector2 screen, out double lat, out double lng)
        {
            lat = lng = 0;
            if (!hasOrigin || Camera == null) return false;
            var ray = Camera.ScreenPointToRay(screen);
            if (ray.direction.y > -0.01f) return false;
            var world = ray.origin - ray.direction * (ray.origin.y / ray.direction.y);
            var (mx, my) = MercatorOf(world);
            lng = mx / EarthRadius * 180.0 / Math.PI;
            lat = (2.0 * Math.Atan(Math.Exp(my / EarthRadius)) - Math.PI / 2.0) * 180.0 / Math.PI;
            return true;
        }

        public void Recenter()
        {
            lookingAt = null;
            following = true;
            gliding = false;
        }

        /// <summary>The map follows the player (false once it's been panned away or sent somewhere).</summary>
        public bool Following => following && !gliding;

        /// <summary>Where the camera looks: the middle of the map, in lat and lng. False before the first fix.</summary>
        public bool FocusLatLng(out double lat, out double lng)
        {
            lat = lng = 0;
            if (!hasOrigin) return false;
            // The middle of what's in view: the spot at FollowHeight up the screen.
            var (mx, my) = MercatorOf(focus + (Camera != null ? GroundOffset(FollowHeight) : Vector3.zero));
            lng = mx / EarthRadius * 180.0 / Math.PI;
            lat = (2.0 * Math.Atan(Math.Exp(my / EarthRadius)) - Math.PI / 2.0) * 180.0 / Math.PI;
            return true;
        }

        /// <summary>Where a spot is on screen (pixels from the bottom left, z = depth). False when it's behind the camera.</summary>
        public bool ScreenOf(double lat, double lng, out Vector3 screen)
        {
            screen = default;
            if (!hasOrigin || Camera == null || !Camera.enabled) return false;
            screen = Camera.WorldToScreenPoint(World(lat, lng) + Vector3.up * 1.5f);
            return screen.z > 0;
        }

        /// <summary>The farthest the camera zooms out (Explore lets it go farther, to see a big scan).</summary>
        public float MaxDistance = 1200f;

        // ------------------------------------------------------------------ areas

        /// <summary>
        /// A circle on the ground in real metres, built from the same pulse as the player's sight:
        /// aiming a scan, a scan that's running (with an edge that empties like a clock), a Watch eye.
        /// </summary>
        public class Area
        {
            public string Id;
            public double Lat, Lng;
            public float Radius;
            public Color Colour = new(0f, 0.47f, 0.54f);
            /// <summary>Seconds for one sweep out to the edge.</summary>
            public float Period = 2f;
            /// <summary>The share of its time left (0 to 1), drawn as the edge; below 0, a whole edge.</summary>
            public float Left = -1f;
            /// <summary>A soft fill inside.</summary>
            public bool Fill;
            /// <summary>Until this time (Time.time), a strong, quick sweep: a scan going off.</summary>
            public float BurstUntil;
        }

        class AreaView
        {
            public Area Area;
            public Transform Pulse, Disc;
            public LineRenderer Edge;
            public GameObject Root;
        }

        readonly Dictionary<string, AreaView> areaViews = new();
        static Texture2D discTexture;

        /// <summary>The areas to draw now; ones no longer listed go.</summary>
        public void SetAreas(IList<Area> list)
        {
            var keep = new HashSet<string>();
            foreach (var a in list)
            {
                keep.Add(a.Id);
                if (!areaViews.TryGetValue(a.Id, out var view))
                {
                    var go = new GameObject("area " + a.Id) { layer = Layer };
                    go.transform.SetParent(transform, false);
                    view = new AreaView { Root = go };
                    view.Pulse = Quad("pulse", go.transform, RingTexture(), 2f);
                    view.Disc = Quad("disc", go.transform, DiscTexture(), 2f);
                    var edge = new GameObject("edge") { layer = Layer };
                    edge.transform.SetParent(go.transform, false);
                    view.Edge = edge.AddComponent<LineRenderer>();
                    view.Edge.useWorldSpace = true;
                    view.Edge.alignment = LineAlignment.TransformZ;
                    edge.transform.rotation = Quaternion.Euler(90, 0, 0);
                    view.Edge.numCapVertices = 2;
                    view.Edge.sharedMaterial = new Material(glowMaterial) { mainTexture = Texture2D.whiteTexture };
                    view.Edge.startColor = view.Edge.endColor = Color.white;
                    areaViews[a.Id] = view;
                }
                view.Area = a;
            }
            foreach (var id in areaViews.Keys.Where(k => !keep.Contains(k)).ToList())
            {
                Destroy(areaViews[id].Root);
                areaViews.Remove(id);
            }
        }

        void DrawAreas(float unit)
        {
            foreach (var view in areaViews.Values)
            {
                var a = view.Area;
                var centre = World(a.Lat, a.Lng) + Vector3.up * 0.6f;
                view.Root.transform.position = Vector3.zero;
                var burst = Time.time < a.BurstUntil;
                var t = Mathf.Repeat(Time.time / (burst ? 0.8f : Mathf.Max(a.Period, 0.2f)), 1f);
                var r = Mathf.Lerp(unit * 0.6f, a.Radius, 1f - (1f - t) * (1f - t));
                view.Pulse.position = centre;
                view.Pulse.localScale = Vector3.one * r;
                var colour = a.Colour;
                colour.a = (1 - t) * (burst ? 1f : 0.7f);
                view.Pulse.GetComponent<Renderer>().material.SetColor("_Color", colour);

                view.Disc.gameObject.SetActive(a.Fill);
                if (a.Fill)
                {
                    view.Disc.position = centre - Vector3.up * 0.2f;
                    view.Disc.localScale = Vector3.one * a.Radius;
                    var fill = a.Colour;
                    fill.a = 0.13f;
                    view.Disc.GetComponent<Renderer>().material.SetColor("_Color", fill);
                }

                // The edge: whole, or the share of time left, going round clockwise from north.
                var share = a.Left < 0f ? 1f : Mathf.Clamp01(a.Left);
                var points = Mathf.Max(2, Mathf.CeilToInt(96 * share) + 1);
                view.Edge.positionCount = points;
                for (var i = 0; i < points; i++)
                {
                    var angle = share * 2f * Mathf.PI * i / (points - 1);
                    view.Edge.SetPosition(i, centre + new Vector3(Mathf.Sin(angle), 0, Mathf.Cos(angle)) * a.Radius);
                }
                view.Edge.widthMultiplier = unit * (a.Left < 0f ? 0.18f : 0.3f);
                var line = a.Colour;
                line.a = a.Left < 0f ? 0.55f : 0.9f;
                view.Edge.sharedMaterial.SetColor("_Color", line);
            }
        }

        /// <summary>A soft white disc, tinted by the material: an area's fill.</summary>
        static Texture2D DiscTexture()
        {
            if (discTexture != null) return discTexture;
            const int size = 128;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[size * size];
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var dx = (x + 0.5f) / size * 2f - 1f;
                var dy = (y + 0.5f) / size * 2f - 1f;
                var a = Mathf.Clamp01((1f - Mathf.Sqrt(dx * dx + dy * dy)) * 40f);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255));
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            discTexture = texture;
            return texture;
        }

        /// <summary>
        /// Glides the camera to a spot, keeping its zoom and angle, so the spot ends up at
        /// LookHeight up the middle of the screen. It stays there (Recenter goes back to the player).
        /// Before the first fix it waits, and goes there once the map is up.
        /// </summary>
        public void LookAt(double lat, double lng)
        {
            lookingAt = (lat, lng);
            if (!hasOrigin) return;
            following = false;
            gliding = true;
            glideTo = World(lat, lng);
        }

        /// <summary>
        /// Where the ground is at a height up the middle of the screen (0 bottom, 1 top), from
        /// the point the camera looks at. Moving the camera moves everything on screen alike,
        /// so a spot goes to that height when the camera looks at the spot minus this.
        /// </summary>
        Vector3 GroundOffset(float height)
        {
            var rotation = Quaternion.Euler(Pitch, Bearing, 0);
            var tan = Mathf.Tan(Camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            var ray = rotation * new Vector3(0f, (2f * height - 1f) * tan, 1f);
            if (ray.y > -0.05f) return Vector3.zero; // at or above the horizon
            var eye = rotation * Vector3.back * Distance;
            return eye - ray * (eye.y / ray.y);
        }

        /// <summary>Draws a route (lat, lng pairs), or clears it: dotted on foot, solid by car.</summary>
        public void SetRoute(IList<Vector2> latLngs, bool dotted = false)
        {
            routePoints = latLngs != null && latLngs.Count >= 2 ? latLngs : null;
            routeDotted = dotted;
            DrawRoute();
        }

        void DrawRoute()
        {
            dotsUnit = -1f; // lay the walking dots out again
            if (routePoints == null || !hasOrigin)
            {
                if (route != null) route.positionCount = 0;
                ShowDots(0);
                return;
            }
            if (route == null)
            {
                var go = new GameObject("route") { layer = Layer };
                go.transform.SetParent(transform, false);
                route = go.AddComponent<LineRenderer>();
                route.alignment = LineAlignment.View;
                route.numCornerVertices = 4;
                route.startColor = route.endColor = Color.white;
            }
            // Both looks are copies of the glow, coloured by the map look, drawn over the buildings.
            if (lineMaterial == null)
            {
                lineMaterial = new Material(glowMaterial) { mainTexture = Texture2D.whiteTexture };
                lineMaterial.SetFloat("_ZTest", (float)UnityEngine.Rendering.CompareFunction.Always);
                // A walking route's dots: one round dot on a card that always faces the camera.
                dotsMaterial = new Material(lineMaterial) { mainTexture = DotTexture() };
            }
            ColourRoute();
            // On foot it's dots (laid out in Update, at the zoom's size); by car, a solid line.
            route.sharedMaterial = lineMaterial;
            route.textureMode = LineTextureMode.Stretch;
            route.textureScale = Vector2.one;
            route.numCapVertices = 4;
            if (routeDotted)
            {
                route.positionCount = 0;
                return;
            }
            ShowDots(0);
            route.positionCount = routePoints.Count;
            for (var i = 0; i < routePoints.Count; i++)
                route.SetPosition(i, World(routePoints[i].x, routePoints[i].y) + Vector3.up * 1.5f);
        }

        // ---------------------------------------------------------------- walking dots

        readonly List<Transform> dots = new();
        int dotsShown;
        /// <summary>The size the dots were laid out for; -1 lays them out again.</summary>
        float dotsUnit = -1f;
        static Mesh dotQuad;
        const int MostDots = 600;

        /// <summary>
        /// The walking route as a row of round dots, each a small card turned to the camera,
        /// so they're circles from any angle. Spaced and sized by the zoom (unit).
        /// </summary>
        void LayoutDots(float unit)
        {
            if (!routeDotted || routePoints == null || !hasOrigin)
            {
                ShowDots(0);
                return;
            }
            // Laid out again only when the zoom changes the size by more than a little.
            if (dotsUnit > 0f && Mathf.Abs(unit - dotsUnit) < dotsUnit * 0.05f) return;
            dotsUnit = unit;
            var points = new List<Vector3>(routePoints.Count);
            var length = 0f;
            for (var i = 0; i < routePoints.Count; i++)
            {
                points.Add(World(routePoints[i].x, routePoints[i].y) + Vector3.up * 1.5f);
                if (i > 0) length += Vector3.Distance(points[i - 1], points[i]);
            }
            var spacing = Mathf.Max(unit * 0.8f, length / MostDots);
            var size = unit * 0.26f;
            var count = 0;
            var carry = 0f; // how far into the next segment the next dot is
            for (var i = 1; i < points.Count && count < MostDots; i++)
            {
                var a = points[i - 1];
                var b = points[i];
                var segment = Vector3.Distance(a, b);
                var along = carry;
                while (along <= segment && count < MostDots)
                {
                    PlaceDot(count++, Vector3.Lerp(a, b, segment > 0f ? along / segment : 0f), size);
                    along += spacing;
                }
                carry = along - segment;
            }
            ShowDots(count);
        }

        void PlaceDot(int index, Vector3 at, float size)
        {
            while (dots.Count <= index)
            {
                if (dotQuad == null)
                {
                    var probe = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    dotQuad = probe.GetComponent<MeshFilter>().sharedMesh;
                    Destroy(probe);
                }
                var go = new GameObject("dot") { layer = Layer };
                go.transform.SetParent(transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = dotQuad;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = dotsMaterial;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                dots.Add(go.transform);
            }
            var dot = dots[index];
            dot.position = at;
            dot.localScale = Vector3.one * size;
        }

        void ShowDots(int count)
        {
            for (var i = 0; i < dots.Count; i++)
            {
                var on = i < count;
                if (dots[i].gameObject.activeSelf != on) dots[i].gameObject.SetActive(on);
            }
            dotsShown = count;
        }

        /// <summary>Every dot turned to the camera, each frame.</summary>
        void FaceDots()
        {
            if (dotsShown == 0) return;
            var facing = Camera.transform.rotation;
            for (var i = 0; i < dotsShown; i++) dots[i].rotation = facing;
        }

        void ColourRoute()
        {
            foreach (var m in new[] { lineMaterial, dotsMaterial })
            {
                if (m == null) continue;
                m.SetColor("_Color", glowMaterial.GetColor("_Color"));
                m.SetFloat("_DstBlend", glowMaterial.GetFloat("_DstBlend"));
            }
        }

        static Texture2D dotTexture;

        /// <summary>One round dot filling its square, with a soft pixel of edge: a walking dot's card.</summary>
        static Texture2D DotTexture()
        {
            if (dotTexture != null) return dotTexture;
            const int w = 64, h = 64;
            var texture = new Texture2D(w, h, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear };
            var pixels = new Color32[w * h];
            for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var dx = x + 0.5f - 32f;
                var dy = y + 0.5f - 32f;
                var a = Mathf.Clamp01(30f - Mathf.Sqrt(dx * dx + dy * dy)); // radius 30, a soft pixel of edge
                pixels[y * w + x] = new Color32(255, 255, 255, (byte)(a * 255));
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            dotTexture = texture;
            return texture;
        }

        // ------------------------------------------------------------------ every frame

        void Update()
        {
            if (!hasOrigin || Camera == null || !Camera.enabled) return;
            HandleGestures();
            // Glide to each new GPS reading over about a second, and turn the arrow with a little lag,
            // so the avatar doesn't jitter. A big jump (a fresh fix far away) is taken at once.
            if ((playerTarget - player).magnitude > 150f) player = playerTarget;
            else player = Vector3.Lerp(player, playerTarget, 1f - Mathf.Exp(-Time.deltaTime / 0.9f));
            heading = Mathf.LerpAngle(heading, headingTarget, 1f - Mathf.Exp(-Time.deltaTime / 0.35f));
            if (gliding) Glide();
            else if (following) focus = Vector3.Lerp(focus, player - GroundOffset(FollowHeight), 1f - Mathf.Exp(-6f * Time.deltaTime));

            var rotation = Quaternion.Euler(Pitch, Bearing, 0);
            Camera.transform.position = focus - rotation * Vector3.forward * Distance;
            Camera.transform.rotation = rotation;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = Camera.backgroundColor;
            // The fog ends before the edge of the loaded tiles, so the map never stops in the open.
            // The loaded ground reaches at least GroundRings tiles from the focus in every
            // direction, so the fog has to be complete before any ground in view is farther from
            // the focus than that. Fog goes by depth from the camera. The ground at a depth that
            // is farthest from the focus is at the sides of the screen: ahead of the focus by
            // (depth - Distance) / cos(pitch), and to the side by depth * tan(half the view's
            // width). Turning the map can line that corner up with a tile edge, so the two are
            // taken together, as a distance. Solved for depth, it's a quadratic.
            var tileMetres = (float)(2 * Math.PI * EarthRadius / (1 << Zoom) * scale);
            var reach = GroundRings * tileMetres;
            var cos = Mathf.Cos(Pitch * Mathf.Deg2Rad);
            var side = Mathf.Tan(Camera.fieldOfView * 0.5f * Mathf.Deg2Rad) * Camera.aspect;
            var qa = 1f / (cos * cos) + side * side;
            var qb = -2f * Distance / (cos * cos);
            var qc = Distance * Distance / (cos * cos) - reach * reach;
            var edgeDepth = (-qb + Mathf.Sqrt(Mathf.Max(0f, qb * qb - 4f * qa * qc))) / (2f * qa);
            var fogEnd = Mathf.Min(Distance * 3.6f, edgeDepth * 0.97f);
            RenderSettings.fogEndDistance = fogEnd;
            // Far out (Explore's big scans) the middle of the view is about Distance away: keep the fog
            // past it, so only the edges fade.
            RenderSettings.fogStartDistance = Mathf.Max(Mathf.Min(Distance * 1.3f, fogEnd * 0.55f), Mathf.Min(Distance * 1.05f, fogEnd * 0.85f));
            // The camera draws as far as the fog reaches (the scene was set up for 4 km).
            Camera.farClipPlane = Mathf.Max(4000f, fogEnd * 1.1f);
            Camera.nearClipPlane = Mathf.Max(1f, Distance * 0.01f);

            // Things on the map keep a readable size at any zoom.
            var unit = Mathf.Clamp(Distance * 0.045f, 4f, 45f);
            avatar.position = player;
            avatar.localScale = Vector3.one * unit;
            pointer.rotation = Quaternion.Euler(0, heading, 0);
            // One pulse every two seconds, sweeping out to the edge of what the player can see.
            for (var i = 0; i < rings.Count; i++)
            {
                if (rings[i].gameObject.activeSelf != ShowSightRing) rings[i].gameObject.SetActive(ShowSightRing);
                if (!ShowSightRing) continue;
                var t = Mathf.Repeat(Time.time / 2f, 1f);
                var radius = Mathf.Lerp(unit * 0.6f, SightRadius, 1f - (1f - t) * (1f - t));
                rings[i].localScale = Vector3.one * (2f * radius / unit);
                var colour = ringColour;
                colour.a = (1 - t) * (GameMap ? 0.8f : 0.7f);
                rings[i].GetComponent<Renderer>().material.SetColor("_Color", colour);
            }
            DrawAreas(unit);
            if (route != null)
            {
                route.widthMultiplier = unit * 0.35f;
            }
            LayoutDots(unit);
            FaceDots();

            SetZoomForDistance();
            RiseBuildings();
            var (mx, my) = MercatorOf(focus);
            var tile = TileOf(mx, my, 16);
            // While the camera flies somewhere far (a glide, a fling), nothing new loads: the plain
            // land colour shows, and the tiles start once it slows down where it's going.
            var dt = Mathf.Max(Time.deltaTime, 0.001f);
            focusSpeed = Mathf.Lerp(focusSpeed, (focus - lastFocus).magnitude / dt, 0.2f);
            lastFocus = focus;
            var flying = focusSpeed > Mathf.Max(Distance * 1.2f, 400f);
            if (!flying && (tile != centreTile || Zoom != loadedZoom || Time.time >= retryAt || DropDue()))
            {
                centreTile = tile;
                loadedZoom = Zoom;
                retryAt = float.MaxValue;
                LoadAround(tile);
            }
            
        }

        /// <summary>Most of the way there in about half a second, wherever the spot is.</summary>
        void Glide()
        {
            var k = 1f - Mathf.Exp(-Time.deltaTime / 0.22f);
            var target = glideTo - GroundOffset(LookHeight);
            focus = Vector3.Lerp(focus, target, k);
            if ((focus - target).magnitude < 0.05f) gliding = false;
        }

        void HandleGestures()
        {
            var count = Input.touchCount;
            var started = count > 0 && lastTouchCount == 0;
            lastTouchCount = count;
            if (count == 0)
            {
                Coast();
                return;
            }
            var t0 = Input.GetTouch(0);
            // A new gesture whenever the first finger (or two at once) goes down: whether it's on the
            // app's buttons is decided fresh each time. Two fingers count as on the buttons only if
            // both are (one finger on a card while pinching still zooms the map).
            if (started || (t0.phase == TouchPhase.Began && count == 1))
            {
                gestureStart = t0.position;
                gestureStartTime = Time.time;
                gestureOnUi = IsOverUi(t0.position) && (count < 2 || IsOverUi(Input.GetTouch(1).position));
                gestureSwipes = count == 1 && gestureOnUi && SwipesOverUi(t0.position);
                twoFingers = false;
                moved = false;
                flingVelocity = Vector2.zero; // a finger on the map stops a coasting map
                panVelocity = Vector2.zero;
                if (!gestureOnUi) gliding = false; // a finger on the map takes over from a glide
            }
            if (Input.touchCount > 1) twoFingers = true;

            // A quick flick on the top of the app's card: sideways, the app goes to the next pin;
            // up, it opens a spot's list. On the map itself, one finger only ever moves the map.
            if (Input.touchCount == 1 && t0.phase == TouchPhase.Ended && gestureSwipes && !twoFingers && IsFlick(t0.position))
            {
                Swiped(t0.position.x < gestureStart.x ? -1 : 1);
                return;
            }
            if (Input.touchCount == 1 && t0.phase == TouchPhase.Ended && gestureSwipes && !twoFingers && IsFlickUp(t0.position))
            {
                SwipedUp(gestureStart);
                return;
            }
            if (gestureOnUi) return;

            if (Input.touchCount == 1)
            {
                // One finger slides the map.
                if (t0.phase == TouchPhase.Moved && (moved || (t0.position - gestureStart).magnitude > 18f))
                {
                    moved = true;
                    Pan(t0.deltaPosition);
                    // How fast the finger moves (pixels a second), for the coast after it lets go.
                    panVelocity = Vector2.Lerp(panVelocity, t0.deltaPosition / Mathf.Max(Time.deltaTime, 0.001f), 0.5f);
                }
                else if (t0.phase == TouchPhase.Stationary) panVelocity = Vector2.Lerp(panVelocity, Vector2.zero, 0.5f);
                // Let go while moving: the map keeps going and slows down (the slingshot).
                if (t0.phase == TouchPhase.Ended && moved && !twoFingers && panVelocity.magnitude > 300f)
                    flingVelocity = Vector2.ClampMagnitude(panVelocity, Screen.height * 6f);
            }
            else if (Input.touchCount == 2)
            {
                // Two fingers turn the map by twisting, tilt it by moving up and down together,
                // and pinch to zoom.
                moved = true;
                var t1 = Input.GetTouch(1);
                var before0 = t0.position - t0.deltaPosition;
                var before1 = t1.position - t1.deltaPosition;
                var span = (t0.position - t1.position).magnitude;
                var spanBefore = (before0 - before1).magnitude;
                if (spanBefore > 1f) Distance = Mathf.Clamp(Distance * spanBefore / Mathf.Max(span, 1f), 60f, MaxDistance);
                var middle = (t0.deltaPosition + t1.deltaPosition) / 2f;
                if (spanBefore > 20f)
                {
                    // The map turns with the fingers.
                    Bearing += Mathf.DeltaAngle(Angle(before1 - before0), Angle(t1.position - t0.position));
                    Tilt(middle.y);
                }
            }
        }

        int lastTouchCount;
        Vector2 panVelocity, flingVelocity;

        /// <summary>After a flick the map coasts on, slowing down over about a second.</summary>
        void Coast()
        {
            if (flingVelocity.sqrMagnitude < 400f)
            {
                flingVelocity = Vector2.zero;
                return;
            }
            Pan(flingVelocity * Time.deltaTime);
            flingVelocity *= Mathf.Exp(-2.2f * Time.deltaTime);
        }

        /// <summary>The buildings sink, then rise up again: coming back to the map on you.</summary>
        public void RaiseBuildings()
        {
            buildingsRise = 0f;
            foreach (var b in buildings.Values) if (b != null) PlaceBuilding(b);
        }

        static float Angle(Vector2 v) => Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg;

        void Tilt(float pixelsUp) => Pitch = Mathf.Clamp(Pitch - pixelsUp * 0.12f, 25f, 80f);

        /// <summary>Slides the map so the ground under the finger moves with it.</summary>
        void Pan(Vector2 pixels)
        {
            following = false;
            lookingAt = null;
            var metresPerPixel = 2f * Distance * Mathf.Tan(Camera.fieldOfView * 0.5f * Mathf.Deg2Rad) / Screen.height;
            var right = Camera.transform.right;
            var forward = Vector3.ProjectOnPlane(Camera.transform.forward, Vector3.up).normalized;
            focus -= (right * pixels.x + forward * pixels.y / Mathf.Sin(Pitch * Mathf.Deg2Rad)) * metresPerPixel;
        }

        bool IsFlick(Vector2 end)
        {
            var d = end - gestureStart;
            return Time.time - gestureStartTime <= FlickSeconds
                   && Mathf.Abs(d.x) >= Mathf.Max(Screen.width * FlickWidth, 60f)
                   && Mathf.Abs(d.x) >= 2f * Mathf.Abs(d.y);
        }

        bool IsFlickUp(Vector2 end)
        {
            var d = end - gestureStart;
            return Time.time - gestureStartTime <= FlickSeconds
                   && d.y >= Mathf.Max(Screen.height * 0.05f, 60f)
                   && d.y >= 2f * Mathf.Abs(d.x);
        }

        // ------------------------------------------------------------------ tiles

        static int Ring((int x, int y) key, (int x, int y) centre) =>
            Math.Max(Math.Abs(key.x - centre.x), Math.Abs(key.y - centre.y));

        /// <summary>
        /// Loads the ground and buildings around a tile and forgets what's beyond them. It runs
        /// all at once, so nothing from an older centre (or an older origin) can clear new tiles.
        /// </summary>
        void LoadAround((int x, int y) centre)
        {
            // Every level in use: 16 always; 15 and 14 as the camera pulls back (Zoom is the coarsest),
            // and a coarse level for a while after zooming back in, so going out again is instant.
            var (mx, my) = MercatorOf(focus);
            var levels = new List<int> { 16 };
            for (var z = 15; z >= 14; z--)
                if (levels.Contains(z)) continue;
                else if (Zoom <= z || (levelLeftAt.TryGetValue(z, out var left) && Time.time - left < CoarseKeepSeconds))
                    levels.Add(z);
                else
                    levelLeftAt.Remove(z);
            var centres = new Dictionary<int, (int x, int y)>();
            foreach (var z in levels) centres[z] = z == 16 ? centre : TileOf(mx, my, z);
            int RingsOf(int z) => GroundRings;

            // Forget first: tiles of levels no longer in use, and tiles beyond their level's rings.
            foreach (var key in new List<(int z, int x, int y)>(ground.Keys))
                if (!centres.TryGetValue(key.z, out var c) || Ring((key.x, key.y), c) > RingsOf(key.z))
                {
                    if (ground[key] != null) Destroy(ground[key]);
                    ground.Remove(key);
                    groundSharp.Remove(key);
                }
            foreach (var key in new List<(int, int)>(buildings.Keys))
                if (Ring(key, centre) > BuildingRings)
                {
                    if (buildings[key] != null) Destroy(buildings[key]);
                    buildings.Remove(key);
                }
            // Then load from the middle out, the tiles near you first. The level-16 tiles are never
            // swapped out for coarser ones: those sit underneath and only show past the edge.
            foreach (var z in levels)
            {
                var c = centres[z];
                for (var radius = 0; radius <= RingsOf(z); radius++)
                    for (var dx = -radius; dx <= radius; dx++)
                        for (var dy = -radius; dy <= radius; dy++)
                        {
                            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != radius) continue;
                            var key = (z, c.x + dx, c.y + dy);
                            // The outer rings are only seen far off and in fog, so they're a quarter of the pixels.
                            var sharp = radius <= (z == 16 ? SharpRings : 1);
                            if (!ground.ContainsKey(key) || (sharp && !groundSharp[key])) StartCoroutine(LoadGround(key, sharp));
                            // Buildings stay loaded at any zoom: zoomed out they lie flat, and rise again coming back in.
                            if (z == 16 && ShowBuildings && radius <= BuildingRings && !buildings.ContainsKey((key.Item2, key.Item3)))
                                StartCoroutine(LoadBuildings((key.Item2, key.Item3)));
                        }
            }
        }

        /// <summary>How long a coarse level stays after zooming back in.</summary>
        const float CoarseKeepSeconds = 30f;

        /// <summary>A coarse level is due to go (its time after zooming in is up).</summary>
        bool DropDue()
        {
            foreach (var (z, left) in levelLeftAt)
                if (Zoom > z && Time.time - left >= CoarseKeepSeconds) return true;
            return false;
        }

        /// <summary>
        /// The buildings rise out of the ground over about half a second when you zoom in to street
        /// level (Zoom 16), and sink flat when you zoom out. They're kept loaded either way.
        /// </summary>
        void RiseBuildings()
        {
            var target = ShowBuildings && Zoom == 16 ? 1f : 0f;
            if (Mathf.Approximately(buildingsRise, target) && buildingsRise is 0f or 1f) return;
            buildingsRise = Mathf.MoveTowards(buildingsRise, target, Time.deltaTime / 0.5f);
            foreach (var b in buildings.Values) if (b != null) PlaceBuilding(b);
        }

        void PlaceBuilding(GameObject b)
        {
            var t = buildingsRise * buildingsRise * (3f - 2f * buildingsRise); // eased
            b.transform.localScale = new Vector3(1f, Mathf.Max(t, 0.001f), 1f);
            b.SetActive(ShowBuildings && buildingsRise > 0.001f);
        }

        /// <summary>
        /// A tile failed to download: look again in a few seconds, waiting twice as long after
        /// each failed look (up to two minutes), so no signal or a bad token doesn't hammer Mapbox.
        /// </summary>
        void TryAgainSoon()
        {
            if (retryAt < float.MaxValue) return; // one look is already due for this batch
            retryAt = Time.time + retryDelay;
            retryDelay = Mathf.Min(retryDelay * 2f, 120f);
        }

        IEnumerator LoadGround((int z, int x, int y) key, bool sharp)
        {
            var generation = this.generation;
            if (!ground.ContainsKey(key)) ground[key] = null; // a sharper copy keeps the blurry one until it arrives
            groundSharp[key] = sharp;
            var size2x = sharp ? "@2x" : "";
            var url = $"https://api.mapbox.com/styles/v1/{Style}/tiles/512/{key.z}/{key.x}/{key.y}{size2x}?access_token={token}";
            var bytes = default(byte[]);
            var style = Style;
            yield return Fetch(url, $"ground/{style.Replace('/', '_')}/{key.z}_{key.x}_{key.y}{size2x}.png", b => bytes = b,
                () => generation == this.generation && ground.ContainsKey(key));
            // The look changed, the map moved its origin, or the tile was forgotten while it downloaded.
            if (generation != this.generation || !ground.ContainsKey(key) || groundSharp[key] != sharp) yield break;
            if (bytes == null)
            {
                if (ground[key] == null) { ground.Remove(key); groundSharp.Remove(key); }
                else groundSharp[key] = !sharp; // keep the copy it has
                TryAgainSoon();
                yield break;
            }
            if (!landColours.ContainsKey(style) && LandColour(bytes) is Color land)
            {
                landColours[style] = land;
                PlayerPrefs.SetString("hl.land." + style, ColorUtility.ToHtmlStringRGB(land));
                if (style == Style) Camera.backgroundColor = land;
            }
            var texture = new Texture2D(2, 2, TextureFormat.RGB24, true);
            texture.LoadImage(bytes, true); // no copy kept in memory: nothing reads its pixels
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.anisoLevel = 4;

            var (minX, minY, size) = TileBounds(key.x, key.y, key.z);
            var a = new Vector3((float)((minX - originX) * scale), 0, (float)((minY - originY) * scale));
            var s = (float)(size * scale);
            var mesh = new Mesh();
            mesh.SetVertices(new[] { a, a + new Vector3(0, 0, s), a + new Vector3(s, 0, s), a + new Vector3(s, 0, 0) });
            mesh.SetUVs(0, new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) });
            mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
            mesh.RecalculateBounds();
            var go = new GameObject($"tile {key.z}/{key.x},{key.y}") { layer = Layer };
            go.transform.SetParent(transform, false);
            // Coarser levels sit a little lower, so the sharper tiles above always cover them.
            go.transform.localPosition = new Vector3(0, key.z == 16 ? 0f : key.z == 15 ? -3f : -6f, 0);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var material = new Material(groundMaterial) { mainTexture = texture };
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            go.AddComponent<Cleanup>().Owned = new UnityEngine.Object[] { mesh, material, texture };
            if (ground[key] != null) Destroy(ground[key]); // the blurry copy this one replaces
            ground[key] = go;
            retryDelay = 8f;
        }

        IEnumerator LoadBuildings((int x, int y) key)
        {
            var generation = this.generation;
            buildings[key] = null;
            var url = $"https://api.mapbox.com/v4/mapbox.mapbox-streets-v8/16/{key.x}/{key.y}.mvt?access_token={token}";
            var bytes = default(byte[]);
            yield return Fetch(url, $"buildings/16_{key.x}_{key.y}.mvt", b => bytes = b,
                () => generation == this.generation && buildings.ContainsKey(key));
            if (generation != this.generation || !buildings.TryGetValue(key, out var existing) || existing != null) yield break;
            if (bytes == null)
            {
                buildings.Remove(key);
                TryAgainSoon();
                yield break;
            }
            List<Mvt.Building> found;
            int extent;
            try { (found, extent) = Mvt.Buildings(bytes); }
            catch (Exception e)
            {
                Debug.LogWarning($"HOLOLOCO buildings {key}: {e.Message}");
                yield break;
            }
            var (minX, minY, size) = TileBounds(key.x, key.y, 16);
            var maxY = minY + size;
            var mesh = Mvt.BuildMesh(found, p => new Vector2(
                (float)((minX + p.x / extent * size - originX) * scale),
                (float)((maxY - p.y / extent * size - originY) * scale)));
            var go = new GameObject($"buildings {key.x},{key.y}") { layer = Layer };
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = buildingMaterial;
            go.AddComponent<Cleanup>().Owned = new UnityEngine.Object[] { mesh };
            buildings[key] = go;
            PlaceBuilding(go); // flat or standing, as the others are now
        }

        /// <summary>Downloads a tile, or reads it from this phone's cache (kept for a week).</summary>
        /// <summary>Downloads under way: at most a few at once, so what's needed now isn't stuck behind old ones.</summary>
        static int downloading;
        const int MostDownloads = 6;

        static IEnumerator Fetch(string url, string cacheName, Action<byte[]> done, Func<bool> wanted = null)
        {
            var path = Path.Combine(Application.temporaryCachePath, "map", cacheName);
            if (File.Exists(path) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalDays < 7)
            {
                done(File.ReadAllBytes(path));
                yield break;
            }
            // Wait for a free slot; a tile the camera has already left behind is skipped, not downloaded.
            while (downloading >= MostDownloads)
            {
                if (wanted != null && !wanted()) yield break;
                yield return null;
            }
            if (wanted != null && !wanted()) yield break;
            downloading++;
            using var request = UnityWebRequest.Get(url);
            request.timeout = 20;
            try { yield return request.SendWebRequest(); }
            finally { downloading--; }
            if (request.result != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning($"HOLOLOCO map tile failed ({request.responseCode}): {cacheName}");
                yield break;
            }
            var data = request.downloadHandler.data;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, data);
            }
            catch (IOException)
            {
                // No room to cache: fine, it's downloaded again next time.
            }
            done(data);
        }

        /// <summary>Colours the map for a skin: the Mapbox style, buildings, ring, route and gems.</summary>
        public void SetLook(Skin skin)
        {
            var game = skin.DarkMap;
            var changed = game != GameMap;
            GameMap = game;
            // The style's own land colour where it's known (from its tiles, kept on the phone), so
            // what hasn't loaded yet and the far fog look like land, not black.
            Camera.backgroundColor = LandFor(Style) ?? skin.MapBackground;
            buildingMaterial.SetColor("_Color", skin.BuildingWall);
            buildingMaterial.SetColor("_Top", skin.BuildingTop);
            ringColour = skin.Accent;
            glowMaterial.SetColor("_Color", skin.Accent);
            if (avatarGem != null) avatarGem.SetColour(skin.Accent);
            glowMaterial.SetFloat("_DstBlend", game ? (float)UnityEngine.Rendering.BlendMode.One : (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            foreach (var r in GetComponentsInChildren<Renderer>(true))
                if (r.sharedMaterial != null && r.sharedMaterial.shader == glowMaterial.shader)
                {
                    r.sharedMaterial.SetFloat("_DstBlend", glowMaterial.GetFloat("_DstBlend"));
                    r.sharedMaterial.SetColor("_Color", glowMaterial.GetColor("_Color")); // rings re-colour themselves each frame
                }
            ColourRoute();
            if (changed) ReloadGround();
        }

        /// <summary>
        /// Level 16 (tiles about 550 m across in Austin, ground to about 2.2 km) up close; 15 (to about
        /// 4.4 km) past 1,250 m out; 14 (to about 8.8 km) past 2,600 m. It switches back a little closer
        /// in, so it doesn't flicker at the edge. Buildings only come at 16: farther out they're specks.
        /// </summary>
        void SetZoomForDistance()
        {
            var want = Zoom switch
            {
                16 => Distance > 2600f ? 14 : Distance > 1250f ? 15 : 16,
                15 => Distance > 2600f ? 14 : Distance < 1100f ? 16 : 15,
                _ => Distance < 1100f ? 16 : Distance < 2300f ? 15 : 14,
            };
            if (want == Zoom) return;
            // Zooming in: the coarser levels stay a while (LoadAround drops them after CoarseKeepSeconds).
            for (var z = Zoom; z < want; z++) levelLeftAt[z] = Time.time;
            Zoom = want;
        }

        Color? LandFor(string style)
        {
            if (landColours.TryGetValue(style, out var c)) return c;
            if (ColorUtility.TryParseHtmlString("#" + PlayerPrefs.GetString("hl.land." + style, ""), out c))
            {
                landColours[style] = c;
                return c;
            }
            return null;
        }

        /// <summary>The commonest colour in a tile (its land), from a sample of its pixels.</summary>
        static Color? LandColour(byte[] png)
        {
            var t = new Texture2D(2, 2, TextureFormat.RGB24, false);
            try
            {
                if (!t.LoadImage(png, false)) return null;
                var pixels = t.GetPixels32();
                var counts = new Dictionary<int, (int n, long r, long g, long b)>();
                for (var i = 0; i < pixels.Length; i += 7)
                {
                    var p = pixels[i];
                    var key = (p.r >> 4) << 8 | (p.g >> 4) << 4 | (p.b >> 4);
                    counts.TryGetValue(key, out var c);
                    counts[key] = (c.n + 1, c.r + p.r, c.g + p.g, c.b + p.b);
                }
                if (counts.Count == 0) return null;
                var top = counts.Values.OrderByDescending(c => c.n).First();
                return new Color(top.r / (255f * top.n), top.g / (255f * top.n), top.b / (255f * top.n));
            }
            finally
            {
                Destroy(t);
            }
        }

        /// <summary>The ground in another style: its tiles go, and the ones in view download again.</summary>
        void ReloadGround()
        {
            generation++;
            foreach (var g in ground.Values) if (g != null) Destroy(g);
            ground.Clear();
            groundSharp.Clear();
            // Buildings don't depend on the look, but their downloads in flight were from the
            // old generation and are now dropped, so let them start again too.
            foreach (var key in new List<(int, int)>(buildings.Keys))
                if (buildings[key] == null) buildings.Remove(key);
            centreTile = (-1, -1);
        }

        public void SetBuildings(bool show)
        {
            ShowBuildings = show;
            foreach (var b in buildings.Values) if (b != null) PlaceBuilding(b);
            if (show) centreTile = (-1, -1);
        }

        // ------------------------------------------------------------------ the avatar

        void BuildAvatar()
        {
            avatar = new GameObject("avatar") { layer = Layer }.transform;
            avatar.SetParent(transform, false);

            // A gem in the skin's accent for the player, a pointer showing which way they face, and a pulsing ring.
            var body = Gem.Create(new DropInfo { Id = "me", Type = "offer", Rarity = "common" }, avatar, 1.1f, Layer);
            body.Spin = 25f;
            body.SetColour(Skin.Current.Accent);
            avatarGem = body;
            Destroy(body.GetComponent<Collider>());

            var circle = RingTexture();
            // An arrowhead in front of the avatar, turned to the compass heading.
            var arrow = new GameObject("pointer") { layer = Layer };
            arrow.transform.SetParent(avatar, false);
            var arrowMesh = new Mesh();
            arrowMesh.SetVertices(new[] { new Vector3(-0.28f, 0.06f, 0.75f), new Vector3(0, 0.06f, 1.25f), new Vector3(0.28f, 0.06f, 0.75f) });
            arrowMesh.SetUVs(0, new[] { Vector2.zero, Vector2.one, Vector2.right });
            arrowMesh.SetTriangles(new[] { 0, 1, 2 }, 0);
            arrowMesh.RecalculateBounds();
            arrow.AddComponent<MeshFilter>().sharedMesh = arrowMesh;
            arrow.AddComponent<MeshRenderer>().sharedMaterial = new Material(glowMaterial) { mainTexture = Texture2D.whiteTexture };
            pointer = arrow.transform;
            var ring = Quad("ring", avatar, circle, 1f);
            ring.localPosition = new Vector3(0, 0.08f, 0);
            ring.localRotation = Quaternion.Euler(90, 0, 0);
            rings.Add(ring);
        }

        static Texture2D ringTexture;

        /// <summary>A soft white circle outline, tinted by the material: the map's pulse and the AR ring.</summary>
        public static Texture2D RingTexture()
        {
            if (ringTexture == null) ringTexture = MakeRing();
            return ringTexture;
        }

        static Texture2D MakeRing()
        {
            const int size = 256;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[size * size];
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var dx = (x + 0.5f) / size * 2f - 1f;
                var dy = (y + 0.5f) / size * 2f - 1f;
                var r = Mathf.Sqrt(dx * dx + dy * dy);
                // A ring near the edge, about 3% of the radius wide, with soft sides.
                var a = Mathf.Clamp01(1f - Mathf.Abs(r - 0.95f) / 0.03f);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255));
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            return texture;
        }

        Transform Quad(string name, Transform parent, Texture texture, float size)
        {
            var go = new GameObject(name) { layer = Layer };
            go.transform.SetParent(parent, false);
            var mesh = new Mesh();
            var h = size / 2f;
            mesh.SetVertices(new[] { new Vector3(-h, -h, 0), new Vector3(-h, h, 0), new Vector3(h, h, 0), new Vector3(h, -h, 0) });
            mesh.SetUVs(0, new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) });
            mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
            mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var material = new Material(glowMaterial) { mainTexture = texture };
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            go.transform.localRotation = Quaternion.Euler(90, 0, 0);
            return go.transform;
        }

        /// <summary>Frees a tile's mesh, material and texture with it.</summary>
        class Cleanup : MonoBehaviour
        {
            public UnityEngine.Object[] Owned;
            void OnDestroy()
            {
                if (Owned == null) return;
                foreach (var o in Owned) if (o != null) Destroy(o);
            }
        }
    }
}
