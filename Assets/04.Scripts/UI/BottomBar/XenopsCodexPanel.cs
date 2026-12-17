using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static BottomHudLayout;

/// <summary>침식체와 사육종 도감. 하단 메뉴에서 열며 진행 중 발견도 반영한다.</summary>
public class XenopsCodexPanel : MonoBehaviour
{
    private static readonly Color ProgressColor = new(0.36f, 0.82f, 0.77f);
    private RectTransform entries;
    private ScrollRect scroll;
    private Button hostileTab;
    private Button neutralTab;
    private bool showNeutral;
    private float refreshAfter;
    private string visibleData;

    public bool IsOpen => gameObject.activeSelf;

    private void Awake()
    {
        var root = (RectTransform)transform;
        AddImage(root, PanelColor, raycast: true);
        var title = TextAt(root, "침식체 도감", 26, 20, -12, 520, 42);
        title.fontStyle = FontStyles.Bold;
        var close = RuntimeUI.Btn(root, "×", 44, Hide, ButtonColor);
        Place((RectTransform)close.transform, Vector2.one, Vector2.one, new Vector2(-16, -14), new Vector2(44, 38));
        var closeText = close.GetComponentInChildren<TMP_Text>();
        closeText.fontSize = 28;
        closeText.color = CloseColor;
        UiSpriteTheme.StyleClose(close);

        hostileTab = MakeTab(root, "침식체", 20, false);
        neutralTab = MakeTab(root, "중립 침식체", 172, true);
        var viewport = MakeRect(root, "CodexViewport");
        Inset(viewport, 20, 18, 20, 104);
        AddImage(viewport, new Color(0.075f, 0.11f, 0.15f), raycast: true);
        viewport.gameObject.AddComponent<RectMask2D>();

        entries = (RectTransform)RuntimeUI.Column(viewport, 8);
        entries.name = "CodexEntries";
        entries.anchorMin = Vector2.up;
        entries.anchorMax = Vector2.one;
        entries.pivot = new Vector2(0.5f, 1f);
        entries.anchoredPosition = entries.sizeDelta = Vector2.zero;
        entries.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(8, 8, 8, 8);
        entries.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        scroll = viewport.gameObject.AddComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.content = entries;
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 48;
    }

    public void Show()
    {
        DockPanel((RectTransform)transform);
        transform.SetAsLastSibling();
        gameObject.SetActive(true);
        SelectTab(showNeutral);
    }

    public void Hide() => gameObject.SetActive(false);

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.Escape)) { Hide(); return; }
        if (Time.unscaledTime < refreshAfter) return;
        refreshAfter = Time.unscaledTime + 1f;
        Refresh();
    }

    private Button MakeTab(Transform root, string label, float x, bool neutral)
    {
        var tab = RuntimeUI.Btn(root, label, 144, () => SelectTab(neutral), ButtonColor);
        tab.name = neutral ? "NeutralCodexTab" : "XenopsCodexTab";
        Place((RectTransform)tab.transform, Vector2.up, Vector2.up, new Vector2(x, -58), new Vector2(144, 36));
        return tab;
    }

    private void SelectTab(bool neutral)
    {
        showNeutral = neutral;
        UiSpriteTheme.StyleButton(hostileTab.image, neutral ? ButtonColor : SelectedColor, selected: !neutral);
        UiSpriteTheme.StyleButton(neutralTab.image, neutral ? SelectedColor : ButtonColor, selected: neutral);
        visibleData = null;
        Refresh();
        LayoutRebuilder.ForceRebuildLayoutImmediate(entries);
        scroll.verticalNormalizedPosition = 1f;
    }

    private void Refresh()
    {
        if (showNeutral)
        {
            var species = HusbandryManager.Config?.species?.Where(s => s != null)
                .Select(s => (species: s, known: HusbandryManager.IsDiscovered(s.speciesId))).ToArray();
            string stamp = species == null ? "" : string.Join(",", species.Select(s => s.known));
            if (visibleData == stamp) return;
            visibleData = stamp;
            RuntimeUI.Clear(entries);
            if (species == null || species.Length == 0) RuntimeUI.Text(entries, "등록된 중립 침식체가 없습니다", 17);
            else foreach (var (item, known) in species)
            {
                string detail = known
                    ? $"{item.temperatureRange.x:F0}~{item.temperatureRange.y:F0}℃ · 침식 {item.erosionRange.x:F0}~{item.erosionRange.y:F0}" +
                      (item.needsDark ? " · 어둠" : "") + (item.hatesNoise ? " · 소음 싫어함" : "") +
                      $"\n먹이 {item.food?.itemName} → 생산 {item.product?.itemName}"
                    : "부화하거나 사육하면 정보를 확인할 수 있습니다";
                AddEntry(known ? item.displayName : $"??? (T{item.tier})", known ? item.sprite : null, detail);
            }
            return;
        }

        var xenops = GameDatabase.Instance?.allXenopsData
            ?.Where(x => x != null && (x.codexObservePercent > 0 || x.codexKillPercent > 0))
            .Select(x => (data: x, percent: XenopsCodexManager.instance?.GetProgress(x.xenopsID) ?? 0f)).ToArray();
        string progressStamp = xenops == null ? "" : string.Join(",", xenops.Select(x => x.percent));
        if (visibleData == progressStamp) return;
        visibleData = progressStamp;
        RuntimeUI.Clear(entries);
        if (xenops == null || xenops.Length == 0) RuntimeUI.Text(entries, "등록된 침식체가 없습니다", 17);
        else foreach (var (data, percent) in xenops)
            AddEntry(data.xenopsName, data.icon, percent >= 100 ? "전용 장비 제작 가능" : "", percent);
    }

    private void AddEntry(string label, Sprite icon, string detail, float? progress = null)
    {
        var row = MakeRect(entries, "CodexEntry");
        row.gameObject.AddComponent<LayoutElement>().minHeight = 76;
        StyleCard(AddImage(row, ButtonColor));
        var iconRect = MakeRect(row, "SpecimenIcon");
        Place(iconRect, Vector2.up, Vector2.up, new Vector2(12, -12), new Vector2(50, 50));
        if (icon != null)
        {
            var image = AddImage(iconRect, Color.white);
            image.sprite = icon;
            image.preserveAspect = true;
        }

        var title = TextAt(row, label, 19, 76, -7, 500, 28);
        title.fontStyle = FontStyles.Bold;
        TextAt(row, detail, 15, 76, -35, 690, 35).color = RuntimeUI.DIM;
        if (!progress.HasValue) return;
        var value = RuntimeUI.Text(row, $"{progress.Value:F0}%", 19);
        value.alignment = TextAlignmentOptions.MidlineRight;
        Place((RectTransform)value.transform, Vector2.one, Vector2.one, new Vector2(-16, -8), new Vector2(70, 28));
        var track = MakeRect(row, "CodexProgress");
        Place(track, Vector2.one, Vector2.one, new Vector2(-16, -48), new Vector2(170, 9));
        StyleCard(AddImage(track, PanelColor));
        var fill = MakeRect(track, "Fill");
        fill.anchorMin = Vector2.zero;
        fill.anchorMax = new Vector2(Mathf.Clamp01(progress.Value / 100f), 1);
        fill.offsetMin = fill.offsetMax = Vector2.zero;
        AddImage(fill, ProgressColor);
    }

    private static TMP_Text TextAt(Transform parent, string value, int size, float x, float y, float width, float height)
    {
        var text = RuntimeUI.Text(parent, value, size);
        Place((RectTransform)text.transform, Vector2.up, Vector2.up, new Vector2(x, y), new Vector2(width, height));
        text.color = TextColor;
        return text;
    }
}
