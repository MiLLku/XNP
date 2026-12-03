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
    [SerializeField] private Button codexButton;

    [SerializeField] private WorkModeBarUI workModeBar;
    [SerializeField] private ZoneModeBarUI zoneModeBar;
    private XenopsCodexPanel codex;

    private static readonly UIPanelType[] MainPanels =
    {
        UIPanelType.ResearchTreeUI, UIPanelType.ScheduleUI, UIPanelType.EmployeeUI
    };

    private void Awake()
    {
        BottomHudLayout.Dock((RectTransform)transform, BottomHudLayout.Bottom, new Vector2(480f, 76f));
        researchButton?.onClick.AddListener(() => TogglePanel(UIPanelType.ResearchTreeUI));
        scheduleButton?.onClick.AddListener(() => TogglePanel(UIPanelType.ScheduleUI));
        employeeButton?.onClick.AddListener(() => TogglePanel(UIPanelType.EmployeeUI));
        workButton?.onClick.AddListener(OnWorkClicked);
        zoneButton?.onClick.AddListener(OnZoneClicked);
        codexButton?.onClick.AddListener(ToggleCodex);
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
