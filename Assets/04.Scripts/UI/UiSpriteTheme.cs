using UnityEngine;
using UnityEngine.UI;

public sealed class UiSpriteTheme : ScriptableObject
{
    [SerializeField] internal Sprite panel;
    [SerializeField] internal Sprite card;
    [SerializeField] internal Sprite bar;
    [SerializeField] internal Sprite button;
    [SerializeField] internal Sprite selectedButton;
    [SerializeField] internal Sprite squareButton;
    [SerializeField] internal Sprite roundButton;
    [SerializeField] internal Sprite selectedRoundButton;
    [SerializeField] internal Sprite slot;
    [SerializeField] internal Sprite lockedSlot;
    [SerializeField] internal Sprite selectedSlot;
    [SerializeField] internal Sprite closeIcon;
    [SerializeField] internal Sprite plusIcon;
    [SerializeField] internal Sprite minusIcon;

    private static UiSpriteTheme theme;
    internal static UiSpriteTheme Current => theme != null ? theme : theme = Resources.Load<UiSpriteTheme>("UI/UiSpriteTheme");

    internal static bool Apply(Image image, Sprite sprite, Color color, bool preserveAspect = false)
    {
        if (image == null || sprite == null) return false;
        if (image.sprite != sprite) image.sprite = sprite;
        image.type = sprite.border == Vector4.zero ? Image.Type.Simple : Image.Type.Sliced;
        image.color = color;
        image.preserveAspect = preserveAspect;
        return true;
    }

    internal static void AddFrame(Image background, Sprite sprite)
    {
        if (background == null || sprite == null) return;
        var existing = background.transform.Find("ThemeFrame");
        var frame = existing != null
            ? existing.GetComponent<Image>()
            : new GameObject("ThemeFrame", typeof(RectTransform), typeof(Image), typeof(LayoutElement)).GetComponent<Image>();
        if (existing == null)
        {
            frame.transform.SetParent(background.transform, false);
            frame.transform.SetAsFirstSibling();
            frame.GetComponent<LayoutElement>().ignoreLayout = true;
            BottomHudLayout.Inset(frame.rectTransform, 0, 0, 0, 0);
            frame.raycastTarget = false;
        }
        Apply(frame, sprite, Color.white);
    }

    internal static void StyleButton(Image image, Color fallback, bool selected = false, bool compact = false)
    {
        var art = Current;
        var sprite = compact ? art?.squareButton : selected ? art?.selectedButton : art?.button;
        var tint = fallback == RuntimeUI.BTN_OFF ? new Color(1f, 0.58f, 0.55f) : Color.white;
        if (!Apply(image, sprite, tint) && image != null) image.color = fallback;
    }

    internal static void StyleClose(Button button)
        => StyleIcon(button, Current?.closeIcon, new Color(1f, 0.62f, 0.59f));

    internal static void StyleIcon(Button button, Sprite sprite, Color tint)
    {
        if (button == null || sprite == null) return;
        var label = button.GetComponentInChildren<TMPro.TMP_Text>(true);
        if (label == null) return;
        label.enabled = false;
        var icon = button.transform.Find("ThemeIcon")?.GetComponent<Image>();
        if (icon == null)
        {
            icon = new GameObject("ThemeIcon", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            icon.transform.SetParent(button.transform, false);
        }
        icon.gameObject.SetActive(true);
        var rect = icon.rectTransform;
        rect.anchorMin = rect.anchorMax = Vector2.one * 0.5f;
        rect.sizeDelta = new Vector2(22f, 22f);
        rect.anchoredPosition = Vector2.zero;
        icon.raycastTarget = false;
        Apply(icon, sprite, tint, preserveAspect: true);
    }
}
