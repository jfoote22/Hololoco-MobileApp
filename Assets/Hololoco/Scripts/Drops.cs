// What the database returns, in the shapes the app uses, and the words it shows.

using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Hololoco
{
    /// <summary>A drop from app_nearby (drop_to_json plus distance, captured, quest and events).</summary>
    public class DropInfo
    {
        public string Id, Type, Title, Description, OwnerName, OwnerKind, ObjectId, AssetModel, AssetKind;
        public double Lat, Lng;
        public float Height, Size, Turn, Distance;
        public bool Captured, Mine;
        /// <summary>Yours, and a stop in a quest someone else made: picking it up there counts (no XP for it).</summary>
        public bool OwnStop;
        public string Savings, Terms, Rarity;
        /// <summary>Who sees it: everyone, link (only with its link) or friends (its maker's friends).</summary>
        public string Audience = "everyone";
        /// <summary>A friend's drop, or an item a friend left on the map.</summary>
        public bool Friend;
        /// <summary>An item left on the map for its leaver's friends only.</summary>
        public bool ForFriends;
        /// <summary>Yours, for your friends only: a friends-only drop, or an item you left for them.</summary>
        public bool ForMyFriends => Mine && (Audience == "friends" || ForFriends);
        public int Remaining;
        /// <summary>What the offer is worth now in cents, by the database's clock, or -1 for no value.</summary>
        public int ValueNowCents = -1;
        public int DecayPercent, DecayDays;
        public string QuestName;
        public int QuestStage, QuestStages;
        /// <summary>A stop in an event that's on.</summary>
        public bool EventStop;
        public JToken Json;
        /// <summary>A real event or giveaway around town that Hololoco found and staff approved. Null for anything else.</summary>
        public FoundInfo Found;
        /// <summary>An object that's an item in someone's collection. Null for anything else.</summary>
        public CollectibleInfo Collectible;
        /// <summary>A stop on someone's trail. Null for anything else.</summary>
        public TrailInfo Trail;
        /// <summary>From app_nearby's far list: on the map from beyond sight (a trail's start or next stop, or a collectible shown from afar).</summary>
        public bool Far;
        /// <summary>For an item someone left on the map (app_nearby's items): its inventory id. Null for a drop.</summary>
        public string ItemId;
        public bool Loose => ItemId != null;
        /// <summary>From app_nearby's scanned list: a deal beyond sight that one of your scans shows.</summary>
        public bool Scanned;
        /// <summary>From app_nearby's upcoming list (a Foresight or Deep scan): when it opens. Null for anything open.</summary>
        public DateTime? OpensAt;
        public bool Upcoming => OpensAt != null;
        /// <summary>A secret offer: only explorers with a Secret sight or Deep scan see it, or someone standing at it.</summary>
        public bool Secret;
        /// <summary>A drop that gives a scan when collected ("Foresight scan · 4 km · 60 min"), or null.</summary>
        public string ScanPickup;

        /// <summary>
        /// An item left on the map, from app_nearby's items: the drop it came from, at the
        /// spot it was left. Mine means you left it (and can take it back).
        /// </summary>
        public static DropInfo FromLoose(JToken j)
        {
            var snapshot = j["drop"] as JObject ?? new JObject();
            var d = From(snapshot);
            var p = j["placement"];
            d.ItemId = (string)j["id"];
            d.Id = "item:" + d.ItemId;
            d.Title = (string)j["title"] ?? d.Title ?? "Something";
            d.Type ??= (string)j["kind"] ?? "object";
            d.Rarity = (string)j["rarity"] ?? d.Rarity;
            d.Lat = (double)p["lat"];
            d.Lng = (double)p["lng"];
            d.Height = 0;
            d.Distance = (float?)j["distance"] ?? 0;
            d.Mine = (bool?)j["mine"] ?? false;
            d.Captured = false;
            d.QuestName = null;
            d.EventStop = false;
            d.Trail = null;
            d.Far = false;
            d.Friend = (bool?)j["friend"] ?? false;
            d.ForFriends = (bool?)j["forFriends"] ?? false;
            d.Audience = "everyone";
            return d;
        }

        public static DropInfo From(JToken j)
        {
            var p = j["placement"];
            var offer = j["offer"];
            var quest = j["quest"];
            return new DropInfo
            {
                Json = j,
                Id = (string)j["id"],
                Type = (string)j["type"],
                Title = (string)j["title"],
                Description = (string)j["description"] ?? "",
                OwnerName = (string)j["owner"].At("name") ?? "Someone",
                OwnerKind = (string)j["owner"].At("kind") ?? "individual",
                Found = FoundInfo.From(j["found"]),
                ObjectId = (string)j["objectId"],
                AssetModel = (string)j["asset"].At("model"),
                AssetKind = (string)j["asset"].At("kind"),
                Lat = (double?)p.At("lat") ?? 0,
                Lng = (double?)p.At("lng") ?? 0,
                Height = (float?)p.At("height") ?? 0,
                Size = (float?)p.At("size") ?? 4,
                Turn = (float?)p.At("turn") ?? 0,
                Distance = (float?)j["distance"] ?? 0,
                Captured = (bool?)j["captured"] ?? false,
                Mine = (bool?)j["mine"] ?? false,
                OwnStop = (bool?)j["ownStop"] ?? false,
                Savings = offer != null && offer.Type == JTokenType.Object ? (string)offer["savings"] : null,
                Terms = offer != null && offer.Type == JTokenType.Object ? (string)offer["terms"] : null,
                Rarity = offer != null && offer.Type == JTokenType.Object ? (string)offer["rarity"] : null,
                Remaining = offer != null && offer.Type == JTokenType.Object ? (int?)offer["remaining"] ?? 0 : 0,
                ValueNowCents = offer != null && offer.Type == JTokenType.Object ? (int?)offer["valueNowCents"] ?? -1 : -1,
                DecayPercent = offer != null && offer.Type == JTokenType.Object ? (int?)offer["decayPercent"] ?? 0 : 0,
                DecayDays = offer != null && offer.Type == JTokenType.Object ? (int?)offer["decayDays"] ?? 7 : 7,
                QuestName = quest != null && quest.Type == JTokenType.Object ? (string)quest["name"] : null,
                QuestStage = quest != null && quest.Type == JTokenType.Object ? (int?)quest["position"] ?? 0 : 0,
                QuestStages = quest != null && quest.Type == JTokenType.Object ? (int?)quest["stageCount"] ?? 0 : 0,
                EventStop = j["events"] is JArray events && events.Count > 0,
                Collectible = CollectibleInfo.From(j["collectible"]),
                Trail = TrailInfo.From(j["trail"]),
                Far = (bool?)j["far"] ?? false,
                Audience = (string)j["audience"] ?? "everyone",
                Friend = (bool?)j["friend"] ?? false,
                Scanned = (bool?)j["scanned"] ?? false,
                OpensAt = j["opensAt"] is JToken opens && opens.Type == JTokenType.Date ? (DateTime?)opens.Value<DateTime>().ToUniversalTime()
                    : j["opensAt"] is JToken text && text.Type == JTokenType.String && DateTime.TryParse((string)text, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null,
                Secret = offer != null && offer.Type == JTokenType.Object && ((bool?)offer["secret"] ?? false),
                ScanPickup = j["scanPickup"] is JObject pick ? Words.Scan((string)pick["kind"], (int?)pick["sizeM"] ?? 500, (int?)pick["minutes"] ?? 5) : null,
                // A collectible has a rarity too: its pin, card and look show it.
            }.WithCollectibleRarity();
        }

        DropInfo WithCollectibleRarity()
        {
            if (Collectible != null && Rarity == null) Rarity = Collectible.Rarity;
            // Lyte shows no rarity: every deal's pin looks the same.
            if (Features.Lyte && Type == "offer") Rarity = "common";
            return this;
        }

        /// <summary>The GLB to show: a ready-made object from the website, or the uploaded model.</summary>
        public string ModelUrl => AssetModel != null
            ? $"{Config.SupabaseUrl}/storage/v1/object/public/drop-assets/{AssetModel}"
            : $"{Config.SiteUrl}/library/{ObjectId ?? "gift"}.glb";
    }

    /// <summary>What a found event says about itself (found_public_json). Times are local to the event, "YYYY-MM-DDTHH:MM".</summary>
    public class FoundInfo
    {
        public string Category, Start, End, TimeNote, Venue, Address, Price, Url, TicketUrl;
        public bool AllDay, Free;

        public static FoundInfo From(JToken j) => j is JObject o
            ? new FoundInfo
            {
                Category = (string)o["category"] ?? "other",
                Start = (string)o["start"] ?? "",
                End = (string)o["end"] ?? "",
                AllDay = (bool?)o["allDay"] ?? false,
                TimeNote = (string)o["timeNote"] ?? "",
                Venue = (string)o["venue"] ?? "",
                Address = (string)o["address"] ?? "",
                Price = (string)o["price"] ?? "",
                Free = (bool?)o["free"] ?? false,
                Url = (string)o["url"],
                TicketUrl = (string)o["ticketUrl"],
            }
            : null;
    }

    /// <summary>JSON nulls are values, not C# nulls: asking one for a field throws. This doesn't.</summary>
    public static class Json
    {
        public static JToken At(this JToken token, string key) => token is JObject o ? o[key] : null;
    }

    /// <summary>An item in a collection: drop_to_json's collectible.</summary>
    public class CollectibleInfo
    {
        public string CollectionId, Collection, Style, Rarity;
        public int Position, Count, Copies, Remaining;
        /// <summary>On the map from afar; otherwise hidden until the player is in range.</summary>
        public bool OnMap;

        public static CollectibleInfo From(JToken j) => j is JObject o
            ? new CollectibleInfo
            {
                CollectionId = (string)o["collectionId"], Collection = (string)o["collection"] ?? "A collection",
                Style = (string)o["style"], Rarity = (string)o["rarity"] ?? "common",
                Position = (int?)o["position"] ?? 1, Count = (int?)o["count"] ?? 1,
                Copies = (int?)o["copies"] ?? 0, Remaining = (int?)o["remaining"] ?? 0,
                OnMap = (bool?)o["onMap"] ?? false,
            }
            : null;
    }

    /// <summary>A stop on a trail: drop_to_json's trail.</summary>
    public class TrailInfo
    {
        public string TrailId, Trail;
        /// <summary>trail: a scavenger hunt, each stop shown once the one before is captured. tour: every stop shown, any order.</summary>
        public string Kind;
        public int Position, Count;
        public bool Tour => Kind == "tour";

        public static TrailInfo From(JToken j) => j is JObject o
            ? new TrailInfo
            {
                TrailId = (string)o["trailId"], Trail = (string)o["trail"] ?? "A trail", Kind = (string)o["kind"] ?? "trail",
                Position = (int?)o["position"] ?? 1, Count = (int?)o["count"] ?? 1,
            }
            : null;
    }

    public static class Words
    {
        /// <summary>"Deal scan", "Foresight scan", "Secret sight scan", "Deep scan".</summary>
        public static string ScanName(string kind) => kind switch
        {
            "fore" => "Foresight scan",
            "secret" => "Secret sight scan",
            "deep" => "Deep scan",
            _ => "Deal scan",
        };

        /// <summary>"1.5 km · 15 min".</summary>
        public static string ScanSpec(int sizeM, int minutes) =>
            (sizeM >= 1000 ? $"{sizeM / 1000f:0.#} km" : $"{sizeM} m") + $" · {minutes} min";

        /// <summary>"Deal scan · 1.5 km · 15 min".</summary>
        public static string Scan(string kind, int sizeM, int minutes) => $"{ScanName(kind)} · {ScanSpec(sizeM, minutes)}";

        /// <summary>"Ultra rare", "Legendary", "Common"…</summary>
        public static string Rarity(string rarity) => rarity switch
        {
            "ultra_rare" => "Ultra rare",
            null => "Common",
            _ => Capital(rarity),
        };

        /// <summary>"3 of 10 in Downtown Critters · 12 of 25 copies left".</summary>
        public static string Collectible(CollectibleInfo c) =>
            $"{c.Position} of {c.Count} in {c.Collection} · " +
            (c.Remaining <= 0 ? "every copy collected" : $"{c.Remaining} of {c.Copies} {(c.Copies == 1 ? "copy" : "copies")} left");

        /// <summary>"Start of Murals downtown · 8 stops", "Stop 3 of 8 on Murals downtown".</summary>
        public static string Trail(TrailInfo t) =>
            t.Tour ? t.Count == 1 ? $"Community spot: {t.Trail}" : $"Part of {t.Trail} · {t.Count} spots, any order"
            : t.Position == 1 ? $"Start of the hunt {t.Trail} · {t.Count} stops"
            : $"Stop {t.Position} of {t.Count} of the hunt {t.Trail}";

        /// <summary>US units: feet up close ("350 ft"), then miles ("9.2 mi").</summary>
        public static string Distance(float metres)
        {
            var feet = metres * 3.28084f;
            if (feet < 1000f) return $"{Mathf.Max(10, Mathf.RoundToInt(feet / 10f) * 10)} ft";
            var miles = metres / 1609.344f;
            return miles < 100f ? $"{miles:0.0} mi" : $"{miles:0} mi";
        }

        /// <summary>"18 min", or "3h 6m" from an hour on.</summary>
        public static string Duration(float minutes)
        {
            var m = Mathf.Max(1, Mathf.RoundToInt(minutes));
            return m < 60 ? $"{m} min" : m % 60 == 0 ? $"{m / 60}h" : $"{m / 60}h {m % 60}m";
        }

        /// <summary>
        /// How long it takes, as the crow flies: on foot at 80 m a minute, and by car at about
        /// 30 mph once it's over a mile ("18 min drive · 3h 6m walk").
        /// </summary>
        public static string Travel(float metres) => metres < 1609f
            ? $"{Duration(metres / 80f)} walk"
            : $"{Duration(metres / 805f)} drive · {Duration(metres / 80f)} walk";

        public static string Kind(DropInfo d) => d.Type switch
        {
            "offer" => d.Rarity == null ? "Offer" : $"{Rarity(d.Rarity)} offer",
            _ when d.Collectible != null => $"{Rarity(d.Collectible.Rarity)} collectible",
            "message" => "Message",
            _ => "Object",
        };

        public static string Money(int cents) => cents % 100 == 0 ? $"${cents / 100}" : $"${cents / 100f:0.00}";

        /// <summary>"Worth $8.10 now, losing 10% every week", or null without a value.</summary>
        public static string Value(int nowCents, int decayPercent, int decayDays)
        {
            if (nowCents < 0) return null;
            if (decayPercent <= 0) return $"Worth {Money(nowCents)}";
            var every = decayDays == 1 ? "every day" : decayDays == 7 ? "every week" : $"every {decayDays} days";
            return $"Worth {Money(nowCents)} now, losing {decayPercent}% {every}";
        }

        public static string Capital(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s.Substring(1);

        public static string Category(string category) => category switch
        {
            "sports" => "Sports",
            "music" => "Music",
            "comedy" => "Comedy",
            "theater" => "Theater",
            "arts" => "Art",
            "festival" => "Festival",
            "food" => "Food and drink",
            "business" => "Business",
            "community" => "Community",
            "family" => "Family",
            "giveaway" => "Giveaway",
            "deal" => "Deal",
            _ => "Event",
        };

        static DateTime Local(string value) =>
            DateTime.TryParseExact(value, new[] { "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd" }, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var at) ? at : DateTime.MinValue;

        static string Day(DateTime d) => d.ToString("ddd, MMM d", System.Globalization.CultureInfo.InvariantCulture);

        public static string Clock(DateTime d) =>
            d.ToString(d.Minute == 0 ? "h tt" : "h:mm tt", System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant();

        /// <summary>"Sat, Nov 21 · 7 pm", "Fri, Nov 20 – Sun, Dec 20", "Sat, Nov 21 · all day". Keep in step with whenText on the website.</summary>
        public static string When(FoundInfo f)
        {
            var start = Local(f.Start);
            var end = Local(f.End);
            if (start == DateTime.MinValue) return "";
            // An all-day event ends at midnight after its last day.
            if (f.AllDay) end = end.AddMinutes(-1);
            var sameDay = start.Date == end.Date;
            if (f.AllDay) return sameDay ? $"{Day(start)} · all day" : $"{Day(start)} – {Day(end)}";
            if (sameDay || (end - start).TotalHours <= 10) return $"{Day(start)} · {Clock(start)}";
            return $"{Day(start)} – {Day(end)}";
        }

        /// <summary>Plain words for the database's and sign-in's error codes.</summary>
        public static string For(Exception e)
        {
            if (e is not HololocoError h) return "Something went wrong. Try again.";
            return h.Code switch
            {
                "offline" => h.Message,
                "otp_expired" => "That code didn't work or has expired. Ask for a new one.",
                "over_email_send_rate_limit" => "Too many codes asked for. Wait a minute, then try again.",
                "validation_failed" => "Check the email address.",
                "sign_in_needed" => "Sign in first.",
                "too_far" => "Get a little closer to capture it.",
                "location_unclear" => "Your location isn't clear yet. Wait a moment outside, then try again.",
                "moving_too_fast" => "Your location jumped too far since your last capture. Try again in a while (an hour at most).",
                "mock_location" => "Your phone is using a mock location. Turn it off to capture, pick up or leave things.",
                "not_tester" => "Test mode is only for testers.",
                "limit_captures" => "That's 100 captures today. Come back tomorrow.",
                "quest_locked" => "Finish the quest's earlier stages first.",
                "not_available" => "That isn't here right now.",
                "own_drop" => "That's one of yours.",
                "own_offer" => "That's your own offer: it can't be taken off the map or redeemed here. Change it on hololoco.com.",
                "quest_finished" => "You've finished that one already.",
                "drop_in_use" => "It's a stop in a quest, event or trail, so it stays on the map.",
                "sold_out" => "That offer has run out.",
                "already_captured" => "You've already captured that one.",
                "welcome_taken" => "That's a welcome deal for first-timers, and it's one per person. You've had this place's already.",
                "not_tradeable" => "The business doesn't allow trading this one.",
                "limit_dropped" => "You have 20 items out on the map already.",
                "item_not_found" or "item_not_available" => Features.Bag ? "That item isn't in your bag anymore." : "That deal has been used or is gone.",
                "not_an_offer" => "Only offers can be redeemed.",
                "offer_gone" => "That business has left Hololoco, so this can't be redeemed.",
                "bad_handle" => "Use 3 to 20 letters, numbers or _.",
                "handle_taken" => "Someone already has that name.",
                "bad_location" => "Your location isn't available.",
                "bag_full" => "Your bag's spaces for offers are full. Redeem one, or drop one on the map, to make room.",
                "around_you_only" => "That scan only works around you. Bring the ring back to your dot.",
                "scan_too_far" => "That's too far to scan. Scans reach across the city, about 30 miles.",
                "limit_scans" => "Five scans are running already. Wait for one to end.",
                "scan_expired" => "That free scan was for yesterday. Today's is in Explore.",
                "not_a_scan" => "That isn't a scan.",
                "limit_eyes" => "All three of your watchers are out. Take one back to place it somewhere else.",
                "secret_stop" => "That's a secret offer, so it can't go in a quest you make.",
                "their_bag_full" => "Their bag is full, so the trade can't happen yet.",
                "all_collected" => "Every copy has been collected. That one's gone for good.",
                "events_full" => "Your events are full. Take ones that are over off your list to make room.",
                "their_events_full" => "Their events are full, so the trade can't happen yet.",
                "player_not_found" => "There's nobody with that trading name.",
                "own_handle" => "That's your own trading name.",
                "player_blocked" => "You've blocked them. Unblock them in Friends first.",
                "already_friends" => "You're friends already.",
                "limit_requests" => "You have 50 friend requests waiting. Wait for some answers first.",
                "request_not_found" => "That request isn't there anymore.",
                "not_friends" => "You can only send notes to friends.",
                "empty_note" => "Write something, or attach an item.",
                "note_too_long" => "Keep a note to 500 characters.",
                "note_links" => "Notes can't have links in them.",
                "limit_notes" => "That's 200 notes today. You can send more tomorrow.",
                "note_not_found" => "That note isn't there anymore.",
                "event_add_instead" => "Events go on your Events list now. Tap Add to my events.",
                "quest_title" => "Give the quest a name of up to 60 characters.",
                "quest_stop_count" => "A quest has 3 to 6 stops.",
                "quest_stop_twice" => "Each coupon can be in the quest once.",
                "quest_stop_not_open" => "One of those coupons isn't open for quests anymore. Pick another.",
                "quest_same_business" => "Each stop has to be a different business.",
                "quest_last_not_rare" => "End with a rare coupon: that's the prize.",
                "quest_stops_too_far" => "Keep each stop within 3 miles of the one before.",
                "limit_player_quests" => "You have 20 quests. Delete one to make another.",
                "quest_not_found" => "That quest isn't there anymore.",
                "not_an_event" => "That isn't an event.",
                "limit_events" => "Your Events list is full (200). Take some off first.",
                "limit_trails" => "You've made as many hunts and community sets as your plan allows. See plans on hololoco.com.",
                "limit_trail_stops" => "That's as many stops as your plan allows for one.",
                "trail_title" => "Give it a name of up to 60 characters.",
                "trail_description" => "Keep the description to 400 characters.",
                "award_title" => "Keep the award's name to 60 characters.",
                "trail_not_found" => "That isn't there anymore.",
                "stop_in_other_trail" => "That's already a stop somewhere else.",
                "bad_stops" => "Those stops didn't add up. Try again.",
                "counter_unknown" => "That isn't a Hololoco counter card, or the code is wrong. Check the 6 digits under the QR code, or ask at the counter.",
                "slow_down" => "That's a few tries in a row. Wait two minutes, then try again.",
                "already_saved" => "It's already on your Saved list.",
                "limit_saves" => "That's 100 saves today. Come back tomorrow.",
                "limit_shares" => "That's 50 new share links today. Come back tomorrow.",
                "wrong_counter" => "That card is another business's. Scan the card where this coupon is from.",
                "too_far_from_counter" => "You need to be at the business to redeem. Get closer to its counter card.",
                "too_soon" => "One coupon a visit here: this one works from your next visit.",
                "coupon_expired" => "This coupon has run out.",
                "pass_on_for_friend" => "This one is for a friend's first visit. Give it to a friend.",
                "not_first_visit" => "A pass-on coupon is for a first visit, and you've been here before.",
                "limit_redemptions" => "That's 20 redemptions today. Come back tomorrow.",
                "already_a_customer" => "They've been there before. A pass-on is for someone's first visit.",
                "already_has_pass_on" => "They already have a pass-on for this business.",
                "class_not_open" => "Epic and legendary offers aren't open yet.",
                "plan_offers" => "Offers come with the Business plan. Ask for it on hololoco.com.",
                "offer_incomplete" => "Say what people get.",
                "limit_total" or "limit_daily" => "You've reached your plan's limit for drops. Delete one on hololoco.com, or try tomorrow.",
                _ => "Something went wrong. Try again.",
            };
        }
    }
}
