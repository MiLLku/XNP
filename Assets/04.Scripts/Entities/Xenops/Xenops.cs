using System;
using UnityEngine;

/// <summary>
/// 제노프스 엔티티 코디네이터.
/// Employee.cs 패턴을 따라 서브 컴포넌트를 조율하며,
/// 외부 시스템에 대한 파사드 역할을 합니다.
///
/// 서브 컴포넌트:
///   - XenopsInterpretation: 해석도 경험치/레벨업
///   - XenopsEffectController: 효과 계산 및 적용
///   - IXenopsBehavior: 타입별 행동 (프리팹에 부착)
///
/// 상태 흐름:
///   Idle → Active → (Subdued / Equipped / Dormant)
/// </summary>
public class Xenops : MonoBehaviour
{
    #region 필드

    [Header("제노프스 정보")]
    [SerializeField] private XenopsData xenopsData;
    [SerializeField] private int instanceId;
    [SerializeField] private XenopsState currentState = XenopsState.Idle;

    [Header("디버그")]
    [SerializeField] private bool showDebugInfo = false;

    // 서브 컴포넌트 참조
    private XenopsInterpretation interpretation;
    private XenopsEffectController effectController;
    private IXenopsBehavior behavior;
    private SpriteRenderer spriteRenderer;

    // 잠입체 전용: 잠입 대상 건물
    private Building infiltratedBuilding;
    private int infiltratedBuildingInstanceId;

    #endregion

    #region 이벤트

    public event Action<XenopsState> OnStateChanged;
    public event Action<int> OnInterpretationLevelUp;

    #endregion

    #region 프로퍼티 — 식별

    /// <summary>런타임 고유 ID</summary>
    public int InstanceId => instanceId;

    /// <summary>표시 이름</summary>
    public string DisplayName => xenopsData != null ? xenopsData.xenopsName : "Unknown Xenops";

    /// <summary>제노프스 데이터 (템플릿)</summary>
    public XenopsData Data => xenopsData;

    /// <summary>제노프스 타입</summary>
    public XenopsType Type => xenopsData != null ? xenopsData.xenopsType : XenopsType.Environmental;

    #endregion

    #region 프로퍼티 — 상태

    /// <summary>현재 상태</summary>
    public XenopsState State => currentState;

    /// <summary>기절 중 여부 (장비 능력 Stun — 행동 정지)</summary>
    public bool IsStunned => stunTimer > 0f;

    /// <summary>위협 단계 배율 — 행동들이 피해에 곱한다 (습격이 스폰 직후 정함, 1 = 기본)</summary>
    public float StatMultiplier { get; private set; } = 1f;

    /// <summary>
    /// 위협 단계 배율을 건다. rescaleHealth면 현재 체력 비율을 유지하며 최대 체력도 조정한다.
    /// </summary>
    public void ApplyThreatScaling(float multiplier, bool rescaleHealth)
    {
        StatMultiplier = Mathf.Max(0.1f, multiplier);
        if (!rescaleHealth || xenopsData == null || xenopsData.xenopsType != XenopsType.Hostile) return;
        var health = GetComponent<XenopsHealth>();
        if (health == null) return;
        float ratio = health.MaxHealth > 0f ? health.CurrentHealth / health.MaxHealth : 1f; // 불러온 개체의 깎인 체력 비율 유지
        health.Initialize(xenopsData.hostileStats.maxHealth * StatMultiplier, xenopsData.hostileStats.defense);
        health.SetCurrentHealth(health.MaxHealth * ratio);
    }

    #endregion

    #region 스턴

    private float stunTimer;

    /// <summary>
    /// 지정 시간 동안 기절시킵니다 — Behavior 정지 + 이동 정지.
    /// 중첩 시 더 긴 잔여 시간이 유지됩니다. (장비 능력 Stun에서 호출)
    /// </summary>
    public void Stun(float duration)
    {
        if (duration <= 0f) return;
        stunTimer = Mathf.Max(stunTimer, duration);

        SetBehaviorScriptEnabled(false);

        var rb = GetComponent<Rigidbody2D>();
        if (rb != null) rb.linearVelocity = Vector2.zero;

        if (showDebugInfo)
            Debug.Log($"[Xenops] {DisplayName} 기절 ({duration:F1}초)");
    }

    private void Update()
    {
        if (stunTimer <= 0f) return;

        stunTimer -= Time.deltaTime;
        // 무조건 재활성 — enabled는 스턴 여부만 추적한다 (상태별 행동 여부는
        // Behavior가 OnActivated/OnDeactivated의 isActive 플래그로 스스로 게이트).
        // 상태 조건을 걸면 스턴 중 상태가 바뀐 개체가 영구 정지하는 경로가 생긴다.
        if (stunTimer <= 0f)
            SetBehaviorScriptEnabled(true);
    }

    /// <summary>Behavior MonoBehaviour의 Update 실행을 켜고 끕니다 (스턴용).</summary>
    private void SetBehaviorScriptEnabled(bool value)
    {
        if (behavior is MonoBehaviour mb) mb.enabled = value;
    }

    #endregion

    #region 프로퍼티 — 해석도 (Interpretation 위임)

    /// <summary>현재 해석도 레벨</summary>
    public int InterpretationLevel => interpretation != null ? interpretation.Level : 0;

    /// <summary>해석도 비율 (0~1)</summary>
    public float InterpretationRatio => interpretation != null ? interpretation.Ratio : 0f;

    /// <summary>최대 해석도 레벨</summary>
    public int MaxInterpretationLevel => interpretation != null ? interpretation.MaxLevel : 0;

    /// <summary>현재 해석 경험치</summary>
    public int InterpretationExp => interpretation != null ? interpretation.Experience : 0;

    /// <summary>다음 레벨 필요 경험치</summary>
    public int InterpretationExpToNext => interpretation != null ? interpretation.ExpToNextLevel : 0;

    #endregion

    #region 프로퍼티 — 크로스레퍼런스

    /// <summary>잠입 대상 건물 (잠입체 전용)</summary>
    public Building InfiltratedBuilding => infiltratedBuilding;

    #endregion

    #region 초기화 및 생명주기

    void Awake()
    {
        spriteRenderer = GetComponent<SpriteRenderer>();

        // 서브 컴포넌트 참조 (없으면 추가)
        interpretation = GetComponent<XenopsInterpretation>() ?? gameObject.AddComponent<XenopsInterpretation>();
        effectController = GetComponent<XenopsEffectController>() ?? gameObject.AddComponent<XenopsEffectController>();

        // 타입별 Behavior는 프리팹에 미리 부착되어 있어야 함
        behavior = GetComponent<IXenopsBehavior>();
    }

    void OnDestroy()
    {
        if (instanceId > 0 && RuntimeIDRegistry.instance != null)
        {
            RuntimeIDRegistry.instance.Unregister(instanceId, this);
        }

        // 잠입 해제
        if (infiltratedBuilding != null) Expel();
    }

    /// <summary>
    /// 새 제노프스 초기화 (처음 스폰 시).
    /// </summary>
    public void Initialize(XenopsData data, int newInstanceId)
    {
        xenopsData = data;
        instanceId = newInstanceId;
        currentState = XenopsState.Idle;

        name = $"Xenops_{data.xenopsName}_{instanceId}";

        // 서브 컴포넌트 초기화
        interpretation.Initialize(data.maxInterpretationLevel, data.baseExpRequired);
        effectController.Initialize(data);

        // 해석도 레벨업 이벤트 연결
        interpretation.OnLevelUp += HandleInterpretationLevelUp;

        // Behavior 초기화
        if (behavior == null)
        {
            behavior = GetComponent<IXenopsBehavior>();
        }

        // 체력 즉시 초기화 — XenopsHealth.Start만 기다리면 스폰 프레임에 받은 피해가
        // HP 0 기준으로 계산되어 즉사하는 경로가 있다 (AoE 능력 + 스폰 타이밍)
        if (data.xenopsType == XenopsType.Hostile)
        {
            var health = GetComponent<XenopsHealth>();
            if (health != null)
                health.Initialize(data.hostileStats.maxHealth, data.hostileStats.defense);
        }

        // RuntimeIDRegistry 등록
        if (instanceId > 0 && RuntimeIDRegistry.instance != null)
        {
            RuntimeIDRegistry.instance.Register(instanceId, this);
        }

        // 아이콘 설정
        if (spriteRenderer != null && data.icon != null)
        {
            spriteRenderer.sprite = data.icon;
        }

        if (showDebugInfo)
        {
            Debug.Log($"[Xenops] {DisplayName} 초기화 완료 (ID:{instanceId}, Type:{data.xenopsType})");
        }
    }

    /// <summary>
    /// instanceId 자동 발급 버전.
    /// </summary>
    public void Initialize(XenopsData data)
    {
        int newId = SaveManager.instance != null
            ? SaveManager.instance.GenerateInstanceId()
            : UnityEngine.Random.Range(10000, 99999);
        Initialize(data, newId);
    }

    #endregion

    #region 상태 관리

    /// <summary>
    /// 제노프스 상태를 변경합니다.
    /// </summary>
    public void SetState(XenopsState newState)
    {
        if (currentState == newState) return;

        var prevState = currentState;
        currentState = newState;

        // Behavior 활성/비활성 통보
        if (behavior != null)
        {
            if (newState == XenopsState.Active || newState == XenopsState.Equipped)
            {
                behavior.OnActivated();
            }
            else if (prevState == XenopsState.Active || prevState == XenopsState.Equipped)
            {
                behavior.OnDeactivated();
            }
        }

        OnStateChanged?.Invoke(newState);
        UpdateVisualState();

        if (showDebugInfo)
        {
            Debug.Log($"[Xenops] {DisplayName} 상태 변경: {prevState} → {newState}");
        }
    }

    private void UpdateVisualState()
    {
        if (spriteRenderer == null) return;

        // 적대형(Hostile)은 스프라이트/애니메이션 아트 본연의 색을 유지한다.
        // (상태 색 틴트는 플레이스홀더용이며, 실제 적 스프라이트를 덮어쓰지 않도록 제외)
        if (Type == XenopsType.Hostile)
        {
            spriteRenderer.color = Color.white;
            return;
        }

        Color color = currentState switch
        {
            XenopsState.Active => Color.green,
            XenopsState.Subdued => Color.yellow,
            XenopsState.Equipped => Color.cyan,
            XenopsState.Dormant => Color.gray,
            _ => Color.white
        };

        spriteRenderer.color = color;
    }

    #endregion

    #region 플레이어 상호작용

    /// <summary>
    /// 해석 경험치를 직접 부여합니다 (내부 호출용).
    /// </summary>
    public void GainInterpretationExp(int amount)
    {
        interpretation?.GainExperience(amount);
    }

    /// <summary>
    /// 플레이어가 제노프스와 상호작용합니다.
    /// 해석 경험치를 획득합니다.
    /// </summary>
    public void Interact()
    {
        if (xenopsData == null) return;

        int expAmount = xenopsData.expPerInteraction;
        interpretation?.GainExperience(expAmount);

        if (showDebugInfo)
        {
            Debug.Log($"[Xenops] {DisplayName} 상호작용 — 해석 경험치 +{expAmount} (Lv.{InterpretationLevel})");
        }
    }

    /// <summary>
    /// 적대적 생명체를 제압합니다.
    /// </summary>
    public void Subdue()
    {
        if (xenopsData == null || xenopsData.xenopsType != XenopsType.Hostile) return;
        if (currentState == XenopsState.Subdued) return;

        SetState(XenopsState.Subdued);

        // 드랍 아이템 처리
        var dropStats = xenopsData.hostileStats;
        if (dropStats.subdueDropItemId > 0 && dropStats.subdueDropAmount > 0)
        {
            if (InventoryManager.instance != null && GameDatabase.Instance != null)
            {
                var dropItem = GameDatabase.Instance.GetItemData(dropStats.subdueDropItemId);
                if (dropItem != null)
                {
                    InventoryManager.instance.AddItem(dropItem, dropStats.subdueDropAmount);
                    Debug.Log($"[Xenops] {DisplayName} 제압 — 아이템 드랍: {dropItem.itemName} x{dropStats.subdueDropAmount}");
                }
                else
                {
                    Debug.LogWarning($"[Xenops] {DisplayName} 제압 — 드랍 아이템 없음: ID {dropStats.subdueDropItemId}");
                }
            }
        }

        // 제압 시에도 해석 경험치 부여
        Interact();
    }

    #endregion

    #region 장비/잠입 관리

    /// <summary>
    /// 건물에 잠입합니다 (잠입체 전용).
    /// </summary>
    public void InfiltrateTo(Building building)
    {
        if (xenopsData == null || xenopsData.xenopsType != XenopsType.Infiltrator) return;
        if (building == null) return;

        // 기존 잠입 해제
        if (infiltratedBuilding != null) Expel();

        infiltratedBuilding = building;
        infiltratedBuildingInstanceId = building.InstanceId;
        SetState(XenopsState.Active);

        if (showDebugInfo)
        {
            Debug.Log($"[Xenops] {DisplayName} → {building.name}에 잠입");
        }
    }

    /// <summary>
    /// 잠입을 추방합니다.
    /// </summary>
    public void Expel()
    {
        if (infiltratedBuilding == null) return;

        if (showDebugInfo)
        {
            Debug.Log($"[Xenops] {DisplayName} → {infiltratedBuilding.name}에서 추방");
        }

        infiltratedBuilding = null;
        infiltratedBuildingInstanceId = 0;
        SetState(XenopsState.Idle);
    }

    #endregion

    #region 이벤트 핸들러

    private void HandleInterpretationLevelUp(int newLevel)
    {
        OnInterpretationLevelUp?.Invoke(newLevel);
    }

    #endregion

    #region 저장/로드

    /// <summary>
    /// 저장용 데이터를 생성합니다.
    /// </summary>
    public XenopsSaveData CreateSaveData()
    {
        var health = GetComponent<XenopsHealth>();
        var saveData = new XenopsSaveData
        {
            instanceId = instanceId,
            templateId = xenopsData != null ? xenopsData.xenopsID : 0,
            state = (int)currentState,
            posX = transform.position.x,
            posY = transform.position.y,
            infiltratedBuildingInstanceId = infiltratedBuildingInstanceId,
            equippedSlot = -1, // 직원 장착 제놉스는 폐지(제놉스 도감 → 장비 제작으로 대체)
            health = health != null ? health.CurrentHealth : 0f,
            maxHealth = health != null ? health.MaxHealth : 0f,
            defense = health != null ? health.Defense : 0f,
            statMultiplier = StatMultiplier,
            buildProgress = GetComponent<OutpostStructure>() != null ? GetComponent<OutpostStructure>().Progress : -1f,
            builtSeconds = GetComponent<OutpostStructure>() != null ? GetComponent<OutpostStructure>().BuiltSeconds : 0f
        };
        var eroded = GetComponent<ErodedHuman>();
        if (eroded != null) saveData.erodedHuman = eroded.Capture();
        var mutant = GetComponent<MutantErosionEmitter>();
        if (mutant != null) saveData.mutantErosion = mutant.ErosionLevel;
        var spawner = GetComponent<SpawnerStructure>();
        if (spawner != null)
        {
            saveData.spawnerPattern.AddRange(spawner.Pattern);
            saveData.spawnerIndex = spawner.Index;
            saveData.spawnerTimer = spawner.Timer;
        }

        // 서브 컴포넌트 데이터 수집
        interpretation?.PopulateSaveData(saveData);

        return saveData;
    }

    /// <summary>
    /// 저장된 데이터에서 복원합니다.
    /// </summary>
    public void RestoreFromSaveData(XenopsSaveData data, XenopsData template = null, float? legacyRaidMultiplier = null)
    {
        // 프리팹에 데이터가 비어 있는 개체(침식 사수 등)는 템플릿으로 채운다 — 없으면 이름 Unknown·체력 0으로 복원됐다
        if (template != null) xenopsData = template;
        StatMultiplier = Mathf.Max(0.1f, data.statMultiplier > 0f ? data.statMultiplier : (legacyRaidMultiplier ?? 1f));
        var health = GetComponent<XenopsHealth>();
        bool hostile = xenopsData != null && xenopsData.xenopsType == XenopsType.Hostile;
        if (health != null && hostile)
            health.Initialize(xenopsData.hostileStats.maxHealth, xenopsData.hostileStats.defense);

        GetComponent<OutpostStructure>()?.RestoreProgress(data.buildProgress, data.builtSeconds);
        GetComponent<SpawnerStructure>()?.RestoreState(data.spawnerPattern, data.spawnerIndex, data.spawnerTimer);
        GetComponent<ErodedHuman>()?.Restore(data.erodedHuman);
        RestoreMutantEmitter(data);

        if (health != null)
        {
            if (data.maxHealth > 0f)
                health.Initialize(data.maxHealth, data.defense);
            else if (hostile && legacyRaidMultiplier.HasValue)
                health.Initialize(Mathf.Max(data.health, xenopsData.hostileStats.maxHealth * StatMultiplier),
                    xenopsData.hostileStats.defense);

            if (data.health > 0f) health.SetCurrentHealth(data.health);
        }

        instanceId = data.instanceId;
        currentState = (XenopsState)data.state;
        transform.position = new Vector3(data.posX, data.posY, 0f);

        // 크로스레퍼런스 ID 보관 (PostRestore에서 해결)
        infiltratedBuildingInstanceId = data.infiltratedBuildingInstanceId;

        name = $"Xenops_{DisplayName}_{instanceId}";

        // RuntimeIDRegistry 등록
        if (instanceId > 0 && RuntimeIDRegistry.instance != null)
        {
            RuntimeIDRegistry.instance.Register(instanceId, this);
        }

        // 서브 컴포넌트 복원
        if (xenopsData != null)
        {
            interpretation?.RestoreFromSaveData(data, xenopsData.maxInterpretationLevel, xenopsData.baseExpRequired);
            effectController?.Initialize(xenopsData);
            interpretation.OnLevelUp += HandleInterpretationLevelUp;
        }

        // Behavior 참조
        behavior = GetComponent<IXenopsBehavior>();

        UpdateVisualState();

        if (showDebugInfo)
        {
            Debug.Log($"[Xenops] {DisplayName} 복원 완료: 해석도 Lv.{InterpretationLevel}, State:{currentState}");
        }
    }

    /// <summary>변이체 발원지 복원 — 필드가 없던 세이브의 변이체는 변이 기준치(200)로 채운다</summary>
    private void RestoreMutantEmitter(XenopsSaveData data)
    {
        float level = data.mutantErosion;
        if (level <= 0f && xenopsData != null && ErosionManager.instance != null
            && xenopsData.xenopsID == ErosionManager.instance.CorrodedXenopsDataId)
            level = EmployeeErosionController.FULL_EROSION_THRESHOLD;
        if (level <= 0f) return;
        var emitter = GetComponent<MutantErosionEmitter>();
        if (emitter == null) emitter = gameObject.AddComponent<MutantErosionEmitter>();
        emitter.Init(level);
    }

    /// <summary>
    /// 크로스레퍼런스를 복원합니다 (PostRestore 단계에서 호출).
    /// </summary>
    public void ResolveReferences()
    {
        if (RuntimeIDRegistry.instance == null) return;

        // 잠입체 — 잠입 대상 건물 복원
        if (infiltratedBuildingInstanceId > 0)
        {
            infiltratedBuilding = RuntimeIDRegistry.instance.ResolveComponent<Building>(infiltratedBuildingInstanceId);
            if (infiltratedBuilding == null)
            {
                Debug.LogWarning($"[Xenops] {DisplayName}: 잠입 대상 건물(ID:{infiltratedBuildingInstanceId}) 복원 실패");
                infiltratedBuildingInstanceId = 0;
                if (currentState == XenopsState.Active) SetState(XenopsState.Idle);
            }
        }

        // 복원은 상태 값만 넣고 SetState를 거치지 않아 행동이 꺼진 채였다 (불러온 그래플러·스피터 등이 제자리에 멈춤)
        if (behavior != null && (currentState == XenopsState.Active || currentState == XenopsState.Equipped))
            behavior.OnActivated();
    }

    #endregion
}
