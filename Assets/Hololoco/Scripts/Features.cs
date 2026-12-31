// Which parts of the app are on. The Lyte build (branch HOLOLOCO_Lyte) is the thinnest
// version: a map of business deals, Save, Redeem at the counter, Share, and Me. Every
// system it cuts is still here, only switched off, so each can come back on its own.
//
// To bring one back: set its switch to true (or Lyte to false for all of them), build, and
// check the places the website repo's docs/lyte-gates.md lists for it.

namespace Hololoco
{
    public static class Features
    {
        /// <summary>The thin build. False brings back the whole game.</summary>
        public static readonly bool Lyte = true;

        /// <summary>The Explore button: scans, the scan pill on the map, watchers and secret pins.</summary>
        public static readonly bool Explore = !Lyte;
        /// <summary>The Quests button, quest, community-set and hunt pages, and the Quests filter.</summary>
        public static readonly bool Quests = !Lyte;
        /// <summary>The Collections filter and the bag's Collectibles and Awards tabs.</summary>
        public static readonly bool Collections = !Lyte;
        /// <summary>Friends, notes, gifts, trades, pass-ons to friends, and the Friends filter.</summary>
        public static readonly bool Friends = !Lyte;
        /// <summary>AR: Open in AR, View in AR, and the monkey companion (only ever in AR).</summary>
        public static readonly bool Ar = !Lyte;
        /// <summary>Me > Look: the visual themes (Daylight, Soft night, Holo HUD). On in Lyte too.</summary>
        public static readonly bool Looks = true;
        /// <summary>Alerts while the app is closed.</summary>
        public static readonly bool ClosedAlerts = !Lyte;
        /// <summary>The Events list (first button) and the Events and All filters, and events around town.</summary>
        public static readonly bool Events = !Lyte;
        /// <summary>The full bag; Lyte's Saved list stands in for it.</summary>
        public static readonly bool Bag = !Lyte;
        /// <summary>Picking things up within 40 m (capture) before keeping them; Lyte saves from anywhere.</summary>
        public static readonly bool Capture = !Lyte;
        /// <summary>The + button: leaving messages and objects on the map.</summary>
        public static readonly bool Drops = !Lyte;
        /// <summary>Level, XP, points and streaks on screen. They still count underneath.</summary>
        public static readonly bool Levels = !Lyte;
    }
}
