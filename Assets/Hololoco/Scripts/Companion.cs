// The companion: a little character (the monkey, for now) that lives around the edges of
// the screen while the player is in AR: on a drop, scanning for one, or looking at an item
// from the bag. It stays off the map and its pages. It has its own camera, which draws only
// the companion (layer 10) over the camera view and under the app's UI. The app shows and
// hides it with Show.
//
// All of its movement comes from its animations, made in Cascadeur, played exactly as
// made. By the side of the screen it plays one animation, waving, from the start each time
// it shows, and this only puts it in its place there, facing the player.
//
// When the player picks something up in AR, it fetches it (Fetch): it jumps off the side of
// the screen down to the ground (Jumping), walks to the item (Walking), puts it on its head
// and walks back, then goes back to the side of the screen while the item goes in the bag.
// The walk is a cycle in place, so here the code moves it along at the pace of its steps
// and turns it toward where it's going; that, the fall from the phone to the ground while
// it jumps, and a short blend from one animation into the next are the only motion added.
// Later it will tell the player things, each with its own animation.
//
// The prefab is Assets/Hololoco/Companion/Monkey.prefab and its animations are in
// Assets/Hololoco/Companion/Animations. Companion.On is the player's setting, saved on the
// phone; the app has no switch for it yet.

using System.Collections;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace Hololoco
{
    public class Companion : MonoBehaviour
    {
        /// <summary>The layer the companion is on. Only its own camera draws it.</summary>
        public const int Layer = 10;

        public enum Edge { Right, Left, Top, Bottom }

        const string Pref = "hl.companion";

        /// <summary>Whether the player wants the companion on screen. On until they switch it off.</summary>
        public static bool On
        {
            get => PlayerPrefs.GetInt(Pref, 1) == 1;
            set
            {
                PlayerPrefs.SetInt(Pref, value ? 1 : 0);
                PlayerPrefs.Save();
            }
        }

        [Header("Parts")]
        [Tooltip("Draws only the companion, over the map and the AR view and under the app's UI.")]
        public Camera Camera;
        [Tooltip("The character model, with an Animator.")]
        public Transform Character;
        [Tooltip("The middle of its body (the chest bone). It's placed so this sits on its spot, on average over the animation.")]
        public Transform Body;

        [Header("Animation")]
        [Tooltip("Plays over and over while it's by the side of the screen, exactly as made.")]
        public AnimationClip Waving;
        [Tooltip("Plays once when it fetches something: from hanging by the side of the screen (where Waving ends) to standing on the ground.")]
        public AnimationClip Jumping;
        [Tooltip("A walk cycle in place. It's moved along at the pace of its steps.")]
        public AnimationClip Walking;

        [Header("Where it lives")]
        [Tooltip("The side of the screen it stays by.")]
        public Edge Side = Edge.Right;
        [Tooltip("Where along that side: 0 is the bottom (or the left), 1 the top (or the right).")]
        [Range(0f, 1f)] public float Along = 0.55f;
        [Tooltip("How tall it is, as a share of the screen's height.")]
        [Range(0.1f, 1.5f)] public float Height = 0.75f;
        [Tooltip("The bones (by name) that sit at that side of the screen, where they are on average over the animation. " +
                 "Facing the player, its left side is on the screen's right. Empty: the middle of its body.")]
        public string[] EdgeBones = { "Left_LowerArm", "Left_LowerLeg" };
        [Tooltip("How far in from the side those bones are, in its own heights. Below 0 puts them past the side, off screen.")]
        public float Inset = -0.04f;

        [Header("Fetching")]
        [Tooltip("How tall it stands on the ground in AR, in metres.")]
        public float WorldHeight = 0.5f;
        [Tooltip("The farthest it walks to an item, in metres. When the item is farther, it jumps that much nearer to it.")]
        public float LongestWalk = 1.5f;
        [Tooltip("How near the middle of the item it walks, in metres.")]
        public float Reach = 0.3f;
        [Tooltip("It walks back until it's this near the player, along the ground, in metres (or has walked Longest Walk).")]
        public float BackTo = 0.7f;
        [Tooltip("How big the item is on its head, as a share of its height.")]
        public float CarrySize = 0.45f;
        [Tooltip("Seconds the item takes to go up onto its head.")]
        public float GrabSeconds = 0.35f;
        [Tooltip("Degrees a second it turns while walking.")]
        public float TurnSpeed = 220f;
        [Tooltip("Seconds to blend from one animation into the next.")]
        public float CrossFade = 0.25f;

        /// <summary>Whether it's on screen now.</summary>
        public bool Shown { get; private set; }
        /// <summary>Whether it's away from its side of the screen, fetching something.</summary>
        public bool Fetching { get; private set; }

        float modelHeight = 1f;
        Vector3 middle;   // the middle of its body, relative to the character, on average over the animation
        Vector3 edge;     // the same for the edge bones
        PlayableGraph graph;
        AnimationPlayableOutput output;
        AnimationClipPlayable waving, jumping, walking;
        SkinnedMeshRenderer skin;
        bool ready;

        // Measured from the animations, relative to the character at its modelled size.
        Transform hips, head;
        float takeOff, landing;     // seconds into Jumping: when it lets go, and when its feet reach the ground
        Vector3 jumpEnd, walkStart; // where its hips are over the ground then (y is 0)
        float jumpEndYaw, walkYaw;  // which way it faces then, in degrees
        float walkSpeed;            // how fast its feet push back while on the ground
        Vector3 walkAhead;          // and the way they push it, which is the way it walks
        float headTop;              // from its head bone up to the top of its head
        float standHeight = 1f;     // how tall it stands, walking

        // Blending from one animation into the next.
        Transform[] bones;
        Vector3[] fromPositions;
        Quaternion[] fromRotations;
        Vector3 fromHipsPosition;
        Quaternion fromHipsRotation;
        float fadeLeft;

        // Fetching.
        Coroutine fetch;
        Camera arView;
        Matrix4x4 ownLens;
        float lensBlend;   // 0: its own lens, 1: the AR camera's
        bool onScreen;     // still placed by the side of the screen
        Transform carried;
        Vector3 carriedFrom, carriedScale;
        Quaternion carriedTurn;
        float carriedAt, carriedSize;

        float WorldScale => WorldHeight / standHeight;

        void Awake()
        {
            if (Character == null)
            {
                gameObject.SetActive(false);
                return;
            }
            // Out of the way of everything else in the scene, like the bag's preview.
            transform.SetPositionAndRotation(new Vector3(0f, -4000f, 0f), Quaternion.identity);
            foreach (var t in GetComponentsInChildren<Transform>(true)) t.gameObject.layer = Layer;

            if (Camera == null)
            {
                Camera = new GameObject("Companion Camera").AddComponent<Camera>();
                Camera.transform.SetParent(transform, false);
                Camera.fieldOfView = 30f;
            }
            Camera.clearFlags = CameraClearFlags.Depth;
            Camera.cullingMask = 1 << Layer;
            Camera.depth = 10f;

            // Its size as modelled, before anything moves it.
            Character.rotation = Quaternion.identity;
            Character.localScale = Vector3.one;
            skin = Character.GetComponentInChildren<SkinnedMeshRenderer>();
            float top = 1f;
            if (skin != null)
            {
                modelHeight = skin.bounds.size.y;
                top = skin.bounds.max.y - Character.position.y;
                // The animation moves the body away from where it was modelled; keep it drawn.
                skin.updateWhenOffscreen = true;
            }
            hips = Bone("Hips");
            head = Bone("Head");
            if (head != null) headTop = top - Character.InverseTransformPoint(head.position).y;
            Measure();
            MeasureMoves();

            var animator = Character.GetComponent<Animator>();
            if (animator == null) animator = Character.gameObject.AddComponent<Animator>();
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            if (Waving != null)
            {
                graph = PlayableGraph.Create("Companion");
                graph.SetTimeUpdateMode(DirectorUpdateMode.UnscaledGameTime);
                waving = AnimationClipPlayable.Create(graph, Waving);
                if (Jumping != null) jumping = AnimationClipPlayable.Create(graph, Jumping);
                if (Walking != null) walking = AnimationClipPlayable.Create(graph, Walking);
                output = AnimationPlayableOutput.Create(graph, "Companion", animator);
                output.SetSourcePlayable(waving);
            }
            if (hips != null)
            {
                var under = hips.GetComponentsInChildren<Transform>(true);
                bones = new Transform[under.Length - 1];
                System.Array.Copy(under, 1, bones, 0, bones.Length);
                fromPositions = new Vector3[bones.Length];
                fromRotations = new Quaternion[bones.Length];
            }
            ready = true;
            // Hidden until the app shows it.
            Show(false);
        }

        /// <summary>
        /// Puts it on screen, by its side, its animation from the start, or takes it off. It
        /// shows only while the player has it switched on (On).
        /// </summary>
        public void Show(bool show)
        {
            if (!ready) return;
            show &= On;
            if (show == Shown && show == Camera.enabled) return;
            if (Fetching) StopFetching();
            Shown = show;
            Camera.enabled = show;
            if (skin != null) skin.enabled = show;
            if (!graph.IsValid()) return;
            if (show)
            {
                graph.Play();
                Hang();
            }
            else graph.Stop();
        }

        /// <summary>By the side of the screen, waving from the start.</summary>
        void Hang()
        {
            Character.localScale = Vector3.one;
            fadeLeft = 0f;
            output.SetSourcePlayable(waving);
            // SetTime twice so the clip starts clean, with no jump from where it stopped.
            waving.SetTime(0);
            waving.SetTime(0);
            Place();
        }

        void OnDestroy()
        {
            if (graph.IsValid()) graph.Destroy();
        }

        Transform Bone(string name)
        {
            foreach (var t in Character.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t;
            return null;
        }

        /// <summary>
        /// Where the middle of its body and its edge bones are relative to the character, on
        /// average over the animation. It's placed by those, never by where the animation has
        /// them this frame, so the animation moves it just as it was made.
        /// </summary>
        void Measure()
        {
            var bones = new System.Collections.Generic.List<Transform>();
            foreach (var t in Character.GetComponentsInChildren<Transform>(true))
                if (System.Array.IndexOf(EdgeBones, t.name) >= 0) bones.Add(t);
            if (bones.Count < EdgeBones.Length) Debug.LogWarning($"HOLOLOCO companion: some of its edge bones ({string.Join(", ", EdgeBones)}) aren't in {Character.name}");

            int samples = Waving != null ? 12 : 1;
            middle = edge = Vector3.zero;
            for (int i = 0; i < samples; i++)
            {
                if (Waving != null) Waving.SampleAnimation(Character.gameObject, Waving.length * i / samples);
                var m = Character.InverseTransformPoint(Body != null ? Body.position : Character.position);
                var e = m;
                if (bones.Count > 0)
                {
                    e = Vector3.zero;
                    foreach (var b in bones) e += Character.InverseTransformPoint(b.position);
                    e /= bones.Count;
                }
                middle += m / samples;
                edge += e / samples;
            }
        }

        /// <summary>
        /// What the jump and the walk do, so they can be strung together and the walk moved
        /// along at its own pace: when the jump lets go and lands, where the hips are and
        /// which way it faces at the end of the jump and the start of the walk, and how fast
        /// the walk's feet push back while they're on the ground.
        /// </summary>
        void MeasureMoves()
        {
            Transform leftLeg = Bone("Left_UpperLeg"), rightLeg = Bone("Right_UpperLeg");
            Transform leftFoot = Bone("Left_Foot"), rightFoot = Bone("Right_Foot");
            if (hips == null || head == null || leftLeg == null || rightLeg == null || leftFoot == null || rightFoot == null)
            {
                if (Jumping != null || Walking != null) Debug.LogWarning($"HOLOLOCO companion: {Character.name} is missing bones it needs to fetch (Hips, Head, Left/Right_UpperLeg, Left/Right_Foot)");
                Jumping = Walking = null;
                return;
            }
            Vector3 At(Transform t) => Character.InverseTransformPoint(t.position);
            float Facing() // its left is -x when it faces +z
            {
                var forward = Vector3.Cross(Vector3.up, At(leftLeg) - At(rightLeg));
                return Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            }

            if (Walking != null)
            {
                const int n = 64;
                var feet = new[] { leftFoot, rightFoot };
                var at = new Vector3[2, n + 1];
                for (int i = 0; i <= n; i++)
                {
                    Walking.SampleAnimation(Character.gameObject, Walking.length * i / n);
                    for (int f = 0; f < 2; f++) at[f, i] = At(feet[f]);
                    if (i == 0)
                    {
                        walkStart = Flat(At(hips), Vector3.zero);
                        walkYaw = Facing();
                        standHeight = At(head).y + headTop;
                    }
                }
                // A foot on the ground slides back under the body, so the way it slides is the
                // way it walks. Each step is as long as a foot's sweep from front to back, and
                // there are two steps in a cycle.
                var pushed = Vector3.zero;
                for (int f = 0; f < 2; f++)
                {
                    var lowest = float.MaxValue;
                    for (int i = 0; i <= n; i++) lowest = Mathf.Min(lowest, at[f, i].y);
                    for (int i = 0; i < n; i++)
                        if (at[f, i].y <= lowest + 0.035f && at[f, i + 1].y <= lowest + 0.035f)
                            pushed -= Flat(at[f, i + 1] - at[f, i], Vector3.zero);
                }
                walkAhead = pushed.sqrMagnitude > 1e-8f ? pushed.normalized : Quaternion.Euler(0f, walkYaw, 0f) * Vector3.forward;
                var step = 0f;
                for (int f = 0; f < 2; f++)
                {
                    float front = float.MinValue, back = float.MaxValue;
                    for (int i = 0; i <= n; i++)
                    {
                        var along = Vector3.Dot(at[f, i], walkAhead);
                        front = Mathf.Max(front, along);
                        back = Mathf.Min(back, along);
                    }
                    step += (front - back) / 2f;
                }
                walkSpeed = 2f * step / Mathf.Max(Walking.length, 0.01f);
            }

            if (Jumping != null)
            {
                int n = Mathf.Max(8, Mathf.RoundToInt(Jumping.length * 60f));
                var hipsY = new float[n + 1];
                var feetY = new float[n + 1];
                for (int i = 0; i <= n; i++)
                {
                    Jumping.SampleAnimation(Character.gameObject, Jumping.length * i / n);
                    hipsY[i] = At(hips).y;
                    feetY[i] = Mathf.Min(At(leftFoot).y, At(rightFoot).y);
                    if (i == n)
                    {
                        jumpEnd = Flat(At(hips), Vector3.zero);
                        jumpEndYaw = Facing();
                    }
                }
                int up = 0, top = 0, down = -1;
                while (up < n && hipsY[up] < hipsY[0] + 0.03f) up++;
                for (int i = 0; i <= n; i++) if (hipsY[i] > hipsY[top]) top = i;
                for (int i = top; i <= n && down < 0; i++) if (feetY[i] <= feetY[n] + 0.06f) down = i;
                takeOff = Jumping.length * Mathf.Min(up, top) / n;
                landing = Jumping.length * (down < 0 ? n : down) / n;
                if (landing <= takeOff) landing = Mathf.Min(takeOff + 0.5f, Jumping.length);
            }
            if (Jumping != null && Walking != null)
                Debug.Log($"HOLOLOCO companion: the jump lets go at {takeOff:0.00} s and lands at {landing:0.00} s, ending turned " +
                          $"{Mathf.DeltaAngle(0f, jumpEndYaw):0}°; the walk faces {walkYaw:0}° and goes {Mathf.Atan2(walkAhead.x, walkAhead.z) * Mathf.Rad2Deg:0}° at {walkSpeed:0.00} units/s as modelled, " +
                          $"{walkSpeed * WorldScale:0.00} m/s at {WorldHeight:0.00} m tall");
            if (Waving != null) Waving.SampleAnimation(Character.gameObject, 0f);
        }

        // Every frame, since the screen changes size when the phone folds or unfolds.
        void LateUpdate()
        {
            if (!Shown) return;
            if (Fetching && arView != null) Camera.projectionMatrix = Lerp(ownLens, arView.projectionMatrix, lensBlend);
            if (!Fetching || onScreen) Place();
            Fade();
            Carry();
        }

        /// <summary>Puts it by its side of the screen, at its size, facing the player.</summary>
        public void Place()
        {
            if (Camera.pixelWidth < 1f || Camera.pixelHeight < 1f) return;

            // Far enough away to be Height of the screen's height tall. The Fold's two screens
            // are about as tall as each other, so it's the same size folded or unfolded.
            // In the camera's space, in metres: x right, y up, z ahead. Its scale only changes
            // how far away it is: on screen it looks the same.
            var lens = Camera.projectionMatrix;
            float tan = 1f / lens.m11, tanAcross = 1f / lens.m00;
            float scale = Character.localScale.x, height = modelHeight * scale;
            float distance = height / (2f * tan * Height);
            float halfH = distance * tan, halfW = distance * tanAcross;
            float inset = Inset * height;
            float across = Mathf.Lerp(-halfW, halfW, Along), up = Mathf.Lerp(-halfH, halfH, Along);

            // Facing the player, as animated. Where the middle of its body goes, so that its edge
            // bones are Inset in from the side.
            var view = Camera.transform;
            Character.rotation = view.rotation * Quaternion.Euler(0f, 180f, 0f);
            var toEdge = view.InverseTransformDirection(Character.rotation * (edge - middle) * scale);
            var spot = Side switch
            {
                Edge.Right => new Vector2(halfW - inset - toEdge.x, up),
                Edge.Left => new Vector2(-halfW + inset - toEdge.x, up),
                Edge.Top => new Vector2(across, halfH - inset - toEdge.y),
                _ => new Vector2(across, -halfH + inset - toEdge.y),
            };
            Character.position = view.TransformPoint(new Vector3(spot.x, spot.y, distance)) - Character.rotation * middle * scale;
        }

        // ================================================================ fetching

        /// <summary>Whether it can go and get this item now.</summary>
        public bool CanFetch(Pickup item) => Shown && !Fetching && Jumping != null && Walking != null && walkSpeed > 0f
                                             && graph.IsValid() && item != null && item.Model != null;

        /// <summary>
        /// Goes and gets an item in AR: jumps down off the side of the screen, walks to it,
        /// puts it on its head and walks back, then goes back to the side of the screen. The
        /// item is left where it is then, for the app to put in the bag. `view` is the AR
        /// camera. Done when it's back, or when it's taken off the screen.
        /// </summary>
        public IEnumerator Fetch(Pickup item, Camera view)
        {
            if (!CanFetch(item) || view == null) yield break;
            Fetching = true;
            fetch = StartCoroutine(Fetches(item, view));
            while (Fetching) yield return null;
        }

        IEnumerator Fetches(Pickup item, Camera view)
        {
            // Seen through the AR camera from now on, so it can be on the ground in the real
            // world. While it lets go its lens changes to the AR camera's, and it's made its
            // size in the world, both without changing how it looks on screen.
            arView = view;
            ownLens = Camera.projectionMatrix;
            lensBlend = 0f;
            Camera.transform.SetParent(view.transform, false);
            Camera.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            var scale = WorldScale;
            Character.localScale = Vector3.one * scale;
            onScreen = true;
            Place();
            Play(jumping);

            // 1. The jump. It lets go of the side of the screen, then falls from there to the
            // ground as it jumps, turning upright, and lands where the jump takes it.
            while (Seconds(jumping) < takeOff)
            {
                lensBlend = takeOff > 0f ? Seconds(jumping) / takeOff : 1f;
                yield return null;
            }
            lensBlend = 1f;
            Camera.projectionMatrix = view.projectionMatrix;
            Place();
            onScreen = false;
            var fromAt = Character.position;
            var fromTurn = Character.rotation;
            var turn = Quaternion.LookRotation(Flat(fromTurn * Vector3.forward, Vector3.back), Vector3.up);
            var at = new Vector3(fromAt.x, item.transform.position.y, fromAt.z);
            // An item far off: it jumps nearer it, so it walks no more than LongestWalk.
            var gap = Flat(item.transform.position - (at + turn * jumpEnd * scale), Vector3.zero);
            var tooFar = gap.magnitude - Reach - LongestWalk;
            if (tooFar > 0f) at += gap.normalized * tooFar;
            while (Seconds(jumping) < landing)
            {
                var k = Mathf.InverseLerp(takeOff, landing, Seconds(jumping));
                var s = k * k * (3f - 2f * k);
                var pos = Vector3.Lerp(fromAt, at, s);
                pos.y = Mathf.Lerp(fromAt.y, at.y, k * k); // falling: faster and faster
                Character.SetPositionAndRotation(pos, Quaternion.Slerp(fromTurn, turn, s));
                yield return null;
            }
            Character.SetPositionAndRotation(at, turn);
            while (Seconds(jumping) < Jumping.length) yield return null;

            // 2. Walks to the item, starting from where the jump left it, facing the same way.
            var walkTurn = turn * Quaternion.Euler(0f, jumpEndYaw - walkYaw, 0f);
            Play(walking, at + turn * jumpEnd * scale - walkTurn * walkStart * scale, walkTurn);
            yield return WalkTo(() => item != null ? item.transform.position : Character.position, Reach, LongestWalk + Reach + 1f);
            if (item == null || item.Model == null)
            {
                fetch = null;
                StopFetching();
                yield break;
            }

            // 3. Picks it up: it goes up onto its head, still stepping, and the ring fades.
            carried = item.Model;
            carriedFrom = carried.position;
            carriedScale = carried.localScale;
            carriedTurn = carried.rotation;
            // How big the model is at a local scale of 1.
            carriedSize = item.ModelMetres * (carried.parent != null ? carried.parent.lossyScale.x : 1f);
            carriedAt = Time.unscaledTime;
            item.StartCoroutine(item.Lifted(GrabSeconds));
            for (var t = 0f; t < GrabSeconds; t += Time.unscaledDeltaTime) yield return null;

            // 4. Turns around and walks back to the player.
            yield return WalkTo(() => view.transform.position, BackTo, LongestWalk);

            // 5. Back by the side of the screen. The item stays where it is, for the app.
            fetch = null;
            StopFetching();
        }

        /// <summary>
        /// Walks toward a spot on the ground until it's `near` it, has walked `farthest`, or
        /// has taken too long. It turns toward the spot as it goes, on the spot when it's
        /// facing well away, and moves at the pace of its steps.
        /// </summary>
        IEnumerator WalkTo(System.Func<Vector3> where, float near, float farthest)
        {
            var scale = WorldScale;
            var speed = walkSpeed * scale;
            var forward = walkAhead;
            float walked = 0f, started = Time.unscaledTime;
            var longest = (farthest / Mathf.Max(speed, 0.01f)) + 180f / TurnSpeed + 2f;
            while (Time.unscaledTime - started < longest)
            {
                var dt = Time.unscaledDeltaTime;
                var body = Character.position + Character.rotation * walkStart * scale;
                var to = Flat(where() - body, Vector3.zero);
                if (to.magnitude <= near || walked >= farthest) yield break;
                var facing = Flat(Character.rotation * forward, Vector3.forward);
                var off = Vector3.SignedAngle(facing, to, Vector3.up);
                var turn = Mathf.Clamp(off, -TurnSpeed * dt, TurnSpeed * dt);
                Character.RotateAround(body, Vector3.up, turn);
                var step = Flat(Character.rotation * forward, Vector3.forward).normalized * (speed * Mathf.Clamp01(1f - Mathf.Abs(off) / 60f) * dt);
                Character.position += step;
                walked += step.magnitude;
                yield return null;
            }
        }

        /// <summary>Ends a fetch, wherever it's got to, and puts it back by the side of the screen.</summary>
        void StopFetching()
        {
            if (fetch != null) StopCoroutine(fetch);
            fetch = null;
            carried = null;
            arView = null;
            onScreen = false;
            Camera.transform.SetParent(transform, false);
            Camera.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            Camera.ResetProjectionMatrix();
            Fetching = false;
            if (Shown && graph.IsValid()) Hang();
        }

        /// <summary>The item on its head: going up there over GrabSeconds, then staying there, facing the way it faces.</summary>
        void Carry()
        {
            if (carried == null) return;
            var scale = WorldScale;
            var k = Mathf.Clamp01((Time.unscaledTime - carriedAt) / Mathf.Max(GrabSeconds, 0.01f));
            k = k * k * (3f - 2f * k);
            var top = head.position + Vector3.up * (headTop * scale);
            var size = CarrySize * WorldHeight / Mathf.Max(carriedSize, 0.001f);
            var facing = Flat(Character.rotation * walkAhead, Vector3.forward);
            carried.position = Vector3.Lerp(carriedFrom, top, k);
            carried.localScale = Vector3.Lerp(carriedScale, Vector3.one * size, k);
            carried.rotation = Quaternion.Slerp(carriedTurn, Quaternion.LookRotation(facing, Vector3.up), k);
        }

        // ================================================================ playing animations

        static float Seconds(AnimationClipPlayable p) => (float)p.GetTime();

        /// <summary>
        /// Starts an animation from the beginning, blending into it from the pose it's in
        /// now over CrossFade. With a root, the character moves there as it starts: the pose
        /// it blends from stays where it is in the world.
        /// </summary>
        void Play(AnimationClipPlayable next, Vector3? rootAt = null, Quaternion? rootTurn = null)
        {
            if (bones != null)
            {
                for (int i = 0; i < bones.Length; i++)
                {
                    fromPositions[i] = bones[i].localPosition;
                    fromRotations[i] = bones[i].localRotation;
                }
                var hipsAt = hips.position;
                var hipsTurn = hips.rotation;
                if (rootAt != null) Character.SetPositionAndRotation(rootAt.Value, rootTurn ?? Character.rotation);
                fromHipsPosition = Character.InverseTransformPoint(hipsAt);
                fromHipsRotation = Quaternion.Inverse(Character.rotation) * hipsTurn;
                fadeLeft = CrossFade;
            }
            else if (rootAt != null) Character.SetPositionAndRotation(rootAt.Value, rootTurn ?? Character.rotation);
            output.SetSourcePlayable(next);
            next.SetTime(0);
            next.SetTime(0);
        }

        /// <summary>After the animation has posed it: the blend from the last animation's pose, while it lasts.</summary>
        void Fade()
        {
            if (fadeLeft <= 0f || bones == null) return;
            fadeLeft -= Time.unscaledDeltaTime;
            var w = Mathf.Clamp01(fadeLeft / Mathf.Max(CrossFade, 0.01f));
            w = w * w * (3f - 2f * w);
            for (int i = 0; i < bones.Length; i++)
            {
                bones[i].localPosition = Vector3.Lerp(bones[i].localPosition, fromPositions[i], w);
                bones[i].localRotation = Quaternion.Slerp(bones[i].localRotation, fromRotations[i], w);
            }
            // The hips blend where they are relative to the character, since the two
            // animations may turn the whole body differently under it.
            hips.SetPositionAndRotation(
                Vector3.Lerp(hips.position, Character.TransformPoint(fromHipsPosition), w),
                Quaternion.Slerp(hips.rotation, Character.rotation * fromHipsRotation, w));
        }

        static Vector3 Flat(Vector3 v, Vector3 otherwise)
        {
            v.y = 0f;
            return v.sqrMagnitude > 1e-6f ? v : otherwise;
        }

        static Matrix4x4 Lerp(Matrix4x4 a, Matrix4x4 b, float k)
        {
            var m = new Matrix4x4();
            for (int i = 0; i < 16; i++) m[i] = Mathf.Lerp(a[i], b[i], k);
            return m;
        }
    }
}
