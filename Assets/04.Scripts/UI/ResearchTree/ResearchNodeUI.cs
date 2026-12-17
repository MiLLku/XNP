using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static BottomHudLayout;

/// <summary>연구 슬롯의 아이콘, 연구 상태, 진행도와 선택을 표시한다.</summary>
[RequireComponent(typeof(RectTransform))]
public class ResearchNodeUI : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
{
    private const float Size = 88f;
    private static readonly Color Completed = new(0.92f, 0.72f, 0.42f);
    private static readonly Color Available = new(0.46f, 0.86f, 0.75f);
    private static readonly Color InProgress = new(0.39f, 0.73f, 1f);
    private static readonly Color Locked = new(0.52f, 0.58f, 0.65f);
    private static Sprite slotSprite;

    private Image frame;
    private Outline lockedSelection;
    private Image stateStripe;
    private Image icon;
    private TMP_Text title;
    private TMP_Text center;
    private RectTransform progressTrack;
    private RectTransform progressFill;
    private RectTransform tooltip;
    private TMP_Text tooltipText;
    private ResearchNodeData node;
    private ResearchNodeState state;
    private Action<ResearchNodeData> onSelected;
    private bool selected;

    public void Initialize(ResearchNodeData data, Action<ResearchNodeData> onClick)
    {
        node = data;
        onSelected = onClick;
        BuildVisuals();
        Refresh();
    }

    private void BuildVisuals()
    {
        var root = (RectTransform)transform;
        root.sizeDelta = new Vector2(Size, Size);
        frame = AddImage(root, Color.white, raycast: true);
        if (slotSprite == null) slotSprite = Resources.Load<Sprite>("UI/ResearchSlot");
        if (slotSprite != null) frame.sprite = slotSprite;
        else StyleCard(frame);
        lockedSelection = gameObject.AddComponent<Outline>();
        lockedSelection.effectColor = Available;
        lockedSelection.effectDistance = new Vector2(2f, -2f);
        lockedSelection.enabled = false;

        var stripe = MakeRect(root, "Status");
        Place(stripe, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -13), new Vector2(34, 3));
        stateStripe = AddImage(stripe, Available);

        var iconRect = MakeRect(root, "Icon");
        Place(iconRect, Vector2.one * 0.5f, Vector2.one * 0.5f, Vector2.zero, new Vector2(43, 43));
        icon = AddImage(iconRect, Color.white);
        icon.sprite = node.icon;
        icon.preserveAspect = true;
        icon.enabled = node.icon != null;

        center = RuntimeUI.Text(root, $"{node.researchPointCost:F0} pt", 17);
        center.alignment = TextAlignmentOptions.Center;
        center.textWrappingMode = TextWrappingModes.NoWrap;
        center.gameObject.SetActive(node.icon == null);
        Inset((RectTransform)center.transform, 8, 10, 8, 10);

        title = RuntimeUI.Text(root, node.nodeName, 16);
        title.fontStyle = FontStyles.Bold;
        title.alignment = TextAlignmentOptions.Center;
        title.textWrappingMode = TextWrappingModes.NoWrap;
        title.overflowMode = TextOverflowModes.Ellipsis;
        Place((RectTransform)title.transform, new Vector2(0.5f, 0f), new Vector2(0.5f, 1f),
            new Vector2(0, -2), new Vector2(137, 23));

        progressTrack = MakeRect(root, "ProgressTrack");
        Place(progressTrack, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0, 13), new Vector2(60, 4));
        AddImage(progressTrack, PanelColor);
        progressFill = MakeRect(progressTrack, "Progress");
        AddImage(progressFill, InProgress);

        tooltip = MakeRect(root, "Tooltip");
        Place(tooltip, new Vector2(0.5f, 1f), new Vector2(0.5f, 0f),
            new Vector2(0, 7), new Vector2(210, 46));
        StyleCard(AddImage(tooltip, PanelColor));
        tooltipText = RuntimeUI.Text(tooltip, "", 15);
        tooltipText.alignment = TextAlignmentOptions.Center;
        Inset((RectTransform)tooltipText.transform, 8, 3, 8, 3);
        tooltip.gameObject.SetActive(false);
    }

    public void SetSelected(bool value)
    {
        selected = value;
        Refresh();
    }

    public void Refresh()
    {
        if (node == null) return;
        var manager = ResearchTreeManager.instance;
        state = manager != null ? manager.GetNodeState(node.nodeId) : ResearchNodeState.Locked;
        Color accent = state switch
        {
            ResearchNodeState.Completed => Completed,
            ResearchNodeState.Available => Available,
            ResearchNodeState.InProgress => InProgress,
            _ => Locked
        };

        var theme = UiSpriteTheme.Current;
        bool locked = state == ResearchNodeState.Locked;
        var sprite = locked ? theme?.lockedSlot : selected ? theme?.selectedSlot : theme?.slot;
        lockedSelection.enabled = selected && locked;
        if (!UiSpriteTheme.Apply(frame, sprite, Color.white))
            frame.color = selected ? new Color(0.76f, 1f, 0.93f) : locked
                ? new Color(0.67f, 0.71f, 0.78f) : Color.white;
        bool showLock = sprite != null && sprite == theme?.lockedSlot;
        Inset((RectTransform)center.transform, 8, 10, 8, showLock ? 43 : 10);
        stateStripe.color = accent;
        icon.color = locked ? new Color(1, 1, 1, 0.52f) : Color.white;
        title.color = selected ? Available : locked ? Locked : TextColor;
        center.color = accent;

        bool showProgress = state == ResearchNodeState.InProgress && manager != null && node.researchPointCost > 0;
        progressTrack.gameObject.SetActive(showProgress);
        if (showProgress)
        {
            progressFill.anchorMin = Vector2.zero;
            progressFill.anchorMax = new Vector2(Mathf.Clamp01(manager.CurrentProgress / node.researchPointCost), 1);
            progressFill.offsetMin = progressFill.offsetMax = Vector2.zero;
        }
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Left) onSelected?.Invoke(node);
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        string status = state switch
        {
            ResearchNodeState.Completed => "완료",
            ResearchNodeState.Available => "연구 가능",
            ResearchNodeState.InProgress => "연구 중",
            _ => "잠김"
        };
        tooltipText.text = $"{node.nodeName}\n{status} · {node.researchPointCost:F0} pt";
        transform.SetAsLastSibling();
        tooltip.gameObject.SetActive(true);
    }

    public void OnPointerExit(PointerEventData eventData) => tooltip.gameObject.SetActive(false);
}
