// Explore (agreed with the user 2026-12-09): the middle button. A mode for finding deals,
// clearly apart from the plain map: a glowing frame, "Exploring · deals only" and Done,
// events hidden, businesses' storefronts showing. A ring, built from the map's own pulse,
// shows where a scan will go: around you while you (or your sight) are inside it, else
// "Over there" with a dotted line back to you. Scans are bag items (kind, size, length,
// rarity): Deal and Foresight work anywhere in the city; Secret sight and Deep only around
// you. Using one lights its circle for its minutes; what it shows comes from app_nearby.
// Tools: a Watch eye (private, opens when a deal appears within 50 m) and AR view (the
// old Scan). One free scan a day; earned ones wait to be taken.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Hololoco
{
    public partial class App
    {
        bool exploring;
        const float ExplorePitch = 75f;
        float pitchBeforeExplore = 52f, distanceBeforeExplore = 320f;
        /// <summary>Held scans (bag items), scans waiting to be taken, scans running, and your eyes.</summary>
        JArray scanItems = new(), owedScans = new(), activeScans = new(), eyes = new();
        int eyesLeft = 3;
        bool dailyWaiting;
        /// <summary>Deals beyond sight that a running scan shows, and deals that open in the next day.</summary>
        List<DropInfo> scanned = new(), upcoming = new();
        string scanPick;
        float exploreFetchedAt = -999f;
        bool exploreBusy;
        /// <summary>Area ids that just went off (a strong sweep), and until when.</summary>
        readonly Dictionary<string, float> bursts = new();

        VisualElement markerLayer, exploreFrame, exploreHead, scanChips, exploreSheet;
        Label aimLabel;
        readonly Dictionary<string, (VisualElement view, double lat, double lng)> markers = new();

        // Storefronts: businesses that finished their setup, near where the map looks.
        JArray businesses = new();
        double bizLat = double.NaN, bizLng;
        float bizAt = -999f;
        bool fetchingBiz;

        static readonly Color DealColour = new(0f, 0.47f, 0.54f), ForeColour = new(0.6f, 0.36f, 0f),
            SecretColour = new(0.95f, 0.69f, 0.23f), DeepColour = new(0.18f, 0.64f, 0.42f), EyeColour = new(0.08f, 0.13f, 0.17f);

        static Color ScanColour(string kind) => kind switch
        {
            "fore" => ForeColour,
            "secret" => SecretColour,
            "deep" => DeepColour,
            _ => DealColour,
        };

        // ---------------------------------------------------------------- building

        /// <summary>Storefronts and eyes, over the map and under the pins' cards.</summary>
        void BuildMarkers()
        {
            markerLayer = Div("markers");
            markerLayer.pickingMode = PickingMode.Ignore;
            root.Add(markerLayer);
        }

        /// <summary>The frame, the head, the running scans and the sheet. Added before the bar.</summary>
        void BuildExplore()
        {
            exploreFrame = Div("explore-frame");
            exploreFrame.pickingMode = PickingMode.Ignore;
            root.Add(exploreFrame);

            aimLabel = Text("", "aim-label");
            aimLabel.pickingMode = PickingMode.Ignore;
            root.Add(aimLabel);

            exploreHead = Div("explore-head");
            var pill = Div("explore-pill");
            pill.Add(Text("Exploring · deals only"));
            var done = new Tap("Done", ExitExplore);
            done.AddToClassList("explore-done");
            pill.Add(done);
            exploreHead.Add(pill);
            root.Add(exploreHead);

            scanChips = Div("scan-chips");
            scanChips.pickingMode = PickingMode.Ignore;
            root.Add(scanChips);

            exploreSheet = Div("explore-sheet");
            root.Add(exploreSheet);
        }

        // ---------------------------------------------------------------- the sheet: three levels

        /// <summary>
        /// How much of the Explore sheet shows: 0 all of it (big scan cards, what the scan does, the
        /// button and tools); 1 the scan cards at two-thirds size, the button and the tools; 2 only its
        /// handle, a bar snug on the bottom bar. Swipe down a level, up a level; a tap goes up one.
        /// </summary>
        int sheetLevel;
        /// <summary>At the middle level: a scan card was tapped, so the Scan button and tools show too.</summary>
        bool midOpen;
        bool exploreDragging, exploreDragMoved;
        float exploreDragFrom, exploreDragAt, exploreSpeedY;

        void SetSheetLevel(int level)
        {
            var next = Mathf.Clamp(level, 0, 2);
            if (next != sheetLevel) midOpen = false; // a new level starts with just its cards
            sheetLevel = next;
            if (exploreSheet == null) return;
            exploreSheet.EnableInClassList("mid-open", midOpen);
            exploreSheet.style.translate = new Translate(0, 0);
            exploreSheet.EnableInClassList("level-mid", sheetLevel == 1);
            exploreSheet.EnableInClassList("level-low", sheetLevel == 2);
        }

        /// <summary>The handle (and, at the top level, the heading): drag down or up a level, or tap.</summary>
        void MakeSheetGrab(VisualElement grab)
        {
            grab.RegisterCallback<PointerDownEvent>(e =>
            {
                exploreDragging = true;
                exploreDragMoved = false;
                exploreDragFrom = e.position.y;
                exploreDragAt = Time.time;
                exploreSpeedY = 0f;
                grab.CapturePointer(e.pointerId);
            });
            grab.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (!exploreDragging || !grab.HasPointerCapture(e.pointerId)) return;
                var dy = e.position.y - exploreDragFrom;
                if (Mathf.Abs(dy) > 8f) exploreDragMoved = true;
                var dt = Mathf.Max(Time.time - exploreDragAt, 0.001f);
                exploreSpeedY = Mathf.Lerp(exploreSpeedY, e.deltaPosition.y / dt, 0.5f);
                exploreDragAt = Time.time;
                // It follows the finger a little, then settles on its new level when let go.
                exploreSheet.style.translate = new Translate(0, Mathf.Clamp(dy, -40f, 160f));
            });
            grab.RegisterCallback<PointerUpEvent>(e =>
            {
                if (!exploreDragging) return;
                exploreDragging = false;
                if (grab.HasPointerCapture(e.pointerId)) grab.ReleasePointer(e.pointerId);
                var dy = e.position.y - exploreDragFrom;
                if (!exploreDragMoved) SetSheetLevel(sheetLevel == 0 ? 1 : sheetLevel - 1); // a tap: up a level
                else if (dy > 30f || exploreSpeedY > 600f) SetSheetLevel(sheetLevel + 1);
                else if (dy < -30f || exploreSpeedY < -600f) SetSheetLevel(sheetLevel - 1);
                else SetSheetLevel(sheetLevel);
            });
        }

        // ---------------------------------------------------------------- in and out

        void ToggleExplore()
        {
            if (exploring) ExitExplore();
            else EnterExplore();
        }

        /// <summary>Explore, optionally with a scan picked (from the bag) or looking at a running scan's area (the map's pill).</summary>
        void EnterExplore(string pick = null, JToken focusScan = null)
        {
            if (!Supabase.SignedIn)
            {
                ShowSignIn();
                return;
            }
            if (!Location.HasFix)
            {
                ShowToast("Finding your location…");
                return;
            }
            if (exploring && focusScan == null) return;
            if (pick != null) scanPick = pick;
            if (!exploring)
            {
                // Kept, to go back to the map just as it was.
                distanceBeforeExplore = Map.Distance;
                pitchBeforeExplore = Map.Pitch;
            }
            exploring = true;
            ClosePanel();
            CloseCard();
            root.AddToClassList("exploring");
            // A more top-down look: a scanner, not the street view, and a big ring fits with less fog.
            Map.Pitch = ExplorePitch;
            Map.MaxDistance = 4000f; // the zoom cap: 4 km out at most
            if (focusScan != null)
            {
                // From the map's pill: straight to that scan's area, with the sheet down to its bar.
                var radius = (float?)focusScan["radiusM"] ?? 500f;
                Map.Distance = Mathf.Clamp(radius * 2.6f, 300f, Map.MaxDistance);
                Map.LookAt((double)focusScan["lat"], (double)focusScan["lng"]);
                sheetLevel = 2;
            }
            else
            {
                ZoomToPick();
                sheetLevel = 0;
            }
            SetNavSelected("scan");
            RenderExploreSheet();
            ApplyFilter();
            UpdateChrome();
            _ = RefreshExplore();
            _ = RefreshBusinesses(true);
        }

        void ExitExplore()
        {
            exploring = false;
            root.RemoveFromClassList("exploring");
            // Back to the map as it was: its tilt and zoom (so its tiles and buildings come straight
            // back), following you again.
            Map.Pitch = pitchBeforeExplore;
            Map.MaxDistance = 1200f;
            Map.Distance = Mathf.Clamp(distanceBeforeExplore, 60f, 1050f);
            Map.Recenter();
            Map.RaiseBuildings();
            SetNavSelected("map");
            ApplyFilter();
            UpdateChrome();
        }

        /// <summary>The map zooms so the chosen scan's ring fits.</summary>
        void ZoomToPick()
        {
            var size = PickedSize();
            Map.Distance = Mathf.Clamp(size * 2.6f, 300f, Map.MaxDistance);
        }

        // ---------------------------------------------------------------- data

        /// <summary>
        /// The phone's time zone as a name the database knows ("America/Chicago"): on Android .NET's
        /// TimeZoneInfo.Local.Id isn't one, so it comes from Java.
        /// </summary>
        static string ZoneId()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var zones = new AndroidJavaClass("java.util.TimeZone");
                using var zone = zones.CallStatic<AndroidJavaObject>("getDefault");
                var id = zone.Call<string>("getID");
                if (!string.IsNullOrEmpty(id)) return id;
            }
            catch (Exception)
            {
                // Fall back to .NET's.
            }
#endif
            return TimeZoneInfo.Local.Id;
        }

        /// <summary>app_explore: today's free scan, your scans, waiting ones, running ones, eyes and streak.</summary>
        async Task RefreshExplore()
        {
            if (exploreBusy || !Supabase.SignedIn) return;
            exploreBusy = true;
            exploreFetchedAt = Time.time;
            try
            {
                var zone = ZoneId();
                var result = await Supabase.Rpc("app_explore", new JObject { ["time_zone"] = zone });
                TakeExplore(result);
            }
            catch (Exception e)
            {
                if (exploring) ShowToast(Words.For(e));
            }
            finally
            {
                exploreBusy = false;
            }
        }

        void TakeExplore(JToken result)
        {
            // In order: today's free one, then Deal, Foresight, Secret sight, Deep, each small and short first.
            scanItems = new JArray((result["scans"] as JArray ?? new JArray())
                .OrderBy(x => (string)x["source"] == "daily" ? 0 : 1)
                .ThenBy(x => KindOf(x) switch { "deal" => 0, "fore" => 1, "secret" => 2, _ => 3 })
                .ThenBy(SizeOf).ThenBy(MinutesOf));
            owedScans = result["owed"] as JArray ?? new JArray();
            activeScans = result["active"] as JArray ?? new JArray();
            eyes = result["eyes"] as JArray ?? new JArray();
            eyesLeft = (int?)result["eyesLeft"] ?? 3;
            dailyWaiting = (bool?)result["dailyWaiting"] ?? false;
            if (result["player"] is JObject p) SetPlayer(p);
            if (scanPick == null || scanItems.All(s => (string)s["id"] != scanPick)) scanPick = (string)scanItems.FirstOrDefault()?["id"];
            SyncMarkers();
            if (exploring) RenderExploreSheet();
        }

        /// <summary>What app_nearby says about scans: running ones, what they show, and eyes.</summary>
        void TakeNearbyScans(JToken result)
        {
            activeScans = result["scans"] as JArray ?? activeScans;
            eyes = result["eyes"] as JArray ?? eyes;
            scanned = (result["scanned"] as JArray ?? new JArray()).Select(DropInfo.From).ToList();
            upcoming = (result["upcoming"] as JArray ?? new JArray()).Select(DropInfo.From).ToList();
            SyncMarkers();
        }

        async Task ClaimScans()
        {
            try
            {
                var result = await Supabase.Rpc("claim_scans", new JObject());
                TakeExplore(result);
                ShowToast((bool?)result["bagFull"] == true
                    ? "Your bag is full. The rest wait until there's room."
                    : "Your scans are in your bag.");
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        /// <summary>Storefronts within about 6 km of where the map looks, fetched again as it moves far.</summary>
        async Task RefreshBusinesses(bool force = false)
        {
            if (fetchingBiz || !Supabase.SignedIn || !Map.FocusLatLng(out var lat, out var lng)) return;
            var moved = double.IsNaN(bizLat) ? float.MaxValue : Geo.Distance(bizLat, bizLng, lat, lng);
            if (!force && moved < 2500f && Time.time - bizAt < 300f) return;
            fetchingBiz = true;
            bizAt = Time.time;
            try
            {
                var dLat = 0.06;
                var dLng = 0.06 / Math.Max(Math.Cos(lat * Math.PI / 180.0), 0.2);
                var result = await Supabase.Rpc("app_businesses", new JObject
                {
                    ["west"] = lng - dLng, ["south"] = lat - dLat, ["east"] = lng + dLng, ["north"] = lat + dLat,
                });
                businesses = result as JArray ?? new JArray();
                bizLat = lat;
                bizLng = lng;
                SyncMarkers();
            }
            catch (Exception)
            {
                // Keep what was there; the next move tries again.
            }
            finally
            {
                fetchingBiz = false;
            }
        }

        // ---------------------------------------------------------------- aiming

        JToken PickedScan() => scanItems.FirstOrDefault(s => (string)s["id"] == scanPick);

        static string KindOf(JToken scan) => (string)scan?["scan"]?["kind"] ?? "deal";
        static int SizeOf(JToken scan) => (int?)scan?["scan"]?["sizeM"] ?? 500;
        static int MinutesOf(JToken scan) => (int?)scan?["scan"]?["minutes"] ?? 5;
        static bool HereOnly(JToken scan) => KindOf(scan) is "secret" or "deep";

        float PickedSize() => PickedScan() is { } s ? SizeOf(s) : 500f;

        /// <summary>
        /// Where a scan would go. Around you while the map follows you, or the middle of the map is
        /// within the ring's size (or your sight) of you: then the ring sits on you. Else over there.
        /// </summary>
        (double lat, double lng, bool over, float metres) Aim()
        {
            if (!Location.HasFix) return (0, 0, false, 0);
            if (Map.Following || !Map.FocusLatLng(out var lat, out var lng)) return (Location.Lat, Location.Lng, false, 0);
            var metres = Geo.Distance(Location.Lat, Location.Lng, lat, lng);
            return metres <= Mathf.Max(PickedSize(), Map.SightRadius)
                ? (Location.Lat, Location.Lng, false, metres)
                : (lat, lng, true, metres);
        }

        bool lastOver;
        string lastPickDrawn;

        /// <summary>Every frame: the circles on the map, the ring's words, the countdowns, the markers.</summary>
        void UpdateExplore()
        {
            if (mode != Mode.Map) return;
            var areas = new List<MapView.Area>();
            foreach (var s in activeScans)
            {
                if (!TryTime(s["endsAt"], out var ends) || !TryTime(s["startedAt"], out var started)) continue;
                var total = (float)(ends - started).TotalSeconds;
                var left = (float)(ends - DateTime.UtcNow).TotalSeconds;
                if (left <= 0) continue;
                var id = (string)s["id"];
                areas.Add(new MapView.Area
                {
                    Id = "scan:" + id,
                    Lat = (double)s["lat"],
                    Lng = (double)s["lng"],
                    Radius = (float?)s["radiusM"] ?? 500f,
                    Colour = ScanColour((string)s["kind"]),
                    Period = 4f,
                    Left = total > 0 ? left / total : 0f,
                    Fill = true,
                    BurstUntil = bursts.TryGetValue(id, out var until) ? until : 0f,
                });
            }
            foreach (var e in eyes)
                areas.Add(new MapView.Area
                {
                    Id = "eye:" + (string)e["id"],
                    Lat = (double)e["lat"],
                    Lng = (double)e["lng"],
                    Radius = 50f,
                    Colour = (bool?)e["open"] == true ? SecretColour : EyeColour,
                    Period = 3f,
                });

            var showAim = exploring && panel == null && card.style.display != DisplayStyle.Flex && Location.HasFix;
            if (showAim)
            {
                var aim = Aim();
                var size = PickedSize();
                areas.Add(new MapView.Area
                {
                    Id = "aim",
                    Lat = aim.lat,
                    Lng = aim.lng,
                    Radius = size,
                    Colour = aim.over ? ForeColour : DealColour,
                    Period = 2f,
                });
                // The ring's words, just under its bottom edge on screen.
                var south = aim.lat - size / 111320.0;
                if (Map.ScreenOf(south, aim.lng, out var s) && root.panel != null)
                {
                    var p = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(s.x, Screen.height - s.y));
                    aimLabel.text = aim.over ? $"Over there · {Words.Distance(aim.metres)} away" : $"Around you · {Words.ScanSpec(SizeOf(PickedScan()), MinutesOf(PickedScan())).Split('·')[0].Trim()}";
                    aimLabel.EnableInClassList("over", aim.over);
                    var w = float.IsNaN(aimLabel.resolvedStyle.width) ? 0f : aimLabel.resolvedStyle.width;
                    aimLabel.style.translate = new Translate(p.x - w / 2f, p.y + 6f);
                    // Only over the open map: not under the sheet or the bar.
                    var sheetTop = exploreSheet.worldBound.yMin;
                    aimLabel.style.display = float.IsNaN(sheetTop) || p.y + 40f < sheetTop ? DisplayStyle.Flex : DisplayStyle.None;
                }
                else aimLabel.style.display = DisplayStyle.None;
                if (aim.over != lastOver || scanPick != lastPickDrawn)
                {
                    lastOver = aim.over;
                    lastPickDrawn = scanPick;
                    RenderExploreSheet();
                }
            }
            else aimLabel.style.display = DisplayStyle.None;
            Map.SetAreas(areas);

            UpdateScanChips();
            PlaceMarkers();
            if (exploring && Time.time - exploreFetchedAt > 60f) _ = RefreshExplore();
            if ((exploring || pinFilter is "all" or "business") && Time.time - bizAt > 5f) _ = RefreshBusinesses();
        }

        static bool TryTime(JToken t, out DateTime utc)
        {
            utc = default;
            if (t == null) return false;
            if (t.Type == JTokenType.Date)
            {
                utc = t.Value<DateTime>().ToUniversalTime();
                return true;
            }
            return DateTime.TryParse((string)t, null,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out utc);
        }

        float chipsAt;

        /// <summary>"Deal scan · 1.5 km · 12:40", one for each scan running.</summary>
        void UpdateScanChips()
        {
            if (Time.time - chipsAt < 0.5f) return;
            chipsAt = Time.time;
            scanChips.Clear();
            var running = new List<(JToken scan, TimeSpan left)>();
            foreach (var s in activeScans)
            {
                if (!TryTime(s["endsAt"], out var ends)) continue;
                var left = ends - DateTime.UtcNow;
                if (left.TotalSeconds > 0) running.Add((s, left));
            }
            static string Clock(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";

            // On the map: one small pill under the filters, out of the way; tap it for Explore.
            scanChips.EnableInClassList("on-map", !exploring);
            scanChips.pickingMode = !exploring && running.Count > 0 ? PickingMode.Position : PickingMode.Ignore;
            if (!exploring)
            {
                if (running.Count == 0) return;
                var soonest = running.OrderBy(r => r.left).First();
                var pill = Div("scan-chip");
                pill.Add(Div("scan-dot scan-" + ((string)soonest.scan["kind"] ?? "deal")));
                pill.Add(Text(running.Count == 1
                    ? $"{Words.ScanName((string)soonest.scan["kind"])} · {Clock(soonest.left)}"
                    : $"{running.Count} scans · {Clock(soonest.left)}"));
                var focus = soonest.scan;
                pill.AddManipulator(new Clickable(() => EnterExplore(null, focus)));
                scanChips.Add(pill);
                return;
            }

            // Exploring: each one, soonest to end first, up to three and how many more.
            foreach (var (s, left) in running.OrderBy(r => r.left).Take(3))
            {
                var chip = Div("scan-chip");
                chip.Add(Div("scan-dot scan-" + ((string)s["kind"] ?? "deal")));
                var size = (int?)s["radiusM"] ?? 500;
                chip.Add(Text($"{Words.ScanName((string)s["kind"])} · {(size >= 1000 ? $"{size / 1000f:0.#} km" : $"{size} m")} · {Clock(left)}"));
                scanChips.Add(chip);
            }
            if (running.Count > 3) scanChips.Add(Text($"and {running.Count - 3} more", "scan-more"));
        }

        // ---------------------------------------------------------------- the sheet

        void RenderExploreSheet()
        {
            if (exploreSheet == null) return;
            exploreSheet.Clear();
            var aim = Aim();
            var picked = PickedScan();
            var used = (int?)player?["bagUsed"] ?? 0;
            var slots = (int?)player?["bagSlots"] ?? 10;

            // The handle and top line: swipe down a level for more of the map, up (or tap) for more of the sheet.
            var grab = Div("explore-grab");
            grab.Add(Div("handle"));
            var top = Div("explore-row explore-full-only");
            top.Add(Text(aim.over ? $"Over there · {Words.Distance(aim.metres)} away" : "Around you", "explore-where"));
            top.Add(Text($"{scanItems.Count} {(scanItems.Count == 1 ? "SCAN" : "SCANS")} · {used} OF {slots} SPACES", "explore-space"));
            grab.Add(top);
            exploreSheet.Add(grab);
            MakeSheetGrab(grab);

            if (owedScans.Count > 0)
            {
                var waiting = Notice("star", owedScans.Count == 1 ? "1 scan you earned is waiting" : $"{owedScans.Count} scans you earned are waiting", "rare");
                waiting.AddToClassList("explore-waiting");
                waiting.AddToClassList("explore-full-only");
                waiting.Add(Action("Take", () => _ = ClaimScans(), "secondary"));
                exploreSheet.Add(waiting);
            }
            if (dailyWaiting)
            {
                var full = Notice("bag", "Today's free scan is waiting for a space in your bag.", "warm");
                full.AddToClassList("explore-waiting");
                full.AddToClassList("explore-full-only");
                exploreSheet.Add(full);
            }

            var row = new ScrollView(ScrollViewMode.Horizontal)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                verticalScrollerVisibility = ScrollerVisibility.Hidden,
            };
            row.AddToClassList("scan-row");
            row.AddToClassList("explore-body");
            foreach (var s in scanItems)
            {
                var id = (string)s["id"];
                var blocked = aim.over && HereOnly(s);
                var daily = (string)s["source"] == "daily";
                var scanCard = Div("scan-card");
                scanCard.EnableInClassList("selected", id == scanPick);
                scanCard.EnableInClassList("blocked", blocked);
                var rarity = (string)s["rarity"];
                scanCard.Add(Text(rarity == "epic" ? "Epic" : Words.Rarity(rarity), "chip " + RarityClass("chip", "offer", rarity)));
                scanCard.Add(Text(Words.ScanName(KindOf(s)).Replace(" scan", ""), "scan-name"));
                scanCard.Add(Text(Words.ScanSpec(SizeOf(s), MinutesOf(s)), "scan-spec"));
                scanCard.Add(Text(blocked ? "Around you only" : daily ? "Free today" : HereOnly(s) ? "Around you only" : "Anywhere",
                    "scan-note" + (blocked ? " danger" : daily ? " warm" : "")));
                scanCard.AddManipulator(new Clickable(() =>
                {
                    scanPick = id;
                    // At the middle level, picking a scan lifts the sheet to show the Scan button and tools.
                    if (sheetLevel == 1) midOpen = true;
                    ZoomToPick();
                    RenderExploreSheet();
                }));
                row.Add(scanCard);
            }
            if (scanItems.Count > 0) exploreSheet.Add(row);

            var cantFire = picked == null || (aim.over && HereOnly(picked));
            exploreSheet.Add(Text(picked == null
                ? "No scans in your bag. A free one comes every day, and you earn more from streaks, level-ups, quests and visits."
                : KindOf(picked) switch
                {
                    "fore" => "Shows deals inside the ring that open in the next 24 hours.",
                    "secret" => "Shows secret rare and epic deals within 500 m of you.",
                    "deep" => "Every scan at once within 500 m of you: deals, ones opening soon, and secrets.",
                    _ => "Shows the deals inside the ring. You still go there to collect them.",
                } + (picked == null ? "" : $" It stays lit for {MinutesOf(picked)} min."), "explore-desc explore-full-only"));

            var fire = Action(picked == null ? "No scans left"
                : cantFire ? "This one only works around you"
                : (aim.over ? "Scan over there" : "Scan around you") + $" · {MinutesOf(picked)} min",
                () => { if (!cantFire) _ = UseScan(picked); }, cantFire ? "secondary" : "primary");
            fire.AddToClassList("explore-fire");
            fire.AddToClassList("explore-body");
            fire.AddToClassList("explore-action");
            fire.SetEnabled(!cantFire);
            exploreSheet.Add(fire);

            var tools = Div("explore-tools explore-body explore-action");
            tools.Add(Text("TOOLS"));
            tools.Add(Action(eyesLeft > 0 ? $"Place a watcher · {eyesLeft}" : "Watchers all out", () => _ = PlaceEye(), "secondary"));
            var ar = Action("AR view", () =>
            {
                if (Aim().over)
                {
                    ShowToast("AR shows what's around you. Bring the ring back to your dot.");
                    return;
                }
                ExitExplore();
                Scan();
            }, "secondary");
            ar.SetEnabled(!aim.over);
            tools.Add(ar);
            exploreSheet.Add(tools);
            SetSheetLevel(sheetLevel);
        }

        // ---------------------------------------------------------------- acting

        async Task UseScan(JToken scan)
        {
            if (!Location.HasFix)
            {
                ShowToast("Finding your location…");
                return;
            }
            var aim = Aim();
            try
            {
                var result = await Supabase.Rpc("use_scan", new JObject
                {
                    ["item_id"] = (string)scan["id"],
                    ["lat"] = Location.Lat,
                    ["lng"] = Location.Lng,
                    ["at_lat"] = aim.lat,
                    ["at_lng"] = aim.lng,
                    ["accuracy_m"] = Mathf.Max(Location.Accuracy, 1f),
                    ["mock"] = Location.Mocked,
                });
                bursts[(string)result["id"]] = Time.time + 2.4f;
                // Down to its bar, so the map shows what the scan lights up.
                SetSheetLevel(2);
                var kind = (string)result["kind"];
                var deals = (int?)result["deals"] ?? 0;
                var soon = (int?)result["upcoming"] ?? 0;
                var secrets = (int?)result["secrets"] ?? 0;
                var found = new List<string>();
                if (deals > 0 && kind != "secret") found.Add(deals == 1 ? "1 deal" : $"{deals} deals");
                if (soon > 0) found.Add(soon == 1 ? "1 opening soon" : $"{soon} opening soon");
                if (secrets > 0) found.Add(secrets == 1 ? "1 secret" : $"{secrets} secrets");
                ShowToast(found.Count > 0
                    ? $"{Words.ScanName(kind)} found {string.Join(", ", found)}. They stay lit for {MinutesOf(scan)} min."
                    : $"{Words.ScanName(kind)} found nothing there. Try somewhere else.");
                if (result["player"] is JObject p) SetPlayer(p);
                scanPick = null;
                await RefreshExplore();
                await RefreshNearby(Location.Lat, Location.Lng);
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        async Task PlaceEye()
        {
            if (eyesLeft <= 0)
            {
                ShowToast("All three of your watchers are out. Tap one on the map to take it back.");
                return;
            }
            var aim = Aim();
            try
            {
                await Supabase.Rpc("place_eye", new JObject { ["lat"] = aim.lat, ["lng"] = aim.lng });
                ShowToast("Your watcher is on that spot. Only you can see it, and its eye opens when a deal shows up within 50 m.");
                await RefreshExplore();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        void AskRemoveEye(JToken eye)
        {
            var open = (bool?)eye["open"] == true;
            var box = Overlay("at-bottom");
            var overlay = box.parent;
            box.Add(Text(open ? "Your watcher's eye opened" : "Your watcher is watching", "display"));
            box.Add(Text(open
                ? "A deal appeared or opened within 50 m of it. Go and look, or use a scan there."
                : "Only you can see it. It opens when a deal appears or opens within 50 m, and it fades after 7 days.", "muted mt-8"));
            var buttons = Div("stack mt-8");
            buttons.Add(Action("Look there", () =>
            {
                overlay.RemoveFromHierarchy();
                Map.LookAt((double)eye["lat"], (double)eye["lng"]);
            }, "primary"));
            buttons.Add(Action("Take the watcher back", () =>
            {
                overlay.RemoveFromHierarchy();
                _ = RemoveEye((string)eye["id"]);
            }, "secondary"));
            buttons.Add(Action("Close", () => overlay.RemoveFromHierarchy(), "link"));
            box.Add(buttons);
        }

        async Task RemoveEye(string id)
        {
            try
            {
                await Supabase.Rpc("remove_eye", new JObject { ["eye_id"] = id });
                await RefreshExplore();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        // ---------------------------------------------------------------- storefronts and eyes on the map

        bool ShowShops => exploring || pinFilter is "all" or "business";

        void SyncMarkers()
        {
            if (markerLayer == null) return;
            var want = new Dictionary<string, (JToken j, bool eye)>();
            if (ShowShops)
                foreach (var b in businesses) want["shop:" + (string)b["id"]] = (b, false);
            foreach (var e in eyes) want["eye:" + (string)e["id"] + ((bool?)e["open"] == true ? ":open" : "")] = (e, true);
            foreach (var key in markers.Keys.Where(k => !want.ContainsKey(k)).ToList())
            {
                markers[key].view.RemoveFromHierarchy();
                markers.Remove(key);
            }
            foreach (var (key, (j, eye)) in want)
            {
                if (markers.ContainsKey(key)) continue;
                VisualElement view;
                if (eye)
                {
                    var open = (bool?)j["open"] == true;
                    view = Div("eye-marker" + (open ? " open" : ""));
                    view.Add(new Icon(open ? "eye" : "eye-shut", 22));
                    var eyeJson = j;
                    view.AddManipulator(new Clickable(() => AskRemoveEye(eyeJson)));
                }
                else
                {
                    view = Div("shop-marker");
                    var icon = Div("shop-icon");
                    icon.Add(new Icon("shop", 14));
                    view.Add(icon);
                    var name = (string)j["name"] ?? "A business";
                    view.Add(Text(name));
                    view.AddManipulator(new Clickable(() => ShowToast(exploring
                        ? $"{name}. Its deals show inside a Deal scan's ring."
                        : $"{name}. Use Explore to scan for its deals.")));
                }
                markerLayer.Add(view);
                markers[key] = (view, (double)j["lat"], (double)j["lng"]);
            }
            Icon.Repaint(markerLayer);
        }

        void PlaceMarkers()
        {
            if (root.panel == null || markerLayer == null) return;
            var show = mode == Mode.Map && panel == null;
            markerLayer.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            if (!show) return;
            foreach (var (view, lat, lng) in markers.Values)
            {
                if (!Map.ScreenOf(lat, lng, out var s))
                {
                    view.style.visibility = Visibility.Hidden;
                    continue;
                }
                var p = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(s.x, Screen.height - s.y));
                view.style.visibility = Visibility.Visible;
                var vw = float.IsNaN(view.resolvedStyle.width) ? 0f : view.resolvedStyle.width;
                var vh = float.IsNaN(view.resolvedStyle.height) ? 0f : view.resolvedStyle.height;
                view.style.translate = new Translate(p.x - vw / 2f, p.y - vh / 2f);
            }
        }

        /// <summary>"Opens in 25 min", "Opens 6:00 pm", "Opens tomorrow 9:00 am" (in the phone's time).</summary>
        static string OpensWords(DropInfo d)
        {
            if (d?.OpensAt == null) return "Opens soon";
            var at = d.OpensAt.Value.ToLocalTime();
            var minutes = (at - DateTime.Now).TotalMinutes;
            if (minutes < 60) return $"Opens in {Math.Max(1, (int)Math.Ceiling(minutes))} min";
            var time = at.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant();
            return at.Date == DateTime.Now.Date ? $"Opens {time}" : $"Opens tomorrow {time}";
        }

        // ---------------------------------------------------------------- scans in the bag

        /// <summary>A scan from the bag: what it is, and Use it in Explore, Send to a friend or Drop.</summary>
        void ShowScanItem(JToken item)
        {
            var box = Overlay("at-bottom");
            var overlay = box.parent;
            void Close() => overlay.RemoveFromHierarchy();
            var bar = Div("sheet-bar");
            bar.Add(Div("handle"));
            var x = Div("close-x");
            x.Add(new Icon("close", 20));
            x.AddManipulator(new Clickable(Close));
            bar.Add(x);
            box.Add(bar);
            var rarity = (string)item["rarity"];
            box.Add(Text(rarity == "epic" ? "Epic" : Words.Rarity(rarity), "chip " + RarityClass("chip", "offer", rarity)));
            box.Add(Text(Words.ScanName(KindOf(item)), "display mt-8"));
            box.Add(Text(Words.ScanSpec(SizeOf(item), MinutesOf(item)), "strong lead mt-4"));
            box.Add(Text(KindOf(item) switch
            {
                "fore" => "Shows deals in its ring that open in the next 24 hours. Works around you or anywhere in the city.",
                "secret" => "Shows secret rare and epic deals within 500 m of you. Works around you only.",
                "deep" => "Every scan at once within 500 m of you. Works around you only.",
                _ => "Shows the deals in its ring. Works around you or anywhere in the city.",
            }, "muted mt-8"));
            var daily = (string)item["source"] == "daily";
            if (daily) box.Add(Text("Today's free scan. It can't be given away, and it's gone at midnight.", "muted small mt-8"));
            var actions = Div("stack mt-8");
            actions.Add(Action("Use it in Explore", () =>
            {
                Close();
                EnterExplore((string)item["id"]);
            }, "primary"));
            if ((bool?)item["tradeable"] ?? false)
            {
                var row = Div("buttons tight");
                row.Add(Action("Drop", () => { Close(); ChooseDrop(item); }, "secondary"));
                row.Add(Action("Send to a friend", () => { Close(); _ = GiveToFriend(item); }, "secondary"));
                actions.Add(row);
            }
            box.Add(actions);
            DragToClose(box, bar, Close);
        }
    }
}
