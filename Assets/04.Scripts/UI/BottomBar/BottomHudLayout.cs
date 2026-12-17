using TMPro;
using UnityEngine;
using UnityEngine.UI;

internal static class BottomHudLayout
{
    internal const float Left = 22f;
    internal const float Bottom = 18f;
    internal const float PanelBottom = 112f;
    internal const float PanelWidth = 960f;
    internal const float PanelHeight = 570f;
    internal const float CommandHeight = 82f;

    internal static readonly Color PanelColor = new(0.105f, 0.145f, 0.19f);
    internal static readonly Color BorderColor = new(0.24f, 0.33f, 0.4f);
    internal static readonly Color ButtonColor = new(0.18f, 0.24f, 0.29f);
    internal static readonly Color SelectedColor = new(0.16f, 0.37f, 0.42f);
    internal static readonly Color TextColor = new(0.9f, 0.94f, 0.96f);
    internal static readonly Color CloseColor = new(1f, 0.38f, 0.36f);

    private static Sprite circle;
    private static Sprite card;

    internal static void Place(RectTransform rect, Vector2 anchor, Vector2 pivot, Vector2 position, Vector2 size)
    {
        rect.anchorMin = rect.anchorMax = anchor;
        rect.pivot = pivot;
        rect.sizeDelta = size;
        rect.anchoredPosition = position;
    }

    internal static void Inset(RectTransform rect, float left, float bottom, float right, float top)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(left, bottom);
        rect.offsetMax = new Vector2(-right, -top);
    }

    internal static void DockPanel(RectTransform rect)
    {
        Dock(rect, PanelBottom, new Vector2(PanelWidth, PanelHeight));
        if (rect.TryGetComponent(out Image bg))
        {
            bg.color = PanelColor;
            UiSpriteTheme.AddFrame(bg, UiSpriteTheme.Current?.panel);
        }
    }

    internal static void Dock(RectTransform rect, float bottom, Vector2 size)
    {
        float scale = rect.parent is RectTransform canvas && canvas.rect.width > 0 && canvas.rect.height > 0
            ? Mathf.Min(1f, canvas.rect.width / 1640f, canvas.rect.height / 800f) : 1f;
        rect.localScale = new Vector3(scale, scale, 1f);
        Place(rect, Vector2.zero, Vector2.zero, new Vector2(Left, bottom) * scale, size);
    }

    internal static RectTransform MakeRect(Transform parent, string name)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        return rect;
    }

    internal static Image AddImage(RectTransform rect, Color color, bool raycast = false)
    {
        if (!rect.TryGetComponent(out Image image)) image = rect.gameObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = raycast;
        return image;
    }

    internal static void StyleRoundButton(Button button, string label, float diameter, bool close = false)
    {
        if (button == null) return;
        SetRoundState(button, false);
        if (button.image.sprite == null)
        {
            if (circle == null) circle = MakeShape("HUD Circle", 24, false);
            button.image.sprite = circle;
            button.image.type = Image.Type.Simple;
        }
        var layout = button.GetComponent<LayoutElement>() ?? button.gameObject.AddComponent<LayoutElement>();
        layout.minWidth = layout.preferredWidth = layout.minHeight = layout.preferredHeight = diameter;
        layout.flexibleWidth = layout.flexibleHeight = 0;

        var text = button.GetComponentInChildren<TMP_Text>(true);
        if (text == null) text = RuntimeUI.Text(button.transform, label, 18f);
        foreach (Transform child in button.transform)
            if (child != text.transform && !text.transform.IsChildOf(child)) child.gameObject.SetActive(false);
        Inset((RectTransform)text.transform, 0, 0, 0, 0);
        text.text = label;
        text.fontSize = close ? 35f : 18f;
        text.fontStyle = FontStyles.Bold;
        text.alignment = TextAlignmentOptions.Center;
        text.color = close ? CloseColor : TextColor;
        text.raycastTarget = false;
        if (close) UiSpriteTheme.StyleClose(button);
    }

    internal static void SetRoundState(Button button, bool selected)
    {
        if (button == null || button.image == null) return;
        var theme = UiSpriteTheme.Current;
        var sprite = selected ? theme?.selectedRoundButton : theme?.roundButton;
        if (!UiSpriteTheme.Apply(button.image, sprite, Color.white, preserveAspect: true))
            button.image.color = selected ? SelectedColor : ButtonColor;
    }

    internal static void StyleCard(Image image)
    {
        if (UiSpriteTheme.Apply(image, UiSpriteTheme.Current?.card, Color.white)) return;
        if (card == null) card = MakeShape("HUD Rounded Card", 11, true);
        image.sprite = card;
        image.type = Image.Type.Sliced;
    }

    private static Sprite MakeShape(string name, int radius, bool sliced)
    {
        const int size = 48;
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = Mathf.Max(0, Mathf.Abs(x + 0.5f - size * 0.5f) - (size * 0.5f - radius));
            float dy = Mathf.Max(0, Mathf.Abs(y + 0.5f - size * 0.5f) - (size * 0.5f - radius));
            byte alpha = (byte)Mathf.RoundToInt(255 * Mathf.Clamp01(radius + 0.25f - Mathf.Sqrt(dx * dx + dy * dy)));
            pixels[y * size + x] = new Color32(255, 255, 255, alpha);
        }

        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = name };
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        var sprite = Sprite.Create(texture, new Rect(0, 0, size, size), Vector2.one * 0.5f,
            100, 0, SpriteMeshType.FullRect, sliced ? Vector4.one * radius : Vector4.zero);
        sprite.name = name;
        return sprite;
    }
}
