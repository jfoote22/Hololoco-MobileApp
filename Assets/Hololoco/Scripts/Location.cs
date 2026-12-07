// The phone's GPS position and compass heading, after asking for permission.

using System;
using System.Collections;
using UnityEngine;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace Hololoco
{
    public class Location : MonoBehaviour
    {
        public double Lat, Lng;
        public float Accuracy = 9999f;
        public float Heading;
        public bool Denied;

        /// <summary>
        /// True while the position comes from a mock-location app (Android's developer option).
        /// The server refuses captures, pickups and drops made with one, except for a tester
        /// in test mode.
        /// </summary>
        public bool Mocked { get; private set; }

        /// <summary>
        /// True once Lat and Lng hold a real reading. It is set only after they are copied, so a
        /// script that runs before this one in a frame never reads the 0, 0 they start at.
        /// </summary>
        public bool HasFix { get; private set; }

        float mockCheckedAt = -999f;

        IEnumerator Start()
        {
#if UNITY_ANDROID
            if (!Permission.HasUserAuthorizedPermission(Permission.FineLocation))
            {
                Permission.RequestUserPermission(Permission.FineLocation);
                var waited = 0f;
                while (!Permission.HasUserAuthorizedPermission(Permission.FineLocation) && waited < 30f)
                {
                    waited += 0.5f;
                    yield return new WaitForSeconds(0.5f);
                }
                if (!Permission.HasUserAuthorizedPermission(Permission.FineLocation))
                {
                    Denied = true;
                    yield break;
                }
            }
#endif
            Input.compass.enabled = true;
            Input.location.Start(5f, 2f);
            yield break;
        }

        void Update()
        {
            if (Input.location.status != LocationServiceStatus.Running || Input.location.lastData.timestamp <= 0)
            {
                HasFix = false;
                return;
            }
            var data = Input.location.lastData;
            Lat = data.latitude;
            Lng = data.longitude;
            Accuracy = data.horizontalAccuracy;
            Heading = Input.compass.trueHeading;
            HasFix = true;
            if (Time.unscaledTime - mockCheckedAt > 2f)
            {
                mockCheckedAt = Time.unscaledTime;
                var mocked = ReadMocked();
                if (mocked != Mocked) Debug.Log($"HOLOLOCO mock location {(mocked ? "on" : "off")}");
                Mocked = mocked;
            }
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        AndroidJavaObject locationManager;
        int sdk;

        /// <summary>
        /// Whether the newest position Android has from any of its providers came from a mock
        /// provider. Unity's own reading doesn't say, so this asks the LocationManager.
        /// </summary>
        bool ReadMocked()
        {
            try
            {
                if (locationManager == null)
                {
                    using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                    using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                    locationManager = activity.Call<AndroidJavaObject>("getSystemService", "location");
                    using var version = new AndroidJavaClass("android.os.Build$VERSION");
                    sdk = version.GetStatic<int>("SDK_INT");
                }
                AndroidJavaObject newest = null;
                long newestAt = long.MinValue;
                foreach (var provider in new[] { "gps", "fused", "network" })
                {
                    AndroidJavaObject fix;
                    try { fix = locationManager.Call<AndroidJavaObject>("getLastKnownLocation", provider); }
                    catch (Exception) { continue; } // a provider this phone doesn't have
                    if (fix == null) continue;
                    var at = fix.Call<long>("getElapsedRealtimeNanos");
                    if (at > newestAt)
                    {
                        newest?.Dispose();
                        newest = fix;
                        newestAt = at;
                    }
                    else fix.Dispose();
                }
                if (newest == null) return false;
                var mocked = newest.Call<bool>(sdk >= 31 ? "isMock" : "isFromMockProvider");
                newest.Dispose();
                return mocked;
            }
            catch (Exception e)
            {
                if (!mockCheckFailed) Debug.LogWarning($"HOLOLOCO couldn't check for a mock location: {e.Message}");
                mockCheckFailed = true;
                return false;
            }
        }

        bool mockCheckFailed;
#elif UNITY_IOS && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")]
        static extern bool HololocoLocationMocked();

        /// <summary>iOS 15+ says when a location is simulated by software (Plugins/iOS/HololocoNative.mm).</summary>
        bool ReadMocked() => HololocoLocationMocked();
#else
        bool ReadMocked() => false;
#endif
    }

    public static class Geo
    {
        const double EarthRadius = 6371008.8;

        static double Rad(double degrees) => degrees * Math.PI / 180.0;

        public static float Distance(double lat1, double lng1, double lat2, double lng2)
        {
            var dLat = Rad(lat2 - lat1);
            var dLng = Rad(lng2 - lng1);
            var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                    + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
            return (float)(2 * EarthRadius * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a)));
        }

        /// <summary>Metres east (x) and north (y) from the first point to the second.</summary>
        public static Vector2 Offset(double lat1, double lng1, double lat2, double lng2)
        {
            var north = Rad(lat2 - lat1) * EarthRadius;
            var east = Rad(lng2 - lng1) * EarthRadius * Math.Cos(Rad(lat1));
            return new Vector2((float)east, (float)north);
        }
    }
}
