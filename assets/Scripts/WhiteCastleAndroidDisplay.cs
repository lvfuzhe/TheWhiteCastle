#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Collections;
using UnityEngine;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
        private bool checkingAndroidDisplay;

        private void OnApplicationFocus(bool focused)
        {
            if (focused) CheckAndroidDisplay();
        }

        private void CheckAndroidDisplay()
        {
            if (!checkingAndroidDisplay) StartCoroutine(UseAndroidDisplayResolution());
        }

        private IEnumerator UseAndroidDisplayResolution()
        {
            checkingAndroidDisplay = true;
            yield return null; // Let the Android window and landscape surface attach first.

            try
            {
                var mode = Request4KDisplayMode();
                if (mode.x > 0 && (Screen.width != mode.x || Screen.height != mode.y))
                    Screen.SetResolution(mode.x, mode.y, FullScreenMode.FullScreenWindow);
            }
            catch (AndroidJavaException error)
            {
                Debug.LogWarning("White Castle could not query the Android display: " + error.Message);
            }

            yield return new WaitForSecondsRealtime(1);
            Debug.Log($"WHITE_CASTLE_ANDROID_RENDER_SIZE: {Screen.width}x{Screen.height}");
            checkingAndroidDisplay = false;
        }

        private static Vector2Int Request4KDisplayMode()
        {
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            if (activity == null) return Vector2Int.zero;

            using var manager = activity.Call<AndroidJavaObject>("getWindowManager");
            using var display = manager.Call<AndroidJavaObject>("getDefaultDisplay");
            using var current = display.Call<AndroidJavaObject>("getMode");
            var currentSize = PhysicalModeSize(current);
            if (Is4KMode(currentSize)) return currentSize;

            Vector2Int selectedSize = Vector2Int.zero;
            int selectedId = 0;
            float closestRefresh = float.PositiveInfinity;
            var modes = display.Call<AndroidJavaObject[]>("getSupportedModes");
            try
            {
                foreach (var mode in modes)
                {
                    var size = PhysicalModeSize(mode);
                    if (!Is4KMode(size)) continue;
                    float refreshDifference = Mathf.Abs(60 - mode.Call<float>("getRefreshRate"));
                    if (refreshDifference >= closestRefresh) continue;
                    closestRefresh = refreshDifference;
                    selectedSize = size;
                    selectedId = mode.Call<int>("getModeId");
                }
            }
            finally
            {
                foreach (var mode in modes) mode.Dispose();
            }
            if (selectedId != 0) activity.Call("runOnUiThread", new AndroidJavaRunnable(() => ApplyDisplayMode(selectedId)));
            return selectedSize;
        }

        private static Vector2Int PhysicalModeSize(AndroidJavaObject mode)
        {
            int width = mode.Call<int>("getPhysicalWidth");
            int height = mode.Call<int>("getPhysicalHeight");
            return new Vector2Int(Math.Max(width, height), Math.Min(width, height));
        }

        private static bool Is4KMode(Vector2Int size) => size.y == 2160 && (size.x == 3840 || size.x == 4096);

        private static void ApplyDisplayMode(int id)
        {
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                if (activity == null) return;
                using var window = activity.Call<AndroidJavaObject>("getWindow");
                using var attributes = window.Call<AndroidJavaObject>("getAttributes");
                if (attributes.Get<int>("preferredDisplayModeId") == id) return;
                attributes.Set("preferredDisplayModeId", id);
                window.Call("setAttributes", attributes);
            }
            catch (AndroidJavaException error)
            {
                Debug.LogWarning("White Castle could not request the Android display mode: " + error.Message);
            }
        }
    }
}
#endif
