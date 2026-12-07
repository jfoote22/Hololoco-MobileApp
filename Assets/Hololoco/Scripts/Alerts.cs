// Nearby alerts while the app is closed. On Android, Plugins/Android/HololocoAlerts.java; on
// iPhone, Plugins/iOS/HololocoAlerts.mm. Both work the same way, on the phone:
//
//   * The places where you hold coupons (their counter cards, or where you found them) are
//     watched by the phone itself. Walking near one: "Your free dessert is 2 minutes away".
//   * Every few hours the phone asks for new deals near a rough spot (to about a kilometre).
//
// Off until the player turns it on in Me (it needs location "all the time", which the
// privacy screen explains). Nothing about where you are is kept by Hololoco.

using System;
using System.Linq;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Hololoco
{
    public static class Alerts
    {
        const string Key = "hl.closedAlerts";

        public static bool On => PlayerPrefs.GetInt(Key, 0) == 1;

#if UNITY_IOS && !UNITY_EDITOR
        [DllImport("__Internal")] static extern void HololocoAlertsConfigure(string url, string key);
        [DllImport("__Internal")] static extern void HololocoAlertsRequest();
        [DllImport("__Internal")] static extern void HololocoAlertsSetPlaces(string json);
        [DllImport("__Internal")] static extern void HololocoAlertsStop();
        [DllImport("__Internal")] static extern bool HololocoAlertsAllowed();
#endif

#if UNITY_ANDROID && !UNITY_EDITOR
        static void Java(string method, params object[] args)
        {
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var alerts = new AndroidJavaClass("com.hololoco.plugin.HololocoAlerts");
            var withContext = new object[args.Length + 1];
            withContext[0] = activity;
            Array.Copy(args, 0, withContext, 1, args.Length);
            alerts.CallStatic(method, withContext);
        }

        static bool JavaBool(string method)
        {
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var alerts = new AndroidJavaClass("com.hololoco.plugin.HololocoAlerts");
            return alerts.CallStatic<bool>(method, activity);
        }
#endif

        /// <summary>Turns alerts on (asking for what they need) or off.</summary>
        public static void Turn(bool on)
        {
            PlayerPrefs.SetInt(Key, on ? 1 : 0);
            PlayerPrefs.Save();
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (on)
                {
                    Java("configure", Config.SupabaseUrl, Config.Key);
                    Java("requestNotifications");
                    Java("requestBackgroundLocation");
                    Java("setDealsCheck", true);
                }
                else Java("stop");
#elif UNITY_IOS && !UNITY_EDITOR
                if (on)
                {
                    HololocoAlertsConfigure(Config.SupabaseUrl, Config.Key);
                    HololocoAlertsRequest();
                }
                else HololocoAlertsStop();
#endif
            }
            catch (Exception e)
            {
                Debug.LogWarning($"HOLOLOCO alerts: {e.Message}");
            }
        }

        /// <summary>At start, when they're on: picks up again without asking for anything.</summary>
        public static void Resume()
        {
            if (!On) return;
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                Java("configure", Config.SupabaseUrl, Config.Key);
                Java("setDealsCheck", true);
#elif UNITY_IOS && !UNITY_EDITOR
                HololocoAlertsConfigure(Config.SupabaseUrl, Config.Key);
#endif
            }
            catch (Exception e)
            {
                Debug.LogWarning($"HOLOLOCO alerts: {e.Message}");
            }
        }

        /// <summary>
        /// Whether the phone lets them work: notifications allowed, and location all the time.
        /// Null where there are none (the editor).
        /// </summary>
        public static bool? Allowed()
        {
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return JavaBool("canNotify") && JavaBool("hasBackgroundLocation");
#elif UNITY_IOS && !UNITY_EDITOR
                return HololocoAlertsAllowed();
#endif
            }
            catch (Exception e)
            {
                Debug.LogWarning($"HOLOLOCO alerts: {e.Message}");
            }
            return null;
        }

        /// <summary>
        /// The places to watch, from the bag: each coupon held, at its business's counter cards
        /// (or where it was found), nearest first. Called whenever the bag is fetched.
        /// </summary>
        public static void SetCoupons(JArray bag, double lat, double lng)
        {
            if (!On || bag == null) return;
            var places = new JArray();
            foreach (var item in bag)
            {
                if ((string)item["kind"] != "offer" || (string)item["status"] != "held") continue;
                if ((string)item["passOn"] == "give") continue;
                var drop = item["drop"];
                var what = (string)drop.At("offer").At("savings") ?? (string)item["title"];
                var business = (string)drop.At("owner").At("name") ?? "the business";
                var spots = item["counters"] is JArray counters && counters.Count > 0
                    ? counters.Select(c => ((double)c["lat"], (double)c["lng"])).ToList()
                    : drop.At("placement") is JObject p && p["lat"] != null
                        ? new System.Collections.Generic.List<(double, double)> { ((double)p["lat"], (double)p["lng"]) }
                        : new System.Collections.Generic.List<(double, double)>();
                var n = 0;
                foreach (var (plat, plng) in spots)
                    places.Add(new JObject
                    {
                        ["id"] = $"{(string)item["id"]}:{n++}",
                        ["lat"] = plat,
                        ["lng"] = plng,
                        ["title"] = $"Your {what} is 2 minutes away",
                        ["text"] = $"At {business}. Open Hololoco and scan the counter card to redeem it.",
                        ["d"] = Geo.Distance(lat, lng, plat, plng),
                    });
            }
            var nearest = new JArray(places.OrderBy(p => (float)p["d"]).Take(90));
            var json = nearest.ToString(Newtonsoft.Json.Formatting.None);
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                Java("setPlaces", json);
#elif UNITY_IOS && !UNITY_EDITOR
                HololocoAlertsSetPlaces(json);
#endif
            }
            catch (Exception e)
            {
                Debug.LogWarning($"HOLOLOCO alerts: {e.Message}");
            }
        }
    }
}
