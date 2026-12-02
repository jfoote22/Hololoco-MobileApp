// The AR encounter. The item's own 3D model stands on the ground in the real world, on
// a ring in its rarity colour. It is placed once, in world space, and never moved after
// that: AR tracking moves the camera as the player walks, and the item stays put.
//
// This file decides where it goes. What it looks like (the ring, the beam, sparkles, and
// how it appears, gets taken and goes) is a pickup prefab per kind and rarity, chosen by
// the Pickup Catalog: see Pickup.cs, PickupCatalog.cs and Assets/Hololoco/Pickups.
//
//   A first find   (Open in AR on the map) goes where it is on the map. Its direction and
//                  distance come from GPS, turned into the AR world with the compass, and
//                  a beam of light rises from it so it can be spotted from afar. When it's
//                  closer than GPS can be wrong (indoors that's 10 m or more), it goes
//                  right in front of the player instead. (ARCore Geospatial, in
//                  Scripts/Later, will make this precise once there's an ARCore key.)
//   Scan           (the middle button) shows every pin within the player's sight (the
//                  map's pulsing ring) at once, one item for each pin. Those close enough
//                  to capture stand at their spot, placed once like a first find; several
//                  within GPS error of the player stand side by side in front. The rest are
//                  beams of light in their direction, 15 to 30 m off, that keep their
//                  bearing as the player walks and become the item itself once it's close.
//   Anything else  (the bag's View in AR, or See it in AR on your own or collected drops)
//                  goes right in front of the player.
//
// First it waits a moment for AR tracking, the floor and (from the map) the compass,
// asking the player to point the phone at the ground a few steps ahead.

using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace Hololoco
{
    public class Encounter : MonoBehaviour
    {
        public Camera Camera;
        public ARSession Session;
        public ARPlaneManager Planes;
        public Location Location;
        [Tooltip("Which pickup prefab each drop gets. Empty: loaded from Resources.")]
        public PickupCatalog Catalog;

        /// <summary>How far ahead an item goes when it's placed in front of the player.</summary>
        const float FrontDistance = 1.6f;
        /// <summary>Where the floor is assumed to be, below the phone, when no floor has been found.</summary>
        const float EyeToFloor = 1.3f;
        /// <summary>Farther than this, it's brought in to this distance (same direction) so it can be seen.</summary>
        const float Farthest = 30f;
        /// <summary>A pin out of reach is a beam this far off: a quarter of its real distance, kept within these.</summary>
        const float BeamNearest = 15f, BeamFarthest = 30f;

        /// <summary>The item on show, or while scanning, the one the player picked.</summary>
        Pickup pickup;
        DropInfo drop;
        int run;
        Vector3 lastLogged;
        // From getting ready: the floor's height, and which way north is in the AR world.
        float? readyFloor;
        float readyNorth;
        int readyNorthCount;

        public bool Showing => pickup != null || Finding || Scanning;
        /// <summary>Getting ready: waiting for AR tracking, the floor and (from the map) the compass.</summary>
        public bool Finding { get; private set; }
        /// <summary>What to tell the player while finding.</summary>
        public string FindingWords { get; private set; } = "Starting the camera…";
        /// <summary>Where the item stands in the world, once it's placed.</summary>
        public Vector3? Position => pickup != null ? pickup.transform.position : null;
        /// <summary>The item on show, once it's placed (for the companion to fetch).</summary>
        public Pickup Placed => pickup;

        /// <summary>Whether a collider belongs to the drop on show (for tap to capture).</summary>
        public bool IsPart(Collider c) => pickup != null && c != null && c.transform.IsChildOf(pickup.transform);

        /// <summary>Shows a drop: at its place on the map (atItsSpot), or right in front of the player.</summary>
        public IEnumerator Show(DropInfo shown, bool atItsSpot)
        {
            Clear();
            var mine = run;
            drop = shown;
            yield return GetReady(atItsSpot, mine);
            if (mine != run) yield break;

            // Place it, once.
            var offset = atItsSpot && Location != null && Location.HasFix
                ? Geo.Offset(Location.Lat, Location.Lng, drop.Lat, drop.Lng)
                : Vector2.zero;
            var front = 0;
            var spot = Place(offset, ref front, out var how);

            if (Catalog == null) Catalog = PickupCatalog.Load();
            var prefab = Catalog != null ? Catalog.PrefabFor(drop) : null;
            if (prefab == null)
            {
                Debug.LogError("HOLOLOCO no pickup prefab: run Hololoco > Make Pickup Prefabs");
                Finding = false;
                yield break;
            }
            var cam = Camera.transform;
            pickup = Instantiate(prefab, spot, Facing(spot));
            pickup.name = $"encounter ({prefab.name})";
            pickup.Setup(drop, Camera);
            Finding = false;
            lastLogged = cam.position;
            Debug.Log($"HOLOLOCO AR placed {how}, {Vector3.Distance(spot, cam.position):0.0} m from the camera, " +
                      $"{(readyFloor != null ? "on the floor" : "floor not found")}; camera at {cam.position:F2}, tracking {ARSession.state}; looks like {prefab.name}");
            yield return pickup.Reveal(drop);
        }

        /// <summary>For the bag's "View in AR": the item itself, right in front of the player.</summary>
        public IEnumerator ShowItem(JToken shown)
        {
            yield return Show(new DropInfo
            {
                Id = "item", Type = (string)shown.At("type") ?? "object", Rarity = (string)shown.At("offer").At("rarity"),
                Found = FoundInfo.From(shown.At("found")), Size = 1.2f, Json = shown,
            }, false);
        }

        /// <summary>
        /// Waits for AR tracking, then for the floor and, when it's needed, a good number of
        /// compass readings. Leaves them in readyFloor and readyNorth.
        /// </summary>
        IEnumerator GetReady(bool needNorth, int mine)
        {
            Finding = true;
            if (Planes != null) Planes.requestedDetectionMode = PlaneDetectionMode.Horizontal;

            // 1. AR tracking: the camera has to follow the phone before anything goes in the world.
            FindingWords = "Starting the camera…";
            var started = Time.time;
            while (!Tracking() && Time.time - started < 8f)
            {
                yield return null;
                if (mine != run) yield break;
            }
            if (!Tracking()) Debug.Log($"HOLOLOCO AR not tracking after 8 s ({ARSession.state}, {ARSession.notTrackingReason}); placing anyway");

            // 2. The floor, and which way north is in the AR world. Both come quickest with
            // the phone pointed at the ground a few steps ahead.
            FindingWords = "Point your phone at the ground a few steps ahead";
            var norths = new List<float>();
            float? floor = null;
            started = Time.time;
            var wait = needNorth ? 6f : 2.5f;
            while (Time.time - started < wait)
            {
                floor = FloorHeight();
                if (needNorth) SampleNorth(norths);
                var ready = floor != null && (!needNorth || norths.Count >= 20);
                if (ready && Time.time - started > 0.5f) break;
                yield return null;
                if (mine != run) yield break;
            }
            readyFloor = floor;
            readyNorthCount = norths.Count;
            readyNorth = norths.Count > 0 ? MeanAngle(norths) : Mathf.DeltaAngle(0f, Yaw(Camera.transform) - Input.compass.trueHeading);
        }

        /// <summary>
        /// Where something goes, from its offset from the player in metres east (x) and north
        /// (y). Closer than GPS can be wrong, it goes in front: straight ahead for the first,
        /// then to the right, the left, further right… for any more (`front` counts them).
        /// </summary>
        Vector3 Place(Vector2 offset, ref int front, out string how)
        {
            var cam = Camera.transform;
            // GPS can be this far out (indoors, ±10 m is normal). A drop closer than that could
            // be in any direction, so it goes in front: "it's right around here" is all GPS knows.
            var unsure = Location != null ? Mathf.Max(Location.Accuracy, 5f) * 1.5f : float.MaxValue;
            Vector3 spot;
            if (offset.magnitude > unsure)
            {
                var flat = Flat(offset);
                if (flat.magnitude > Farthest) flat *= Farthest / flat.magnitude;
                spot = cam.position + flat;
                how = $"at its spot: {offset.x:0.0} m east, {offset.y:0.0} m north (GPS ±{Location.Accuracy:0} m, {readyNorthCount} compass readings)";
            }
            else
            {
                var i = front++;
                var side = (i + 1) / 2 * (i % 2 == 1 ? 1 : -1);
                spot = cam.position + Quaternion.Euler(0f, side * 28f, 0f) * Ahead() * (FrontDistance + 0.25f * Mathf.Abs(side));
                how = offset == Vector2.zero ? "in front" : $"in front (its spot is {offset.magnitude:0.0} m away, within GPS error of {unsure:0} m)";
            }
            spot.y = (FloorHeight() ?? readyFloor) ?? cam.position.y - EyeToFloor;
            return spot;
        }

        /// <summary>Metres east and north, as a flat direction in the AR world.</summary>
        Vector3 Flat(Vector2 offset)
        {
            var north = Quaternion.Euler(0f, readyNorth, 0f) * Vector3.forward;
            var east = Quaternion.Euler(0f, readyNorth + 90f, 0f) * Vector3.forward;
            return east * offset.x + north * offset.y;
        }

        // ================================================================ scanning

        /// <summary>A pin for Scan to show: the item for it, and where it is from the player.</summary>
        public struct ScanWant
        {
            public string Key;
            public DropInfo Drop;
            /// <summary>Close enough to capture: it stands at its spot. Otherwise it's a beam.</summary>
            public bool Near;
            /// <summary>Metres east (x) and north (y) from the player.</summary>
            public Vector2 Offset;
        }

        class Scanned
        {
            public DropInfo Drop;
            public Pickup Pickup;
            /// <summary>Standing at its spot, placed once. Otherwise a beam that keeps its bearing.</summary>
            public bool Standing;
            public Vector2 Offset;
        }

        readonly Dictionary<string, Scanned> scanned = new();
        /// <summary>Where each pin's item stood, so the next thing there stands in the same place.</summary>
        readonly Dictionary<string, Vector3> stoodAt = new();
        int frontCount;

        public bool Scanning { get; private set; }
        /// <summary>The pin the player picked while scanning, or null.</summary>
        public string SelectedKey { get; private set; }
        public int ScanCount => scanned.Count;
        public int StandingCount => scanned.Values.Count(s => s.Standing);

        /// <summary>Gets ready for Scan: tracking, the floor and north. UpdateScan then says what to show.</summary>
        public IEnumerator StartScan()
        {
            Clear();
            var mine = run;
            yield return GetReady(true, mine);
            if (mine != run) yield break;
            if (Catalog == null) Catalog = PickupCatalog.Load();
            if (Catalog == null) Debug.LogError("HOLOLOCO no pickup catalog: run Hololoco > Make Pickup Prefabs");
            Finding = false;
            Scanning = true;
            lastLogged = Camera.transform.position;
            Debug.Log($"HOLOLOCO scan ready: {(readyFloor != null ? "on the floor" : "floor not found")}, {readyNorthCount} compass readings");
        }

        /// <summary>
        /// What Scan shows now, one entry per pin. New pins appear; a beam that's come close
        /// enough becomes the item; a pin with another thing chosen swaps it in place; pins
        /// no longer wanted go. Something standing stays standing, wherever the player walks.
        /// </summary>
        public void UpdateScan(IReadOnlyList<ScanWant> wants)
        {
            if (!Scanning || Catalog == null) return;
            var wanted = new HashSet<string>();
            foreach (var want in wants)
            {
                wanted.Add(want.Key);
                scanned.TryGetValue(want.Key, out var s);
                if (s != null && !s.Standing && want.Near)
                {
                    Forget(want.Key);
                    s = null;
                }
                if (s == null)
                {
                    var made = want.Near ? Stand(want.Key, want.Drop, want.Offset) : MakeBeam(want.Drop);
                    if (made == null) continue;
                    scanned[want.Key] = new Scanned { Drop = want.Drop, Pickup = made, Standing = want.Near, Offset = want.Offset };
                    if (want.Key == SelectedKey) Select(want.Key);
                    Debug.Log($"HOLOLOCO scan: {(want.Near ? "standing" : "beam")} for {want.Drop.Title}, {want.Offset.magnitude:0} m off");
                    continue;
                }
                s.Offset = want.Offset;
                if (s.Drop.Id == want.Drop.Id && s.Drop.ItemId == want.Drop.ItemId)
                {
                    // The same thing, as the latest fetch has it.
                    s.Drop = want.Drop;
                    if (want.Key == SelectedKey) drop = want.Drop;
                    continue;
                }
                // Another thing at that pin: chosen from its list, or the next after a capture.
                var at = s.Pickup != null ? s.Pickup.transform.position : stoodAt.GetValueOrDefault(want.Key);
                if (s.Pickup != null) Destroy(s.Pickup.gameObject);
                s.Drop = want.Drop;
                s.Pickup = s.Standing ? Make(want.Drop, at, true) : MakeBeam(want.Drop);
                if (want.Key == SelectedKey) Select(want.Key);
            }
            foreach (var key in scanned.Keys.Where(k => !wanted.Contains(k)).ToList()) Forget(key);
        }

        /// <summary>Picks a pin (or none): Position, Placed, IsPart and Captured then mean its item.</summary>
        public void Select(string key)
        {
            var s = key != null ? scanned.GetValueOrDefault(key) : null;
            SelectedKey = s != null ? key : null;
            pickup = s?.Pickup;
            drop = s?.Drop;
        }

        /// <summary>Which pin a tapped collider belongs to, if any.</summary>
        public string KeyAt(Collider c)
        {
            if (c == null) return null;
            foreach (var pair in scanned)
                if (pair.Value.Pickup != null && c.transform.IsChildOf(pair.Value.Pickup.transform)) return pair.Key;
            return null;
        }

        public bool Has(string key) => key != null && scanned.ContainsKey(key);
        public bool IsStanding(string key) => key != null && scanned.TryGetValue(key, out var s) && s.Standing;
        public DropInfo ScannedDrop(string key) => key != null && scanned.TryGetValue(key, out var s) ? s.Drop : null;

        /// <summary>
        /// How far the picked pin really is, when its beam stands in for it (a beam is drawn
        /// nearer than it is). Null for something standing: the AR world's distance is right.
        /// </summary>
        public float? SelectedMetres => SelectedKey != null && scanned.TryGetValue(SelectedKey, out var s) && !s.Standing
            ? s.Offset.magnitude
            : null;

        /// <summary>Takes a pin's item away (captured, or no longer wanted).</summary>
        public void Forget(string key)
        {
            if (!scanned.TryGetValue(key, out var s)) return;
            if (s.Pickup != null)
            {
                if (pickup == s.Pickup) pickup = null;
                Destroy(s.Pickup.gameObject);
            }
            scanned.Remove(key);
        }

        Pickup Stand(string key, DropInfo d, Vector2 offset)
        {
            if (!stoodAt.TryGetValue(key, out var spot))
            {
                spot = Place(offset, ref frontCount, out var how);
                stoodAt[key] = spot;
                Debug.Log($"HOLOLOCO scan placed {d.Title} {how}, {Vector3.Distance(spot, Camera.transform.position):0.0} m from the camera");
            }
            return Make(d, spot, true);
        }

        Pickup MakeBeam(DropInfo d) => Make(d, BeamSpot(Vector2.zero), false);

        Pickup Make(DropInfo d, Vector3 spot, bool standing)
        {
            var prefab = Catalog != null ? Catalog.PrefabFor(d) : null;
            if (prefab == null) return null;
            var made = Instantiate(prefab, spot, Facing(spot));
            made.name = $"scan {(standing ? "item" : "beam")} ({prefab.name})";
            made.Setup(d, Camera);
            if (standing) made.StartCoroutine(made.Reveal(d));
            else made.AsBeam();
            return made;
        }

        /// <summary>Where a pin's beam stands: in its direction, a quarter of its distance off, within 15 to 30 m.</summary>
        Vector3 BeamSpot(Vector2 offset)
        {
            var cam = Camera.transform;
            var flat = Flat(offset);
            var direction = flat.sqrMagnitude > 0.01f ? flat.normalized : Ahead();
            var spot = cam.position + direction * Mathf.Clamp(offset.magnitude / 4f, BeamNearest, BeamFarthest);
            spot.y = readyFloor ?? cam.position.y - EyeToFloor;
            return spot;
        }

        // ================================================================

        /// <summary>AR is tracking and has moved the camera (it starts exactly at the origin).</summary>
        bool Tracking() => ARSession.state == ARSessionState.SessionTracking
                           && (Camera.transform.localPosition != Vector3.zero || Camera.transform.localRotation != Quaternion.identity);

        /// <summary>The height of the lowest horizontal surface well below the phone: the floor or the ground.</summary>
        float? FloorHeight()
        {
            if (Planes == null) return null;
            float? floor = null;
            var eye = Camera.transform.position.y;
            foreach (var plane in Planes.trackables)
            {
                if (plane.alignment != PlaneAlignment.HorizontalUp || plane.trackingState != TrackingState.Tracking) continue;
                var y = plane.transform.position.y;
                if (eye - y < 0.5f) continue; // a table or a shelf, not the floor
                if (floor == null || y < floor) floor = y;
            }
            return floor;
        }

        /// <summary>
        /// One reading of which way north is in the AR world: the camera's heading in the AR
        /// world minus its compass heading. The compass reads the way the top of the phone
        /// points, which matches the camera only with the phone tilted back (camera looking
        /// down); upright or face down it's unreliable, so those moments are skipped.
        /// </summary>
        void SampleNorth(List<float> norths)
        {
            if (!Input.compass.enabled) Input.compass.enabled = true;
            if (Input.compass.timestamp <= 0) return;
            var cam = Camera.transform;
            var fromDown = Vector3.Angle(cam.forward, Vector3.down);
            if (fromDown < 10f || fromDown > 75f) return;
            norths.Add(Mathf.DeltaAngle(0f, Yaw(cam) - Input.compass.trueHeading));
        }

        static float Yaw(Transform t) => Mathf.Atan2(t.forward.x, t.forward.z) * Mathf.Rad2Deg;

        static float MeanAngle(List<float> angles)
        {
            float s = 0, c = 0;
            foreach (var a in angles)
            {
                s += Mathf.Sin(a * Mathf.Deg2Rad);
                c += Mathf.Cos(a * Mathf.Deg2Rad);
            }
            return Mathf.Atan2(s, c) * Mathf.Rad2Deg;
        }

        Vector3 Ahead()
        {
            var cam = Camera.transform;
            var ahead = Vector3.ProjectOnPlane(cam.forward, Vector3.up);
            if (ahead.sqrMagnitude < 0.01f) ahead = Vector3.ProjectOnPlane(cam.up, Vector3.up);
            return ahead.normalized;
        }

        /// <summary>Turned to face the player.</summary>
        Quaternion Facing(Vector3 position)
        {
            var toPlayer = Vector3.ProjectOnPlane(Camera.transform.position - position, Vector3.up);
            return toPlayer.sqrMagnitude > 0.01f ? Quaternion.LookRotation(toPlayer.normalized, Vector3.up) : Quaternion.identity;
        }

        /// <summary>The capture: the item shrinks toward the camera, into the bag, and the ring fades.</summary>
        public IEnumerator Captured(JToken captured)
        {
            if (pickup != null) yield return pickup.Take();
        }

        /// <summary>Leaving it: the item sinks into its ring and fades away.</summary>
        public IEnumerator Left()
        {
            if (pickup != null) yield return pickup.Leave();
            Clear();
        }

        void Update()
        {
            // Beams keep their bearing and distance as the player walks.
            if (Scanning)
                foreach (var s in scanned.Values)
                    if (!s.Standing && s.Pickup != null) s.Pickup.transform.position = BeamSpot(s.Offset);

            // For testing on the phone: the camera should move as the player walks while the
            // item's position stays the same.
            if (pickup != null && Vector3.Distance(Camera.transform.position, lastLogged) > 0.75f)
            {
                lastLogged = Camera.transform.position;
                var at = pickup.transform.position;
                Debug.Log($"HOLOLOCO AR camera {lastLogged:F2}, item {at:F2}, {Vector3.Distance(lastLogged, at):0.0} m apart");
            }
        }

        public void Clear()
        {
            run++;
            foreach (var s in scanned.Values)
                if (s.Pickup != null) Destroy(s.Pickup.gameObject);
            var wasScanned = scanned.Values.Any(s => s.Pickup == pickup);
            scanned.Clear();
            stoodAt.Clear();
            frontCount = 0;
            Scanning = false;
            SelectedKey = null;
            if (pickup != null && !wasScanned) Destroy(pickup.gameObject);
            pickup = null;
            drop = null;
            Finding = false;
        }
    }
}
