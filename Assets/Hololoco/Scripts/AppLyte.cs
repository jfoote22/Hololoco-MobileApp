// HOLOLOCO Lyte: the thin loyalty loop (Features.Lyte).
//
//   Map     business deals as pins. Tap one to see it: no walking needed to look or save.
//   Save    puts the deal on your Saved list (lyte_save): no bag limit, no distance.
//   Redeem  at the business only, within 150 m of its counter card: scan the card's QR code,
//           or type the 6 digits printed under it (lyte_redeem). Then a big Redeemed screen
//           and where you are on the business's ladder.
//   Share   a short link (hololoco.com/s/<code>) through the phone's share sheet. It opens
//           the map on that pin; when a friend who came through it redeems there for the
//           first time, the sharer gets the business's thank-you coupon.
//   Gift    a new player's first pin, at their feet: the nearest welcome deal. Keeping it
//           asks them to sign in, and that ends the tutorial for good.
//   Blasts  short-lived deals a business sends to people who've been: on the Saved list
//           with a countdown and their value now.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Hololoco
{
    public partial class App
    {
        /// <summary>lyte_saved: every deal you hold, soonest to run out first.</summary>
        JArray saved = new();
        bool savedLoaded;

        /// <summary>
        /// lyte_kept: the pins of deals you've saved or redeemed, and which ("saved" or
        /// "redeemed"). They leave the Business filter and show under Mine.
        /// </summary>
        readonly Dictionary<string, (DropInfo pin, string state)> kept = new();

        bool Kept(DropInfo d) => Features.Lyte && kept.ContainsKey(d.Id);

        /// <summary>The new player's gift pin at their feet (lyte_gift), until they keep it.</summary>
        DropInfo giftPin;
        string giftDropId;
        bool giftAsked;
        /// <summary>A share link is on its way to its pin.</summary>
        bool openingShare;
        const string TutorialKey = "hl.lyte.tutorial";
        const string SeenKey = "hl.lyte.seen";

        // ---------------------------------------------------------------- saved list

        async Task RefreshSaved()
        {
            if (!Features.Lyte || !Supabase.SignedIn) return;
            try
            {
                saved = await Supabase.Rpc("lyte_saved") as JArray ?? new JArray();
                savedLoaded = true;
                kept.Clear();
                if (await Supabase.Rpc("lyte_kept") is JArray pins)
                    foreach (var j in pins)
                    {
                        var pin = DropInfo.From(j);
                        if (pin.Id != null) kept[pin.Id] = (pin, (string)j["kept"] ?? "saved");
                    }
                ApplyFilter();
                TellAboutBlasts();
                if (panel == "saved") RenderPanel();
                if (card.style.display == DisplayStyle.Flex && selectedDrop != null) RenderCardDistance(true);
            }
            catch (Exception e)
            {
                if (panel == "saved") ShowToast(Words.For(e));
            }
        }

        /// <summary>A blast you haven't seen yet: say so once.</summary>
        void TellAboutBlasts()
        {
            var seen = new HashSet<string>(PlayerPrefs.GetString(SeenKey, "").Split(',', StringSplitOptions.RemoveEmptyEntries));
            var fresh = saved.Where(i => (string)i["source"] == "blast" && !seen.Contains((string)i["id"])).ToList();
            if (fresh.Count == 0) return;
            var first = fresh[0];
            ShowToast($"{Business(first)} sent you a deal: {Savings(first)}. It ends in {Left(first)}. It's on your Saved list.");
            foreach (var i in fresh) seen.Add((string)i["id"]);
            PlayerPrefs.SetString(SeenKey, string.Join(",", seen.TakeLast(200)));
            PlayerPrefs.Save();
        }

        bool IsSaved(DropInfo d) => saved.Any(i => (string)i["dropId"] == d.Id);
        JToken SavedFor(DropInfo d) => saved.FirstOrDefault(i => (string)i["dropId"] == d.Id);

        static string Business(JToken item) => (string)item["drop"].At("owner").At("name") ?? "A business";
        static string Savings(JToken item) => (string)item["drop"].At("offer").At("savings") ?? (string)item["title"] ?? "A deal";

        /// <summary>"47h 12m", "12m": how long until a deal runs out.</summary>
        static string Left(JToken item)
        {
            var until = Until(item);
            if (until == null) return "a while";
            var left = until.Value - DateTime.UtcNow;
            if (left.TotalMinutes < 1) return "less than a minute";
            return left.TotalHours >= 1 ? $"{(int)left.TotalHours}h {left.Minutes}m" : $"{left.Minutes}m";
        }

        static DateTime? Until(JToken item)
        {
            var text = (string)item["validUntil"];
            return text != null && DateTime.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;
        }

        /// <summary>"Level 1 of 3 here · Next: Free cake", from lyte_ladder.</summary>
        static string LadderWords(JToken ladder)
        {
            if (ladder is not JObject l) return null;
            var level = (int?)l["level"] ?? 0;
            var steps = (int?)l["steps"] ?? 0;
            var next = (string)l["next"].At("savings");
            var head = level == 0 ? "First visit next" : $"Level {level} of {steps}";
            return next != null ? $"{head} · Next reward: {next}" : head;
        }

        void RenderSaved()
        {
            P(Text("Saved", "display"));
            if (!Supabase.SignedIn)
            {
                P(Text("Deals you save stay here until you use them at the counter.", "muted mt-8"));
                var box = Div("stack mt-16");
                box.Add(Action("Sign in", () => LyteSignIn(null), "primary"));
                P(box);
                return;
            }
            if (!savedLoaded)
            {
                P(Text("Loading…", "muted mt-8"));
                return;
            }
            // A pass-on to give away is for friends, which Lyte leaves out.
            var list = saved.Where(i => (string)i["passOn"] != "give").ToList();
            if (list.Count == 0)
            {
                P(Text("Nothing saved yet. Tap a deal on the map and Save it. You don't have to be there.", "muted mt-8"));
                return;
            }
            P(Text("Redeem at the business: scan its Hololoco card at the counter, or type the 6 digits under it.", "muted small mt-4"));
            // Grouped by where each came from, so it's clear why some have fewer buttons.
            var groups = new (string title, string note, Func<JToken, bool> has)[]
            {
                ("From businesses", "Short-lived deals from places you've been. Use them before they run out.",
                    i => (string)i["source"] == "blast"),
                ("Deals you saved", "From the map. Share them with a friend, or take them off your list.",
                    i => (string)i["dropId"] != null && (string)i["source"] != "blast"),
                ("Rewards for coming back", "Earned by redeeming at a business: your next visit's reward.",
                    i => (string)i["dropId"] == null && (string)i["source"] is "ladder" or "renew"),
                ("Thank-yous and gifts", "For sending a friend, or from a friend.",
                    i => (string)i["dropId"] == null && (string)i["source"] is not ("blast" or "ladder" or "renew")),
            };
            foreach (var (title, note, has) in groups)
            {
                var items = list.Where(has).ToList();
                if (items.Count == 0) continue;
                // Tap a section's title to fold it away (remembered on this phone).
                var key = "hl.lyte.fold." + title;
                var folded = PlayerPrefs.GetInt(key, 0) == 1;
                var head = Div("row section-title");
                head.Add(Text($"{title} · {items.Count}", "strong muted grow"));
                // Drawn, not typed: the fonts have no triangle characters.
                var chevron = new Icon("chevron", 18);
                chevron.AddToClassList("fold-chevron");
                chevron.style.rotate = new Rotate(new Angle(folded ? 0f : 90f, AngleUnit.Degree));
                head.Add(chevron);
                head.AddManipulator(new Clickable(() =>
                {
                    PlayerPrefs.SetInt(key, folded ? 0 : 1);
                    PlayerPrefs.Save();
                    var at = pageScroll.scrollOffset;
                    RenderPanel();
                    pageScroll.schedule.Execute(() => pageScroll.scrollOffset = at);
                }));
                P(head);
                if (folded) continue;
                P(Text(note, "muted small"));
                foreach (var item in items) P(SavedCard(item));
            }
            // Countdowns stay true while the page is open.
            pageScroll.schedule.Execute(() =>
            {
                if (panel == "saved" && list.Any(i => (string)i["source"] == "blast")) RenderPanel();
            }).StartingIn(60000);
        }

        VisualElement SavedCard(JToken item)
        {
            var box = Div("card mt-12");
            var head = Div("row");
            var words = Div("grow");
            words.Add(Text(Business(item), "muted small"));
            words.Add(Text(Savings(item), "title mt-2"));
            var title = (string)item["title"];
            if (!string.IsNullOrEmpty(title) && title != Savings(item)) words.Add(Text(title, "muted mt-2"));
            head.Add(words);
            box.Add(head);

            var source = (string)item["source"];
            if (source == "blast")
            {
                var value = (int?)item["valueNowCents"];
                box.Add(Notice("clock", value > 0 ? $"Ends in {Left(item)} · worth {Money(value.Value)} now, less each day" : $"Ends in {Left(item)}", "warm"));
            }
            else if (source == "thanks") box.Add(Text("A thank-you for sending a friend.", "accent small mt-8"));
            else if ((string)item["passOn"] == "use") box.Add(Text("A friend's first-visit coupon.", "accent small mt-8"));
            var ladder = LadderWords(item["ladderNow"]);
            if (ladder != null) box.Add(Text(ladder, "small mt-8"));
            var until = Until(item);
            if (until != null && source != "blast") box.Add(Text($"Good until {until.Value.ToLocalTime():MMM d}", "muted small mt-4"));
            var terms = (string)item["drop"].At("offer").At("terms");
            if (!string.IsNullOrEmpty(terms)) box.Add(Text("Terms: " + terms, "muted small mt-4"));

            var buttons = Div("buttons tight mt-12");
            // Not usable yet: a dimmed button that says why, in a word or two.
            var notNow = NotNowWords(item);
            if (notNow == null) buttons.Add(Action("Redeem", () => StartRedeem(item, null), "primary"));
            else
            {
                var waiting = Action(notNow, null, "secondary");
                waiting.SetEnabled(false);
                buttons.Add(waiting);
            }
            var dropId = (string)item["dropId"];
            if (dropId != null) buttons.Add(Action("Share", () => _ = ShareDeal(dropId), "secondary"));
            box.Add(buttons);
            var more = Div("buttons tight");
            // The business where it's redeemed: its counter card's spot (the nearest, if it has several).
            if (item["counters"] is JArray counters && counters.Count > 0)
                more.Add(Action("Show business", () =>
                {
                    var counter = Location.HasFix
                        ? counters.OrderBy(c => Geo.Distance(Location.Lat, Location.Lng, (double)c["lat"], (double)c["lng"])).First()
                        : counters[0];
                    ClosePanel();
                    Map.LookAt((double)counter["lat"], (double)counter["lng"]);
                    ShowToast($"{Business(item)}: redeem at the {(string)counter["name"] ?? "counter"} here.");
                }, "link"));
            // Deals from the map can come off the list; rewards, blasts and thank-yous stay until used.
            if (dropId != null && source != "blast")
                more.Add(Action("Remove", () => Confirm("Take this deal off your list?", () => _ = Unsave(item)), "link"));
            if (more.childCount > 0) box.Add(more);
            return box;
        }

        /// <summary>"Ready tomorrow 9 AM", "Expired"…: why a saved deal can't be redeemed now, or null.</summary>
        static string NotNowWords(JToken item)
        {
            var problem = (string)item["notNow"];
            if (problem == null) return null;
            if (problem == "too_soon")
            {
                var text = (string)item["readyAt"];
                if (text == null || !DateTime.TryParse(text, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at)) return "Next visit";
                var local = at.ToLocalTime();
                if (local <= DateTime.Now) return null;
                var time = local.ToString(local.Minute == 0 ? "h tt" : "h:mm tt", CultureInfo.InvariantCulture);
                return local.Date == DateTime.Today ? $"Ready at {time}"
                    : local.Date == DateTime.Today.AddDays(1) ? $"Ready tomorrow {time}"
                    : $"Ready {local:ddd} {time}";
            }
            return problem switch
            {
                "coupon_expired" => "Expired",
                "limit_redemptions" => "Daily limit reached",
                "not_first_visit" => "First visits only",
                "pass_on_for_friend" => "For a friend",
                _ => "Not usable now",
            };
        }

        static string Money(int cents) => cents % 100 == 0 ? $"${cents / 100}" : $"${cents / 100f:0.00}";

        async Task Unsave(JToken item)
        {
            try
            {
                await Supabase.Rpc("lyte_unsave", new JObject { ["item_id"] = (string)item["id"] });
                await RefreshSaved();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        // ---------------------------------------------------------------- a deal's card

        /// <summary>A deal's buttons on its pin card: Save, Redeem, Share and the way there.</summary>
        void LyteCardButtons(VisualElement buttons, DropInfo drop)
        {
            if (drop == giftPin)
            {
                GiftButtons(buttons);
                return;
            }
            if (drop.Type != "offer" || drop.Mine)
            {
                if (drop.Mine) buttons.Add(Text("This one is yours. People save it here and redeem it at your counter.", "muted small"));
                var way = Div("buttons tight mt-8");
                way.Add(Action("Walk there", () => Directions(drop, "walk"), "secondary"));
                way.Add(Action("Drive there", () => Directions(drop, "drive"), "secondary"));
                buttons.Add(way);
                return;
            }
            var held = SavedFor(drop);
            if (held == null && kept.TryGetValue(drop.Id, out var was) && was.state == "redeemed")
            {
                // Used already: the way back there, and sharing it with a friend.
                buttons.Add(Notice("check", $"You've used this one at {drop.OwnerName}.", "accent"));
                var again = Div("buttons tight mt-8");
                again.Add(Action("Walk there", () => Directions(drop, "walk"), "secondary"));
                again.Add(Action("Share", () => _ = ShareDeal(drop.Id), "secondary"));
                buttons.Add(again);
                return;
            }
            var row = Div("buttons tight");
            if (held != null) row.Add(Action("Saved", () => OpenPanel("saved"), "secondary"));
            else row.Add(Action("Save", () => _ = SaveDeal(drop), "primary"));
            // Near the business, redeeming is the thing to do.
            var near = Location.HasFix && DistanceTo(drop) <= 300f;
            if (held != null && NotNowWords(held) is { } notNow)
            {
                var waiting = Action(notNow, null, "secondary");
                waiting.SetEnabled(false);
                row.Add(waiting);
            }
            else row.Add(Action("Redeem", () => StartRedeem(held, drop), near || held != null ? "primary" : "secondary"));
            buttons.Add(row);
            var second = Div("buttons tight");
            second.Add(Action(TravelFor(Location.HasFix ? DistanceTo(drop) : 0f) == "drive" ? "Drive there" : "Walk there",
                () => Directions(drop, TravelFor(Location.HasFix ? DistanceTo(drop) : 0f)), "secondary"));
            second.Add(Action("Share", () => _ = ShareDeal(drop.Id), "secondary"));
            buttons.Add(second);
            buttons.Add(Text("Save it from anywhere. Redeem it at the counter: scan the Hololoco card or type the code under it.",
                "muted small center mt-8"));
        }

        async Task SaveDeal(DropInfo drop)
        {
            if (!Supabase.SignedIn)
            {
                LyteSignIn(() => _ = SaveDeal(drop));
                return;
            }
            try
            {
                await Supabase.Rpc("lyte_save", new JObject { ["drop_id"] = drop.Id, ["share"] = ShareCodeFor(drop.Id) });
                Vibrate();
                ShowToast($"Saved. Redeem it at {drop.OwnerName}'s counter.");
                await RefreshSaved();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        // ---------------------------------------------------------------- redeem

        /// <summary>
        /// Redeeming at the counter: scan the card, or type its 6-digit code. From a saved deal
        /// (item) or straight from a pin (drop).
        /// </summary>
        void StartRedeem(JToken item, DropInfo drop)
        {
            if (!Supabase.SignedIn)
            {
                LyteSignIn(() => StartRedeem(item, drop));
                return;
            }
            var business = item != null ? Business(item) : drop.OwnerName;
            var savings = item != null ? Savings(item) : drop.Savings ?? drop.Title;
            var box = Overlay("at-bottom");
            var overlay = box.parent;
            box.Add(Text($"Redeem at {business}", "strong small accent center"));
            box.Add(Text(savings, "display center mt-8"));
            box.Add(Text("At the counter, scan the Hololoco card, or type the 6 digits printed under its QR code.", "muted center mt-8"));
            var error = Text("", "error center mt-8");
            var buttons = Div("stack mt-12");
            if (Arrival.PendingCounter is { } opened)
                buttons.Add(Action("Redeem now", () => _ = Redeem(item, drop, opened, overlay, error), "primary"));
            buttons.Add(Action("Scan the counter card", () =>
            {
                overlay.RemoveFromHierarchy();
                Scanner.Open(root, $"Scan the card at {business}", code => _ = Redeem(item, drop, code, null, null));
            }, Arrival.PendingCounter != null ? "secondary" : "primary"));
            var code = new TextField("Or type the 6-digit code") { keyboardType = TouchScreenKeyboardType.NumberPad, maxLength = 6 };
            buttons.Add(code);
            buttons.Add(Action("Redeem with the code", () =>
            {
                var digits = new string((code.value ?? "").Where(char.IsDigit).ToArray());
                if (digits.Length != 6)
                {
                    error.text = "The code is 6 digits, printed under the QR code on the card.";
                    return;
                }
                _ = Redeem(item, drop, digits, overlay, error);
            }, "secondary"));
            buttons.Add(Action("Cancel", () => overlay.RemoveFromHierarchy(), "link"));
            box.Add(buttons);
            box.Add(error);
        }

        bool redeeming;

        async Task Redeem(JToken item, DropInfo drop, string counter, VisualElement overlay, Label error)
        {
            void Fail(string words)
            {
                if (error != null) error.text = words;
                else ShowToast(words);
            }
            if (redeeming) return;
            if (!Location.HasFix)
            {
                Fail("Finding your location…");
                return;
            }
            redeeming = true;
            try
            {
                var dropId = item != null ? (string)item["dropId"] : drop.Id;
                var args = new JObject
                {
                    ["counter"] = counter, ["lat"] = Location.Lat, ["lng"] = Location.Lng,
                    ["accuracy_m"] = Mathf.Max(Location.Accuracy, 1f), ["mock"] = Location.Mocked,
                    ["share"] = dropId != null ? ShareCodeFor(dropId) : null,
                };
                if (item != null) args["item_id"] = (string)item["id"];
                else args["drop_id"] = drop.Id;
                var result = await Supabase.Rpc("lyte_redeem", args) as JObject;
                if (result == null || !((bool?)result["ok"] ?? false))
                {
                    var code = (string)result?["error"] ?? "unknown";
                    Fail(Words.For(new HololocoError(code, code)));
                    return;
                }
                overlay?.RemoveFromHierarchy();
                Arrival.PendingCounter = null;
                Vibrate();
                CloseCard();
                ShowRedeemed(result);
                lastFetch = -999f;
                await RefreshSaved();
            }
            catch (Exception e)
            {
                Fail(Words.For(e));
            }
            finally
            {
                redeeming = false;
            }
        }

        // ---------------------------------------------------------------- share

        /// <summary>The share code a friend's link brought for this deal, if any.</summary>
        static string ShareCodeFor(string dropId)
        {
            var code = PlayerPrefs.GetString("hl.lyte.share." + dropId, "");
            return code.Length == 8 ? code : null;
        }

        async Task ShareDeal(string dropId)
        {
            if (!Supabase.SignedIn)
            {
                LyteSignIn(() => _ = ShareDeal(dropId));
                return;
            }
            try
            {
                var link = await Supabase.Rpc("lyte_share", new JObject { ["drop_id"] = dropId });
                var url = $"{Config.SiteUrl}/s/{(string)link["code"]}";
                var what = (string)link["title"] ?? "a deal";
                Share.Text($"{what} at {(string)link["business"]}, on Hololoco: {url}");
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        /// <summary>A share link opened the app: show that pin, and remember who sent it.</summary>
        async Task OpenShared(string code)
        {
            openingShare = true;
            try
            {
                if (await Supabase.Rpc("lyte_open_share", new JObject { ["code"] = code }) is not JObject link)
                {
                    ShowToast("That share link doesn't work.");
                    return;
                }
                var dropId = (string)link["dropId"];
                PlayerPrefs.SetString("hl.lyte.share." + dropId, (string)link["code"]);
                PlayerPrefs.Save();
                if (link["drop"] is not JObject json)
                {
                    ShowToast("That deal isn't on the map anymore.");
                    return;
                }
                var pin = Everything().FirstOrDefault(d => d.Id == dropId) ?? DropInfo.From(json);
                located = pin;
                if (exploring) ExitExplore();
                ClosePanel();
                ApplyFilter();
                SelectDrop(pin);
                FocusOn(pin);
                var from = (string)link["from"];
                ShowToast(from != null ? $"{from} sent you this deal." : "A friend sent you this deal.");
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
            finally
            {
                openingShare = false;
            }
        }

        // ---------------------------------------------------------------- sign-in

        /// <summary>Lyte asks for an account only when something is kept: privacy first, then the code by email.</summary>
        void LyteSignIn(Action then)
        {
            if (PlayerPrefs.GetInt("hl.privacy", 0) < PrivacyVersion) ShowPrivacy(() => ShowSignIn(then));
            else ShowSignIn(then);
        }

        // ---------------------------------------------------------------- the gift pin

        /// <summary>
        /// The first five minutes: a new player (not signed in, never done it) finds a deal
        /// at their feet. Keeping it signs them in and saves it, and that's the end of it.
        /// </summary>
        void UpdateGift()
        {
            if (!Features.Lyte || giftAsked || !Location.HasFix) return;
            if (PlayerPrefs.GetInt(TutorialKey, 0) == 1) return;
            giftAsked = true;
            if (Supabase.SignedIn)
            {
                // Someone who already has an account doesn't need it.
                EndTutorial();
                return;
            }
            _ = PlaceGift();
        }

        async Task PlaceGift()
        {
            JObject gift = null;
            try
            {
                gift = await Supabase.Rpc("lyte_gift", new JObject { ["lat"] = Location.Lat, ["lng"] = Location.Lng }) as JObject;
            }
            catch (Exception)
            {
                // A plain welcome pin, then.
            }
            if (Supabase.SignedIn) return;
            giftDropId = (string)gift?["dropId"];
            // A few steps ahead of the player, so it isn't under the arrow.
            giftPin = new DropInfo
            {
                Id = "gift",
                Type = "offer",
                Title = giftDropId != null ? "A gift for you" : "Welcome to Hololoco",
                OwnerName = (string)gift?["business"] ?? "Hololoco",
                OwnerKind = "business",
                Savings = (string)gift?["savings"] ?? "Deals from places nearby",
                Description = giftDropId != null
                    ? $"Your first deal, from {(string)gift["business"]}. Keep it, then use it at their counter."
                    : "Businesses put deals on this map. Save the ones you like and use them at the counter.",
                Rarity = "common",
                ObjectId = "gift",
                Lat = Location.Lat + 0.00006,
                Lng = Location.Lng,
                Size = 3,
            };
            ApplyFilter();
            // Said once the map is at the player's feet: not over a friend's deal, or a place they're looking at.
            var said = false;
            root.schedule.Execute(() =>
            {
                if (giftPin == null || selectedDrop == giftPin)
                {
                    said = true;
                    return;
                }
                if (openingShare || mode != Mode.Map || panel != null || card.resolvedStyle.display != DisplayStyle.None || !Map.Following) return;
                said = true;
                ShowToast("There's a gift at your feet. Tap it.");
            }).Every(500).Until(() => said);
        }

        void GiftButtons(VisualElement buttons)
        {
            buttons.Add(Action(giftDropId != null ? "Keep it" : "Get started", () => LyteSignIn(async () =>
            {
                if (giftDropId != null)
                {
                    try
                    {
                        await Supabase.Rpc("lyte_save", new JObject { ["drop_id"] = giftDropId });
                        ShowToast($"It's on your Saved list. Use it at {giftPin?.OwnerName ?? "the business"}'s counter.");
                    }
                    catch (Exception e)
                    {
                        ShowToast(Words.For(e));
                    }
                }
                EndTutorial();
                await RefreshSaved();
                OpenPanel("saved");
            }), "primary"));
            buttons.Add(Text("You'll sign in with your email. No password.", "muted small center mt-8"));
        }

        void EndTutorial()
        {
            PlayerPrefs.SetInt(TutorialKey, 1);
            PlayerPrefs.Save();
            if (giftPin == null) return;
            if (selectedDrop == giftPin) CloseCard();
            giftPin = null;
            ApplyFilter();
        }
    }
}
