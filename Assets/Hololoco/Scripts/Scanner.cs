// Reading a counter card's QR code with the phone's camera: the camera's picture fills the
// screen behind a square guide, and a few times a second ZXing (Plugins/ZXing) looks for a
// QR code in it. Only a Hololoco counter code is taken; anything else says so and carries on.
// The AR session is off on the map, so the camera is free.

using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using ZXing;
using ZXing.Common;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace Hololoco
{
    public static class Scanner
    {
        /// <summary>
        /// Opens the scanner over everything. Calls found(code) once with a counter code, or
        /// closed() if the person backs out.
        /// </summary>
        public static void Open(VisualElement root, string title, Action<string> found, Action closed = null)
        {
            var overlay = new VisualElement();
            overlay.AddToClassList("scanner");
            var video = new VisualElement { pickingMode = PickingMode.Ignore };
            video.AddToClassList("scanner-video");
            overlay.Add(video);
            var frame = new VisualElement { pickingMode = PickingMode.Ignore };
            frame.AddToClassList("scanner-frame");
            overlay.Add(frame);
            var top = new Label(title);
            top.AddToClassList("text");
            top.AddToClassList("scanner-title");
            overlay.Add(top);
            var hint = new Label("Point the camera at the QR code on the counter.");
            hint.AddToClassList("text");
            hint.AddToClassList("scanner-hint");
            overlay.Add(hint);
            var cancel = new Label("Cancel");
            cancel.AddToClassList("text");
            cancel.AddToClassList("action");
            cancel.AddToClassList("secondary");
            cancel.AddToClassList("scanner-cancel");
            overlay.Add(cancel);
            root.Add(overlay);

            WebCamTexture cam = null;
            RenderTexture picture = null;
            Color32[] pixels = null;
            byte[] gray = null;
            var busy = false;
            var done = false;
            // What ZXing read on its thread, picked up on Unity's.
            string decoded = null;
            var reader = new BarcodeReaderGeneric
            {
                AutoRotate = false,
                Options = new DecodingOptions { PossibleFormats = new[] { BarcodeFormat.QR_CODE }, TryHarder = true },
            };

            void Close(string code)
            {
                if (done) return;
                done = true;
                if (cam != null)
                {
                    cam.Stop();
                    UnityEngine.Object.Destroy(cam);
                }
                if (picture != null) picture.Release();
                overlay.RemoveFromHierarchy();
                if (code != null) found(code);
                else closed?.Invoke();
            }
            cancel.AddManipulator(new Clickable(() => Close(null)));

            // Sizes the picture to cover the screen, turned the way the camera reports.
            void Fit()
            {
                if (cam == null || cam.width < 32) return;
                var w = overlay.resolvedStyle.width;
                var h = overlay.resolvedStyle.height;
                if (float.IsNaN(w) || w <= 0) return;
                var angle = cam.videoRotationAngle;
                var sideways = angle % 180 != 0;
                var scale = sideways ? Mathf.Max(w / cam.height, h / cam.width) : Mathf.Max(w / cam.width, h / cam.height);
                var vw = cam.width * scale;
                var vh = cam.height * scale;
                video.style.width = vw;
                video.style.height = vh;
                video.style.left = (w - vw) / 2f;
                video.style.top = (h - vh) / 2f;
                // The camera's angle is counted clockwise; the page's rotate is clockwise too (in 3D,
                // Unity's z turns the other way, hence the usual -angle there).
                video.style.rotate = new Rotate(angle);
                video.style.scale = new Scale(new Vector3(1f, cam.videoVerticallyMirrored ? -1f : 1f, 1f));
            }

            async void Begin()
            {
                if (!await CameraAllowed())
                {
                    hint.text = "Hololoco needs the camera to read the card. Allow it in Settings, or use a code instead.";
                    return;
                }
                if (done) return;
                var device = WebCamTexture.devices.FirstOrDefault(d => !d.isFrontFacing);
                if (string.IsNullOrEmpty(device.name))
                {
                    hint.text = "This phone has no camera Hololoco can use. Use a code instead.";
                    return;
                }
                cam = new WebCamTexture(device.name, 1280, 720, 30);
                cam.Play();
            }
            Begin();

            overlay.schedule.Execute(() =>
            {
                if (done || cam == null || !cam.isPlaying || cam.width < 32) return;
                if (picture == null || picture.width != cam.width || picture.height != cam.height)
                {
                    if (picture != null) picture.Release();
                    picture = new RenderTexture(cam.width, cam.height, 0);
                    video.style.backgroundImage = new StyleBackground(Background.FromRenderTexture(picture));
                    Fit();
                }
                Graphics.Blit(cam, picture);
            }).Every(33);
            overlay.RegisterCallback<GeometryChangedEvent>(_ => Fit());

            // A few times a second: the camera's picture in grey, to ZXing on another thread.
            overlay.schedule.Execute(() =>
            {
                if (done) return;
                var text = decoded;
                if (text != null)
                {
                    decoded = null;
                    var code = Arrival.CounterCode(text);
                    if (code != null)
                    {
                        Close(code);
                        return;
                    }
                    hint.text = "That isn't a Hololoco counter card. Look for the hololoco card by the till.";
                }
                if (busy || cam == null || !cam.isPlaying || cam.width < 32) return;
                int w = cam.width, h = cam.height;
                if (pixels == null || pixels.Length != w * h)
                {
                    pixels = new Color32[w * h];
                    gray = new byte[w * h];
                }
                cam.GetPixels32(pixels);
                // Unity's rows run bottom to top: turn them over, so the code isn't mirrored.
                for (var y = 0; y < h; y++)
                {
                    var from = y * w;
                    var to = (h - 1 - y) * w;
                    for (var x = 0; x < w; x++)
                    {
                        var c = pixels[from + x];
                        gray[to + x] = (byte)((c.r * 77 + c.g * 150 + c.b * 29) >> 8);
                    }
                }
                // The buffer isn't touched again until ZXing is done with it (busy).
                busy = true;
                var frame = gray;
                Task.Run(() =>
                {
                    try
                    {
                        decoded = reader.Decode(new RGBLuminanceSource(frame, w, h, RGBLuminanceSource.BitmapFormat.Gray8))?.Text;
                    }
                    catch (Exception)
                    {
                        // Nothing readable in this frame.
                    }
                    busy = false;
                });
            }).Every(250);
        }

        static async Task<bool> CameraAllowed()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Permission.HasUserAuthorizedPermission(Permission.Camera)) return true;
            Permission.RequestUserPermission(Permission.Camera);
            for (var waited = 0f; waited < 30f; waited += 0.25f)
            {
                await Task.Delay(250);
                if (Permission.HasUserAuthorizedPermission(Permission.Camera)) return true;
            }
            return false;
#elif UNITY_IOS && !UNITY_EDITOR
            if (Application.HasUserAuthorization(UserAuthorization.WebCam)) return true;
            var ask = Application.RequestUserAuthorization(UserAuthorization.WebCam);
            while (!ask.isDone) await Task.Yield();
            return Application.HasUserAuthorization(UserAuthorization.WebCam);
#else
            await Task.Yield();
            return true;
#endif
        }
    }
}
