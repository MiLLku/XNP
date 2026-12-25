using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using Cysharp.Threading.Tasks;

/// <summary>
/// 직원 작업 시스템 컴포넌트.
/// 작업 할당/실행/완료/취소, 우선순위 관리, 동적 비자격 리스트를 담당합니다.
///
/// 작업 흐름:
///   AssignWork → FindWorkablePosition → MoveTo → StartWork → PerformWork → CompleteWork
///
/// 비자격 시스템:
///   기본 능력(canXxx) + 우선순위(enabled) + 동적 비자격 리스트 + 정신이벤트(RefuseWork)
///   → 모두 통과해야 CanPerformWork() = true
/// </summary>
public class EmployeeWork : MonoBehaviour
{
    #region 상수

    /// <summary>직원 높이 (타일 단위)</summary>
    private const int EMPLOYEE_HEIGHT = 2;

    /// <summary>작업 우선순위 기본 최대값 (미할당)</summary>
    private const int DEFAULT_MAX_PRIORITY = 999;

    #endregion

    #region 필드

    [Header("작업 능력 (성장으로 변경 가능)")]
    [SerializeField] private WorkAbilities runtimeAbilities;

    [Header("작업 우선순위")]
    [SerializeField] private List<WorkPriority> workPriorities;

    [Header("디버그")]
    [SerializeField] private bool showDebugInfo = false;

    /// <summary>현재 작업 대상</summary>
    private IWorkTarget currentWorkTarget;

    /// <summary>현재 작업 주문</summary>
    private WorkOrder currentWorkOrder;

    /// <summary>현재 작업 타입</summary>
    private WorkType currentWork = WorkType.None;

    /// <summary>현재 연구 중인 작업대 (연구 작업 종료/취소 시 알림용)</summary>
    private ResearchWorkbench currentResearchBench;

    /// <summary>현재 작업 진행도 (0~1)</summary>
    private float workProgress = 0f;

    /// <summary>진행 중인 작업 실행의 취소원 (null이면 실행 중인 작업 없음)</summary>
    private CancellationTokenSource workCts;

    /// <summary>동적 비자격 리스트</summary>
    [SerializeField] private List<DisqualificationEntry> disqualifications = new List<DisqualificationEntry>();

    /// <summary>
    /// 개인 식량 소지 슬롯 (운반 작업의 임시 carryPile과 별개의 영구 슬롯).
    /// 직원은 식량을 한 종류씩 소지하다가 배고프면 꺼내 먹습니다.
    /// </summary>
    private ItemData _heldFood;
    private int _heldFoodCount;

    /// <summary>개인 소지 약물 슬롯 (식량과 동일 패턴, 한 종류만)</summary>
    private ItemData _heldDrug;
    private int _heldDrugCount;

    /// <summary>필수 소지 설정 — 자유시간에 이 개수까지 미리 챙겨둔다 (직원 관리창에서 조정)</summary>
    private int desiredFoodCount = 1;
    private FoodCarryPolicy foodCarryPolicy = FoodCarryPolicy.CookedOnly;
    private int desiredDrugCount = 0;

    /// <summary>진행 중인 운반 작업이 들고 있는 더미 — 작업이 끊기면 CancelWorkTask가 발밑에 내려놓는다</summary>
    private Dictionary<ItemData, int> carriedPile;
    // 묶음 배송은 작업 관리자의 직원별 주 작업에 등록되지 않아 취소 시 별도로 돌려준다.
    private readonly Queue<(WithdrawOrder delivery, WorkTask task, WorkOrder order)> additionalDeliveries = new();
    /// <summary>운반 중 손에 든 물건 (저장 시 발밑 바닥 더미로 남긴다)</summary>
    public IReadOnlyDictionary<ItemData, int> CarriedPile => carriedPile;

    // 컴포넌트 참조
    private Employee employee;
    private EmployeeStatsController statsController;
    private EmployeeMovement movement;
    // Employee.Awake가 뒤늦게 붙이는 컴포넌트 — 이 Awake에서 찾으면 null이라 Employee에서 그때그때 읽는다
    private EmployeeGrowth growth => employee != null ? employee.Growth : null;
    private EmployeeMental mental => employee != null ? employee.Mental : null;
    private EmployeeErosionController erosionController => employee != null ? employee.ErosionController : null;

    #endregion

    #region 프로퍼티

    /// <summary>현재 수행 중인 작업 타입</summary>
    public WorkType CurrentWork => currentWork;

    /// <summary>현재 작업 진행도 (0~1)</summary>
    public float WorkProgress => workProgress;

    /// <summary>작업 할당 가능 여부 (Idle 상태일 때)</summary>
    public bool IsAvailableForWork => employee != null && employee.State == EmployeeState.Idle;

    /// <summary>현재 작업 주문</summary>
    public WorkOrder CurrentWorkOrder => currentWorkOrder;

    /// <summary>현재 작업 대상</summary>
    public IWorkTarget CurrentWorkTarget => currentWorkTarget;

    /// <summary>맡은 작업(작업 대상·연구 작업대)이 있는지 — 아직 걸어가는 중이어도 true</summary>
    public bool HasAssignedWork => currentWorkTarget != null || currentWorkOrder != null || currentResearchBench != null;

    /// <summary>
    /// 현재 운반 작업(Hauling 또는 Withdraw)을 진행 중인지의 근사 표시.
    /// 정확한 carryPile 추적은 별도 작업으로 분리됩니다.
    /// 저장 시점에 이 값이 true면 자재 일부가 손실될 수 있음을 알리는 용도.
    /// </summary>
    public bool IsCarryingMaterials => currentWork == WorkType.Hauling && currentWorkTarget != null;

    /// <summary>작업 능력 (런타임 값 우선, 없으면 템플릿 복사)</summary>
    public WorkAbilities Abilities
    {
        get
        {
            if (runtimeAbilities == null && employee?.Data?.abilities != null)
            {
                runtimeAbilities = CopyAbilities(employee.Data.abilities);
            }
            return runtimeAbilities ?? new WorkAbilities();
        }
    }

    #endregion

    #region 초기화

    void Awake()
    {
        employee = GetComponent<Employee>();
        statsController = GetComponent<EmployeeStatsController>();
        movement = GetComponent<EmployeeMovement>();
    }

    /// <summary>
    /// 작업 시스템을 초기화합니다.
    /// </summary>
    public void Initialize(EmployeeData data)
    {
        runtimeAbilities = CopyAbilities(data?.abilities);
        InitializeWorkPriorities();
        disqualifications.Clear();

        // 초기 결격 작업 적용 (EmployeeData에 지정된 경우)
        if (data?.initialDisqualifications != null)
        {
            foreach (WorkType wt in data.initialDisqualifications)
            {
                if (!CanBeDisqualified(wt)) continue;
                disqualifications.Add(new DisqualificationEntry
                {
                    workType = wt,
                    reason   = "초기 결격"
                });
            }
        }
    }

    /// <summary>
    /// WorkAbilities 복사 (런타임 수정용)
    /// </summary>
private WorkAbilities CopyAbilities(WorkAbilities source)
    {
        if (source == null) return new WorkAbilities();

        return new WorkAbilities
        {
            canMine = source.canMine,
            canResearch = source.canResearch,
            canCraft = source.canCraft,
            canGarden = source.canGarden,
            canBuild = source.canBuild,
            canHaul = source.canHaul,
            miningSpeed = source.miningSpeed,
            researchSpeed = source.researchSpeed,
            craftingSpeed = source.craftingSpeed,
            gardeningSpeed = source.gardeningSpeed,
            buildingSpeed = source.buildingSpeed,
            haulingSpeed = source.haulingSpeed,
            cleaningSpeed = source.cleaningSpeed,
            cookingSpeed = source.cookingSpeed,
            baseCarryCapacity = source.baseCarryCapacity
        };
    }

    /// <summary>
    /// 작업 우선순위를 기본값으로 초기화합니다 (WorkTypeDefaults.BaseOrder가 단일 출처).
    /// </summary>
    private void InitializeWorkPriorities()
    {
        workPriorities = new List<WorkPriority>();
        for (int i = 0; i < WorkTypeDefaults.BaseOrder.Length; i++)
        {
            workPriorities.Add(new WorkPriority
            {
                workType = WorkTypeDefaults.BaseOrder[i],
                priority = i,        // 우선순위 = 줄에서의 위치
                enabled  = true
            });
        }
    }

    #endregion

    #region 비자격 시스템

    // 결격은 직원이 생성될 때 타고나는 영구 속성입니다 (EmployeeData.initialDisqualifications).
    // 게임 도중에 붙거나 풀리지 않습니다 — 직원 UI가 이를 '해제되지 않는 고정 박스'로 그립니다.
    // 일시적인 작업 방해가 필요하면 결격이 아니라 정신(무드) 디버프로 표현하세요.

    /// <summary>
    /// 비자격을 추가합니다 (생성 시 초기 결격 적용 경로).
    /// </summary>
    /// <param name="workType">비자격 작업 타입</param>
    /// <param name="reason">비자격 사유 (UI 표시용)</param>
    public void AddDisqualification(WorkType workType, string reason = "")
    {
        if (!CanBeDisqualified(workType) || IsDisqualified(workType)) return;

        disqualifications.Add(new DisqualificationEntry { workType = workType, reason = reason });
        Debug.Log($"[Work] {employee?.DisplayName}: {workType} 비자격 추가 ({reason})");

        // 현재 해당 타입 작업 중이면 취소
        if (currentWork == workType)
        {
            CancelWork();
        }
    }

    /// <summary>결격이 될 수 있는 작업인지 — 세척은 누구나 해야 하는 일이라 예외, 철거는 건설에 합쳐져 없어짐.</summary>
    public static bool CanBeDisqualified(WorkType type) => type != WorkType.Cleaning && type != WorkType.Demolish && type != WorkType.Training && type != WorkType.Errand;

    /// <summary>
    /// 동적 비자격을 제거합니다.
    /// </summary>
    public void RemoveDisqualification(WorkType workType)
    {
        int removed = disqualifications.RemoveAll(d => d.workType == workType);
        if (removed > 0)
        {
            Debug.Log($"[Work] {employee?.DisplayName}: {workType} 비자격 해제");
        }
    }

    /// <summary>
    /// 특정 작업 타입이 비자격 상태인지 확인합니다.
    /// </summary>
    public bool IsDisqualified(WorkType workType)
    {
        return disqualifications.Any(d => d.workType == workType);
    }

    /// <summary>
    /// 현재 비자격 목록을 반환합니다.
    /// </summary>
    public IReadOnlyList<DisqualificationEntry> GetDisqualifications()
    {
        return disqualifications.AsReadOnly();
    }

    #endregion

    #region 작업 능력 판단

    /// <summary>
    /// 특정 작업을 수행할 수 있는지 확인합니다.
    /// 기본 능력 + 우선순위 활성 + 비자격 아님 + 정신이벤트 거부 아님
    /// </summary>
    public bool CanPerformWork(WorkType type)
    {
        if (employee.Draft?.ForcedWorkType == type)
            return type == WorkType.None || !IsPermanentlyBlocked(type);

        // 1. 기본 능력 체크
        WorkAbilities abilities = Abilities;
        if (abilities == null || !abilities.CanPerformWork(type)) return false;

        // 2. 우선순위에서 비활성
        var priority = workPriorities?.FirstOrDefault(w => w.workType == type);
        if (priority != null && !priority.enabled) return false;

        // 3. 동적 비자격
        if (IsDisqualified(type)) return false;

        // 4. 정신 이벤트로 작업 거부 중
        if (mental != null && mental.IsRefusingWork) return false;

        return true;
    }

    /// <summary>
    /// 특정 작업 타입의 작업 속도를 반환합니다.
    /// 기본속도 × 특성보정 × 피로보정 × 글로벌보정 × 정신이상보정 × 침식보정 × 연구보정
    ///
    /// 재미는 여기에 관여하지 않는다 — 재미의 역할은 정신 이상 임계점 조절뿐이다.
    /// </summary>
    /// <summary>위장체 복제체 — 이 직원의 속도 대신 원본(SpeedSource)의 속도를 쓴다. null이면 자기 속도</summary>
    public Employee SpeedSource { get; set; }

    /// <summary>최종 작업 속도 배율 (위장체 0.1)</summary>
    public float SpeedScale { get; set; } = 1f;

    public float GetWorkSpeed(WorkType type)
    {
        if (type == WorkType.None && employee.Draft?.ForcedWorkType == type) return 1f;
        if (!CanPerformWork(type)) return 0f;
        if (SpeedSource != null && SpeedSource != employee) return SpeedSource.GetWorkSpeed(type) * SpeedScale;

        WorkAbilities abilities = Abilities;
        float baseSpeed = abilities.GetWorkSpeed(type);
        float traitModifier = GetTraitWorkSpeedModifier(type);
        float fatigueModifier = statsController != null ? statsController.GetFatigueModifier() : 1f;
        float globalModifier = statsController != null ? statsController.CachedWorkSpeedModifier : 1f;
        float mentalModifier = mental != null ? mental.GetActiveSpeedModifier() : 1f;
        float erosionModifier = erosionController != null ? erosionController.WorkSpeedModifier : 1f;
        float researchModifier = 1f + GetResearchWorkSpeedBonus(type);
        // 장비의 작업 종류별 속도 보정(%) — 작업 장갑 등
        var equip = employee != null ? employee.Equipment : null;
        float equipmentModifier = equip != null ? Mathf.Max(0.1f, 1f + equip.GetWorkTypeSpeedModifier(type) / 100f) : 1f;
        // 반복 작업으로 오른 그 작업의 레벨 — 오래 캔 직원이 더 빨리 캔다
        var levelCfg = EmployeeManager.instance != null ? EmployeeManager.instance.LevelUpConfig : null;
        int aptitude = employee != null && employee.Growth != null ? employee.Growth.GetAptitudeLevel(type) : 1;
        float aptitudeModifier = levelCfg != null ? 1f + levelCfg.WorkSpeedPerLevel(type) * Mathf.Max(0, aptitude - 1) : 1f;

        return baseSpeed * traitModifier * fatigueModifier * globalModifier * mentalModifier * erosionModifier * researchModifier * equipmentModifier * aptitudeModifier * SpeedScale;
    }

    /// <summary>
    /// 작업 종류에 해당하는 연구 속도 보너스(비율)를 반환합니다.
    /// 연구 노드의 ResearchStatBonusEffect가 여기서 실제 효과를 갖습니다.
    /// </summary>
    private float GetResearchWorkSpeedBonus(WorkType type)
    {
        var rt = ResearchTreeManager.instance;
        if (rt == null) return 0f;

        switch (type)
        {
            case WorkType.Mining:
                return rt.GetStatBonus(ResearchStatType.MiningSpeedBonus);
            case WorkType.Building:
                return rt.GetStatBonus(ResearchStatType.ConstructionSpeedBonus);
            case WorkType.Crafting:
                return rt.GetStatBonus(ResearchStatType.CraftingSpeedBonus);
            case WorkType.Weeding:
            case WorkType.Sowing:
                return rt.GetStatBonus(ResearchStatType.HarvestSpeedBonus);
            default:
                return 0f;
        }
    }

/// <summary>
    /// 현재 직원의 실제 운반 용량을 반환합니다.
    /// base × (1 + trait% / 100) + growth bonus, 최소 1 보장.
    /// </summary>
    /// <returns>운반 가능한 DroppedItem 최대 개수</returns>
    public int GetCarryCapacity()
    {
        WorkAbilities abilities = Abilities;
        int baseCap = Mathf.Max(1, abilities != null ? abilities.baseCarryCapacity : 5);

        // 특성 보정 (% 합산)
        float traitPercent = 0f;
        EmployeeData data = employee?.Data;
        if (data?.traits != null)
        {
            foreach (var trait in data.traits)
            {
                if (trait?.effects != null)
                    traitPercent += trait.effects.carryCapacityModifier;
            }
        }

        float withTrait = baseCap * (1f + traitPercent / 100f);
        int growthBonus = growth != null ? growth.CarryCapacityBonus : 0;
        int total = Mathf.RoundToInt(withTrait) + growthBonus;

        return Mathf.Max(1, total);
    }

    #endregion

    #region 식량 소지

    /// <summary>식량을 소지 중인지 여부.</summary>
    public bool HasFood => _heldFood != null && _heldFoodCount > 0;

    /// <summary>현재 소지 중인 식량 종류 (없으면 null).</summary>
    public ItemData HeldFood => _heldFood;

    /// <summary>현재 소지 중인 식량 개수.</summary>
    public int HeldFoodCount => _heldFoodCount;

    /// <summary>
    /// 식량을 소지 슬롯에 추가합니다 (한 종류만 누적). 음식이 아니거나 다른 종류면 실패.
    /// </summary>
    /// <summary>소지 약물 보유 여부</summary>
    public bool HasDrug => _heldDrug != null && _heldDrugCount > 0;

    /// <summary>소지 약물 종류</summary>
    public ItemData HeldDrug => _heldDrug;

    /// <summary>소지 약물 개수</summary>
    public int HeldDrugCount => _heldDrugCount;

    /// <summary>필수 소지 식량 개수 (직원 관리창에서 설정, 0~5)</summary>
    public int DesiredFoodCount
    {
        get => desiredFoodCount;
        set => desiredFoodCount = Mathf.Clamp(value, 0, 5);
    }

    /// <summary>미리 챙겨 다닐 음식 기준 (직원 관리창에서 설정)</summary>
    public FoodCarryPolicy FoodPolicy
    {
        get => foodCarryPolicy;
        set => foodCarryPolicy = value;
    }

    /// <summary>
    /// 소지 슬롯에 넣을 수 있는 음식인지 — 한 종류만 들 수 있으므로 이미 든 게 있으면 같은 종류만.
    /// forCarry=true면 소지 기준(조리 음식만 등)도 봅니다. 배고파서 바로 먹을 때는 false.
    /// </summary>
    public bool CanHoldFood(ItemData food, bool forCarry)
    {
        if (food == null || !food.isFood) return false;
        if (_heldFood != null && _heldFood != food) return false;
        return !forCarry || foodCarryPolicy == FoodCarryPolicy.Any || food.IsMeal;
    }

    /// <summary>필수 소지 약물 개수 (직원 관리창에서 설정, 0~5)</summary>
    public int DesiredDrugCount
    {
        get => desiredDrugCount;
        set => desiredDrugCount = Mathf.Clamp(value, 0, 5);
    }

    /// <summary>약물을 개인 슬롯에 보관합니다 (한 종류만).</summary>
    public bool StoreDrug(ItemData drug, int count)
    {
        if (drug == null || !drug.isDrug || count <= 0) return false;
        if (_heldDrug != null && _heldDrug != drug) return false;

        _heldDrug = drug;
        _heldDrugCount += count;
        return true;
    }

    /// <summary>소지 약물 1개를 소비하고 재미 회복량을 반환합니다 (없으면 0).</summary>
    public int ConsumeOneDrug()
    {
        if (!HasDrug) return 0;

        int funValue = _heldDrug.funValue;
        _heldDrugCount--;
        if (_heldDrugCount <= 0) _heldDrug = null;
        return funValue;
    }

    public bool StoreFood(ItemData food, int count)
    {
        if (food == null || !food.isFood || count <= 0) return false;
        if (_heldFood != null && _heldFood != food) return false; // 한 종류만 소지

        _heldFood = food;
        _heldFoodCount += count;
        return true;
    }

    /// <summary>
    /// 소지 식량 1개를 소비하고 영양값을 반환합니다. 소지분이 없으면 0.
    /// </summary>
    public int ConsumeOneFood()
    {
        if (!HasFood) return 0;

        int nutrition = InventoryManager.instance != null
            ? InventoryManager.instance.GetNutrition(_heldFood, consume: true)
            : _heldFood.nutrition;
        _heldFoodCount--;
        if (_heldFoodCount <= 0) _heldFood = null;
        return nutrition;
    }


    /// <summary>
    /// 특성에 의한 작업 타입별 속도 보정을 반환합니다.
    /// 타고난 특성과 <b>스킬이 부여한 특성</b>(예: 채광 I~III = 채광 속도) 모두 곱연산으로 쌓입니다.
    /// </summary>
    private float GetTraitWorkSpeedModifier(WorkType type)
    {
        float modifier = 1f;
        EmployeeData data = employee?.Data;
        if (data?.traits != null)
            foreach (var trait in data.traits)
                modifier *= TraitWorkSpeed(trait, type);

        var skills = employee != null ? employee.Skills : null;
        if (skills != null)
            foreach (var trait in skills.GetGrantedTraits())
                modifier *= TraitWorkSpeed(trait, type);

        return modifier;
    }

    /// <summary>특성 하나의 그 작업 속도 배율 (해당 항목이 없으면 1)</summary>
    private static float TraitWorkSpeed(EmployeeTrait trait, WorkType type)
    {
        if (trait == null || trait.effects.workSpeedMultipliers == null) return 1f;
        foreach (var m in trait.effects.workSpeedMultipliers)
            if (m.workType == type) return m.multiplier;
        return 1f;
    }

    #endregion

    #region 작업 할당 및 실행

    /// <summary>
    /// 직원의 현재 발 위치 타일 좌표를 반환합니다.
    /// </summary>
    public Vector3Int GetFootTile()
    {
        return new Vector3Int(
            Mathf.FloorToInt(transform.position.x),
            Mathf.FloorToInt(transform.position.y),
            0
        );
    }

    /// <summary>
    /// WorkManager로부터 작업물과 구체적인 작업 대상을 할당받습니다.
    /// </summary>
    public void AssignWork(WorkOrder workOrder, IWorkTarget target)
    {
        if (target == null || workOrder == null ||
            employee.IsIncapacitated || employee.State == EmployeeState.MentalBreak)
            return;

        if (currentWorkTarget != null)
        {
            CancelWork();
        }

        // ── 운반 작업은 별도 2단계 비동기 흐름으로 처리 ─────────────────────
        if (target is WithdrawOrder withdrawOrder)
        {
            AssignWithdrawWork(workOrder, withdrawOrder);
            return;
        }

        if (target is HaulOrder haulOrder)
        {
            AssignHaulWork(workOrder, haulOrder);
            return;
        }

        if (target is BuildingHaulOrder buildingHaulOrder)
        {
            AssignBuildingHaulWork(workOrder, buildingHaulOrder);
            return;
        }

        if (target is ExplorationCache cache)
        {
            currentWorkOrder = workOrder;
            currentWorkTarget = target;
            OpenCacheAsync(cache, RestartWorkTask()).Forget();
            return;
        }

        // 치료 — 쓰러진 동료 소생(옮기기 포함), 요양 중인 동료 돌보기
        if (target is RescueOrder rescue)
        {
            currentWorkOrder = workOrder; currentWorkTarget = rescue; currentWork = WorkType.Treatment;
            employee.SetState(EmployeeState.Moving);
            RescueWorkAsync(rescue, RestartWorkTask()).Forget();
            return;
        }
        if (target is TreatOrder treat)
        {
            currentWorkOrder = workOrder; currentWorkTarget = treat; currentWork = WorkType.Treatment;
            employee.SetState(EmployeeState.Moving);
            TreatWorkAsync(treat, RestartWorkTask()).Forget();
            return;
        }
        // ────────────────────────────────────────────────────────────────────

        currentWorkOrder = workOrder;
        currentWorkTarget = target;

        if (showDebugInfo)
        {
            Debug.Log($"[Work] {employee.DisplayName}에게 작업 할당: {target.GetWorkType()} at {target.GetWorkPosition()}");
        }

        Vector3 targetPos = target.GetWorkPosition();
        Vector3Int targetTilePos = new Vector3Int(
            Mathf.FloorToInt(targetPos.x),
            Mathf.FloorToInt(targetPos.y),
            0
        );

        // 건설과 수리는 건물 전체를 기준으로 작업 범위/위치를 판정한다.
        Vector2Int buildingSize = GetBuildingWorkSize(target);

        var mining = target as MiningOrder;

        // 사정거리 안이더라도 현재 위치가 이동 차단 타일(청사진·건물) 안이면 즉시 작업 불가.
        // 그대로 StartWork를 호출하면 건설 완료 시 건물 내부에 갇히므로 안전한 위치로 이동 후 작업.
        //
        // 추가: 직원의 발/몸통이 건설 대상 타일의 footprint와 겹쳐도 즉시 작업 불가.
        // 이유: 청사진은 blocksMovement=false 이므로 IsCurrentPositionBlocked()가 false를 반환하지만,
        //       건설 완료 시 해당 위치에 건물이 스폰되어 직원이 그 안에 파묻히는 버그가 발생합니다.
        if (CanWorkFromHere(target, targetTilePos, buildingSize))
        {
            StartWork(target);
        }
        else
        {
            if (movement != null)
            {
                Vector3 workPosition = FindWorkablePositionForTarget(targetTilePos, buildingSize, mining);

                if (workPosition == Vector3.zero)
                {
                    Debug.Log($"[Work] {employee.DisplayName}: 작업 가능한 위치 없음 (target={targetTilePos}), 작업 취소 후 재대기");
                    CancelWork();
                    return;
                }

                employee.SetState(EmployeeState.Moving);

                bool isRetrying = false;

                Action<Vector2Int> onLandedHandler = null;
                onLandedHandler = (landedTile) =>
                {
                    movement.OnLanded -= onLandedHandler;

                    if (isRetrying || currentWorkTarget != target)
                        return;

                    isRetrying = true;

                    if (IsPositionInWorkRange(targetTilePos, buildingSize))
                    {
                        StartWork(target);
                    }
                    else
                    {
                        Vector3 newWorkPosition = FindWorkablePositionForTarget(targetTilePos, buildingSize, mining);
                        if (newWorkPosition != Vector3.zero)
                        {
                            isRetrying = false;
                            movement.OnLanded += onLandedHandler;

                            movement.MoveTo(newWorkPosition,
                                onComplete: () =>
                                {
                                    movement.OnLanded -= onLandedHandler;
                                    if (IsPositionInWorkRange(targetTilePos, buildingSize))
                                        StartWork(target);
                                    else
                                    {
                                        Debug.LogWarning($"[Work] {employee.DisplayName}: 재이동 후에도 작업 범위 밖, 작업 취소");
                                        CancelWork();
                                    }
                                },
                                onFailed: () =>
                                {
                                    // 또 떨어지는 중이면 착지 핸들러가 다시 처리한다
                                    if (movement.IsFalling) return;
                                    Debug.LogWarning($"[Work] {employee.DisplayName}: 재이동 실패, 작업 취소 " +
                                                     $"(target={targetTilePos}, retryPos={newWorkPosition})");
                                    // 예전엔 Idle로만 바꿔 작업 대상·작업물 배정이 남았다 → 그 직원은 다른 작업을 영영 못 받았다
                                    movement.OnLanded -= onLandedHandler;
                                    CancelWork();
                                }
                            );
                        }
                        else
                        {
                            Debug.LogWarning($"[Work] {employee.DisplayName}: 착지 후 새 작업 위치 없음, 작업 취소");
                            CancelWork();
                        }
                    }
                };

                movement.OnLanded += onLandedHandler;

                movement.MoveTo(workPosition,
                    onComplete: () =>
                    {
                        movement.OnLanded -= onLandedHandler;

                        if (IsPositionInWorkRange(targetTilePos, buildingSize))
                            StartWork(target);
                        else
                        {
                            Debug.LogWarning($"[Work] {employee.DisplayName}: 도착 후 작업 범위 밖, 취소 " +
                                             $"(foot={GetFootTile()}, target={targetTilePos})");
                            CancelWork();
                        }
                    },
                    onFailed: () =>
                    {
                        Debug.LogWarning($"[Work] {employee.DisplayName}: 이동 실패 - 경로 없음 또는 차단됨 " +
                                         $"(start={GetFootTile()}, dest={workPosition}, target={targetTilePos})");

                        // fall(낙하)로 인한 일시 중단은 onLanded 핸들러가 자동으로 재이동 처리하므로
                        // 작업을 취소하면 안 됨 (취소하면 사다리·낙하 등이 모두 깨짐).
                        // 진짜 경로 없음(non-fall)인 경우만 CancelWork → 직원 프리징 방지.
                        if (movement.IsFalling)
                            return;

                        movement.OnLanded -= onLandedHandler;
                        CancelWork();
                    }
                );
            }
            else
            {
                Debug.LogWarning($"[Work] {employee.DisplayName}: movement 컴포넌트 없음, 작업 취소");
                CancelWork();
            }
        }
    }

    private bool CanWorkFromHere(IWorkTarget target, Vector3Int targetTile, Vector2Int buildingSize) =>
        IsPositionInWorkRange(targetTile, buildingSize) &&
        (!(target is MiningOrder mining) || mining.IsSafeWorkPosition((Vector2Int)GetFootTile(), movement?.Pathfinder)) &&
        movement?.HasStableFooting == true &&
        !IsCurrentPositionBlocked() && !IsStandingInsideBuildingFootprint(targetTile, target);

    /// <summary>이 일을 하러 갈 길이 있는지 — 배정받았을 때 실제로 가는 방식과 같은 기준 (우클릭 메뉴용)</summary>
    internal bool CanReachTarget(IWorkTarget target)
    {
        if (movement == null) return false;
        var tile = Vector3Int.FloorToInt(target.GetWorkPosition());

        bool CanWalkNear(Vector3 position)
        {
            var goal = Vector3Int.FloorToInt(position);
            return IsPositionInWorkRange(goal) || movement.TryGetApproachTile((Vector2Int)goal, out _);
        }

        switch (target)
        {
            case ExplorationCache _:
                return movement.CanReachExactTile((Vector2Int)tile);
            case RescueOrder _:
            case TreatOrder _:
                return IsPositionInWorkRange(tile) ||
                    (movement.TryGetApproachTile((Vector2Int)tile, out var near) &&
                     IsPositionInWorkRangeFrom((Vector3Int)near, tile));
            case HaulOrder _:
            case BuildingHaulOrder _:
                return CanWalkNear(target.GetWorkPosition());
            case WithdrawOrder supply:
                var request = supply.request;
                if (request?.receiver == null) return false;
                bool delivers = request.receiver is ConstructionSite site
                    ? site.TryGetDeliveryPosition(movement.GetFootTile(), out _)
                    : CanWalkNear(request.receiver.GetDeliveryPosition());
                return delivers && FindNearestMaterialSource(movement.GetFootTile(), request.itemData, 1, null) != null;
        }

        var size = GetBuildingWorkSize(target);
        if (CanWorkFromHere(target, tile, size)) return true;
        var position = FindWorkablePositionForTarget(tile, size, target as MiningOrder);
        return position != Vector3.zero && movement.TryGetApproachTile(Vector2Int.FloorToInt(position), out _);
    }

    /// <summary>
    /// 제작 작업을 할당합니다 (생산 건물용).
    /// </summary>
    public void AssignCraftingWork(CraftingOrder craftingOrder, Vector3 workPosition)
    {
        if (craftingOrder == null) return;

        if (employee.IsIncapacitated || employee.State == EmployeeState.MentalBreak)
            return;

        if (currentWorkTarget != null)
        {
            CancelWork();
        }

        currentWorkOrder = craftingOrder;
        currentWorkTarget = craftingOrder;
        currentWork = WorkType.Crafting;

        if (movement != null)
        {
            employee.SetState(EmployeeState.Moving);

            movement.MoveTo(workPosition,
                onComplete: () =>
                {
                    if (currentWorkTarget == craftingOrder)
                        StartCraftingWork(craftingOrder);
                },
                onFailed: () =>
                {
                    CancelWork();
                }
            );
        }
        else
        {
            StartCraftingWork(craftingOrder);
        }
    }

    /// <summary>
    /// 운반 작업을 할당합니다.
    /// Phase 1: 아이템 위치로 이동 → 픽업
    /// Phase 2: 가장 가까운 창고로 이동 → 배달
    /// 창고가 없으면 인벤토리에 직접 추가.
    /// </summary>
    /// <summary>
    /// 건물 산출물 운반을 할당합니다.
    /// Phase 1: 건물로 이동 → 운반력만큼 수령
    /// Phase 2: 가장 가까운 창고로 이동 → 입고
    /// </summary>
    private void AssignBuildingHaulWork(WorkOrder workOrder, BuildingHaulOrder order)
    {
        if (!order.IsWorkAvailable())
        {
            employee.SetState(EmployeeState.Idle);
            return;
        }

        currentWorkOrder  = workOrder;
        currentWorkTarget = order;
        currentWork       = WorkType.Hauling;

        employee.SetState(EmployeeState.Moving);
        BuildingHaulWorkAsync(workOrder, order, RestartWorkTask()).Forget();
    }

    private async UniTaskVoid BuildingHaulWorkAsync(WorkOrder order, BuildingHaulOrder haulOrder, CancellationToken ct)
    {
        IBuildingOutput source = haulOrder.source;

        // ── Phase 1: 건물로 이동 ───────────────────────────────────────────
        if (!haulOrder.IsWorkAvailable())
        {
            CancelWork();
            return;
        }

        bool reached    = false;
        bool moveFailed = false;

        movement.MoveTo(haulOrder.GetWorkPosition(),
            onComplete: () => reached    = true,
            onFailed:   () => moveFailed = true
        );

        await UniTask.WaitUntil(() => reached || moveFailed || !haulOrder.IsWorkAvailable(),
                                GameLoop.Frame, ct);

        if (moveFailed || !haulOrder.IsWorkAvailable())
        {
            if (showDebugInfo)
                Debug.Log($"[Work] {employee.DisplayName}: 산출물 건물 이동 실패 또는 산출물 소진");
            CancelWork();
            return;
        }

        // ── Phase 2: 운반력만큼 수령 ───────────────────────────────────────
        // 운반력은 '더미(슬롯) 개수'다 — 바닥 아이템 운반과 같은 규약.
        // 한 더미에 몇 개가 들었는지는 세지 않으므로, 한 종류는 있는 대로 다 집는다.
        var carryPile = carriedPile = new Dictionary<ItemData, int>();
        int remainingSlots = GetCarryCapacity();

        var pending = new List<ResourceCost>();
        source.GetPendingOutputs(pending);

        foreach (var stack in pending)
        {
            if (remainingSlots <= 0) break;
            if (stack.item == null || stack.amount <= 0) continue;

            int taken = source.TakeOutput(stack.item, stack.amount);
            if (taken <= 0) continue;

            AddToCarryPile(carryPile, stack.item, taken);
            remainingSlots--;
        }

        haulOrder.CompleteWork(employee);

        if (carryPile.Count == 0)
        {
            // 다른 직원이 먼저 비웠다 — 헛걸음이지만 정상 종료
            CancelWork();
            return;
        }

        if (showDebugInfo)
            Debug.Log($"[Work] {employee.DisplayName}: 산출물 수령 → {SummarizePile(carryPile)}");

        // ── Phase 3: 창고 배달 (HaulWorkAsync와 같은 규약) ─────────────────
        await DeliverCarryPileAsync(carryPile, ct);

        IWorkTarget completedTarget = currentWorkTarget;
        WorkOrder   completedOrder  = currentWorkOrder;

        currentWorkTarget = null;
        currentWorkOrder  = null;
        currentWork       = WorkType.None;
        workProgress      = 0f;
        CancelWorkTask();

        if (WorkSystemManager.instance != null && completedTarget != null && completedOrder != null)
            WorkSystemManager.instance.OnWorkerCompletedTarget(employee, completedTarget, completedOrder);
        else
            employee.SetState(EmployeeState.Idle);
    }

    /// <summary>
    /// 들고 있는 더미를 닿을 수 있는 가장 가까운 창고에 입고합니다.
    /// 창고가 아예 없으면 전역 인벤토리로 폴백하고,
    /// 창고는 있지만 못 가면 발밑에 내려놓습니다 (순간이동 금지 — 길은 플레이어가 뚫는다).
    /// </summary>
    private async UniTask DeliverCarryPileAsync(Dictionary<ItemData, int> carryPile, CancellationToken ct)
    {
        Vector2Int myTile = new Vector2Int(
            Mathf.FloorToInt(transform.position.x),
            Mathf.FloorToInt(transform.position.y));

        var stockpiles = StockpileManager.instance;
        if (stockpiles == null || !stockpiles.HasAnyStockpile)
        {
            foreach (var kv in carryPile) InventoryManager.instance?.AddItem(kv.Key, kv.Value);
            if (showDebugInfo) Debug.Log($"[Work] {employee.DisplayName}: 창고 없음 → 인벤토리 직접 추가");
            carryPile.Clear();
            return;
        }

        Stockpile stockpile = stockpiles.GetNearestReachableStockpile(myTile, position =>
            employee.ZoneAssignment?.HasZoneAssigned != true ||
            movement.CanReachExactTile(Vector2Int.FloorToInt(position)));
        if (stockpile == null)
        {
            DropCarryAtFeet(carryPile, "닿는 창고 없음");
            return;
        }

        bool reached    = false;
        bool moveFailed = false;

        employee.SetState(EmployeeState.Moving);
        movement.MoveTo(stockpile.GetDepositPosition(),
            onComplete: () => reached    = true,
            onFailed:   () => moveFailed = true
        );

        await UniTask.WaitUntil(() => reached || moveFailed, GameLoop.Frame, ct);

        if (moveFailed)
        {
            DropCarryAtFeet(carryPile, "창고 이동 실패");
            return;
        }

        foreach (var kv in carryPile) stockpile.Deposit(kv.Key, kv.Value);

        if (showDebugInfo)
            Debug.Log($"[Work] {employee.DisplayName}: 창고 배달 완료 → {SummarizePile(carryPile)}");
        carryPile.Clear();
    }

    private void AssignHaulWork(WorkOrder workOrder, HaulOrder haulOrder)
    {
        if (!haulOrder.IsWorkAvailable())
        {
            employee.SetState(EmployeeState.Idle);
            return;
        }

        currentWorkOrder  = workOrder;
        currentWorkTarget = haulOrder;
        currentWork       = WorkType.Hauling;

        // 아이템 예약 (다른 직원이 중복 할당하지 않도록)
        haulOrder.item?.Claim();

        employee.SetState(EmployeeState.Moving);
        HaulWorkAsync(workOrder, haulOrder, RestartWorkTask()).Forget();
    }

    /// <summary>
    /// 2단계 운반 흐름.
    /// Phase 1: 아이템 위치로 이동 → 픽업 (아이템 파괴)
    /// Phase 2: 창고로 이동 → 배달
    /// </summary>
    private async UniTaskVoid HaulWorkAsync(WorkOrder order, HaulOrder haulOrder, CancellationToken ct)
    {
        const float MULTIPICK_RADIUS = 6f;

        DroppedItem item = haulOrder.item;

        // ── Phase 1: 첫 아이템 위치로 이동 ─────────────────────────────────────
        if (item == null || !item.isActiveAndEnabled)
        {
            if (showDebugInfo) Debug.Log($"[Work] {employee.DisplayName}: Haul 아이템이 이미 없음, 취소");
            CancelWork();
            return;
        }

        Vector3 itemWorldPos = item.transform.position;
        Vector3 pickupPos    = new Vector3(
            Mathf.FloorToInt(itemWorldPos.x) + 0.5f,
            Mathf.FloorToInt(itemWorldPos.y),
            0f
        );

        bool reachedItem = false;
        bool moveFailed  = false;

        movement.MoveTo(pickupPos,
            onComplete: () => reachedItem = true,
            onFailed:   () => moveFailed  = true
        );

        await UniTask.WaitUntil(() => reachedItem || moveFailed
                                        || item == null || !item.isActiveAndEnabled, GameLoop.Frame, ct);

        if (moveFailed || item == null || !item.isActiveAndEnabled)
        {
            if (showDebugInfo) Debug.Log($"[Work] {employee.DisplayName}: 아이템 위치 이동 실패 또는 아이템 소멸");
            haulOrder.item?.Unclaim();
            CancelWork();
            return;
        }

        // 첫 픽업: 캐리 더미에 추가
        var carryPile = carriedPile = new Dictionary<ItemData, int>();
        AddToCarryPile(carryPile, item.itemData, item.quantity);

        haulOrder.CompleteWork(employee);
        item.Remove();
        haulOrder.item = null;

        if (showDebugInfo) Debug.Log($"[Work] {employee.DisplayName}: 1차 픽업 → {SummarizePile(carryPile)}");

        // ── Phase 1.5: carryCapacity까지 인접 아이템 추가 픽업 ───────────────
        int capacity = GetCarryCapacity();
        int remainingSlots = capacity - 1;

        while (remainingSlots > 0 && DroppedItemManager.instance != null)
        {
            Vector2 fromPos = transform.position;
            var nearby = DroppedItemManager.instance.GetNearbyAvailableItems(
                fromPos, MULTIPICK_RADIUS, 1, null);

            if (nearby == null || nearby.Count == 0) break;

            DroppedItem next = nearby[0];
            if (next == null || !next.IsAvailable) break;

            next.Claim();

            Vector3 nextPickupPos = new Vector3(
                Mathf.FloorToInt(next.transform.position.x) + 0.5f,
                Mathf.FloorToInt(next.transform.position.y),
                0f
            );

            bool reachedNext = false;
            bool nextFailed  = false;
            employee.SetState(EmployeeState.Moving);
            movement.MoveTo(nextPickupPos,
                onComplete: () => reachedNext = true,
                onFailed:   () => nextFailed  = true
            );

            await UniTask.WaitUntil(() => reachedNext || nextFailed
                                            || next == null || !next.isActiveAndEnabled, GameLoop.Frame, ct);

            if (nextFailed || next == null || !next.isActiveAndEnabled)
            {
                next?.Unclaim();
                break;
            }

            AddToCarryPile(carryPile, next.itemData, next.quantity);
            next.Remove();
            remainingSlots--;

            if (showDebugInfo)
                Debug.Log($"[Work] {employee.DisplayName}: 추가 픽업, 남은 슬롯 {remainingSlots} → {SummarizePile(carryPile)}");
        }

        // ── Phase 2: 창고로 이동 → 배달 ─────────────────────────────────────
        await DeliverCarryPileAsync(carryPile, ct);

        // 작업 완료 처리
        IWorkTarget completedTarget = currentWorkTarget;
        WorkOrder   completedOrder  = currentWorkOrder;

        currentWorkTarget    = null;
        currentWorkOrder     = null;
        currentWork          = WorkType.None;
        workProgress         = 0f;
        CancelWorkTask();

        if (WorkSystemManager.instance != null && completedTarget != null && completedOrder != null)
            WorkSystemManager.instance.OnWorkerCompletedTarget(employee, completedTarget, completedOrder);
        else
            employee.SetState(EmployeeState.Idle);
    }

    /// <summary>
    /// 경로 비교에 쓸 후보로 충분한 양을 모을 수 없을 때 재고와 도달 가능 여부를 다시 확인합니다.
    /// </summary>
    private IMaterialSource FindNearestMaterialSource(Vector2Int from, ItemData item, int amount,
        Predicate<IMaterialSource> accept)
    {
        bool CanPickUp(IMaterialSource source) => (accept == null || accept(source)) &&
            (employee.ZoneAssignment?.HasZoneAssigned != true ||
             movement.CanReachExactTile(Vector2Int.FloorToInt(source.GetWithdrawPosition())));
        IMaterialSource stock = StockpileManager.instance?.GetNearestStockpileWith(from, item, amount, CanPickUp);
        IMaterialSource other = MaterialSourceRegistry.instance?.FindNearestWith(from, item, amount, CanPickUp);

        if (stock == null) return other;
        if (other == null) return stock;

        return Dist(from, stock) <= Dist(from, other) ? stock : other;
    }

    private static float Dist(Vector2Int from, IMaterialSource src)
    {
        Vector3 p = src.GetWithdrawPosition();
        return Vector2Int.Distance(from, new Vector2Int(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y)));
    }

    private Queue<IMaterialSource> PlanMaterialPickups(MaterialRequest request, int amount, float pickupTime)
    {
        var start = movement.GetFootTile();
        var site = request.receiver as ConstructionSite;
        var destination = Vector2Int.FloorToInt(request.receiver.GetDeliveryPosition());
        var sources = new List<IMaterialSource>();
        if (StockpileManager.instance != null)
        {
            foreach (var stock in StockpileManager.instance.All)
                if (stock != null && stock.CanWithdraw && stock.GetStoredAmount(request.itemData) > 0)
                    sources.Add(stock);
        }
        if (MaterialSourceRegistry.instance != null)
            sources.AddRange(MaterialSourceRegistry.instance.GetAvailableSources(request.itemData));

        // 후보 타일을 좁혀 대량의 바닥 더미가 있어도 경로 탐색 횟수를 제한한다.
        // 같은 칸의 더미는 모두 남기고, 전량을 보유한 출처도 별도로 비교한다.
        var candidates = sources
            .Select(source => (source, tile: Vector2Int.FloorToInt(source.GetWithdrawPosition()),
                count: source.GetStoredAmount(request.itemData)))
            .Where(pickup => employee.ZoneAssignment?.Allows(pickup.source.GetWithdrawPosition()) != false &&
                ReachabilityMap.CanReach(start, pickup.source.GetWithdrawPosition()))
            .OrderBy(pickup => Vector2Int.Distance(start, pickup.tile) + Vector2Int.Distance(pickup.tile, destination))
            .ToList();
        var nearby = candidates.GroupBy(pickup => pickup.tile).Take(Mathf.Clamp(amount, 12, 24))
            .SelectMany(group => group).ToList();
        var full = candidates.Where(pickup => pickup.count >= amount).Take(8);

        var travelTimes = new Dictionary<(Vector2Int from, Vector2Int to), float>();
        float TravelTime(Vector2Int from, Vector2Int to)
        {
            var leg = (from, to);
            if (!travelTimes.TryGetValue(leg, out float time))
            {
                time = movement.EstimateTravelTime(from, to, exactGoal: site != null);
                travelTimes.Add(leg, time);
            }
            return time;
        }

        var deliveryTimes = new Dictionary<Vector2Int, float>();
        float DeliveryTime(Vector2Int from)
        {
            if (!deliveryTimes.TryGetValue(from, out float time))
            {
                if (site == null)
                    time = TravelTime(from, destination);
                else
                    time = site.TryGetDeliveryPosition(from, out var delivery)
                        ? TravelTime(from, Vector2Int.FloorToInt(delivery))
                        : float.PositiveInfinity;
                deliveryTimes.Add(from, time);
            }
            return time;
        }

        IMaterialSource direct = null;
        float directTime = float.PositiveInfinity;
        foreach (var pickup in full)
        {
            float time = TravelTime(start, pickup.tile) + pickupTime + DeliveryTime(pickup.tile);
            if (time >= directTime) continue;
            direct = pickup.source;
            directTime = time;
        }

        var route = new Queue<IMaterialSource>();
        var position = start;
        float elapsed = 0f;
        bool usedStockpile = false;
        while (amount > 0 && elapsed < directTime)
        {
            // 매번 다음 수집 지점까지 이동한 뒤 현장에 가는 비용이 가장 작은 곳을 고른다.
            int bestIndex = -1;
            float bestTime = float.PositiveInfinity;
            for (int i = 0; i < nearby.Count; i++)
            {
                var pickup = nearby[i];
                if (usedStockpile && pickup.source is Stockpile) continue;
                float time = TravelTime(position, pickup.tile) + DeliveryTime(pickup.tile);
                if (time > bestTime || (time == bestTime &&
                    (bestIndex < 0 || pickup.count <= nearby[bestIndex].count))) continue;
                bestIndex = i;
                bestTime = time;
            }
            if (bestIndex < 0) break;

            var next = nearby[bestIndex];
            elapsed += TravelTime(position, next.tile) + pickupTime;
            position = next.tile;
            route.Enqueue(next.source);
            amount -= next.count;
            usedStockpile |= next.source is Stockpile; // 창고는 같은 재고를 공유한다.
            nearby.RemoveAt(bestIndex);
        }

        if (amount <= 0 && elapsed + DeliveryTime(position) < directTime) return route;
        return direct == null ? null : new Queue<IMaterialSource>(new[] { direct });
    }

    private void AssignWithdrawWork(WorkOrder workOrder, WithdrawOrder withdrawOrder)
    {
        if (!withdrawOrder.IsWorkAvailable())
        {
            employee.SetState(EmployeeState.Idle);
            return;
        }

        currentWorkOrder  = workOrder;
        currentWorkTarget = withdrawOrder;
        currentWork       = workOrder.workType; // 보통 운반, 조리 재료는 조리

        employee.SetState(EmployeeState.Moving);
        WithdrawWorkAsync(workOrder, withdrawOrder, RestartWorkTask()).Forget();
    }

    /// <summary>
    /// 2단계 출고 흐름.
    /// Phase 1: 선택한 경로를 따라 자재를 수집
    /// Phase 2: receiver.GetDeliveryPosition()으로 이동 → OnMaterialDelivered 호출
    /// </summary>
    private async UniTaskVoid WithdrawWorkAsync(WorkOrder order, WithdrawOrder withdrawOrder, CancellationToken ct)
    {
        var request = withdrawOrder.request;
        if (request == null || request.itemData == null || request.amount <= 0)
        {
            CancelWork();
            return;
        }

        // ── Phase 1: 자재 지점을 돌며 요청량 수집 → 출고 ─────────────────────
        // 전량 출고와 여러 지점 수집의 총비용을 비교한다. 재고가 바뀌면 남은 양을 다시 계획한다.
        const int MAX_EXTRA_ATTEMPTS = 3;

        var carryPile = carriedPile = new Dictionary<ItemData, int>();
        IMaterialSource source = null;
        int  gathered    = 0;
        bool moveFailed  = false;
        int  maxAttempts = request.amount + MAX_EXTRA_ATTEMPTS;

        var site = request.receiver as ConstructionSite;
        Predicate<IMaterialSource> accept = null;
        if (site != null)
        {
            accept = candidate =>
            {
                var sourceTile = Vector2Int.FloorToInt(candidate.GetWithdrawPosition());
                return movement.CanReachExactTile(sourceTile) && site.TryGetDeliveryPosition(sourceTile, out _);
            };
        }

        Queue<IMaterialSource> pickups = null;
        for (int attempt = 0; attempt < maxAttempts && gathered < request.amount; attempt++)
        {
            int need = request.amount - gathered;
            Vector2Int footTile = new Vector2Int(
                Mathf.FloorToInt(transform.position.x),
                Mathf.FloorToInt(transform.position.y)
            );

            if (pickups == null || pickups.Count == 0)
                pickups = PlanMaterialPickups(request, need, withdrawOrder.GetWorkTime());

            source = pickups != null && pickups.Count > 0
                ? pickups.Dequeue()
                : FindNearestMaterialSource(footTile, request.itemData, 1, accept);

            if (source == null) break;
            if ((source is UnityEngine.Object sourceObject && sourceObject == null) ||
                !source.IsSourceAvailable || source.GetStoredAmount(request.itemData) <= 0)
            {
                pickups = null;
                continue;
            }

            Vector3 sourcePos = source.GetWithdrawPosition();

            bool reachedSource = false;
            moveFailed = false;
            Action onArrive = () => reachedSource = true;
            Action onFailure = () => moveFailed = true;
            if (site != null) movement.MoveToExactTile(sourcePos, onComplete: onArrive, onFailed: onFailure);
            else movement.MoveTo(sourcePos, onComplete: onArrive, onFailed: onFailure);

            await UniTask.WaitUntil(() => reachedSource || moveFailed
                                             || !request.receiver.IsRequestStillValid(), GameLoop.Frame, ct);

            if (moveFailed || !request.receiver.IsRequestStillValid())
            {
                DropCarryAtFeet(carryPile, "출고 중단");
                request.receiver?.OnMaterialRequestFailed(request.itemData, request.amount);
                CancelWork();
                return;
            }

            // 도착 후 출고 — 이동하는 사이 자재가 소진됐으면 다음 후보 지점으로 재시도
            bool sourceStillHere = !(source is UnityEngine.Object arrivedSource && arrivedSource == null) &&
                source.IsSourceAvailable &&
                Vector2Int.FloorToInt(source.GetWithdrawPosition()) == Vector2Int.FloorToInt(sourcePos);
            int take = sourceStillHere ? Mathf.Min(need, source.GetStoredAmount(request.itemData)) : 0;
            if (take > 0 && source.Withdraw(request.itemData, take))
            {
                gathered += take;
                AddToCarryPile(carryPile, request.itemData, take);
            }
            else
            {
                pickups = null;
                if (showDebugInfo)
                    Debug.Log($"[Work] {employee.DisplayName}: 출고 실패(도착 전 소진) — " +
                              $"다른 자재 지점 재탐색 ({attempt + 1}/{maxAttempts})");
            }
        }

        if (gathered < request.amount)
        {
            if (showDebugInfo)
                Debug.Log($"[Work] {employee.DisplayName}: 자재 {request.itemData.itemName}×{request.amount} 수집 실패 ({gathered}개만 확보)");
            DropCarryAtFeet(carryPile, "자재 부족");
            request.receiver?.OnMaterialRequestFailed(request.itemData, request.amount);
            CancelWork();
            return;
        }

        // ── Phase 1.5: 같은 자재의 다른 pending WithdrawOrder를 capacity까지 추가 픽업 ──
        // 한 번에 여러 사이트의 같은 자재 운반을 묶어 효율 ↑ (직원 carry capacity 활용)
        int capacity = GetCarryCapacity();
        int remainingCapacity = capacity - request.amount;
        if (remainingCapacity > 0 && WorkSystemManager.instance != null)
        {
            foreach (var wo in WorkSystemManager.instance.AllOrders.ToList())
            {
                if (remainingCapacity <= 0) break;
                if (wo == order) continue;
                if (wo.workType != WorkType.Hauling) continue;
                if (!wo.isActive || wo.isPaused) continue;
                if (wo.taskQueue == null) continue;

                foreach (var t in wo.taskQueue.PendingTasks.ToList())
                {
                    if (remainingCapacity <= 0) break;
                    if (!(t.target is WithdrawOrder otherWO)) continue;
                    var otherReq = otherWO.request;
                    if (otherReq == null) continue;
                    if (otherReq.itemData != request.itemData) continue;
                    if (otherReq.amount > remainingCapacity) continue;
                    if (!otherWO.IsWorkAvailable()) continue;
                    if (source.GetStoredAmount(otherReq.itemData) < otherReq.amount) continue;
                    // 지금 닿지 않는 사용처(아래 칸이 아직 없는 세로 사다리 등)는 묶지 않는다 — 들고 가다 내려놓기만 반복한다
                    Vector2Int sourceTile = movement.GetFootTile();
                    if (otherReq.receiver is ConstructionSite otherSite)
                    {
                        if (!otherSite.TryGetDeliveryPosition(sourceTile, out _)) continue;
                    }
                    else if (!ReachabilityMap.CanReach(sourceTile, otherReq.receiver.GetDeliveryPosition())) continue;

                    // task를 직원에게 lock (다른 직원 픽업 방지) → 성공해야 출고
                    if (!wo.taskQueue.TryReserveForWorker(t, employee)) continue;

                    if (source.Withdraw(otherReq.itemData, otherReq.amount))
                    {
                        AddToCarryPile(carryPile, otherReq.itemData, otherReq.amount);
                        additionalDeliveries.Enqueue((otherWO, t, wo));
                        remainingCapacity -= otherReq.amount;

                        if (showDebugInfo)
                            Debug.Log($"[Work] {employee.DisplayName}: 추가 픽업 {otherReq.itemData.itemName}×{otherReq.amount} " +
                                      $"(남은 capacity={remainingCapacity})");
                    }
                    else
                    {
                        // 출고 실패 → reserve 롤백 (task를 pending으로 되돌림 — Unassign만 하면 배정 목록에 좀비로 남았다)
                        wo.taskQueue.ReleaseReservation(t);
                    }
                }
            }
        }

        if (showDebugInfo)
            Debug.Log($"[Work] {employee.DisplayName}: 출고 완료 → {SummarizePile(carryPile)} " +
                      $"(추가 사이트 {additionalDeliveries.Count}곳 포함)");

        // ── Phase 2: 첫 사용처로 이동 → 인계 ──────────────────────────────────
        if (!request.receiver.IsRequestStillValid())
        {
            // 운반 중 사용처가 무효화됨 → 자재 환불 (가장 가까운 창고에 반납)
            DropCarryAtFeet(carryPile, "사용처 무효화");
            request.receiver?.OnMaterialRequestFailed(request.itemData, request.amount);
            FinishWithdrawWork();
            return;
        }

        bool canDeliverNow = await MoveToDeliveryAsync(request.receiver, ct);
        ct.ThrowIfCancellationRequested();
        if (!canDeliverNow)
        {
            DropCarryAtFeet(carryPile, request.receiver.IsRequestStillValid() ? "사용처 이동 실패" : "사용처 무효화");
            request.receiver?.OnMaterialRequestFailed(request.itemData, request.amount);
            // 사용처는 그대로인데 못 건넸다 → 태스크를 큐로 되돌린다 (완료 처리하면 사용처가 재료를 영영 못 받는다).
            // 이동 실패뿐 아니라 범위에 들어온 직후 사다리 칸 사이에서 멈추며 되돌려진 경우 등도 같다
            if (request.receiver.IsRequestStillValid()) CancelWork();
            else FinishWithdrawWork();
            return;
        }

        // 첫 인계
        request.receiver.OnMaterialDelivered(request.itemData, request.amount);
        withdrawOrder.CompleteWork(employee);
        RemoveFromCarryPile(carryPile, request.itemData, request.amount);

        if (showDebugInfo)
            Debug.Log($"[Work] {employee.DisplayName}: 자재 인계 완료 → {request.itemData.itemName}×{request.amount}");

        // ── Phase 2.5: 추가 사용처들 순회 → 인계 ──────────────────────────────
        while (additionalDeliveries.Count > 0)
        {
            var (otherWO, otherTask, otherOrder) = additionalDeliveries.Peek();
            var req = otherWO.request;
            if (req == null)
            {
                additionalDeliveries.Dequeue();
                otherOrder.taskQueue.CancelTask(otherTask);
                continue;
            }

            if (!req.receiver.IsRequestStillValid())
            {
                additionalDeliveries.Dequeue();
                ReturnSingleItem(req.itemData, req.amount, "추가 사용처 무효화");
                req.receiver?.OnMaterialRequestFailed(req.itemData, req.amount);
                ReleaseOrCancel(otherOrder, otherTask, req);
                RemoveFromCarryPile(carryPile, req.itemData, req.amount);
                continue;
            }

            bool canDeliverNext = await MoveToDeliveryAsync(req.receiver, ct);
            ct.ThrowIfCancellationRequested();
            additionalDeliveries.Dequeue();
            if (!canDeliverNext)
            {
                ReturnSingleItem(req.itemData, req.amount,
                    req.receiver.IsRequestStillValid() ? "추가 사용처 이동 실패" : "추가 사용처 무효화");
                req.receiver?.OnMaterialRequestFailed(req.itemData, req.amount);
                ReleaseOrCancel(otherOrder, otherTask, req);
                RemoveFromCarryPile(carryPile, req.itemData, req.amount);
                continue;
            }

            // 인계 + task 완료 (WorkSystemManager에 등록 안 됐으므로 직접 CompleteTask)
            req.receiver.OnMaterialDelivered(req.itemData, req.amount);
            otherOrder.taskQueue.CompleteTask(otherTask);
            RemoveFromCarryPile(carryPile, req.itemData, req.amount);

            if (showDebugInfo)
                Debug.Log($"[Work] {employee.DisplayName}: 추가 인계 완료 → {req.itemData.itemName}×{req.amount}");
        }

        FinishWithdrawWork();
    }

    private async UniTask<bool> MoveToDeliveryAsync(IMaterialReceiver receiver, CancellationToken ct)
    {
        var site = receiver as ConstructionSite;
        Vector3 position;
        if (site != null)
        {
            if (!site.TryGetDeliveryPosition(movement.GetFootTile(), out position)) return false;
        }
        else
        {
            position = receiver.GetDeliveryPosition();
        }

        var tile = Vector3Int.FloorToInt(position);
        bool CanHandOff() => !movement.IsMoving && movement.HasStableFooting &&
            (site != null ? movement.IsAtWorkPosition(position) : IsPositionInWorkRange(tile));

        if (CanHandOff()) return receiver.IsRequestStillValid();

        bool arrived = false;
        bool failed = false;
        Action onArrive = () => arrived = true;
        Action onFailure = () => failed = true;
        employee.SetState(EmployeeState.Moving);
        if (site != null) movement.MoveToExactTile(position, onComplete: onArrive, onFailed: onFailure);
        else movement.MoveTo(position, onComplete: onArrive, onFailed: onFailure);

        await UniTask.WaitUntil(() => arrived || failed || !receiver.IsRequestStillValid(),
            GameLoop.Frame, ct);

        if (!arrived && !failed)
        {
            movement.StopMoving();
            employee.SetState(EmployeeState.Idle);
        }

        return arrived && !failed && receiver.IsRequestStillValid() && CanHandOff();
    }

    /// <summary>운반 실패/취소 시 추가 reserve된 task들을 정리합니다.</summary>
    private void ReleaseAdditionalDeliveries()
    {
        while (additionalDeliveries.Count > 0)
        {
            var (delivery, task, order) = additionalDeliveries.Dequeue();
            if (!ReferenceEquals(task.assignedWorker, employee)) continue;
            ReleaseOrCancel(order, task, delivery.request);
        }
    }

    /// <summary>
    /// 묶음으로 집은 추가 몫을 못 건넸을 때 — 사용처가 그대로면 태스크를 대기열로 되돌려 다시 운반하게 하고,
    /// 사용처가 사라졌을 때만 취소한다. (예전엔 늘 취소해서, 아직 길이 없는 사다리 청사진 등이 자재를 영영 못 받았다)
    /// </summary>
    private static void ReleaseOrCancel(WorkOrder order, WorkTask task, MaterialRequest req)
    {
        if (req != null && req.receiver != null && req.receiver.IsRequestStillValid()) order.taskQueue.ReleaseReservation(task);
        else order.taskQueue.CancelTask(task);
    }

    /// <summary>단일 아이템을 발밑에 내려놓습니다.</summary>
    private void ReturnSingleItem(ItemData item, int amount, string reason)
    {
        if (item == null || amount <= 0) return;
        var tmp = new Dictionary<ItemData, int> { [item] = amount };
        DropCarryAtFeet(tmp, reason);
    }

    /// <summary>carryPile에서 특정 아이템 일정량을 차감합니다.</summary>
    private static void RemoveFromCarryPile(Dictionary<ItemData, int> pile, ItemData data, int qty)
    {
        if (pile == null || data == null || qty <= 0) return;
        if (!pile.TryGetValue(data, out int cur)) return;
        cur -= qty;
        if (cur <= 0) pile.Remove(data);
        else          pile[data] = cur;
    }

    /// <summary>WithdrawWorkAsync 종료 시 공통 정리/통보.</summary>
    private void FinishWithdrawWork()
    {
        IWorkTarget completedTarget = currentWorkTarget;
        WorkOrder   completedOrder  = currentWorkOrder;

        currentWorkTarget    = null;
        currentWorkOrder     = null;
        currentWork          = WorkType.None;
        workProgress         = 0f;
        CancelWorkTask();

        if (WorkSystemManager.instance != null && completedTarget != null && completedOrder != null)
            WorkSystemManager.instance.OnWorkerCompletedTarget(employee, completedTarget, completedOrder);
        else
            employee.SetState(EmployeeState.Idle);
    }

    /// <summary>
    /// 들고 있는 더미를 직원 발밑에 바닥 아이템으로 내려놓습니다 (운반 실패·중단 시).
    /// 창고로 순간이동시키지 않는다 — 내려놓은 더미는 그대로 자재로 쓰이고, 창고에 닿으면 다시 운반된다.
    /// </summary>
    private void DropCarryAtFeet(Dictionary<ItemData, int> carryPile, string reason)
    {
        if (carryPile == null || carryPile.Count == 0) return;

        Vector3 dropPos = transform.position + new Vector3(0f, 0.5f, 0f);
        foreach (var kv in carryPile)
        {
            if (DroppedItemManager.instance != null)
                DroppedItemManager.instance.SpawnItem(kv.Key, kv.Value, dropPos);
            else
                InventoryManager.instance?.AddItem(kv.Key, kv.Value); // 드롭 시스템이 없는 씬 폴백
        }

        if (showDebugInfo)
            Debug.Log($"[Work] {employee.DisplayName}: 발밑에 내려놓음({reason}) → {SummarizePile(carryPile)}");
        carryPile.Clear(); // 손을 떠났다 — 취소 시 다시 내려놓지 않게
    }

    /// <summary>같은 ItemData는 합산해서 캐리 더미에 추가합니다.</summary>
    private static void AddToCarryPile(Dictionary<ItemData, int> pile, ItemData data, int qty)
    {
        if (pile == null || data == null || qty <= 0) return;
        if (pile.TryGetValue(data, out int existing))
            pile[data] = existing + qty;
        else
            pile[data] = qty;
    }

    /// <summary>디버그 로그용 캐리 더미 요약 문자열.</summary>
    private static string SummarizePile(Dictionary<ItemData, int> pile)
    {
        if (pile == null || pile.Count == 0) return "(empty)";
        var sb = new System.Text.StringBuilder();
        bool first = true;
        foreach (var kv in pile)
        {
            if (!first) sb.Append(", ");
            sb.Append(kv.Key?.itemName ?? "?").Append(" × ").Append(kv.Value);
            first = false;
        }
        return sb.ToString();
    }

    /// <summary>
    /// 연구 작업을 할당합니다 (연구 작업대 전용).
    /// 직원이 workPosition으로 이동 후 연구 작업을 시작합니다.
    /// </summary>
    /// <param name="bench">연구할 작업대</param>
    /// <param name="workPos">이동할 작업 위치</param>
    public void AssignResearchWork(ResearchWorkbench bench, Vector3 workPos)
    {
        if (bench == null) return;
        if (employee.IsIncapacitated || employee.State == EmployeeState.MentalBreak) return;

        if (currentWorkTarget != null || currentResearchBench != null)
        {
            CancelWork();
        }
        // 연구 벤치는 IWorkTarget을 사용하지 않으므로 별도 필드에 저장
        currentResearchBench = bench;
        currentWork = WorkType.Research;

        if (movement != null)
        {
            employee.SetState(EmployeeState.Moving);

            movement.MoveToExactTile(workPos,
                onComplete: () =>
                {
                    if (currentResearchBench == bench)
                        StartResearchWork(bench, workPos);
                },
                onFailed: () =>
                {
                    CancelWork();
                }
            );
        }
        else
        {
            CancelWork();
        }
    }

    private void StartResearchWork(ResearchWorkbench bench, Vector3 workPos)
    {
        if (bench == null || !bench.IsWorkAvailable() || !movement.IsAtWorkPosition(workPos))
        {
            CancelWork();
            return;
        }

        employee.SetState(EmployeeState.Working);
        currentWork = WorkType.Research;
        workProgress = 0f;

        ResearchWorkAsync(bench, workPos, RestartWorkTask()).Forget();
    }

    private async UniTaskVoid ResearchWorkAsync(ResearchWorkbench bench, Vector3 workPos, CancellationToken ct)
    {
        float visualTimer = 0f;
        const float VISUAL_CYCLE = 10f;   // 진행 바 1사이클 시간 (초)

        while (bench != null &&
               bench.IsWorkAvailable() &&
               movement.IsAtWorkPosition(workPos) &&
               employee.State == EmployeeState.Working)
        {
            float speed = GetWorkSpeed(WorkType.Research);
            if (speed <= 0f)
            {
                Debug.LogWarning($"[EmployeeWork] {employee.DisplayName}: 연구 속도 0 이하, 연구 중단");
                break;
            }

            // 연구 포인트 누적
            bench.OnResearchTick(speed, Time.deltaTime);

            // 시각적 진행도 (무한 반복 사이클)
            visualTimer += Time.deltaTime;
            if (visualTimer >= VISUAL_CYCLE)
            {
                // 작업 적성 경험치 — 연구는 '완료'가 없어 한 사이클마다, 다른 작업과 같이 1초당 1
                visualTimer -= VISUAL_CYCLE;
                growth?.GainWorkExperience(WorkType.Research, Mathf.RoundToInt(VISUAL_CYCLE));
            }
            workProgress = visualTimer / VISUAL_CYCLE;

            await UniTask.Yield(GameLoop.Frame, ct);
        }

        // 작업이 자연 종료될 때 벤치에 알림
        if (currentResearchBench != null)
        {
            currentResearchBench.OnWorkerLeft();
            currentResearchBench = null;
        }

        currentWork = WorkType.None;
        workProgress = 0f;
        CancelWorkTask();
        if (employee.State == EmployeeState.Working) employee.SetState(EmployeeState.Idle);
    }

    private void StartWork(IWorkTarget target)
    {
        if (target == null || !target.IsWorkAvailable())
        {
            if (employee.Draft?.ForcedWorkType.HasValue == true) CancelWork();
            else CompleteWork();
            return;
        }

        if (target is InteractionManager.DraftToolWork tool && !tool.IsInRange)
        {
            CancelWork();
            return;
        }

        if (target is MiningOrder mining &&
            (movement?.HasStableFooting != true || !mining.IsSafeWorkPosition(movement.GetFootTile(), movement.Pathfinder)))
        {
            CancelWork();
            return;
        }

        employee.SetState(EmployeeState.Working);
        currentWork = target.GetWorkType();

        float speed = GetWorkSpeed(currentWork);
        if (speed <= 0f)
        {
            Debug.LogWarning($"[Work] {employee.DisplayName}: 작업 속도 0 이하, 작업 취소");
            CancelWork();
            return;
        }

        // 진행도가 대상에 누적되는 작업(건설·철거)은 전용 루프를 탄다 —
        // 중단해도 진행이 남고 다른 직원이 이어받을 수 있다.
        if (target is IProgressiveWork progressive)
        {
            PerformProgressiveWorkAsync(target, progressive, RestartWorkTask()).Forget();
            return;
        }

        float workTime = target.GetWorkTime() / speed;
        PerformWorkAsync(target, workTime, RestartWorkTask()).Forget();
    }

    /// <summary>
    /// 작업량 누적형 작업 루프 (건설·철거).
    ///
    /// 매 프레임 직원의 현재 작업 속도만큼 작업량을 대상에 넣는다. 속도는 특성·피로·정신 이상·
    /// 침식·연구가 곱해진 값이라 유능한 직원일수록 같은 시간에 더 많이 진행시킨다.
    /// 중단 시 지금까지 넣은 작업량은 대상에 그대로 남는다.
    /// </summary>
    private async UniTaskVoid PerformProgressiveWorkAsync(IWorkTarget target, IProgressiveWork progressive, CancellationToken ct)
    {
        float total = Mathf.Max(0.01f, progressive.GetWorkAmount());
        workProgress = Mathf.Clamp01(progressive.GetAccumulatedWork() / total);

        while (progressive.GetAccumulatedWork() < total)
        {
            if (employee.State != EmployeeState.Working || !target.IsWorkAvailable() ||
                ((target is BuildOrder || target is BuildingRepairOrder) &&
                 (movement?.HasStableFooting != true ||
                  !IsPositionInWorkRange(Vector3Int.FloorToInt(target.GetWorkPosition()), GetBuildingWorkSize(target)))))
            {
                Debug.Log($"[Work] {employee.DisplayName}: {target.GetWorkType()} 중단 — " +
                          $"진행도 {progressive.GetAccumulatedWork():F1}/{total:F1}는 대상에 보존됨");
                CancelWork();
                return;
            }

            float speed = GetWorkSpeed(currentWork);
            if (speed <= 0f)
            {
                Debug.LogWarning($"[Work] {employee.DisplayName}: 작업 속도 0 이하, 작업 취소");
                CancelWork();
                return;
            }

            progressive.AddWork(speed * Time.deltaTime);
            workProgress = Mathf.Clamp01(progressive.GetAccumulatedWork() / total);

            await UniTask.Yield(GameLoop.Frame, ct);
        }

        // 작업 적성 경험치 — 총 작업량에 비례
        growth?.GainWorkExperience(target.GetWorkType(), Mathf.Max(1, Mathf.RoundToInt(total)));

        CompleteWork();
    }

    private static Vector2Int GetBuildingWorkSize(IWorkTarget target)
    {
        if (target is BuildOrder build && build.buildingData != null) return build.buildingData.size;
        if (target is BuildingRepairOrder repair) return repair.BuildingSize;
        return Vector2Int.one;
    }

    /// <summary>다음에 시작하는 시간제 작업의 진행도 — 불러온 강제 작업을 하던 데서 이어 한다</summary>
    internal float ResumeProgress { private get; set; }

    private async UniTaskVoid PerformWorkAsync(IWorkTarget target, float workTime, CancellationToken ct)
    {
        workProgress = Mathf.Clamp01(ResumeProgress);
        ResumeProgress = 0f;

        while (workProgress < 1f)
        {
            workProgress += Time.deltaTime / workTime;

            if (employee.State != EmployeeState.Working || !target.IsWorkAvailable() ||
                (target is ExplorationCache && !movement.IsAtWorkPosition(target.GetWorkPosition())) ||
                (target is InteractionManager.DraftToolWork tool && !tool.IsInRange))
            {
                // 작업이 중단된 사유 명확히 로깅
                string reason = (employee.State != EmployeeState.Working)
                    ? $"State 변경됨 (현재={employee.State})"
                    : "Target.IsWorkAvailable=false (이미 처리되었거나 무효화됨)";
                Debug.LogWarning($"[Work] {employee.DisplayName}: 작업 중단 → {reason} " +
                                 $"(progress={workProgress:F2}, target={target.GetWorkType()}@{target.GetWorkPosition()})");
                CancelWork();
                return;
            }

            await UniTask.Yield(GameLoop.Frame, ct);
        }

        if (target is MiningOrder mining &&
            (movement?.HasStableFooting != true ||
             !IsPositionInWorkRange(Vector3Int.FloorToInt(mining.GetWorkPosition())) ||
             !mining.CanRemoveSupport() || !mining.KeepsReturnPath(movement)))
        {
            // 캐면 길이 끊기는 칸은 지형이 바뀌기 전엔 또 같은 결과다 — 잠시 미뤄 같은 칸만 끝없이 되캐지 않게 한다
            var refused = WorkSystemManager.instance != null ? WorkSystemManager.instance.GetEmployeeTask(employee) : null;
            CancelWork();
            refused?.Refuse(employee);
            return;
        }

        // 작업 적성 경험치 — 해당 작업을 실제로 끝냈을 때만 지급된다(스킬 해금 조건).
        // 오래 걸리는 작업일수록 많이 주도록 소요 시간에 비례시킨다.
        growth?.GainWorkExperience(target.GetWorkType(), Mathf.Max(1, Mathf.RoundToInt(workTime)));

        // 주의: target.CompleteWork(부수효과)는 여기서 직접 호출하지 않는다.
        // CompleteWork() → WSM.OnWorkerCompletedTarget → order.CompleteTask → WorkTask.Complete가
        // 단일 호출 지점이다. (과거 직접 호출+체인 호출의 이중 실행으로 벌목 이중드롭·철거 자원
        // 이중반환이 발생했음 — IWorkTarget 구현체가 가드를 빼먹어도 안전하도록 호출을 단일화)
        CompleteWork();
    }

    private void StartCraftingWork(CraftingOrder craftingOrder)
    {
        if (craftingOrder == null || !craftingOrder.IsWorkAvailable())
        {
            CancelWork();
            return;
        }

        employee.SetState(EmployeeState.Working);
        currentWork = WorkType.Crafting;
        workProgress = 0f;

        craftingOrder.StartWorking();
        CraftingWorkAsync(craftingOrder, RestartWorkTask()).Forget();
    }

    private async UniTaskVoid CraftingWorkAsync(CraftingOrder craftingOrder, CancellationToken ct)
    {
        float workSpeed = GetWorkSpeed(WorkType.Crafting);
        if (workSpeed <= 0f)
        {
            CancelWork();
            return;
        }

        while (craftingOrder != null && craftingOrder.IsWorkAvailable())
        {
            float deltaTime = Time.deltaTime * workSpeed;
            craftingOrder.UpdateProgress(deltaTime);
            workProgress = craftingOrder.CraftingProgress;

            if (craftingOrder.CraftingProgress >= 1f)
            {
                // 작업 적성 경험치 — 다른 작업과 같이 소요 시간에 비례
                growth?.GainWorkExperience(WorkType.Crafting, Mathf.Max(1, Mathf.RoundToInt(craftingOrder.GetWorkTime())));

                currentWorkTarget = null;
                currentWorkOrder = null;
                currentWork = WorkType.None;
                workProgress = 0f;
                CancelWorkTask();

                employee.SetState(employee.IsDrafted ? EmployeeState.Drafted : EmployeeState.Idle);
                return;
            }

            await UniTask.Yield(GameLoop.Frame, ct);
        }

        CancelWork();
    }

    private void CompleteWork()
    {
        if (WorkSystemManager.instance != null && currentWorkTarget != null && currentWorkOrder != null)
        {
            IWorkTarget completedTarget = currentWorkTarget;
            WorkOrder completedOrder = currentWorkOrder;

            currentWorkTarget = null;
            currentWork = WorkType.None;
            workProgress = 0f;
            CancelWorkTask();

            WorkSystemManager.instance.OnWorkerCompletedTarget(employee, completedTarget, completedOrder);

            if (currentWorkTarget == null)
            {
                currentWorkOrder = null;
                employee.SetState(employee.IsDrafted ? EmployeeState.Drafted : EmployeeState.Idle);
            }
        }
        else
        {
            currentWorkTarget = null;
            currentWorkOrder = null;
            currentWork = WorkType.None;
            workProgress = 0f;
            CancelWorkTask();
            employee.SetState(EmployeeState.Idle);
        }
    }

    private void OnDestroy()
    {
        carriedPile = null; // 파괴 중에는 바닥 아이템을 만들지 않는다 (씬 종료·로드)
        CancelWorkTask();
    }

    /// <summary>
    /// 진행 중인 작업 실행을 끊고 새 취소 토큰을 발급합니다.
    /// 직원이 파괴되면 함께 취소되도록 파괴 토큰에 묶습니다.
    /// </summary>
    private CancellationToken RestartWorkTask()
    {
        CancelWorkTask();
        workCts = CancellationTokenSource.CreateLinkedTokenSource(this.GetCancellationTokenOnDestroy());
        return workCts.Token;
    }

    #region 치료 (소생·돌보기)

    /// <summary>옮기는 중인 쓰러진 동료 (작업이 끊기면 발밑에 내려놓는다)</summary>
    private EmployeeDowned carriedPatient;
    /// <summary>소생용으로 잡아 둔 의료 침대</summary>
    private MedicalBed reservedMedicalBed;

    private void ReleaseRescue(bool putDown)
    {
        if (carriedPatient != null)
        {
            if (putDown && carriedPatient.Carrier == employee) carriedPatient.PutDown(transform.position);
            if (reservedMedicalBed != null) reservedMedicalBed.Release(carriedPatient.GetComponent<Employee>());
        }
        carriedPatient = null;
        reservedMedicalBed = null;
    }

    private async UniTask<bool> WalkToAsync(Vector3 pos, Func<bool> stillValid, CancellationToken ct,
        bool exactTile = false, PathOptions options = null)
    {
        bool arrived = false, failed = false;
        employee.SetState(EmployeeState.Moving);
        if (exactTile)
            movement.MoveToExactTile(pos, options, onComplete: () => arrived = true, onFailed: () => failed = true);
        else
            movement.MoveTo(pos, options, onComplete: () => arrived = true, onFailed: () => failed = true);
        await UniTask.WaitUntil(() => arrived || failed || !stillValid(), GameLoop.Frame, ct);
        if (!arrived && !failed) movement.StopMoving();
        return arrived && stillValid();
    }

    private async UniTaskVoid OpenCacheAsync(ExplorationCache cache, CancellationToken ct)
    {
        var position = cache.GetWorkPosition();
        if (!await WalkToAsync(position, cache.IsWorkAvailable, ct, exactTile: true) ||
            !movement.IsAtWorkPosition(position))
        {
            CancelWork();
            return;
        }
        StartWork(cache);
    }

    /// <summary>소생: 환자에게 가서 들고 → 침대로 옮겨 → 소생 작업 → 깨운다</summary>
    private async UniTaskVoid RescueWorkAsync(RescueOrder order, CancellationToken ct)
    {
        var patient = order.patient;
        var downed = patient != null ? patient.GetComponent<EmployeeDowned>() : null;
        bool alreadyCarrying = downed != null && downed.Carrier == employee;
        if (alreadyCarrying) carriedPatient = downed;
        Func<bool> valid = () => patient != null && patient.IsDowned && downed != null &&
                                 (downed.Carrier == null || downed.Carrier == employee);

        if (!valid()) { CancelWork(); return; }

        if (!order.ForceFloor && !alreadyCarrying &&
            !IsPositionInWorkRange(Vector3Int.FloorToInt(patient.transform.position)) &&
            !await WalkToAsync(patient.transform.position, valid, ct))
        { CancelWork(); return; }

        // 환자를 들기 전에 실제로 도착한 칸에서 침대까지 갈 수 있는지 확인한다.
        if (order.ForceFloor ||
            !RescueOrder.FindBed(patient, employee, out var bedPos, out var medical, out var ordinary, movement.GetFootTile()) ||
            (medical != null && !medical.TryReserve(patient)))
        {
            await FloorReviveAsync(order, patient, downed, alreadyCarrying, valid, ct);
            return;
        }
        reservedMedicalBed = medical;
        carriedPatient = downed;

        bool CanContinue() => valid() && (medical != null
            ? medical.IsOperating && medical.Occupant == patient
            : ordinary != null && ordinary.IsFunctional && ordinary.Owner == patient);

        if (!alreadyCarrying) downed.PickUp(employee);

        var carryOptions = RescueOrder.GetCarryOptions(patient);
        if (!await WalkToAsync(bedPos, () => CanContinue() && downed.Carrier == employee, ct,
                exactTile: true, options: carryOptions)) { CancelWork(); return; }
        downed.PutDown(bedPos);

        // 3) 소생
        employee.SetState(EmployeeState.Working);
        float total = ordinary != null ? RescueOrder.SLEEPING_BED_WORK : order.GetWorkTime();
        float done = 0f;
        while (done < total)
        {
            if (!CanContinue() || employee.State != EmployeeState.Working) { CancelWork(); return; }
            float speed = Mathf.Max(0.1f, GetWorkSpeed(WorkType.Treatment));
            done += speed * Time.deltaTime;
            workProgress = Mathf.Clamp01(done / total);
            await UniTask.Yield(GameLoop.Frame, ct);
        }
        if (!CanContinue()) { CancelWork(); return; }

        if (reservedMedicalBed != null) reservedMedicalBed.Release(patient);
        carriedPatient = null;
        reservedMedicalBed = null;
        downed.Revive();
        growth?.GainWorkExperience(WorkType.Treatment, Mathf.RoundToInt(total));
        FinishWithdrawWork();
    }

    /// <summary>바닥 소생: 쓰러진 자리(업고 있었으면 발밑)에서 RescueOrder.FLOOR_WORK만큼 — 진행량은 작업물에 남아 이어 한다</summary>
    private async UniTask FloorReviveAsync(RescueOrder order, Employee patient, EmployeeDowned downed,
        bool alreadyCarrying, Func<bool> valid, CancellationToken ct)
    {
        if (alreadyCarrying) downed.PutDown();
        carriedPatient = null;

        if (!IsPositionInWorkRange(Vector3Int.FloorToInt(patient.transform.position)) &&
            !await WalkToAsync(patient.transform.position, valid, ct))
        { CancelWork(); return; }

        employee.SetState(EmployeeState.Working);
        order.FloorRescuer = employee;
        float total = RescueOrder.FLOOR_WORK;
        while (order.FloorProgress < total)
        {
            if (!valid() || employee.State != EmployeeState.Working ||
                !IsPositionInWorkRange(Vector3Int.FloorToInt(patient.transform.position)))
            {
                if (order.FloorRescuer == employee) order.FloorRescuer = null;
                CancelWork();
                return;
            }
            float speed = Mathf.Max(0.1f, GetWorkSpeed(WorkType.Treatment));
            order.FloorProgress += speed * Time.deltaTime;
            workProgress = Mathf.Clamp01(order.FloorProgress / total);
            await UniTask.Yield(GameLoop.Frame, ct);
        }
        if (order.FloorRescuer == employee) order.FloorRescuer = null;
        if (!valid()) { CancelWork(); return; }

        downed.Revive();
        growth?.GainWorkExperience(WorkType.Treatment, Mathf.RoundToInt(total));
        FinishWithdrawWork();
    }

    /// <summary>돌보기: 요양 중인 환자 곁에서 회복 배율을 켠 채 머문다 (요양이 끝나면 끝)</summary>
    private async UniTaskVoid TreatWorkAsync(TreatOrder order, CancellationToken ct)
    {
        var patient = order.patient;
        Func<bool> valid = () => order.PatientNeedsCare;
        if (!valid()) { CancelWork(); return; }

        if (!IsPositionInWorkRange(Vector3Int.FloorToInt(patient.transform.position)) &&
            !await WalkToAsync(patient.transform.position, valid, ct))
        { CancelWork(); return; }

        employee.SetState(EmployeeState.Working);
        float tended = 0f;
        while (valid() && employee.State == EmployeeState.Working &&
               IsPositionInWorkRange(Vector3Int.FloorToInt(patient.transform.position)))
        {
            order.Tend();
            tended += Time.deltaTime;
            workProgress = patient.Stats.maxHealth > 0f ? patient.Stats.health / patient.Stats.maxHealth : 0f;
            await UniTask.Yield(GameLoop.Frame, ct);
        }

        order.CompleteWork(employee);
        growth?.GainWorkExperience(WorkType.Treatment, Mathf.Max(1, Mathf.RoundToInt(tended)));
        FinishWithdrawWork();
    }

    #endregion

    /// <summary>진행 중인 작업 실행을 취소합니다.</summary>
    private void CancelWorkTask()
    {
        ReleaseRescue(putDown: true);

        // 운반 도중 끊기면 들고 있던 더미는 지역 변수와 함께 사라진다 — 발밑에 내려놓는다
        if (carriedPile != null)
        {
            DropCarryAtFeet(carriedPile, "작업 취소");
            carriedPile = null;
        }

        ReleaseAdditionalDeliveries();

        if (workCts == null) return;

        workCts.Cancel();
        workCts.Dispose();
        workCts = null;
    }

    /// <summary>
    /// 현재 작업을 취소합니다.
    /// </summary>
    public void CancelWork()
    {
        CancelWorkTask();

        // 연구 작업대는 IWorkTarget이 아니므로 별도로 알림
        if (currentResearchBench != null)
        {
            currentResearchBench.OnWorkerLeft();
            currentResearchBench = null;
        }

        if (currentWorkTarget != null)
        {
            currentWorkTarget.CancelWork(employee);

            if (WorkSystemManager.instance != null)
            {
                WorkSystemManager.instance.OnWorkerCancelledWork(employee);
            }

            currentWorkTarget = null;
            currentWorkOrder = null;
        }

        currentWork = WorkType.None;
        workProgress = 0f;
        ResumeProgress = 0f;

        if (movement != null)
        {
            movement.StopMoving();
        }

        if (employee.State != EmployeeState.MentalBreak)
            employee.SetState(employee.IsDrafted ? EmployeeState.Drafted : EmployeeState.Idle);
    }

    #endregion

    #region 작업 우선순위

    /// <summary>
    /// 작업 순서를 통째로 다시 씁니다 (직원 UI에서 박스를 드래그한 결과).
    ///
    /// active에 있는 작업만 수행하고, <b>목록에서의 위치가 곧 우선순위</b>입니다 (앞일수록 먼저).
    /// 목록에 없는 작업은 '작업 하지 않음'으로 내려갑니다 — 결격 작업도 여기로 옵니다.
    /// </summary>
    public void SetWorkOrder(IList<WorkType> active)
    {
        if (workPriorities == null) InitializeWorkPriorities();

        // 휴식은 끌 수 없다 — 빠졌으면 맨 뒤(모든 작업을 쉬기 전에 함)로 되돌린다
        if (active != null && !active.Contains(WorkType.Resting))
        {
            active = new List<WorkType>(active);
            active.Add(WorkType.Resting);
        }

        foreach (var wp in workPriorities)
        {
            int index = active != null ? active.IndexOf(wp.workType) : -1;
            wp.enabled  = index >= 0;
            wp.priority = index >= 0 ? index : DEFAULT_MAX_PRIORITY;
        }
    }

    /// <summary>
    /// 활성 작업의 priority를 0..N-1로 다시 매깁니다.
    ///
    /// 우선순위가 '유일한 인덱스'라는 전제를 세이브 복원 직후에도 지키기 위한 것입니다.
    /// (옛 세이브 + 새 작업 종류 백필이 겹치면 값이 충돌할 수 있습니다)
    /// </summary>
    private void NormalizeOrder()
    {
        if (workPriorities == null) return;

        var active = workPriorities.Where(w => w.enabled).OrderBy(w => w.priority).ToList();
        for (int i = 0; i < active.Count; i++) active[i].priority = i;

        foreach (var wp in workPriorities)
            if (!wp.enabled) wp.priority = DEFAULT_MAX_PRIORITY;
    }

    /// <summary>UI용 — 저장된 순서 그대로의 전체 작업 목록 (활성 먼저, '하지 않음'이 뒤).</summary>
    public List<WorkType> GetWorkTypesInOrder()
    {
        if (workPriorities == null) InitializeWorkPriorities();

        return workPriorities
            .OrderBy(w => w.enabled ? 0 : 1)
            .ThenBy(w => w.priority)
            .Select(w => w.workType)
            .ToList();
    }

    /// <summary>UI용 — 우선순위 목록에서 켜져 있는지 (능력·결격은 보지 않는 날것의 플래그).</summary>
    public bool IsWorkEnabled(WorkType type)
        => workPriorities?.FirstOrDefault(w => w.workType == type)?.enabled ?? false;

    /// <summary>
    /// UI용 — 이 직원이 영구히 못 하는 작업인지 (타고난 결격 · 애초에 없는 능력).
    /// '작업 하지 않음' 칸에 다른 색으로 고정되는 박스의 판정입니다.
    /// </summary>
    public bool IsPermanentlyBlocked(WorkType type)
        => IsDisqualified(type) || Abilities == null || !Abilities.CanPerformWork(type);

    public List<WorkType> GetEnabledWorkTypes()
    {
        if (workPriorities == null)
            InitializeWorkPriorities();

        return workPriorities
            .Where(w => w.enabled && CanPerformWork(w.workType))
            .OrderBy(w => w.priority)
            .Select(w => w.workType)
            .ToList();
    }

    public int GetWorkPriority(WorkType type)
    {
        var work = workPriorities?.FirstOrDefault(w => w.workType == type);
        return work != null ? work.priority : DEFAULT_MAX_PRIORITY;
    }

    #endregion

    #region 휴식 기본 자리

    /// <summary>치료 숙련이 이 레벨 이상이면 '치료에 능한 직원'으로 본다</summary>
    private const int SKILLED_TREATER_LEVEL = 3;

    /// <summary>치료에 능한 직원인지 — 치료 숙련 Lv3 이상이거나 치료 속도를 올리는 특성이 있음</summary>
    public bool IsSkilledTreater()
    {
        if (GetTraitWorkSpeedModifier(WorkType.Treatment) > 1f) return true;
        return employee != null && employee.Growth != null &&
               employee.Growth.GetAptitudeLevel(WorkType.Treatment) >= SKILLED_TREATER_LEVEL;
    }

    /// <summary>
    /// 휴식을 기본 자리에 놓습니다 — 보통은 요양 바로 뒤(기본 순서에선 치료 바로 위 — 지금까지처럼 휴식 시간엔 쉰다),
    /// 치료에 능한 직원은 치료 바로 아래(자는 시간에도 쓰러진 동료를 옮기고 소생한다).
    ///
    /// 새 직원 생성 직후와, 휴식 칸이 없던 옛 저장을 불러온 직후에만 부릅니다
    /// (숙련 레벨이 복원된 뒤여야 하므로 Employee가 부른다). 플레이어가 옮긴 자리는 건드리지 않습니다.
    /// </summary>
    public void PlaceDefaultRest()
    {
        if (workPriorities == null) InitializeWorkPriorities();

        var rest = workPriorities.FirstOrDefault(w => w.workType == WorkType.Resting);
        if (rest == null)
        {
            rest = new WorkPriority { workType = WorkType.Resting };
            workPriorities.Add(rest);
        }
        rest.enabled = true;

        var order = workPriorities.Where(w => w.enabled && w != rest).OrderBy(w => w.priority).ToList();
        int treat = order.FindIndex(w => w.workType == WorkType.Treatment);
        // 보통은 요양 바로 뒤 — 휴식 시간엔 지금까지처럼 아무 일도 하지 않는다
        // (옛 저장에서 플레이어가 채광 등을 치료보다 앞에 뒀어도 밤에 채광하러 가지 않게, '치료 바로 위'가 아니라 요양 바로 뒤).
        // 기본 순서에선 요양 다음이 치료라 둘은 같은 자리다.
        int at = treat >= 0 && IsSkilledTreater()
            ? treat + 1
            : order.FindIndex(w => w.workType == WorkType.Recuperation) + 1;
        order.Insert(Mathf.Clamp(at, 0, order.Count), rest);

        for (int i = 0; i < order.Count; i++) order[i].priority = i;
    }

    #endregion

    #region 작업 범위 / 시야

    /// <summary>
    /// 특정 위치가 현재 직원의 작업 범위 내에 있는지 확인합니다.
    /// </summary>
    public bool IsPositionInWorkRange(Vector3Int targetPosition, Vector2Int buildingSize = default)
        => IsPositionInWorkRangeFrom(GetFootTile(), targetPosition, buildingSize);

    internal bool IsPositionInWorkRangeFrom(Vector3Int standingTile, Vector3Int targetPosition,
        Vector2Int buildingSize = default)
    {
        int sx = Mathf.Max(1, buildingSize.x);
        int sy = Mathf.Max(1, buildingSize.y);

        // 건물 footprint의 각 셀에 대해 인접(좌우 1칸, 위 2칸/아래 1칸) + 시야를 검사한다.
        // 큰 건물은 기준점 한 점이 아니라 footprint 전체를 기준으로 작업 범위를 판정한다.
        for (int i = 0; i < sx; i++)
        {
            for (int j = 0; j < sy; j++)
            {
                Vector3Int cell = new Vector3Int(targetPosition.x + i, targetPosition.y + j, 0);
                int dx = Mathf.Abs(cell.x - standingTile.x);
                int dy = cell.y - standingTile.y;
                if (dx <= 1 && dy >= -1 && dy <= 2 && HasLineOfSight(standingTile, cell))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 직원의 작업 가능 범위 타일 목록을 반환합니다.
    /// </summary>
    public List<Vector3Int> GetWorkableRange()
    {
        List<Vector3Int> workablePositions = new List<Vector3Int>();
        Vector3Int footPosition = GetFootTile();

        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = -1; dy <= 2; dy++)
            {
                Vector3Int targetPos = footPosition + new Vector3Int(dx, dy, 0);

                if (targetPos.x >= 0 && targetPos.x < GameMap.MAP_WIDTH &&
                    targetPos.y >= 0 && targetPos.y < GameMap.MAP_HEIGHT)
                {
                    workablePositions.Add(targetPos);
                }
            }
        }

        return workablePositions;
    }

    private bool HasLineOfSight(Vector3Int from, Vector3Int to)
    {
        GameMap gameMap = MapGenerator.instance?.GameMapInstance;
        if (gameMap == null) return true;

        int footY = from.y;
        int bodyY2 = from.y + 2;

        if (from.x == to.x)
        {
            if (to.y > bodyY2)
            {
                for (int y = bodyY2 + 1; y < to.y; y++)
                {
                    if (IsSolidTile(gameMap, from.x, y)) return false;
                }
            }
            else if (to.y < footY)
            {
                if (IsSolidTile(gameMap, from.x, footY)) return false;

                for (int y = footY - 1; y > to.y; y--)
                {
                    if (IsSolidTile(gameMap, from.x, y)) return false;
                }
            }
        }
        else
        {
            int targetX = to.x;

            if (to.y >= footY && to.y <= bodyY2) return true;

            if (to.y > bodyY2)
            {
                for (int y = bodyY2 + 1; y < to.y; y++)
                {
                    if (IsSolidTile(gameMap, targetX, y)) return false;
                }
            }
            else if (to.y < footY)
            {
                for (int y = footY; y > to.y; y--)
                {
                    if (IsSolidTile(gameMap, targetX, y)) return false;
                }
            }
        }

        return true;
    }

    private bool IsSolidTile(GameMap gameMap, int x, int y)
    {
        if (x < 0 || x >= GameMap.MAP_WIDTH || y < 0 || y >= GameMap.MAP_HEIGHT)
            return false;
        return gameMap.TileGrid[x, y] != 0;
    }

    /// <summary>
    /// 현재 직원의 발·몸통 위치에 이동 차단 타일(청사진·완공 건물)이 있는지 확인합니다.
    /// 이 상태에서 그대로 작업을 시작하면 건설 완료 후 건물 내부에 갇힐 수 있으므로,
    /// AssignWork에서 즉시 StartWork를 건너뛰고 안전한 위치로 이동하도록 강제합니다.
    /// </summary>
    private bool IsCurrentPositionBlocked()
    {
        GameMap gameMap = MapGenerator.instance?.GameMapInstance;
        if (gameMap == null) return false;

        Vector3Int foot = GetFootTile();

        if (foot.x < 0 || foot.x >= GameMap.MAP_WIDTH ||
            foot.y < 0 || foot.y >= GameMap.MAP_HEIGHT)
            return false;

        // 발 타일이 이동 차단이면 직접 막힌 것 (청사진·벽 안)
        if (gameMap.DoesTileBlockMovement(foot.x, foot.y)) return true;

        // 몸통 타일(foot.y + 1)이 이동 차단이면 건물·청사진 안에 서 있는 것
        if (foot.y + 1 < GameMap.MAP_HEIGHT &&
            gameMap.DoesTileBlockMovement(foot.x, foot.y + 1)) return true;

        return false;
    }

    /// <summary>
    /// 직원의 발 또는 몸통이 건설 대상 건물의 footprint 안에 있는지 확인합니다.
    ///
    /// 청사진은 blocksMovement=false로 등록되므로 IsCurrentPositionBlocked()가 잡지 못합니다.
    /// 그러나 건설이 완료되면 해당 위치에 실제 건물이 스폰되기 때문에,
    /// 직원이 footprint 안에서 작업을 시작하면 완공 순간 건물 내부에 파묻히는 버그가 발생합니다.
    /// 이를 방지하기 위해 겹치는 경우 반드시 이동 후 작업하도록 강제합니다.
    /// </summary>
    private bool IsStandingInsideBuildingFootprint(Vector3Int targetTilePos, IWorkTarget target)
    {
        // BuildOrder에서 건물 크기 추출 (기본 1×1)
        Vector2Int size = Vector2Int.one;
        if (target is BuildOrder buildOrder && buildOrder.buildingData != null)
            size = buildOrder.buildingData.size;

        Vector3Int foot = GetFootTile();

        // X축 겹침: 발이 footprint X 범위 안에 있는지
        bool xInside = foot.x >= targetTilePos.x && foot.x < targetTilePos.x + size.x;
        if (!xInside) return false;

        // Y축 겹침: 발(foot.y) 또는 몸통(foot.y + 1) 중 하나라도 footprint Y 범위 안이면 겹침
        bool footYInside = foot.y >= targetTilePos.y && foot.y < targetTilePos.y + size.y;

        // 발이 footprint 안에 있을 때만 막는다(완공 시 직원이 건물 내부에 파묻히는 것을 방지).
        // 몸통만 겹치는 경우(건물 바로 아래/위에서 작업)는 허용한다 — 완공 시 발이 footprint 밖이라 안전.
        return footYInside;
    }

    #endregion

    #region 작업 위치 탐색

    private struct WorkPositionCandidate
    {
        public Vector2Int position;
        public float distance;
        public int heightDiff;
        public int fallSafety;
        public int verticalPriority;
    }

    /// <summary>
    /// 경로 질의용 길찾기 인스턴스.
    /// EmployeeMovement가 가진 것을 재사용하고, 없을 때만 만들어 캐시합니다.
    /// (예전에는 FindWorkablePositionForTarget 호출마다 new 했습니다.)
    /// </summary>
    private TilePathfinder _fallbackPathfinder;

    private TilePathfinder GetPathfinder(GameMap gameMap)
    {
        if (movement != null && movement.Pathfinder != null) return movement.Pathfinder;

        if (_fallbackPathfinder == null && gameMap != null)
            _fallbackPathfinder = new TilePathfinder(gameMap);

        return _fallbackPathfinder;
    }

    /// <summary>
    /// 작업 대상 근처에서 실제로 작업할 수 있는 위치를 찾습니다.
    /// </summary>
    public Vector3 FindWorkablePositionForTarget(Vector3Int targetTilePos, Vector2Int buildingSize = default,
        MiningOrder mining = null)
    {
        Vector3Int currentFootTile = GetFootTile();
        Vector2Int startPos = new Vector2Int(currentFootTile.x, currentFootTile.y);

        GameMap gameMap = MapGenerator.instance != null
            ? MapGenerator.instance.GameMapInstance
            : null;
        TilePathfinder pathfinder = GetPathfinder(gameMap);

        if (pathfinder == null || gameMap == null)
        {
            Debug.LogWarning($"[Work] {employee?.DisplayName}: FindWorkablePosition 실패 - " +
                             $"pathfinder={pathfinder != null}, gameMap={gameMap != null}");
            return Vector3.zero;
        }

        // 디버그 카운터: 어느 단계에서 후보가 걸러지는지 추적
        int rejectedOutOfBounds = 0;
        int rejectedOutOfRange = 0;
        int rejectedFootBlocked = 0;
        int rejectedBodyBlocked = 0;
        int rejectedNoGround = 0;
        int rejectedSamePos = 0;
        int rejectedNoPath = 0;

        List<WorkPositionCandidate> candidates = new List<WorkPositionCandidate>();

        int sx = Mathf.Max(1, buildingSize.x);
        int sy = Mathf.Max(1, buildingSize.y);
        bool multiCell = sx > 1 || sy > 1;

        // 작업 위치 후보 생성
        List<Vector2Int> candidatePositions = new List<Vector2Int>();
        if (multiCell)
        {
            // 다중 셀 건물(건설 등): footprint 둘레 — 바로 아래 행(우선) → 좌/우 열 → 위 행
            for (int i = 0; i < sx; i++) candidatePositions.Add(new Vector2Int(targetTilePos.x + i, targetTilePos.y - 1));
            for (int j = 0; j < sy; j++)
            {
                candidatePositions.Add(new Vector2Int(targetTilePos.x - 1, targetTilePos.y + j));
                candidatePositions.Add(new Vector2Int(targetTilePos.x + sx, targetTilePos.y + j));
            }
            for (int i = 0; i < sx; i++) candidatePositions.Add(new Vector2Int(targetTilePos.x + i, targetTilePos.y + sy));
            // 그 밖에 작업 범위(좌우 1칸, 아래 2칸·위 1칸)에 드는 칸 — 한 칸 낮은 옆 칸처럼 둘레가 아니어도
            // 일할 수 있는 자리. 작업 선택기는 이런 자리로 '닿는다'고 골라 주는데 여기서 빠지면 맡기·취소가 끝없이 되풀이됐다.
            for (int dy = -2; dy <= sy; dy++)
                for (int i = -1; i <= sx; i++)
                {
                    var p = new Vector2Int(targetTilePos.x + i, targetTilePos.y + dy);
                    bool inFootprint = i >= 0 && i < sx && dy >= 0 && dy < sy;
                    if (!inFootprint && !candidatePositions.Contains(p)) candidatePositions.Add(p);
                }
        }
        else
        {
            // 단일 셀(채광·벌목 등): 기존 방식 — 대상 주변 좌우 1칸 × 상하 범위
            int[] dyOrder = { 1, 2, 3, 0, -1, -2, -3 };
            int[] dxOrder = { 1, -1, 0 };
            foreach (int dy in dyOrder)
                foreach (int dx in dxOrder)
                    candidatePositions.Add(new Vector2Int(targetTilePos.x + dx, targetTilePos.y + dy));
        }

        foreach (var candidatePos in candidatePositions)
        {
            if (mining != null && !mining.IsSafeWorkPosition(candidatePos, pathfinder)) continue;
            if (candidatePos.x < 0 || candidatePos.x >= GameMap.MAP_WIDTH ||
                candidatePos.y < 0 || candidatePos.y >= GameMap.MAP_HEIGHT)
            { rejectedOutOfBounds++; continue; }

            if (!IsPositionInWorkRangeFrom(new Vector3Int(candidatePos.x, candidatePos.y, 0), targetTilePos, buildingSize))
            { rejectedOutOfRange++; continue; }

            // 발 위치가 건설 대상 footprint 안이면 막힘 판정을 예외 처리한다
            // (청사진은 아직 미완성이므로 직원이 그 위/아래/안에 겹쳐 서서 작업할 수 있어야 함).
            bool footInFootprint = multiCell &&
                candidatePos.x >= targetTilePos.x && candidatePos.x < targetTilePos.x + sx &&
                candidatePos.y >= targetTilePos.y && candidatePos.y < targetTilePos.y + sy;
            if (!footInFootprint)
            {
                int footTileId = gameMap.TileGrid[candidatePos.x, candidatePos.y];
                if (footTileId != 0 && !pathfinder.IsLadder(candidatePos)) { rejectedFootBlocked++; continue; }
                if (gameMap.DoesTileBlockMovement(candidatePos.x, candidatePos.y))
                { rejectedFootBlocked++; continue; }
            }

            // 몸통 위치(발+1)도 footprint 안이면 예외 — 건물 바로 아래에서 작업 시 몸통 겹침 허용.
            if (candidatePos.y + 1 < GameMap.MAP_HEIGHT)
            {
                int bodyX = candidatePos.x, bodyY = candidatePos.y + 1;
                bool bodyInFootprint = multiCell &&
                    bodyX >= targetTilePos.x && bodyX < targetTilePos.x + sx &&
                    bodyY >= targetTilePos.y && bodyY < targetTilePos.y + sy;
                if (!bodyInFootprint)
                {
                    int bodyTileId = gameMap.TileGrid[bodyX, bodyY];
                    if (bodyTileId != 0 && !pathfinder.IsLadder(candidatePos + Vector2Int.up))
                    { rejectedBodyBlocked++; continue; }
                    if (gameMap.DoesTileBlockMovement(bodyX, bodyY))
                    { rejectedBodyBlocked++; continue; }
                }
            }

            int groundY = candidatePos.y - 1;
            if (groundY < 0) { rejectedNoGround++; continue; }

            int groundTileId = gameMap.TileGrid[candidatePos.x, groundY];
            bool hasFloorTile = FloorTile.HasFloorTileAt(new Vector2Int(candidatePos.x, groundY));
            // IsFloorSupport는 완공된 바닥 건물만 true — 건설 예정지(blueprint)는 false.
            bool hasConstructedFloor = gameMap.IsFloorSupport(candidatePos.x, groundY);
            bool hasGround = groundTileId != 0 || hasFloorTile || hasConstructedFloor;

            if (!hasGround)
            {
                FloorTile ladder = FloorTile.GetFloorTileAt(new Vector2Int(candidatePos.x, groundY));
                FloorTile currentLadder = FloorTile.GetFloorTileAt(candidatePos);
                bool hasLadder = (ladder != null && ladder.AllowsVerticalMovement()) ||
                                 (currentLadder != null && currentLadder.AllowsVerticalMovement());
                if (!hasLadder) { rejectedNoGround++; continue; }
            }

            if (candidatePos == startPos) { rejectedSamePos++; continue; }

            // 경로 검증은 여기서 하지 않는다 — 정렬 후 상위 후보부터 확인한다(아래).
            float distance = Vector2Int.Distance(startPos, candidatePos);
            int heightDiff = Mathf.Abs(candidatePos.y - currentFootTile.y);

            bool willFallAfterMining = (candidatePos.x == targetTilePos.x) &&
                                       (candidatePos.y > targetTilePos.y) &&
                                       (candidatePos.y == targetTilePos.y + 1);
            int fallSafety = willFallAfterMining ? 1 : 0;
            int verticalPriority = (candidatePos.y > targetTilePos.y) ? 0 : 1;

            candidates.Add(new WorkPositionCandidate
            {
                position = candidatePos,
                distance = distance,
                heightDiff = heightDiff,
                fallSafety = fallSafety,
                verticalPriority = verticalPriority
            });
        }

        if (candidates.Count == 0)
        {
            Debug.LogWarning($"[Work] {employee?.DisplayName}: 작업 위치 후보 없음 (target={targetTilePos}, start={startPos}). " +
                             $"기각 사유: 범위밖={rejectedOutOfBounds}, 작업범위밖={rejectedOutOfRange}, " +
                             $"발막힘={rejectedFootBlocked}, 몸막힘={rejectedBodyBlocked}, " +
                             $"바닥없음={rejectedNoGround}, 동일위치={rejectedSamePos}");
            return Vector3.zero;
        }

        // 경로 없이 계산 가능한 기준으로 먼저 정렬한 뒤, 앞에서부터 경로를 확인하고
        // 첫 번째로 도달 가능한 후보를 채택한다.
        // (예전에는 모든 후보에 A*를 돌린 뒤 정렬했다 — 최대 21회 → 보통 1~2회)
        var sortedCandidates = candidates
            .OrderBy(c => c.fallSafety)
            .ThenBy(c => c.verticalPriority)
            .ThenBy(c => c.heightDiff)
            .ThenBy(c => c.distance)
            .ToList();

        var reachability = ReachabilityMap.Current;

        foreach (var candidate in sortedCandidates)
        {
            // O(1) 선판정으로 다른 섬에 있는 후보를 A* 없이 걸러낸다.
            if (reachability != null &&
                !reachability.IsReachable(startPos, candidate.position, PathOptions.Default))
            { rejectedNoPath++; continue; }

            // 실제 이동과 같은 정책으로 검증해야 한다 — 여기서 통과한 위치를
            // 이어서 movement.MoveTo가 거부하면 직원이 그 자리에서 멈춘다.
            List<Vector2Int> path = pathfinder.FindPath(startPos, candidate.position, PathOptions.Default,
                allowGoalFallback: false);
            if (path == null || path.Count == 0) { rejectedNoPath++; continue; }

            if (showDebugInfo)
                Debug.Log($"[Work] {employee?.DisplayName}: 작업 위치 선정 완료. " +
                          $"후보={candidates.Count}개, 경로탐색={rejectedNoPath + 1}회, " +
                          $"선택={candidate.position} (target={targetTilePos})");

            return new Vector3(candidate.position.x + 0.5f, candidate.position.y, 0);
        }

        Debug.LogWarning($"[Work] {employee?.DisplayName}: 작업 위치 후보는 있으나 전부 도달 불가 " +
                         $"(target={targetTilePos}, start={startPos}, 후보={candidates.Count}개)");
        return Vector3.zero;
    }

    #endregion

    #region 저장/복원

    /// <summary>
    /// 저장 데이터에 작업 정보를 기록합니다.
    /// </summary>
    public void PopulateSaveData(EmployeeSaveData data)
    {
        data.abilities = WorkAbilitiesSaveData.FromWorkAbilities(runtimeAbilities);
        data.assignedWorkOrderId = currentWorkOrder != null ? currentWorkOrder.orderId : -1;

        // 작업 우선순위
        data.workPriorities = new List<WorkPrioritySaveData>();
        if (workPriorities != null)
        {
            foreach (var wp in workPriorities)
            {
                data.workPriorities.Add(new WorkPrioritySaveData
                {
                    workType = (int)wp.workType,
                    priority = wp.priority,
                    enabled = wp.enabled
                });
            }
        }

        // 비자격 목록
        data.disqualifiedWorkTypes = new List<int>();
        foreach (var dq in disqualifications)
        {
            data.disqualifiedWorkTypes.Add((int)dq.workType);
        }

        // 소지 식량
        data.heldFoodItemId = _heldFood != null ? _heldFood.itemID : 0;
        data.heldFoodCount  = _heldFoodCount;
        data.heldDrugItemId = _heldDrug != null ? _heldDrug.itemID : 0;
        data.heldDrugCount  = _heldDrugCount;
        data.desiredFoodCount = desiredFoodCount;
        data.foodCarryPolicy = (int)foodCarryPolicy;
        data.desiredDrugCount = desiredDrugCount;
    }

    /// <summary>
    /// 저장 데이터에서 작업 정보를 복원합니다.
    /// </summary>
    public void RestoreFromSaveData(EmployeeSaveData data)
    {
        if (data.abilities != null)
        {
            runtimeAbilities = data.abilities.ToWorkAbilities();
        }

        if (data.workPriorities != null && data.workPriorities.Count > 0)
        {
            workPriorities = new List<WorkPriority>();
            foreach (var wp in data.workPriorities)
            {
                workPriorities.Add(new WorkPriority
                {
                    workType = (WorkType)wp.workType,
                    priority = wp.priority,
                    enabled = wp.enabled
                });
            }

            // 기본 목록에서 빠진 종류(철거 → 건설에 합쳐짐)는 버린다
            workPriorities.RemoveAll(w => System.Array.IndexOf(WorkTypeDefaults.BaseOrder, w.workType) < 0);

            // 저장 이후 새로 생긴 작업 종류(예: 요양)는 기본 순서상의 자리에 끼워 넣는다
            for (int i = 0; i < WorkTypeDefaults.BaseOrder.Length; i++)
            {
                WorkType type = WorkTypeDefaults.BaseOrder[i];
                if (workPriorities.Any(w => w.workType == type)) continue;
                workPriorities.Add(new WorkPriority { workType = type, priority = i, enabled = true });
            }

            // 백필로 값이 겹칠 수 있으므로 0..N-1로 다시 매긴다
            NormalizeOrder();
        }
        else
        {
            // 이전 저장 데이터 호환: workPriorities 없으면 기본값으로 초기화
            InitializeWorkPriorities();
        }

        // 비자격 복원
        disqualifications.Clear();
        if (data.disqualifiedWorkTypes != null)
        {
            foreach (var wt in data.disqualifiedWorkTypes)
            {
                if (!CanBeDisqualified((WorkType)wt)) continue;
                disqualifications.Add(new DisqualificationEntry
                {
                    workType = (WorkType)wt,
                    reason = "저장 데이터 복원"
                });
            }
        }

        // 소지 식량 복원
        _heldDrug = null;
        _heldDrugCount = 0;
        if (data.heldDrugItemId != 0 && data.heldDrugCount > 0)
        {
            var drug = GameDatabase.Instance?.GetItemData(data.heldDrugItemId);
            if (drug != null)
            {
                _heldDrug = drug;
                _heldDrugCount = data.heldDrugCount;
            }
        }
        desiredFoodCount = Mathf.Clamp(data.desiredFoodCount, 0, 5);
        foodCarryPolicy = (FoodCarryPolicy)data.foodCarryPolicy;
        desiredDrugCount = Mathf.Clamp(data.desiredDrugCount, 0, 5);

        _heldFood = null;
        _heldFoodCount = 0;
        if (data.heldFoodItemId != 0 && data.heldFoodCount > 0)
        {
            var food = GameDatabase.Instance?.GetItemData(data.heldFoodItemId);
            if (food != null)
            {
                _heldFood = food;
                _heldFoodCount = data.heldFoodCount;
            }
        }
    }

    #endregion
}

/// <summary>
/// 작업 비자격 항목.
/// </summary>
[System.Serializable]
public struct DisqualificationEntry
{
    /// <summary>비자격 작업 타입</summary>
    public WorkType workType;

    /// <summary>비자격 사유 (UI 표시용)</summary>
    public string reason;
}
