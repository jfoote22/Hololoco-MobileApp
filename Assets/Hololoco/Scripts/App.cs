// The Hololoco app. Its look comes from the skin (Skin.cs and Resources/Skins);
// Daylight is the default, and people pick another under Me > Look.
//
//   Map (home)  a tilted 3D map with your avatar and a pin for each drop nearby,
//               cards for the closest ones, and a drop's card when you tap one:
//               "Open in AR" when you're close, or "Walk there". Filters along the
//               top choose the pins: All, Events (games, shows and giveaways around
//               town that Hololoco found), Businesses, Quests, or Mine. On the top
//               of a pin's card (its handle, "3 of 12 · swipe for the next" and its
//               name), swiping sideways goes from pin to pin, nearest first, and the
//               camera glides to each; dragging up and down opens and closes a
//               spot's list, and takes one thing from a list back to it.
//   Quests      the quest you're on, stop by stop, and quests starting nearby.
//   Scan        opens AR on every pin within your sight (the map's pulsing ring), one
//               item for each pin: what's close enough to capture stands at its spot,
//               and what's farther is a beam of light its way until you get close.
//               Tap one to see it (and switch between the things at a shared pin), and
//               tap it again or Capture to take it.
//   AR          the item's own 3D model, standing on the ground and staying put while
//               you walk around it: from the map, at its spot on the map (GPS and
//               compass); from the bag, right in front of you. A chip says which way
//               it is. Capture it, or pick it up (an item someone left, or your own
//               message or object back off the map), leave it, take a photo.
//   Bag         what you've collected, turning on a turntable: View in AR, Redeem (a code
//               for the counter), drop it here for friends or anyone, send it to a friend.
//   Me          level and XP, the Look (skin), settings, your trading name, sign out.
//   +           leave a message where you're standing.
//
// Everything goes through the database functions in the website's docs/app-api.md.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UIElements;
using UnityEngine.XR.ARFoundation;

namespace Hololoco
{
    public partial class App : MonoBehaviour
    {
        public UIDocument Document;
        public Location Location;
        public MapView Map;
        public Camera MapCamera;
        public Camera ArCamera;
        public ARSession Session;
        public Encounter Encounter;
        public Preview Preview;
        [Tooltip("The monkey by the side of the screen. It's there only in AR.")]
        public Companion Companion;

        enum Mode { Map, Encounter, ViewItem }
        Mode mode = Mode.Map;
        float arSince;
        string panel; // null (just the map), "quests", "bag", "me" or "drop"

        VisualElement root, pinLayer, top, tools, nav, page, card, arUi, banner, levelFill;
        readonly Dictionary<string, (VisualElement pin, DropInfo drop)> pins = new();
        string selectedPin;
        float pinsSortedAt;
        ScrollView nearbyStrip, pageScroll;
        /// <summary>Me > Settings: the cards of what's nearby along the bottom of the map.</summary>
        bool showStrip = true;
        Label status, toast, levelText, avatarLetter, countPill;
        Icon compassIcon;
        StyleSheet skinSheet;
        float toastUntil, bannerUntil;

        List<DropInfo> nearby = new();
        /// <summary>Approved events and giveaways across town (app_found_nearby), farther than the player can see.</summary>
        List<DropInfo> aroundTown = new();
        /// <summary>app_nearby's far list: trail starts, your next trail stops, and collectibles shown from afar.</summary>
        List<DropInfo> afar = new();
        /// <summary>app_trails: trails you're on or finished, and ones starting nearby.</summary>
        JArray trails = new();
        /// <summary>A trail's next stop to show the way to once AR closes.</summary>
        DropInfo nextStop;
        double foundLat = double.NaN, foundLng;
        float foundAt = -999f;
        bool fetchingFound;

        /// <summary>
        /// What the map shows, in one row: everything, events, business drops, ways to go out (quests,
        /// community sets and hunts), collectibles, friends' or your own. Events and Quests each open
        /// a row of their own below.
        /// </summary>
        static readonly (string id, string label)[] Filters = Features.Lyte
            ? new[] { ("business", "Business"), ("mine", "Mine") }
            : new[]
            {
                ("all", "All"), ("events", "Events"), ("business", "Business"), ("quests", "Quests"),
                ("collections", "Collections"), ("friends", "Friends"), ("mine", "Mine"),
            };
        /// <summary>Under Quests: one kind, or all three while none is picked (questKind null).</summary>
        static readonly (string id, string label)[] QuestKinds = { ("quests", "Quests"), ("tours", "Community"), ("trails", "Hunts") };
        string questKind;
        string pinFilter = "all";
        ScrollView filters, questFilters;

        /// <summary>Under Events: how far, and what kind. Null and 0 mean any.</summary>
        string eventType;
        float eventWithin;
        static readonly float[] EventDistances = { 0f, 1609.344f, 4828.032f, 16093.44f };
        ScrollView eventFilters;

        /// <summary>What's at each spot on the map: drops within about 10 m share a pin.</summary>
        readonly Dictionary<string, List<DropInfo>> spots = new();
        JArray bag = new();
        JArray myQuests = new();
        JArray nearbyQuests = new();
        JObject player;
        // Only my_player says these (a capture's player doesn't), so they're kept apart.
        bool tester, testMode;
        DropInfo selectedDrop;
        DropInfo encounterDrop;
        /// <summary>The bag's tab: offers, objects, messages, events or collectibles.</summary>
        string bagFilter = "offers";
        double lastLat, lastLng;
        float lastFetch = -999f;
        bool fetching;
        HashSet<string> alerted = new();
        DropInfo bannerDrop;

        static readonly (string id, string name)[] Looks =
        {
            ("note", "Speech bubble"), ("heart", "Heart"), ("star", "Star"), ("gift", "Gift box"), ("cup", "Coffee cup"), ("pizza", "Pizza slice"),
            ("burger", "Burger"), ("popcorn", "Popcorn"),
        };

        // ================================================================ start

        void Start()
        {
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            Skin.Load();
            root = Document.rootVisualElement;
            var layout = Resources.Load<StyleSheet>("hololoco");
            if (layout != null) root.styleSheets.Add(layout);
            root.AddToClassList("app");
            root.pickingMode = PickingMode.Ignore;
            LoadAlerted();
            BuildChrome();
            ApplySkin(Skin.Current);
            Skin.Changed += ApplySkin;
            Map.IsOverUi = OverUi;
            Map.SwipesOverUi = OnCardTop;
            Map.Swiped = SwipeToPin;
            Map.SwipedUp = ExpandSpot;
            Map.SetBuildings(PlayerPrefs.GetInt("hl.buildings", 1) == 1);
            // Lyte shows every deal around, so there's no sight ring.
            Map.ShowSightRing = !Features.Lyte;
            Map.SetNames(PlayerPrefs.GetInt("hl.businessNames", 1) == 1, PlayerPrefs.GetInt("hl.streetNames", 1) == 1);
            showStrip = PlayerPrefs.GetInt("hl.strip", 1) == 1;
            SetMode(Mode.Map);
            Arrival.CounterOpened += _ =>
            {
                ShowToast(Features.Bag ? "Counter card opened. Tap Redeem on a coupon from there." : "Counter card opened. Tap Redeem on a deal.");
                OpenPanel(Features.Bag ? "bag" : "saved");
            };
            Arrival.ShareOpened += code => _ = OpenShared(code);
            Arrival.Start(this);
            if (Features.ClosedAlerts) Alerts.Resume();
            // Lyte: the map first. Privacy and an account come with redeeming or sharing (LyteSignIn).
            if (Features.Lyte) _ = RefreshSaved();
            // Everyone sees what Hololoco keeps, and agrees, before anything else.
            else if (PlayerPrefs.GetInt("hl.privacy", 0) < PrivacyVersion)
                ShowPrivacy(() =>
                {
                    if (!Supabase.SignedIn) ShowSignIn();
                });
            else if (!Supabase.SignedIn) ShowSignIn();
            _ = RefreshPlayer();
            _ = SendPrivacy();
        }

        void OnDestroy() => Skin.Changed -= ApplySkin;

        /// <summary>Swaps the skin's style sheet and recolours the map and gems.</summary>
        void ApplySkin(Skin skin)
        {
            if (skinSheet != null) root.styleSheets.Remove(skinSheet);
            skinSheet = Resources.Load<StyleSheet>(skin.Sheet);
            if (skinSheet != null) root.styleSheets.Add(skinSheet);
            foreach (var s in Skin.All) root.EnableInClassList("skin-" + s.Id, s == skin);
            Map.SetLook(skin);
            Icon.Repaint(root);
            if (panel != null) RenderPanel();
        }

        void BuildChrome()
        {
            // Pins for the drops, under everything else.
            pinLayer = Div("pins");
            pinLayer.pickingMode = PickingMode.Ignore;
            root.Add(pinLayer);
            BuildMarkers();

            // Top: your level (opens Me), how much is nearby, and a compass that points the map north.
            top = Div("top");
            var pill = Div("level-pill");
            pill.AddManipulator(new Clickable(() => OpenPanel("me")));
            avatarLetter = Text("?", "avatar");
            pill.Add(avatarLetter);
            var column = Div("level-col");
            levelText = Text("Level 1", "strong small");
            column.Add(levelText);
            var levelBar = Div("level-bar");
            levelFill = Div("level-fill");
            levelBar.Add(levelFill);
            column.Add(levelBar);
            pill.Add(column);
            // Lyte keeps levels underneath only.
            if (!Features.Levels) pill.style.display = DisplayStyle.None;
            top.Add(pill);
            countPill = Text("", "count-pill");
            countPill.style.display = DisplayStyle.None;
            top.Add(countPill);
            top.Add(Div("top-spacer"));
            var compass = Round("compass", () => Map.Bearing = 0f);
            compassIcon = compass.Q<Icon>();
            top.Add(compass);
            root.Add(top);

            // Which pins the map shows. The choice is kept between visits.
            pinFilter = PlayerPrefs.GetString("hl.pins", "all");
            // Community and Hunts were filters of their own; now they're under Quests.
            if (pinFilter == "tours" || pinFilter == "trails")
            {
                questKind = pinFilter;
                pinFilter = "quests";
            }
            if (Filters.All(f => f.id != pinFilter)) pinFilter = Filters[0].id;
            filters = new ScrollView(ScrollViewMode.Horizontal)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                verticalScrollerVisibility = ScrollerVisibility.Hidden,
            };
            filters.AddToClassList("filters");
            foreach (var (id, label) in Filters)
            {
                var chip = new Tap(label, () => SetFilter(id));
                chip.AddToClassList("filter");
                chip.name = id;
                filters.Add(chip);
            }
            MarkFilter();
            root.Add(filters);

            eventFilters = new ScrollView(ScrollViewMode.Horizontal)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                verticalScrollerVisibility = ScrollerVisibility.Hidden,
            };
            eventFilters.AddToClassList("filters");
            eventFilters.AddToClassList("subfilters");
            root.Add(eventFilters);

            // Under Quests: Quests, Community and Hunts, each on or off (none on shows all three).
            questFilters = new ScrollView(ScrollViewMode.Horizontal)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                verticalScrollerVisibility = ScrollerVisibility.Hidden,
            };
            questFilters.AddToClassList("filters");
            questFilters.AddToClassList("subfilters");
            foreach (var (id, label) in QuestKinds)
            {
                var chip = new Tap(label, () =>
                {
                    questKind = questKind == id ? null : id;
                    MarkQuestKinds();
                    ApplyFilter();
                });
                chip.AddToClassList("filter");
                chip.name = id;
                questFilters.Add(chip);
            }
            MarkQuestKinds();
            root.Add(questFilters);

            // Both of those rows start under the Events chip, and follow the top row as it scrolls.
            filters.Q("events")?.RegisterCallback<GeometryChangedEvent>(_ => AlignSubRows());
            filters.horizontalScroller.valueChanged += _ => AlignSubRows();

            tools = Div("tools");
            tools.Add(Round("recenter", () => { ClosePanel(); Map.Recenter(); }));
            if (Features.Drops) tools.Add(Round("plus", () => OpenPanel("drop")));
            root.Add(tools);

            status = Text("", "status");
            status.pickingMode = PickingMode.Ignore;
            root.Add(status);

            banner = Div("banner");
            banner.style.display = DisplayStyle.None;
            banner.AddManipulator(new Clickable(() =>
            {
                banner.style.display = DisplayStyle.None;
                if (bannerDrop != null) SelectDrop(bannerDrop);
            }));
            root.Add(banner);

            nearbyStrip = new ScrollView(ScrollViewMode.Horizontal)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                verticalScrollerVisibility = ScrollerVisibility.Hidden,
            };
            nearbyStrip.AddToClassList("nearby");
            root.Add(nearbyStrip);

            // Directions: the next turn where the filters are; walk or drive, how long and how far
            // where the nearby cards are.
            routeTurn = Div("route-turn");
            routeTurnIcon = new Icon("straight", 34);
            routeTurn.Add(routeTurnIcon);
            var turnText = Div("route-turn-text");
            routeTurnWords = Text("Finding the way…", "title");
            routeTurnIn = Text("", "strong mt-2");
            turnText.Add(routeTurnWords);
            turnText.Add(routeTurnIn);
            routeTurn.Add(turnText);
            routeTurn.AddManipulator(new Clickable(ShowRouteSteps));
            routeTurn.style.display = DisplayStyle.None;
            root.Add(routeTurn);

            routeBar = Div("route-bar");
            routeModes = Div("route-modes");
            foreach (var (id, icon) in new[] { ("walk", "walk"), ("drive", "car") })
            {
                var chip = Div("route-mode");
                chip.name = id;
                chip.Add(new Icon(icon, 20));
                chip.Add(Text(""));
                chip.AddManipulator(new Clickable(() => _ = SetTravel(id)));
                routeModes.Add(chip);
            }
            routeBar.Add(routeModes);
            var endRoute = Div("close-x");
            endRoute.Add(new Icon("close", 20));
            endRoute.AddManipulator(new Clickable(EndDirections));
            routeBar.Add(endRoute);
            routeSummary = Text("", "lead strong mt-12");
            routeBar.Add(routeSummary);
            routeDest = Text("", "muted one-line mt-2");
            routeDest.AddManipulator(new Clickable(() =>
            {
                if (routeTo != null) SelectDrop(routeTo);
            }));
            routeBar.Add(routeDest);
            var routeLinks = Div("row route-links");
            routeLinks.Add(Action("Steps", ShowRouteSteps, "link"));
            routeLinks.Add(Action("Open in Google Maps", () =>
            {
                if (routeTo != null) OpenDirections(routeTo, routeMode);
            }, "link"));
            routeBar.Add(routeLinks);
            routeBar.style.display = DisplayStyle.None;
            root.Add(routeBar);

            page = Div("page");
            pageScroll = new ScrollView(ScrollViewMode.Vertical)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                verticalScrollerVisibility = ScrollerVisibility.Hidden,
            };
            pageScroll.AddToClassList("page-scroll");
            Preview.TileViewport = pageScroll;
            pageScroll.contentContainer.AddToClassList("page-body");
            page.Add(pageScroll);
            root.Add(page);

            BuildExplore();

            // The bottom bar: Events (or Map, from the Events list), Quests, Explore, Bag, Me.
            // Lyte: Map, Saved, Me.
            nav = Div("nav");
            var navItems = Features.Lyte
                ? new[] { ("map", "map", "Map"), ("saved", "bag", "Saved"), ("me", "me", "Me") }
                : new[] { ("map", "map", "Map"), ("quests", "quests", "Quests"), ("scan", "explore", "Explore"), ("bag", "bag", "Bag"), ("me", "me", "Me") };
            foreach (var (id, icon, label) in navItems)
            {
                var item = Div("nav-item");
                item.name = id;
                if (id == "scan")
                {
                    item.AddToClassList("nav-scan");
                    var disc = Div("scan-disc");
                    disc.pickingMode = PickingMode.Ignore;
                    disc.Add(new Icon("explore", 28));
                    item.Add(disc);
                }
                else
                {
                    var pillBox = Div("nav-pill");
                    pillBox.pickingMode = PickingMode.Ignore;
                    pillBox.Add(new Icon(icon, 24));
                    item.Add(pillBox);
                }
                var words = new Label(label) { pickingMode = PickingMode.Ignore };
                words.AddToClassList("nav-label");
                item.Add(words);
                if (id == "me")
                {
                    // Friend requests waiting and notes unread.
                    meBadge = Text("", "nav-badge");
                    meBadge.pickingMode = PickingMode.Ignore;
                    meBadge.style.display = DisplayStyle.None;
                    item.Add(meBadge);
                }
                item.AddManipulator(new Clickable(() => NavTapped(id)));
                nav.Add(item);
            }
            root.Add(nav);

            card = Div("card-sheet");
            card.style.display = DisplayStyle.None;
            root.Add(card);

            arUi = Div("ar");
            arUi.pickingMode = PickingMode.Ignore;
            arUi.style.display = DisplayStyle.None;
            root.Add(arUi);

            toast = Text("", "toast");
            toast.pickingMode = PickingMode.Ignore;
            toast.style.display = DisplayStyle.None;
            root.Add(toast);

            SetNavSelected("map");
        }

        bool OverUi(Vector2 screen)
        {
            if (root?.panel == null) return false;
            var p = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(screen.x, Screen.height - screen.y));
            var picked = root.panel.Pick(p);
            return picked != null && picked != root;
        }

        // ================================================================ modes and what's showing

        void SetMode(Mode next)
        {
            var ar = next != Mode.Map;
            if (ar && mode == Mode.Map) arSince = Time.time;
            mode = next;
            Session.enabled = ar;
            ArCamera.enabled = ar;
            MapCamera.enabled = !ar;
            if (Companion != null) Companion.Show(ar);
            if (ar) RenderSettings.fog = false;
            if (ar)
            {
                card.style.display = DisplayStyle.None;
                Preview.SetVisible(false);
            }
            else
            {
                scanning = false;
                collecting = false;
                Encounter.Clear();
                if (panel != null) RenderPanel();
                if (nextStop != null)
                {
                    var stop = nextStop;
                    nextStop = null;
                    ShowTrailStop(stop);
                }
            }
            UpdateChrome();
        }

        /// <summary>Shows what belongs on screen for the mode, the open page and the open card.</summary>
        void UpdateChrome()
        {
            var onMap = mode == Mode.Map;
            var cardOpen = card.style.display == DisplayStyle.Flex;
            var mapClear = onMap && panel == null && !placing;
            var routing = routeTo != null;
            var exploreClear = mapClear && exploring;
            Show(exploreFrame, exploreClear);
            Show(exploreHead, exploreClear);
            Show(exploreSheet, exploreClear && !cardOpen);
            Show(scanChips, mapClear && !routing && Features.Explore);
            Show(top, mapClear && !exploring);
            Show(filters, mapClear && !routing && !exploring);
            Show(eventFilters, mapClear && !routing && !exploring && pinFilter == "events");
            Show(questFilters, mapClear && !routing && !exploring && pinFilter == "quests");
            root.EnableInClassList("with-subfilters", mapClear && !routing && !exploring && (pinFilter == "events" || pinFilter == "quests"));
            root.EnableInClassList("routing", mapClear && routing);
            Show(routeTurn, mapClear && routing);
            Show(routeBar, mapClear && routing && !cardOpen);
            Show(pinLayer, mapClear || (onMap && placing));
            Show(tools, mapClear && !cardOpen);
            Show(nearbyStrip, mapClear && !cardOpen && !routing && !exploring && showStrip && nearbyStrip.childCount > 0);
            Show(page, onMap && panel != null);
            Show(nav, onMap && !cardOpen && !placing);
            Show(arUi, !onMap);
            if (!mapClear) banner.style.display = DisplayStyle.None;
        }

        static void Show(VisualElement e, bool show) => e.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;

        void NavTapped(string id)
        {
            // Any other button leaves Explore first.
            if (exploring && id != "scan") ExitExplore();
            switch (id)
            {
                case "map" when !Features.Events:
                    // Lyte: always the way back to the map, on you.
                    CloseCard();
                    if (panel != null) ClosePanel();
                    Map.Recenter();
                    Map.RaiseBuildings();
                    break;
                case "map":
                    // One button for both: on the map it opens the Events list; anywhere else it's the way back to the map.
                    CloseCard();
                    if (panel == null) OpenPanel("events");
                    else
                    {
                        // Back to the map on you, the buildings rising up.
                        ClosePanel();
                        Map.Recenter();
                        Map.RaiseBuildings();
                    }
                    break;
                case "quests":
                    // One button for three pages: each tap goes on to the next (Quests, Community, Hunts).
                    CloseCard();
                    OpenPanel(QuestsNext());
                    break;
                case "scan":
                    // Explore: a mode for finding deals with scans. AR (the old Scan) is one of its tools.
                    CloseCard();
                    ToggleExplore();
                    break;
                default:
                    OpenPanel(id);
                    break;
            }
        }

        void SetNavSelected(string id)
        {
            foreach (var item in nav.Children())
                item.EnableInClassList("selected", item.name == id || (item.name == "map" && id == "events"));
            UpdateMapToggle();
            UpdateQuestToggle();
            Icon.Repaint(nav);
        }

        /// <summary>Which of the Quests button's three pages is open (counting their makers), or null.</summary>
        string QuestSection() => panel switch
        {
            "quests" or "makequest" => "quests",
            "community" => "community",
            "hunts" => "hunts",
            "maketrail" or "trail" or "trailstop" => IsTour(editKind) ? "community" : "hunts",
            _ => null,
        };

        /// <summary>Where the Quests button goes: Quests from anywhere else, then Community, Hunts and round again.</summary>
        string QuestsNext() => QuestSection() switch
        {
            "quests" => "community",
            "community" => "hunts",
            _ => "quests",
        };

        string questToggleShows;

        /// <summary>The second button says where it goes next, the way the first says Events or Map.</summary>
        void UpdateQuestToggle()
        {
            var item = nav.Q("quests");
            if (item == null) return;
            var shows = QuestsNext();
            if (shows == questToggleShows) return;
            questToggleShows = shows;
            var pill = item.Q(className: "nav-pill");
            pill?.Clear();
            pill?.Add(new Icon(shows == "community" ? "community" : shows == "hunts" ? "hunt" : "quests", 24));
            var words = item.Q<Label>(className: "nav-label");
            if (words != null) words.text = shows == "community" ? "Community" : shows == "hunts" ? "Hunts" : "Quests";
        }

        string mapToggleShows;

        /// <summary>The first button: Events while the map shows, Map anywhere else.</summary>
        void UpdateMapToggle()
        {
            var item = nav.Q("map");
            if (item == null || !Features.Events) return;
            var shows = panel == null ? "events" : "map";
            if (shows == mapToggleShows) return;
            mapToggleShows = shows;
            var pill = item.Q(className: "nav-pill");
            pill?.Clear();
            pill?.Add(new Icon(shows == "events" ? "calendar" : "map", 24));
            var words = item.Q<Label>(className: "nav-label");
            if (words != null) words.text = shows == "events" ? "Events" : "Map";
        }

        void OpenPanel(string id)
        {
            panel = id;
            card.style.display = DisplayStyle.None;
            Preview.SetVisible(false);
            SetNavSelected(id == "drop" ? "map" : id == "friends" || id == "notes" ? "me" : QuestSection() != null ? "quests" : id);
            RenderPanel();
            pageScroll.scrollOffset = Vector2.zero;
            UpdateChrome();
            if (id == "bag") _ = RefreshBag();
            if (id == "saved") _ = RefreshSaved();
            if (id == "me") _ = RefreshPlayer();
            if (id == "events") _ = RefreshEvents();
            if (id == "quests") _ = RefreshQuests();
            if (id == "community" || id == "hunts") _ = RefreshTrails();
            if (id == "friends" || id == "me") _ = RefreshFriends();
        }

        void ClosePanel()
        {
            panel = null;
            Preview.SetVisible(false);
            SetNavSelected("map");
            UpdateChrome();
        }

        void CloseCard() => CloseCard(false);

        /// <summary>Closes the pin's card; a pin Locate put on the map goes with it, unless it's kept.</summary>
        void CloseCard(bool keepLocated)
        {
            if (located != null && !keepLocated && routeTo != located)
            {
                located = null;
                ApplyFilter();
            }
            EndSheet();
            spotScrolledTo = 0f;
            card.style.display = DisplayStyle.None;
            ClearOverviewRoute();
            MarkSelectedPin(null);
            UpdateChrome();
        }

        /// <summary>The middle button: AR on every pin within sight, or the way to the nearest one.</summary>
        void Scan()
        {
            if (!Location.HasFix)
            {
                ShowToast("Finding your location…");
                return;
            }
            if (!Supabase.SignedIn)
            {
                ShowSignIn();
                return;
            }
            scanTaken.Clear();
            scanChoice.Clear();
            if (ScanSpots().Count == 0)
            {
                var open = nearby.Where(CanTake).OrderBy(DistanceTo).ToList();
                if (open.Count == 0)
                {
                    ShowToast("Nothing to scan around here yet.");
                    return;
                }
                ClosePanel();
                SelectDrop(open[0]);
                ShowToast($"Nothing within sight yet. The nearest is {Words.Distance(DistanceTo(open[0]))} away.");
                return;
            }
            ClosePanel();
            encounterDrop = null;
            scanKey = null;
            card.style.display = DisplayStyle.None;
            ClearOverviewRoute();
            SetMode(Mode.Encounter);
            scanning = true;
            RenderArLooking();
            StartCoroutine(StartScanning());
        }

        // ---------------------------------------------------------------- scanning

        /// <summary>In Scan, rather than one drop: every pin within sight.</summary>
        bool scanning;
        /// <summary>The pin picked in Scan (a spot key), or null.</summary>
        string scanKey;
        /// <summary>What the player chose from a shared pin's list (its TakenId), by spot key.</summary>
        readonly Dictionary<string, string> scanChoice = new();
        /// <summary>What's gone in the bag since Scan opened (till the next nearby fetch says so).</summary>
        readonly HashSet<string> scanTaken = new();
        float scanUpdatedAt;
        bool scanCardStanding, collecting;
        /// <summary>At most this many standing items, and this many beams, nearest first.</summary>
        const int ScanMostStanding = 12, ScanMostBeams = 12;

        static string TakenId(DropInfo d) => d.Loose ? "item:" + d.ItemId : d.Id;

        /// <summary>
        /// One entry per pin within sight, nearest first: the thing to show for it. That's the
        /// one chosen from its list, else something that can still go in the bag, soonest
        /// event first, as its list orders them.
        /// </summary>
        List<(string key, DropInfo lead, float metres)> ScanSpots()
        {
            var found = new List<(string key, DropInfo lead, float metres)>();
            foreach (var pair in spots)
            {
                var left = ScanThings(pair.Key);
                if (left.Count == 0) continue;
                var lead = (scanChoice.TryGetValue(pair.Key, out var chosen) ? left.FirstOrDefault(d => TakenId(d) == chosen) : null)
                           ?? left.OrderByDescending(CanTake).First();
                var metres = DistanceTo(lead);
                if (metres <= Map.SightRadius) found.Add((pair.Key, lead, metres));
            }
            return found.OrderBy(s => s.metres).ToList();
        }

        /// <summary>What's at a pin and not yet taken in this Scan, in its list's order.</summary>
        List<DropInfo> ScanThings(string key) => key != null && spots.TryGetValue(key, out var here)
            ? here.Where(d => d.Found == null && !scanTaken.Contains(TakenId(d))).OrderBy(d => d.Title).ToList()
            : new List<DropInfo>();

        IEnumerator StartScanning()
        {
            yield return Encounter.StartScan();
            if (mode != Mode.Encounter || !scanning) yield break;
            UpdateScan();
            // The nearest thing that can go in the bag and is close enough, as Scan used to open on.
            var first = ScanSpots().FirstOrDefault(s => CanTake(s.lead) && CloseEnough(s.lead) && Encounter.Has(s.key));
            SelectScanned(first.key);
        }

        /// <summary>Tells the AR view what to show now (every second, and after a change).</summary>
        void UpdateScan()
        {
            scanUpdatedAt = Time.time;
            // While something's being collected, its item stays as it is (the companion may be carrying it).
            if (!Encounter.Scanning || !Location.HasFix || collecting) return;
            var all = ScanSpots();
            var wants = all.Where(s => CloseEnough(s.lead)).Take(ScanMostStanding)
                .Concat(all.Where(s => !CloseEnough(s.lead)).Take(ScanMostBeams))
                .Select(s => new Encounter.ScanWant
                {
                    Key = s.key, Drop = s.lead, Near = CloseEnough(s.lead),
                    Offset = Geo.Offset(Location.Lat, Location.Lng, s.lead.Lat, s.lead.Lng),
                })
                .ToList();
            Encounter.UpdateScan(wants);
            // The picked pin may have gone, become the item itself, or changed what it shows.
            if (scanKey == null) return;
            var showing = Encounter.ScannedDrop(scanKey);
            if (showing == null) SelectScanned(null);
            else if (encounterDrop == null || TakenId(showing) != TakenId(encounterDrop) || Encounter.IsStanding(scanKey) != scanCardStanding)
                SelectScanned(scanKey);
            else encounterDrop = showing; // the same thing, as the latest fetch has it
        }

        void SelectScanned(string key)
        {
            SelectScannedQuietly(key);
            RenderScanCard();
        }

        /// <summary>Picks a pin without changing the card.</summary>
        void SelectScannedQuietly(string key)
        {
            Encounter.Select(key);
            scanKey = Encounter.SelectedKey;
            encounterDrop = Encounter.ScannedDrop(scanKey);
        }

        string AroundWords()
        {
            var all = Encounter.ScanCount;
            var close = Encounter.StandingCount;
            if (all == 0) return "Nothing within sight";
            return close > 0 ? $"{all} around you · {close} close" : $"{all} around you";
        }

        /// <summary>The card in Scan: the picked pin's thing (and the others there), or what's around.</summary>
        void RenderScanCard()
        {
            arUi.Clear();
            findingWords = null;
            var drop = encounterDrop;
            arUi.Add(ArTop(ExitScan, "pin", drop != null ? WhichWay() : AroundWords()));
            arUi.Add(Spacer());
            var box = Div("ar-card");
            var buttons = Div("buttons");
            if (drop == null)
            {
                box.Add(Text(AroundWords(), "strong"));
                box.Add(Text(Encounter.ScanCount == 0
                    ? "Everything within sight has gone in your bag. Walk on to find more."
                    : "Tap one to see what it is. The beams are farther away: walk toward one and the thing itself appears.",
                    "muted small mt-8"));
                buttons.Add(Action("Photo", TakePhoto, "secondary"));
                buttons.Add(Action("Done", ExitScan, "primary"));
            }
            else
            {
                var standing = Encounter.IsStanding(scanKey);
                scanCardStanding = standing;
                var take = CanTake(drop);
                var verb = drop.Loose && !drop.Mine ? "Pick up" : PickUpWords(drop);
                box.Add(drop.Found != null ? EventChip(drop.Found) : Chip(drop.Type, drop.Rarity));
                box.Add(Text(drop.Title, "display"));
                box.Add(Text(drop.Found != null ? Words.When(drop.Found) : drop.Savings ?? drop.OwnerName, "muted mt-4"));
                var here = ScanThings(scanKey);
                if (here.Count > 1)
                {
                    // Everything at this pin: tap one to show it instead.
                    box.Add(Text($"{here.Count} things at this pin", "strong small mt-12"));
                    var list = new ScrollView(ScrollViewMode.Vertical)
                    {
                        horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                        verticalScrollerVisibility = ScrollerVisibility.Hidden,
                    };
                    list.AddToClassList("scan-list");
                    var key = scanKey;
                    foreach (var thing in here)
                    {
                        var row = Div("spot-row");
                        if (TakenId(thing) == TakenId(drop)) row.AddToClassList("scan-row-on");
                        row.Add(Thumb(thing.Type, thing.Rarity, thing.ObjectId));
                        var words = Div("near-text");
                        words.Add(Text(thing.Title, "strong lead one-line"));
                        words.Add(Text(thing.Found != null ? Words.When(thing.Found) : thing.OwnerName, "muted small one-line mt-2"));
                        row.Add(words);
                        var chosen = thing;
                        row.AddManipulator(new Clickable(() =>
                        {
                            if (encounterDrop != null && TakenId(chosen) == TakenId(encounterDrop)) return;
                            scanChoice[key] = TakenId(chosen);
                            UpdateScan();
                            SelectScanned(key);
                        }));
                        list.Add(row);
                    }
                    box.Add(list);
                }
                box.Add(Text(!standing ? $"{Words.Distance(DistanceTo(drop))} away. Walk toward its beam and it appears."
                    : take ? $"Walk up to it, then tap it or {verb}."
                    : drop.Mine && !drop.OwnStop ? "This one is yours. It stays right there; walk around it."
                    : "You've collected this one. It stays right there; walk around it.", "muted small mt-8"));
                buttons.Add(Action("Photo", TakePhoto, "secondary"));
                if (standing && take) buttons.Add(Action(verb, () => _ = TakeInAr(), drop.Rarity == "rare" ? "rare" : "primary"));
                else buttons.Add(Action("Back", () => SelectScanned(null), "primary"));
            }
            box.Add(buttons);
            arUi.Add(box);
            Icon.Repaint(arUi);
        }

        void ExitScan()
        {
            scanning = false;
            SetMode(Mode.Map);
        }

        // ================================================================ every frame

        Rect safeArea;

        /// <summary>
        /// iPhone: keeps the interface clear of the notch, the Dynamic Island and the home bar
        /// (the map and the camera still fill the screen behind). Android draws the same as before.
        /// </summary>
        void FitSafeArea()
        {
#if UNITY_IOS
            if (root?.panel == null || Screen.safeArea == safeArea) return;
            safeArea = Screen.safeArea;
            var topLeft = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(safeArea.xMin, Screen.height - safeArea.yMax));
            var bottomRight = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(safeArea.xMax, Screen.height - safeArea.yMin));
            var whole = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(Screen.width, Screen.height));
            root.style.position = Position.Absolute;
            root.style.left = topLeft.x;
            root.style.top = topLeft.y;
            root.style.right = whole.x - bottomRight.x;
            root.style.bottom = whole.y - bottomRight.y;
#endif
        }

        void Update()
        {
            FitSafeArea();
            if (Location.HasFix) Map.SetPlayer(Location.Lat, Location.Lng, Location.Heading);
            status.text = Location.Denied ? "Hololoco needs your location to show what's around."
                : !Location.HasFix ? "Finding your location…" : "";
            // Only the long message wraps: a short one was measured on one line, then broken onto two.
            status.style.whiteSpace = Location.Denied ? WhiteSpace.Normal : WhiteSpace.NoWrap;
            Show(status, status.text.Length > 0 && mode == Mode.Map && panel == null);
            if (toast.style.display == DisplayStyle.Flex && Time.time > toastUntil) toast.style.display = DisplayStyle.None;
            if (banner.style.display == DisplayStyle.Flex && Time.time > bannerUntil) banner.style.display = DisplayStyle.None;
            if (compassIcon != null) compassIcon.style.rotate = new Rotate(new Angle(-Map.Bearing, AngleUnit.Degree));

            if (Location.HasFix)
            {
                var moved = Geo.Distance(lastLat, lastLng, Location.Lat, Location.Lng);
                if (!fetching && (moved > 25f || Time.time - lastFetch > 30f)) _ = RefreshNearby(Location.Lat, Location.Lng);
                var movedFar = double.IsNaN(foundLat) ? float.MaxValue : Geo.Distance(foundLat, foundLng, Location.Lat, Location.Lng);
                if (Features.Events && !fetchingFound && (movedFar > 1000f || Time.time - foundAt > 300f)) _ = RefreshFound(Location.Lat, Location.Lng);
            }
            UpdateGift();

            if (mode == Mode.Map && card.style.display == DisplayStyle.Flex && selectedDrop != null) RenderCardDistance();
            if (routeTo != null) UpdateDirections();
            if (mode == Mode.Map && panel == null) PlacePins();
            UpdateExplore();
            if (mode == Mode.Map) UpdateSheet();
            UpdateDragToClose();
            if (mode == Mode.Map) UpdateLookHeight();
            if (mode != Mode.Map) UpdateAr();
            HandleArTap();
        }

        /// <summary>In AR, tapping the item captures it (or picks it up), the same as the button.</summary>
        void HandleArTap()
        {
            if (mode != Mode.Encounter || Time.time - arSince < 0.5f || Input.touchCount != 1) return;
            var touch = Input.GetTouch(0);
            if (touch.phase != TouchPhase.Ended || OverUi(touch.position)) return;
            if (!Physics.Raycast(ArCamera.ScreenPointToRay(touch.position), out var hit, 40f, ~(1 << MapView.Layer | 1 << Preview.Layer))) return;
            if (scanning)
            {
                // A tap picks a pin; another tap on the picked one, when it's close, takes it.
                var key = Encounter.KeyAt(hit.collider);
                if (key == null || capturing || collecting) return;
                if (key == scanKey && Encounter.IsStanding(key) && CanTake(encounterDrop)) _ = TakeInAr();
                else SelectScanned(key);
            }
            else if (Encounter.IsPart(hit.collider) && CanTake(encounterDrop))
                _ = TakeInAr();
        }

        float arWordsAt;

        void UpdateAr()
        {
            if (Time.time - arWordsAt < 0.25f) return;
            arWordsAt = Time.time;
            if (Encounter.Finding && findingWords != null) findingWords.text = Encounter.FindingWords;
            if (scanning && Encounter.Scanning && Time.time - scanUpdatedAt >= 1f) UpdateScan();
            if (arChipWords != null && Encounter.Position != null) arChipWords.text = WhichWay();
            else if (arChipWords != null && scanning && scanKey == null && !collecting) arChipWords.text = AroundWords();
        }

        /// <summary>Where the item is from here: "Right here", "12 m ahead", "To your left · 12 m"…</summary>
        string WhichWay()
        {
            var at = Encounter.Position;
            if (at == null) return "";
            var cam = ArCamera.transform;
            var to = Vector3.ProjectOnPlane(at.Value - cam.position, Vector3.up);
            var metres = Encounter.SelectedMetres ?? to.magnitude;
            var ahead = Vector3.ProjectOnPlane(cam.forward, Vector3.up);
            var angle = ahead.sqrMagnitude > 0.001f ? Vector3.SignedAngle(ahead, to, Vector3.up) : 0f;
            var far = Words.Distance(metres);
            if (Mathf.Abs(angle) <= 30f) return metres < 4f ? "Right here" : $"{far} ahead";
            if (Mathf.Abs(angle) >= 140f) return $"Behind you · {far}";
            return angle > 0 ? $"To your right · {far}" : $"To your left · {far}";
        }

        // ================================================================ pins on the map

        static string SpotKey(DropInfo d) =>
            d.Lat.ToString("F4", System.Globalization.CultureInfo.InvariantCulture) + "," +
            d.Lng.ToString("F4", System.Globalization.CultureInfo.InvariantCulture);

        static string PlaceName(DropInfo d) =>
            d.Found != null && !string.IsNullOrEmpty(d.Found.Venue) ? d.Found.Venue : "Here";

        /// <summary>
        /// One pin per spot: drops within about 10 m share a pin, which shows how many.
        /// Tapping a shared pin lists everything there.
        /// </summary>
        void SyncPins(List<DropInfo> shown)
        {
            spots.Clear();
            foreach (var drop in shown)
            {
                var key = SpotKey(drop);
                if (!spots.TryGetValue(key, out var here)) spots[key] = here = new List<DropInfo>();
                here.Add(drop);
            }
            foreach (var key in pins.Keys.Where(k => !spots.ContainsKey(k)).ToList())
            {
                pins[key].pin.RemoveFromHierarchy();
                pins.Remove(key);
            }
            foreach (var (key, here) in spots)
            {
                var first = here[0];
                var count = here.Count;
                var label = count == 1 ? first.Title : $"{PlaceName(first)} · {count}";
                if (pins.TryGetValue(key, out var entry))
                {
                    // The same pin while it says the same thing; drawn again when it changes.
                    if (entry.pin.userData as string == label) { pins[key] = (entry.pin, first); continue; }
                    entry.pin.RemoveFromHierarchy();
                    pins.Remove(key);
                }
                var pin = Div("pin " + RarityClass("pin", first.Type, first.Rarity));
                pin.userData = label;
                if (here.All(d => d.Mine)) pin.AddToClassList("mine");
                if (first.Found != null) pin.AddToClassList("pin-event");
                if (first.Secret) pin.AddToClassList("pin-secret");
                if (here.All(d => d.Upcoming))
                {
                    pin.AddToClassList("pin-upcoming");
                    var when = Text(OpensWords(first), "pin-when");
                    when.pickingMode = PickingMode.Ignore;
                    pin.Add(when);
                }
                var words = Text(label, "pin-label strong one-line");
                words.pickingMode = PickingMode.Ignore;
                pin.Add(words);
                var disc = Div("pin-disc");
                disc.pickingMode = PickingMode.Ignore;
                disc.Add(new Icon(Icon.For(first.Type, first.ObjectId), 22));
                pin.Add(disc);
                var tail = Div("pin-tail");
                tail.pickingMode = PickingMode.Ignore;
                pin.Add(tail);
                if (count > 1)
                {
                    var badge = Text(count > 99 ? "99+" : count.ToString(), "pin-count");
                    badge.pickingMode = PickingMode.Ignore;
                    pin.Add(badge);
                }
                var spot = key;
                pin.AddManipulator(new Clickable(() => OpenSpot(spot)));
                pinLayer.Add(pin);
                pins[key] = (pin, first);
            }
            MarkSelectedPin(selectedPin);
            Icon.Repaint(pinLayer);
        }

        void OpenSpot(string key, bool down = false)
        {
            if (placing) return;
            if (!spots.TryGetValue(key, out var here) || here.Count == 0) return;
            if (here.Count == 1) SelectDrop(here[0], down);
            else ShowSpot(key, here, down);
        }

        // A pin's card is a sheet: drag its top down to leave just its first thing showing (more
        // of the map in view), and back up for all of it. Swiping from pin to pin opens it down.
        // A spot with several things: down shows the first of its list, up the whole list. A pin
        // with one thing (sheetIsDrop): down shows its heading, up its whole card.
        string sheetSpot;
        bool sheetDown, sheetDragging, sheetIsDrop;
        /// <summary>Dragged down from down: the card slides off the screen, then closes.</summary>
        bool sheetClosing;
        float sheetOffset, sheetDownOffset, sheetDragFrom, sheetDragStart, sheetSpeed, sheetMovedAt = -999f;
        ScrollView sheetList;
        VisualElement sheetFirstRow;
        Label sheetChip;
        int sheetCount;

        /// <summary>
        /// Everything at one spot, in a list to scroll: events soonest first. A row opens its card.
        /// Down (swiping from pin to pin), only the first shows until it's dragged or flicked up.
        /// </summary>
        void ShowSpot(string key, List<DropInfo> here, bool down = false, bool slideIn = false, float scrolledTo = 0f)
        {
            selectedDrop = null;
            MarkSelectedPin(key);
            ClearOverviewRoute();
            panel = null;
            SetNavSelected("map");
            card.Clear();
            card.style.display = DisplayStyle.Flex;

            card.Add(Div("handle"));
            AddPinCount(key);
            var first = here[0];
            var head = Div("spot-head");
            cardHead = head;
            sheetChip = new Tap("", () => { if (sheetDown) SetSheetDown(false); });
            AddClasses(sheetChip, "chip chip-plain");
            head.Add(sheetChip);
            head.Add(Text(PlaceName(first) == "Here" ? "Things at this spot" : PlaceName(first), "display"));
            if (first.Found != null && !string.IsNullOrEmpty(first.Found.Address)) head.Add(Text(first.Found.Address, "muted mt-2"));
            card.Add(head);
            var close = Div("close-x");
            close.Add(new Icon("close", 20));
            close.AddManipulator(new Clickable(CloseCard));
            card.Add(close);

            var list = new ScrollView(ScrollViewMode.Vertical)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                verticalScrollerVisibility = ScrollerVisibility.Hidden,
            };
            list.AddToClassList("spot-list");
            sheetFirstRow = null;
            foreach (var drop in here.OrderBy(d => d.Found?.Start ?? "").ThenBy(d => d.Title))
            {
                var row = Div("spot-row");
                row.Add(Thumb(drop.Type, drop.Rarity, drop.ObjectId));
                var words = Div("near-text");
                words.Add(drop.Found != null ? EventChip(drop.Found) : Chip(drop.Type, drop.Rarity));
                words.Add(Text(drop.Title, "strong lead one-line"));
                words.Add(Text(drop.Found != null ? Words.When(drop.Found) : drop.OwnerName, "muted small one-line mt-2"));
                row.Add(words);
                row.Add(new Icon("chevron", 18));
                var chosen = drop;
                row.AddManipulator(new Clickable(() =>
                {
                    spotScrolledTo = list.scrollOffset.y; // where to come back to
                    SelectDrop(chosen);
                }));
                list.Add(row);
                sheetFirstRow ??= row;
            }
            card.Add(list);

            sheetSpot = key;
            sheetIsDrop = false;
            sheetList = list;
            sheetCount = here.Count;
            sheetDown = down;
            sheetDragging = false;
            backTo = null;
            // Down (or coming back from one of its things), it comes up from below the screen
            // once its size is known (UpdateSheet).
            sheetOffset = down || slideIn ? float.NaN : 0f;
            card.style.translate = down || slideIn ? new Translate(0, Length.Percent(100)) : new Translate(0, 0);
            if (scrolledTo > 0f)
            {
                // The list has to be laid out before it can be scrolled.
                void Scroll(GeometryChangedEvent e)
                {
                    list.UnregisterCallback<GeometryChangedEvent>(Scroll);
                    list.scrollOffset = new Vector2(0f, scrolledTo);
                }
                list.RegisterCallback<GeometryChangedEvent>(Scroll);
            }
            sheetChip.text = SheetChipText();
            Icon.Repaint(card);
            UpdateChrome();
        }

        // One thing from a shared spot: drag its card down to go back to the spot's list,
        // scrolled to where it was.
        string backTo;
        bool backDragging;
        float backOffset, backDragFrom, backSpeed, spotScrolledTo;

        void BackToSpot()
        {
            if (backTo == null || !spots.TryGetValue(backTo, out var here) || here.Count < 2) return;
            ShowSpot(backTo, here, slideIn: true, scrolledTo: spotScrolledTo);
        }

        /// <summary>Every frame for one thing from a shared spot: its card follows a finger dragging it down.</summary>
        void UpdateBackDrag()
        {
            var height = card.layout.height;
            if (!(height > 0)) return;
            if (Input.touchCount > 0)
            {
                var touch = Input.GetTouch(0);
                if (touch.phase == TouchPhase.Began)
                {
                    backDragging = Input.touchCount == 1 && OnCardTop(touch.position);
                    backDragFrom = touch.position.y;
                    backSpeed = 0f;
                }
                else if (backDragging)
                {
                    var down = (backDragFrom - touch.position.y) * root.worldBound.height / Screen.height;
                    var before = backOffset;
                    backOffset = Mathf.Clamp(down, 0f, height);
                    if (Time.deltaTime > 0f) backSpeed = Mathf.Lerp(backSpeed, (backOffset - before) / Time.deltaTime, 0.5f);
                    if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled || Input.touchCount > 1)
                    {
                        backDragging = false;
                        // Far enough down, or flicked down: back to the list. Otherwise it springs back.
                        if (backOffset > height * 0.25f || (backSpeed > 500f && backOffset > 10f))
                        {
                            BackToSpot();
                            return;
                        }
                    }
                }
            }
            else backDragging = false;
            if (!backDragging) backOffset = backOffset < 0.5f ? 0f : Mathf.Lerp(backOffset, 0f, 1f - Mathf.Exp(-Time.deltaTime / 0.07f));
            card.style.translate = new Translate(0, backOffset);
        }

        string SheetChipText() => sheetDown ? $"{sheetCount} here · pull up for all" : $"{sheetCount} here";

        /// <summary>The card isn't a spot's sheet any more (a drop's card, or closed): back in place.</summary>
        void EndSheet()
        {
            sheetSpot = null;
            sheetIsDrop = false;
            sheetDragging = false;
            sheetClosing = false;
            backTo = null;
            backDragging = false;
            backOffset = 0f;
            card.style.translate = new Translate(0, 0);
        }

        void SetSheetDown(bool down)
        {
            sheetDown = down;
            if (sheetIsDrop) return;
            if (down && sheetList != null) sheetList.scrollOffset = Vector2.zero; // the first thing back at the top
            if (sheetChip != null) sheetChip.text = SheetChipText();
        }

        /// <summary>A flick up that started on the top of a pin's card while it's down: up it comes.</summary>
        bool ExpandSpot(Vector2 from)
        {
            if (mode != Mode.Map || panel != null || sheetSpot == null || !sheetDown || card.style.display != DisplayStyle.Flex) return false;
            if (!OnCardTop(from)) return false;
            SetSheetDown(false);
            return true;
        }

        /// <summary>The card's heading: the top of the card down to here is where swipes and drags work.</summary>
        VisualElement cardHead;

        /// <summary>
        /// The top of a pin's card: its handle, "3 of 12 · swipe for the next" and its name, down
        /// to the bottom of its heading. Swiping sideways here goes to the next pin, and dragging
        /// up and down moves the card. Not its buttons or close button; below the heading, the
        /// card only scrolls and taps, and the map itself only moves the map.
        /// </summary>
        bool OnCardTop(Vector2 screen)
        {
            if (mode != Mode.Map || panel != null || card.style.display != DisplayStyle.Flex || cardHead == null) return false;
            var inCard = false;
            foreach (var e in Picked(screen))
            {
                if (e is Tap || e.ClassListContains("close-x") || e.ClassListContains("pill-arrow") || e.ClassListContains("focus-tile")) return false;
                if (e == card) inCard = true;
            }
            if (!inCard) return false;
            var p = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(screen.x, Screen.height - screen.y));
            return p.y <= cardHead.worldBound.yMax;
        }

        /// <summary>Every frame: follows a finger dragging the sheet, then settles it down or up.</summary>
        void UpdateSheet()
        {
            if (card.style.display != DisplayStyle.Flex) return;
            if (sheetSpot == null)
            {
                if (backTo != null) UpdateBackDrag();
                return;
            }
            // Down, the card slides down until only the top of it shows: down to the bottom of a
            // spot's first row, or of one thing's heading, and a little room under that (empty: the
            // next row's padding, or the gap above what comes next).
            float keep;
            if (sheetIsDrop)
            {
                if (cardHead == null) return;
                keep = cardHead.worldBound.yMax - card.worldBound.yMin + 8f;
            }
            else
            {
                if (sheetFirstRow == null) return;
                keep = sheetList.worldBound.yMin - card.worldBound.yMin + sheetFirstRow.layout.yMax + 10f;
            }
            var height = card.layout.height;
            if (!(height > 0) || float.IsNaN(keep)) return;
            sheetDownOffset = Mathf.Max(0f, height - keep);
            if (float.IsNaN(sheetOffset)) sheetOffset = height; // just below the screen: slide up from there

            if (Input.touchCount > 0)
            {
                var touch = Input.GetTouch(0);
                if (touch.phase == TouchPhase.Began)
                {
                    sheetDragging = Input.touchCount == 1 && OnCardTop(touch.position);
                    sheetDragFrom = touch.position.y;
                    sheetDragStart = sheetOffset;
                    sheetSpeed = 0f;
                }
                else if (sheetDragging)
                {
                    var up = (touch.position.y - sheetDragFrom) * root.worldBound.height / Screen.height;
                    if (Mathf.Abs(up) > 10f) sheetMovedAt = Time.time; // a drag, not a tap
                    var before = sheetOffset;
                    // Past down it keeps following the finger, toward closing.
                    sheetOffset = Mathf.Clamp(sheetDragStart - up, 0f, height);
                    if (Time.deltaTime > 0f) sheetSpeed = Mathf.Lerp(sheetSpeed, (before - sheetOffset) / Time.deltaTime, 0.5f);
                    if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled || Input.touchCount > 1)
                    {
                        sheetDragging = false;
                        // From down, another drag down (far enough, or a flick) closes the card, as the X
                        // does. Otherwise a flick goes its way, or it settles wherever it's nearer.
                        var wasDown = sheetDragStart >= sheetDownOffset - 1f;
                        var past = sheetOffset - sheetDownOffset;
                        if (Mathf.Abs(up) > 10f && wasDown && (past > Mathf.Min(60f, (height - sheetDownOffset) * 0.35f) || (past > 10f && sheetSpeed < -500f)))
                            sheetClosing = true;
                        else if (Mathf.Abs(up) > 10f)
                            SetSheetDown(sheetSpeed > 500f ? false : sheetSpeed < -500f || sheetOffset > sheetDownOffset * 0.5f);
                    }
                }
            }
            else sheetDragging = false;

            if (!sheetDragging)
            {
                var target = sheetClosing ? height + 20f : sheetDown ? sheetDownOffset : 0f;
                sheetOffset = Mathf.Abs(sheetOffset - target) < 0.5f ? target : Mathf.Lerp(sheetOffset, target, 1f - Mathf.Exp(-Time.deltaTime / 0.07f));
                if (sheetClosing && sheetOffset >= height)
                {
                    // Off the screen: closed, back to the map.
                    CloseCard();
                    return;
                }
            }
            card.style.translate = new Translate(0, sheetOffset);
        }

        /// <summary>Moves each pin to its drop's spot on screen; nearer pins drawn on top.</summary>
        void PlacePins()
        {
            if (root.panel == null || pins.Count == 0) return;
            var depths = new List<(float z, VisualElement pin)>();
            foreach (var (pin, drop) in pins.Values)
            {
                if (!Map.ScreenOf(drop, out var s))
                {
                    pin.style.visibility = Visibility.Hidden;
                    continue;
                }
                var p = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(s.x, Screen.height - s.y));
                pin.style.visibility = Visibility.Visible;
                pin.style.translate = new Translate(p.x - 26f, p.y - 64f);
                depths.Add((s.z, pin));
            }
            if (Time.time - pinsSortedAt < 0.5f) return;
            pinsSortedAt = Time.time;
            foreach (var (_, pin) in depths.OrderByDescending(d => d.z)) pin.BringToFront();
            if (selectedPin != null && pins.TryGetValue(selectedPin, out var chosen)) chosen.pin.BringToFront();
        }

        void MarkSelectedPin(string id)
        {
            selectedPin = id;
            foreach (var (key, entry) in pins) entry.pin.EnableInClassList("selected", key == id);
        }

        // ---------------------------------------------------------------- swiping from pin to pin

        /// <summary>The pins on the map, nearest first: the order swiping goes through them.</summary>
        List<string> PinOrder() => pins.Keys.Where(spots.ContainsKey).OrderBy(k => spots[k].Min(Metres)).ToList();

        /// <summary>
        /// A swipe sideways on the top of a pin's card: the next pin out (to the left) or back in
        /// (to the right), going round. Its card opens and the camera glides to it.
        /// </summary>
        bool SwipeToPin(int direction)
        {
            if (mode != Mode.Map || panel != null) return false;
            var order = PinOrder();
            if (order.Count == 0) return false;
            var at = card.style.display == DisplayStyle.Flex && selectedPin != null ? order.IndexOf(selectedPin) : -1;
            var key = order[at < 0 ? 0 : (at + (direction < 0 ? 1 : -1) + order.Count) % order.Count];
            OpenSpot(key, down: true);
            var spot = spots[key][0];
            Map.LookAt(spot.Lat, spot.Lng);
            return true;
        }

        /// <summary>The interface element at a screen point, then each one it's inside.</summary>
        IEnumerable<VisualElement> Picked(Vector2 screen)
        {
            if (root?.panel == null) yield break;
            var p = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(screen.x, Screen.height - screen.y));
            for (var e = root.panel.Pick(p); e != null; e = e.parent) yield return e;
        }

        /// <summary>
        /// Where a pin the camera glides to goes: the middle of the map that shows, between the
        /// filters and the card, a little low because the pin stands above its spot.
        /// </summary>
        void UpdateLookHeight()
        {
            var height = root.worldBound.height;
            if (root.panel == null || !(height > 0)) return;
            var top = filters.worldBound.yMax;
            if (eventFilters.style.display == DisplayStyle.Flex) top = Mathf.Max(top, eventFilters.worldBound.yMax);
            if (questFilters.style.display == DisplayStyle.Flex) top = Mathf.Max(top, questFilters.worldBound.yMax);
            var cardOpen = card.style.display == DisplayStyle.Flex && card.worldBound.height > 0;
            var bottom = cardOpen ? card.worldBound.yMin : height * 0.75f;
            Map.LookHeight = float.IsNaN(top) || float.IsNaN(bottom) || bottom - top < 80f
                ? 0.5f
                : Mathf.Clamp(1f - ((top + bottom) / 2f + 30f) / height, 0.3f, 0.8f);
            // Exploring, you sit in the middle of the map above the Explore sheet.
            var sheetTop = exploreSheet != null && exploreSheet.style.display == DisplayStyle.Flex ? exploreSheet.worldBound.yMin : float.NaN;
            var headBottom = exploreHead != null ? exploreHead.worldBound.yMax : float.NaN;
            Map.FollowHeight = exploring && !float.IsNaN(sheetTop) && !float.IsNaN(headBottom) && sheetTop - headBottom > 80f
                ? Mathf.Clamp(1f - (headBottom + sheetTop) / 2f / height, 0.4f, 0.85f)
                : 0.5f;
        }

        /// <summary>
        /// The card's top line, under its handle: "‹ 3 of 12 · swipe for the next ›" in a pill, its
        /// arrows going to the pin before or after. With one pin it stays empty, so the X keeps its place.
        /// </summary>
        void AddPinCount(string key)
        {
            var line = Div("pin-count-line");
            var order = PinOrder();
            var at = order.IndexOf(key);
            if (order.Count > 1 && at >= 0)
            {
                var pill = Div("pin-count-pill");
                pill.Add(PillArrow("back", 1));
                pill.Add(Text($"{at + 1} of {order.Count} · swipe for the next", "muted small"));
                pill.Add(PillArrow("chevron", -1));
                line.Add(pill);
            }
            card.Add(line);
        }

        /// <summary>An arrow in the count pill: the same as a swipe that way.</summary>
        VisualElement PillArrow(string icon, int direction)
        {
            var arrow = Div("pill-arrow");
            arrow.Add(new Icon(icon, 16));
            arrow.AddManipulator(new Clickable(() => SwipeToPin(direction)));
            return arrow;
        }

        // ================================================================ data

        async Task RefreshNearby(double lat, double lng)
        {
            fetching = true;
            lastFetch = Time.time;
            try
            {
                var result = await Supabase.Rpc("app_nearby", new JObject { ["lat"] = lat, ["lng"] = lng, ["radius_m"] = 1500 });
                lastLat = lat;
                lastLng = lng;
                var drops = ((JArray)result["drops"]).Select(DropInfo.From).ToList();
                // Lyte: every deal for miles around, not only the ones within sight.
                if (Features.Lyte && await Supabase.Rpc("lyte_map", new JObject { ["lat"] = lat, ["lng"] = lng }) is JArray around)
                {
                    var have = new HashSet<string>(drops.Select(d => d.Id));
                    drops.AddRange(around.Select(DropInfo.From).Where(d => have.Add(d.Id)));
                }
                var loose = (result["items"] as JArray ?? new JArray()).Select(LooseOrNull).Where(d => d != null);
                nearby = drops.Concat(loose).ToList();
                afar = (result["far"] as JArray ?? new JArray()).Select(DropInfo.From).ToList();
                if (result["social"] is JObject social) SetSocial((int?)social["requests"] ?? 0, (int?)social["unread"] ?? 0);
                nearbyQuests = result["quests"] as JArray ?? new JArray();
                TakeNearbyScans(result);
                Map.SightRadius = (float?)result["radius"] ?? Map.SightRadius;
                if (result["player"] is JObject p) SetPlayer(p);
                ApplyFilter();
                AlertIfNear();
            }
            catch (Exception e)
            {
                if (nearby.Count == 0) ShowToast(Words.For(e));
            }
            finally
            {
                fetching = false;
            }
        }

        /// <summary>Events and giveaways around town: a wider look than app_nearby, refreshed every few minutes.</summary>
        async Task RefreshFound(double lat, double lng)
        {
            fetchingFound = true;
            foundAt = Time.time;
            try
            {
                var result = await Supabase.Rpc("app_found_nearby", new JObject { ["lat"] = lat, ["lng"] = lng, ["radius_m"] = 15000 });
                foundLat = lat;
                foundLng = lng;
                aroundTown = (result as JArray ?? new JArray()).Select(DropInfo.From).ToList();
                ApplyFilter();
            }
            catch (Exception)
            {
                // Keep what was there; the next refresh tries again.
            }
            finally
            {
                fetchingFound = false;
            }
        }

        // ================================================================ map filters

        void SetFilter(string id)
        {
            if (id == pinFilter) return;
            pinFilter = id;
            PlayerPrefs.SetString("hl.pins", id);
            MarkFilter();
            CloseCard();
            ApplyFilter();
            SyncMarkers();
        }

        void MarkFilter()
        {
            foreach (var chip in filters.Children()) chip.EnableInClassList("selected", chip.name == pinFilter);
        }

        void MarkQuestKinds()
        {
            foreach (var chip in questFilters.Children()) chip.EnableInClassList("selected", chip.name == questKind);
        }

        /// <summary>The Events and Quests rows start under the Events chip (or at the row's start, once it has scrolled away).</summary>
        void AlignSubRows()
        {
            var events = filters.Q("events");
            if (events == null || float.IsNaN(filters.layout.x)) return;
            var left = Mathf.Max(filters.layout.x, filters.layout.x + events.layout.x - filters.scrollOffset.x);
            eventFilters.style.left = left;
            questFilters.style.left = left;
        }

        /// <summary>
        /// Everything worth a pin: what's in sight, then what shows from afar (trail stops,
        /// collectibles meant to be found) and events around town not already in it.
        /// </summary>
        List<DropInfo> Everything()
        {
            var ids = new HashSet<string>(nearby.Select(d => d.Id));
            var all = nearby.ToList();
            // Deals a running scan shows beyond sight, and ones that open soon (Foresight).
            foreach (var d in afar.Concat(aroundTown).Concat(scanned).Concat(upcoming))
                if (ids.Add(d.Id)) all.Add(d);
            if (located != null && ids.Add(located.Id)) all.Add(located);
            // Lyte: a new player's gift, at their feet, and the deals you've kept (shown under Mine).
            if (giftPin != null) all.Add(giftPin);
            foreach (var k in kept.Values)
                if (ids.Add(k.pin.Id)) all.Add(k.pin);
            return all;
        }

        /// <summary>
        /// A pin put on the map by Locate (in the bag) or Focus (on an event's sheet): a stand-in
        /// made from the item's copy when its own pin isn't loaded, or the pin itself when the
        /// filter hides it. It shows whatever the filter, until its card is closed.
        /// </summary>
        DropInfo located;

        bool InReach(DropInfo d) => eventWithin <= 0f || Metres(d) <= eventWithin;

        bool Passes(DropInfo d) => exploring
            // Explore is for deals: offers only, and no events.
            ? d.Type == "offer" && d.Found == null && !d.Loose
            : d.Upcoming ? pinFilter is "all" or "business"
            : pinFilter switch
        {
            // Lyte: deals only (no collectibles or quest objects).
            // A deal you've saved or redeemed moves to Mine.
            "business" => d.Found == null && !d.Loose && d.OwnerKind == "business" && (!Features.Lyte || (d.Type == "offer" && !Kept(d))),
            // Pins from your friends, and pins you left for them.
            "friends" => d.Friend || d.ForMyFriends,
            "collections" => d.Collectible != null,
            "mine" => d.Mine || Kept(d),
            "events" => d.Found != null ? InReach(d) && (eventType == null || d.Found.Category == eventType) : d.EventStop && eventType == null,
            // Quest stops, community spots and hunt stops, or the one kind picked under Quests.
            "quests" => questKind switch
            {
                "quests" => d.QuestName != null,
                "tours" => d.Trail != null && d.Trail.Tour,
                "trails" => d.Trail != null && !d.Trail.Tour,
                _ => d.QuestName != null || d.Trail != null,
            },
            _ => true,
        };

        /// <summary>Pins, the map's drops and the cards along the bottom, for the chosen filter.</summary>
        void ApplyFilter()
        {
            var everything = Everything();
            var shown = everything.Where(d => d.Id == located?.Id || Passes(d)).ToList();
            if (pinFilter == "events") RenderEventFilters(everything.Where(d => d.Found != null && InReach(d)).ToList());
            Map.ShowDrops(shown);
            SyncPins(shown);
            RenderNearby(shown);
        }

        /// <summary>Distance (tap to change) and the kinds of event there are, with how many of each.</summary>
        void RenderEventFilters(List<DropInfo> events)
        {
            eventFilters.Clear();
            var distance = new Tap(eventWithin <= 0f ? "Any distance" : $"Within {eventWithin / 1609.344f:0} mi", () =>
            {
                var at = Array.IndexOf(EventDistances, eventWithin);
                eventWithin = EventDistances[(at + 1) % EventDistances.Length];
                ApplyFilter();
            });
            distance.AddToClassList("filter");
            distance.EnableInClassList("selected", eventWithin > 0f);
            eventFilters.Add(distance);

            var any = new Tap("Any type", () =>
            {
                eventType = null;
                ApplyFilter();
            });
            any.AddToClassList("filter");
            any.EnableInClassList("selected", eventType == null);
            eventFilters.Add(any);

            foreach (var kind in events.GroupBy(d => d.Found.Category).OrderByDescending(g => g.Count()))
            {
                var category = kind.Key;
                var chip = new Tap($"{Words.Category(category)}  {kind.Count()}", () =>
                {
                    eventType = eventType == category ? null : category;
                    ApplyFilter();
                });
                chip.AddToClassList("filter");
                chip.EnableInClassList("selected", eventType == category);
                eventFilters.Add(chip);
            }
        }

        static DropInfo LooseOrNull(JToken j)
        {
            try
            {
                return DropInfo.FromLoose(j);
            }
            catch (Exception)
            {
                return null;
            }
        }

        async Task RefreshBag()
        {
            if (!Supabase.SignedIn) return;
            try
            {
                bag = (JArray)await Supabase.Rpc("my_inventory") ?? new JArray();
                if (Location.HasFix) Alerts.SetCoupons(bag, Location.Lat, Location.Lng);
                if (await Supabase.Rpc("my_player") is JObject p) SetPlayer(p);
                if (panel == "bag") RenderPanel();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        async Task RefreshPlayer()
        {
            if (!Supabase.SignedIn) return;
            try
            {
                if (await Supabase.Rpc("my_player") is JObject p) SetPlayer(p);
            }
            catch (Exception)
            {
                // The level pill stays as it was.
            }
        }

        void SetPlayer(JObject p)
        {
            player = p;
            if (p["tester"] != null)
            {
                tester = (bool?)p["tester"] ?? false;
                testMode = tester && ((bool?)p["testMode"] ?? false);
            }
            var level = (int?)p["level"] ?? 1;
            var streak = (int?)p["streakDays"] ?? 0;
            levelText.text = streak > 1 ? $"Level {level} · Day {streak} streak" : $"Level {level}";
            levelFill.style.width = Length.Percent(LevelProgress() * 100f);
            avatarLetter.text = Initial();
            Map.SightRadius = (float?)p["sightMetres"] ?? Map.SightRadius;
            if (panel == "me") RenderPanel();
        }

        float LevelProgress()
        {
            if (player == null) return 0;
            var xp = (int?)player["xp"] ?? 0;
            var from = (int?)player["levelXp"] ?? 0;
            var to = (int?)player["nextLevelXp"] ?? 100;
            return Mathf.Clamp01((xp - from) / (float)Mathf.Max(to - from, 1));
        }

        string Initial()
        {
            var name = (string)player?["handle"];
            if (string.IsNullOrEmpty(name)) name = Supabase.Email;
            return string.IsNullOrEmpty(name) ? "?" : char.ToUpperInvariant(name[0]).ToString();
        }

        float DistanceTo(DropInfo d) => Geo.Distance(Location.Lat, Location.Lng, d.Lat, d.Lng);
        bool CloseEnough(DropInfo d) => Location.HasFix && DistanceTo(d) <= 40f + Mathf.Min(Location.Accuracy, 30f);
        float Metres(DropInfo d) => Location.HasFix ? DistanceTo(d) : d.Distance;
        static string Walk(float metres) => $"{Words.Duration(metres / 80f)} walk";

        // ================================================================ nearby cards

        void RenderNearby(List<DropInfo> shown)
        {
            nearbyStrip.Clear();
            // Your own drops only under Mine; elsewhere they're on the map but not in the cards.
            var others = shown.Where(d => pinFilter == "mine" || !d.Mine || (d.OwnStop && !d.Captured)).ToList();
            // Events soonest first; everything else nearest first.
            var ordered = pinFilter == "events"
                ? others.OrderBy(d => d.Found?.Start ?? "").ThenBy(Metres)
                : others.OrderBy(Metres);
            foreach (var drop in ordered.Take(pinFilter == "events" ? 12 : 6))
            {
                var c = Div("near-card");
                c.Add(Thumb(drop.Type, drop.Rarity, drop.ObjectId));
                var words = Div("near-text");
                words.Add(drop.Found != null ? EventChip(drop.Found) : Chip(drop.Type, drop.Rarity));
                words.Add(Text(drop.Title, "strong lead one-line"));
                words.Add(Text(drop.Found != null
                    ? $"{Words.When(drop.Found)} · {Words.Distance(Metres(drop))}"
                    : $"{drop.OwnerName} · {Walk(Metres(drop))}", "muted small one-line mt-2"));
                c.Add(words);
                var chosen = drop;
                c.AddManipulator(new Clickable(() => SelectDrop(chosen)));
                nearbyStrip.Add(c);
            }
            if (others.Count == 0 && pinFilter != "all")
            {
                var empty = Div("near-card near-empty");
                empty.Add(Text(pinFilter switch
                {
                    "events" => "No events around here yet. Hololoco is finding events in Austin first.",
                    "business" => "No business drops nearby yet.",
                    "quests" => questKind switch
                    {
                        "quests" => "No quests start near here yet.",
                        "tours" => "No community sets near here yet.",
                        "trails" => "No hunts start near here yet.",
                        _ => "No quests, community sets or hunts near here yet.",
                    },
                    "friends" => "Nothing from your friends nearby, and nothing you've left for them. Add friends in Me.",
                    "collections" => "No collectibles in sight. Some only show once you're close.",
                    _ => "Nothing of yours nearby. Tap + to leave a message.",
                }, "muted"));
                nearbyStrip.Add(empty);
            }
            // "All" counts what's in sight; the events around town have their own filter.
            // A pin Locate put on the map isn't nearby: it isn't counted.
            var count = pinFilter == "all" ? others.Count(d => d != located && (d.Found == null || Metres(d) <= Map.SightRadius))
                : others.Count(d => d != located);
            countPill.text = pinFilter switch
            {
                "events" => count == 1 ? "1 event around town" : $"{count} events around town",
                "business" => count == 1 ? "1 business drop" : $"{count} business drops",
                "quests" => questKind switch
                {
                    "quests" => count == 1 ? "1 quest stop" : $"{count} quest stops",
                    "tours" => count == 1 ? "1 community spot" : $"{count} community spots",
                    "trails" => count == 1 ? "1 hunt stop" : $"{count} hunt stops",
                    _ => count == 1 ? "1 stop to play" : $"{count} stops to play",
                },
                "friends" => count == 1 ? "1 from or for friends" : $"{count} from or for friends",
                "collections" => count == 1 ? "1 collectible" : $"{count} collectibles",
                "mine" => count == 1 ? "1 of yours" : $"{count} of yours",
                _ => count == 1 ? "1 thing nearby" : $"{count} things nearby",
            };
            Show(countPill, count > 0);
            UpdateChrome();
        }

        static Label EventChip(FoundInfo found) =>
            Text(found.Free ? $"{Words.Category(found.Category)} · Free" : Words.Category(found.Category), "chip chip-warm");

        // ================================================================ near-a-drop alerts

        void LoadAlerted()
        {
            var key = "hl.alerted." + DateTime.Now.ToString("yyyyMMdd");
            alerted = new HashSet<string>(PlayerPrefs.GetString(key, "").Split(',', StringSplitOptions.RemoveEmptyEntries));
        }

        void AlertIfNear()
        {
            if (PlayerPrefs.GetInt("hl.alerts", 1) != 1 || mode != Mode.Map || panel != null) return;
            var found = nearby.FirstOrDefault(d => d.Collectible != null && !d.Collectible.OnMap && d.Trail == null && !d.Mine
                                                   && !d.Captured && !alerted.Contains("seen:" + d.Id));
            if (found != null)
            {
                alerted.Add("seen:" + found.Id);
                Banner(found, "star", $"A {found.Collectible.Collection} collectible is nearby",
                    $"{Words.Rarity(found.Collectible.Rarity)} · {Words.Distance(DistanceTo(found))} away. Tap to see it.");
                return;
            }
            var near = nearby.FirstOrDefault(d => !d.Mine && !d.Captured && !alerted.Contains(d.Id) && DistanceTo(d) <= 50f);
            if (near == null) return;
            alerted.Add(near.Id);
            Banner(near, "pin", $"You're near {near.Title}", near.Savings ?? "Tap to have a look.");
        }

        /// <summary>The banner at the top, with a buzz: tapping it opens the drop.</summary>
        void Banner(DropInfo drop, string icon, string title, string line)
        {
            PlayerPrefs.SetString("hl.alerted." + DateTime.Now.ToString("yyyyMMdd"), string.Join(",", alerted));
#if UNITY_ANDROID || UNITY_IOS
            Handheld.Vibrate();
#endif
            banner.Clear();
            banner.Add(new Icon(icon, 26));
            var words = Div("grow ml-12");
            words.Add(Text(title, "strong"));
            words.Add(Text(line, "muted small mt-2"));
            banner.Add(words);
            bannerDrop = drop;
            banner.style.display = DisplayStyle.Flex;
            bannerUntil = Time.time + 8f;
        }

        // ================================================================ a drop's card

        Label cardDistance, cardWalk;

        /// <summary>
        /// One thing's card. From a spot with several, pulling it down goes back to their list;
        /// the only thing at its pin, it's a sheet: down shows just its heading (swiping to it
        /// opens it that way), and dragging or flicking its top up, or tapping its heading, shows it all.
        /// </summary>
        void SelectDrop(DropInfo drop, bool down = false)
        {
            if (placing) return;
            selectedDrop = drop;
            EndSheet();
            var spotKey = SpotKey(drop);
            MarkSelectedPin(spotKey);
            ClearOverviewRoute();
            panel = null;
            SetNavSelected("map");
            card.Clear();
            card.style.display = DisplayStyle.Flex;

            card.Add(Div("handle"));
            AddPinCount(spotKey);
            // From a shared pin: the way back to everything there, this link or pulling the card down.
            if (spots.TryGetValue(spotKey, out var neighbours) && neighbours.Count > 1)
            {
                backTo = spotKey;
                card.Add(Action($"‹ All {neighbours.Count} at {PlaceName(neighbours[0])}", BackToSpot, "link back-link"));
            }
            var head = Div("row");
            cardHead = head;
            // Down, tapping the heading brings the whole card up (but not at the end of a drag).
            head.AddManipulator(new Clickable(() =>
            {
                if (sheetIsDrop && sheetSpot != null && sheetDown && Time.time - sheetMovedAt > 0.25f) SetSheetDown(false);
            }));
            head.Add(Thumb(drop.Type, drop.Rarity, drop.ObjectId, true));
            var info = Div("head-text beside-focus");
            info.Add(drop.Found != null ? EventChip(drop.Found) : Chip(drop.Type, drop.Rarity));
            info.Add(Text(drop.Title, "display"));
            info.Add(Text(drop.Found != null ? drop.Found.Venue : drop.OwnerName, "muted mt-2"));
            head.Add(info);
            // Focus: the map glides to the pin and centres it above the card.
            var focus = Div("focus-tile");
            focus.Add(new Icon("recenter", 30));
            focus.Add(Text("Locate", "small"));
            focus.AddManipulator(new Clickable(() => FocusOn(drop)));
            head.Add(focus);
            card.Add(head);
            var close = Div("close-x");
            close.Add(new Icon("close", 20));
            close.AddManipulator(new Clickable(CloseCard));
            card.Add(close);

            // Every pin is laid out like an event: one box with what it is (when, for an event) on
            // the left and how far on the right, then a few plain lines, then what it says.
            card.Add(InfoBox(drop, out cardDistance, out cardWalk));
            var details = Details(drop);
            if (details.Length > 0) card.Add(Text(details, "muted mt-8"));
            if (!string.IsNullOrEmpty(drop.Description)) card.Add(Text(drop.Description, "muted mt-8"));

            var buttons = Div("stack mt-4");
            buttons.name = "buttons";
            card.Add(buttons);
            RenderCardDistance(true);
            if (backTo == null)
            {
                sheetSpot = spotKey;
                sheetIsDrop = true;
                sheetDown = down;
                sheetDragging = false;
                // Down, it comes up from below the screen once its size is known (UpdateSheet).
                sheetOffset = down ? float.NaN : 0f;
                card.style.translate = down ? new Translate(0, Length.Percent(100)) : new Translate(0, 0);
            }
            UpdateChrome();
        }

        bool lastClose;
        void RenderCardDistance(bool force = false)
        {
            var drop = selectedDrop;
            var close = CloseEnough(drop);
            if (Location.HasFix)
            {
                var metres = DistanceTo(drop);
                // In the box's right side: "9.2 mi away", "18 min drive · 3h 6m walk".
                cardDistance.text = $"{Words.Distance(metres)} away";
                cardWalk.text = Words.Travel(metres);
            }
            else
            {
                cardDistance.text = "…";
                cardWalk.text = "…";
            }
            if (!force && close == lastClose) return;
            lastClose = close;
            var buttons = card.Q("buttons");
            buttons.Clear();
            // Lyte: Save and Redeem from anywhere on the map, with no pick-up step (AppLyte.cs).
            if (Features.Lyte && drop.Found == null && !drop.Loose)
            {
                LyteCardButtons(buttons, drop);
                return;
            }
            if (drop.Upcoming)
            {
                // A deal that opens later (a Foresight scan found it): when, and the way there.
                buttons.Add(Notice("clock", $"{OpensWords(drop)}. Come back then to collect it.", "warm"));
                var way = Div("buttons tight mt-8");
                way.Add(Action("Walk there", () => Directions(drop, "walk"), "secondary"));
                way.Add(Action("Drive there", () => Directions(drop, "drive"), "secondary"));
                buttons.Add(way);
            }
            else if (drop.Found != null)
            {
                EventButtons(buttons, drop);
                // Directions in the phone's maps app, and the event's own page (or where to get tickets).
                var page = drop.Found.Url;
                var tickets = drop.Found.TicketUrl == page ? null : drop.Found.TicketUrl;
                var way = Div("buttons tight");
                way.Add(Action("Directions", () => Directions(drop), "secondary"));
                if (page != null) way.Add(Action("Event page", () => Application.OpenURL(page), "secondary"));
                else if (tickets != null) way.Add(Action("Tickets", () => Application.OpenURL(tickets), "secondary"));
                buttons.Add(way);
                if (page != null && tickets != null) buttons.Add(Action("Tickets", () => Application.OpenURL(tickets), "secondary"));
            }
            else
            {
                var row = Div("buttons tight");
                if (close)
                {
                    // In range: straight into the bag, or a look in AR first.
                    var take = CanTake(drop);
                    if (take) row.Add(Action(PickUpWords(drop), () => _ = PickUpHere(drop), drop.Rarity == "rare" ? "rare" : "primary"));
                    row.Add(Action(take ? "View in AR" : "See it in AR", () => OpenInAr(drop), take ? "secondary" : "primary"));
                }
                else
                {
                    // The way there on this map, on foot or by car; the likelier one is lit.
                    var suggest = TravelFor(Location.HasFix ? DistanceTo(drop) : 0f);
                    row.Add(Action("Walk there", () => Directions(drop, "walk"), suggest == "walk" ? "primary" : "secondary"));
                    row.Add(Action("Drive there", () => Directions(drop, "drive"), suggest == "drive" ? "primary" : "secondary"));
                }
                buttons.Add(row);
                if (drop.Trail != null && drop.Trail.Tour && drop.Trail.Count > 1)
                    buttons.Add(Action("Whole set", () => _ = ShowTourOf(drop.Trail), "secondary"));
                if (!close) buttons.Add(Text("Get within about 130 ft to pick it up.", "muted small center mt-8"));
            }
        }

        /// <summary>
        /// A pin's box, made like an event's date box: what it is on the left (when, for an event;
        /// which stop of what; what you get) and, on the right, how far and how long to get there.
        /// </summary>
        static VisualElement InfoBox(DropInfo d, out Label distance, out Label travel)
        {
            var (icon, words) = BoxWords(d);
            var box = Notice(icon, words, "accent");
            var side = Div("notice-side");
            distance = Text("", "strong");
            travel = Text("", "small travel");
            side.Add(distance);
            side.Add(travel);
            box.Add(side);
            return box;
        }

        static (string icon, string words) BoxWords(DropInfo d)
        {
            if (d.Found != null)
            {
                var when = Words.When(d.Found);
                if (!string.IsNullOrEmpty(d.Found.TimeNote)) when += $"\n{d.Found.TimeNote}";
                return ("calendar", when);
            }
            if (d.QuestName != null && Features.Quests) return ("quests", $"Stop {d.QuestStage} of {d.QuestStages}\n{d.QuestName}");
            if (d.Trail != null && Features.Quests) return (d.Trail.Tour ? "community" : "hunt", Words.Trail(d.Trail));
            if (d.Collectible != null && Features.Collections) return ("star", Words.Collectible(d.Collectible).Replace(" · ", "\n"));
            if (d.Loose) return ("bag", LooseWords(d));
            if (!string.IsNullOrEmpty(d.Savings)) return ("ticket", d.Savings);
            return d.Type switch
            {
                "offer" => ("ticket", Words.Kind(d)),
                "message" => ("chat", "A message left here"),
                _ => ("cube", "A 3D object left here"),
            };
        }

        static string LooseWords(DropInfo d) => d.Mine
            ? d.ForFriends ? "You left this here for your friends. Pick it back up any time." : "You left this here. Pick it back up any time."
            : d.Friend
                ? d.ForFriends ? "Your friend left this here for their friends." : "Your friend left this here for anyone to pick up."
                : "Someone left this here for anyone to pick up.";

        /// <summary>
        /// The plain lines under a pin's box, as an event's address and price: what the box
        /// didn't say (the deal, the collectible, what it's worth), who it's from and for, and
        /// whether it's yours or collected.
        /// </summary>
        static string Details(DropInfo d)
        {
            var lines = new List<string>();
            if (d.Found != null)
            {
                lines.Add(TwoLines(d.Found.Address));
                lines.Add(d.Found.Price);
            }
            else
            {
                // The box says the first of: the quest stop, the set or hunt, the collectible, the deal.
                var stop = d.QuestName != null || d.Trail != null;
                if (!string.IsNullOrEmpty(d.Savings) && (stop || d.Collectible != null || d.Loose)) lines.Add(d.Savings);
                if (d.Collectible != null && stop) lines.Add(Words.Collectible(d.Collectible));
                if (d.ValueNowCents >= 0) lines.Add(Words.Value(d.ValueNowCents, d.DecayPercent, d.DecayDays));
                if (d.Friend && !d.Loose) lines.Add(d.Audience == "friends" ? "From your friend, for their friends only." : "From your friend.");
                else if (d.Mine && !d.Loose && d.Audience == "friends") lines.Add("Only your friends can see this.");
                if (d.Loose) { }
                else if (d.Mine && d.OwnStop)
                    lines.Add(d.Captured && d.QuestName == null ? "You've collected this one."
                        : "Yours, and a stop in a quest you're on. Pick it up here to count it. There's no XP for your own.");
                else if (d.Mine) lines.Add(TakesBack(d) ? "This one is yours. Pick it back up any time." : "This one is yours.");
                else if (d.Captured && d.QuestName == null) lines.Add("You've collected this one.");
            }
            return string.Join("\n", lines.Where(s => !string.IsNullOrEmpty(s)));
        }

        /// <summary>Directions in Google Maps (for spoken turn-by-turn): to the address when there is one, else the spot.</summary>
        static void OpenDirections(DropInfo d, string travel = null)
        {
            var to = !string.IsNullOrEmpty(d.Found?.Address) ? d.Found.Address : FormattableString.Invariant($"{d.Lat},{d.Lng}");
            var how = travel == "walk" ? "&travelmode=walking" : travel == "drive" ? "&travelmode=driving" : "";
            Application.OpenURL("https://www.google.com/maps/dir/?api=1&destination=" + Uri.EscapeDataString(to) + how);
        }

        /// <summary>"719 Congress Ave, Austin, TX 78701" on two lines: the street, then the city.</summary>
        static string TwoLines(string address)
        {
            var at = string.IsNullOrEmpty(address) ? -1 : address.IndexOf(", ", StringComparison.Ordinal);
            return at < 0 ? address : address.Substring(0, at + 1) + "\n" + address.Substring(at + 2);
        }

        /// <summary>"Pick up", or "Pick it back up" for your own.</summary>
        static string PickUpWords(DropInfo d) => d.Mine && !d.OwnStop ? "Pick it back up" : "Pick up";

        /// <summary>Glides the map to the pin and centres it above the card.</summary>
        void FocusOn(DropInfo drop)
        {
            UpdateLookHeight();
            Map.LookAt(drop.Lat, drop.Lng);
        }

        /// <summary>
        /// Picks it up from the map, without AR: the same capture (or pick-up) as in AR, then
        /// what it earned, as AR shows it.
        /// </summary>
        async Task PickUpHere(DropInfo drop)
        {
            if (!Supabase.SignedIn)
            {
                ShowSignIn();
                return;
            }
            if (capturing) return;
            if (!Location.HasFix)
            {
                ShowToast("Finding your location…");
                return;
            }
            capturing = true;
            var args = new JObject
            {
                ["lat"] = Location.Lat, ["lng"] = Location.Lng, ["accuracy_m"] = Mathf.Max(Location.Accuracy, 1f),
                ["mock"] = Location.Mocked,
            };
            if (drop.Loose) args["item_id"] = drop.ItemId;
            else args["drop_id"] = drop.Id;
            try
            {
                var result = await Supabase.Rpc(drop.Loose ? "pick_up_item" : drop.Mine && !drop.OwnStop ? "take_back_drop" : "capture", args);
                if (result["player"] is JObject p) SetPlayer(p);
                lastFetch = -999f;
                CloseCard();
                ShowPickedUp(drop, result);
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
            finally
            {
                capturing = false;
            }
        }

        /// <summary>After picking something up from the map: what it was and what it earned.</summary>
        void ShowPickedUp(DropInfo drop, JToken result)
        {
            var box = Overlay();
            var overlay = box.parent;
            FillCaptured(box, drop, result);
            var buttons = Div("buttons");
            var item = result["item"];
            if (item?.Type == JTokenType.Object)
                buttons.Add(Action("View in AR", () =>
                {
                    overlay.RemoveFromHierarchy();
                    ViewItemInAr(item);
                }, "secondary"));
            buttons.Add(Action("Done", () => overlay.RemoveFromHierarchy(), "primary"));
            box.Add(buttons);
        }

        // ================================================================ directions

        // The way to a pin inside the app, from Mapbox (who make the map): on foot or by car, drawn
        // on the map (dotted walking, solid driving), with the next turn at the top and how long,
        // how far and when you'll get there at the bottom. It follows you, finds a new way after a
        // wrong turn, and ends when you're there. Each way asked for is one Mapbox Directions
        // request. Google's routes may only be shown on a Google map, so Google Maps stays a tap
        // away (in the trip's bar) for spoken turn-by-turn.

        class RoutePlan
        {
            public List<Vector2> Points; // lat, lng
            public float[] Along;        // metres from the start to each point
            public float Metres, Seconds;
            public List<RouteStep> Steps;
        }

        class RouteStep
        {
            public float At;             // metres from the start to the turn
            public float Metres;         // how far this step goes after it
            public string Instruction, Icon;
        }

        DropInfo routeTo;
        string routeMode = "walk";
        readonly Dictionary<string, RoutePlan> routePlans = new();
        int routeGeneration;
        float routeTickAt, rerouteAt;
        VisualElement routeTurn, routeBar, routeModes;
        Icon routeTurnIcon;
        Label routeTurnWords, routeTurnIn, routeSummary, routeDest;

        /// <summary>Walking under a mile, driving beyond.</summary>
        static string TravelFor(float metres) => metres < 1609f ? "walk" : "drive";

        /// <summary>From a card or a sheet: the way there on the map (the card closes so the map shows).</summary>
        void Directions(DropInfo to, string travel = null)
        {
            CloseCard(to == located);
            _ = StartDirections(to, travel);
        }

        /// <summary>Asks for the way there on foot and by car together, so the switch shows both times.</summary>
        async Task StartDirections(DropInfo to, string travel = null)
        {
            if (!Location.HasFix)
            {
                ShowToast("Finding your location…");
                return;
            }
            var metres = DistanceTo(to);
            var generation = ++routeGeneration;
            routeTo = to;
            routeMode = travel ?? TravelFor(metres);
            routePlans.Clear();
            Map.SetRoute(null);
            Map.Recenter();
            routeTurnIcon.Shape = "straight";
            routeTurnWords.text = "Finding the way…";
            routeTurnIn.text = "";
            routeSummary.text = "";
            routeDest.text = $"To {to.Title}";
            RenderRouteModes();
            UpdateChrome();
            // Nobody walks ten miles: past that only the drive is asked for, until Walk is tapped.
            var walk = routeMode == "walk" || metres < 16000f ? FetchRoute("walk", to) : Task.FromResult<RoutePlan>(null);
            var drive = FetchRoute("drive", to);
            var plans = await Task.WhenAll(walk, drive);
            if (generation != routeGeneration) return;
            if (plans[0] != null) routePlans["walk"] = plans[0];
            if (plans[1] != null) routePlans["drive"] = plans[1];
            if (routePlans.Count == 0)
            {
                EndDirections();
                ShowToast("Couldn't find a way there.");
                return;
            }
            if (!routePlans.ContainsKey(routeMode)) routeMode = routePlans.Keys.First();
            ShowRoutePlan();
        }

        /// <summary>One way there from where you are, or null.</summary>
        async Task<RoutePlan> FetchRoute(string travel, DropInfo to)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var profile = travel == "walk" ? "walking" : "driving-traffic";
            var url = $"https://api.mapbox.com/directions/v5/mapbox/{profile}/" +
                      $"{Location.Lng.ToString(inv)},{Location.Lat.ToString(inv)};{to.Lng.ToString(inv)},{to.Lat.ToString(inv)}" +
                      $"?geometries=geojson&overview=full&steps=true&language=en&access_token={Config.MapboxToken}";
            using var request = UnityWebRequest.Get(url);
            var op = request.SendWebRequest();
            while (!op.isDone) await Task.Yield();
            if (request.result != UnityWebRequest.Result.Success) return null;
            try
            {
                var route = JObject.Parse(request.downloadHandler.text)["routes"]?.FirstOrDefault();
                if (route == null) return null;
                var points = ((JArray)route["geometry"]["coordinates"]).Select(c => new Vector2((float)(double)c[1], (float)(double)c[0])).ToList();
                if (points.Count < 2) return null;
                var along = new float[points.Count];
                for (var i = 1; i < points.Count; i++)
                    along[i] = along[i - 1] + Geo.Distance(points[i - 1].x, points[i - 1].y, points[i].x, points[i].y);
                var steps = new List<RouteStep>();
                var from = 0;
                foreach (var s in route["legs"]?.FirstOrDefault()?["steps"] as JArray ?? new JArray())
                {
                    var m = s["maneuver"];
                    if (m?["location"] is not JArray at || at.Count < 2) continue;
                    // Where the turn is on the line: the first point on it from the last turn on,
                    // or failing that the nearest.
                    double lat = (double)at[1], lng = (double)at[0];
                    var best = from;
                    var bestMetres = float.MaxValue;
                    for (var i = from; i < points.Count; i++)
                    {
                        var d = Geo.Distance(lat, lng, points[i].x, points[i].y);
                        if (d < bestMetres)
                        {
                            bestMetres = d;
                            best = i;
                        }
                        if (d < 2f) break;
                    }
                    from = best;
                    steps.Add(new RouteStep
                    {
                        At = along[best],
                        Metres = (float?)s["distance"] ?? 0f,
                        Instruction = ((string)m["instruction"] ?? "").TrimEnd('.'),
                        Icon = TurnIcon((string)m["type"], (string)m["modifier"]),
                    });
                }
                return new RoutePlan
                {
                    Points = points, Along = along, Metres = along[along.Length - 1],
                    Seconds = (float?)route["duration"] ?? 0f, Steps = steps,
                };
            }
            catch (Exception)
            {
                return null;
            }
        }

        static string TurnIcon(string type, string modifier) => type == "arrive" ? "pin" : modifier switch
        {
            "uturn" => "uturn",
            "left" or "sharp left" or "slight left" => "turn-left",
            "right" or "sharp right" or "slight right" => "turn-right",
            _ => "straight",
        };

        /// <summary>How far along the line you are, and how far off it, in metres.</summary>
        static (float along, float off) Progress(RoutePlan r, double lat, double lng)
        {
            var kx = 111320.0 * Math.Cos(lat * Math.PI / 180.0);
            const double ky = 110574.0;
            var best = double.MaxValue;
            var at = 0f;
            for (var i = 0; i < r.Points.Count - 1; i++)
            {
                double ax = (r.Points[i].y - lng) * kx, ay = (r.Points[i].x - lat) * ky;
                double bx = (r.Points[i + 1].y - lng) * kx, by = (r.Points[i + 1].x - lat) * ky;
                double dx = bx - ax, dy = by - ay, length = dx * dx + dy * dy;
                var t = length > 0 ? Math.Clamp(-(ax * dx + ay * dy) / length, 0.0, 1.0) : 0.0;
                double px = ax + t * dx, py = ay + t * dy;
                var d = px * px + py * py;
                if (d >= best) continue;
                best = d;
                at = r.Along[i] + (float)t * (r.Along[i + 1] - r.Along[i]);
            }
            return (at, (float)Math.Sqrt(best));
        }

        /// <summary>Seconds left on a way from where you are now, by its own pace.</summary>
        float SecondsLeft(RoutePlan r)
        {
            if (r.Metres <= 0f) return 0f;
            var (along, _) = Progress(r, Location.Lat, Location.Lng);
            return r.Seconds * Mathf.Max(0f, r.Metres - along) / r.Metres;
        }

        void ShowRoutePlan()
        {
            routePlans.TryGetValue(routeMode, out var plan);
            Map.SetRoute(plan?.Points, routeMode == "walk");
            routeTickAt = 0f;
            RenderRouteModes();
            UpdateDirections();
            UpdateChrome();
        }

        /// <summary>Once a second: the next turn, what's left, a new way after a wrong turn, and the end.</summary>
        void UpdateDirections()
        {
            if (routeTo == null || !Location.HasFix || Time.time < routeTickAt) return;
            routeTickAt = Time.time + 1f;
            if (CloseEnough(routeTo) || DistanceTo(routeTo) < 25f)
            {
                var there = routeTo;
                EndDirections();
                ShowToast("You're there.");
                // A pin's card, to pick it up.
                if (mode == Mode.Map && panel == null && there.Found == null) SelectDrop(there);
                return;
            }
            if (!routePlans.TryGetValue(routeMode, out var plan)) return;
            var (along, off) = Progress(plan, Location.Lat, Location.Lng);
            // Off the line by more than GPS wobbles: a new way from here, at most every 20 seconds.
            if (off > (routeMode == "walk" ? 45f : 90f) && Location.Accuracy < 40f && Time.time >= rerouteAt)
            {
                rerouteAt = Time.time + 20f;
                _ = Reroute();
            }
            var next = plan.Steps.FirstOrDefault(s => s.At > along + 8f) ?? plan.Steps.LastOrDefault();
            if (next != null)
            {
                routeTurnIcon.Shape = next.Icon;
                routeTurnWords.text = next.Instruction;
                routeTurnIn.text = $"In {Words.Distance(Mathf.Max(0f, next.At - along))}";
            }
            var left = Mathf.Max(0f, plan.Metres - along);
            var seconds = plan.Metres > 0f ? plan.Seconds * left / plan.Metres : 0f;
            routeSummary.text = $"{Words.Duration(seconds / 60f)} · {Words.Distance(left)} · there at {Words.Clock(DateTime.Now.AddSeconds(seconds))}";
            RenderRouteModes();
        }

        /// <summary>Walk and Drive, each with its time left; the one showing is lit.</summary>
        void RenderRouteModes()
        {
            foreach (var chip in routeModes.Children())
            {
                chip.EnableInClassList("selected", chip.name == routeMode);
                chip.Q<Label>().text = routePlans.TryGetValue(chip.name, out var p) && Location.HasFix
                    ? Words.Duration(SecondsLeft(p) / 60f)
                    : chip.name == "walk" ? "Walk" : "Drive";
            }
            Icon.Repaint(routeModes);
        }

        /// <summary>Switches between walking and driving, asking again if that way was from somewhere else.</summary>
        async Task SetTravel(string travel)
        {
            if (routeTo == null || travel == routeMode || !Location.HasFix) return;
            routeMode = travel;
            if (routePlans.TryGetValue(travel, out var have) && Progress(have, Location.Lat, Location.Lng).off < 60f)
            {
                ShowRoutePlan();
                return;
            }
            routePlans.Remove(travel);
            ShowRoutePlan();
            routeTurnWords.text = "Finding the way…";
            routeTurnIn.text = "";
            var to = routeTo;
            var generation = routeGeneration;
            var plan = await FetchRoute(travel, to);
            if (generation != routeGeneration || routeTo != to) return;
            if (plan == null)
            {
                ShowToast(travel == "walk" ? "Couldn't find a walking way there." : "Couldn't find a driving way there.");
                return;
            }
            routePlans[travel] = plan;
            if (routeMode == travel) ShowRoutePlan();
        }

        /// <summary>After a wrong turn: a new way from here, the same way of travelling.</summary>
        async Task Reroute()
        {
            var to = routeTo;
            var travel = routeMode;
            var generation = routeGeneration;
            var plan = await FetchRoute(travel, to);
            if (plan == null || generation != routeGeneration || routeTo != to) return;
            routePlans[travel] = plan;
            if (routeMode == travel) ShowRoutePlan();
        }

        void EndDirections()
        {
            routeTo = null;
            routeGeneration++;
            routePlans.Clear();
            Map.SetRoute(null);
            UpdateChrome();
        }

        /// <summary>A card or AR clears a tour's overview line, but not directions you're following.</summary>
        void ClearOverviewRoute()
        {
            if (routeTo == null) Map.SetRoute(null);
        }

        /// <summary>Every turn of the way, with how far each goes.</summary>
        void ShowRouteSteps()
        {
            if (routeTo == null || !routePlans.TryGetValue(routeMode, out var plan)) return;
            var box = Overlay("at-bottom");
            var overlay = box.parent;
            box.Add(Text($"{(routeMode == "walk" ? "Walking" : "Driving")} to {routeTo.Title}", "display"));
            box.Add(Text($"{Words.Duration(plan.Seconds / 60f)} · {Words.Distance(plan.Metres)} · directions by Mapbox", "muted mt-4"));
            var list = Scrolling();
            list.AddToClassList("pick-list");
            foreach (var s in plan.Steps)
            {
                var row = Div("list-row");
                row.Add(new Icon(s.Icon, 24));
                row.Add(Text(s.Instruction, "grow ml-12"));
                if (s.Metres > 0f) row.Add(Text(Words.Distance(s.Metres), "muted small ml-8"));
                list.Add(row);
            }
            box.Add(list);
            box.Add(Action("Close", () => overlay.RemoveFromHierarchy(), "link"));
        }

        // ================================================================ AR

        void OpenInAr(DropInfo drop)
        {
            if (!Supabase.SignedIn)
            {
                ShowSignIn();
                return;
            }
            encounterDrop = drop;
            card.style.display = DisplayStyle.None;
            ClearOverviewRoute();
            SetMode(Mode.Encounter);
            RenderArLooking();
            StartCoroutine(ShowEncounter(drop));
        }

        IEnumerator ShowEncounter(DropInfo drop)
        {
            // A first find goes at its spot on the map; one that's yours or already collected
            // goes right in front of you, like the bag's View in AR.
            yield return Encounter.Show(drop, CanTake(drop));
            if (mode == Mode.Encounter && encounterDrop == drop) RenderArChoice();
        }

        /// <summary>
        /// Whether this can go in your bag from AR: a capture (again, if you threw it away), an
        /// item left on the map, or your own message or object picked back up.
        /// </summary>
        static bool CanTake(DropInfo d) => d != null && !d.Upcoming && (d.Loose || (d.Mine && !d.OwnStop ? TakesBack(d) : !(d.Captured && d.QuestName == null)));

        /// <summary>Your own drop that can come back off the map; offers and quest or event stops are run from the website.</summary>
        static bool TakesBack(DropInfo d) => d.Mine && !d.Loose && d.Type != "offer" && d.QuestName == null && !d.EventStop && d.Trail == null;

        Label arChipWords;

        VisualElement ArTop(Action close, string chipIcon = null, string chipText = null)
        {
            var row = Div("ar-top");
            row.pickingMode = PickingMode.Ignore;
            row.Add(Round("close", close));
            arChipWords = null;
            if (chipText != null)
            {
                var chip = Div("ar-chip");
                chip.Add(new Icon(chipIcon, 18));
                arChipWords = Text(chipText, "strong");
                chip.Add(arChipWords);
                row.Add(chip);
            }
            return row;
        }

        Label findingWords;

        /// <summary>The moment before it appears: AR tracking, the floor and the compass.</summary>
        void RenderArLooking()
        {
            arUi.Clear();
            arUi.Add(ArTop(() => SetMode(Mode.Map)));
            var hint = Div("ar-hint");
            hint.pickingMode = PickingMode.Ignore;
            hint.Add(new Icon("scan", 40));
            findingWords = Text("Starting the camera…", "strong center mt-12");
            findingWords.pickingMode = PickingMode.Ignore;
            hint.Add(findingWords);
            var help = Text("It'll appear in a moment and stay right there while you walk around it.", "muted small center mt-4");
            help.pickingMode = PickingMode.Ignore;
            hint.Add(help);
            arUi.Add(hint);
            arUi.Add(Spacer());
        }

        void RenderArChoice()
        {
            arUi.Clear();
            var drop = encounterDrop;
            findingWords = null;
            var take = CanTake(drop);
            arUi.Add(ArTop(() => { if (take) StartCoroutine(LeaveInAr()); else SetMode(Mode.Map); }, "pin", WhichWay()));
            arUi.Add(Spacer());
            var box = Div("ar-card");
            box.Add(Chip(drop.Type, drop.Rarity));
            box.Add(Text(drop.Title, "display"));
            box.Add(Text(drop.Savings ?? drop.OwnerName, "muted mt-4"));
            var verb = drop.Loose || drop.Mine ? "Pick it up" : "Capture";
            box.Add(Text(take ? $"It stays right there. Walk up to it, then tap it or {verb}."
                : drop.Mine && !drop.OwnStop ? "This one is yours. It stays right there; walk around it."
                : "You've collected this one. It stays right there; walk around it.", "muted small mt-8"));
            var buttons = Div("buttons");
            if (take)
            {
                buttons.Add(Action("Leave it", () => StartCoroutine(LeaveInAr()), "secondary"));
                buttons.Add(Action(verb, () => _ = TakeInAr(), drop.Rarity == "rare" ? "rare" : "primary"));
            }
            else
            {
                buttons.Add(Action("Photo", TakePhoto, "secondary"));
                buttons.Add(Action("Done", () => SetMode(Mode.Map), "primary"));
            }
            box.Add(buttons);
            arUi.Add(box);
        }

        bool capturing;

        /// <summary>
        /// Into the bag: an item left on the map (someone else's, or your own back), your own
        /// drop back off the map, or a capture.
        /// </summary>
        async Task TakeInAr()
        {
            if (capturing || encounterDrop == null) return;
            capturing = true;
            var drop = encounterDrop;
            var args = new JObject
            {
                ["lat"] = Location.Lat, ["lng"] = Location.Lng, ["accuracy_m"] = Mathf.Max(Location.Accuracy, 1f),
                ["mock"] = Location.Mocked,
            };
            if (drop.Loose) args["item_id"] = drop.ItemId;
            else args["drop_id"] = drop.Id;
            try
            {
                var result = await Supabase.Rpc(drop.Loose ? "pick_up_item" : drop.Mine && !drop.OwnStop ? "take_back_drop" : "capture", args);
                if (result["player"] is JObject p) SetPlayer(p);
                arUi.Clear();
                collecting = scanning;
                StartCoroutine(AfterCapture(drop, result));
                lastFetch = -999f;
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
            finally
            {
                capturing = false;
            }
        }

        IEnumerator AfterCapture(DropInfo drop, JToken result)
        {
            // The companion, when it's on screen, goes and gets it first. It's in the bag
            // already, so closing AR meanwhile just skips the rest.
            if (Companion != null && Companion.CanFetch(Encounter.Placed))
            {
                arUi.Add(ArTop(() => SetMode(Mode.Map)));
                yield return Companion.Fetch(Encounter.Placed, ArCamera);
                if (mode != Mode.Encounter || encounterDrop != drop) yield break;
            }
            yield return Encounter.Captured(drop.Json);
            if (scanning)
            {
                // Gone from its pin: the next thing there (if there is one) takes its place.
                scanTaken.Add(TakenId(drop));
                if (scanKey != null)
                {
                    Encounter.Forget(scanKey);
                    scanChoice.Remove(scanKey);
                }
                SelectScannedQuietly(null);
                collecting = false;
            }
            arUi.Clear();
            arUi.Add(ArTop(() => SetMode(Mode.Map)));
            arUi.Add(Spacer());
            var box = Div("ar-card");
            FillCaptured(box, drop, result);
            var buttons = Div("buttons");
            buttons.Add(Action("Photo", TakePhoto, "secondary"));
            if (scanning)
                buttons.Add(Action("Keep scanning", () =>
                {
                    UpdateScan();
                    SelectScanned(null);
                }, "primary"));
            else buttons.Add(Action("Done", () => SetMode(Mode.Map), "primary"));
            box.Add(buttons);
            arUi.Add(box);
        }

        /// <summary>What a capture or pick-up put in the bag and earned: its copy, XP, and any quest, event or trail progress.</summary>
        void FillCaptured(VisualElement box, DropInfo drop, JToken result)
        {
            if (drop.Type == "offer" && (!drop.Mine || drop.OwnStop) && !drop.Loose) _ = AfterPlayerQuestStop(drop);
            var kept = result["item"]?.Type == JTokenType.Object;
            var xp = (int?)result["xp"] ?? 0;
            var shelf = kept ? ShelfOf(result["item"]) : null;
            box.Add(Text(drop.Loose && drop.Mine ? "Back in your bag"
                : shelf == "events" ? "Added to your events"
                : shelf == "messages" ? "Kept in your messages"
                : shelf == "collectibles" ? "Added to your collectibles"
                : kept ? "Added to your bag" : "Collected", "strong accent"));
            var copyWords = kept ? CopyWords(result["item"], true) : null;
            if (copyWords != null) box.Add(Text($"Copy {copyWords}", "strong mt-4"));
            if (drop.Collectible != null) _ = AnnounceAward(drop.Collectible);
            if (xp > 0) box.Add(Text($"+{xp} XP", drop.Rarity == "rare" ? "big rare-ink" : "big"));
            box.Add(Text(drop.Title, "display"));
            if ((bool?)result["own"] == true)
                box.Add(Notice("me", "It's yours, so it earns no XP. It counts toward the quest, and your copy can't be traded or redeemed.", "accent"));
            if (result["quest"] is JObject q)
                box.Add(Notice("quests", (bool?)q["completed"] == true
                    ? $"Quest complete · +{(int?)result["points"] ?? 0} points"
                    : $"Quest stop {(int?)q["stage"]} of {(int?)q["stageCount"]} done", "accent"));
            foreach (var e in (JArray)result["events"] ?? new JArray())
                box.Add(Notice("pin", (bool?)e["completed"] == true ? "Event finished" : $"Event stop {(int?)e["found"]} of {(int?)e["total"]}", "accent"));
            if (((JArray)result["rewards"])?.Count > 0) box.Add(Notice("gift", "You got a reward too. It's in your bag.", "rare"));
            if (drop.Trail != null && !drop.Mine && !drop.Loose)
            {
                var t = drop.Trail;
                box.Add(Notice("quests", t.Tour
                    ? $"A stop on the tour {t.Trail} · the rest are on your map"
                    : t.Position >= t.Count
                        ? $"The last stop of {t.Trail}"
                        : $"Trail stop {t.Position} of {t.Count} done · the next one is on your map", "accent"));
                _ = AfterTrailStop(t);
            }
        }

        IEnumerator LeaveInAr()
        {
            arUi.Clear();
            yield return Encounter.Left();
            SetMode(Mode.Map);
        }

        void ViewItemInAr(JToken item)
        {
            SetMode(Mode.ViewItem);
            RenderArLooking();
            StartCoroutine(ShowItemInAr(item));
        }

        IEnumerator ShowItemInAr(JToken item)
        {
            yield return Encounter.ShowItem(item["drop"]);
            if (mode != Mode.ViewItem) yield break;
            arUi.Clear();
            findingWords = null;
            arUi.Add(ArTop(() => SetMode(Mode.Map), "pin", WhichWay()));
            arUi.Add(Spacer());
            var box = Div("ar-card");
            box.Add(Text((string)item["title"], "display"));
            box.Add(Text("Walk around it and take a photo.", "muted mt-4"));
            var buttons = Div("buttons");
            buttons.Add(Action("Photo", TakePhoto, "secondary"));
            buttons.Add(Action("Done", () => SetMode(Mode.Map), "primary"));
            box.Add(buttons);
            arUi.Add(box);
        }

        void TakePhoto()
        {
            StartCoroutine(Share.Photo(
                () => root.style.display = DisplayStyle.None,
                () => root.style.display = DisplayStyle.Flex,
                ShowToast));
        }

        // ================================================================ pages

        void RenderPanel()
        {
            pageScroll.Clear();
            switch (panel)
            {
                case "events": RenderEvents(); break;
                case "quests": RenderQuests(); break;
                case "makequest": RenderMakeQuest(); break;
                case "community": RenderOutings("tour"); break;
                case "hunts": RenderOutings("trail"); break;
                case "maketrail": RenderTrailForm(); break;
                case "trail": RenderTrailEditor(); break;
                case "trailstop": RenderStopForm(); break;
                case "bag": RenderBag(); break;
                case "saved": RenderSaved(); break;
                case "drop": RenderDrop(); break;
                case "me": RenderMe(); break;
                case "friends": RenderFriends(); break;
                case "notes": RenderNotes(); break;
            }
        }

        void P(VisualElement e) => pageScroll.Add(e);

        void SignInPrompt(string why)
        {
            var box = Div("card");
            box.Add(Text(why, "muted"));
            var buttons = Div("stack");
            buttons.Add(Action("Sign in", ShowSignIn, "primary"));
            box.Add(buttons);
            P(box);
        }

        // ---------------------------------------------------------------- quests

        static bool Missing(JToken t) => t == null || t.Type == JTokenType.Null;

        /// <summary>From a community tour's stop: the whole tour on the map.</summary>
        async Task ShowTourOf(TrailInfo stop)
        {
            if (!Location.HasFix) return;
            try
            {
                trails = await Supabase.Rpc("app_trails", new JObject { ["lat"] = Location.Lat, ["lng"] = Location.Lng }) as JArray ?? new JArray();
                var tour = trails.FirstOrDefault(x => (string)x["id"] == stop.TrailId);
                if (tour != null) await ShowTourRoute(tour);
                else ShowToast("That set isn't near here.");
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        /// <summary>A tour on the map: the walking route through its stops, in its suggested order.</summary>
        async Task ShowTourRoute(JToken trail)
        {
            var places = (trail["stops"] as JArray ?? new JArray()).Where(s => !Missing(s["lat"]))
                .Select(s => ((double)s["lat"], (double)s["lng"])).Take(25).ToList();
            if (places.Count < 2)
            {
                ShowQuestStop(trail["next"]);
                return;
            }
            ClosePanel();
            EndDirections();
            CloseCard();
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var coords = string.Join(";", places.Select(p => $"{p.Item2.ToString(inv)},{p.Item1.ToString(inv)}"));
            var url = $"https://api.mapbox.com/directions/v5/mapbox/walking/{coords}?geometries=geojson&overview=full&access_token={Config.MapboxToken}";
            using var request = UnityWebRequest.Get(url);
            var op = request.SendWebRequest();
            while (!op.isDone) await Task.Yield();
            var route = request.result == UnityWebRequest.Result.Success
                ? JObject.Parse(request.downloadHandler.text)["routes"]?.FirstOrDefault()
                : null;
            var points = route != null
                ? ((JArray)route["geometry"]["coordinates"]).Select(c => new Vector2((float)(double)c[1], (float)(double)c[0])).ToList()
                : places.Select(p => new Vector2((float)p.Item1, (float)p.Item2)).ToList();
            Map.SetRoute(points, true);
            Map.LookAt(places[0].Item1, places[0].Item2);
            var minutes = route != null ? Mathf.Max(1, Mathf.RoundToInt((float)(double)route["duration"] / 60f)) : 0;
            ShowToast($"{(string)trail["title"]}: {places.Count} stops{(minutes > 0 ? $" · about {minutes} min on foot" : "")}");
        }

        /// <summary>After capturing a trail's stop: its award if that finished it, else the way to the next stop.</summary>
        async Task AfterTrailStop(TrailInfo stop)
        {
            if (!Location.HasFix) return;
            try
            {
                trails = await Supabase.Rpc("app_trails", new JObject { ["lat"] = Location.Lat, ["lng"] = Location.Lng }) as JArray ?? new JArray();
                var trail = trails.FirstOrDefault(t => (string)t["id"] == stop.TrailId);
                if (trail == null) return;
                if (!Missing(trail["award"]))
                {
                    _ = RefreshBag();
                    ShowToast($"Finished {(string)trail["title"]}: {(string)trail["awardTitle"]} #{(int?)trail["award"]["number"] ?? 1} · +100 XP");
                    return;
                }
                if (Missing(trail["next"])) return;
                var next = DropInfo.From(trail["next"]);
                if (mode == Mode.Map) ShowTrailStop(next);
                else nextStop = next;
            }
            catch (Exception)
            {
                // The trail is in the Quests tab either way.
            }
        }

        /// <summary>A trail's next stop: its card, and the walking route to it.</summary>
        void ShowTrailStop(DropInfo stop)
        {
            if (panel != null) ClosePanel();
            Directions(stop);
        }

        void ShowQuestStop(JToken drop)
        {
            if (Missing(drop))
            {
                ShowToast("That stop isn't open right now.");
                return;
            }
            var d = DropInfo.From(drop);
            ClosePanel();
            Directions(d);
        }

        // ---------------------------------------------------------------- community and hunts

        // Community sets (trails of kind "tour"): spots to collect in any order, or one spot on its
        // own. Hunts (kind "trail"): stops in order, each one found unlocking the next. Both end in
        // a numbered award and 100 XP. Anyone can make them, here or on hololoco.com.

        JArray myTrailList = new();
        JToken trailLimits;
        bool trailsLoaded;
        /// <summary>What's being made or changed: its kind ("tour" or "trail") and, once saved, the trail.</summary>
        string editKind = "trail";
        JToken editingTrail;
        /// <summary>A stop being added: its words and look, kept while its spot is picked on the map.</summary>
        string stopTitle = "", stopMessage = "", stopLook = "note";
        bool placing;
        VisualElement placer;

        static bool IsTour(string kind) => kind == "tour";

        /// <summary>Staff make community sets straight away; anyone else's wait for staff to check them. Staff have no limits.</summary>
        bool StaffMaker => trailLimits is JObject l && Missing(l["trails"]);

        static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

        async Task RefreshTrails()
        {
            if (!Supabase.SignedIn) return;
            try
            {
                var mine = await Supabase.Rpc("my_trails");
                myTrailList = mine?["trails"] as JArray ?? new JArray();
                trailLimits = mine?["limits"];
                if (Location.HasFix)
                    trails = await Supabase.Rpc("app_trails", new JObject { ["lat"] = Location.Lat, ["lng"] = Location.Lng }) as JArray ?? new JArray();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
            trailsLoaded = true;
            if (panel == "community" || panel == "hunts") RenderPanel();
        }

        /// <summary>The Community page or the Hunts page: what you're on, yours, what's near, what you finished.</summary>
        void RenderOutings(string kind)
        {
            var tour = IsTour(kind);
            P(Text(tour ? "Community" : "Hunts", "h1"));
            P(Text(tour
                ? "Spots to collect in any order, like the city's murals, or one spot on its own, like the bats at dusk. Collect them all for an award and 100 XP."
                : "Games across town. Each stop you find unlocks the next one. Find them all, in order, for an award and 100 XP.", "muted mt-8"));
            if (!Supabase.SignedIn)
            {
                SignInPrompt(tour ? "Sign in to collect community sets and make your own." : "Sign in to play hunts and make your own.");
                return;
            }
            var make = Div("stack");
            make.Add(Action(tour ? StaffMaker ? "Make a community set" : "Suggest a community set" : "Make a hunt", () => NewTrail(kind), "primary"));
            P(make);
            if (tour && !StaffMaker) P(Text("Hololoco checks each one before everyone sees it.", "muted small center mt-4"));
            if (!trailsLoaded)
            {
                P(Text("Loading…", "muted mt-16"));
                return;
            }

            var ofKind = trails.Where(t => (string)t["kind"] == kind).ToList();
            bool Finished(JToken t) => !Missing(t["award"]);
            bool Left(JToken t) => (bool?)t["left"] == true;
            var on = ofKind.Where(t => ((int?)t["reached"] ?? 0) > 0 && !Finished(t) && !Left(t)).ToList();
            if (on.Count > 0)
            {
                P(Text("You're on", "strong section-title"));
                foreach (var t in on) P(TrailPlayCard(t));
            }

            var mine = myTrailList.Where(t => (string)t["kind"] == kind).ToList();
            if (mine.Count > 0)
            {
                P(Text(tour ? "Your community sets" : "Your hunts", "strong section-title"));
                foreach (var t in mine)
                {
                    var stops = (t["stops"] as JArray)?.Count ?? 0;
                    var chosen = t;
                    var status = (string)t["review"] switch
                    {
                        "pending" => " · waiting for review",
                        "rejected" => " · not approved",
                        _ => "",
                    };
                    P(QuestLine((string)t["title"],
                        $"{Plural(stops, tour ? "spot" : "stop")} · {(int?)t["started"] ?? 0} started · {(int?)t["finished"] ?? 0} finished{status}",
                        () => OpenTrail(chosen)));
                }
            }

            var near = ofKind.Where(t => ((int?)t["reached"] ?? 0) == 0 && !Finished(t) && !Left(t)).ToList();
            P(Text("Near you", "strong section-title"));
            if (near.Count == 0)
                P(Text(tour
                    ? "None near here yet. Make one: a mural walk, a view, a spot worth the trip."
                    : "None start near here yet. Make one for your friends: a night out to unlock as you go.", "muted mt-8"));
            foreach (var t in near) P(TrailPlayRow(t));

            var left = ofKind.Where(t => Left(t) && !Finished(t)).ToList();
            if (left.Count > 0)
            {
                P(Text("You left", "strong section-title"));
                foreach (var t in left)
                {
                    var id = (string)t["id"];
                    var count = (int?)t["count"] ?? 0;
                    P(QuestLine((string)t["title"], $"{(int?)t["reached"] ?? 0} of {Plural(count, tour ? "spot" : "stop")} · tap to pick it back up",
                        () => _ = LeaveQuest("trail", id, false)));
                }
            }

            var done = ofKind.Where(Finished).ToList();
            if (done.Count > 0)
            {
                P(Text("Finished", "strong section-title"));
                foreach (var t in done)
                    P(QuestLine((string)t["title"], $"{(string)t["awardTitle"]} #{(int?)t.At("award").At("number") ?? 1}", null));
            }
        }

        /// <summary>A hunt or set near you that you haven't started: its size and distance, and a tap for the way there.</summary>
        VisualElement TrailPlayRow(JToken t)
        {
            var tour = (string)t["kind"] == "tour";
            var count = (int?)t["count"] ?? 0;
            var next = t["next"];
            var away = !Missing(next) && Location.HasFix
                ? $" · {(tour ? "nearest" : "starts")} {Words.Distance(DistanceTo(DropInfo.From(next)))} away"
                : "";
            return QuestLine((string)t["title"], $"{Plural(count, tour ? "spot" : "stop")}{away} · from {NameOf(t["owner"])}", () =>
            {
                if (tour && count > 1) _ = ShowTourRoute(t);
                else ShowQuestStop(next);
            });
        }

        /// <summary>A hunt or set you've started: its stops (a hunt names only those found and the next), and the way on.</summary>
        VisualElement TrailPlayCard(JToken t)
        {
            var tour = (string)t["kind"] == "tour";
            var stops = t["stops"] as JArray ?? new JArray();
            var reached = (int?)t["reached"] ?? 0;
            var count = (int?)t["count"] ?? stops.Count;
            var next = t["next"];
            var box = Div("card");
            box.Add(Text((string)t["title"], "display"));
            var progress = tour ? $"{reached} of {Plural(count, "spot")} collected" : $"stop {Mathf.Min(reached + 1, count)} of {count}";
            box.Add(Text($"From {NameOf(t["owner"])} · {progress} · award: {(string)t["awardTitle"]}", "muted small mt-4"));

            var steps = Div("mt-12");
            for (var i = 0; i < stops.Count; i++)
            {
                var stop = stops[i];
                var done = (bool?)stop["done"] == true;
                var last = i == stops.Count - 1;
                var row = Div("step");
                var rail = Div("step-rail");
                var node = Div("step-node");
                if (done)
                {
                    node.AddToClassList("done");
                    node.Add(new Icon("check", 16));
                }
                else if (!tour && i == reached) node.AddToClassList("current");
                rail.Add(node);
                if (!last)
                {
                    var line = Div("step-line");
                    if (done && !tour) line.AddToClassList("done");
                    rail.Add(line);
                }
                row.Add(rail);
                var words = Div("step-text");
                var title = (string)stop["title"];
                words.Add(Text(title ?? "Hidden until you find the one before", title != null && !done ? "strong" : "muted"));
                row.Add(words);
                steps.Add(row);
            }
            box.Add(steps);

            var buttons = Div("stack");
            if (!Missing(next)) buttons.Add(Action(tour ? "Show me the nearest" : "Show me the way", () => ShowQuestStop(next), "primary"));
            else buttons.Add(Text(tour ? "The rest aren't open right now." : "The next stop isn't open right now.", "muted small center mt-8"));
            if (tour && count > 1) buttons.Add(Action("Show the whole set", () => _ = ShowTourRoute(t), "secondary"));
            var trailId = (string)t["id"];
            var trailName = (string)t["title"];
            buttons.Add(Action(tour ? "Leave this set" : "Leave this hunt", () => Confirm($"Leave {trailName}? What you've collected still counts if you come back.",
                () => _ = LeaveQuest("trail", trailId, true)), "link"));
            box.Add(buttons);
            return box;
        }

        void NewTrail(string kind)
        {
            editKind = kind;
            editingTrail = null;
            OpenPanel("maketrail");
        }

        void OpenTrail(JToken t)
        {
            editingTrail = t;
            editKind = (string)t["kind"] ?? "trail";
            OpenPanel("trail");
        }

        void BackToOutings() => OpenPanel(IsTour(editKind) ? "community" : "hunts");

        /// <summary>A new hunt or community set, or a change to one's name, description and award.</summary>
        void RenderTrailForm()
        {
            var tour = IsTour(editKind);
            var editing = editingTrail != null;
            P(Action(editing ? $"‹ {(string)editingTrail["title"]}" : tour ? "‹ Community" : "‹ Hunts",
                () => { if (editing) OpenPanel("trail"); else BackToOutings(); }, "link back-link"));
            P(Text(editing ? "Change it" : tour ? "New community set" : "New hunt", "h1"));
            if (!editing)
                P(Text(tour
                    ? "Spots people collect in any order: a mural walk, the best views, or one spot on its own. You add the spots next."
                      + (StaffMaker ? "" : " Hololoco checks it before everyone sees it.")
                    : "A game across town: people find each stop in order, and each one unlocks the next. You add the stops next.", "muted mt-8"));
            var name = new TextField("Name") { maxLength = 60, value = editing ? (string)editingTrail["title"] ?? "" : "" };
            var about = new TextField("About it (optional)") { multiline = true, maxLength = 400, value = editing ? (string)editingTrail["description"] ?? "" : "" };
            about.AddToClassList("multiline");
            about.verticalScrollerVisibility = ScrollerVisibility.Hidden;
            var award = new TextField("The award for finishing it") { maxLength = 60, value = editing ? (string)editingTrail["awardTitle"] ?? "" : "" };
            P(name);
            P(about);
            P(award);
            P(Text("Everyone who finishes gets it, numbered in the order they finish, with 100 XP. Left empty, it's the name plus \"complete\".", "muted small mt-4"));
            var error = Text("", "error mt-8");
            var buttons = Div("stack");
            buttons.Add(Action(editing ? "Save" : tour ? "Make the set" : "Make the hunt",
                () => _ = SaveTrailDetails(name.value, about.value, award.value, error), "primary"));
            P(buttons);
            P(error);
        }

        async Task SaveTrailDetails(string title, string about, string award, Label error)
        {
            error.text = "";
            if (string.IsNullOrWhiteSpace(title))
            {
                error.text = "Give it a name.";
                return;
            }
            var payload = new JObject
            {
                ["title"] = title.Trim(), ["description"] = about?.Trim() ?? "", ["awardTitle"] = award?.Trim() ?? "", ["kind"] = editKind,
            };
            if (editingTrail != null) payload["id"] = (string)editingTrail["id"];
            var wasPending = (string)editingTrail?["review"] == "pending";
            try
            {
                editingTrail = await Supabase.Rpc("save_trail", new JObject { ["payload"] = payload });
                if ((string)editingTrail?["review"] == "pending" && !wasPending)
                    ShowToast("Sent to Hololoco to check. Everyone sees it once it's approved.");
                _ = RefreshTrails();
                OpenPanel("trail");
            }
            catch (Exception e)
            {
                error.text = Words.For(e);
            }
        }

        /// <summary>One of yours: its stops (in order, for a hunt), adding one, the route, changing and deleting it.</summary>
        void RenderTrailEditor()
        {
            var t = editingTrail;
            var tour = IsTour(editKind);
            P(Action(tour ? "‹ Community" : "‹ Hunts", BackToOutings, "link back-link"));
            if (t == null) return;
            var stops = t["stops"] as JArray ?? new JArray();
            P(Text((string)t["title"], "h1"));
            P(Text(tour ? "Community set · collected in any order" : "Hunt · in order, each stop unlocks the next", "muted mt-4"));
            if (tour && (string)t["review"] == "pending")
                P(Notice("clock", "Waiting for Hololoco to check it. Everyone sees it once it's approved.", "warm"));
            else if (tour && (string)t["review"] == "rejected")
            {
                var reason = (string)t["reviewReason"];
                P(Notice("close", "Not approved" + (string.IsNullOrEmpty(reason) ? "." : $": {reason}") + " Change it to send it again.", "warm"));
            }
            if (!string.IsNullOrEmpty((string)t["description"])) P(Text((string)t["description"], "mt-8"));
            P(Text($"Award: {(string)t["awardTitle"]} · +100 XP · {(int?)t["started"] ?? 0} started · {(int?)t["finished"] ?? 0} finished", "muted small mt-8"));

            P(Text(tour ? "Spots" : "Stops", "strong section-title"));
            if (stops.Count == 0)
                P(Text(tour
                    ? "Add a spot. One is enough for a single-spot event; more make a set to collect in any order."
                    : "Add the first stop. It shows on the map from afar; each one after shows up once people find the one before.", "muted mt-8"));
            for (var i = 0; i < stops.Count; i++)
            {
                var s = stops[i];
                var at = i;
                var row = Div("list-row");
                var words = Div("grow");
                words.Add(Text($"{i + 1}. {(string)s["title"]}", "strong"));
                var note = tour || i == 0 ? "shows from afar" : $"hidden until stop {i} is found";
                if ((bool?)s["onMap"] != true) note += (string)s["review"] == "pending" ? " · waiting for review" : " · not on the map now";
                words.Add(Text(note, "muted small mt-2"));
                row.Add(words);
                if (!tour)
                {
                    row.Add(Action("↑", i > 0 ? () => _ = MoveStop(at, -1) : (Action)null, "small-action link" + (i > 0 ? "" : " off")));
                    row.Add(Action("↓", i < stops.Count - 1 ? () => _ = MoveStop(at, 1) : (Action)null, "small-action link" + (i < stops.Count - 1 ? "" : " off")));
                }
                var question = $"Take {(string)s["title"]} off?" + ((string)s["type"] == "message" ? " It comes off the map too." : "");
                row.Add(Action("Remove", () => Confirm(question, () => _ = RemoveStop(at)), "small-action link"));
                P(row);
            }
            if (!tour && stops.Count == 1) P(Text("Add at least one more: each stop unlocks the next.", "muted small mt-8"));

            var limit = (int?)trailLimits?["stops"];
            var full = limit != null && stops.Count >= limit;
            var buttons = Div("stack");
            if (!full) buttons.Add(Action(tour ? "Add a spot" : "Add a stop", NewStop, "primary"));
            else buttons.Add(Text($"That's {limit} stops, as many as your plan allows for one. Need more? Contact us on hololoco.com.", "muted small center mt-8"));
            var row2 = Div("buttons tight");
            if (stops.Count > 0) row2.Add(Action("Show on the map", () => ShowMyRoute(t), "secondary"));
            row2.Add(Action("Change it", () => OpenPanel("maketrail"), "secondary"));
            buttons.Add(row2);
            buttons.Add(Action("Delete", () => Confirm($"Delete {(string)t["title"]} and its stops?", () => _ = DeleteTrail(t)), "link"));
            P(buttons);
        }

        /// <summary>Your own hunt or set on the map: the walking route through its stops, or the one spot.</summary>
        void ShowMyRoute(JToken t)
        {
            var stops = t["stops"] as JArray ?? new JArray();
            if (stops.Count >= 2)
            {
                _ = ShowTourRoute(t);
                return;
            }
            if (stops.Count == 0 || Missing(stops[0]["lat"])) return;
            ClosePanel();
            UpdateLookHeight();
            Map.LookAt((double)stops[0]["lat"], (double)stops[0]["lng"]);
        }

        async Task MoveStop(int at, int by)
        {
            var ids = (editingTrail["stops"] as JArray ?? new JArray()).Select(s => (string)s["dropId"]).ToList();
            (ids[at], ids[at + by]) = (ids[at + by], ids[at]);
            await SetStops(ids);
        }

        async Task<bool> SetStops(List<string> ids)
        {
            try
            {
                editingTrail = await Supabase.Rpc("set_trail_stops", new JObject
                {
                    ["trail_id"] = (string)editingTrail["id"], ["drop_ids"] = JArray.FromObject(ids),
                });
                if (panel == "trail") RenderPanel();
                _ = RefreshTrails();
                return true;
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
                return false;
            }
        }

        /// <summary>Takes a stop off. A message made as a stop comes off the map too; anything else stays.</summary>
        async Task RemoveStop(int at)
        {
            var stops = editingTrail["stops"] as JArray ?? new JArray();
            var stop = stops[at];
            if (!await SetStops(stops.Where((_, i) => i != at).Select(s => (string)s["dropId"]).ToList())) return;
            if ((string)stop["type"] != "message") return;
            try
            {
                await Supabase.DeleteDrop((string)stop["dropId"]);
            }
            catch (Exception)
            {
                // It stays on the map as an ordinary message, to delete on hololoco.com.
            }
            lastFetch = -999f;
        }

        /// <summary>Deletes a hunt or set, and the messages made as its stops (anything else stays on the map).</summary>
        async Task DeleteTrail(JToken t)
        {
            try
            {
                await Supabase.Rpc("delete_trail", new JObject { ["trail_id"] = (string)t["id"] });
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
                return;
            }
            foreach (var s in (t["stops"] as JArray ?? new JArray()).Where(s => (string)s["type"] == "message"))
            {
                try
                {
                    await Supabase.DeleteDrop((string)s["dropId"]);
                }
                catch (Exception)
                {
                    // Left as an ordinary message.
                }
            }
            lastFetch = -999f;
            editingTrail = null;
            ShowToast($"Deleted {(string)t["title"]}.");
            BackToOutings();
            _ = RefreshTrails();
        }

        void NewStop()
        {
            stopTitle = "";
            stopMessage = "";
            stopLook = "note";
            OpenPanel("trailstop");
        }

        /// <summary>A new stop: a message people collect, where you stand or at a spot picked on the map.</summary>
        void RenderStopForm()
        {
            var tour = IsTour(editKind);
            var count = (editingTrail?["stops"] as JArray)?.Count ?? 0;
            P(Action($"‹ {(string)editingTrail?["title"]}", () => OpenPanel("trail"), "link back-link"));
            P(Text(tour ? "Add a spot" : $"Stop {count + 1}", "h1"));
            P(Text(tour
                ? "A message people collect at the spot. Say what's there and what to look for."
                : count == 0
                    ? "The first stop shows on the map from afar. Say where the hunt begins."
                    : "It stays hidden until people find the stop before. Then it shows up, with the way there.", "muted mt-8"));
            var title = new TextField("Title") { maxLength = 70, value = stopTitle };
            var message = new TextField("Message") { multiline = true, maxLength = 400, value = stopMessage };
            message.AddToClassList("multiline");
            message.verticalScrollerVisibility = ScrollerVisibility.Hidden;
            title.RegisterValueChangedCallback(e => stopTitle = e.newValue);
            message.RegisterValueChangedCallback(e => stopMessage = e.newValue);
            P(title);
            P(message);
            P(Text("How it looks", "strong small mt-16"));
            var looks = Div("looks-picker");
            foreach (var (id, name) in Looks)
            {
                var b = new Tap(name, null);
                b.AddToClassList("look-chip");
                b.clicked += () =>
                {
                    stopLook = id;
                    foreach (var other in looks.Children()) other.EnableInClassList("selected", other == b);
                };
                b.EnableInClassList("selected", id == stopLook);
                looks.Add(b);
            }
            P(looks);
            var error = Text("", "error mt-8");
            var buttons = Div("stack");
            buttons.Add(Action("Put it where I'm standing", () =>
            {
                if (!Location.HasFix) error.text = "Finding your location…";
                else _ = SaveStop(Location.Lat, Location.Lng, error);
            }, "primary"));
            buttons.Add(Action("Pick the spot on the map", () =>
            {
                if (string.IsNullOrWhiteSpace(stopTitle)) error.text = "Give it a title first.";
                else StartPlacing();
            }, "secondary"));
            buttons.Add(Action("Cancel", () => OpenPanel("trail"), "link"));
            P(buttons);
            P(error);
        }

        /// <summary>
        /// Puts the stop on the map (a message, for everyone) and adds it to the hunt or set. From the
        /// map picker there's no form showing (error null), so a problem shows as a toast and the form comes back.
        /// </summary>
        async Task SaveStop(double lat, double lng, Label error)
        {
            void Fail(string why)
            {
                if (error != null && panel == "trailstop") error.text = why;
                else
                {
                    ShowToast(why);
                    OpenPanel("trailstop");
                }
            }

            if (error != null) error.text = "";
            if (editingTrail == null) return;
            if (string.IsNullOrWhiteSpace(stopTitle))
            {
                Fail("Give it a title.");
                return;
            }
            var payload = new JObject
            {
                ["type"] = "message", ["title"] = stopTitle.Trim(), ["description"] = stopMessage?.Trim() ?? "",
                ["objectId"] = stopLook, ["assetId"] = null,
                ["placement"] = new JObject { ["lat"] = lat, ["lng"] = lng, ["height"] = 0, ["size"] = 2, ["turn"] = 0 },
                ["timeZone"] = TimeZoneId(), ["timing"] = new JObject { ["kind"] = "always" },
                ["audience"] = "everyone",
            };
            string dropId;
            try
            {
                dropId = (string)await Supabase.Rpc("save_drop", new JObject { ["payload"] = payload });
            }
            catch (HololocoError e) when (e.Code == "profile_incomplete")
            {
                ShowProfileForm(() => _ = SaveStop(lat, lng, error));
                return;
            }
            catch (Exception e)
            {
                Fail(e is HololocoError h && h.Code.StartsWith("limit_")
                    ? "You've reached your plan's limit for drops. Delete one, or try tomorrow."
                    : Words.For(e));
                return;
            }
            try
            {
                editingTrail = await Supabase.Rpc("add_trail_stop", new JObject { ["trail_id"] = (string)editingTrail["id"], ["drop_id"] = dropId });
            }
            catch (Exception e)
            {
                // Not a stop after all: take the message back off the map.
                try
                {
                    await Supabase.DeleteDrop(dropId);
                }
                catch (Exception)
                {
                    // Left as an ordinary message.
                }
                Fail(Words.For(e));
                return;
            }
            lastFetch = -999f;
            ShowToast(IsTour(editKind) ? "Spot added." : "Stop added.");
            OpenPanel("trail");
            _ = RefreshTrails();
        }

        /// <summary>Where the picker's pin points: the middle of the screen, a little above halfway (pixels from the bottom left).</summary>
        static Vector2 PlacingPoint() => new Vector2(Screen.width / 2f, Screen.height * 0.55f);

        /// <summary>Picks a stop's spot: the map with a pin fixed in its middle, and the map moved under it by hand.</summary>
        void StartPlacing()
        {
            placing = true;
            CloseCard();
            ClosePanel();
            Map.LookHeight = 0.55f;
            var last = (editingTrail?["stops"] as JArray)?.LastOrDefault();
            if (last != null && !Missing(last["lat"])) Map.LookAt((double)last["lat"], (double)last["lng"]);
            else if (Location.HasFix) Map.LookAt(Location.Lat, Location.Lng);

            placer?.RemoveFromHierarchy();
            placer = Div("placer");
            placer.pickingMode = PickingMode.Ignore;
            var point = PlacingPoint();
            var p = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(point.x, Screen.height - point.y));
            var mark = Div("placer-pin");
            mark.pickingMode = PickingMode.Ignore;
            mark.Add(new Icon("pin", 48));
            mark.style.translate = new Translate(p.x - 24f, p.y - 42f);
            placer.Add(mark);
            var sheet = Div("card-sheet placer-sheet");
            sheet.Add(Text($"Move the map so the pin is on {stopTitle.Trim()}.", "strong"));
            var buttons = Div("buttons tight");
            buttons.Add(Action("Cancel", () =>
            {
                EndPlacing();
                OpenPanel("trailstop");
            }, "secondary"));
            buttons.Add(Action("Put it here", PlaceHere, "primary"));
            sheet.Add(buttons);
            placer.Add(sheet);
            root.Add(placer);
            UpdateChrome();
        }

        void PlaceHere()
        {
            if (!Map.LatLngAt(PlacingPoint(), out var lat, out var lng))
            {
                ShowToast("Tilt the map down a little so the pin is on the ground.");
                return;
            }
            EndPlacing();
            ShowToast("Adding it…");
            _ = SaveStop(lat, lng, null);
        }

        void EndPlacing()
        {
            placing = false;
            placer?.RemoveFromHierarchy();
            placer = null;
            UpdateChrome();
        }

        // ---------------------------------------------------------------- bag

        /// <summary>
        /// The bag, in four tabs: Offers (held: exactly what fills the bag's spaces);
        /// Collectibles (3D objects, the items of collections, and kept messages); Awards (for
        /// finishing a collection, a community set or a hunt); and Redeemed/Dropped (coupons
        /// used, or left on the map). Only offers, coupons worth real goods and services, use
        /// the bag's spaces.
        /// </summary>
        void RenderBag()
        {
            // Tabs that are gone: Events left the bag, and Objects and Messages are in Collectibles.
            if (bagFilter == "events") bagFilter = "offers";
            if (bagFilter is "objects" or "messages") bagFilter = "collectibles";
            var shown = bag.Where(i => (string)i["status"] != "discarded").ToList();
            int Count(string shelf) => shown.Count(i => ShelfOf(i) == shelf && (string)i["status"] == "held");
            var used = (int?)player?["bagUsed"] ?? Count("offers");
            var slots = (int?)player?["bagSlots"] ?? 10;
            var eventsHeld = (int?)player?["eventsHeld"] ?? Count("events");
            var eventSlots = (int?)player?["eventSlots"] ?? 50;
            var inBag = bagFilter is "offers" or "scans";

            var head = Div("row");
            head.Add(Text("Your bag", "h1 grow"));
            if (Supabase.SignedIn)
            {
                var right = new VisualElement();
                right.style.alignItems = Align.FlexEnd;
                right.Add(Text(inBag ? $"{used} of {slots} spaces"
                    : bagFilter == "redeemed" ? "Used, or left on the map"
                    : "", "strong small"));
                if (inBag)
                {
                    var dots = Div("dots");
                    for (var i = 0; i < slots && i < 20; i++) dots.Add(Div(i < used ? "dot" : "dot empty"));
                    right.Add(dots);
                }
                head.Add(right);
            }
            P(head);
            if (!Supabase.SignedIn)
            {
                SignInPrompt("Sign in to start collecting.");
                return;
            }

            var tabs = new ScrollView(ScrollViewMode.Horizontal)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                verticalScrollerVisibility = ScrollerVisibility.Hidden,
            };
            tabs.AddToClassList("bag-tabs");
            foreach (var (id, label) in new[] { ("offers", "Offers"), ("scans", "Scans"), ("collectibles", "Collectibles"), ("awards", "Awards"), ("redeemed", "Redeemed/Dropped") })
            {
                var n = shown.Count(i => TabOf(i) == id);
                var s = new Tap(n > 0 ? $"{label} {n}" : label, () => { bagFilter = id; RenderPanel(); });
                s.AddToClassList("segment");
                s.EnableInClassList("selected", bagFilter == id);
                tabs.Add(s);
            }
            P(tabs);

            // Tiles' models stay loaded while their items are in the bag, so the tabs switch at once.
            Preview.KeepTiles(shown.Select(i => (string)i["id"]).ToHashSet());
            var here = shown.Where(i => TabOf(i) == bagFilter).ToList();
            if (bagFilter == "collectibles" && here.Count > 0)
            {
                RenderCollectibles(here);
                return;
            }
            if (bagFilter == "awards" && here.Count > 0)
            {
                RenderAwards(here);
                return;
            }
            if (here.Count == 0)
            {
                var empty = Div("card");
                empty.Add(Text(bagFilter switch
                {
                    "offers" => "No offers yet. Capture a business's deal on the map, then redeem it at the counter.",
                    "scans" => "No scans yet. A free one comes every day in Explore, and you earn more from streaks, level-ups, quests and visits.",
                    "awards" => "No awards yet. Finish a collection, a hunt or a community set to earn one, numbered in the order people finish.",
                    "redeemed" => "Nothing redeemed or dropped lately. Coupons you use stay here for 30 days, and ones you drop on the map stay until someone picks them up.",
                    _ => "Nothing here yet. The 3D objects, collection items and messages you pick up on the map are kept here.",
                }, "muted"));
                P(empty);
            }
            else
            {
                var grid = Div("grid");
                foreach (var item in here) grid.Add(BagTile(item));
                P(grid);
            }
            if (inBag) RoomLine(slots - used);
        }

        /// <summary>"Room for 3 more offers", under the offers that fill the bag's spaces.</summary>
        void RoomLine(int room)
        {
            if (room > 0) P(Text(room == 1 ? "1 space left for offers and scans" : $"{room} spaces left for offers and scans", "room"));
        }

        /// <summary>A part of a tab: its name, and a word or count on the right.</summary>
        static VisualElement SectionHead(string title, string right)
        {
            var head = Div("row bag-section");
            head.Add(Text(title, "title grow"));
            head.Add(Text(right, "muted small"));
            return head;
        }

        /// <summary>Which part of the Collectibles tab an item goes in.</summary>
        static string SectionOf(JToken item) =>
            item["drop"].At("collectible") is JObject ? "collections" : ShelfOf(item) == "messages" ? "messages" : "objects";

        /// <summary>Collections folded shut on the Collectibles tab (kept on the phone).</summary>
        HashSet<string> foldedCollections;

        /// <summary>
        /// The Collectibles tab, in three parts: 3D objects; each collection, with your copies in
        /// its order and an outline for each one still to find, folding shut with a tap on its
        /// name; and the messages you've kept. None of them use the bag's spaces.
        /// </summary>
        void RenderCollectibles(List<JToken> items)
        {
            var objects = items.Where(i => SectionOf(i) == "objects").ToList();
            var copies = items.Where(i => SectionOf(i) == "collections").ToList();
            var messages = items.Where(i => SectionOf(i) == "messages").ToList();

            if (objects.Count > 0)
            {
                P(SectionHead("Objects", objects.Count.ToString()));
                var grid = Div("grid");
                foreach (var item in objects) grid.Add(BagTile(item));
                P(grid);
            }

            if (copies.Count > 0)
            {
                foldedCollections ??= new HashSet<string>(PlayerPrefs.GetString("hl.folded", "").Split(',', StringSplitOptions.RemoveEmptyEntries));
                var groups = copies.GroupBy(i => (string)i["drop"].At("collectible").At("collectionId") ?? "").ToList();
                P(SectionHead("Collections", groups.Count.ToString()));
                foreach (var group in groups)
                {
                    var id = group.Key;
                    var name = (string)group.First()["drop"].At("collectible").At("collection") ?? "A collection";
                    // The newest count of items any copy knows of: the collection may have grown.
                    var count = group.Select(i => (int?)i["drop"].At("collectible").At("count") ?? 0).Max();
                    var held = group.Where(i => (string)i["status"] == "held")
                        .Select(i => (int?)i["drop"].At("collectible").At("position") ?? 0).Distinct().Count();
                    var finished = bag.Any(i => (string)i["status"] != "discarded" && (string)i["drop"].At("award").At("collectionId") == id);
                    var open = !foldedCollections.Contains(id);

                    var head = Div("row collection-head fold-head");
                    head.Add(Text(name, "strong grow"));
                    head.Add(Text(finished ? "Finished" : $"{held} of {count}", "muted small"));
                    var chevron = new Icon("chevron", 18);
                    chevron.AddToClassList("fold-chevron");
                    head.Add(chevron);
                    var grid = Div("grid");
                    var byPosition = group.GroupBy(i => (int?)i["drop"].At("collectible").At("position") ?? 0).ToDictionary(g => g.Key, g => g.First());
                    for (var position = 1; position <= count; position++)
                        grid.Add(byPosition.TryGetValue(position, out var copy) ? BagTile(copy) : MissingTile(position, count));
                    void SetOpen(bool on)
                    {
                        grid.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
                        chevron.style.rotate = new Rotate(new Angle(on ? 90f : 0f, AngleUnit.Degree));
                    }
                    SetOpen(open);
                    // Folds in place, so the page keeps its scroll.
                    head.AddManipulator(new Clickable(() =>
                    {
                        open = !open;
                        if (open) foldedCollections.Remove(id);
                        else foldedCollections.Add(id);
                        PlayerPrefs.SetString("hl.folded", string.Join(",", foldedCollections));
                        SetOpen(open);
                    }));
                    P(head);
                    P(grid);
                }
            }

            if (messages.Count > 0)
            {
                P(SectionHead("Messages", messages.Count == 1 ? "1 kept" : $"{messages.Count} kept"));
                var grid = Div("grid");
                foreach (var item in messages) grid.Add(BagTile(item));
                P(grid);
            }
        }

        /// <summary>Awards for finishing things: collections, community sets, then hunts.</summary>
        void RenderAwards(List<JToken> awards)
        {
            // An award says what it was for: a collection, or a trail of kind "tour" (a community
            // set) or "trail" (a hunt; also an older award whose trail is gone).
            static string ForWhat(JToken i) => (string)i["drop"].At("award").At("trailId") == null ? "collection"
                : (string)i["drop"].At("award").At("kind") == "tour" ? "community" : "hunt";
            foreach (var (what, title) in new[] { ("collection", "Collections completed"), ("community", "Community completed"), ("hunt", "Hunts completed") })
            {
                var list = awards.Where(i => ForWhat(i) == what).ToList();
                if (list.Count == 0) continue;
                P(SectionHead(title, list.Count.ToString()));
                var grid = Div("grid");
                foreach (var item in list) grid.Add(BagTile(item));
                P(grid);
            }
        }

        /// <summary>An item of a collection you haven't found yet: just its number.</summary>
        VisualElement MissingTile(int position, int count)
        {
            var tile = Div("tile tile-missing");
            var inner = Div("tile-inner");
            var art = Div("tile-art");
            art.Add(Text("?", "h1"));
            inner.Add(art);
            inner.Add(Text($"{position} of {count}", "strong tile-name"));
            inner.Add(Text("Still to find", "muted small tile-sub one-line"));
            tile.Add(inner);
            return tile;
        }

        /// <summary>After capturing a collectible: if that finished its collection, say so.</summary>
        async Task AnnounceAward(CollectibleInfo collectible)
        {
            try
            {
                var had = bag.Any(i => (string)i["drop"].At("award").At("collectionId") == collectible.CollectionId);
                await RefreshBag();
                var award = bag.FirstOrDefault(i => (string)i["drop"].At("award").At("collectionId") == collectible.CollectionId);
                if (had || award == null) return;
                ShowToast($"Collection finished: {(string)award["title"]} #{(int?)award["copy"] ?? 1} · +100 XP");
            }
            catch (Exception)
            {
                // The award is in the bag either way.
            }
        }

        /// <summary>
        /// The bag tab an item shows on: Redeemed/Dropped for a coupon used or left on the map
        /// (so Offers is exactly what fills the bag's spaces); Awards for finishing something;
        /// Offers; everything else (objects, collection items, messages) Collectibles.
        /// </summary>
        static string TabOf(JToken item) =>
            (string)item["status"] == "redeemed" ? "redeemed"
            : item["drop"].At("award") is JObject ? "awards"
            : ShelfOf(item) switch
            {
                "offers" => (string)item["status"] == "dropped" ? "redeemed" : "offers",
                // Scans have a tab of their own (they still use the bag's spaces, like offers).
                "scans" => (string)item["status"] == "dropped" ? "redeemed" : "scans",
                "events" => "events",
                _ => "collectibles",
            };

        /// <summary>Which tab an item goes on (the database says; this is for an older answer).</summary>
        static string ShelfOf(JToken item)
        {
            var shelf = (string)item["shelf"];
            if (shelf != null) return shelf;
            var kind = (string)item["kind"];
            if (item["drop"].At("collectible") is JObject || item["drop"].At("award") is JObject) return "collectibles";
            return kind == "offer" ? "offers" : kind == "object" ? "objects"
                : item["drop"].At("found") is JObject ? "events" : "messages";
        }

        /// <summary>"#3", or "#3 of 120" with how many copies there are.</summary>
        static string CopyWords(JToken item, bool withTotal)
        {
            var copy = (int?)item["copy"];
            if (copy == null) return null;
            var copies = (int?)item["drop"].At("collectible").At("copies") ?? (int?)item["copies"];
            return withTotal && copies != null ? $"#{copy} of {copies}" : $"#{copy}";
        }

        VisualElement BagTile(JToken item)
        {
            var kind = (string)item["kind"];
            var rarity = (string)item["rarity"];
            var drop = item["drop"];
            var status = (string)item["status"];
            var tile = Div("tile");
            var inner = Div("tile-inner");
            var art = Div("tile-art " + RarityClass("thumb", kind, rarity));
            var icon = new Icon(kind == "scan" ? "explore" : Icon.For(kind, (string)drop.At("objectId")), 48);
            art.Add(icon);
            // Everything but redeemed coupons (and scans, which have no model) turns on its turntable
            // once its model is in; the icon shows until then (and stays if the model can't load).
            if (kind != "scan" && TabOf(item) is "offers" or "collectibles" or "awards")
                Preview.TileFor((string)item["id"], drop, art, picture =>
                {
                    art.style.backgroundImage = new StyleBackground(Background.FromRenderTexture(picture));
                    art.AddToClassList("tile-art-3d");
                    icon.style.display = DisplayStyle.None;
                });
            var ladder = drop.At("ladder") as JObject;
            var renew = drop.At("renew") as JObject;
            var badge = Text(status == "redeemed" ? "Redeemed" : status == "dropped" ? "On the map"
                : (string)item["passOn"] == "give" ? "For a friend"
                : (string)item["passOn"] == "use" ? "First visit"
                : ladder != null ? $"Visit {(int?)ladder["step"] ?? 2} of {(int?)ladder["of"] ?? 4}"
                : renew != null ? ((int?)renew["of"] is int uses ? $"Use {(int?)renew["use"] ?? 2} of {uses}" : "Comes back daily")
                : drop.At("award") is JObject ? "Award"
                : kind == "scan" ? (rarity == "epic" ? "Epic" : Words.Rarity(rarity))
                : kind == "offer" || drop.At("collectible") is JObject ? Words.Rarity(rarity)
                : ShelfOf(item) == "events" ? "Event" : kind == "message" ? "Message" : "3D object",
                "tile-badge " + RarityClass("chip", kind, rarity));
            art.Add(badge);
            var copy = CopyWords(item, false);
            if (copy != null) art.Add(Text(copy, "tile-copy strong"));
            inner.Add(art);
            inner.Add(Text((string)item["title"], "strong tile-name"));
            inner.Add(Text(kind == "scan" ? Words.ScanSpec(SizeOf(item), MinutesOf(item)) + ((string)item["source"] == "daily" ? " · today" : "")
                : (string)drop.At("owner").At("name") ?? "", "muted small tile-sub one-line"));
            tile.Add(inner);
            tile.AddManipulator(new Clickable(() => ShowItem(item)));
            return tile;
        }

        /// <summary>One item from the bag, turning in 3D, with what you can do with it.</summary>
        void ShowItem(JToken item)
        {
            if ((string)item["kind"] == "scan")
            {
                ShowScanItem(item);
                return;
            }
            var box = Overlay("at-bottom");
            var overlay = box.parent;
            void Close()
            {
                overlay.RemoveFromHierarchy();
                Preview.SetVisible(false);
            }

            // The top, as on the map's card, drags down to close the sheet: the handle and the X, the
            // item turning on its turntable, and its heading with Locate on the right.
            var top = Div("sheet-top");
            var bar = Div("sheet-bar");
            bar.Add(Div("handle"));
            var x = Div("close-x");
            x.Add(new Icon("close", 20));
            x.AddManipulator(new Clickable(Close));
            bar.Add(x);
            top.Add(bar);

            // The item turning on its turntable. The picture takes the box's shape, so it fills it.
            var preview = Div("preview");
            void ShowPicture() => preview.style.backgroundImage = new StyleBackground(Background.FromRenderTexture(Preview.Texture));
            ShowPicture();
            preview.RegisterCallback<GeometryChangedEvent>(e =>
            {
                if (Preview.Fit(e.newRect.width, e.newRect.height)) ShowPicture();
            });
            top.Add(preview);
            Preview.Show(item["drop"]);
            Preview.SetVisible(true);

            var kind = (string)item["kind"];
            var status = (string)item["status"];
            var offer = item["drop"].At("offer");
            // The heading: what it is on the left; on the right, Locate, which goes to its spot on the map.
            var head = Div("row mt-16");
            var words = Div("grow");
            words.Add(Chip(kind, (string)item["rarity"]));
            words.Add(Text((string)item["title"], "display"));
            var savings = (string)offer.At("savings");
            if (savings != null) words.Add(Text(savings, "strong lead mt-8"));
            head.Add(words);
            if (SpotOf(item) is { } spot)
            {
                var locate = Div("focus-tile");
                locate.Add(new Icon("recenter", 30));
                locate.Add(Text("Locate", "small"));
                locate.AddManipulator(new Clickable(() =>
                {
                    Close();
                    Locate(item, spot.lat, spot.lng);
                }));
                head.Add(locate);
            }
            top.Add(head);
            box.Add(top);
            DragToClose(box, top, Close);
            var worth = Words.Value((int?)item["valueNowCents"] ?? -1, (int?)offer.At("decayPercent") ?? 0, (int?)offer.At("decayDays") ?? 7);
            if (worth != null) box.Add(Text(worth, "muted mt-4"));
            foreach (var line in LadderLines(item)) box.Add(Text(line, "strong mt-8"));
            var copyOf = CopyWords(item, true);
            if (copyOf != null)
                box.Add(Text((int?)item["copy"] == 1 ? $"Copy {copyOf} · the first one collected" : $"Copy {copyOf} collected",
                    "strong mt-8"));

            // Read across: Redeem the whole width (a coupon); View in AR; Drop, Send to a friend.
            // The X and dragging the top down close it.
            var actions = Div("stack mt-4");
            void Row(params VisualElement[] buttons)
            {
                var row = Div("buttons tight");
                foreach (var b in buttons)
                    if (b != null) row.Add(b);
                actions.Add(row);
            }
            var viewInAr = Action("View in AR", () => { Close(); ViewItemInAr(item); }, "secondary");
            if (status == "held")
            {
                if (kind == "offer") RedeemRows(item, Close, b => Row(b));
                if ((bool?)item["tradeable"] ?? true)
                {
                    Row(viewInAr);
                    Row(Action("Drop", () => { Close(); ChooseDrop(item); }, "secondary"),
                        Action("Send to a friend", () => { Close(); _ = GiveToFriend(item); }, "secondary"));
                }
                else if ((string)item["passOn"] == "give") Row(viewInAr);
                else if (ShelfOf(item) == "offers")
                {
                    // It can't be given or dropped (the business's rule, or your own copy), so putting it
                    // back is how its space comes free. Its pin stays, to pick it up again.
                    box.Add(Text("This one can't be given or dropped.", "muted small mt-8"));
                    Row(viewInAr, Action("Put it back", () =>
                    {
                        Close();
                        Confirm($"Put {(string)item["title"]} back? It frees a space in your bag, and it stays on the map to pick up again.",
                            () => _ = PutBack(item));
                    }, "secondary"));
                }
                else Row(viewInAr);
            }
            else
            {
                box.Add(Text(status == "redeemed" ? "Redeemed." : "Dropped on the map. Go back to it to pick it up again.", "muted mt-12"));
                Row(viewInAr);
            }
            box.Add(actions);
        }

        /// <summary>Drop: for your friends only, or for anyone who comes by. Cancel goes back to the item.</summary>
        void ChooseDrop(JToken item)
        {
            var box = Overlay("at-bottom");
            var overlay = box.parent;
            box.Add(Text($"Drop {(string)item["title"]} here", "display"));
            box.Add(Text("It stays where you're standing. If nobody picks it up in 7 days, it comes back to your bag.", "muted mt-8"));
            var buttons = Div("stack mt-8");
            buttons.Add(Action("Drop for your friends", () =>
            {
                overlay.RemoveFromHierarchy();
                _ = LeaveHere(item, true);
            }, "secondary"));
            buttons.Add(Action("Drop for everyone", () =>
            {
                overlay.RemoveFromHierarchy();
                _ = LeaveHere(item, false);
            }, "secondary"));
            buttons.Add(Action("Cancel", () =>
            {
                overlay.RemoveFromHierarchy();
                ShowItem(item);
            }, "link"));
            box.Add(buttons);
        }

        /// <summary>
        /// Where an item belongs on the map: where it lies now if it was dropped, else the spot it
        /// was picked up from. Awards have none.
        /// </summary>
        static (double lat, double lng)? SpotOf(JToken item)
        {
            if (item["onMap"] is JObject here && !Missing(here["lat"])) return ((double)here["lat"], (double)here["lng"]);
            var placement = item["drop"].At("placement");
            return placement is JObject && !Missing(placement["lat"]) ? ((double)placement["lat"], (double)placement["lng"]) : null;
        }

        /// <summary>
        /// Locate, from the bag: back to the map, gliding to the item's spot, with its pin's card
        /// (down, so the map shows). The pin is the one on the map (or the item itself, dropped
        /// there); if it isn't loaded, a stand-in from the item's copy of it.
        /// </summary>
        void Locate(JToken item, double lat, double lng)
        {
            ClosePanel();
            var itemId = (string)item["id"];
            var dropId = (string)item["dropId"];
            var pin = item["onMap"] is JObject
                ? Everything().FirstOrDefault(d => d.ItemId == itemId)
                : dropId == null ? null : Everything().FirstOrDefault(d => d.Id == dropId && !d.Loose);
            if (pin == null && item["drop"] is JObject copy)
            {
                pin = DropInfo.From(copy);
                pin.Id ??= itemId;
                pin.Lat = lat;
                pin.Lng = lng;
                // It's in your bag: collected, and not a quest stop or set spot any more as far as this card knows.
                pin.Captured = true;
                pin.QuestName = null;
                pin.Trail = null;
                located = pin;
                ApplyFilter();
            }
            if (pin == null)
            {
                CloseCard();
                UpdateLookHeight();
                Map.LookAt(lat, lng);
                return;
            }
            // Shown whatever the filter, till its card closes.
            if (located != pin && !Passes(pin))
            {
                located = pin;
                ApplyFilter();
            }
            SelectDrop(pin, true);
            FocusOn(pin);
        }

        // ---------------------------------------------------------------- leave a message

        void RenderDrop()
        {
            P(Text(dropOffer ? "Put an offer here" : "Leave a message", "h1"));
            if (!Supabase.SignedIn)
            {
                SignInPrompt("Sign in to leave messages for people who come by.");
                return;
            }
            if (canOffer == null) _ = LoadCanOffer();
            if (canOffer == true)
            {
                // A business chooses: a message, or an offer for its business (a booth, a stall).
                var kinds = Div("looks-picker");
                foreach (var (offer, name) in new[] { (false, "Message"), (true, "Offer for my business") })
                {
                    var chip = new Tap(name, () =>
                    {
                        dropOffer = offer;
                        RenderPanel();
                    });
                    chip.AddToClassList("look-chip");
                    chip.EnableInClassList("selected", offer == dropOffer);
                    kinds.Add(chip);
                }
                P(kinds);
            }
            if (dropOffer && canOffer == true)
            {
                RenderOfferForm();
                return;
            }
            P(Text("It goes right where you're standing, for anyone who comes by.", "muted mt-8"));
            var title = new TextField("Title") { maxLength = 70 };
            var message = new TextField("Message") { multiline = true, maxLength = 400 };
            message.AddToClassList("multiline");
            message.verticalScrollerVisibility = ScrollerVisibility.Hidden;
            P(title);
            P(message);
            P(Text("How it looks", "strong small mt-16"));
            var chosen = "note";
            var looks = Div("looks-picker");
            foreach (var (id, name) in Looks)
            {
                var b = new Tap(name, null);
                b.AddToClassList("look-chip");
                b.clicked += () =>
                {
                    chosen = id;
                    foreach (var other in looks.Children()) other.EnableInClassList("selected", other == b);
                };
                b.EnableInClassList("selected", id == chosen);
                looks.Add(b);
            }
            P(looks);
            var friendsOnly = new UnityEngine.UIElements.Toggle("Only my friends can see it") { value = false };
            friendsOnly.AddToClassList("switch");
            friendsOnly.AddToClassList("mt-16");
            P(friendsOnly);
            var error = Text("", "error mt-8");
            var buttons = Div("stack");
            buttons.Add(Action("Drop it here", () => _ = PostMessage(title.value, message.value, chosen, error, friendsOnly.value), "primary"));
            buttons.Add(Action("Cancel", ClosePanel, "link"));
            P(buttons);
            P(error);
        }

        async Task PostMessage(string title, string message, string look, Label error, bool friendsOnly = false)
        {
            error.text = "";
            if (string.IsNullOrWhiteSpace(title))
            {
                error.text = "Give it a title.";
                return;
            }
            if (!Location.HasFix)
            {
                error.text = "Finding your location…";
                return;
            }
            var payload = new JObject
            {
                ["type"] = "message", ["title"] = title.Trim(), ["description"] = message?.Trim() ?? "",
                ["objectId"] = look, ["assetId"] = null,
                ["placement"] = new JObject { ["lat"] = Location.Lat, ["lng"] = Location.Lng, ["height"] = 0, ["size"] = 2, ["turn"] = Mathf.Round(Location.Heading) % 360 },
                ["timeZone"] = TimeZoneId(), ["timing"] = new JObject { ["kind"] = "always" },
                ["audience"] = friendsOnly ? "friends" : "everyone",
            };
            try
            {
                await Supabase.Rpc("save_drop", new JObject { ["payload"] = payload });
                ShowToast(friendsOnly ? "Dropped. Your friends can find it now." : "Dropped. People nearby can find it now.");
                ClosePanel();
                lastFetch = -999f;
            }
            catch (HololocoError e) when (e.Code == "profile_incomplete")
            {
                ShowProfileForm(() => _ = PostMessage(title, message, look, error, friendsOnly));
            }
            catch (Exception e)
            {
                error.text = e is HololocoError h && h.Code.StartsWith("limit_")
                    ? "You've reached your plan's limit for drops. Delete one on hololoco.com, or try tomorrow."
                    : Words.For(e);
            }
        }

        static string TimeZoneId()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var zone = new AndroidJavaClass("java.util.TimeZone");
            using var current = zone.CallStatic<AndroidJavaObject>("getDefault");
            return current.Call<string>("getID");
#else
            return TimeZoneInfo.Local.Id;
#endif
        }

        // ---------------------------------------------------------------- me

        void RenderMe()
        {
            var profile = Div("profile");
            var avatar = Text(Initial(), "avatar avatar-big");
            profile.Add(avatar);
            var who = Div("grow ml-12");
            var handle = (string)player?["handle"];
            who.Add(Text(!string.IsNullOrEmpty(handle) ? "@" + handle : Supabase.SignedIn ? "You" : "Not signed in", "display"));
            if (player != null && Features.Levels) who.Add(Text($"Level {(int?)player["level"] ?? 1} · {(int?)player["xp"] ?? 0} XP", "muted mt-2"));
            profile.Add(who);
            P(profile);

            if (!Supabase.SignedIn && Features.Lyte)
            {
                var box = Div("card");
                box.Add(Text("Sign in to redeem your deals at the counter and share them with friends.", "muted"));
                var buttons = Div("stack");
                buttons.Add(Action("Sign in", () => LyteSignIn(null), "primary"));
                box.Add(buttons);
                P(box);
            }
            else if (!Supabase.SignedIn) SignInPrompt("Sign in to capture drops, keep them, and redeem offers.");
            else if (player != null && Features.Levels)
            {
                var xp = (int?)player["xp"] ?? 0;
                var to = (int?)player["nextLevelXp"] ?? 100;
                var stats = Div("stats on-page");
                Stat(stats, $"{Mathf.Max(to - xp, 0)}", $"XP to level {((int?)player["level"] ?? 1) + 1}");
                Stat(stats, $"{(int?)player["points"] ?? 0}", "points");
                Stat(stats, $"{(int?)player["captures"] ?? 0}", "collected");
                P(stats);
                var bar = Div("progress mt-12");
                var fill = Div("progress-fill");
                fill.style.width = Length.Percent(LevelProgress() * 100f);
                bar.Add(fill);
                P(bar);
            }

            if (Supabase.SignedIn && Features.Friends)
            {
                var waiting = socialRequests + socialUnread;
                var friendsRow = Div("list-row mt-16");
                var friendWords = Div("grow");
                friendWords.Add(Text("Friends", "strong"));
                friendWords.Add(Text(socialRequests > 0 ? $"{socialRequests} asking to be friends"
                    : socialUnread > 0 ? $"{socialUnread} new {(socialUnread == 1 ? "note" : "notes")}"
                    : "Notes, gifts, and drops only your friends see", "muted small mt-2"));
                friendsRow.Add(friendWords);
                if (waiting > 0) friendsRow.Add(Text(waiting.ToString(), "count-badge"));
                friendsRow.Add(new Icon("chevron", 20));
                friendsRow.AddManipulator(new Clickable(() => OpenPanel("friends")));
                P(friendsRow);
            }

            // The look: one card per skin.
            if (Features.Looks) RenderLooks();

            P(Text("Settings", "strong section-title"));
            P(Toggle(Features.Lyte ? "Tell me when I'm near a deal" : "Tell me when I'm near a drop", "hl.alerts", null));
            if (Features.ClosedAlerts)
            {
                P(Toggle("Alerts when the app is closed", "hl.closedAlerts", on =>
                {
                    Alerts.Turn(on);
                    RenderPanel();
                }, false));
                P(Text(ClosedAlertsNote(), "muted small mt-4"));
            }
            RenderMapSettings();
            RenderMeRest();
        }

        void RenderLooks()
        {
            P(Text("Look", "strong section-title"));
            var looks = Div("looks-row");
            foreach (var skin in Skin.All)
            {
                var choice = Div("look");
                choice.EnableInClassList("selected", skin == Skin.Current);
                choice.Add(Text(skin.Name, "strong small"));
                var swatches = Div("swatches");
                foreach (var colour in new[] { skin.Page, skin.Accent, skin.Rare })
                {
                    var swatch = Div("swatch");
                    swatch.style.backgroundColor = colour;
                    swatches.Add(swatch);
                }
                choice.Add(swatches);
                var chosen = skin;
                choice.AddManipulator(new Clickable(() => { if (Skin.Current != chosen) Skin.Set(chosen); }));
                looks.Add(choice);
            }
            P(looks);
            P(Text(Skin.Current.Blurb, "muted small mt-8"));
        }

        void RenderMapSettings()
        {
            P(Toggle("3D buildings on the map", "hl.buildings", on => Map.SetBuildings(on)));
            // Fewer words on the map, for less clutter: the names Mapbox prints on it.
            P(Toggle("Business names on the map", "hl.businessNames", on => Map.SetNames(on, Map.ShowStreetNames)));
            P(Toggle("Street names on the map", "hl.streetNames", on => Map.SetNames(Map.ShowBusinessNames, on)));
            P(Toggle("Nearby cards along the bottom of the map", "hl.strip", on =>
            {
                showStrip = on;
                UpdateChrome();
            }));
        }

        void RenderMeRest()
        {
            if (Supabase.SignedIn && tester)
            {
                // Testers only (an account the database owner marks). Off, the account plays
                // like everyone; on, the server takes its mock location and its jumps.
                P(Text("Testing", "strong section-title"));
                static string TestNote(bool on) => on
                    ? "On: this account can use a mock location and jump from place to place. Turn it off to play exactly as players do."
                    : "Off: this account plays like everyone else. A mock location is refused, and captures are speed-checked.";
                var test = new UnityEngine.UIElements.Toggle("Test mode") { value = testMode };
                test.AddToClassList("switch");
                test.RegisterValueChangedCallback(async e =>
                {
                    try
                    {
                        if (await Supabase.Rpc("set_test_mode", new JObject { ["enabled"] = e.newValue }) is JObject p) SetPlayer(p);
                        ShowToast(e.newValue ? "Test mode is on." : "Test mode is off. You play like everyone else.");
                    }
                    catch (Exception ex)
                    {
                        test.SetValueWithoutNotify(!e.newValue);
                        ShowToast(Words.For(ex));
                    }
                });
                P(test);
                P(Text(TestNote(testMode), "muted small mt-4"));
                P(Text(Location.Mocked ? "Your phone is using a mock location right now." : "Your phone's location is real right now.",
                    "muted small mt-4"));
            }

            if (Supabase.SignedIn && player != null)
            {
                P(Text(Features.Lyte ? "Your name" : "Trading name", "strong section-title"));
                var name = new TextField(Features.Lyte ? "Friends see it when you share a deal" : "People trade with you and add you as a friend by this name")
                    { value = (string)player["handle"] ?? "" };
                P(name);
                var save = Div("stack");
                save.Add(Action("Save name", async () =>
                {
                    try
                    {
                        if (await Supabase.Rpc("set_handle", new JObject { ["handle"] = name.value }) is JObject p) SetPlayer(p);
                        ShowToast("Saved.");
                    }
                    catch (Exception e) { ShowToast(Words.For(e)); }
                }, "secondary"));
                P(save);
                P(Text($"Signed in as {Supabase.Email}", "muted small mt-24"));
                var signOut = Div("stack");
                signOut.Add(Action("Sign out", () =>
                {
                    Supabase.SignOut();
                    player = null;
                    tester = testMode = false;
                    bag = new JArray();
                    saved = new JArray();
                    savedLoaded = false;
                    kept.Clear();
                    myQuests = new JArray();
                    levelText.text = "Level 1";
                    levelFill.style.width = 0;
                    avatarLetter.text = "?";
                    RenderPanel();
                }, "link"));
                signOut.Add(Action("Delete account", ConfirmDeleteAccount, "danger"));
                P(signOut);
            }
            var legal = Div("stack");
            // Lyte: the business side lives on the website.
            if (Features.Lyte) legal.Add(Action("Own a business? Put your deals on Hololoco", () => Application.OpenURL(Config.SiteUrl + "/business"), "link"));
            legal.Add(Action("Privacy and terms", () => Application.OpenURL(Config.SiteUrl + "/legal"), "link"));
            P(legal);
        }

        VisualElement Toggle(string label, string key, Action<bool> changed, bool byDefault = true)
        {
            var toggle = new UnityEngine.UIElements.Toggle(label) { value = PlayerPrefs.GetInt(key, byDefault ? 1 : 0) == 1 };
            toggle.AddToClassList("switch");
            toggle.RegisterValueChangedCallback(e =>
            {
                PlayerPrefs.SetInt(key, e.newValue ? 1 : 0);
                PlayerPrefs.Save();
                changed?.Invoke(e.newValue);
            });
            return toggle;
        }

        // ================================================================ privacy

        /// <summary>Goes up when what's kept changes; everyone is asked to agree again. Keep in step with the website's Legal.tsx.</summary>
        const int PrivacyVersion = 1;

        /// <summary>What Hololoco keeps, in short, before anything else. Agreeing is needed to play.</summary>
        void ShowPrivacy(Action then)
        {
            var box = Overlay("at-top");
            var overlay = box.parent;
            box.Add(Text("Your privacy", "display"));
            box.Add(Text("Hololoco keeps only what the game needs.", "muted mt-8"));
            foreach (var line in new[]
                     {
                         "Your email to sign in, the name you choose, and what you collect and redeem.",
                         "Where you are when you collect or redeem something, to check you're really there. Not a history of where you've been.",
                         "Businesses see your trading name when you redeem their coupon, and who brought you. Never your email or location.",
                         "Never sold, no ads, no tracking across other apps. Delete your account any time in Me.",
                     })
                box.Add(Text("•  " + line, "mt-8"));
            var buttons = Div("stack mt-16");
            buttons.Add(Action("Agree and continue", () =>
            {
                PlayerPrefs.SetInt("hl.privacy", PrivacyVersion);
                PlayerPrefs.Save();
                overlay.RemoveFromHierarchy();
                _ = SendPrivacy();
                then?.Invoke();
            }, "primary"));
            buttons.Add(Action("Read the full privacy notice", () => Application.OpenURL(Config.SiteUrl + "/legal"), "link"));
            // Lyte only asks on the way to signing in, and the map works without that.
            if (Features.Lyte) buttons.Add(Action("Not now", () => overlay.RemoveFromHierarchy(), "link"));
            box.Add(buttons);
        }

        /// <summary>Records the agreement on the account too, once it's signed in.</summary>
        async Task SendPrivacy()
        {
            var agreed = PlayerPrefs.GetInt("hl.privacy", 0);
            if (!Supabase.SignedIn || agreed < PrivacyVersion || PlayerPrefs.GetString("hl.privacySent", "") == $"{Supabase.UserId}:{agreed}") return;
            try
            {
                await Supabase.Rpc("accept_privacy", new JObject { ["version"] = agreed });
                PlayerPrefs.SetString("hl.privacySent", $"{Supabase.UserId}:{agreed}");
                PlayerPrefs.Save();
            }
            catch (Exception)
            {
                // Tried again next start.
            }
        }

        string ClosedAlertsNote()
        {
            if (!Alerts.On)
                return "For coupons you hold and new deals nearby. Your phone checks where you are; Hololoco doesn't keep it.";
            return Alerts.Allowed() == false
                ? "Allow notifications, and location \"All the time\", in your phone's settings for these to work."
                : "On. Quiet from 9 pm to 9 am.";
        }

        void ConfirmDeleteAccount()
        {
            Confirm("Delete your account and everything in it? Your coupons, items, friends and history go too. This can't be undone.", async () =>
            {
                try
                {
                    await Supabase.Rpc("delete_my_account");
                    Supabase.SignOut();
                    player = null;
                    tester = testMode = false;
                    bag = new JArray();
                    saved = new JArray();
                    savedLoaded = false;
                    kept.Clear();
                    myQuests = new JArray();
                    levelText.text = "Level 1";
                    levelFill.style.width = 0;
                    avatarLetter.text = "?";
                    RenderPanel();
                    ShowToast("Your account is deleted.");
                }
                catch (Exception e)
                {
                    ShowToast(Words.For(e));
                }
            });
        }

        // ================================================================ redeeming at the counter

        /// <summary>How near a counter card the Scan button turns on (the server allows 150 m plus the fix's accuracy).</summary>
        const float CounterReach = 150f;

        /// <summary>"Visit 2 of 4 at Café X · Good until Jan 4", and what a pass-on is for.</summary>
        static System.Collections.Generic.IEnumerable<string> LadderLines(JToken item)
        {
            var business = (string)item["drop"].At("owner").At("name") ?? "the business";
            if ((string)item["passOn"] == "give")
                yield return $"For a friend who's never been to {business}. Give it to them: it's their first visit's coupon.";
            else if ((string)item["passOn"] == "use")
                yield return $"A friend gave you this for your first visit to {business}.";
            else if (item["ladder"] is JObject ladder)
            {
                int step = (int?)ladder["step"] ?? 2, of = (int?)ladder["of"] ?? 4;
                yield return step < of
                    ? $"Visit {step} of {of} at {business}: each one you use brings the next."
                    : (bool?)ladder["repeats"] == true
                        ? $"Visit {step} of {of} at {business}: you're a regular, so using it brings another."
                        : $"Visit {step} of {of} at {business}: the last one on the ladder.";
            }
            // An epic coupon that came back after being used: which use this is, and until when.
            if (item["drop"].At("renew") is JObject renew)
            {
                var use = (int?)renew["use"] ?? 2;
                var of = (int?)renew["of"];
                var until = Missing(renew["until"]) ? (DateTime?)null : ((DateTime)renew["until"]).ToLocalTime();
                yield return (of is int total ? $"Use {use} of {total} at {business}" : $"Use {use} at {business}")
                    + (until is DateTime end ? $", until {end.ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture)}" : "")
                    + ". Each time you use it, it comes back for your next visit.";
            }
            if (!Missing(item["validUntil"]))
                yield return $"Good until {((DateTime)item["validUntil"]).ToLocalTime().ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture)}";
        }

        /// <summary>How far the nearest of the coupon's counter cards is, or null when its business has none.</summary>
        float? CounterDistance(JToken item)
        {
            if (item["counters"] is not JArray counters || counters.Count == 0) return null;
            if (!Location.HasFix) return float.MaxValue;
            return counters.Min(c => Geo.Distance(Location.Lat, Location.Lng, (double)c["lat"], (double)c["lng"]));
        }

        /// <summary>
        /// A coupon's redeem buttons. At a business with counter cards: near one, Scan the counter
        /// card (or Redeem here, just after opening its link); further off, how far to go. The
        /// 6-digit code always works too. A pass-on you earned is given, not redeemed.
        /// </summary>
        void RedeemRows(JToken item, Action close, Action<VisualElement> row)
        {
            if ((string)item["passOn"] == "give")
            {
                row(Action("Give to a friend", () => { close(); _ = GiveToFriend(item); }, "primary"));
                return;
            }
            var distance = CounterDistance(item);
            if (distance == null)
            {
                row(Action("Redeem", () => { close(); _ = Redeem(item); }, "primary"));
                return;
            }
            var business = (string)item["drop"].At("owner").At("name") ?? "the business";
            var near = distance.Value <= CounterReach + Mathf.Min(Location.Accuracy, 50f);
            if (near && Arrival.PendingCounter is { } opened)
                row(Action("Redeem here", () => { close(); _ = RedeemAtCounter(item, opened); }, "primary"));
            else if (near)
                row(Action("Scan the counter card", () => { close(); ScanToRedeem(item); }, "primary"));
            else
                row(Action(distance.Value == float.MaxValue ? "Finding your location…" : $"Go to {business} to redeem · {Words.Distance(distance.Value)}",
                    () => ShowToast($"Redeem at {business}: scan the Hololoco card by the counter."), "secondary"));
            row(Action("Use a code instead", () => { close(); _ = Redeem(item); }, "link"));
        }

        void ScanToRedeem(JToken item)
        {
            var business = (string)item["drop"].At("owner").At("name") ?? "the business";
            Scanner.Open(root, $"Scan the card at {business}", code => _ = RedeemAtCounter(item, code));
        }

        async Task RedeemAtCounter(JToken item, string code)
        {
            if (!Location.HasFix)
            {
                ShowToast("Finding your location…");
                return;
            }
            try
            {
                var result = await Supabase.Rpc("redeem_at_counter", new JObject
                {
                    ["item_id"] = (string)item["id"], ["counter_code"] = code, ["lat"] = Location.Lat, ["lng"] = Location.Lng,
                    ["accuracy_m"] = Location.Accuracy, ["mock"] = Location.Mocked,
                });
                Arrival.PendingCounter = null;
                Vibrate();
                ShowRedeemed(result);
                _ = RefreshBag();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        /// <summary>
        /// What staff see on the customer's phone: Redeemed, what it was, the business and card,
        /// and a three-digit check number that their screen shows too. The clock ticks and the
        /// ring pulses, so it can't be a screenshot.
        /// </summary>
        void ShowRedeemed(JToken r)
        {
            var overlay = Div("overlay redeemed-screen");
            var box = Div("redeemed-box");
            var ring = Div("redeemed-ring");
            ring.Add(new Icon("check", 72));
            box.Add(ring);
            box.Add(Text("Redeemed", "redeemed-title"));
            box.Add(Text((string)r["savings"] ?? (string)r["title"], "display center mt-8"));
            box.Add(Text($"at {(string)r["business"]} · {(string)r["counter"]}", "center mt-4"));
            box.Add(Text("Check number", "small center mt-16"));
            box.Add(Text((string)r["check"] ?? "---", "redeemed-check"));
            var clock = Text("", "redeemed-clock");
            box.Add(clock);
            var terms = (string)r["terms"];
            if (!string.IsNullOrEmpty(terms)) box.Add(Text("Terms: " + terms, "small center mt-8"));
            var visit = (int?)r["visit"] ?? 1;
            var referred = (string)r["referredBy"];
            box.Add(Text(visit == 1 ? referred != null ? $"Your first visit, brought by @{referred}." : "Your first visit."
                : $"Visit {visit}.", "strong center mt-16"));
            var keptIn = Features.Bag ? "your bag" : "your Saved list";
            if (r["next"] is JObject next)
                box.Add(Text($"Next time: {(string)next["drop"].At("offer").At("savings") ?? (string)next["title"]}. It's on {keptIn}.", "center mt-4"));
            if (r["renewed"] is JObject)
                box.Add(Text($"It comes back: use it again on your next visit, from tomorrow. It's on {keptIn}.", "center mt-4"));
            // Lyte: where you are on the business's ladder.
            if (r["ladderNow"] is JObject ladder && LadderWords(ladder) is { } ladderLine) box.Add(Text(ladderLine, "small center mt-8"));
            // Pass-ons go to friends, which Lyte leaves out.
            var passOns = Features.Friends ? r["passOns"] as JArray : null;
            if (passOns?.Count > 0)
                box.Add(Text("You got a pass-on coupon for a friend who's never been.", "center mt-4"));
            var buttons = Div("stack mt-16");
            if (passOns?.Count > 0)
                buttons.Add(Action("Give the pass-on to a friend", () =>
                {
                    overlay.RemoveFromHierarchy();
                    _ = GiveToFriend(passOns[0]);
                }, "secondary"));
            buttons.Add(Action("Done", () => overlay.RemoveFromHierarchy(), "primary"));
            box.Add(buttons);
            overlay.Add(box);
            root.Add(overlay);
            toast.BringToFront();
            var start = Time.realtimeSinceStartup;
            overlay.schedule.Execute(() =>
            {
                clock.text = DateTime.Now.ToString("h:mm:ss tt", System.Globalization.CultureInfo.InvariantCulture);
                var s = 1f + 0.06f * Mathf.Sin((Time.realtimeSinceStartup - start) * 4f);
                ring.style.scale = new Scale(new Vector3(s, s, 1f));
            }).Every(50);
        }

        static void Vibrate()
        {
#if UNITY_ANDROID || UNITY_IOS
            Handheld.Vibrate();
#endif
        }

        // ================================================================ a business's offer from the app

        /// <summary>Whether this account may put offers on the map (a plan with offers), once known.</summary>
        bool? canOffer;
        /// <summary>The Drop screen is making an offer, not a message.</summary>
        bool dropOffer;

        async Task LoadCanOffer()
        {
            try
            {
                var p = await Supabase.Rpc("my_plan");
                var id = (string)p?["plan"];
                var staff = (bool?)p?["staff"] ?? false;
                var current = (p?["plans"] as JArray)?.FirstOrDefault(x => (string)x["id"] == id);
                canOffer = staff || ((bool?)current?["offers"] ?? false);
            }
            catch (Exception)
            {
                canOffer = false;
            }
            if (panel == "drop" && canOffer == true) RenderPanel();
        }

        /// <summary>
        /// An offer where the business is standing (a booth, a stall, a pop-up): what people
        /// get, terms, how many, how rare. It's checked before it goes on the map, like one
        /// made on the website.
        /// </summary>
        void RenderOfferForm()
        {
            P(Text("It goes right where you're standing. People find it on the map, collect it and redeem it here.", "muted mt-8"));
            var savings = new TextField("What people get") { maxLength = 80 };
            var title = new TextField("Title") { maxLength = 70 };
            var terms = new TextField("Terms (optional)") { maxLength = 300 };
            var quantity = new TextField("How many") { value = "50", keyboardType = TouchScreenKeyboardType.NumberPad };
            P(savings);
            P(title);
            P(terms);
            P(quantity);
            P(Text("How rare", "strong small mt-16"));
            var rarity = "common";
            var rarities = Div("looks-picker");
            foreach (var (id, name) in new[] { ("common", "Common"), ("uncommon", "Uncommon"), ("rare", "Rare") })
            {
                var chip = new Tap(name, null);
                chip.AddToClassList("look-chip");
                chip.clicked += () =>
                {
                    rarity = id;
                    foreach (var other in rarities.Children()) other.EnableInClassList("selected", other == chip);
                };
                chip.EnableInClassList("selected", id == rarity);
                rarities.Add(chip);
            }
            P(rarities);
            P(Text("Epic and legendary open later.", "muted small mt-4"));
            P(Text("How it looks", "strong small mt-16"));
            var look = "gift";
            var looks = Div("looks-picker");
            foreach (var (id, name) in Looks)
            {
                var chip = new Tap(name, null);
                chip.AddToClassList("look-chip");
                chip.clicked += () =>
                {
                    look = id;
                    foreach (var other in looks.Children()) other.EnableInClassList("selected", other == chip);
                };
                chip.EnableInClassList("selected", id == look);
                looks.Add(chip);
            }
            P(looks);
            var quests = new UnityEngine.UIElements.Toggle("Let it be part of quests") { value = false };
            quests.AddToClassList("switch");
            quests.AddToClassList("mt-16");
            P(quests);
            var error = Text("", "error mt-8");
            var buttons = Div("stack");
            buttons.Add(Action("Put the offer here", () =>
                _ = PostOffer(savings.value, title.value, terms.value, quantity.value, rarity, look, quests.value, error), "primary"));
            buttons.Add(Action("Cancel", ClosePanel, "link"));
            P(buttons);
            P(error);
        }

        async Task PostOffer(string savings, string title, string terms, string quantity, string rarity, string look, bool inQuests, Label error)
        {
            error.text = "";
            if (string.IsNullOrWhiteSpace(savings))
            {
                error.text = "Say what people get.";
                return;
            }
            if (!int.TryParse(quantity, out var count) || count < 1 || count > 100000)
            {
                error.text = "How many: a number from 1 to 100,000.";
                return;
            }
            if (!Location.HasFix)
            {
                error.text = "Finding your location…";
                return;
            }
            var payload = new JObject
            {
                ["type"] = "offer",
                ["title"] = string.IsNullOrWhiteSpace(title) ? savings.Trim() : title.Trim(),
                ["description"] = "",
                ["objectId"] = look, ["assetId"] = null,
                ["placement"] = new JObject { ["lat"] = Location.Lat, ["lng"] = Location.Lng, ["height"] = 0, ["size"] = 2, ["turn"] = Mathf.Round(Location.Heading) % 360 },
                ["timeZone"] = TimeZoneId(), ["timing"] = new JObject { ["kind"] = "always" },
                ["audience"] = "everyone",
                ["offer"] = new JObject
                {
                    ["savings"] = savings.Trim(), ["terms"] = terms?.Trim() ?? "", ["quantity"] = count, ["perPerson"] = 1,
                    ["rarity"] = rarity, ["inQuests"] = inQuests, ["kind"] = "deal", ["category"] = "other", ["tradeable"] = true,
                    ["valueCents"] = null, ["decayPercent"] = 0, ["decayDays"] = 7,
                },
            };
            try
            {
                await Supabase.Rpc("save_drop", new JObject { ["payload"] = payload });
                ShowToast("Sent. It goes on the map once it's checked, usually within minutes.");
                dropOffer = false;
                ClosePanel();
                lastFetch = -999f;
            }
            catch (HololocoError e) when (e.Code == "profile_incomplete")
            {
                ShowProfileForm(() => _ = PostOffer(savings, title, terms, quantity, rarity, look, inQuests, error));
            }
            catch (Exception e)
            {
                error.text = Words.For(e);
            }
        }

        // ================================================================ bag actions

        async Task Redeem(JToken item)
        {
            try
            {
                var answer = await Supabase.Rpc("start_redemption", new JObject { ["item_id"] = (string)item["id"] });
                ShowRedeem(item, answer);
            }
            catch (Exception e) { ShowToast(Words.For(e)); }
        }

        async Task LeaveHere(JToken item, bool forFriends)
        {
            if (!Location.HasFix)
            {
                ShowToast("Finding your location…");
                return;
            }
            try
            {
                await Supabase.Rpc("drop_item", new JObject
                {
                    ["item_id"] = (string)item["id"], ["lat"] = Location.Lat, ["lng"] = Location.Lng, ["mock"] = Location.Mocked,
                    ["for_friends"] = forFriends,
                });
                ShowToast(forFriends
                    ? "Dropped here for your friends. It comes back to you in 7 days if none of them picks it up."
                    : "Dropped here for anyone. It comes back to you in 7 days if nobody picks it up.");
                await RefreshBag();
            }
            catch (Exception e) { ShowToast(Words.For(e)); }
        }

        /// <summary>
        /// Out of the bag and back to where it came from (discard_item): a coupon goes back into
        /// the business's stock, and its pin stays on the map, so it can be picked up again.
        /// Only for what can't be given or dropped; the rest is dropped instead.
        /// </summary>
        async Task PutBack(JToken item)
        {
            try
            {
                await Supabase.Rpc("discard_item", new JObject { ["item_id"] = (string)item["id"] });
                await RefreshBag();
            }
            catch (Exception e) { ShowToast(Words.For(e)); }
        }

        // ================================================================ quests

        /// <summary>Quests players made (yours, and friends' shared ones), Hololoco's own nearby, and the maker's state.</summary>
        JArray playerQuests = new();
        JArray questsAround = new();
        bool questsLoaded;
        List<DropInfo> questOptions;
        readonly List<DropInfo> questDraft = new();
        string questTitle = "My night out";
        bool questShared;

        async Task RefreshQuests()
        {
            if (!Supabase.SignedIn || !Location.HasFix)
            {
                questsLoaded = true;
                if (panel == "quests") RenderPanel();
                return;
            }
            try
            {
                var here = new JObject { ["lat"] = Location.Lat, ["lng"] = Location.Lng };
                playerQuests = await Supabase.Rpc("my_player_quests", here) as JArray ?? new JArray();
                myQuests = await Supabase.Rpc("my_quests") as JArray ?? new JArray();
                questsAround = await Supabase.Rpc("public_quests_in_bounds", new JObject
                {
                    ["west"] = Location.Lng - 0.1, ["south"] = Location.Lat - 0.08, ["east"] = Location.Lng + 0.1, ["north"] = Location.Lat + 0.08,
                }) as JArray ?? new JArray();
                questsLoaded = true;
                if (panel == "quests") RenderPanel();
            }
            catch (Exception e)
            {
                questsLoaded = true;
                if (panel == "quests") ShowToast(Words.For(e));
            }
        }

        void RenderQuests()
        {
            P(Text("Quests", "h1"));
            if (!Supabase.SignedIn)
            {
                SignInPrompt("Sign in to play quests and make your own.");
                return;
            }
            P(Text("Collect a coupon at each stop, in order. The last one's the prize.", "muted mt-8"));
            var make = Div("stack");
            make.Add(Action("Make a quest", OpenMakeQuest, "primary"));
            P(make);
            if (!questsLoaded)
            {
                P(Text(Location.HasFix ? "Loading quests…" : "Finding your location…", "muted mt-16"));
                return;
            }

            bool Left(JToken q) => (bool?)q["left"] == true;
            bool On(JToken q) => ((int?)q["reached"] ?? 0) > 0 && (bool?)q["finished"] != true && !Left(q);
            var on = playerQuests.Where(On).ToList();
            var hololocoOn = myQuests.Where(q => Missing(q.At("progress").At("completedAt")) && !Left(q)).ToList();
            if (on.Count > 0 || hololocoOn.Count > 0)
            {
                P(Text("You're on", "strong section-title"));
                foreach (var q in on) P(PlayerQuestCard(q));
                foreach (var q in hololocoOn) P(HololocoQuestRow(q, true));
            }

            var yours = playerQuests.Where(q => (bool?)q["mine"] == true && !On(q) && !Left(q) && (bool?)q["finished"] != true).ToList();
            if (yours.Count > 0)
            {
                P(Text("Your quests", "strong section-title"));
                foreach (var q in yours) P(PlayerQuestCard(q));
            }
            var shared = playerQuests.Where(q => (bool?)q["mine"] != true && !On(q) && !Left(q) && (bool?)q["finished"] != true).ToList();
            if (shared.Count > 0)
            {
                P(Text("Shared by friends", "strong section-title"));
                foreach (var q in shared) P(PlayerQuestCard(q));
            }

            var started = new HashSet<string>(myQuests.Select(q => (string)q["id"]));
            var around = questsAround.Where(q => !started.Contains((string)q["id"])).ToList();
            P(Text("Hololoco quests near you", "strong section-title"));
            if (around.Count == 0) P(Text("None near here yet. Businesses that open their coupons to quests make them.", "muted mt-8"));
            foreach (var q in around) P(HololocoQuestRow(q, false));

            // Left: off the list above, and back with a tap. What was collected still counts.
            var left = playerQuests.Where(q => Left(q) && (bool?)q["finished"] != true).ToList();
            var hololocoLeft = myQuests.Where(q => Missing(q.At("progress").At("completedAt")) && Left(q)).ToList();
            if (left.Count > 0 || hololocoLeft.Count > 0)
            {
                P(Text("You left", "strong section-title"));
                foreach (var q in left)
                {
                    var id = (string)q["id"];
                    P(QuestLine((string)q["title"], $"{(int?)q["reached"] ?? 0} of {(int?)q["count"] ?? 0} done · tap to pick it back up",
                        () => _ = LeaveQuest("player_quest", id, false)));
                }
                foreach (var q in hololocoLeft)
                {
                    var id = (string)q["id"];
                    P(QuestLine((string)q["name"], $"{(int?)q.At("progress").At("stage") ?? 0} of {(q["stages"] as JArray)?.Count ?? 0} done · tap to pick it back up",
                        () => _ = LeaveQuest("quest", id, false)));
                }
            }

            var done = playerQuests.Where(q => (bool?)q["finished"] == true).ToList();
            var hololocoDone = myQuests.Where(q => !Missing(q.At("progress").At("completedAt"))).ToList();
            if (done.Count > 0 || hololocoDone.Count > 0)
            {
                P(Text("Finished", "strong section-title"));
                foreach (var q in done) P(QuestLine((string)q["title"], $"{(int?)q["count"] ?? 0} stops · done", null));
                foreach (var q in hololocoDone) P(QuestLine((string)q["name"], $"{(q["stages"] as JArray)?.Count ?? 0} stops · done", null));
            }
        }

        static VisualElement QuestLine(string name, string detail, Action tapped)
        {
            var row = Div("list-row");
            var words = Div("grow");
            words.Add(Text(name, "strong"));
            words.Add(Text(detail, "muted small mt-2"));
            row.Add(words);
            if (tapped != null)
            {
                row.Add(new Icon("chevron", 20));
                row.AddManipulator(new Clickable(tapped));
            }
            return row;
        }

        /// <summary>One of Hololoco's own quests: its stops, and the way to the next one.</summary>
        VisualElement HololocoQuestRow(JToken q, bool playing)
        {
            var stages = q["stages"] as JArray ?? new JArray();
            var done = (int?)q.At("progress").At("stage") ?? 0;
            var next = done < stages.Count ? stages[done].At("drop") : null;
            var first = stages.FirstOrDefault()?.At("drop");
            var away = !Missing(first) && Location.HasFix ? $" · starts {Words.Distance(DistanceTo(DropInfo.From(first)))} away" : "";
            var line = QuestLine((string)q["name"],
                playing ? $"Stop {Mathf.Min(done + 1, stages.Count)} of {stages.Count} · tap for the way there" : $"{stages.Count} stops{away}",
                () => ShowQuestStop(playing ? next : first));
            if (!playing) return line;
            // Leaving sits under the row, apart from its tap.
            var box = Div();
            box.Add(line);
            var id = (string)q["id"];
            var name = (string)q["name"];
            box.Add(Action("Leave this quest", () => Confirm($"Leave {name}? What you've collected still counts if you come back.",
                () => _ = LeaveQuest("quest", id, true)), "link"));
            return box;
        }

        /// <summary>A quest a player made: its stops (done or not), the next one, and for its maker, sharing.</summary>
        VisualElement PlayerQuestCard(JToken q)
        {
            var stops = q["stops"] as JArray ?? new JArray();
            var reached = (int?)q["reached"] ?? 0;
            var count = (int?)q["count"] ?? stops.Count;
            var mine = (bool?)q["mine"] == true;
            var next = q["next"];
            var box = Div("card");
            box.Add(Text((string)q["title"], "display"));
            var prize = stops.LastOrDefault();
            box.Add(Text((mine ? (bool?)q["shared"] == true ? "Yours · shared with friends" : "Yours" : $"From {NameOf(q["owner"])}")
                         + $" · {count} stops · the prize: {(string)prize?["savings"] ?? "a rare coupon"} at {(string)prize?["business"] ?? "the last stop"}",
                "muted small mt-4"));

            var steps = Div("mt-12");
            for (var i = 0; i < stops.Count; i++)
            {
                var stop = stops[i];
                var last = i == stops.Count - 1;
                var row = Div("step");
                var rail = Div("step-rail");
                var node = Div("step-node");
                if (i < reached)
                {
                    node.AddToClassList("done");
                    node.Add(new Icon("check", 16));
                }
                else if (last)
                {
                    node.AddToClassList("prize");
                    node.Add(new Icon("star", 14));
                }
                if (i == reached) node.AddToClassList("current");
                rail.Add(node);
                if (!last)
                {
                    var line = Div("step-line");
                    if (i < reached) line.AddToClassList("done");
                    rail.Add(line);
                }
                row.Add(rail);
                var words = Div("step-text");
                words.Add(Text((string)stop["business"] ?? "A business", i == reached ? "strong" : "muted"));
                words.Add(Text((string)stop["savings"] ?? (string)stop["title"], "small muted mt-2"));
                if (i >= reached && (bool?)stop["yours"] == true) words.Add(Text("Yours: pick it up there to count it", "small muted mt-2"));
                if (i == reached && !Missing(next) && Location.HasFix)
                    words.Add(Text($"Next stop · {Walk(DistanceTo(DropInfo.From(next)))}", "small accent mt-2"));
                row.Add(words);
                steps.Add(row);
            }
            box.Add(steps);

            var buttons = Div("stack");
            if (!Missing(next)) buttons.Add(Action(reached == 0 ? "Start: show me the way" : "Show me the way", () => ShowQuestStop(next), "primary"));
            else if (reached < count) buttons.Add(Text("The next stop isn't open right now.", "muted small center mt-8"));
            buttons.Add(Action("Show the whole quest", () => _ = ShowTourRoute(q), "secondary"));
            if (reached > 0 && (bool?)q["finished"] != true)
            {
                var questId = (string)q["id"];
                var questName = (string)q["title"];
                buttons.Add(Action("Leave this quest", () => Confirm($"Leave {questName}? What you've collected still counts if you come back.",
                    () => _ = LeaveQuest("player_quest", questId, true)), "link"));
            }
            if (mine)
            {
                var id = (string)q["id"];
                var isShared = (bool?)q["shared"] == true;
                var row = Div("buttons tight");
                row.Add(Action(isShared ? "Stop sharing" : "Share with friends", () => _ = ShareQuest(id, !isShared), "secondary"));
                row.Add(Action("Delete", () => Confirm($"Delete {(string)q["title"]}?", () => _ = DeleteQuest(id)), "secondary"));
                buttons.Add(row);
            }
            box.Add(buttons);
            return box;
        }

        async Task ShareQuest(string id, bool shared)
        {
            try
            {
                await Supabase.Rpc("share_player_quest", new JObject { ["quest_id"] = id, ["shared"] = shared });
                ShowToast(shared ? "Shared with your friends." : "Not shared anymore.");
                await RefreshQuests();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        /// <summary>Leaves a quest, hunt or set you're on (kind quest, player_quest or trail), or comes back to it.</summary>
        async Task LeaveQuest(string kind, string id, bool leave)
        {
            try
            {
                await Supabase.Rpc("leave_quest", new JObject { ["kind"] = kind, ["quest_id"] = id, ["leave"] = leave });
                if (leave)
                {
                    EndDirections();
                    nextStop = null;
                }
                lastFetch = -999f;
                ShowToast(leave ? "Left. What you collected still counts if you come back." : "You're back on it.");
                if (kind == "trail") await RefreshTrails();
                else await RefreshQuests();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        async Task DeleteQuest(string id)
        {
            try
            {
                await Supabase.Rpc("delete_player_quest", new JObject { ["quest_id"] = id });
                await RefreshQuests();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        void OpenMakeQuest()
        {
            questDraft.Clear();
            questOptions = null;
            OpenPanel("makequest");
            _ = LoadQuestOptions();
        }

        async Task LoadQuestOptions()
        {
            if (!Location.HasFix)
            {
                questOptions = new List<DropInfo>();
                if (panel == "makequest") RenderPanel();
                return;
            }
            try
            {
                var options = await Supabase.Rpc("quest_options", new JObject { ["lat"] = Location.Lat, ["lng"] = Location.Lng }) as JArray ?? new JArray();
                questOptions = options.Select(DropInfo.From).ToList();
            }
            catch (Exception e)
            {
                questOptions = new List<DropInfo>();
                ShowToast(Words.For(e));
            }
            if (panel == "makequest") RenderPanel();
        }

        /// <summary>The quest maker: a name, the stops in order (picked from coupons opted into quests), sharing, save.</summary>
        void RenderMakeQuest()
        {
            P(Action("‹ Quests", () => OpenPanel("quests"), "link back-link"));
            P(Text("Make a quest", "h1"));
            P(Text("Pick 3 to 6 coupons from different businesses, in the order you'll go. End with a rare one: that's the prize.", "muted mt-8"));

            var title = new TextField("Name") { maxLength = 60, value = questTitle };
            title.RegisterValueChangedCallback(e => questTitle = e.newValue);
            P(title);
            var share = new UnityEngine.UIElements.Toggle("Share with my friends") { value = questShared };
            share.AddToClassList("switch");
            share.AddToClassList("mt-12");
            share.RegisterValueChangedCallback(e => questShared = e.newValue);
            P(share);

            P(Text(questDraft.Count == 0 ? "Your stops" : $"Your stops · {questDraft.Count}", "strong section-title"));
            if (questDraft.Count == 0) P(Text("Tap coupons below to add them, in order.", "muted mt-8"));
            for (var i = 0; i < questDraft.Count; i++)
            {
                var stop = questDraft[i];
                var row = Div("list-row");
                row.Add(Text($"{i + 1}", "count-badge"));
                var words = Div("grow");
                words.Add(Text(stop.OwnerName, "strong"));
                words.Add(Text($"{stop.Savings ?? stop.Title} · {Words.Rarity(stop.Rarity)}", "muted small mt-2"));
                row.Add(words);
                row.Add(Action("Remove", () =>
                {
                    questDraft.Remove(stop);
                    RenderPanel();
                }, "small-action link"));
                P(row);
            }
            var lastRare = questDraft.Count > 0 && questDraft[questDraft.Count - 1].Rarity == "rare";
            var ready = questDraft.Count >= 3 && questDraft.Count <= 6 && lastRare;
            var hint = questDraft.Count < 3 ? $"Add {3 - questDraft.Count} more {(3 - questDraft.Count == 1 ? "stop" : "stops")}."
                : !lastRare ? "End with a rare coupon: add one, or remove stops until a rare one is last." : "Ready.";
            P(Text(hint, ready ? "small accent mt-8" : "muted small mt-8"));
            var save = Div("stack");
            var saveButton = Action("Save quest", () => _ = SaveQuest(), "primary");
            saveButton.SetEnabled(ready);
            save.Add(saveButton);
            P(save);

            P(Text("Coupons open for quests near you", "strong section-title"));
            if (questOptions == null)
            {
                P(Text("Loading…", "muted mt-8"));
                return;
            }
            if (questOptions.Count == 0)
            {
                P(Text("No businesses near here have opened coupons to quests yet.", "muted mt-8"));
                return;
            }
            var usedBusinesses = new HashSet<string>(questDraft.Select(d => d.OwnerName));
            foreach (var option in questOptions)
            {
                if (questDraft.Any(d => d.Id == option.Id)) continue;
                var taken = usedBusinesses.Contains(option.OwnerName);
                var row = Div("list-row");
                row.Add(Thumb(option.Type, option.Rarity, option.ObjectId));
                var words = Div("grow ml-12");
                words.Add(Text(option.OwnerName, "strong"));
                words.Add(Text($"{option.Savings ?? option.Title} · {Words.Rarity(option.Rarity)}", "muted small mt-2"));
                if (Location.HasFix) words.Add(Text(Words.Distance(DistanceTo(option)) + " away", "muted small mt-2"));
                row.Add(words);
                if (taken)
                {
                    row.Add(Text("Business in already", "muted small"));
                    row.style.opacity = 0.5f;
                }
                else
                {
                    row.Add(new Icon("plus", 20));
                    var chosen = option;
                    row.AddManipulator(new Clickable(() =>
                    {
                        if (questDraft.Count >= 6)
                        {
                            ShowToast("A quest has up to 6 stops.");
                            return;
                        }
                        questDraft.Add(chosen);
                        RenderPanel();
                    }));
                }
                P(row);
            }
        }

        async Task SaveQuest()
        {
            try
            {
                var payload = new JObject
                {
                    ["title"] = string.IsNullOrWhiteSpace(questTitle) ? "My night out" : questTitle.Trim(),
                    ["shared"] = questShared,
                    ["stops"] = new JArray(questDraft.Select(d => d.Id)),
                };
                var saved = await Supabase.Rpc("save_player_quest", new JObject { ["payload"] = payload });
                ShowToast(questShared ? "Saved and shared with your friends." : "Saved. Collect the first stop to start.");
                questDraft.Clear();
                questTitle = "My night out";
                OpenPanel("quests");
                if (saved is JObject q) _ = ShowTourRoute(q);
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        /// <summary>After capturing a coupon: if it moves a quest of yours (or a friend's) on, say so and show the way on.</summary>
        async Task AfterPlayerQuestStop(DropInfo drop)
        {
            if (!Location.HasFix || !Supabase.SignedIn) return;
            try
            {
                var before = new HashSet<string>(playerQuests.Where(q => (bool?)q["finished"] == true).Select(q => (string)q["id"]));
                playerQuests = await Supabase.Rpc("my_player_quests", new JObject { ["lat"] = Location.Lat, ["lng"] = Location.Lng }) as JArray ?? new JArray();
                foreach (var q in playerQuests)
                {
                    var stops = q["stops"] as JArray ?? new JArray();
                    if (!stops.Any(s => (string)s["dropId"] == drop.Id)) continue;
                    if ((bool?)q["finished"] == true)
                    {
                        if (!before.Contains((string)q["id"])) ShowToast($"Quest finished: {(string)q["title"]} · +150 XP");
                        continue;
                    }
                    if (Missing(q["next"])) continue;
                    var next = DropInfo.From(q["next"]);
                    ShowToast($"{(string)q["title"]}: stop {(int?)q["reached"] ?? 0} of {(int?)q["count"] ?? 0} done");
                    if (mode == Mode.Map) ShowTrailStop(next);
                    else nextStop = next;
                    return;
                }
            }
            catch (Exception)
            {
                // The quest is in the Quests tab either way.
            }
        }

        // ================================================================ events

        /// <summary>Current events around (app_found_nearby, wide), the player's list, and what each is on it as.</summary>
        List<DropInfo> allEvents = new();
        List<DropInfo> listedEvents = new();
        readonly Dictionary<string, string> eventMarks = new();
        string eventsTab = "all";
        bool eventsLoaded;

        async Task RefreshEvents()
        {
            try
            {
                if (Location.HasFix)
                {
                    var around = await Supabase.Rpc("app_found_nearby", new JObject { ["lat"] = Location.Lat, ["lng"] = Location.Lng, ["radius_m"] = 50000 });
                    allEvents = (around as JArray ?? new JArray()).Select(DropInfo.From).ToList();
                }
                await RefreshEventList();
                eventsLoaded = true;
                if (panel == "events") RenderPanel();
            }
            catch (Exception e)
            {
                if (panel == "events") ShowToast(Words.For(e));
            }
        }

        async Task RefreshEventList()
        {
            if (!Supabase.SignedIn) return;
            var list = await Supabase.Rpc("my_event_list") as JArray ?? new JArray();
            listedEvents = list.Select(DropInfo.From).ToList();
            eventMarks.Clear();
            foreach (var x in list) eventMarks[(string)x["id"]] = (string)x["mark"];
        }

        string MarkOf(DropInfo d) => eventMarks.TryGetValue(d.Id, out var m) ? m : null;

        /// <summary>Adds an event to the list as added or interested, or takes it off (null).</summary>
        async Task MarkEvent(DropInfo d, string status)
        {
            if (!Supabase.SignedIn)
            {
                ShowSignIn();
                return;
            }
            try
            {
                await Supabase.Rpc("mark_event", new JObject { ["drop_id"] = d.Id, ["status"] = status });
                if (status == null) eventMarks.Remove(d.Id);
                else eventMarks[d.Id] = status;
                ShowToast(status == "added" ? "Added to your events." : status == "interested" ? "Marked as interested." : "Taken off your events.");
                _ = RefreshEventList();
                if (selectedDrop == d && card.style.display == DisplayStyle.Flex) RenderCardDistance(true);
                if (panel == "events") RenderPanel();
                var redraw = EventSheetRefresh;
                if (redraw != null && root.Q(className: "event-sheet") != null) redraw();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        /// <summary>Add to my events and Interested: the one it's on is lit, and tapping it again takes it off.</summary>
        void EventButtons(VisualElement into, DropInfo d)
        {
            var mark = MarkOf(d);
            var row = Div("buttons tight");
            row.Add(Action(mark == "added" ? "Added" : "Add to my events",
                () => _ = MarkEvent(d, mark == "added" ? null : "added"), mark == "added" ? "primary" : "secondary"));
            row.Add(Action("Interested",
                () => _ = MarkEvent(d, mark == "interested" ? null : "interested"), mark == "interested" ? "primary" : "secondary"));
            into.Add(row);
            if (mark != null) into.Add(Text("On your Events list. Tap it again to take it off.", "muted small center mt-8"));
        }

        /// <summary>Events: what's on around you, by day, and your own list (added, then interested).</summary>
        void RenderEvents()
        {
            P(Text("Events", "h1"));
            var tabs = new ScrollView(ScrollViewMode.Horizontal)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                verticalScrollerVisibility = ScrollerVisibility.Hidden,
            };
            tabs.AddToClassList("bag-tabs");
            var added = listedEvents.Count(e => MarkOf(e) == "added");
            var interested = listedEvents.Count(e => MarkOf(e) == "interested");
            foreach (var (id, label) in new[] { ("all", "What's on"), ("added", added > 0 ? $"Added {added}" : "Added"), ("interested", interested > 0 ? $"Interested {interested}" : "Interested") })
            {
                var s = new Tap(label, () => { eventsTab = id; RenderPanel(); });
                s.AddToClassList("segment");
                s.EnableInClassList("selected", eventsTab == id);
                tabs.Add(s);
            }
            P(tabs);

            if (!eventsLoaded)
            {
                P(Text(Location.HasFix ? "Loading events…" : "Finding your location…", "muted mt-16"));
                return;
            }
            if (eventsTab == "all")
            {
                var upcoming = allEvents.Where(e => e.Found != null).ToList();
                if (upcoming.Count == 0)
                {
                    P(Text("No events found around you right now. Hololoco adds new ones every morning.", "muted mt-16"));
                    return;
                }
                foreach (var day in upcoming.GroupBy(e => DayOf(e.Found.Start)))
                {
                    P(Text(day.Key, "strong section-title"));
                    foreach (var e in day) P(EventRow(e));
                }
                return;
            }

            if (!Supabase.SignedIn)
            {
                SignInPrompt("Sign in to keep a list of events.");
                return;
            }
            var mine = listedEvents.Where(e => MarkOf(e) == eventsTab).ToList();
            if (mine.Count == 0)
            {
                P(Text(eventsTab == "added"
                    ? "Nothing added yet. Open an event and tap Add to my events to keep it here."
                    : "Nothing marked yet. Open an event and tap Interested to keep it here.", "muted mt-16"));
                return;
            }
            var soon = mine.Where(e => !Over(e)).ToList();
            var past = mine.Where(Over).ToList();
            foreach (var day in soon.GroupBy(e => DayOf(e.Found?.Start)))
            {
                P(Text(day.Key, "strong section-title"));
                foreach (var e in day) P(EventRow(e));
            }
            if (past.Count > 0)
            {
                P(Text("Past", "strong section-title"));
                foreach (var e in past) P(EventRow(e));
            }
        }

        static bool Over(DropInfo e) => (bool?)e.Json?["over"] == true;

        /// <summary>"Today", "Tomorrow", or "Sat, Dec 6", from an event's local start.</summary>
        static string DayOf(string start)
        {
            if (!DateTime.TryParseExact(start ?? "", new[] { "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd" },
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at))
                return "Coming up";
            if (at.Date <= DateTime.Today) return "Today";
            if (at.Date == DateTime.Today.AddDays(1)) return "Tomorrow";
            return at.ToString("ddd, MMM d", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>One event in a list: what, when, where, how far, and whether it's on your list.</summary>
        VisualElement EventRow(DropInfo e)
        {
            var row = Div("list-row event-row");
            var words = Div("grow");
            if (e.Found != null) words.Add(EventChip(e.Found));
            words.Add(Text(e.Title, "strong mt-4"));
            var when = e.Found != null ? Words.When(e.Found) : "";
            var where = e.Found?.Venue;
            words.Add(Text(string.IsNullOrEmpty(where) ? when : $"{when} · {where}", "muted small mt-2"));
            var mark = MarkOf(e);
            var extra = new List<string>();
            if (Location.HasFix) extra.Add(Words.Distance(DistanceTo(e)) + " away");
            if (e.Found != null && (e.Found.Free || !string.IsNullOrEmpty(e.Found.Price))) extra.Add(e.Found.Free ? "Free" : e.Found.Price);
            if (extra.Count > 0) words.Add(Text(string.Join(" · ", extra), "muted small mt-2"));
            row.Add(words);
            if (mark != null) row.Add(Text(mark == "added" ? "Added" : "Interested", "count-badge event-mark"));
            row.Add(new Icon("chevron", 20));
            row.AddManipulator(new Clickable(() => ShowEvent(e)));
            return row;
        }

        /// <summary>Everything about an event: when, where, what it costs, its page and tickets, and your list.</summary>
        void ShowEvent(DropInfo e)
        {
            var box = Overlay("at-bottom");
            var overlay = box.parent;
            void Close() => overlay.RemoveFromHierarchy();
            var f = e.Found;
            // Laid out as the event's card on the map. Its top stays put and, as on the map, drags
            // down to close it: the handle and the X, then the heading with Focus on its right.
            var top = Div("sheet-top");
            var bar = Div("sheet-bar");
            bar.Add(Div("handle"));
            var x = Div("close-x");
            x.Add(new Icon("close", 20));
            x.AddManipulator(new Clickable(Close));
            bar.Add(x);
            top.Add(bar);
            var head = Div("row");
            head.Add(Thumb(e.Type, e.Rarity, e.ObjectId, true));
            var info = Div("head-text beside-focus");
            info.Add(f != null ? EventChip(f) : Chip(e.Type, e.Rarity));
            info.Add(Text(e.Title, "display"));
            var venue = f != null ? f.Venue : e.OwnerName;
            if (!string.IsNullOrEmpty(venue)) info.Add(Text(venue, "muted mt-2"));
            head.Add(info);
            // Focus: the map, gliding to the event's pin.
            var focus = Div("focus-tile");
            focus.Add(new Icon("recenter", 30));
            focus.Add(Text("Locate", "small"));
            focus.AddManipulator(new Clickable(() =>
            {
                Close();
                ShowOnMap(e);
            }));
            head.Add(focus);
            top.Add(head);
            box.Add(top);
            DragToClose(box, top, Close);

            // Below the top, the rest scrolls: the date box with how far on its right, the address
            // and price, what it says, and the buttons.
            var scroll = Scrolling();
            scroll.AddToClassList("event-sheet");
            box.Add(scroll);
            void Add(VisualElement el) => scroll.Add(el);
            Add(InfoBox(e, out var distance, out var travel));
            if (Location.HasFix)
            {
                distance.text = $"{Words.Distance(DistanceTo(e))} away";
                travel.text = Words.Travel(DistanceTo(e));
            }
            var details = Details(e);
            if (details.Length > 0) Add(Text(details, "muted mt-8"));
            if (!string.IsNullOrEmpty(e.Description)) Add(Text(e.Description, "muted mt-8"));

            var buttons = Div("stack mt-4");
            EventButtons(buttons, e);
            var page = f?.Url;
            var tickets = f?.TicketUrl == page ? null : f?.TicketUrl;
            var way = Div("buttons tight");
            way.Add(Action("Directions", () =>
            {
                overlay.RemoveFromHierarchy();
                ClosePanel();
                Directions(e);
            }, "secondary"));
            if (page != null) way.Add(Action("Event page", () => Application.OpenURL(page), "secondary"));
            else if (tickets != null) way.Add(Action("Tickets", () => Application.OpenURL(tickets), "secondary"));
            buttons.Add(way);
            if (page != null && tickets != null) buttons.Add(Action("Tickets", () => Application.OpenURL(tickets), "secondary"));
            Add(buttons);
            // The list buttons change in place.
            EventSheetRefresh = () =>
            {
                overlay.RemoveFromHierarchy();
                ShowEvent(e);
            };
        }

        /// <summary>Redraws the open event sheet after its list buttons change it.</summary>
        Action EventSheetRefresh;

        /// <summary>
        /// From an event's sheet: back to the map, gliding to its pin, with its card (down, so the
        /// map shows). An event whose pin isn't loaded gets a stand-in, as Locate in the bag does.
        /// </summary>
        void ShowOnMap(DropInfo e)
        {
            ClosePanel();
            var pin = Everything().FirstOrDefault(d => d.Id == e.Id) ?? e;
            // Shown whatever the filter (a quests-only map hides events), till its card closes.
            if (!Everything().Contains(pin) || !Passes(pin))
            {
                located = pin;
                ApplyFilter();
            }
            SelectDrop(pin, true);
            FocusOn(pin);
        }

        // ---------------------------------------------------------------- sheets that drag down to close

        // A sheet from the bottom (an event's) whose top, dragged down, takes it down with the finger:
        // let go past a quarter of its height, or flick it, and it closes; otherwise it springs back.
        VisualElement dragBox, dragTop;
        Action dragClose;
        bool dragging, dragClosing;
        float dragFrom, dragOffset, dragSpeed;

        void DragToClose(VisualElement box, VisualElement top, Action close)
        {
            dragBox = box;
            dragTop = top;
            dragClose = close;
            dragging = dragClosing = false;
            dragOffset = 0f;
        }

        void UpdateDragToClose()
        {
            if (dragBox == null) return;
            if (dragBox.panel == null)
            {
                dragBox = null; // closed some other way
                return;
            }
            var height = dragBox.layout.height;
            if (dragClosing)
            {
                // Slides the rest of the way down, then goes.
                dragOffset = Mathf.Lerp(dragOffset, height + 40f, 1f - Mathf.Exp(-Time.deltaTime / 0.05f));
                dragBox.style.translate = new Translate(0, dragOffset);
                if (dragOffset >= height)
                {
                    var close = dragClose;
                    dragBox = null;
                    close();
                }
                return;
            }
            if (Input.touchCount > 0)
            {
                var touch = Input.GetTouch(0);
                if (touch.phase == TouchPhase.Began)
                {
                    dragging = Input.touchCount == 1 && OnDragTop(touch.position);
                    dragFrom = touch.position.y;
                    dragSpeed = 0f;
                }
                else if (dragging)
                {
                    var before = dragOffset;
                    dragOffset = Mathf.Max(0f, (dragFrom - touch.position.y) * root.worldBound.height / Screen.height);
                    if (Time.deltaTime > 0f) dragSpeed = Mathf.Lerp(dragSpeed, (dragOffset - before) / Time.deltaTime, 0.5f);
                    if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled || Input.touchCount > 1)
                    {
                        dragging = false;
                        dragClosing = dragOffset > height * 0.25f || (dragSpeed > 500f && dragOffset > 20f);
                    }
                }
            }
            else dragging = false;
            if (!dragging && !dragClosing)
                dragOffset = dragOffset < 0.5f ? 0f : Mathf.Lerp(dragOffset, 0f, 1f - Mathf.Exp(-Time.deltaTime / 0.07f));
            dragBox.style.translate = new Translate(0, dragOffset);
        }

        /// <summary>On the sheet's top, but not on its X, Focus or a button.</summary>
        bool OnDragTop(Vector2 screen)
        {
            foreach (var e in Picked(screen))
                if (e is Tap || e.ClassListContains("close-x") || e.ClassListContains("focus-tile")) return false;
            var p = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(screen.x, Screen.height - screen.y));
            return dragTop.worldBound.Contains(p);
        }

        // ================================================================ friends

        /// <summary>my_friends: friends, requests each way, and who's blocked. Null until loaded.</summary>
        JObject friendsList;
        int socialRequests, socialUnread;
        Label meBadge;
        /// <summary>The friend whose notes are open, their notes, and the next note's words and gift.</summary>
        string noteFriend;
        JObject noteThread;
        string noteDraft = "";
        JToken noteItem;

        /// <summary>Friend requests waiting and notes unread: the Me tab's badge.</summary>
        void SetSocial(int requests, int unread)
        {
            socialRequests = requests;
            socialUnread = unread;
            var count = requests + unread;
            meBadge.text = count > 9 ? "9+" : count.ToString();
            meBadge.style.display = count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        async Task RefreshFriends()
        {
            if (!Supabase.SignedIn) return;
            try
            {
                friendsList = await Supabase.Rpc("my_friends") as JObject;
                if (friendsList != null)
                    SetSocial((friendsList["incoming"] as JArray)?.Count ?? 0,
                        (friendsList["friends"] as JArray ?? new JArray()).Sum(x => (int?)x["unread"] ?? 0));
                if (panel == "friends" || panel == "me") RenderPanel();
            }
            catch (Exception e)
            {
                if (panel == "friends") ShowToast(Words.For(e));
            }
        }

        /// <summary>A friends call that answers with my_friends; then the list again.</summary>
        async Task FriendsCall(string name, JObject args, string done = null)
        {
            try
            {
                friendsList = await Supabase.Rpc(name, args) as JObject ?? friendsList;
                if (done != null) ShowToast(done);
                if (friendsList != null)
                    SetSocial((friendsList["incoming"] as JArray)?.Count ?? 0,
                        (friendsList["friends"] as JArray ?? new JArray()).Sum(x => (int?)x["unread"] ?? 0));
                if (panel == "friends") RenderPanel();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        /// <summary>"@name", or the name on their drops when they have no trading name.</summary>
        static string NameOf(JToken p) =>
            (string)p.At("handle") is { } handle ? "@" + handle : (string)p.At("name") ?? "A player";

        void RenderFriends()
        {
            P(Action("‹ Me", () => OpenPanel("me"), "link back-link"));
            P(Text("Friends", "h1"));
            if (!Supabase.SignedIn)
            {
                SignInPrompt("Sign in to add friends, send notes and share what you find.");
                return;
            }
            P(Text("Send each other notes and things from your bag, and leave drops on the map that only your friends can see.", "muted mt-8"));
            if (friendsList == null)
            {
                P(Text("Loading…", "muted mt-16"));
                return;
            }
            if (string.IsNullOrEmpty((string)friendsList["handle"]))
                P(Notice("me", "Choose a trading name in Me, so friends can find you.", "warm"));

            var add = Div("card");
            var name = new TextField("Add a friend by their trading name") { maxLength = 21 };
            add.Add(name);
            var addButtons = Div("stack");
            addButtons.Add(Action("Send a friend request", () =>
            {
                var handle = name.value?.Trim().TrimStart('@');
                if (!string.IsNullOrEmpty(handle)) _ = FriendsCall("request_friend", new JObject { ["handle"] = handle }, "Request sent.");
            }, "primary"));
            add.Add(addButtons);
            P(add);

            var incoming = friendsList["incoming"] as JArray ?? new JArray();
            if (incoming.Count > 0)
            {
                P(Text("Asking to be friends", "strong section-title"));
                foreach (var r in incoming)
                {
                    var id = (string)r["id"];
                    var row = Div("list-row");
                    row.Add(Text(NameOf(r), "strong grow"));
                    row.Add(Action("Accept", () => _ = FriendsCall("answer_friend", new JObject { ["user_id"] = id, ["accept"] = true }, "You're friends now."), "small-action primary"));
                    row.Add(Action("Decline", () => _ = FriendsCall("answer_friend", new JObject { ["user_id"] = id, ["accept"] = false }), "small-action link"));
                    P(row);
                }
            }

            var friends = friendsList["friends"] as JArray ?? new JArray();
            P(Text(friends.Count == 0 ? "No friends yet" : $"Your friends · {friends.Count}", "strong section-title"));
            if (friends.Count == 0)
                P(Text("Send a request to someone's trading name. Once they accept, you can send each other notes and gifts.", "muted mt-8"));
            foreach (var x in friends)
            {
                var id = (string)x["id"];
                var unread = (int?)x["unread"] ?? 0;
                var last = x["last"];
                var line = Missing(last) ? "No notes yet"
                    : ((bool?)last["mine"] == true ? "You: " : "")
                      + (string.IsNullOrEmpty((string)last["body"]) ? "Sent a gift" : (string)last["body"]);
                var row = Div("list-row");
                var words = Div("grow");
                words.Add(Text(NameOf(x), "strong"));
                words.Add(Text(line, "muted small mt-2 one-line"));
                row.Add(words);
                if (unread > 0) row.Add(Text(unread.ToString(), "count-badge"));
                row.Add(new Icon("chevron", 20));
                row.AddManipulator(new Clickable(() => OpenNotes(id)));
                P(row);
            }

            var outgoing = friendsList["outgoing"] as JArray ?? new JArray();
            if (outgoing.Count > 0)
            {
                P(Text("Waiting for an answer", "strong section-title"));
                foreach (var r in outgoing)
                {
                    var id = (string)r["id"];
                    var row = Div("list-row");
                    row.Add(Text(NameOf(r), "strong grow"));
                    row.Add(Action("Cancel", () => _ = FriendsCall("remove_friend", new JObject { ["user_id"] = id }), "small-action link"));
                    P(row);
                }
            }

            var blocked = friendsList["blocked"] as JArray ?? new JArray();
            if (blocked.Count > 0)
            {
                P(Text("Blocked", "strong section-title"));
                foreach (var r in blocked)
                {
                    var id = (string)r["id"];
                    var row = Div("list-row");
                    row.Add(Text(NameOf(r), "strong grow"));
                    row.Add(Action("Unblock", () => _ = FriendsCall("unblock_player", new JObject { ["user_id"] = id }), "small-action link"));
                    P(row);
                }
            }
        }

        void OpenNotes(string friendId)
        {
            if (noteFriend != friendId)
            {
                noteDraft = "";
                noteItem = null;
            }
            noteFriend = friendId;
            noteThread = null;
            OpenPanel("notes");
            _ = RefreshNotes();
            _ = RefreshBag();
        }

        async Task RefreshNotes()
        {
            try
            {
                noteThread = await Supabase.Rpc("my_notes", new JObject { ["friend_id"] = noteFriend }) as JObject;
                if (panel == "notes") RenderPanel();
                _ = RefreshFriends();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        /// <summary>The notes with one friend, oldest first, and a note to send.</summary>
        void RenderNotes()
        {
            P(Action("‹ Friends", () => OpenPanel("friends"), "link back-link"));
            var friend = noteThread?["friend"];
            var who = friend != null ? NameOf(friend) : "Notes";
            P(Text(who, "h1"));
            if (noteThread == null)
            {
                P(Text("Loading…", "muted mt-16"));
                return;
            }
            var notes = noteThread["notes"] as JArray ?? new JArray();
            if (notes.Count == 0) P(Text("No notes yet. Say hello, or send them something from your bag.", "muted mt-8"));
            foreach (var n in notes)
            {
                var mine = (bool?)n["mine"] == true;
                var bubble = Div(mine ? "note note-mine" : "note");
                var body = (string)n["body"];
                if (!string.IsNullOrEmpty(body)) bubble.Add(Text(body, "note-text"));
                if (n["item"] is JObject gift)
                    bubble.Add(Text(mine ? $"Sent: {(string)gift["title"]}" : $"Gift: {(string)gift["title"]} · it's in your bag", "strong small mt-4"));
                bubble.Add(Text(Ago(n["at"]), "muted small mt-4"));
                if (!mine)
                {
                    var noteId = (string)n["id"];
                    bubble.Add(Action("Report", () => Confirm("Report this note? It's hidden from you and sent to Hololoco to check.", () => _ = ReportNote(noteId)),
                        "link small-link"));
                }
                P(bubble);
            }

            var compose = Div("card");
            var text = new TextField("Note") { multiline = true, maxLength = 500, value = noteDraft };
            text.AddToClassList("multiline");
            text.verticalScrollerVisibility = ScrollerVisibility.Hidden;
            text.RegisterValueChangedCallback(e => noteDraft = e.newValue);
            compose.Add(text);
            if (noteItem != null) compose.Add(Text($"Attached: {(string)noteItem["title"]}", "strong small mt-8"));
            var buttons = Div("stack");
            buttons.Add(Action("Send", () => _ = SendNote(), "primary"));
            buttons.Add(Action(noteItem != null ? "Take the item off" : "Attach something from your bag", () =>
            {
                if (noteItem != null)
                {
                    noteItem = null;
                    RenderPanel();
                }
                else PickFromBag(item =>
                {
                    noteItem = item;
                    RenderPanel();
                });
            }, "secondary"));
            compose.Add(buttons);
            P(compose);

            if (friend == null) return;
            var more = Div("stack mt-16");
            more.Add(Action("Remove friend", () => Confirm($"Remove {who} as a friend?", () =>
            {
                _ = FriendsCall("remove_friend", new JObject { ["user_id"] = noteFriend }, "Removed.");
                OpenPanel("friends");
            }), "link"));
            more.Add(Action("Block", () => Confirm($"Block {who}? You won't be friends anymore, and they can't find you or send you notes.", () =>
            {
                _ = FriendsCall("block_player", new JObject { ["user_id"] = noteFriend }, "Blocked.");
                OpenPanel("friends");
            }), "danger"));
            P(more);
        }

        async Task SendNote()
        {
            var body = noteDraft?.Trim() ?? "";
            if (body.Length == 0 && noteItem == null)
            {
                ShowToast("Write something, or attach something from your bag.");
                return;
            }
            try
            {
                var args = new JObject { ["to_id"] = noteFriend, ["body"] = body };
                var gift = noteItem != null;
                if (gift) args["item_id"] = (string)noteItem["id"];
                await Supabase.Rpc("send_note", args);
                noteDraft = "";
                noteItem = null;
                if (gift) _ = RefreshBag();
                await RefreshNotes();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        async Task ReportNote(string noteId)
        {
            try
            {
                await Supabase.Rpc("report_note", new JObject { ["note_id"] = noteId });
                ShowToast("Reported. It's hidden from you now.");
                await RefreshNotes();
            }
            catch (Exception e)
            {
                ShowToast(Words.For(e));
            }
        }

        /// <summary>Choose something from the bag that can be given (held, and tradeable).</summary>
        void PickFromBag(Action<JToken> chosen)
        {
            var items = bag.Where(i => (string)i["status"] == "held" && ((bool?)i["tradeable"] ?? true)).ToList();
            var box = Overlay("at-bottom");
            var overlay = box.parent;
            box.Add(Text("Send something from your bag", "display"));
            if (items.Count == 0) box.Add(Text("Nothing in your bag can be given right now.", "muted mt-8"));
            var list = Scrolling();
            list.AddToClassList("pick-list");
            foreach (var item in items)
            {
                var row = Div("list-row");
                row.Add(Text((string)item["title"] ?? "Something", "strong grow"));
                row.Add(Text(Words.Capital(ShelfOf(item)), "muted small"));
                var it = item;
                row.AddManipulator(new Clickable(() =>
                {
                    overlay.RemoveFromHierarchy();
                    chosen(it);
                }));
                list.Add(row);
            }
            box.Add(list);
            box.Add(Action("Cancel", () => overlay.RemoveFromHierarchy(), "link"));
        }

        /// <summary>From an item in the bag: choose a friend, and it goes to them as a note's gift.</summary>
        async Task GiveToFriend(JToken item)
        {
            if (friendsList == null) await RefreshFriends();
            var friends = friendsList?["friends"] as JArray ?? new JArray();
            if (friends.Count == 0)
            {
                ShowToast("Add friends first, in Me › Friends.");
                return;
            }
            var box = Overlay("at-bottom");
            var overlay = box.parent;
            box.Add(Text($"Send {(string)item["title"]} to", "display"));
            var list = Scrolling();
            list.AddToClassList("pick-list");
            foreach (var x in friends)
            {
                var id = (string)x["id"];
                var who = NameOf(x);
                var row = Div("list-row");
                row.Add(Text(who, "strong grow"));
                row.AddManipulator(new Clickable(async () =>
                {
                    overlay.RemoveFromHierarchy();
                    try
                    {
                        await Supabase.Rpc("send_note", new JObject { ["to_id"] = id, ["body"] = "", ["item_id"] = (string)item["id"] });
                        ShowToast($"Sent to {who}.");
                        await RefreshBag();
                    }
                    catch (Exception e)
                    {
                        ShowToast(Words.For(e));
                    }
                }));
                list.Add(row);
            }
            box.Add(list);
            box.Add(Action("Cancel", () => overlay.RemoveFromHierarchy(), "link"));
        }

        /// <summary>"just now", "5 min ago", "3 h ago", "Nov 28".</summary>
        static string Ago(JToken at)
        {
            if (Missing(at)) return "";
            var when = ((DateTime)at).ToLocalTime();
            var gap = DateTime.Now - when;
            if (gap.TotalMinutes < 1) return "just now";
            if (gap.TotalHours < 1) return $"{(int)gap.TotalMinutes} min ago";
            if (gap.TotalDays < 1) return $"{(int)gap.TotalHours} h ago";
            return when.ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture);
        }

        // ================================================================ overlays

        /// <summary>A list that scrolls with a finger, with no scroll bars or arrows.</summary>
        static ScrollView Scrolling() => new ScrollView(ScrollViewMode.Vertical)
        {
            horizontalScrollerVisibility = ScrollerVisibility.Hidden,
            verticalScrollerVisibility = ScrollerVisibility.Hidden,
        };

        VisualElement Overlay(string where = null)
        {
            var overlay = Div("overlay");
            if (where != null) overlay.AddToClassList(where);
            var box = Div("dialog");
            overlay.Add(box);
            root.Add(overlay);
            toast.BringToFront();
            return box;
        }

        void ShowSignIn() => ShowSignIn(null);

        /// <summary>Sign in with a code by email; then, once signed in, does what was asked.</summary>
        void ShowSignIn(Action then)
        {
            root.Query(className: "overlay").ForEach(o => o.RemoveFromHierarchy());
            var box = Overlay("at-top");
            var overlay = box.parent;
            box.Add(Text("Sign in to Hololoco", "display"));
            box.Add(Text("Use the same account as the Hololoco website. We'll email you a 6-digit code.", "muted mt-8"));
            var email = new TextField("Email") { value = Supabase.Email, keyboardType = TouchScreenKeyboardType.EmailAddress };
            var code = new TextField("Code from the email") { keyboardType = TouchScreenKeyboardType.NumberPad };
            code.style.display = DisplayStyle.None;
            var error = Text("", "error mt-8");
            Tap send = null, verify = null;
            send = Action("Email me a code", async () =>
            {
                error.text = "";
                send.SetEnabled(false);
                try
                {
                    await Supabase.SendCode(email.value);
                    code.style.display = DisplayStyle.Flex;
                    verify.style.display = DisplayStyle.Flex;
                    send.text = "Send a new code";
                    send.RemoveFromClassList("primary");
                    send.AddToClassList("secondary");
                }
                catch (Exception e) { error.text = Words.For(e); }
                send.SetEnabled(true);
            }, "primary");
            verify = Action("Sign in", async () =>
            {
                error.text = "";
                verify.SetEnabled(false);
                try
                {
                    await Supabase.VerifyCode(email.value, code.value);
                    _ = SendPrivacy();
                    overlay.RemoveFromHierarchy();
                    await RefreshPlayer();
                    lastFetch = -999f;
                    await RefreshSaved();
                    if (panel != null) RenderPanel();
                    then?.Invoke();
                }
                catch (Exception e) { error.text = Words.For(e); }
                verify.SetEnabled(true);
            }, "primary");
            verify.style.display = DisplayStyle.None;
            box.Add(email);
            box.Add(code);
            var buttons = Div("stack");
            buttons.Add(send);
            buttons.Add(verify);
            buttons.Add(Action("Not now", () => overlay.RemoveFromHierarchy(), "link"));
            box.Add(buttons);
            box.Add(error);
        }

        /// <summary>Posting needs a name shown on drops and an 18+ confirmation, as on the website.</summary>
        void ShowProfileForm(Action then)
        {
            var box = Overlay("at-top");
            var overlay = box.parent;
            box.Add(Text("One more thing", "display"));
            box.Add(Text("Before you post, choose the name shown on your drops.", "muted mt-8"));
            var name = new TextField("Name shown on your drops") { maxLength = 40 };
            var adult = new UnityEngine.UIElements.Toggle("I'm 18 or older");
            adult.AddToClassList("switch");
            var error = Text("", "error mt-8");
            box.Add(name);
            box.Add(adult);
            var buttons = Div("stack");
            buttons.Add(Action("Save", async () =>
            {
                if (string.IsNullOrWhiteSpace(name.value) || !adult.value)
                {
                    error.text = "Add a name and confirm you're 18 or older.";
                    return;
                }
                try
                {
                    await Supabase.UpdateProfile(new JObject { ["display_name"] = name.value.Trim(), ["adult_confirmed_at"] = DateTime.UtcNow.ToString("o") });
                    overlay.RemoveFromHierarchy();
                    then();
                }
                catch (Exception e) { error.text = Words.For(e); }
            }, "primary"));
            buttons.Add(Action("Cancel", () => overlay.RemoveFromHierarchy(), "link"));
            box.Add(buttons);
            box.Add(error);
        }

        /// <summary>The code to show at the counter, until the business confirms it or it runs out.</summary>
        void ShowRedeem(JToken item, JToken answer)
        {
            var box = Overlay("at-bottom");
            var overlay = box.parent;
            box.Add(Text("Show this at the counter", "strong small accent center"));
            box.Add(Text((string)item["drop"].At("offer").At("savings") ?? (string)item["title"], "display center mt-8"));
            box.Add(Text($"at {(string)answer["business"]}", "muted center mt-2"));
            var code = (string)answer["code"];
            box.Add(Text($"{code.Substring(0, 3)} {code.Substring(3)}", "code"));
            var bar = Div("progress");
            var fill = Div("progress-fill");
            bar.Add(fill);
            box.Add(bar);
            var expires = DateTime.Parse((string)answer["expiresAt"]).ToUniversalTime();
            var left = Text("", "muted center mt-8");
            box.Add(left);
            box.Add(Text("They type the code at hololoco.com/redeem. It leaves your bag once they confirm.", "muted small center mt-12"));
            var terms = (string)item["drop"].At("offer").At("terms");
            if (!string.IsNullOrEmpty(terms)) box.Add(Text("Terms: " + terms, "muted small center mt-8"));
            var buttons = Div("stack");
            buttons.Add(Action("Close", () => overlay.RemoveFromHierarchy(), "secondary"));
            box.Add(buttons);

            var itemId = (string)item["id"];
            var total = Mathf.Max((float)(expires - DateTime.UtcNow).TotalSeconds, 1f);
            var done = false;
            overlay.schedule.Execute(async () =>
            {
                if (done) return;
                var remaining = expires - DateTime.UtcNow;
                left.text = remaining.TotalSeconds > 0 ? $"Good for {remaining.Minutes}:{remaining.Seconds:00}" : "This code has run out. Close and tap Redeem again.";
                fill.style.width = Length.Percent(Mathf.Clamp01((float)remaining.TotalSeconds / total) * 100f);
                if ((int)remaining.TotalSeconds % 4 != 0) return;
                try
                {
                    var items = (JArray)await Supabase.Rpc("my_inventory");
                    if ((string)items?.FirstOrDefault(i => (string)i["id"] == itemId).At("status") != "redeemed") return;
                    done = true;
                    box.Clear();
                    box.Add(Text("Redeemed", "big accent center"));
                    box.Add(Text("Enjoy it.", "muted center mt-8"));
                    var close = Div("stack");
                    close.Add(Action("Close", () => { overlay.RemoveFromHierarchy(); _ = RefreshBag(); }, "primary"));
                    box.Add(close);
                }
                catch (Exception)
                {
                    // Try again on the next tick.
                }
            }).Every(1000);
        }

        void Confirm(string question, Action yes)
        {
            var box = Overlay();
            var overlay = box.parent;
            box.Add(Text(question, "display"));
            var buttons = Div("buttons");
            buttons.Add(Action("No", () => overlay.RemoveFromHierarchy(), "secondary"));
            buttons.Add(Action("Yes", () => { overlay.RemoveFromHierarchy(); yes(); }, "primary"));
            box.Add(buttons);
        }

        void ShowToast(string text)
        {
            toast.text = text;
            toast.style.display = DisplayStyle.Flex;
            toast.BringToFront();
            toastUntil = Time.time + 4f;
        }

        // ================================================================ small helpers

        /// <summary>A tappable label: the app's buttons, free of the default theme's button styles.</summary>
        class Tap : Label
        {
            public event Action clicked;

            public Tap(string text, Action onClick) : base(text)
            {
                if (onClick != null) clicked += onClick;
                this.AddManipulator(new Clickable(() => clicked?.Invoke()));
            }
        }

        /// <summary>Empty room in the AR layout that lets taps through to AR.</summary>
        static VisualElement Spacer()
        {
            var e = new VisualElement { pickingMode = PickingMode.Ignore };
            e.style.flexGrow = 1;
            return e;
        }

        static VisualElement Div(string classes = null)
        {
            var element = new VisualElement();
            AddClasses(element, classes);
            return element;
        }

        static void AddClasses(VisualElement element, string classes)
        {
            if (classes == null) return;
            foreach (var c in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) element.AddToClassList(c);
        }

        static Label Text(string text, string classes = null)
        {
            var label = new Label(text);
            label.AddToClassList("text");
            AddClasses(label, classes);
            return label;
        }

        static Tap Action(string text, Action onClick, string classes = null)
        {
            var button = new Tap(text, onClick);
            button.AddToClassList("action");
            AddClasses(button, classes);
            return button;
        }

        static VisualElement Round(string icon, Action onClick)
        {
            var button = Div("round");
            button.Add(new Icon(icon, 22));
            button.AddManipulator(new Clickable(onClick));
            return button;
        }

        static string RarityClass(string prefix, string type, string rarity) =>
            rarity == "epic" ? $"{prefix}-ultra_rare"
            : rarity is "common" or "uncommon" or "rare" or "ultra_rare" or "legendary" ? $"{prefix}-{rarity}"
            : type == "offer" ? $"{prefix}-common" : $"{prefix}-plain";

        static VisualElement Thumb(string type, string rarity, string objectId, bool big = false)
        {
            var thumb = Div("thumb " + RarityClass("thumb", type, rarity) + (big ? " thumb-big" : ""));
            thumb.Add(new Icon(Icon.For(type, objectId), big ? 42 : 34));
            return thumb;
        }

        static Label Chip(string type, string rarity)
        {
            // Lyte shows no rarity: a deal is a deal.
            if (Features.Lyte && type == "offer") rarity = null;
            var words = type == "offer" && Features.Lyte ? "Deal"
                : type == "offer" || (type == "object" && rarity != null) ? Words.Rarity(rarity) : type == "message" ? "Message" : "3D object";
            var chip = Text(words, "chip " + RarityClass("chip", type, rarity));
            return chip;
        }

        static Label Stat(VisualElement stats, string value, string label)
        {
            var box = Div("stat");
            var number = Text(value, "stat-value");
            box.Add(number);
            box.Add(Text(label, "muted small"));
            stats.Add(box);
            return number;
        }

        static VisualElement Notice(string icon, string words, string tone)
        {
            var notice = Div("notice notice-" + tone);
            notice.Add(new Icon(icon, 20));
            notice.Add(Text(words, "strong"));
            return notice;
        }
    }
}
