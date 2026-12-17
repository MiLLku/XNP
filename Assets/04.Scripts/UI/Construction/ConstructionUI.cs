using System;
using System.Collections.Generic;
using System.Text;
using MessagePipe;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static BottomHudLayout;

/// <summary>건설 카테고리와 건물 카드를 표시하고, 선택한 건물의 배치 모드를 연다.</summary>
public class ConstructionUI : BasePanel
{
    private const int PageSize = 8;
    private const float PanelHeight = 466f;
    private static readonly Color TabColor = new(0.15f, 0.2f, 0.25f);
    private static readonly Color CostShortColor = new(0.98f, 0.68f, 0.45f);

    private readonly Dictionary<BuildingCategory, (Button button, Image separator)> tabs = new();
    private readonly List<(BuildingData data, Image background, TMP_Text cost)> cards = new();
    private RectTransform grid;
    private TMP_Text emptyMessage;
    private TMP_Text description;
    private TMP_Text pageLabel;
    private RectTransform pager;
    private Button previous;
    private Button next;
    private Button placeButton;
    private IDisposable subscriptions;
    private ConstructionManager constructionManager;
    private int page;
    private int pageCount;
    private bool isOpen;
    private BuildingCategory currentCategory = BuildingCategory.Storage;
    private BuildingData selectedBuildingData;

    public bool IsOpen => isOpen;
    public BuildingCategory CurrentCategory => currentCategory;
    public BuildingData SelectedBuildingData => selectedBuildingData;

    private void Awake()
    {
        BuildLayout();
        subscriptions = DisposableBag.Create(
            GameMessageBus.Subscribe<InventoryChangedMessage>(_ => RefreshCosts()),
            GameMessageBus.Subscribe<BuildingUnlockedMessage>(_ => { if (isOpen) RefreshBuildingList(); }));
    }

    private void OnDestroy() => subscriptions?.Dispose();

    public override void OnOpen()
    {
        base.OnOpen();
        Dock((RectTransform)transform, PanelBottom + CommandHeight + 10f, new Vector2(PanelWidth, PanelHeight));
        constructionManager = ConstructionManager.instance;
        isOpen = true;
        var categories = constructionManager?.GetAvailableCategories();
        SelectCategory(categories != null && categories.Count > 0 ? categories[0] : BuildingCategory.Storage);
    }

    public override void OnClose()
    {
        isOpen = false;
        base.OnClose();
        if (constructionManager != null && constructionManager.IsPlacementMode)
            constructionManager.ExitPlacementMode();
    }

    private void BuildLayout()
    {
        var root = (RectTransform)transform;
        AddImage(root, PanelColor, raycast: true);

        var body = MakeRect(root, "BuildingListSurface");
        Inset(body, 1, 1, 1, 44);
        UiSpriteTheme.AddFrame(AddImage(body, PanelColor), UiSpriteTheme.Current?.panel);

        var header = MakeRect(root, "CategoryBar");
        header.anchorMin = new Vector2(0, 1);
        header.anchorMax = Vector2.one;
        header.offsetMin = new Vector2(1, -45);
        header.offsetMax = new Vector2(-1, -1);
        var row = header.gameObject.AddComponent<HorizontalLayoutGroup>();
        row.spacing = 1f;
        row.childControlWidth = row.childControlHeight = true;
        row.childForceExpandHeight = true;
        row.childForceExpandWidth = false;
        foreach (BuildingCategory category in Enum.GetValues(typeof(BuildingCategory)))
        {
            var button = CreateButton(header, CategoryLabel(category), () => SelectCategory(category), TabColor);
            button.name = $"Tab_{category}";
            button.GetComponent<LayoutElement>().flexibleWidth = 1;
            var bottomLine = MakeRect(button.transform, "TabBottomBorder");
            bottomLine.anchorMin = Vector2.zero;
            bottomLine.anchorMax = Vector2.right;
            bottomLine.offsetMin = Vector2.zero;
            bottomLine.offsetMax = new Vector2(0, 2);
            tabs.Add(category, (button, AddImage(bottomLine, BorderColor)));
        }

        var close = CreateButton(header, "×", CloseCommands, TabColor, 48);
        close.name = "CloseCommands";
        var closeText = close.GetComponentInChildren<TMP_Text>();
        closeText.fontSize = 30;
        closeText.color = CloseColor;
        UiSpriteTheme.StyleClose(close);

        grid = MakeRect(body, "BuildingGrid");
        Place(grid, Vector2.up, Vector2.up, new Vector2(16, -14), new Vector2(PanelWidth - 34, 290));
        var layout = grid.gameObject.AddComponent<GridLayoutGroup>();
        layout.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        layout.constraintCount = 4;
        layout.cellSize = new Vector2((grid.sizeDelta.x - 36) / 4, 136);
        layout.spacing = new Vector2(12, 12);
        emptyMessage = RuntimeUI.Text(body, "이 분류에 건물이 없습니다", 17);
        Place((RectTransform)emptyMessage.transform, new Vector2(0.5f, 0.62f),
            Vector2.one * 0.5f, Vector2.zero, new Vector2(320, 34));
        emptyMessage.alignment = TextAlignmentOptions.Center;
        emptyMessage.color = RuntimeUI.DIM;

        var divider = MakeRect(body, "FooterBorder");
        Place(divider, Vector2.zero, Vector2.zero, new Vector2(16, 102), new Vector2(PanelWidth - 34, 1));
        AddImage(divider, BorderColor);

        description = RuntimeUI.Text(body, "", 16);
        description.color = TextColor;
        description.overflowMode = TextOverflowModes.Ellipsis;
        Place((RectTransform)description.transform, Vector2.zero, Vector2.zero, new Vector2(16, 12), new Vector2(580, 78));

        placeButton = CreateButton(body, "배치", PlaceBuilding, SelectedColor);
        placeButton.name = "PlaceBuilding";
        Place((RectTransform)placeButton.transform, Vector2.zero, Vector2.zero, new Vector2(620, 18), new Vector2(138, 42));

        pager = MakeRect(body, "BuildingPages");
        Place(pager, Vector2.right, Vector2.right, new Vector2(-16, 18), new Vector2(150, 42));
        var pages = pager.gameObject.AddComponent<HorizontalLayoutGroup>();
        pages.spacing = 6;
        pages.childControlWidth = pages.childControlHeight = true;
        pages.childForceExpandHeight = true;
        pages.childForceExpandWidth = false;
        previous = CreateButton(pager, "‹", () => ChangePage(-1), ButtonColor, 38);
        pageLabel = RuntimeUI.Text(pager, "", 17, flexible: true);
        pageLabel.alignment = TextAlignmentOptions.Center;
        next = CreateButton(pager, "›", () => ChangePage(1), ButtonColor, 38);
    }

    private static Button CreateButton(Transform parent, string label, UnityEngine.Events.UnityAction action,
        Color color, float width = 0)
    {
        var button = RuntimeUI.Btn(parent, label, width, action, color);
        var text = button.GetComponentInChildren<TMP_Text>();
        text.fontStyle = FontStyles.Bold;
        text.fontSize = 18;
        text.color = TextColor;
        return button;
    }

    private static string CategoryLabel(BuildingCategory category) => category switch
    {
        BuildingCategory.Storage => "보관",
        BuildingCategory.Production => "생산",
        BuildingCategory.Furniture => "가구",
        BuildingCategory.Infrastructure => "기반시설",
        BuildingCategory.Special => "특수",
        BuildingCategory.Power => "전력시설",
        BuildingCategory.Recreation => "오락",
        _ => category.ToString()
    };

    public void SelectCategory(BuildingCategory category)
    {
        currentCategory = category;
        page = 0;
        foreach (var (key, tab) in tabs)
        {
            bool active = key == category;
            UiSpriteTheme.StyleButton(tab.button.image, active ? PanelColor : TabColor, selected: active);
            tab.separator.enabled = !active;
        }
        RefreshBuildingList();
    }

    private void ChangePage(int delta)
    {
        int target = page + delta;
        if (target < 0 || target >= pageCount) return;
        page = target;
        RefreshBuildingList();
    }

    private void RefreshBuildingList()
    {
        RuntimeUI.Clear(grid);
        cards.Clear();
        var buildings = constructionManager?.GetBuildingsByCategory(currentCategory);
        int count = buildings?.Count ?? 0;
        pageCount = Mathf.Max(1, (count + PageSize - 1) / PageSize);
        page = Mathf.Clamp(page, 0, pageCount - 1);

        for (int i = page * PageSize; i < Mathf.Min((page + 1) * PageSize, count); i++)
            AddBuildingCard(buildings[i]);

        emptyMessage.gameObject.SetActive(count == 0);
        pager.gameObject.SetActive(pageCount > 1);
        pageLabel.text = $"{page + 1} / {pageCount}";
        previous.interactable = page > 0;
        next.interactable = page + 1 < pageCount;
        SelectBuilding(null);
    }

    private void AddBuildingCard(BuildingData data)
    {
        var button = CreateButton(grid, data.buildingName, () => SelectBuilding(data), ButtonColor);
        button.name = $"BuildingItem_{data.buildingID}";
        StyleCard(button.image);

        var cardTitle = button.GetComponentInChildren<TMP_Text>();
        Place((RectTransform)cardTitle.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0),
            new Vector2(0, 29), new Vector2(grid.GetComponent<GridLayoutGroup>().cellSize.x - 14, 25));
        cardTitle.overflowMode = TextOverflowModes.Ellipsis;

        if (data.icon != null)
        {
            var iconRect = MakeRect(button.transform, "Icon");
            Place(iconRect, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0, -9), new Vector2(75, 68));
            var icon = AddImage(iconRect, Color.white);
            icon.sprite = data.icon;
            icon.preserveAspect = true;
        }

        var cost = RuntimeUI.Text(button.transform, "", 13);
        cost.alignment = TextAlignmentOptions.Center;
        cost.textWrappingMode = TextWrappingModes.NoWrap;
        cost.overflowMode = TextOverflowModes.Ellipsis;
        Place((RectTransform)cost.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0),
            new Vector2(0, 9), new Vector2(grid.GetComponent<GridLayoutGroup>().cellSize.x - 18, 20));
        cards.Add((data, button.image, cost));
    }

    private void SelectBuilding(BuildingData data)
    {
        selectedBuildingData = data;
        placeButton.gameObject.SetActive(data != null);
        description.text = data == null ? "" : data.description;
        foreach (var card in cards)
        {
            bool selected = card.data == data;
            if (!UiSpriteTheme.Apply(card.background, UiSpriteTheme.Current?.card,
                selected ? new Color(0.7f, 1f, 0.96f) : Color.white))
                card.background.color = selected ? SelectedColor : ButtonColor;
        }
        RefreshCosts();
    }

    private void RefreshCosts()
    {
        if (!isOpen || constructionManager == null) return;
        foreach (var card in cards)
        {
            card.cost.text = CostText(card.data);
            card.cost.color = constructionManager.HasRequiredResources(card.data) ? TextColor : CostShortColor;
        }
        if (selectedBuildingData != null)
        {
            bool affordable = constructionManager.HasRequiredResources(selectedBuildingData);
            UiSpriteTheme.StyleButton(placeButton.image, affordable ? SelectedColor : RuntimeUI.BTN_OFF,
                selected: affordable);
        }
    }

    private static string CostText(BuildingData data)
    {
        if (data.requiredResources == null || data.requiredResources.Count == 0) return "재료 없음";
        var costs = new StringBuilder();
        foreach (var cost in data.requiredResources)
        {
            if (cost.item == null) continue;
            if (costs.Length != 0) costs.Append("  ·  ");
            int amount = InventoryManager.instance != null ? InventoryManager.instance.GetWorldAvailable(cost.item) : 0;
            costs.Append(cost.item.itemName).Append(' ').Append(amount).Append('/').Append(cost.amount);
        }
        return costs.ToString();
    }

    private void PlaceBuilding()
    {
        var data = selectedBuildingData;
        if (data == null || constructionManager == null) return;
        UIManager.instance?.HidePanel(UIPanelType.ConstructionUI);
        constructionManager.EnterPlacementMode(data);
    }

    private void CloseCommands()
    {
        InteractionManager.instance?.SetMode(InteractionManager.InteractMode.Normal);
        if (isOpen) UIManager.instance?.HidePanel(UIPanelType.ConstructionUI);
    }
}
