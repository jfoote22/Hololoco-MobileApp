// What a drop looks like in AR around its own 3D model: the ring on the ground, the beam
// that marks it from afar, sparkles, and how it appears, gets taken and goes away.
//
// Each kind and rarity has a prefab in Assets/Hololoco/Pickups, all variants of
// Pickup.prefab, and PickupCatalog says which one a drop gets. The model itself is the
// drop's GLB (a ready-made object or the business's upload), loaded into ModelSlot when
// it's shown, so prefabs never hold a drop's model.
//
// Colours come from the current skin (the rarity colour for offers, else the message or
// object colour), so the materials are white and get tinted here at runtime.

using System.Collections;
using UnityEngine;

namespace Hololoco
{
    public class Pickup : MonoBehaviour
    {
        [Header("Parts")]
        [Tooltip("The drop's model is loaded under this. Move it to lift the model off the ring.")]
        public Transform ModelSlot;
        [Tooltip("A flat ring on the ground, tinted with the drop's colour.")]
        public Renderer Ring;
        [Tooltip("A column of light that faces the player and shows only from a distance. Optional.")]
        public Renderer Beam;
        [Tooltip("Tinted with the drop's colour. Optional; switch their objects off for none.")]
        public ParticleSystem[] Sparkles = new ParticleSystem[0];
        [Tooltip("Optional. A gem that shows while the model loads, then breaks open to reveal it. Drag in Gem.prefab.")]
        public Gem RevealGem;

        [Header("Model size (metres across its widest side)")]
        public float ModelSize = 0.55f;
        [Tooltip("Size it from the drop's own placed size instead: size × factor, kept within the range.")]
        public bool UseDropSize;
        public float DropSizeFactor = 0.5f;
        public Vector2 DropSizeRange = new(0.5f, 1.4f);

        [Header("Motion")]
        [Tooltip("Degrees per second.")]
        public float ModelSpin = 20f;
        [Tooltip("Metres up and down. 0 for none.")]
        public float ModelBob;
        [Tooltip("How much the ring grows and shrinks, as a fraction of its size.")]
        public float RingBreath = 0.04f;
        public float RingBreathSpeed = 2f;

        [Header("Beam")]
        [Tooltip("Hidden when the player is nearer than this, in metres.")]
        public float BeamFrom = 3f;
        [Tooltip("Fades in over this many metres past Beam From.")]
        public float BeamFadeOver = 3f;
        [Range(0, 1)] public float BeamStrength = 0.8f;

        [Header("Appear, take, leave (seconds)")]
        public float PopSeconds = 0.35f;
        [Tooltip("How far past full size the model swells as it pops in.")]
        public float PopOvershoot = 0.2f;
        [Tooltip("How long the reveal gem takes to break, if there is one.")]
        public float GemSeconds = 0.8f;
        public float TakeSeconds = 0.6f;
        public float LeaveSeconds = 0.45f;

        Camera viewer;
        Material ringMaterial, beamMaterial;
        Vector3 ringScale = Vector3.one;
        Color colour = Color.white;
        Transform model;
        float modelSize;
        bool going, held;
        float alpha = 1f;

        /// <summary>The drop's model, once it's loaded (for the companion to carry).</summary>
        public Transform Model => model;
        /// <summary>How big the model is drawn, in metres across its widest side.</summary>
        public float ModelMetres => modelSize;

        void Awake()
        {
            if (Ring != null) ringScale = Ring.transform.localScale;
        }

        /// <summary>Tints it for a drop. `viewer` is the AR camera, which the beam turns to face.</summary>
        public void Setup(DropInfo drop, Camera viewer)
        {
            this.viewer = viewer;
            colour = Gem.ColourFor(drop);
            if (Ring != null)
            {
                ringMaterial = Ring.material;
                ringMaterial.SetColor("_Color", colour);
            }
            if (Beam != null)
            {
                beamMaterial = Beam.material;
                beamMaterial.SetColor("_Color", WithAlpha(colour, 0f));
            }
            foreach (var sparkles in Sparkles)
            {
                if (sparkles == null) continue;
                var main = sparkles.main;
                main.startColor = WithAlpha(colour, 1f);
                sparkles.Clear();
                if (sparkles.gameObject.activeInHierarchy) sparkles.Play();
            }
        }

        /// <summary>
        /// For Scan, a pin that's out of reach: only its beam shows (no model, ring or
        /// sparkles), and anywhere on the beam can be tapped. Call after Setup.
        /// </summary>
        public void AsBeam()
        {
            if (Ring != null) Ring.enabled = false;
            foreach (var sparkles in Sparkles)
                if (sparkles != null) sparkles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            if (Beam != null) Beam.gameObject.SetActive(true);
            var height = Beam != null ? Mathf.Max(Beam.bounds.max.y - transform.position.y, 2f) : 3f;
            var box = gameObject.AddComponent<BoxCollider>();
            box.center = new Vector3(0f, height / 2f, 0f);
            box.size = new Vector3(2f, height, 2f);
        }

        /// <summary>How big the drop's model is drawn, in metres.</summary>
        public float SizeFor(DropInfo drop) => UseDropSize
            ? Mathf.Clamp(drop.Size * DropSizeFactor, DropSizeRange.x, DropSizeRange.y)
            : ModelSize;

        /// <summary>Loads the drop's model into the slot (behind the gem, if there is one) and pops it in.</summary>
        public IEnumerator Reveal(DropInfo drop)
        {
            var slot = ModelSlot != null ? ModelSlot : transform;
            var holder = new GameObject("item") { layer = slot.gameObject.layer }.transform;
            holder.SetParent(slot, false);
            model = holder;
            modelSize = SizeFor(drop);

            Gem gem = null;
            if (RevealGem != null)
            {
                gem = Instantiate(RevealGem, slot, false);
                gem.Setup(drop);
            }

            var task = Models.LoadInto(Models.UrlFor(drop.Json), holder, modelSize, holder.gameObject.layer);
            while (!task.IsCompleted) yield return null;
            if (this == null || holder == null) yield break;
            Debug.Log($"HOLOLOCO AR model {(task.Result > 0 ? $"loaded, {task.Result:0.00} m tall" : "failed")}");

            // Something to tap: a box around the model.
            var height = Mathf.Max(task.Result, 0.2f);
            var box = holder.gameObject.AddComponent<BoxCollider>();
            box.center = new Vector3(0, height / 2f, 0);
            box.size = new Vector3(modelSize, height, modelSize);

            if (gem != null)
            {
                holder.localScale = Vector3.zero;
                yield return gem.Dissolve(GemSeconds, true);
                if (this == null || holder == null) yield break;
            }

            for (var t = 0f; t < PopSeconds && holder != null; t += Time.deltaTime)
            {
                var k = t / PopSeconds;
                holder.localScale = Vector3.one * (1f + Mathf.Sin(k * Mathf.PI) * PopOvershoot) * k;
                yield return null;
            }
            if (holder != null) holder.localScale = Vector3.one;
        }

        /// <summary>Taken: the model shrinks toward the camera, into the bag, and the ring fades.</summary>
        public IEnumerator Take()
        {
            going = true;
            if (model != null && viewer != null)
            {
                var start = model.position;
                var startScale = model.localScale;
                for (var t = 0f; t < TakeSeconds && model != null; t += Time.deltaTime)
                {
                    var k = t / TakeSeconds;
                    model.position = Vector3.Lerp(start, viewer.transform.position + Vector3.down * 0.3f, k * k);
                    model.localScale = startScale * (1 - k);
                    Fade(1 - k);
                    yield return null;
                }
                if (model != null) Destroy(model.gameObject);
                model = null;
            }
            Fade(0);
        }

        /// <summary>
        /// The companion has picked it up and moves the model now: it stops spinning and
        /// bobbing, can't be tapped, and the ring, beam and sparkles fade. Take still puts it
        /// in the bag afterwards.
        /// </summary>
        public IEnumerator Lifted(float seconds)
        {
            going = held = true;
            if (model != null)
                foreach (var c in model.GetComponentsInChildren<Collider>()) c.enabled = false;
            for (var t = 0f; t < seconds; t += Time.deltaTime)
            {
                Fade(1 - t / seconds);
                yield return null;
            }
            Fade(0);
        }

        /// <summary>Left where it is: the model sinks into its ring and fades away.</summary>
        public IEnumerator Leave()
        {
            going = true;
            if (model != null)
            {
                var startScale = model.localScale;
                for (var t = 0f; t < LeaveSeconds && model != null; t += Time.deltaTime)
                {
                    var k = t / LeaveSeconds;
                    model.localScale = startScale * (1 - k);
                    Fade(1 - k);
                    yield return null;
                }
            }
            Fade(0);
        }

        void Fade(float alpha)
        {
            // Only ever fainter: once lifted and faded, taking it doesn't bring the ring back.
            alpha = this.alpha = Mathf.Min(alpha, this.alpha);
            if (ringMaterial != null) ringMaterial.SetColor("_Color", WithAlpha(colour, alpha));
            if (alpha >= 1f) return;
            if (Beam != null) Beam.gameObject.SetActive(false);
            foreach (var sparkles in Sparkles)
                if (sparkles != null && sparkles.isEmitting) sparkles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        }

        void Update()
        {
            if (model != null && !held)
            {
                model.Rotate(Vector3.up, ModelSpin * Time.deltaTime, Space.Self);
                if (!going && ModelBob > 0f) model.localPosition = Vector3.up * (Mathf.Sin(Time.time * 2f) * ModelBob);
            }
            // A slow breath on the ring so it reads as a marker, not a sticker.
            if (Ring != null) Ring.transform.localScale = ringScale * (1f + Mathf.Sin(Time.time * RingBreathSpeed) * RingBreath);
            // The beam turns to face the camera, and shows only from a few metres away.
            if (Beam != null && beamMaterial != null && viewer != null && Beam.gameObject.activeSelf)
            {
                var toCamera = Vector3.ProjectOnPlane(Beam.transform.position - viewer.transform.position, Vector3.up);
                if (toCamera.sqrMagnitude > 0.01f) Beam.transform.rotation = Quaternion.LookRotation(toCamera.normalized, Vector3.up);
                var strength = Mathf.Clamp01((toCamera.magnitude - BeamFrom) / Mathf.Max(BeamFadeOver, 0.01f)) * BeamStrength;
                beamMaterial.SetColor("_Color", WithAlpha(colour, strength));
            }
        }

        void OnDestroy()
        {
            if (ringMaterial != null) Destroy(ringMaterial);
            if (beamMaterial != null) Destroy(beamMaterial);
        }

        static Color WithAlpha(Color c, float a) => new(c.r, c.g, c.b, a);
    }
}
