// After Unity writes the Xcode project: what the iPhone app needs that Player Settings can't
// say. The reasons iOS shows when asking for location (all the time, for nearby alerts),
// the camera and saving photos; the background refresh for new deals; no non-exempt
// encryption (it only uses HTTPS); and the frameworks Plugins/iOS/HololocoNative.mm uses.

#if UNITY_IOS
using System.IO;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditor.iOS.Xcode;

public static class HololocoIosBuild
{
    [PostProcessBuild(100)]
    public static void OnPostprocessBuild(BuildTarget target, string path)
    {
        if (target != BuildTarget.iOS) return;

        var plistPath = Path.Combine(path, "Info.plist");
        var plist = new PlistDocument();
        plist.ReadFromFile(plistPath);
        var root = plist.root;
        root.SetString("NSLocationWhenInUseUsageDescription",
            "Hololoco shows what's around you on the map, and checks you're really there when you collect or redeem something.");
        root.SetString("NSLocationAlwaysAndWhenInUseUsageDescription",
            "Only if you turn on nearby alerts: your phone tells you when you're close to a coupon you hold. Where you are stays on your phone.");
        root.SetString("NSCameraUsageDescription", "For AR, and for scanning a business's counter card to redeem a coupon.");
        root.SetString("NSPhotoLibraryAddUsageDescription", "To save the AR photos you take.");
        root.SetBoolean("ITSAppUsesNonExemptEncryption", false);
        var modes = root["UIBackgroundModes"] as PlistElementArray ?? root.CreateArray("UIBackgroundModes");
        if (!modes.values.Exists(v => v.AsString() == "fetch")) modes.AddString("fetch");
        var tasks = root["BGTaskSchedulerPermittedIdentifiers"] as PlistElementArray ?? root.CreateArray("BGTaskSchedulerPermittedIdentifiers");
        if (!tasks.values.Exists(v => v.AsString() == "com.hololoco.app.deals")) tasks.AddString("com.hololoco.app.deals");
        plist.WriteToFile(plistPath);

        var projectPath = PBXProject.GetPBXProjectPath(path);
        var project = new PBXProject();
        project.ReadFromFile(projectPath);
        var framework = project.GetUnityFrameworkTargetGuid();
        foreach (var name in new[] { "CoreLocation.framework", "UserNotifications.framework", "BackgroundTasks.framework" })
            project.AddFrameworkToProject(framework, name, false);
        project.WriteToFile(projectPath);
    }
}
#endif
