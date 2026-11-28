// Animations for the companion go in Assets/Hololoco/Companion/Animations, exported from
// Cascadeur as joints and animation only (the textured model is the Tripo one already in
// the project). This sets them up on import so they play on that model's rig:
//
//  - the first time a file comes in: a generic rig that keeps the file's hierarchy, so the
//    clips' bone paths (Armature/Hips/...) match the model's; no materials, cameras or
//    lights; clips loop. Change any of that in the inspector afterwards and it stays.
//  - every time: Cascadeur keys the Armature at scale 100 with the bones' positions in
//    hundredths. The model's Armature is at scale 1, and a skinned mesh grows a hundred
//    times under a scaled bone, so the scale comes out and the positions go back to metres.
//    Where everything ends up is unchanged.

using System.Linq;
using UnityEditor;
using UnityEngine;

class CompanionAnimations : AssetPostprocessor
{
    const string Folder = "Assets/Hololoco/Companion/Animations/";

    bool Ours => assetPath.StartsWith(Folder);

    void OnPreprocessModel()
    {
        if (!Ours || !assetImporter.importSettingsMissing) return;
        var model = (ModelImporter)assetImporter;
        model.animationType = ModelImporterAnimationType.Generic;
        model.avatarSetup = ModelImporterAvatarSetup.NoAvatar;
        model.preserveHierarchy = true;
        model.materialImportMode = ModelImporterMaterialImportMode.None;
        model.importCameras = false;
        model.importLights = false;
    }

    void OnPreprocessAnimation()
    {
        if (!Ours || !assetImporter.importSettingsMissing) return;
        var model = (ModelImporter)assetImporter;
        var clips = model.defaultClipAnimations;
        foreach (var clip in clips) clip.loopTime = true;
        model.clipAnimations = clips;
    }

    void OnPostprocessAnimation(GameObject root, AnimationClip clip)
    {
        if (!Ours) return;
        var bindings = AnimationUtility.GetCurveBindings(clip);
        foreach (var scaled in bindings.Where(b => b.propertyName == "m_LocalScale.x"))
        {
            float s = AnimationUtility.GetEditorCurve(clip, scaled).keys[0].value;
            if (Mathf.Abs(s - 1f) < 0.001f || !Steady(clip, scaled.path, s)) continue;

            foreach (var axis in "xyz")
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(scaled.path, scaled.type, $"m_LocalScale.{axis}"), null);
            foreach (var moved in bindings.Where(b => b.path.StartsWith(scaled.path + "/") && b.propertyName.StartsWith("m_LocalPosition.")))
            {
                var curve = AnimationUtility.GetEditorCurve(clip, moved);
                var keys = curve.keys;
                for (int i = 0; i < keys.Length; i++)
                {
                    keys[i].value *= s;
                    keys[i].inTangent *= s;
                    keys[i].outTangent *= s;
                }
                curve.keys = keys;
                AnimationUtility.SetEditorCurve(clip, moved, curve);
            }
            Debug.Log($"HOLOLOCO companion animation {clip.name}: took the scale of {s:0.##} off {scaled.path}");
        }
    }

    /// <summary>Whether a node's scale is s on all three axes for the whole clip.</summary>
    static bool Steady(AnimationClip clip, string path, float s) => "xyz".All(axis =>
    {
        var curve = AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(Transform), $"m_LocalScale.{axis}"));
        return curve != null && curve.keys.All(k => Mathf.Abs(k.value - s) <= 0.001f * Mathf.Abs(s));
    });
}
