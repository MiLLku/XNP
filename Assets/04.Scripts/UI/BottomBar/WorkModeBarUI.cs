using System;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 작업 모드 선택 바.
/// 하단 바 위에 표시되며, 채광/수확/벌목/제초/건설/철거 모드를 선택하고 취소할 수 있습니다.
/// </summary>
public class WorkModeBarUI : MonoBehaviour
{
    [Header("모드 버튼")]
    [SerializeField] private Button mineButton;
    [SerializeField] private Button harvestButton;
    [SerializeField] private Button chopButton;
    [SerializeField] private Button weedButton;
    [SerializeField] private Button buildButton;
    [SerializeField] private Button demolishButton;

    [Header("취소")]
    [SerializeField] private Button cancelButton;

    /// <summary>상호작용 모드 메시지 구독 핸들</summary>
    private IDisposable modeSubscription;

    private void Awake()
    {
        ConfigureLayout();
        mineButton?.onClick.AddListener(()     => EnterMode(InteractionManager.InteractMode.Mine));
        harvestButton?.onClick.AddListener(()  => EnterMode(InteractionManager.InteractMode.Harvest));
        chopButton?.onClick.AddListener(()     => EnterMode(InteractionManager.InteractMode.Chop));
        weedButton?.onClick.AddListener(()     => EnterMode(InteractionManager.InteractMode.Weed));
        buildButton?.onClick.AddListener(()    => EnterMode(InteractionManager.InteractMode.Build));
        demolishButton?.onClick.AddListener(() => EnterMode(InteractionManager.InteractMode.Demolish));
        cancelButton?.onClick.AddListener(Close);

        // 여기서 자신을 끄면 안 된다.
        // 씬에 비활성으로 저장되어 있으므로 Awake는 '첫 활성화 시점'에 실행되는데,
        // 그때 다시 꺼버리면 첫 클릭이 통째로 무시되어 두 번 눌러야 열렸다.
        // 시작 시 닫힌 상태는 씬에 비활성으로 저장해 두는 것으로 보장한다.
    }

    private void OnEnable()
    {
        BottomHudLayout.Dock((RectTransform)transform, BottomHudLayout.PanelBottom, new Vector2(550f, BottomHudLayout.CommandHeight));
        modeSubscription = GameMessageBus.Subscribe<InteractionModeChangedMessage>(m => OnModeChanged(m.mode));
        RefreshHighlights();
    }

    private void OnDisable()
    {
        modeSubscription?.Dispose();
        modeSubscription = null;
    }

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.Escape))
            Close();
    }

    public bool IsOpen => gameObject.activeSelf;

    public void Toggle()
    {
        if (IsOpen) Close();
        else gameObject.SetActive(true);
    }

    private void ConfigureLayout()
    {
        if (buildButton == null) return;
        var root = (RectTransform)transform;
        var background = BottomHudLayout.AddImage(root, BottomHudLayout.PanelColor, raycast: true);
        UiSpriteTheme.AddFrame(background, UiSpriteTheme.Current?.bar);

        var container = (RectTransform)buildButton.transform.parent;
        BottomHudLayout.Inset(container, 12, 8, 12, 8);
        var layout = container.GetComponent<HorizontalLayoutGroup>();
        layout.padding = new RectOffset(0, 0, 0, 0);
        layout.spacing = 10;
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandWidth = layout.childForceExpandHeight = false;

        var buttons = new[] { buildButton, mineButton, chopButton, harvestButton, weedButton, demolishButton, cancelButton };
        string[] labels = { "건설", "채광", "벌목", "수확", "제초", "철거", "×" };
        for (int i = 0; i < buttons.Length; i++)
        {
            var button = buttons[i];
            if (button == null) continue;
            button.transform.SetParent(container, false);
            button.transform.SetAsLastSibling();
            BottomHudLayout.StyleRoundButton(button, labels[i], 64f, button == cancelButton);
        }
    }

    private void EnterMode(InteractionManager.InteractMode mode)
    {
        var interaction = InteractionManager.instance;
        if (interaction == null) return;
        if (mode == InteractionManager.InteractMode.Build && interaction.GetCurrentMode() == mode)
        {
            var ui = UIManager.instance;
            if (ui?.IsPanelActive(UIPanelType.ConstructionUI) == false)
            {
                ConstructionManager.instance?.ExitPlacementMode();
                ui.ShowPanel(UIPanelType.ConstructionUI, isPopup: false);
            }
        }
        else
        {
            interaction.SetMode(mode);
        }
        RefreshHighlights();
    }

    public void Close()
    {
        InteractionManager.instance?.SetMode(InteractionManager.InteractMode.Normal);
        gameObject.SetActive(false);
    }

    private void OnModeChanged(InteractionManager.InteractMode mode)
    {
        if (mode == InteractionManager.InteractMode.Normal)
            gameObject.SetActive(false);
        else
            RefreshHighlights();
    }

    private void RefreshHighlights()
    {
        var mode = InteractionManager.instance?.GetCurrentMode()
                   ?? InteractionManager.InteractMode.Normal;
        SetHighlight(mineButton,     mode == InteractionManager.InteractMode.Mine);
        SetHighlight(harvestButton,  mode == InteractionManager.InteractMode.Harvest);
        SetHighlight(chopButton,     mode == InteractionManager.InteractMode.Chop);
        SetHighlight(weedButton,     mode == InteractionManager.InteractMode.Weed);
        SetHighlight(buildButton,    mode == InteractionManager.InteractMode.Build);
        SetHighlight(demolishButton, mode == InteractionManager.InteractMode.Demolish);
    }

    private static void SetHighlight(Button btn, bool active)
    {
        if (btn == null) return;
        var img = btn.GetComponent<Image>();
        if (img != null) BottomHudLayout.SetRoundState(btn, active);
    }
}
