using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static BottomHudLayout;

/// <summary>오늘 채용 후보를 비교하고 한 명을 선택하는 창.</summary>
public class HiringPanel : BasePanel
{
    private static readonly Color CardColor = new(0.13f, 0.19f, 0.24f);
    private static readonly Color Accent = new(0.38f, 0.82f, 0.76f);
    private readonly List<(Image surface, Image stripe)> cards = new();
    private RectTransform cardContainer;
    private TMP_Text workCapLabel;
    private TMP_Text hireLabel;
    private TMP_Text rerollLabel;
    private Button hireButton;
    private Button rerollButton;
    private Sprite portraitFrame;
    private HiringOffice office;
    private List<EmployeeData> candidates;
    private int selected = -1;

    private void Awake()
    {
        var root = (RectTransform)transform;
        UiSpriteTheme.AddFrame(AddImage(root, PanelColor, raycast: true), UiSpriteTheme.Current?.panel);

        var title = TextAt(root, "직원 채용", 27, 20, -12, 350, 38);
        title.fontStyle = FontStyles.Bold;
        workCapLabel = TextAt(root, "", 16, 20, -49, 450, 24);
        workCapLabel.color = RuntimeUI.DIM;
        var close = MakeButton(root, "CloseHiring", "×", Vector2.one, new Vector2(-16, -15),
            new Vector2(44, 38), ButtonColor, Close);
        var closeText = close.GetComponentInChildren<TMP_Text>();
        closeText.fontSize = 29;
        closeText.color = CloseColor;
        UiSpriteTheme.StyleClose(close);

        cardContainer = MakeRect(root, "HiringCandidates");
        Inset(cardContainer, 20, 78, 20, 84);
        var row = cardContainer.gameObject.AddComponent<HorizontalLayoutGroup>();
        row.spacing = 12;
        row.childControlWidth = row.childControlHeight = true;
        row.childForceExpandWidth = row.childForceExpandHeight = true;

        rerollButton = MakeButton(root, "RerollButton", "다시 뽑기", Vector2.zero,
            new Vector2(20, 17), new Vector2(164, 42), ButtonColor, Reroll);
        rerollLabel = rerollButton.GetComponentInChildren<TMP_Text>();
        hireButton = MakeButton(root, "HireButton", "채용", Vector2.right, new Vector2(-20, 17),
            new Vector2(177, 42), SelectedColor, Hire);
        hireLabel = hireButton.GetComponentInChildren<TMP_Text>();
        portraitFrame = Resources.Load<Sprite>("UI/ResearchSlot");
    }

    public void Setup(HiringOffice hiringOffice, List<EmployeeData> hiringCandidates)
    {
        office = hiringOffice;
        candidates = hiringCandidates;
        selected = -1;
    }

    public override void OnOpen()
    {
        base.OnOpen();
        DockPanel((RectTransform)transform);
        BuildCards();
        RefreshActions();
    }

    private void OnDisable()
    {
        if (cardContainer != null) RuntimeUI.Clear(cardContainer);
        cards.Clear();
        selected = -1;
    }

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.Escape)) Close();
    }

    private void BuildCards()
    {
        RuntimeUI.Clear(cardContainer);
        cards.Clear();
        if (candidates == null || candidates.Count == 0)
        {
            var empty = RuntimeUI.Text(cardContainer, "채용 후보가 없습니다", 19);
            empty.alignment = TextAlignmentOptions.Center;
            return;
        }

        for (int i = 0; i < candidates.Count; i++)
            AddCard(candidates[i], i);
    }

    private void AddCard(EmployeeData data, int index)
    {
        var card = MakeRect(cardContainer, $"Candidate_{index}");
        var surface = AddImage(card, CardColor, raycast: true);
        StyleCard(surface);
        var button = card.gameObject.AddComponent<Button>();
        button.targetGraphic = surface;
        button.onClick.AddListener(() => SelectCandidate(index));

        var stripe = MakeRect(card, "SelectedRule");
        stripe.anchorMin = Vector2.up;
        stripe.anchorMax = Vector2.one;
        stripe.offsetMin = new Vector2(16, -6);
        stripe.offsetMax = new Vector2(-16, -3);
        var stripeImage = AddImage(stripe, Accent);
        stripeImage.enabled = false;
        cards.Add((surface, stripeImage));

        Sprite portrait = data.portrait;
        float textX = portrait != null ? 98f : 16f;
        if (portrait != null) AddPortrait(card, portrait);
        var name = TextAt(card, data.employeeName, 22, textX, -15, 286 - textX, 34);
        name.fontStyle = FontStyles.Bold;
        var basics = TextAt(card,
            $"체력 {data.maxHealth}  ·  정신력 {data.baseMental}/{data.maxMental}\n근접 Lv.{data.initialMeleeLevel}  ·  원거리 Lv.{data.initialRangedLevel}",
            15, textX, -49, 286 - textX, 49);
        basics.color = RuntimeUI.DIM;

        var divider = MakeRect(card, "CardDivider");
        divider.anchorMin = Vector2.up;
        divider.anchorMax = Vector2.one;
        divider.offsetMin = new Vector2(16, -104);
        divider.offsetMax = new Vector2(-16, -103);
        AddImage(divider, BorderColor);

        var viewport = MakeRect(card, "CandidateDetails");
        Inset(viewport, 16, 12, 16, 115);
        AddImage(viewport, Color.clear, raycast: true);
        viewport.gameObject.AddComponent<RectMask2D>();
        var detail = (RectTransform)RuntimeUI.Column(viewport, 8);
        detail.anchorMin = Vector2.up;
        detail.anchorMax = Vector2.one;
        detail.pivot = new Vector2(0.5f, 1);
        detail.anchoredPosition = detail.sizeDelta = Vector2.zero;
        detail.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        var scroll = viewport.gameObject.AddComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.content = detail;
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 28f;

        AddWorkLevels(detail, data);
        AddTraits(detail, data);
    }

    private void AddPortrait(RectTransform card, Sprite portrait)
    {
        var frame = MakeRect(card, "PortraitFrame");
        Place(frame, Vector2.up, Vector2.up, new Vector2(12, -14), new Vector2(76, 76));
        if (portraitFrame != null) AddImage(frame, Color.white).sprite = portraitFrame;
        else StyleCard(AddImage(frame, PanelColor));
        var image = MakeRect(frame, "Portrait");
        Inset(image, 7, 7, 7, 7);
        var graphic = AddImage(image, Color.white);
        graphic.sprite = portrait;
        graphic.preserveAspect = true;
    }

    private static void AddWorkLevels(Transform detail, EmployeeData data)
    {
        if (data.initialWorkLevels == null || data.initialWorkLevels.Count == 0) return;
        var skills = new StringBuilder();
        int total = 0;
        for (int i = 0; i < data.initialWorkLevels.Count; i++)
        {
            var level = data.initialWorkLevels[i];
            skills.Append(WorkTypeCategory.GetDisplayName(level.workType)).Append(' ').Append(level.levels);
            if (i + 1 < data.initialWorkLevels.Count)
                skills.Append(i % 2 == 0 ? "    ·    " : "\n");
            total += level.levels;
        }
        RuntimeUI.Text(detail, $"작업 숙련 · 합 {total}", 17).color = Accent;
        RuntimeUI.Text(detail, skills.ToString(), 16).color = TextColor;
    }

    private static void AddTraits(Transform detail, EmployeeData data)
    {
        if (data.traits == null || data.traits.Count == 0) return;
        var names = new List<string>();
        bool nonViolent = false;
        foreach (var trait in data.traits)
        {
            if (trait == null) continue;
            names.Add(trait.traitName);
            nonViolent |= trait.effects != null && trait.effects.nonViolent;
        }
        if (names.Count == 0) return;
        RuntimeUI.Text(detail, "특성", 17).color = Accent;
        RuntimeUI.Text(detail, string.Join("  ·  ", names) + (nonViolent ? "\n결격 · 전투" : ""), 16).color = TextColor;
    }

    private void SelectCandidate(int index)
    {
        selected = selected == index ? -1 : index;
        for (int i = 0; i < cards.Count; i++)
        {
            if (!UiSpriteTheme.Apply(cards[i].surface, UiSpriteTheme.Current?.card,
                i == selected ? new Color(0.7f, 1f, 0.96f) : Color.white))
                cards[i].surface.color = i == selected ? SelectedColor : CardColor;
            cards[i].stripe.enabled = i == selected;
        }
        RefreshActions();
    }

    private void RefreshActions()
    {
        workCapLabel.text = office != null ? $"기본 작업 수치 최대 {office.WorkStatCap}" : "";
        bool canHire = office != null && !office.IsUsed && candidates != null &&
            selected >= 0 && selected < candidates.Count;
        hireButton.interactable = canHire;
        hireLabel.text = canHire ? $"{candidates[selected].employeeName} 채용" : "채용";
        int perDay = office != null ? office.RerollsPerDay : 0;
        int left = office != null ? office.RerollsLeft : 0;
        rerollButton.gameObject.SetActive(perDay > 0);
        rerollButton.interactable = left > 0 && office != null && !office.IsUsed;
        rerollLabel.text = $"다시 뽑기 ({left}/{perDay})";
    }

    private void Reroll()
    {
        if (office == null) return;
        var fresh = office.Reroll();
        if (fresh == null) return;
        candidates = fresh;
        selected = -1;
        BuildCards();
        RefreshActions();
    }

    private void Hire()
    {
        if (office == null || office.IsUsed || candidates == null ||
            selected < 0 || selected >= candidates.Count || EmployeeManager.instance == null) return;
        var data = candidates[selected];
        if (EmployeeManager.instance.SpawnEmployee(data, office.GetSpawnPoint(), hired: true) == null) return;
        office.MarkUsed(data);
        Close();
    }

    private void Close()
    {
        if (UIManager.instance != null) UIManager.instance.HidePanel(UIPanelType.HiringUI);
        else OnClose();
    }

    private static TMP_Text TextAt(Transform parent, string value, int size, float x, float y, float width, float height)
    {
        var text = RuntimeUI.Text(parent, value, size);
        Place((RectTransform)text.transform, Vector2.up, Vector2.up, new Vector2(x, y), new Vector2(width, height));
        text.color = TextColor;
        return text;
    }

    private static Button MakeButton(Transform parent, string name, string label, Vector2 corner,
        Vector2 pos, Vector2 size, Color color, UnityEngine.Events.UnityAction action)
    {
        var button = RuntimeUI.Btn(parent, label, size.x, action, color);
        button.name = name;
        Place((RectTransform)button.transform, corner, corner, pos, size);
        button.GetComponentInChildren<TMP_Text>().fontSize = 18;
        return button;
    }
}
