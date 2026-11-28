// Hololoco > Make Pickup Prefabs: makes the AR pickup prefabs, their parts and the
// catalog in Assets/Hololoco/Pickups. It only makes what's missing, so prefabs you've
// edited are never overwritten. Delete one and run it again to get the original back.
//
//   Pickup.prefab                     the base: model slot, ring, beam, sparkles (off), settings
//   Offer Common / Uncommon / Rare,   variants of the base, one per kind and rarity
//   Message, Object, Event
//   Gem.prefab                        a crystal that variants can reveal their model from
//   Parts/                            the meshes, textures and materials they use
//   Resources/Pickup Catalog.asset    which variant each drop gets
//
// HololocoSetup.Configure runs it too, so a fresh checkout still builds.

using System;
using System.Collections.Generic;
using System.IO;
using Hololoco;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

public static class PickupPrefabs
{
    const string Folder = "Assets/Hololoco/Pickups";
    const string Parts = Folder + "/Parts";
    public const string CatalogPath = Folder + "/Resources/" + PickupCatalog.ResourceName + ".asset";

    const float SrcAlpha = (float)BlendMode.SrcAlpha, One = (float)BlendMode.One, OneMinusSrcAlpha = (float)BlendMode.OneMinusSrcAlpha;

    /// <summary>The variants: a name, how it differs from the base, and the catalog rule that picks it.</summary>
    static readonly (string Name, PickupCatalog.Kind Kind, PickupCatalog.Rarity Rarity, PickupCatalog.Source Source, Action<Pickup> Tune)[] Variants =
    {
        // Found events are message drops, so their rule has to come before Message's.
        ("Event", PickupCatalog.Kind.Any, PickupCatalog.Rarity.Any, PickupCatalog.Source.FoundEvent, p => p.ModelSize = 0.45f),
        ("Offer Rare", PickupCatalog.Kind.Offer, PickupCatalog.Rarity.Rare, PickupCatalog.Source.Any, p =>
        {
            p.ModelSpin = 30f;
            p.RingBreath = 0.07f;
            p.PopOvershoot = 0.35f;
            Record(p);
            if (p.Beam != null)
            {
                p.Beam.transform.localScale = new Vector3(0.36f, 6f, 1f);
                Record(p.Beam.transform);
            }
            Sparkle(p, 14f, 0.035f, 0.07f);
        }),
        ("Offer Uncommon", PickupCatalog.Kind.Offer, PickupCatalog.Rarity.Uncommon, PickupCatalog.Source.Any, p => Sparkle(p, 6f, 0.025f, 0.05f)),
        ("Offer Common", PickupCatalog.Kind.Offer, PickupCatalog.Rarity.Common, PickupCatalog.Source.Any, null),
        ("Message", PickupCatalog.Kind.Message, PickupCatalog.Rarity.Any, PickupCatalog.Source.Any, p => p.ModelSize = 0.45f),
        ("Object", PickupCatalog.Kind.Object, PickupCatalog.Rarity.Any, PickupCatalog.Source.Any, p => p.UseDropSize = true),
    };

    [MenuItem("Hololoco/Make Pickup Prefabs")]
    public static void Make()
    {
        var made = new List<string>();
        Folders(Folder, Parts, Folder + "/Resources");

        var glow = Shader.Find("Hololoco/Glow");
        if (glow == null)
        {
            Debug.LogError("HOLOLOCO pickups: the Hololoco/Glow shader is missing");
            return;
        }
        var ringTexture = Texture("Ring", 256, 256, RingAlpha, made);
        var beamTexture = Texture("Beam", 16, 64, BeamAlpha, made);
        var sparkleTexture = Texture("Sparkle", 32, 32, SparkleAlpha, made);
        var ground = MeshAsset("Ground Quad", GroundQuad, made);
        var upright = MeshAsset("Beam Quad", BeamQuad, made);
        var crystal = MeshAsset("Gem", () => Object.Instantiate(Gem.CrystalMesh()), made);
        var ringMaterial = MaterialAsset("Ring", glow, ringTexture, OneMinusSrcAlpha, made);
        var beamMaterial = MaterialAsset("Beam", glow, beamTexture, One, made);
        // Painted over, not added: added light vanishes against a bright street.
        var sparkleMaterial = MaterialAsset("Sparkle", glow, sparkleTexture, OneMinusSrcAlpha, made);

        var stage = EditorSceneManager.NewPreviewScene();
        try
        {
            var basePickup = PrefabAsset<Pickup>(Folder + "/Pickup.prefab", made, () => BuildBase(stage, ground, upright, ringMaterial, beamMaterial, sparkleMaterial));
            PrefabAsset<Gem>(Folder + "/Gem.prefab", made, () => BuildGem(stage, crystal));

            var prefabs = new Dictionary<string, Pickup>();
            foreach (var v in Variants)
                prefabs[v.Name] = PrefabAsset<Pickup>($"{Folder}/{v.Name}.prefab", made, () =>
                {
                    var instance = (GameObject)PrefabUtility.InstantiatePrefab(basePickup.gameObject, stage);
                    instance.name = v.Name;
                    var pickup = instance.GetComponent<Pickup>();
                    if (v.Tune != null)
                    {
                        v.Tune(pickup);
                        Record(pickup);
                    }
                    return instance;
                });

            if (AssetDatabase.LoadAssetAtPath<PickupCatalog>(CatalogPath) == null)
            {
                var catalog = ScriptableObject.CreateInstance<PickupCatalog>();
                var rules = new List<PickupCatalog.Rule>();
                foreach (var v in Variants)
                    rules.Add(new PickupCatalog.Rule { Name = v.Name, Kind = v.Kind, Rarity = v.Rarity, Source = v.Source, Prefab = prefabs[v.Name] });
                catalog.Rules = rules.ToArray();
                catalog.Fallback = basePickup;
                AssetDatabase.CreateAsset(catalog, CatalogPath);
                made.Add(Path.GetFileName(CatalogPath));
            }
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(stage);
        }

        AssetDatabase.SaveAssets();
        Debug.Log(made.Count == 0
            ? "HOLOLOCO pickups: everything was already there, nothing changed"
            : $"HOLOLOCO pickups: made {string.Join(", ", made)}");
    }

    // ------------------------------------------------------------------ prefabs

    /// <summary>The base pickup, at the size and timing the encounter used before there were prefabs.</summary>
    static GameObject BuildBase(Scene stage, Mesh ground, Mesh upright, Material ring, Material beam, Material sparkle)
    {
        var root = new GameObject("Pickup");
        SceneManager.MoveGameObjectToScene(root, stage);
        var pickup = root.AddComponent<Pickup>();

        var slot = new GameObject("Model Slot").transform;
        slot.SetParent(root.transform, false);
        pickup.ModelSlot = slot;

        // The ring texture's circle sits at 95% of the quad's half-width: about 0.43 m across the radius.
        var ringObject = Part("Ring", root.transform, ground, ring);
        ringObject.transform.localPosition = new Vector3(0, 0.005f, 0);
        ringObject.transform.localScale = Vector3.one * 0.9f;
        pickup.Ring = ringObject.GetComponent<Renderer>();

        var beamObject = Part("Beam", root.transform, upright, beam);
        beamObject.transform.localScale = new Vector3(0.28f, 4f, 1f);
        pickup.Beam = beamObject.GetComponent<Renderer>();

        var sparkles = Sparkles(root.transform, sparkle);
        sparkles.gameObject.SetActive(false);
        pickup.Sparkles = new[] { sparkles };
        return root;
    }

    static GameObject BuildGem(Scene stage, Mesh crystal)
    {
        var root = new GameObject("Gem");
        SceneManager.MoveGameObjectToScene(root, stage);
        var gem = root.AddComponent<Gem>();
        var body = Part("Body", root.transform, crystal, AssetDatabase.LoadAssetAtPath<Material>("Assets/Resources/Materials/Gem.mat"));
        body.transform.localScale = Vector3.one * 0.5f;
        gem.Body = body.transform;
        return root;
    }

    static GameObject Part(string name, Transform parent, Mesh mesh, Material material)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = go.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        return go;
    }

    /// <summary>Specks of light rising from the ring's edge. Tinted per drop by Pickup.Setup.</summary>
    static ParticleSystem Sparkles(Transform parent, Material material)
    {
        var go = new GameObject("Sparkles");
        go.transform.SetParent(parent, false);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.duration = 2f;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(1.6f, 2.4f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.12f, 0.3f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.025f, 0.05f);
        main.startColor = Color.white;
        main.simulationSpace = ParticleSystemSimulationSpace.Local;
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;
        main.maxParticles = 80;
        main.playOnAwake = true;

        var emission = ps.emission;
        emission.rateOverTime = 8f;

        // A cone pointing up with no spread, emitting from its rim: straight up from the ring.
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 0f;
        shape.radius = 0.4f;
        shape.radiusThickness = 0f;
        shape.rotation = new Vector3(-90f, 0f, 0f);

        var fade = ps.colorOverLifetime;
        fade.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.15f), new GradientAlphaKey(0.8f, 0.6f), new GradientAlphaKey(0f, 1f) });
        fade.color = gradient;

        var renderer = go.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = material;
        renderer.renderMode = ParticleSystemRenderMode.Billboard;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return ps;
    }

    /// <summary>For a variant: switches the sparkles on, at this many a second and this size range.</summary>
    static void Sparkle(Pickup p, float perSecond, float smallest, float largest)
    {
        foreach (var ps in p.Sparkles)
        {
            if (ps == null) continue;
            ps.gameObject.SetActive(true);
            var emission = ps.emission;
            emission.rateOverTime = perSecond;
            var main = ps.main;
            main.startSize = new ParticleSystem.MinMaxCurve(smallest, largest);
            Record(ps.gameObject);
            Record(ps);
        }
    }

    /// <summary>Changes made from code to a prefab instance only stick if they're recorded as overrides.</summary>
    static void Record(Object o)
    {
        if (PrefabUtility.IsPartOfPrefabInstance(o)) PrefabUtility.RecordPrefabInstancePropertyModifications(o);
    }

    static T PrefabAsset<T>(string path, List<string> made, Func<GameObject> build) where T : Component
    {
        var existing = AssetDatabase.LoadAssetAtPath<T>(path);
        if (existing != null) return existing;
        var go = build();
        // Saving an instance of a prefab makes a variant of it; anything else, a new prefab.
        var saved = PrefabUtility.SaveAsPrefabAsset(go, path, out var ok);
        Object.DestroyImmediate(go);
        if (!ok) throw new Exception($"HOLOLOCO pickups: couldn't save {path}");
        made.Add(Path.GetFileName(path));
        return saved.GetComponent<T>();
    }

    // ------------------------------------------------------------------ parts

    static Texture2D Texture(string name, int width, int height, Func<float, float, float> alpha, List<string> made)
    {
        var path = $"{Parts}/{name}.png";
        var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (existing != null) return existing;
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
        var pixels = new Color32[width * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            pixels[y * width + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(alpha((x + 0.5f) / width, (y + 0.5f) / height)) * 255));
        texture.SetPixels32(pixels);
        File.WriteAllBytes(path, texture.EncodeToPNG());
        Object.DestroyImmediate(texture);
        AssetDatabase.ImportAsset(path);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.textureType = TextureImporterType.Default;
        importer.alphaIsTransparency = true;
        importer.mipmapEnabled = false;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.SaveAndReimport();
        made.Add(name + ".png");
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    /// <summary>A thin ring near the edge, with soft sides (as the map's pulse rings).</summary>
    static float RingAlpha(float u, float v)
    {
        float dx = u * 2f - 1f, dy = v * 2f - 1f;
        var r = Mathf.Sqrt(dx * dx + dy * dy);
        return 1f - Mathf.Abs(r - 0.95f) / 0.03f;
    }

    /// <summary>Bright at the bottom and the middle, fading to nothing at the top and sides.</summary>
    static float BeamAlpha(float u, float v)
    {
        var across = 1f - Mathf.Pow(Mathf.Abs(u * 2f - 1f), 2f);
        var up = Mathf.Pow(1f - v, 1.6f);
        return across * up;
    }

    /// <summary>A soft round speck.</summary>
    static float SparkleAlpha(float u, float v)
    {
        float dx = u * 2f - 1f, dy = v * 2f - 1f;
        var r = Mathf.Clamp01(Mathf.Sqrt(dx * dx + dy * dy));
        return Mathf.Pow(1f - r, 2f);
    }

    static Mesh MeshAsset(string name, Func<Mesh> build, List<string> made)
    {
        var path = $"{Parts}/{name}.asset";
        var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing != null) return existing;
        var mesh = build();
        mesh.name = name;
        AssetDatabase.CreateAsset(mesh, path);
        made.Add(name + ".asset");
        return mesh;
    }

    /// <summary>1 × 1 m, flat on the ground, centred.</summary>
    static Mesh GroundQuad() => Quad(new[] { new Vector3(-0.5f, 0, -0.5f), new Vector3(-0.5f, 0, 0.5f), new Vector3(0.5f, 0, 0.5f), new Vector3(0.5f, 0, -0.5f) });

    /// <summary>1 × 1 m, upright, standing on its bottom edge.</summary>
    static Mesh BeamQuad() => Quad(new[] { new Vector3(-0.5f, 0, 0), new Vector3(-0.5f, 1, 0), new Vector3(0.5f, 1, 0), new Vector3(0.5f, 0, 0) });

    static Mesh Quad(Vector3[] corners)
    {
        var mesh = new Mesh();
        mesh.SetVertices(corners);
        mesh.SetUVs(0, new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) });
        mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    static Material MaterialAsset(string name, Shader shader, Texture texture, float destinationBlend, List<string> made)
    {
        var path = $"{Parts}/{name}.mat";
        var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (existing != null) return existing;
        var material = new Material(shader) { name = name, mainTexture = texture };
        material.SetColor("_Color", Color.white);
        material.SetFloat("_SrcBlend", SrcAlpha);
        material.SetFloat("_DstBlend", destinationBlend);
        AssetDatabase.CreateAsset(material, path);
        made.Add(name + ".mat");
        return material;
    }

    static void Folders(params string[] paths)
    {
        foreach (var path in paths)
        {
            if (AssetDatabase.IsValidFolder(path)) continue;
            var parent = Path.GetDirectoryName(path)!.Replace('\\', '/');
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }
    }
}
