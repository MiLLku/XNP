using UnityEngine;
using UnityEngine.UI;

/// <summary>게임 화면 하단의 기본 메뉴와 메뉴 간 전환을 맡는다.</summary>
public class BottomBarUI : MonoBehaviour
{
    [SerializeField] private Button researchButton;
    [SerializeField] private Button workButton;
    [SerializeField] private Button scheduleButton;
    [SerializeField] private Button employeeButton;
    [SerializeField] private Button zoneButton;

    [SerializeField] private WorkModeBarUI workModeBar;
    [SerializeField] private ZoneModeBarUI zoneModeBar;
    private Button codexButton;
    private XenopsCodexPanel codex;

    private static readonly UIPanelType[] MainPanels =
    {
        UIPanelType.ResearchTreeUI, UIPanelType.ScheduleUI, UIPanelType.EmployeeUI
    };

    private void Awake()
    {
        ConfigureLayout();
        researchButton?.onClick.AddListener(() => TogglePanel(UIPanelType.ResearchTreeUI));
        scheduleButton?.onClick.AddListener(() => TogglePanel(UIPanelType.ScheduleUI));
        employeeButton?.onClick.AddListener(() => TogglePanel(UIPanelType.EmployeeUI));
        workButton?.onClick.AddListener(OnWorkClicked);
        zoneButton?.onClick.AddListener(OnZoneClicked);
    }

    private void ConfigureLayout()
    {
        if (workButton == null) return;

        var rect = (RectTransform)transform;
        BottomHudLayout.Dock(rect, BottomHudLayout.Bottom, new Vector2(480f, 76f));
        var container = (RectTransform)workButton.transform.parent;
        BottomHudLayout.Inset(container, 0, 0, 0, 0);
        var layout = container.GetComponent<HorizontalLayoutGroup>();
        layout.padding = new RectOffset(0, 0, 0, 0);
        layout.spacing = 9f;
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childForceExpandWidth = layout.childForceExpandHeight = false;
        layout.childControlWidth = layout.childControlHeight = true;

        var buttons = new[] { workButton, researchButton, zoneButton, scheduleButton, employeeButton };
        string[] labels = { "명령", "연구", "구역", "일정", "직원" };
        for (int i = 0; i < buttons.Length; i++)
        {
            if (buttons[i] == null) continue;
            buttons[i].transform.SetSiblingIndex(i);
            BottomHudLayout.StyleRoundButton(buttons[i], labels[i], 70f);
        }

        codexButton = RuntimeUI.Btn(container, "도감", 70f, ToggleCodex, BottomHudLayout.ButtonColor);
        codexButton.name = "CodexBtn";
        BottomHudLayout.StyleRoundButton(codexButton, "도감", 70f);
    }

    private void LateUpdate()
    {
        var ui = UIManager.instance;
        SetSelected(workButton, workModeBar != null && workModeBar.IsOpen);
        SetSelected(zoneButton, zoneModeBar != null && zoneModeBar.IsOpen);
        SetSelected(researchButton, ui?.IsPanelActive(UIPanelType.ResearchTreeUI) == true);
        SetSelected(scheduleButton, ui?.IsPanelActive(UIPanelType.ScheduleUI) == true);
        SetSelected(employeeButton, ui?.IsPanelActive(UIPanelType.EmployeeUI) == true);
        SetSelected(codexButton, codex != null && codex.IsOpen);
    }

    private static void SetSelected(Button button, bool selected)
    {
        if (button != null)
            button.image.color = selected ? BottomHudLayout.SelectedColor : BottomHudLayout.ButtonColor;
    }

    private void TogglePanel(UIPanelType type)
    {
        var ui = UIManager.instance;
        if (ui == null) return;
        bool open = !ui.IsPanelActive(type);
        HideMenus();
        if (open) ui.ShowPanel(type, isPopup: false);
    }

    private void OnWorkClicked()
    {
        if (workModeBar == null) return;
        bool open = !workModeBar.IsOpen;
        HideMenus();
        if (open) workModeBar.Toggle();
    }

    private void OnZoneClicked()
    {
        if (zoneModeBar == null) return;
        bool open = !zoneModeBar.IsOpen;
        HideMenus();
        if (open) zoneModeBar.Toggle();
    }

    private void ToggleCodex()
    {
        bool open = codex == null || !codex.IsOpen;
        HideMenus();
        if (!open) return;
        if (codex == null)
            codex = BottomHudLayout.MakeRect(transform.parent, "XenopsCodexPanel").gameObject.AddComponent<XenopsCodexPanel>();
        codex.Show();
    }

    internal void HideMenus(UIPanelType? keep = null)
    {
        if (codex != null && codex.IsOpen) codex.Hide();
        if (workModeBar != null && workModeBar.IsOpen) workModeBar.Close();
        if (zoneModeBar != null && zoneModeBar.IsOpen) zoneModeBar.Toggle();
        var ui = UIManager.instance;
        if (ui == null) return;
        foreach (var panel in MainPanels)
            if (panel != keep && ui.IsPanelActive(panel)) ui.HidePanel(panel);
    }
}
