using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static BottomHudLayout;

public partial class ResearchTreePanel
{
    [SerializeField] private ResearchTreeConfig treeConfig;
    [SerializeField] private float nodeSpacing = 140f;

    private static readonly Color CanvasColor = new(0.05f, 0.075f, 0.11f);
    private static readonly Color Accent = new(0.39f, 0.81f, 0.74f);
    private RectTransform treeViewport;
    private RectTransform contentRoot;
    private RectTransform detailSurface;
    private ScrollRect detailScroll;
    private Texture2D gridTexture;
    private bool draggingTree;

    private Button closeButton;
    private Button startButton;
    private Button cancelButton;
    private TextMeshProUGUI nodeNameText;
    private TextMeshProUGUI nodeDescText;
    private TextMeshProUGUI costText;
    private TextMeshProUGUI effectsText;
    private TextMeshProUGUI startButtonText;
    private TextMeshProUGUI activeNodeNameText;
    private TextMeshProUGUI progressText;
    private Image progressFill;
    private GameObject noActiveResearchLabel;
    private readonly List<(CanvasGroup group, float alpha, bool interactable, bool raycasts)> hiddenHud = new();

    private void BuildLayout()
    {
        var root = (RectTransform)transform;
        Inset(root, 0, 0, 0, 0);
        AddImage(root, CanvasColor, raycast: true);
        var modalCanvas = gameObject.AddComponent<Canvas>();
        modalCanvas.overrideSorting = true;
        modalCanvas.sortingOrder = 100;
        gameObject.AddComponent<GraphicRaycaster>();

        treeViewport = MakeRect(root, "ResearchWorkspace");
        Inset(treeViewport, 0, 0, 0, 76);
        AddImage(treeViewport, CanvasColor, raycast: true);
        treeViewport.gameObject.AddComponent<RectMask2D>();
        BuildGrid(treeViewport);
        contentRoot = MakeRect(treeViewport, "ResearchNodes");
        Place(contentRoot, Vector2.one * 0.5f, Vector2.one * 0.5f, Vector2.zero, Vector2.zero);

        var header = MakeRect(root, "ResearchHeader");
        header.anchorMin = new Vector2(0, 1);
        header.anchorMax = Vector2.one;
        header.offsetMin = new Vector2(0, -76);
        header.offsetMax = Vector2.zero;
        UiSpriteTheme.AddFrame(AddImage(header, PanelColor, raycast: true), UiSpriteTheme.Current?.bar);
        var edge = MakeRect(header, "HeaderRule");
        edge.anchorMin = Vector2.zero;
        edge.anchorMax = Vector2.right;
        edge.offsetMin = Vector2.zero;
        edge.offsetMax = new Vector2(0, 2);
        AddImage(edge, BorderColor);

        var title = Label(header, "연구", 31);
        title.fontStyle = FontStyles.Bold;
        Place((RectTransform)title.transform, Vector2.up, Vector2.up, new Vector2(28, -9), new Vector2(140, 52));
        var hint = Label(header, "드래그 이동  ·  휠 확대/축소", 16);
        hint.color = RuntimeUI.DIM;
        Place((RectTransform)hint.transform, Vector2.one, Vector2.one, new Vector2(-88, -17), new Vector2(230, 39));
        closeButton = ButtonAt(header, "CloseBtn", "×", Vector2.one, new Vector2(-20, -15), new Vector2(50, 43), ButtonColor);
        var closeLabel = closeButton.GetComponentInChildren<TMP_Text>();
        closeLabel.fontSize = 32;
        closeLabel.color = CloseColor;
        UiSpriteTheme.StyleClose(closeButton);

        BuildResearchProgress(header);
        BuildNodeDetail(root);
    }

    private void BuildResearchProgress(RectTransform header)
    {
        var group = MakeRect(header, "ResearchProgress");
        Place(group, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -10), new Vector2(465, 56));
        activeNodeNameText = Label(group, "", 17);
        Place(activeNodeNameText.rectTransform, Vector2.up, Vector2.up, new Vector2(0, 0), new Vector2(260, 29));

        var track = MakeRect(group, "ProgressBar");
        Place(track, Vector2.zero, Vector2.zero, new Vector2(0, 9), new Vector2(270, 9));
        StyleCard(AddImage(track, CanvasColor));
        var fill = MakeRect(track, "Fill");
        progressFill = AddImage(fill, Accent);
        SetProgressFill(0);

        progressText = Label(group, "", 15);
        progressText.alignment = TextAlignmentOptions.Center;
        Place(progressText.rectTransform, Vector2.up, Vector2.up, new Vector2(275, -5), new Vector2(96, 38));
        noActiveResearchLabel = Label(group, "진행 중인 연구 없음", 17).gameObject;
        Place((RectTransform)noActiveResearchLabel.transform, Vector2.up, Vector2.up, new Vector2(0, -5), new Vector2(250, 42));
        cancelButton = ButtonAt(group, "CancelResearch", "취소", Vector2.one, new Vector2(0, -6), new Vector2(76, 36), ButtonColor);
    }

    private void SetProgressFill(float ratio)
    {
        var fill = progressFill.rectTransform;
        fill.anchorMin = Vector2.zero;
        fill.anchorMax = new Vector2(Mathf.Clamp01(ratio), 1f);
        fill.offsetMin = fill.offsetMax = Vector2.zero;
    }

    private void BuildNodeDetail(RectTransform root)
    {
        detailSurface = MakeRect(root, "SelectedResearch");
        Place(detailSurface, Vector2.right, Vector2.right, new Vector2(-24, 24), new Vector2(414, 325));
        StyleCard(AddImage(detailSurface, PanelColor, raycast: true));
        nodeNameText = Label(detailSurface, "", 24);
        nodeNameText.fontStyle = FontStyles.Bold;
        Place(nodeNameText.rectTransform, Vector2.up, Vector2.up, new Vector2(18, -10), new Vector2(323, 44));

        var close = ButtonAt(detailSurface, "ClearResearchSelection", "×", Vector2.one,
            new Vector2(-12, -12), new Vector2(38, 34), ButtonColor);
        close.GetComponentInChildren<TMP_Text>().color = CloseColor;
        UiSpriteTheme.StyleClose(close);
        close.onClick.AddListener(() => SelectNode(null));

        var viewport = MakeRect(detailSurface, "DetailViewport");
        Inset(viewport, 18, 68, 18, 60);
        AddImage(viewport, Color.clear, raycast: true);
        viewport.gameObject.AddComponent<RectMask2D>();
        var detail = (RectTransform)RuntimeUI.Column(viewport, 9);
        detail.anchorMin = Vector2.up;
        detail.anchorMax = Vector2.one;
        detail.pivot = new Vector2(0.5f, 1);
        detail.anchoredPosition = detail.sizeDelta = Vector2.zero;
        detail.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        nodeDescText = Label(detail, "", 16);
        effectsText = Label(detail, "", 16);
        detailScroll = viewport.gameObject.AddComponent<ScrollRect>();
        detailScroll.viewport = viewport;
        detailScroll.content = detail;
        detailScroll.horizontal = false;
        detailScroll.movementType = ScrollRect.MovementType.Clamped;
        costText = Label(detailSurface, "", 16);
        costText.color = Accent;
        Place(costText.rectTransform, Vector2.zero, Vector2.zero, new Vector2(18, 14), new Vector2(202, 38));
        startButton = ButtonAt(detailSurface, "StartResearch", "연구 시작", Vector2.right,
            new Vector2(-14, 14), new Vector2(168, 38), SelectedColor);
        startButtonText = startButton.GetComponentInChildren<TextMeshProUGUI>();
        detailSurface.gameObject.SetActive(false);
    }

    private void BuildGrid(RectTransform parent)
    {
        const int size = 64;
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            byte alpha = x == 0 || y == 0 ? (byte)14 : x == 32 || y == 32 ? (byte)5 : (byte)0;
            pixels[y * size + x] = new Color32(127, 158, 183, alpha);
        }

        gridTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "ResearchGrid", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Point
        };
        gridTexture.SetPixels32(pixels);
        gridTexture.Apply(false, true);
        var rect = MakeRect(parent, "ResearchGrid");
        Inset(rect, 0, 0, 0, 0);
        var grid = rect.gameObject.AddComponent<RawImage>();
        grid.raycastTarget = false;
        grid.texture = gridTexture;
        grid.uvRect = new Rect(0, 0, 30, 16);
    }

    private static TextMeshProUGUI Label(Transform parent, string text, int size)
    {
        var label = RuntimeUI.Text(parent, text, size);
        label.color = TextColor;
        return label;
    }

    private static Button ButtonAt(Transform parent, string name, string text, Vector2 corner, Vector2 offset,
        Vector2 size, Color color)
    {
        var button = RuntimeUI.Btn(parent, text, size.x, () => { }, color);
        button.name = name;
        button.onClick.RemoveAllListeners();
        Place((RectTransform)button.transform, corner, corner, offset, size);
        return button;
    }

    private void ResetView()
    {
        Canvas.ForceUpdateCanvases();
        float initial = Mathf.Clamp(treeViewport.rect.width / 2200f, 0.55f, 0.96f);
        contentRoot.localScale = new Vector3(initial, initial, 1);
        contentRoot.anchoredPosition = new Vector2(0, treeViewport.rect.height * 0.19f);
        draggingTree = false;
    }

    private bool IsTreePointer(PointerEventData eventData) =>
        eventData.pointerCurrentRaycast.gameObject is GameObject hit && hit.transform.IsChildOf(treeViewport);

    public void OnBeginDrag(PointerEventData eventData) =>
        draggingTree = eventData.pointerPressRaycast.gameObject is GameObject hit && hit.transform.IsChildOf(treeViewport);

    public void OnDrag(PointerEventData eventData)
    {
        if (!draggingTree) return;
        Pan(contentRoot.anchoredPosition + eventData.delta / GetComponentInParent<Canvas>().scaleFactor);
    }

    public void OnScroll(PointerEventData eventData)
    {
        if (!IsTreePointer(eventData) || !RectTransformUtility.ScreenPointToLocalPointInRectangle(
                treeViewport, eventData.position, eventData.enterEventCamera, out var cursor)) return;
        float oldZoom = contentRoot.localScale.x;
        float zoom = Mathf.Clamp(oldZoom * Mathf.Pow(1.13f, eventData.scrollDelta.y), 0.45f, 1.5f);
        contentRoot.localScale = new Vector3(zoom, zoom, 1);
        Pan(cursor + (contentRoot.anchoredPosition - cursor) * (zoom / oldZoom));
    }

    private void Pan(Vector2 position)
    {
        float zoom = contentRoot.localScale.x;
        position.x = Mathf.Clamp(position.x, -1500 * zoom, 1500 * zoom);
        position.y = Mathf.Clamp(position.y, -950 * zoom, 1350 * zoom);
        contentRoot.anchoredPosition = position;
    }

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.Escape)) OnClose();
    }

    private void HideGameplayHud()
    {
        HideHud(FindFirstObjectByType<MinimapUI>(FindObjectsInactive.Include));
        HideHud(FindFirstObjectByType<BottomBarUI>(FindObjectsInactive.Include));
        HideHud(FindFirstObjectByType<WorkModeBarUI>(FindObjectsInactive.Include));
        HideHud(FindFirstObjectByType<OverlayToggleBarUI>(FindObjectsInactive.Include));
    }

    private void HideHud(Component item)
    {
        if (item == null) return;
        if (!item.TryGetComponent(out CanvasGroup group)) group = item.gameObject.AddComponent<CanvasGroup>();
        hiddenHud.Add((group, group.alpha, group.interactable, group.blocksRaycasts));
        group.alpha = 0;
        group.interactable = false;
        group.blocksRaycasts = false;
    }

    private void RestoreGameplayHud()
    {
        foreach (var (group, alpha, interactable, raycasts) in hiddenHud)
        {
            if (group == null) continue;
            group.alpha = alpha;
            group.interactable = interactable;
            group.blocksRaycasts = raycasts;
        }
        hiddenHud.Clear();
    }

    private void OnDestroy()
    {
        if (gridTexture != null) Destroy(gridTexture);
    }
}
