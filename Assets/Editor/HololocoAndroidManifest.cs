// Adds what Hololoco needs to the Android manifest Unity generates, after it's generated:
//
//   * permissions for nearby alerts while the app is closed (notifications, location in the
//     background) and the receiver that hears walking into a watched place;
//   * the deep links a counter card's QR code opens: hololoco://c/<code> and
//     https://www.hololoco.com/c/<code> (verified with the site's assetlinks.json).
//
// Editing the generated manifest keeps Unity's own entries (ARCore's, the activity) as they
// are, so there's no hand-kept copy of the whole manifest to fall out of date.

using System.IO;
using System.Xml;
using UnityEditor.Android;

public class HololocoAndroidManifest : IPostGenerateGradleAndroidProject
{
    const string Android = "http://schemas.android.com/apk/res/android";

    public int callbackOrder => 10;

    public void OnPostGenerateGradleAndroidProject(string unityLibraryPath)
    {
        var path = Path.Combine(unityLibraryPath, "src", "main", "AndroidManifest.xml");
        var doc = new XmlDocument();
        doc.Load(path);
        var manifest = doc.DocumentElement;
        var application = (XmlElement)manifest.SelectSingleNode("application");

        foreach (var permission in new[]
                 {
                     "android.permission.POST_NOTIFICATIONS",
                     "android.permission.ACCESS_BACKGROUND_LOCATION",
                 })
            Permission(doc, manifest, permission);

        // The receiver for walking into a place where you hold a coupon.
        if (application.SelectSingleNode("receiver[@*[local-name()='name']='com.hololoco.plugin.HololocoAlerts$GeofenceReceiver']") == null)
        {
            var receiver = doc.CreateElement("receiver");
            receiver.SetAttribute("name", Android, "com.hololoco.plugin.HololocoAlerts$GeofenceReceiver");
            receiver.SetAttribute("exported", Android, "false");
            application.AppendChild(receiver);
        }

        // Counter cards' links open the app.
        foreach (XmlElement activity in application.SelectNodes("activity"))
        {
            if (activity.SelectSingleNode("intent-filter/category[@*[local-name()='name']='android.intent.category.LAUNCHER']") == null) continue;
            if (activity.SelectSingleNode("intent-filter/data[@*[local-name()='scheme']='hololoco']") != null) break;
            activity.AppendChild(LinkFilter(doc, autoVerify: false, ("scheme", "hololoco"), ("host", "c")));
            activity.AppendChild(LinkFilter(doc, autoVerify: true, ("scheme", "https"), ("host", "www.hololoco.com"), ("pathPrefix", "/c/")));
            activity.AppendChild(LinkFilter(doc, autoVerify: true, ("scheme", "https"), ("host", "hololoco.com"), ("pathPrefix", "/c/")));
            // Lyte: a friend's share link opens the map on that deal.
            activity.AppendChild(LinkFilter(doc, autoVerify: false, ("scheme", "hololoco"), ("host", "s")));
            activity.AppendChild(LinkFilter(doc, autoVerify: true, ("scheme", "https"), ("host", "www.hololoco.com"), ("pathPrefix", "/s/")));
            activity.AppendChild(LinkFilter(doc, autoVerify: true, ("scheme", "https"), ("host", "hololoco.com"), ("pathPrefix", "/s/")));
            break;
        }
        doc.Save(path);
    }

    static void Permission(XmlDocument doc, XmlElement manifest, string name)
    {
        if (manifest.SelectSingleNode($"uses-permission[@*[local-name()='name']='{name}']") != null) return;
        var element = doc.CreateElement("uses-permission");
        element.SetAttribute("name", Android, name);
        manifest.AppendChild(element);
    }

    static XmlElement LinkFilter(XmlDocument doc, bool autoVerify, params (string key, string value)[] data)
    {
        var filter = doc.CreateElement("intent-filter");
        if (autoVerify) filter.SetAttribute("autoVerify", Android, "true");
        var action = doc.CreateElement("action");
        action.SetAttribute("name", Android, "android.intent.action.VIEW");
        filter.AppendChild(action);
        foreach (var category in new[] { "android.intent.category.DEFAULT", "android.intent.category.BROWSABLE" })
        {
            var c = doc.CreateElement("category");
            c.SetAttribute("name", Android, category);
            filter.AppendChild(c);
        }
        var d = doc.CreateElement("data");
        foreach (var (key, value) in data) d.SetAttribute(key, Android, value);
        filter.AppendChild(d);
        return filter;
    }
}
