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
//   Anything else  (the bag's View in AR, or See it in AR on your own or collected drops)
//                  goes right in front of the player.
//
// First it waits a moment for AR tracking, the floor and (from the map) the compass,
// asking the player to point the phone at the ground a few steps ahead.

using System.Collections;
using System.Collections.Generic;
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

        Pickup pickup;
        DropInfo drop;
        int run;
        Vector3 lastLogged;

        public bool Showing => pickup != null || Finding;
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
            var wait = atItsSpot ? 6f : 2.5f;
            while (Time.time - started < wait)
            {
                floor = FloorHeight();
                if (atItsSpot) SampleNorth(norths);
                var ready = floor != null && (!atItsSpot || norths.Count >= 20);
                if (ready && Time.time - started > 0.5f) break;
                yield return null;
                if (mine != run) yield break;
            }

            // 3. Place it, once.
            var cam = Camera.transform;
            Vector3 spot;
            string how;
            var offset = atItsSpot && Location != null && Location.HasFix
                ? Geo.Offset(Location.Lat, Location.Lng, drop.Lat, drop.Lng)
                : Vector2.zero;
            // GPS can be this far out (indoors, ±10 m is normal). A drop closer than that could
            // be in any direction, so it goes in front: "it's right around here" is all GPS knows.
            var unsure = Location != null ? Mathf.Max(Location.Accuracy, 5f) * 1.5f : float.MaxValue;
            if (atItsSpot && offset.magnitude > unsure)
            {
                var northYaw = norths.Count > 0 ? MeanAngle(norths) : Mathf.DeltaAngle(0f, Yaw(cam) - Input.compass.trueHeading);
                var north = Quaternion.Euler(0f, northYaw, 0f) * Vector3.forward;
                var east = Quaternion.Euler(0f, northYaw + 90f, 0f) * Vector3.forward;
                var flat = east * offset.x + north * offset.y;
                if (flat.magnitude > Farthest) flat *= Farthest / flat.magnitude;
                spot = cam.position + flat;
                how = $"at its spot: {offset.x:0.0} m east, {offset.y:0.0} m north (GPS ±{Location.Accuracy:0} m, {norths.Count} compass readings)";
            }
            else
            {
                spot = cam.position + Ahead() * FrontDistance;
                how = atItsSpot ? $"in front (its spot is {offset.magnitude:0.0} m away, within GPS error of {unsure:0} m)" : "in front";
            }
            spot.y = floor ?? cam.position.y - EyeToFloor;

            if (Catalog == null) Catalog = PickupCatalog.Load();
            var prefab = Catalog != null ? Catalog.PrefabFor(drop) : null;
            if (prefab == null)
            {
                Debug.LogError("HOLOLOCO no pickup prefab: run Hololoco > Make Pickup Prefabs");
                Finding = false;
                yield break;
            }
            pickup = Instantiate(prefab, spot, Facing(spot));
            pickup.name = $"encounter ({prefab.name})";
            pickup.Setup(drop, Camera);
            Finding = false;
            lastLogged = cam.position;
            Debug.Log($"HOLOLOCO AR placed {how}, {Vector3.Distance(spot, cam.position):0.0} m from the camera, " +
                      $"{(floor != null ? "on the floor" : "floor not found")}; camera at {cam.position:F2}, tracking {ARSession.state}; looks like {prefab.name}");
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
            if (pickup != null) Destroy(pickup.gameObject);
            pickup = null;
            Finding = false;
        }
    }
}
