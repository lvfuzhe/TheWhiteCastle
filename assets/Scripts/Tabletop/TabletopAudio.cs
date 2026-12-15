using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public enum TableSound { Button, Deal, Card, Worker, DiePlace, Roll }

[DisallowMultipleComponent]
public sealed class TabletopAudio : MonoBehaviour
{
    private const string Preference = "Tabletop.SoundEnabled";
    private AudioSource[] sources;
    private double[] nextAllowed;
    private bool soundEnabled;
    private bool paused;
    private int actionFrame = -1;

    private void Awake()
    {
        if (FindObjectOfType<AudioListener>() == null) gameObject.AddComponent<AudioListener>();
        soundEnabled = PlayerPrefs.GetInt(Preference, 1) != 0;
        var cues = (TableSound[])Enum.GetValues(typeof(TableSound));
        sources = new AudioSource[cues.Length];
        nextAllowed = new double[cues.Length];
        foreach (var cue in cues)
        {
            var path = "TabletopSounds/" + cue;
            var source = gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0f;
            source.clip = Resources.Load<AudioClip>(path);
            if (source.clip == null) Debug.LogWarning("Missing sound: " + path);
            else if (source.clip.loadState == AudioDataLoadState.Unloaded) source.clip.LoadAudioData();
            sources[(int)cue] = source;
        }
    }

    public void Click()
    {
        if (actionFrame != Time.frameCount) Play(TableSound.Button);
    }

    public void Play(TableSound cue)
    {
        if (!soundEnabled || paused || !Application.isFocused || !isActiveAndEnabled) return;
        if (cue != TableSound.Button) actionFrame = Time.frameCount;
        int index = (int)cue;
        var source = sources[index];
        double now = Time.unscaledTimeAsDouble;
        if (source.clip == null || now < nextAllowed[index]) return;
        // Merge rapid impacts without allocating a voice per piece or touching the game's RNG.
        nextAllowed[index] = now + (cue == TableSound.Button ? .055 : .105);
        source.Play();
    }

    public void StopAll()
    {
        foreach (var source in sources) if (source != null) source.Stop();
        Array.Clear(nextAllowed, 0, nextAllowed.Length);
    }

    private void OnApplicationFocus(bool focused) { if (!focused) StopAll(); }
    private void OnApplicationPause(bool value) { paused = value; if (paused) StopAll(); }

    public void AddToggle(RectTransform row, TMP_Text label)
    {
        row.name = "SettingsSound";
        var toggle = row.gameObject.AddComponent<Toggle>();
        toggle.targetGraphic = row.GetComponent<Graphic>();
        toggle.targetGraphic.raycastTarget = true;
        toggle.SetIsOnWithoutNotify(soundEnabled);
        label.raycastTarget = false;
        label.rectTransform.anchorMin = Vector2.zero;
        label.rectTransform.anchorMax = new Vector2(.72f, 1f);
        label.rectTransform.offsetMin = label.rectTransform.offsetMax = Vector2.zero;

        var track = new GameObject("Track", typeof(Image)).GetComponent<Image>();
        track.rectTransform.SetParent(row, false);
        track.raycastTarget = false;
        track.rectTransform.anchorMin = new Vector2(.66f, .25f);
        track.rectTransform.anchorMax = new Vector2(.86f, .75f);
        track.rectTransform.sizeDelta = Vector2.zero;
        var thumb = new GameObject("Thumb", typeof(Image)).GetComponent<Image>();
        thumb.rectTransform.SetParent(track.transform, false);
        thumb.raycastTarget = false;
        void Draw(bool on)
        {
            label.text = on ? "音效  开" : "音效  关";
            track.color = on ? new Color(.08f, .66f, .48f) : new Color(.4f, .41f, .43f);
            thumb.rectTransform.anchorMin = new Vector2(on ? .55f : .05f, .1f);
            thumb.rectTransform.anchorMax = new Vector2(on ? .95f : .45f, .9f);
            thumb.rectTransform.sizeDelta = Vector2.zero;
        }
        Draw(soundEnabled);
        toggle.onValueChanged.AddListener(on =>
        {
            soundEnabled = on;
            if (on) Click(); else StopAll();
            Draw(on);
            PlayerPrefs.SetInt(Preference, on ? 1 : 0);
            PlayerPrefs.Save();
        });
    }
}
