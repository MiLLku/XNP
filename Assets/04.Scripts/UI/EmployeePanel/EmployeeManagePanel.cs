using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// 직원 관리 패널. 좌측 직원 목록 + 우측 상세:
///   - 현재 상태 (체력/침식/재미/피로)
///   - 프로필 이미지 + 상태 (프로필 오른쪽)
///   - 장비 칸 7개 (헬멧·다용도구·무기·옷·장갑·보호구·신발 — 현재 착용 장비)
///   - 장비 선택 창 — 칸 버튼을 누르면 이 창 오른쪽에 붙어 나옵니다(스킬 트리와 같은 자리, 하나만 열림).
///     그 칸의 장비만 4×4 페이지로 보여 주고, 칸 클릭 → 선택 직원에게 장착 지시, 자기 착용분은 해제
///   - 작업 우선순위 (박스 드래그로 순서 지정 — WorkPriorityBar)
///   - 필수 소지 설정 (식량/약물 개수 — AI 선제 확보가 이 값을 따름)
///   - 침식 유지 수치 (이 값을 넘으면 세척 시간대에 세척 시설로 감. 세척도 이 값까지만)
///
/// 구역 배정은 이 창에 없습니다 — 하단 바 '구역'으로 옮겼습니다 (ZoneModeBarUI).
/// 직원 한 명씩 고르는 대신 전원 × 구역을 한 화면에서 배정합니다.
///
/// 장착 지시 시 직원이 하던 일을 중단하고 장비 보관소로 이동해 교체합니다.
/// 열기: BottomBar '직원' 버튼 → UIManager.TogglePanel(UIPanelType.EmployeeUI).
/// 스킬 버튼 → 이 창이 왼쪽으로 밀리고 오른쪽에 스킬 트리(SkillTreePanel)가 붙습니다.
/// ESC: 스킬 트리 → 이 창 순서로 닫힘. 이 창을 닫으면 스킬 트리도 함께 닫힘.
/// 슬롯 확장: 새 EquipmentSlot을 표시하려면 씬에 칸 버튼을 추가하고 displaySlots·slotButtons에 같은 순서로 연결.
/// </summary>
public class EmployeeManagePanel : BasePanel
{
    [Header("좌측 직원 목록")]
    [Tooltip("직원 1명 행 템플릿 (비활성)")]
    [SerializeField] private Button listItemTemplate;

    [Header("우측 상세")]
    [SerializeField] private TMP_Text nameText;
    [SerializeField] private TMP_Text statsText;

    [Header("장비 슬롯 (표시 순서 = displaySlots 순서)")]
    [Tooltip("표시할 슬롯 종류 — 확장 시 여기와 slotButtons에 추가")]
    [SerializeField] private EquipmentSlot[] displaySlots =
    {
        EquipmentSlot.Helmet, EquipmentSlot.MultiTool, EquipmentSlot.Weapon, EquipmentSlot.Suit,
        EquipmentSlot.Gloves, EquipmentSlot.Protector, EquipmentSlot.Shoes
    };
    [SerializeField] private Button[] slotButtons;

    [Header("필수 소지 설정")]
    [SerializeField] private Button foodMinusButton;
    [SerializeField] private Button foodPlusButton;
    [SerializeField] private TMP_Text foodCountText;
    [Tooltip("미리 챙길 음식 기준 (조리 음식만 / 아무 음식) — 누르면 바뀜")]
    [SerializeField] private Button foodPolicyButton;
    [SerializeField] private Button drugMinusButton;
    [SerializeField] private Button drugPlusButton;
    [SerializeField] private TMP_Text drugCountText;

    [Header("적 접근 대응 (소집 아닐 때)")]
    [Tooltip("누를 때마다 반격 ↔ 회피. 비워 두면 '음식 기준' 버튼을 복제해 그 아래에 만든다")]
    [SerializeField] private Button threatResponseButton;

    [Header("침식 유지 수치")]
    [SerializeField] private Button erosionMinusButton;
    [SerializeField] private Button erosionPlusButton;
    [SerializeField] private TMP_Text erosionTargetText;

    [Header("작업 우선순위")]
    [Tooltip("박스를 드래그해 순서를 정하는 바 (WorkPriorityBar)")]
    [SerializeField] private WorkPriorityBar workPriorityBar;

    [Header("장비 그리드 (4×4 페이지)")]
    [Tooltip("칸 템플릿 (비활성) — 같은 부모 아래 GRID_SIZE개로 복제")]
    [SerializeField] private EquipmentCell cellTemplate;
    [SerializeField] private Button prevPageButton;
    [SerializeField] private Button nextPageButton;
    [SerializeField] private TMP_Text pageText;
    [SerializeField] private TMP_Text gridHintText;

    [Header("장비 선택 창 (칸 버튼을 누르면 이 창 오른쪽에 붙어 나옴 — 그리드·페이저가 그 안에 있음)")]
    [SerializeField] private RectTransform equipmentWindow;
    [SerializeField] private TMP_Text equipmentWindowTitle;
    [SerializeField] private Button equipmentWindowCloseButton;

    [Header("프로필")]
    [Tooltip("직원 프로필 이미지 자리 (그림이 생기기 전까지는 회색 빈 칸)")]
    [SerializeField] private Image profileImage;

    [Header("스킬 트리")]
    [SerializeField] private Button skillButton;
    [Tooltip("스킬 트리를 붙일 때 두 창 사이 간격")]
    [SerializeField] private float skillGap = 8f;

    private const float REFRESH_INTERVAL = 0.5f;

    /// <summary>침식 유지 수치 ± 버튼 1클릭당 변화량</summary>
    private const float EROSION_TARGET_STEP = 5f;

    private static readonly Color ROW_NORMAL   = new Color(0.16f, 0.16f, 0.20f, 1f);
    private static readonly Color ROW_SELECTED = new Color(0.26f, 0.34f, 0.46f, 1f);

    private const int GRID_SIZE = 16;
    private const string SKIP_EQUIPMENT_REASSIGN_CONFIRM = "XNP.SkipEquipmentReassignConfirm";

    private static readonly Color ARROW_ON  = Color.white;
    private static readonly Color ARROW_OFF = new Color(0.45f, 0.45f, 0.48f, 1f);

    private static readonly Color SLOT_ON  = new Color(0.086f, 0.373f, 0.502f, 1f);
    private static readonly Color SLOT_OFF = new Color(0.2f, 0.22f, 0.28f, 1f);

    private Employee selected;

    private readonly List<EquipmentCell> cells = new List<EquipmentCell>();
    private List<EquipmentEntry> entries = new List<EquipmentEntry>();
    private int page;
    /// <summary>장비 선택 창이 보여 주는 칸 (창이 닫혀 있으면 null)</summary>
    private EquipmentSlot? windowSlot;
    private GameObject equipmentReassignDialog;

    private SkillTreePanel skillPanel;
    private ScrollRect statsScroll;

    private float refreshTimer;

    private readonly List<GameObject> listItems = new List<GameObject>();

    /// <summary>선택 하이라이트를 칠하기 위한 직원 ↔ 행 매핑</summary>
    private readonly Dictionary<Employee, Image> rowByEmployee = new Dictionary<Employee, Image>();

    #region 초기화

    private void Awake()
    {
        ConfigureStatsViewport();
        var close = transform.Find("CloseButton")?.GetComponent<Button>();
        if (close != null)
        {
            UiSpriteTheme.StyleButton(close.image, BottomHudLayout.ButtonColor, compact: true);
            UiSpriteTheme.StyleClose(close);
        }
        // 칸 버튼 — 누르면 그 칸의 장비 선택 창을 연다 (다시 누르면 닫힘)
        if (slotButtons != null)
            for (int i = 0; i < slotButtons.Length && i < displaySlots.Length; i++)
            {
                if (slotButtons[i] == null) continue;
                EquipmentSlot slot = displaySlots[i];
                slotButtons[i].interactable = true;
                slotButtons[i].onClick.AddListener(() => ToggleEquipmentWindow(slot));
            }
        if (equipmentWindowCloseButton != null)
        {
            UiSpriteTheme.StyleButton(equipmentWindowCloseButton.image, BottomHudLayout.ButtonColor, compact: true);
            UiSpriteTheme.StyleClose(equipmentWindowCloseButton);
            equipmentWindowCloseButton.onClick.AddListener(CloseEquipmentWindow);
        }
        if (equipmentWindow != null) equipmentWindow.gameObject.SetActive(false);

        if (cellTemplate != null)
        {
            cellTemplate.gameObject.SetActive(false);
            for (int i = 0; i < GRID_SIZE; i++)
            {
                var cell = Instantiate(cellTemplate, cellTemplate.transform.parent);
                cell.gameObject.SetActive(true);
                cell.name = $"Cell_{i}";
                cells.Add(cell);
            }
        }
        if (prevPageButton != null) { prevPageButton.transition = Selectable.Transition.None; prevPageButton.onClick.AddListener(() => TurnPage(-1)); }
        if (nextPageButton != null) { nextPageButton.transition = Selectable.Transition.None; nextPageButton.onClick.AddListener(() => TurnPage(+1)); }
        if (skillButton != null) skillButton.onClick.AddListener(ToggleSkillTree);

        foodMinusButton?.onClick.AddListener(() => AdjustCarry(isFood: true, delta: -1));
        foodPlusButton?.onClick.AddListener(() => AdjustCarry(isFood: true, delta: +1));
        if (foodPolicyButton != null) foodPolicyButton.onClick.AddListener(CycleFoodPolicy);
        drugMinusButton?.onClick.AddListener(() => AdjustCarry(isFood: false, delta: -1));
        drugPlusButton?.onClick.AddListener(() => AdjustCarry(isFood: false, delta: +1));

        erosionMinusButton?.onClick.AddListener(() => AdjustErosionTarget(-EROSION_TARGET_STEP));
        erosionPlusButton?.onClick.AddListener(() => AdjustErosionTarget(+EROSION_TARGET_STEP));

        if (threatResponseButton == null) threatResponseButton = CreateThreatResponseButton();
        if (threatResponseButton != null) threatResponseButton.onClick.AddListener(CycleThreatResponse);

        foreach (var button in new[] { foodPolicyButton, threatResponseButton, skillButton })
            if (button != null) UiSpriteTheme.StyleButton(button.image, BottomHudLayout.ButtonColor);

        var theme = UiSpriteTheme.Current;
        foreach (var button in new[] { foodMinusButton, drugMinusButton, erosionMinusButton })
        {
            if (button == null) continue;
            UiSpriteTheme.StyleButton(button.image, BottomHudLayout.ButtonColor, compact: true);
            UiSpriteTheme.StyleIcon(button, theme?.minusIcon, Color.white);
        }
        foreach (var button in new[] { foodPlusButton, drugPlusButton, erosionPlusButton })
        {
            if (button == null) continue;
            UiSpriteTheme.StyleButton(button.image, BottomHudLayout.ButtonColor, compact: true);
            UiSpriteTheme.StyleIcon(button, theme?.plusIcon, Color.white);
        }
    }

    /// <summary>씬에 대응 버튼이 없으면 '음식 기준' 버튼을 복제해 바로 아래에 둔다</summary>
    private Button CreateThreatResponseButton()
    {
        if (foodPolicyButton == null) return null;
        var src = foodPolicyButton.transform as RectTransform;
        var copy = Instantiate(foodPolicyButton, src.parent);
        copy.name = "ThreatResponseButton";
        copy.onClick.RemoveAllListeners();
        var rt = copy.transform as RectTransform;
        if (src.parent != null && src.parent.GetComponent<LayoutGroup>() != null)
            rt.SetSiblingIndex(src.GetSiblingIndex() + 1);
        else
            rt.anchoredPosition = src.anchoredPosition - new Vector2(0f, src.rect.height + 4f);
        return copy;
    }

    private void RefreshThreatResponseLabel()
    {
        if (threatResponseButton == null) return;
        var label = threatResponseButton.GetComponentInChildren<TMP_Text>();
        if (label == null) return;
        var combat = selected != null ? selected.Combat : null;
        label.text = combat == null ? "적 접근: -"
                   : combat.IsThreatResponseForced ? "적 접근: 회피 (비폭력)"
                   : combat.ThreatResponse == ThreatResponse.Evade ? "적 접근: 회피" : "적 접근: 반격";
    }

    private void CycleThreatResponse()
    {
        var combat = selected != null ? selected.Combat : null;
        if (combat == null || combat.IsThreatResponseForced) return;
        combat.ThreatResponse = combat.ThreatResponse == ThreatResponse.Evade ? ThreatResponse.Counter : ThreatResponse.Evade;
        RefreshThreatResponseLabel();
    }

    public override void OnOpen()
    {
        base.OnOpen();
        BottomHudLayout.DockPanel((RectTransform)transform);
        page = 0;
        CloseEquipmentWindow();
        RebuildList();
        RefreshDetail();
        if (statsScroll != null) statsScroll.verticalNormalizedPosition = 1f;
        workPriorityBar?.Show(selected);
    }

    /// <summary>이 창을 닫으면 스킬 트리·장비 선택 창도 함께 닫습니다.</summary>
    public override void OnClose()
    {
        CloseSkillTree();
        CloseEquipmentWindow();
        base.OnClose();
    }

    private void OnDisable() => CloseEquipmentReassignDialog();

    private void ConfigureStatsViewport()
    {
        if (statsText == null) return;
        var text = (RectTransform)statsText.transform;
        var viewport = BottomHudLayout.MakeRect(text.parent, "EmployeeStatsViewport");
        viewport.SetSiblingIndex(text.GetSiblingIndex());
        BottomHudLayout.Place(viewport, Vector2.up, Vector2.up, new Vector2(338, -88), new Vector2(238, 199));
        BottomHudLayout.AddImage(viewport, Color.clear, raycast: true);
        viewport.gameObject.AddComponent<RectMask2D>();
        text.SetParent(viewport, false);
        text.anchorMin = Vector2.up;
        text.anchorMax = Vector2.one;
        text.pivot = new Vector2(0.5f, 1f);
        text.anchoredPosition = text.sizeDelta = Vector2.zero;
        statsText.raycastTarget = false;
        statsText.overflowMode = TextOverflowModes.Overflow;
        text.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        statsScroll = viewport.gameObject.AddComponent<ScrollRect>();
        statsScroll.viewport = viewport;
        statsScroll.content = text;
        statsScroll.horizontal = false;
        statsScroll.movementType = ScrollRect.MovementType.Clamped;
        statsScroll.scrollSensitivity = 28f;
    }

    private void Update()
    {
        if (!gameObject.activeSelf) return;

        // ESC: 스킬 트리·장비 선택 창이 열려 있으면 그것만, 아니면 이 창
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            if (equipmentReassignDialog != null) CloseEquipmentReassignDialog();
            else if (IsSkillTreeOpen) CloseSkillTree();
            else if (IsEquipmentWindowOpen) CloseEquipmentWindow();
            else if (UIManager.instance != null) UIManager.instance.HidePanel(panelType);
            else OnClose();
            return;
        }

        refreshTimer -= Time.unscaledDeltaTime;
        if (refreshTimer <= 0f)
        {
            refreshTimer = REFRESH_INTERVAL;
            RefreshDetail();
        }
    }

    #endregion

    #region 직원 목록

    private void RebuildList()
    {
        // 목록 행도 같은 이유로 즉시 비활성화 후 파괴 (Destroy는 프레임 끝이라 그 사이 낡은 행이 클릭되지 않도록)
        foreach (var go in listItems)
        {
            if (go == null) continue;
            go.SetActive(false);
            Destroy(go);
        }
        listItems.Clear();
        rowByEmployee.Clear();

        if (listItemTemplate == null || EmployeeManager.instance == null) return;

        Employee firstAlive = null;
        foreach (var emp in EmployeeManager.instance.AllEmployees)
        {
            if (emp == null || emp.State == EmployeeState.Dead) continue;
            if (firstAlive == null) firstAlive = emp;

            var row = Instantiate(listItemTemplate, listItemTemplate.transform.parent);
            row.gameObject.SetActive(true);
            var label = row.GetComponentInChildren<TMP_Text>();
            if (label != null) label.text = emp.DisplayName;
            Employee captured = emp;
            row.onClick.AddListener(() => Select(captured));
            listItems.Add(row.gameObject);

            var rowImage = row.GetComponent<Image>();
            if (rowImage != null) rowByEmployee[captured] = rowImage;
        }

        // 선택 직원이 죽었거나 없으면 첫 직원 선택
        if (selected == null || selected.State == EmployeeState.Dead)
            selected = firstAlive;

        RefreshListHighlight();
    }

    /// <summary>선택된 직원의 행만 밝게 칠합니다.</summary>
    private void RefreshListHighlight()
    {
        foreach (var pair in rowByEmployee)
        {
            if (pair.Value == null) continue;
            pair.Value.color = pair.Key == selected ? ROW_SELECTED : ROW_NORMAL;
        }
    }

    /// <summary>이 직원을 고른 채로 직원 관리창을 연다 (다른 곳에서 — 예: '낡은 옷' 경고 목록)</summary>
    public static void OpenFor(Employee emp)
    {
        var ui = UIManager.instance;
        if (ui == null || emp == null) return;
        var panel = ui.GetPanel<EmployeeManagePanel>(UIPanelType.EmployeeUI);
        if (panel == null) return;
        FindFirstObjectByType<BottomBarUI>()?.HideMenus(UIPanelType.EmployeeUI);
        panel.selected = emp;
        ui.ShowPanel(UIPanelType.EmployeeUI, isPopup: false);
        panel.Select(emp);
    }

    private void Select(Employee emp)
    {
        bool changedEmployee = selected != emp;
        if (changedEmployee) CloseEquipmentReassignDialog();
        selected = emp;
        RefreshListHighlight();
        RefreshDetail();
        if (changedEmployee && statsScroll != null) statsScroll.verticalNormalizedPosition = 1f;
        if (IsSkillTreeOpen) skillPanel.Setup(selected); // 열린 스킬 트리도 새 직원으로

        // 주기 갱신(RefreshDetail)이 아니라 여기서만 다시 그린다 —
        // 0.5초마다 새로 그리면 드래그 중인 박스가 그대로 파괴된다
        workPriorityBar?.Show(selected);
    }

    #endregion

    #region 상세 표시

    /// <summary>특성 목록 + 전투 결격 표시</summary>
    private string BuildTraitLine()
    {
        var traits = selected != null && selected.Data != null ? selected.Data.traits : null;
        if (traits == null || traits.Count == 0) return "";
        var names = new System.Collections.Generic.List<string>();
        foreach (var t in traits) if (t != null) names.Add(t.traitName);
        bool nonViolent = selected.StatsController != null && selected.StatsController.IsNonViolent;
        return "\n특성: " + string.Join(", ", names) + (nonViolent ? "\n결격: 전투" : "");
    }

    private void RefreshDetail()
    {
        if (selected == null)
        {
            if (nameText != null) nameText.text = "직원 없음";
            if (statsText != null) statsText.text = "";
            RefreshEquipmentGrid();
            return;
        }

        if (nameText != null) nameText.text = $"{selected.DisplayName}  Lv.{selected.Level}";

        if (statsText != null)
        {
            var stats = selected.Stats;
            var needs = selected.Needs;
            var erosionCtrl = selected.GetComponent<EmployeeErosionController>();
            string stage = erosionCtrl != null ? erosionCtrl.CurrentStage.ToString() : "-";

            var equip = selected.Equipment;
            var temperature = selected.GetComponent<EmployeeTemperature>();
            string tolerance = $"견딜 수 있는 침식 {(erosionCtrl != null ? erosionCtrl.ErosionTolerance : 0f):F0}"
                             + (temperature != null ? $" · 온도 {temperature.LastToleratedMax:F0}도" : "")
                             + (equip != null && equip.GetTotalDamageReduction() > 0f ? $" · 피해 감소 {equip.GetTotalDamageReduction():F0}%" : "");

            statsText.text =
                $"체력  {stats.health:F0} / {stats.maxHealth:F0}\n" +
                $"정신  {stats.mental:F0} / {stats.maxMental:F0}{BuildMentalDetail()}\n" +
                $"침식  {selected.ErosionLevel:F0} / 200  ({stage})\n" +
                BuildErosionDetail(erosionCtrl) +
                $"재미  {needs.fun:F0} / 100\n" +
                $"수면(피로)  {needs.fatigue:F0} / 100\n" +
                tolerance + BuildTraitLine();
        }

        RefreshSlotLabels();
        RefreshCarryLabels();
        RefreshThreatResponseLabel();
        RefreshErosionTargetLabel();
        RefreshEquipmentGrid();
    }

    /// <summary>
    /// 침식이 어디서 얼마나 쌓였는지를 출처별로 펼칩니다.
    /// 예: "  자연 침식 +3.0" / "  제놉스 A 오라침식 +7.0"
    /// </summary>
    private string BuildErosionDetail(EmployeeErosionController erosionCtrl)
    {
        if (erosionCtrl == null) return string.Empty;

        var sources = erosionCtrl.ErosionSources;
        if (sources == null || sources.Count == 0) return string.Empty;

        var sb = new System.Text.StringBuilder();
        foreach (var s in sources)
        {
            if (s == null || s.amount < 0.05f) continue;
            sb.Append($"    {s.displayName}  +{s.amount:F1}\n");
        }
        return sb.ToString();
    }

    /// <summary>
    /// 정신력이 기본값에서 얼마나, 왜 벗어나 있는지를 보여줍니다.
    /// 예: " (기본 50 · 굶주림 -25)"
    /// </summary>
    private string BuildMentalDetail()
    {
        var statsCtrl = selected != null ? selected.StatsController : null;
        if (statsCtrl == null) return string.Empty;

        var mods = statsCtrl.MentalModifiers;
        string expect = $"기대감 {EmployeeStatsController.ExpectationLabel(statsCtrl.Expectation)} · 기본 {statsCtrl.BaseMental:F0}";
        if (mods == null || mods.Count == 0)
            return $"  ({expect})";

        var sb = new System.Text.StringBuilder();
        sb.Append($"  ({expect}");
        foreach (var m in mods)
        {
            if (m == null) continue;
            // 시간형은 남은 시간을 함께 보여준다 — '정신차림'이 언제 풀리는지가
            // 위험 작업 타이밍을 잡는 근거이므로 숫자로 보이는 편이 낫다.
            if (m.IsConditional)
                sb.Append($" · {m.displayName} {m.value:+0.#;-0.#}");
            else
                sb.Append($" · {m.displayName} {m.value:+0.#;-0.#} ({m.remainingTime:F0}초)");
        }
        sb.Append(')');
        return sb.ToString();
    }

    private void RefreshSlotLabels()
    {
        if (slotButtons == null || selected == null) return;

        var equipment = selected.GetComponent<EmployeeEquipment>();
        for (int i = 0; i < slotButtons.Length && i < displaySlots.Length; i++)
        {
            var button = slotButtons[i];
            if (button == null) continue;

            var slot = displaySlots[i];
            var data = equipment?.GetItemInSlot(slot);
            Transform iconT = button.transform.Find("Icon");
            Transform labelT = button.transform.Find("Label");
            var icon = iconT != null ? iconT.GetComponent<Image>() : null;
            var label = labelT != null ? labelT.GetComponent<TMP_Text>() : button.GetComponentInChildren<TMP_Text>();

            // 착용 장비가 있으면 그림(없으면 이름), 비어 있으면 칸 이름
            Sprite sprite = data?.itemData != null ? data.itemData.itemIcon : null;
            if (icon != null) { icon.sprite = sprite; icon.enabled = sprite != null; }
            if (label != null)
                label.text = data == null ? EquipmentSlotNames.Label(slot)
                           : sprite != null ? "" : data.itemData?.itemName;

            var theme = UiSpriteTheme.Current;
            var slotFrame = windowSlot == slot ? theme?.selectedSlot : theme?.slot;
            if (!UiSpriteTheme.Apply(button.image, slotFrame, Color.white) && button.targetGraphic != null)
                button.targetGraphic.color = windowSlot == slot ? SLOT_ON : SLOT_OFF;
        }
    }

    private void RefreshCarryLabels()
    {
        var work = selected != null ? selected.GetComponent<EmployeeWork>() : null;
        if (foodCountText != null)
            foodCountText.text = work != null ? $"{work.HeldFoodCount}/{work.DesiredFoodCount}" : "-";
        if (drugCountText != null)
            drugCountText.text = work != null ? $"{work.HeldDrugCount}/{work.DesiredDrugCount}" : "-";
        if (foodPolicyButton != null)
        {
            var label = foodPolicyButton.GetComponentInChildren<TMP_Text>();
            if (label != null)
                label.text = work == null ? "-" : work.FoodPolicy == FoodCarryPolicy.CookedOnly ? "조리 음식만" : "아무 음식";
        }
    }

    private void CycleFoodPolicy()
    {
        var work = selected != null ? selected.GetComponent<EmployeeWork>() : null;
        if (work == null) return;
        work.FoodPolicy = work.FoodPolicy == FoodCarryPolicy.CookedOnly ? FoodCarryPolicy.Any : FoodCarryPolicy.CookedOnly;
        RefreshCarryLabels();
    }

    private void AdjustCarry(bool isFood, int delta)
    {
        var work = selected != null ? selected.GetComponent<EmployeeWork>() : null;
        if (work == null) return;

        if (isFood) work.DesiredFoodCount += delta;
        else        work.DesiredDrugCount += delta;
        RefreshCarryLabels();
    }

    /// <summary>
    /// 침식 유지 수치를 표시합니다.
    ///
    /// 자연 회복 하한 이상으로 설정하면 자연 회복만으로 조건이 충족돼 직원이 세척하러
    /// 가지 않습니다 — 설정이 무력화된 것처럼 보이므로 그 사실을 라벨에 직접 알립니다.
    /// </summary>
    private void RefreshErosionTargetLabel()
    {
        if (erosionTargetText == null) return;

        var erosion = selected != null ? selected.ErosionController : null;
        if (erosion == null) { erosionTargetText.text = "침식 유지: -"; return; }

        float target = erosion.ErosionMaintainTarget;
        float floor = ErosionManager.instance != null
            ? ErosionManager.instance.EffectiveRecoveryFloor
            : 50f;

        string warn = target >= floor
            ? $"  <color=#E0A030>(자연 회복 하한 {floor:F0} 이상 — 세척하러 가지 않음)</color>"
            : string.Empty;

        erosionTargetText.text = $"침식 유지: {target:F0}{warn}";
    }

    private void AdjustErosionTarget(float delta)
    {
        var erosion = selected != null ? selected.ErosionController : null;
        if (erosion == null) return;

        erosion.ErosionMaintainTarget += delta;   // 프로퍼티가 범위를 보정
        RefreshErosionTargetLabel();

        // 다른 설정 변경과 동일하게 즉시 재평가시킨다 (지금이 세척 시간대일 수 있음)
        selected.GetComponent<EmployeeAI>()?.ForceReevaluate();
    }

    public static string GetSlotDisplayName(EquipmentSlot slot) => EquipmentSlotNames.Label(slot);

    #endregion

    #region 장비 그리드

    /// <summary>선택한 칸의 장비를 다시 모아 현재 페이지를 그립니다 (주기 갱신에서 호출, 창이 닫혀 있으면 생략).</summary>
    private void RefreshEquipmentGrid()
    {
        if (cells.Count == 0 || !IsEquipmentWindowOpen) return;

        entries = EquipmentListing.CollectAll().FindAll(InWindowSlot);
        int pages = Mathf.Max(1, Mathf.CeilToInt(entries.Count / (float)GRID_SIZE));
        page = Mathf.Clamp(page, 0, pages - 1);

        var mgr = EquipmentStorageManager.instance;
        bool hasArmory = mgr != null && mgr.HasArmory();
        string blockReason = null; // 이 페이지에 특성상 못 입는 장비가 있으면 그 이유

        for (int i = 0; i < cells.Count; i++)
        {
            int idx = page * GRID_SIZE + i;
            var entry = idx < entries.Count ? entries[idx] : null;

            // 보관소 장비 → 선택 직원에게 장착 / 선택 직원이 입은 장비 → 해제 / 다른 직원이 입은 장비 → 불가
            bool mine = entry != null && entry.wearer == selected;
            string block = entry != null && !entry.IsWorn && selected != null && selected.Equipment != null
                ? selected.Equipment.GetEquipBlockReason(entry.data) : null;
            if (block != null) blockReason = block;
            bool usable = entry != null && selected != null && hasArmory && (!entry.IsWorn || mine) && block == null;
            EquipmentEntry captured = entry;
            cells[i].Bind(entry, usable, () => OnCellClicked(captured), () => OnCellInfo(captured));
        }

        if (pageText != null) pageText.text = $"{page + 1}/{pages}";
        SetArrow(prevPageButton, page > 0);
        SetArrow(nextPageButton, page < pages - 1);

        if (gridHintText != null)
            gridHintText.text = !hasArmory ? "! 장비 보관소 없음 — 장착 불가"
                              : blockReason != null ? "! " + blockReason
                              : "";
    }

    /// <summary>장비 선택 창이 보여 주는 칸의 장비인지</summary>
    private bool InWindowSlot(EquipmentEntry e) => e.data != null && windowSlot.HasValue && e.data.slot == windowSlot.Value;

    private bool IsEquipmentWindowOpen => equipmentWindow != null && equipmentWindow.gameObject.activeSelf;

    /// <summary>칸 버튼 — 그 칸의 장비 선택 창을 엽니다. 같은 칸을 다시 누르면 닫습니다. 스킬 트리는 닫힙니다.</summary>
    private void ToggleEquipmentWindow(EquipmentSlot slot)
    {
        if (equipmentWindow == null) return;
        if (IsEquipmentWindowOpen && windowSlot == slot) { CloseEquipmentWindow(); return; }

        if (IsSkillTreeOpen) skillPanel.OnClose();
        windowSlot = slot;
        page = 0;
        equipmentWindow.gameObject.SetActive(true);
        if (equipmentWindowTitle != null) equipmentWindowTitle.text = $"{EquipmentSlotNames.Label(slot)} 장비";
        RefreshSlotLabels();
        RefreshEquipmentGrid();
    }

    private void CloseEquipmentWindow()
    {
        CloseEquipmentReassignDialog();
        windowSlot = null;
        if (equipmentWindow != null) equipmentWindow.gameObject.SetActive(false);
        RefreshSlotLabels();
    }

    private void TurnPage(int delta)
    {
        page += delta;
        RefreshEquipmentGrid();
    }

    private static void SetArrow(Button button, bool enabled)
    {
        if (button == null) return;
        button.interactable = enabled;
        if (button.targetGraphic != null) button.targetGraphic.color = enabled ? ARROW_ON : ARROW_OFF;
    }

    /// <summary>칸 클릭 — 보관소 장비면 장착 지시, 선택 직원이 입은 장비면 해제 지시.</summary>
    private void OnCellClicked(EquipmentEntry entry)
    {
        if (selected == null || entry == null || entry.data == null) return;
        if (entry.IsWorn && entry.wearer != selected) return;
        if (!selected.TryGetComponent(out EmployeeAI ai)) return;

        int instanceId = entry.IsWorn ? 0 : entry.instance.instanceId;
        var storage = EquipmentStorageManager.instance;
        var owner = storage != null ? storage.GetReservedEmployee(instanceId) : null;
        if (owner != null && owner != selected && PlayerPrefs.GetInt(SKIP_EQUIPMENT_REASSIGN_CONFIRM, 0) == 0)
        {
            ShowEquipmentReassignDialog(entry, owner, ai);
            return;
        }

        ai.RequestEquipChange(entry.data.slot, instanceId, owner);
        RefreshDetail();
    }

    private void ShowEquipmentReassignDialog(EquipmentEntry entry, Employee owner, EmployeeAI recipient)
    {
        CloseEquipmentReassignDialog();
        equipmentReassignDialog = new GameObject("EquipmentReassignDialog", typeof(Canvas),
            typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = equipmentReassignDialog.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 900;
        var scaler = equipmentReassignDialog.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);

        var dim = new GameObject("Dim", typeof(Image));
        dim.transform.SetParent(canvas.transform, false);
        var dimRect = (RectTransform)dim.transform;
        dimRect.anchorMin = Vector2.zero;
        dimRect.anchorMax = Vector2.one;
        dimRect.offsetMin = dimRect.offsetMax = Vector2.zero;
        dim.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.65f);

        var panel = new GameObject("Panel", typeof(RectTransform));
        panel.transform.SetParent(canvas.transform, false);
        RuntimeUI.SetupPanel(panel.transform, 460f);
        RuntimeUI.Text(panel.transform, "장비 배정 변경", 24f);
        RuntimeUI.Text(panel.transform, $"{owner.DisplayName}에게 예약된 {entry.Name} 장비를\n{selected.DisplayName}에게 다시 배정할까요?", 17f);

        var row = RuntimeUI.Row(panel.transform, 8f);
        row.gameObject.AddComponent<Image>().color = Color.clear;
        var toggle = row.gameObject.AddComponent<Toggle>();
        var box = new GameObject("Box", typeof(Image), typeof(LayoutElement));
        box.transform.SetParent(row, false);
        var layout = box.GetComponent<LayoutElement>();
        layout.minWidth = 24f;
        var boxImage = box.GetComponent<Image>();
        boxImage.color = RuntimeUI.BTN;
        var checkmark = new GameObject("Checked", typeof(Image)).GetComponent<Image>();
        checkmark.transform.SetParent(box.transform, false);
        checkmark.color = Color.white;
        checkmark.raycastTarget = false;
        var checkRect = checkmark.rectTransform;
        checkRect.anchorMin = checkRect.anchorMax = new Vector2(0.5f, 0.5f);
        checkRect.sizeDelta = new Vector2(12f, 12f);
        toggle.targetGraphic = boxImage;
        toggle.graphic = checkmark;
        toggle.SetIsOnWithoutNotify(false);
        RuntimeUI.Text(row, "다음부터 이 알림 안 보기", 16f, flexible: true);

        var buttons = RuntimeUI.Row(panel.transform, 8f);
        RuntimeUI.Btn(buttons, "취소", 100f, CloseEquipmentReassignDialog, RuntimeUI.BTN);
        RuntimeUI.Btn(buttons, "배정 변경", 120f, () =>
        {
            bool skip = toggle.isOn;
            CloseEquipmentReassignDialog();
            if (recipient != null && recipient.RequestEquipChange(entry.data.slot, entry.instance.instanceId, owner) && skip)
            {
                PlayerPrefs.SetInt(SKIP_EQUIPMENT_REASSIGN_CONFIRM, 1);
                PlayerPrefs.Save();
            }
            RefreshDetail();
        }, RuntimeUI.BTN_ON);
    }

    private void CloseEquipmentReassignDialog()
    {
        if (equipmentReassignDialog == null) return;
        equipmentReassignDialog.SetActive(false);
        Destroy(equipmentReassignDialog);
        equipmentReassignDialog = null;
    }

    /// <summary>
    /// 장비 정보(i) — 아이템 정보 창을 그 칸 옆에 띄우고, 능력치·내구도·<b>지금 있는 곳</b>을 덧붙입니다.
    /// 있는 곳은 착용 중이면 직원 이름, 아니면 보관소 이름입니다.
    /// </summary>
    private void OnCellInfo(EquipmentEntry entry)
    {
        if (entry == null || entry.data == null || entry.data.itemData == null) return;

        var lines = new List<string>();
        var quality = entry.instance.quality;
        float qm = entry.instance.QualityMultiplier;
        if (!entry.data.IsConsumable)
            lines.Add($"품질 {EquipmentQualities.Label(quality)} (성능·내구도 ×{qm:0.##})"
                      + (EmployeeEquipment.CanRepair(entry.instance) ? " · 수선 가능" : ""));
        if (!string.IsNullOrWhiteSpace(entry.data.description)) lines.Add(entry.data.description);
        if (entry.data.slot == EquipmentSlot.Weapon && entry.data.Damage > 0f) lines.Add($"피해 {entry.data.Damage * qm:F1}");
        if (entry.data.ErosionTolerance > 0) lines.Add($"견딜 수 있는 침식 {Mathf.RoundToInt(entry.data.ErosionTolerance * qm)} (착용 장비 합산)");
        if (entry.data.heatTolerance > 0) lines.Add($"견딜 수 있는 온도 +{Mathf.RoundToInt(entry.data.heatTolerance * qm)}도 (맨몸 기준에 합산)");
        if (entry.data.coldProtectionLevel > 0) lines.Add($"방한 +{entry.data.coldProtectionLevel}");
        if (entry.data.passiveEffects != null)
        {
            if (entry.data.DamageReduction > 0f) lines.Add($"피해 감소 {entry.data.DamageReduction * qm:F0}% (착용 장비 합산)");
            if (entry.data.passiveEffects.workTypeModifiers != null)
                foreach (var m in entry.data.passiveEffects.workTypeModifiers)
                    lines.Add($"{WorkTypeCategory.GetDisplayName(m.workType)} 속도 {m.speedModifier:+0;-0}%");
            if (entry.data.passiveEffects.ignoreWaterSlow) lines.Add("물속 감속 무시");
        }
        if (entry.data.statModifier.moveSpeedModifier != 0f) lines.Add($"이동 속도 {entry.data.statModifier.moveSpeedModifier:+0;-0}%");
        if (entry.data.IsConsumable)
        {
            var c = entry.data.consumable;
            string when = c.trigger == ConsumableTrigger.LowHealth ? $"체력 {c.threshold * 100f:F0}% 이하일 때" : $"침식이 유지 수치+{c.threshold:F0} 이상일 때";
            string what = (c.healthRestore > 0f ? $"체력 +{c.healthRestore:F0} " : "") + (c.erosionReduce > 0f ? $"침식 -{c.erosionReduce:F0}" : "");
            lines.Add($"1회용 — {when} 저절로 사용 ({what.Trim()})");
        }
        if (!entry.data.indestructible)
            lines.Add($"내구도 {Mathf.CeilToInt(entry.instance.durability)}/{Mathf.CeilToInt(entry.instance.MaxDurability(entry.data))}");

        var storage = EquipmentStorageManager.instance;
        lines.Add(entry.IsWorn
            ? $"착용 중: {entry.wearer.DisplayName}"
            : $"보관 위치: {(storage != null ? storage.GetStorageName(entry.instance) : "보관소")}");
        if (entry.reservedEmployee != null) lines.Add($"예약 직원: {entry.reservedEmployee.DisplayName}");

        EquipmentCell cell = cells.Find(c => c != null && c.Entry == entry);
        if (cell != null)
            ItemInfoPopup.ShowForRect(entry.data.itemData, (RectTransform)cell.transform, string.Join("\n", lines));
    }

    #endregion

    #region 스킬 트리 (옆에 붙이기)

    private bool IsSkillTreeOpen => skillPanel != null && skillPanel.gameObject.activeSelf;

    private void ToggleSkillTree()
    {
        if (IsSkillTreeOpen) { CloseSkillTree(); return; }
        if (selected == null || UIManager.instance == null) return;
        if (IsEquipmentWindowOpen) CloseEquipmentWindow();

        skillPanel = UIManager.instance.GetPanel<SkillTreePanel>(UIPanelType.SkillTreeUI);
        if (skillPanel == null) { Debug.LogWarning("[EmployeeManagePanel] SkillTreePanel이 UIManager에 등록되지 않았습니다."); return; }

        skillPanel.Setup(selected); // Setup이 OnOpen까지 호출
        var employeePanel = (RectTransform)transform;
        var skills = (RectTransform)skillPanel.transform;
        float scale = employeePanel.localScale.x;
        var position = employeePanel.anchoredPosition +
            new Vector2(employeePanel.rect.width + skillGap, employeePanel.rect.height) * scale;
        skills.localScale = employeePanel.localScale;
        BottomHudLayout.Place(skills, Vector2.zero, Vector2.up, position, skills.rect.size);
    }

    private void CloseSkillTree()
    {
        if (IsSkillTreeOpen) skillPanel.OnClose();
    }

    #endregion
}
