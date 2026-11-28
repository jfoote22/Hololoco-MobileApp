// The companion: a little character (the monkey, for now) that lives around the edges of
// the screen while the player is in AR: on a drop, scanning for one, or looking at an item
// from the bag. It stays off the map and its pages. It has its own camera, which draws only
// the companion (layer 10) over the camera view and under the app's UI. The app shows and
// hides it with Show.
//
// All of its movement comes from its animations, made in Cascadeur, played exactly as
// made. This only puts it in its place by a side of the screen, facing the player. For now
// it plays one animation, waving, from the start each time it shows. Later it will jump
// down, walk to a drop the player taps and fetch it, and tell the player things, each with
// its own animation.
//
// The prefab is Assets/Hololoco/Companion/Monkey.prefab and its animations are in
// Assets/Hololoco/Companion/Animations. Companion.On is the player's setting, saved on the
// phone; the app has no switch for it yet.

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
        [Tooltip("Plays over and over while it's on screen, exactly as made.")]
        public AnimationClip Waving;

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

        /// <summary>Whether it's on screen now.</summary>
        public bool Shown { get; private set; }

        float modelHeight = 1f;
        Vector3 middle;   // the middle of its body, relative to the character, on average over the animation
        Vector3 edge;     // the same for the edge bones
        PlayableGraph graph;
        AnimationClipPlayable clip;
        SkinnedMeshRenderer skin;
        bool ready;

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
            if (skin != null)
            {
                modelHeight = skin.bounds.size.y;
                // The animation moves the body away from where it was modelled; keep it drawn.
                skin.updateWhenOffscreen = true;
            }
            Measure();

            var animator = Character.GetComponent<Animator>();
            if (animator == null) animator = Character.gameObject.AddComponent<Animator>();
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            if (Waving != null)
            {
                graph = PlayableGraph.Create("Companion");
                graph.SetTimeUpdateMode(DirectorUpdateMode.UnscaledGameTime);
                clip = AnimationClipPlayable.Create(graph, Waving);
                AnimationPlayableOutput.Create(graph, "Companion", animator).SetSourcePlayable(clip);
            }
            ready = true;
            // Hidden until the app shows it.
            Show(false);
        }

        /// <summary>
        /// Puts it on screen, its animation from the start, or takes it off. It shows only
        /// while the player has it switched on (On).
        /// </summary>
        public void Show(bool show)
        {
            if (!ready) return;
            show &= On;
            if (show == Shown && show == Camera.enabled) return;
            Shown = show;
            Camera.enabled = show;
            if (skin != null) skin.enabled = show;
            if (!graph.IsValid()) return;
            if (show)
            {
                // SetTime twice so the clip starts clean, with no jump from where it stopped.
                clip.SetTime(0);
                clip.SetTime(0);
                graph.Play();
                Place();
            }
            else graph.Stop();
        }

        void OnDestroy()
        {
            if (graph.IsValid()) graph.Destroy();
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

        // Every frame, since the screen changes size when the phone folds or unfolds.
        void LateUpdate()
        {
            if (Shown) Place();
        }

        /// <summary>Puts it by its side of the screen, at its size, facing the player.</summary>
        public void Place()
        {
            float w = Camera.pixelWidth, h = Camera.pixelHeight;
            if (w < 1f || h < 1f) return;

            // Far enough away to be Height of the screen's height tall. The Fold's two screens
            // are about as tall as each other, so it's the same size folded or unfolded.
            // In the camera's space, in metres: x right, y up, z ahead.
            float tan = Mathf.Tan(Camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float distance = modelHeight / (2f * tan * Height);
            float halfH = distance * tan, halfW = halfH * w / h;
            float inset = Inset * modelHeight;
            float across = Mathf.Lerp(-halfW, halfW, Along), up = Mathf.Lerp(-halfH, halfH, Along);

            // Facing the player, as animated. Where the middle of its body goes, so that its edge
            // bones are Inset in from the side.
            var view = Camera.transform;
            Character.rotation = view.rotation * Quaternion.Euler(0f, 180f, 0f);
            var toEdge = view.InverseTransformDirection(Character.rotation * (edge - middle));
            var spot = Side switch
            {
                Edge.Right => new Vector2(halfW - inset - toEdge.x, up),
                Edge.Left => new Vector2(-halfW + inset - toEdge.x, up),
                Edge.Top => new Vector2(across, halfH - inset - toEdge.y),
                _ => new Vector2(across, -halfH + inset - toEdge.y),
            };
            Character.position = view.TransformPoint(new Vector3(spot.x, spot.y, distance)) - Character.rotation * middle;
        }
    }
}
