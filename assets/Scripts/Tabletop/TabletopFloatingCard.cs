using System;
using UnityEngine;

// A card copy that extracts from a deduction counter and retracts to it on release.
public sealed class TabletopFloatingCard : MonoBehaviour
{
    private RectTransform rect;
    private CanvasGroup canvasGroup;
    private Vector2 start;
    private Vector2 destination;
    private Vector2 retractTarget;
    private Vector3 retractStartScale;
    private float retractStartAlpha;
    private float delay;
    private float elapsed;
    private bool retracting;
    private Action completed;
    private bool finished;

    public void Configure(Vector2 from, Vector2 to, Vector2 size, float wait)
    {
        rect = GetComponent<RectTransform>();
        canvasGroup = GetComponent<CanvasGroup>();
        if (canvasGroup == null) canvasGroup = gameObject.AddComponent<CanvasGroup>();
        start = from; destination = to; delay = wait; elapsed = 0f;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = size; rect.anchoredPosition = from; rect.localScale = Vector3.one * 0.08f;
        canvasGroup.alpha = 0f;
    }

    public void RetractTo(Vector2 target, Action onComplete)
    {
        if (finished) return;
        start = rect.anchoredPosition;
        retractStartScale = rect.localScale;
        retractStartAlpha = canvasGroup.alpha;
        retracting = true; elapsed = 0f; retractTarget = target; completed = onComplete;
    }

    private void CompleteImmediately()
    {
        if (finished || !retracting) return;
        rect.anchoredPosition = retractTarget;
        canvasGroup.alpha = 0f;
        finished = true;
        completed?.Invoke();
        Destroy(gameObject);
    }

    private void Update()
    {
        if (finished || rect == null) return;
        elapsed += Time.unscaledDeltaTime * TabletopMotion.PlaybackSpeed;
        if (!retracting && elapsed < delay) return;
        var progress = Mathf.Clamp01((elapsed - (retracting ? 0f : delay)) / (retracting ? 0.24f : 0.38f));
        var smooth = progress * progress * (3f - 2f * progress);
        if (retracting)
        {
            rect.anchoredPosition = Vector2.Lerp(start, retractTarget, smooth);
            rect.localScale = Vector3.Lerp(retractStartScale, Vector3.one * 0.08f, smooth);
            canvasGroup.alpha = Mathf.Lerp(retractStartAlpha, 0f, smooth);
        }
        else
        {
            rect.anchoredPosition = Vector2.Lerp(start, destination, smooth);
            rect.localScale = Vector3.one * Mathf.Lerp(0.08f, 1f, smooth);
            canvasGroup.alpha = smooth;
        }
        if (progress < 1f) return;
        if (!retracting) return;
        finished = true;
        completed?.Invoke();
        Destroy(gameObject);
    }
}
