// How someone arrived: from a counter card.
//
//   * A counter card's link (hololoco://c/<code>, or https://www.hololoco.com/c/<code> on a
//     phone with the app) opens the app. The code is kept for a few minutes, so tapping
//     Redeem on a coupon from that business redeems it without scanning again.
//   * An install from a counter card's Google Play link: Play hands the app the link's
//     referrer (counter=<code>) once, and the app counts the install for that business.
//   * A friend's share link, before the app was installed: the web page's Download button copies
//     the link, and the first time the app opens it looks for one on the clipboard, once.

using System;
using System.Collections;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Hololoco
{
    public static class Arrival
    {
        static string pending;
        static float pendingAt = -999f;

        /// <summary>A counter card opened in the last five minutes, or null.</summary>
        public static string PendingCounter
        {
            get => pending != null && Time.realtimeSinceStartup - pendingAt < 300f ? pending : null;
            set
            {
                pending = value;
                pendingAt = Time.realtimeSinceStartup;
            }
        }

        /// <summary>Raised when a counter card's link opens the app.</summary>
        public static event Action<string> CounterOpened;

        /// <summary>Raised when a friend's share link (hololoco.com/s/<code>) opens the app.</summary>
        public static event Action<string> ShareOpened;

        /// <summary>The 8-character share code in a share link, or null.</summary>
        public static string ShareCode(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var clean = Regex.Replace(text.Trim().ToLowerInvariant(), "[?#].*$", "");
            var m = Regex.Match(clean, @"^(?:https?://(?:www\.)?hololoco\.com/s/|hololoco://s/)([a-z2-9]{8})/*$");
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>A random id for this phone, for counting installs once. Not tied to the person.</summary>
        public static string DeviceId
        {
            get
            {
                var id = PlayerPrefs.GetString("hl.device", "");
                if (id.Length >= 8) return id;
                id = Guid.NewGuid().ToString("N");
                PlayerPrefs.SetString("hl.device", id);
                PlayerPrefs.Save();
                return id;
            }
        }

        /// <summary>The 8-character counter code in a QR code's text or a link, or null.</summary>
        public static string CounterCode(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var clean = Regex.Replace(text.Trim().ToLowerInvariant(), "[?#].*$", "");
            // Only a card's own link, or the code on its own: not any link that ends in 8 letters.
            var m = Regex.Match(clean, @"^(?:https?://(?:www\.)?hololoco\.com/c/|hololoco://c/|counter=)?([a-z2-9]{8})/*$");
            return m.Success ? m.Groups[1].Value : null;
        }

        public static void Start(MonoBehaviour host)
        {
            Application.deepLinkActivated += Opened;
            if (!string.IsNullOrEmpty(Application.absoluteURL)) Opened(Application.absoluteURL);
            host.StartCoroutine(CountInstall());
            host.StartCoroutine(FindCopiedShare(!string.IsNullOrEmpty(Application.absoluteURL)));
        }

        /// <summary>
        /// The first time the app opens: the share link the download page copied, if there is one.
        /// Anything else on the clipboard is ignored and not kept.
        /// </summary>
        static IEnumerator FindCopiedShare(bool openedByLink)
        {
            const string done = "hl.copiedShare";
            if (PlayerPrefs.GetInt(done, 0) == 1) yield break;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Android only shows the clipboard to the app in front, and on a first launch the
            // location question is in front for as long as the person takes to answer it. So:
            // a few tries, counting only the ones made while the app has the focus.
            for (var tries = 0; !openedByLink && tries < 4;)
            {
                yield return new WaitForSecondsRealtime(0.5f);
                if (!Application.isFocused) continue;
                tries++;
                var copied = GUIUtility.systemCopyBuffer;
                if (string.IsNullOrEmpty(copied)) continue;
                var share = ShareCode(copied);
                if (share != null) ShareOpened?.Invoke(share);
                break;
            }
#endif
            PlayerPrefs.SetInt(done, 1);
            PlayerPrefs.Save();
        }

        static void Opened(string url)
        {
            var share = ShareCode(url);
            if (share != null)
            {
                ShareOpened?.Invoke(share);
                return;
            }
            var code = CounterCode(url);
            if (code == null) return;
            PendingCounter = code;
            CounterOpened?.Invoke(code);
        }

        static IEnumerator CountInstall()
        {
            if (PlayerPrefs.GetInt("hl.referrer", 0) == 1) yield break;
#if UNITY_ANDROID && !UNITY_EDITOR
            string referrer = null;
            AndroidJavaObject activity = null;
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var plugin = new AndroidJavaClass("com.hololoco.plugin.HololocoReferrer");
                plugin.CallStatic("fetch", activity);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"HOLOLOCO referrer: {e.Message}");
                yield break;
            }
            for (var waited = 0f; waited < 15f && referrer == null; waited += 0.5f)
            {
                yield return new WaitForSecondsRealtime(0.5f);
                try
                {
                    using var plugin = new AndroidJavaClass("com.hololoco.plugin.HololocoReferrer");
                    referrer = plugin.CallStatic<string>("get", activity);
                }
                catch (Exception)
                {
                    yield break;
                }
            }
            activity?.Dispose();
            if (referrer == null) yield break;
            var match = Regex.Match(Uri.UnescapeDataString(referrer), "counter=([A-Za-z2-9]{8})");
            if (match.Success) _ = Count(match.Groups[1].Value.ToLowerInvariant());
#endif
            PlayerPrefs.SetInt("hl.referrer", 1);
            PlayerPrefs.Save();
        }

        static async System.Threading.Tasks.Task Count(string code)
        {
            try
            {
                await Supabase.Rpc("count_counter_visit", new JObject { ["code"] = code, ["kind"] = "install", ["visitor"] = DeviceId });
                Debug.Log($"HOLOLOCO counted an install from counter card {code}");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"HOLOLOCO install count: {e.Message}");
            }
        }
    }
}
