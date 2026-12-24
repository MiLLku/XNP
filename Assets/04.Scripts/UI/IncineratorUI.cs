using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static RuntimeUI;

/// <summary>
/// 소각로 창 — 직원 장비 장착 창과 같은 칸(4×4)으로 모든 장비를 보여 주고, 누르면 소각 체크를 켜고 끕니다.
/// 체크한 장비는 직원이 '제작' 작업으로 태웁니다. 착용 중이거나 장착 예약된 장비는 체크할 수 없습니다.
/// 자식 UI는 전부 코드로 만듭니다 (칸은 직원 창의 칸을 복제).
/// </summary>
public class IncineratorUI : BasePanel
{
    private const int COLUMNS = 4;
    private const int GRID_SIZE = 16;
    private const float REFRESH_INTERVAL = 0.5f;

    [Tooltip("직원 관리 창의 장비 칸 템플릿")]
    [SerializeField] private EquipmentCell cellTemplate;

    private readonly List<EquipmentCell> cells = new List<EquipmentCell>();
    private Incinerator station;
    private TMP_Text stateText;
    private TMP_Text pageText;
    private Button prevButton;
    private Button nextButton;
    private int page;
    private float timer;

    public static void Open(Incinerator target)
    {
        if (UIManager.instance == null || target == null) return;
        var panel = UIManager.instance.GetPanel<IncineratorUI>(UIPanelType.IncineratorUI);
        if (panel == null) { Debug.LogError("[IncineratorUI] UIManager에 IncineratorUI 패널이 등록되지 않았습니다."); return; }

        UIManager.instance.ShowPanel(UIPanelType.IncineratorUI); // 처음 열 때 Awake가 여기서 돈다
        panel.station = target;
        panel.page = 0;
        panel.Refresh();
    }

    private void Awake()
    {
        var source = cellTemplate.GetComponentInParent<GridLayoutGroup>(true);
        SetupPanel(this, COLUMNS * source.cellSize.x + (COLUMNS - 1) * source.spacing.x + 24f);

        var header = Row(transform, 0);
        Text(header, "소각로", 20, flexible: true).fontStyle = FontStyles.Bold;
        Btn(header, "×", 34, Close, BTN_OFF);

        stateText = Text(transform, "", 14);
        stateText.color = DIM;

        var grid = new GameObject("Grid", typeof(RectTransform), typeof(GridLayoutGroup)).GetComponent<GridLayoutGroup>();
        grid.transform.SetParent(transform, false);
        grid.cellSize = source.cellSize;
        grid.spacing = source.spacing;
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = COLUMNS;
        for (int i = 0; i < GRID_SIZE; i++)
        {
            var cell = Instantiate(cellTemplate, grid.transform);
            cell.gameObject.SetActive(true);
            cells.Add(cell);
        }

        var pager = Row(transform, 6);
        prevButton = Btn(pager, "<", 44, () => TurnPage(-1), BTN);
        pageText = Text(pager, "", 16, flexible: true);
        pageText.alignment = TextAlignmentOptions.Center;
        nextButton = Btn(pager, ">", 44, () => TurnPage(1), BTN);
    }

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.Escape) || station == null) { Close(); return; }

        timer += Time.unscaledDeltaTime;
        if (timer >= REFRESH_INTERVAL) Refresh();
    }

    private void Close()
    {
        if (UIManager.instance != null) UIManager.instance.HidePanel(panelType);
        else OnClose();
    }

    public override void OnClose()
    {
        station = null;
        base.OnClose();
    }

    private void TurnPage(int delta)
    {
        page += delta;
        Refresh();
    }

    private void Refresh()
    {
        timer = 0f;
        // 태울 수 있는 보관소 장비를 앞에, 착용 중인 장비를 뒤에
        var entries = EquipmentListing.CollectAll().Where(e => e.data != null).OrderBy(e => e.IsWorn).ToList();
        int pages = Mathf.Max(1, Mathf.CeilToInt(entries.Count / (float)GRID_SIZE));
        page = Mathf.Clamp(page, 0, pages - 1);

        for (int i = 0; i < cells.Count; i++)
        {
            int index = page * GRID_SIZE + i;
            var entry = index < entries.Count ? entries[index] : null;
            var cell = cells[i];
            cell.Bind(entry, entry != null && !entry.IsWorn && entry.reservedEmployee == null,
                () => Toggle(entry), () => EquipmentListing.ShowInfo(entry, (RectTransform)cell.transform),
                burn: entry != null && entry.instance.markedForBurn);
        }

        pageText.text = $"{page + 1}/{pages}";
        prevButton.interactable = page > 0;
        nextButton.interactable = page < pages - 1;

        var burning = entries.Find(e => e.instance == station.Current);
        stateText.text = $"소각 예정 {entries.Count(e => e.instance.markedForBurn)}개"
            + (burning == null ? " · 없앨 장비를 체크하세요"
               : $" · {burning.Name} {(station.IsOperating ? "태우는 중" : "직원 대기")} {station.Progress * 100f:F0}%");
    }

    private void Toggle(EquipmentEntry entry)
    {
        EquipmentStorageManager.instance.MarkForBurn(entry.instance, !entry.instance.markedForBurn);
        Refresh();
    }
}
