using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// 직원 스탯/욕구 관리 컴포넌트.
/// 4개 스탯(체력, 허기, 피로, 정신력)의 업데이트, 특성 보정, 위험 상태 체크를 담당합니다.
///
/// 욕구 흐름:
///   - 허기: 매 프레임 감소 (hungerDecayRate × 특성 보정)
///   - 피로: 작업 중 증가, 휴식 중 회복
///   - 재미: 오락으로만 회복, 그 외에는 항상 감소
///   - 기아(허기 0): 체력 감소 + 정신력 페널티 모디파이어
///   - 수면 부족(피로 30/10/0): 단계별 정신력 페널티 모디파이어
///   - 재미(기준점 대비): 연속형 정신력 보정 모디파이어
///   - 체력 0 → Dead, 정신력 0 → MentalBreak
///
/// <b>욕구는 정신력을 통해서만 정신 이상에 영향을 준다 (2026-09-06 개편).</b>
///   욕구 → 정신력 → 정신 이상 발생 확률. 욕구가 정신 이상 임계점을 직접 건드리는 경로는 없다 —
///   임계점을 움직이는 것은 특성·스킬의 abnormalResistMult뿐이다.
///   (구 GetFunErosionFactor/GetFatigueErosionFactor는 이 원칙에 따라 제거됨)
///
/// <b>정신력은 직접 가감하는 값이 아니다 (2026-07-29 개편).</b>
///   정신력 = clamp(기본값(EmployeeData.baseMental) + Σ활성 모디파이어, 0, 최대치)
///   변동은 영구적이지 않고 반드시 원상복구된다 —
///   상태형(굶주림·탈진)은 <b>상황을 해결하면</b>, 시간형(오락·감정 폭발)은 <b>효과가 끝나면</b> 사라진다.
///   외부에서는 ModifyMental(일시형) / SetConditionalMental(상태형)으로만 건드린다.
/// </summary>
public class EmployeeStatsController : MonoBehaviour
{
    #region 상수

    /// <summary>초기 배고픔/피로 값</summary>
    private const float INITIAL_NEEDS_VALUE = 100f;

    /// <summary>피로 < 20% 일 때 작업 속도 감소율</summary>
    private const float SEVERE_FATIGUE_SPEED = 0.5f;

    /// <summary>피로 < 50% 일 때 작업 속도 감소율</summary>
    private const float MODERATE_FATIGUE_SPEED = 0.75f;

    /// <summary>휴식 중 피로 회복 속도 (포인트/초)</summary>
    private const float REST_FATIGUE_RECOVERY = 0.35f;

    /// <summary>굶주림 시 체력 감소 속도 (포인트/초)</summary>
    private const float STARVATION_HEALTH_DECAY = 1f;
    // shortcut: 임시 수치 — 배고픔 0이 된 뒤 체력 피해가 시작되기까지 (0.5일)
    private const float STARVATION_GRACE = 500f;

    /// <summary>배고픔 0으로 지낸 시간 (먹으면 0)</summary>
    private float _starvingTime;

    private void PushStarvationWarning()
    {
        if (employee == null || GetComponent<DisguisedEmployee>() != null) return;
        NotificationManager.instance?.PushLetter(new Letter
        {
            title = $"굶주림 — {employee.DisplayName}",
            body = $"{Josa.I(employee.DisplayName)} 굶주리고 있습니다. 약 반나절 안에 먹지 못하면 체력이 줄기 시작합니다. (소집 중에는 먹지 않습니다)",
            type = LetterType.Threat,
            pauseUntilRead = true
        });
        TimeManager.instance?.ForcePause();
    }

    // ── 정신력 모디파이어 기본값 (MentalModifierConfig 미할당 시 사용) ──
    private const float DEFAULT_STARVATION_PENALTY  = -25f;
    private const float DEFAULT_EXHAUSTION_PENALTY  = -20f;
    private const float DEFAULT_SLEEP_THRESHOLD        = 30f;
    private const float DEFAULT_SLEEP_PENALTY          = -8f;
    private const float DEFAULT_SEVERE_SLEEP_THRESHOLD = 10f;
    private const float DEFAULT_SEVERE_SLEEP_PENALTY   = -15f;

    /// <summary>재미 정신력 보정을 다시 반영할 최소 변화 폭 (매 프레임 이벤트 방지)</summary>
    private const float FUN_MODIFIER_EPSILON = 0.05f;
    private const float DEFAULT_MODIFIER_DURATION   = 120f;

    /// <summary>EmployeeData.baseMental이 0 이하일 때 쓰는 기본 정신력</summary>
    private const float FALLBACK_BASE_MENTAL = 50f;

    #endregion

    #region 필드

    /// <summary>현재 스탯</summary>
    [SerializeField] private EmployeeStats currentStats;

    /// <summary>현재 욕구</summary>
    [SerializeField] private EmployeeNeeds currentNeeds;

    // ── 곱연산 배율 (특성·스킬의 같은 배율을 곱해서 누적, 1.0 = 변화 없음) ──
    /// <summary>최대 체력 배율</summary>
    private float cachedHealthMult = 1f;

    /// <summary>최대 정신력 배율</summary>
    private float cachedMentalMult = 1f;

    /// <summary>받는 물리 피해 배율</summary>
    private float cachedDamageTakenMult = 1f;

    /// <summary>받는 침식 피해 배율</summary>
    private float cachedErosionDamageMult = 1f;

    /// <summary>정신력 감소 속도 배율</summary>
    private float cachedMentalDecayMult = 1f;

    /// <summary>이상행동 발동 임계점 배율 (높을수록 저항)</summary>
    private float cachedAbnormalResistMult = 1f;

    /// <summary>이동 속도 배율</summary>
    private float cachedMoveSpeedMult = 1f;

    // ── 전투 배율 (전투 능력치의 기본값은 무기가 갖고, 이 배율이 조정한다) ──
    /// <summary>근접 데미지 배율</summary>
    private float cachedMeleeDamageMult = 1f;

    /// <summary>원거리 데미지 배율</summary>
    private float cachedRangedDamageMult = 1f;

    /// <summary>명중률 배율</summary>
    private float cachedAccuracyMult = 1f;

    /// <summary>공격 간격 배율 (낮을수록 빠름)</summary>
    private float cachedAttackIntervalMult = 1f;

    /// <summary>무기 사거리 가감 (flat, 타일)</summary>
    private float cachedAttackRangeBonus = 0f;

    // ── 특성 무드·정신 계열·수확 ──
    private float cachedSelfMood;
    private string cachedSelfMoodLabel;
    private float cachedMoodToOthers;
    private bool cachedIgnoreColleagueMood;
    private bool cachedViolent;
    private bool cachedChefDishes;
    private float cachedMeleeIntervalMult = 1f, cachedRangedIntervalMult = 1f;
    private float cachedMeleeAccuracyMult = 1f, cachedRangedAccuracyMult = 1f, cachedAimTimeMult = 1f;
    private bool cachedCannotEquipMelee, cachedCannotEquipRanged, cachedNonViolent;
    private float cachedBonusYieldChance;
    private float cachedMoodPerErosion, cachedErosionMoodMax, cachedMoodWhenNoErosion;
    private string cachedErosionMoodLabel;
    private float traitMoodTimer;
    private const float TRAIT_MOOD_INTERVAL = 1f;

    /// <summary>방어 관통력 가산 (flat, 0~1)</summary>
    private float cachedPenetrationBonus = 0f;

    // ── 가산·flat 보정 (1.0 또는 0에서 누적) ──
    /// <summary>특성 효과: 전체 작업 속도 보정 (가산, 1.0 기준)</summary>
    private float cachedWorkSpeedModifier = 1f;

    /// <summary>특성 효과: 배고픔 감소 속도 보정 (가산, 1.0 기준)</summary>
    private float cachedHungerRateModifier = 1f;

    /// <summary>특성 효과: 피로 증가 속도 보정 (가산, 1.0 기준)</summary>
    private float cachedFatigueRateModifier = 1f;

    /// <summary>특성/스킬 효과: 침식 오라 무시 수치 (flat)</summary>
    private float cachedErosionIgnoreBonus = 0f;

    /// <summary>특성/스킬 효과: 기술 상승 속도 보정 (가산, 1.0 기준)</summary>
    private float cachedSkillGainRateModifier = 1f;

    /// <summary>장비 스탯 보정 (슬롯별)</summary>
    private Dictionary<EquipmentSlot, EquipmentStatModifier> equipmentModifiers = new Dictionary<EquipmentSlot, EquipmentStatModifier>();

    /// <summary>이 직원의 기본 정신력 (모든 모디파이어가 없을 때 수렴하는 값)</summary>
    [SerializeField] private float baseMental = FALLBACK_BASE_MENTAL;

    /// <summary>활성 정신력 모디파이어 목록</summary>
    [SerializeField] private List<MentalModifier> mentalModifiers = new List<MentalModifier>();

    /// <summary>코디네이터 참조</summary>
    private Employee employee;

    /// <summary>스킬 상태 참조 (스킬 부여 특성 효과 읽기) — Employee.Awake가 뒤늦게 붙이므로 그때그때 읽는다</summary>
    private EmployeeSkillState skillState => employee != null ? employee.Skills : null;

    #endregion

    #region 이벤트

    public delegate void StatsChangedDelegate(EmployeeStats stats);
    public event StatsChangedDelegate OnStatsChanged;

    public delegate void NeedsChangedDelegate(EmployeeNeeds needs);
    public event NeedsChangedDelegate OnNeedsChanged;

    #endregion

    #region 프로퍼티

    /// <summary>현재 스탯</summary>
    public EmployeeStats Stats => currentStats;

    /// <summary>현재 욕구</summary>
    public EmployeeNeeds Needs => currentNeeds;

    /// <summary>캐시된 글로벌 작업 속도 보정</summary>
    public float CachedWorkSpeedModifier => cachedWorkSpeedModifier;

    /// <summary>캐시된 받는 물리 피해 배율 (0.8 = 20% 감소)</summary>
    public float CachedDamageTakenMult => cachedDamageTakenMult;

    /// <summary>
    /// 받는 침식 피해 배율 — 특성(캐시) × 연구 침식 저항. 모든 침식 경로(오라·자연·피격)에 적용된다.
    /// 연구는 캐시하지 않고 읽는다: 불러올 때 직원이 연구보다 먼저 복원되어 캐시하면 직전 게임의 연구가 걸린다.
    /// </summary>
    public float ErosionDamageMult
    {
        get
        {
            var researchTree = ResearchTreeManager.instance;
            float resist = researchTree != null ? researchTree.GetStatBonus(ResearchStatType.ErosionResistanceBonus) : 0f;
            // 0.9 상한으로 완전 무효화는 막는다
            return cachedErosionDamageMult * Mathf.Clamp(1f - resist, 0.1f, 1f);
        }
    }

    /// <summary>캐시된 정신력 감소 속도 배율</summary>
    public float CachedMentalDecayMult => cachedMentalDecayMult;

    /// <summary>캐시된 이상행동 발동 임계점 배율 (높을수록 저항)</summary>
    public float CachedAbnormalResistMult => cachedAbnormalResistMult;

    /// <summary>캐시된 침식 오라 무시 수치 (flat)</summary>
    public float CachedErosionIgnoreBonus => cachedErosionIgnoreBonus;

    /// <summary>캐시된 이동 속도 배율 (1.0 = 정상)</summary>
    public float CachedMoveSpeedMult => cachedMoveSpeedMult;

    /// <summary>캐시된 근접 데미지 배율</summary>
    public float CachedMeleeDamageMult => cachedMeleeDamageMult;

    /// <summary>캐시된 원거리 데미지 배율</summary>
    public float CachedRangedDamageMult => cachedRangedDamageMult;

    /// <summary>캐시된 명중률 배율</summary>
    public float CachedAccuracyMult => cachedAccuracyMult;

    /// <summary>캐시된 공격 간격 배율 (낮을수록 빠름)</summary>
    public float CachedAttackIntervalMult => cachedAttackIntervalMult;

    /// <summary>캐시된 무기 사거리 가감 (타일)</summary>
    public float CachedAttackRangeBonus => cachedAttackRangeBonus;

    /// <summary>다른 직원에게 거는 무드 합 (음침함 -1, 친절함 +1)</summary>
    public float CachedMoodToOthers => cachedMoodToOthers;

    /// <summary>다른 직원 때문에 생기는 무드를 받지 않음 (사이코패스)</summary>
    public bool IgnoresColleagueMood => cachedIgnoreColleagueMood;

    /// <summary>폭력적 — 정신 이상이 폭력 계열로만 나온다</summary>
    public bool IsViolent => cachedViolent;

    /// <summary>요리사 — 조리하면 요리사 요리가 나온다</summary>
    public bool MakesChefDishes => cachedChefDishes;

    /// <summary>근접/원거리 별도 공격 간격 배율 (공통 배율과 곱해서 씀)</summary>
    public float GetAttackIntervalMult(bool ranged) => cachedAttackIntervalMult * (ranged ? cachedRangedIntervalMult : cachedMeleeIntervalMult);

    /// <summary>근접/원거리 별도 명중률 배율 (공통 배율과 곱해서 씀)</summary>
    public float GetAccuracyMult(bool ranged) => cachedAccuracyMult * (ranged ? cachedRangedAccuracyMult : cachedMeleeAccuracyMult);

    /// <summary>사격 조준 시간 배율</summary>
    public float CachedAimTimeMult => cachedAimTimeMult;

    /// <summary>이 무기 종류를 착용할 수 없는지 (싸움꾼 원거리 / 총기광 근접)</summary>
    public bool CannotEquip(WeaponClass weaponClass)
        => weaponClass == WeaponClass.Ranged ? cachedCannotEquipRanged : cachedCannotEquipMelee;

    /// <summary>전투 결격 (비폭력주의) — 피해를 주는 행동을 하지 않는다</summary>
    public bool IsNonViolent => cachedNonViolent;

    /// <summary>특성의 채광·채집 추가 드롭 확률 (장비 분은 따로)</summary>
    public float CachedBonusYieldChance => cachedBonusYieldChance;

    /// <summary>캐시된 방어 관통력 가산 (0~1)</summary>
    public float CachedPenetrationBonus => cachedPenetrationBonus;

    /// <summary>캐시된 기술 상승 속도 보정 (1.0 = 정상)</summary>
    public float CachedSkillGainRateModifier => cachedSkillGainRateModifier;

    /// <summary>이 직원의 기본 정신력 (모디파이어가 전부 사라지면 여기로 돌아온다)</summary>
    /// <summary>
    /// 기본 정신력 = 기대감(단련장 레벨)에 따른 값 × 특성 정신 배율.
    /// 성장한 직원일수록 기대가 높아 같은 환경에서 정신력이 낮다 — 고급 직원은 좋은 생활 환경이 필요하다.
    /// (저장된 baseMental은 세이브 호환용으로만 남김)
    /// </summary>
    public float BaseMental => ExpectationBaseMental(Expectation) * cachedMentalMult;

    /// <summary>지금 기대감 (단련장 레벨로)</summary>
    public MentalExpectation Expectation => ExpectationFor(employee != null ? employee.Level : 1);

    // shortcut: 임시 수치 — 기대감 구간·기본 정신력 (사용자 확정 대기, 여기만 바꾸면 됨). 정신 이상 임계 40은 그대로
    public static MentalExpectation ExpectationFor(int level) => level >= 7 ? MentalExpectation.High : level >= 4 ? MentalExpectation.Mid : MentalExpectation.Low;
    public static float ExpectationBaseMental(MentalExpectation e) => e == MentalExpectation.High ? 30f : e == MentalExpectation.Mid ? 40f : 55f;
    public static string ExpectationLabel(MentalExpectation e) => e == MentalExpectation.High ? "높음" : e == MentalExpectation.Mid ? "중간" : "낮음";

    /// <summary>활성 정신력 모디파이어 목록 (UI 표시용, 읽기 전용)</summary>
    public IReadOnlyList<MentalModifier> MentalModifiers => mentalModifiers;

    /// <summary>정신력 모디파이어 기준값 (미할당이면 null → 코드 기본값)</summary>
    private static MentalModifierConfig MentalCfg
        => EmployeeManager.instance != null ? EmployeeManager.instance.MentalModifierConfig : null;

    #endregion

    #region 초기화

    void Awake()
    {
        employee = GetComponent<Employee>();
    }

    /// <summary>
    /// 템플릿 데이터로 스탯/욕구를 초기화합니다.
    /// </summary>
    /// <param name="data">직원 템플릿 데이터</param>
    public void Initialize(EmployeeData data)
    {
        CalculateTraitModifiers(data);

        // 기본 정신력 — 모디파이어가 전부 없을 때 수렴하는 값. 최대 정신력은 상한 역할.
        baseMental = data.baseMental > 0f
            ? data.baseMental * cachedMentalMult
            : FALLBACK_BASE_MENTAL * cachedMentalMult;
        mentalModifiers.Clear();

        currentStats = new EmployeeStats
        {
            health = Mathf.RoundToInt(data.maxHealth * cachedHealthMult),
            maxHealth = Mathf.RoundToInt(data.maxHealth * cachedHealthMult),
            maxMental = Mathf.RoundToInt(data.maxMental * cachedMentalMult)
        };

        currentNeeds = new EmployeeNeeds
        {
            hunger = INITIAL_NEEDS_VALUE,
            fatigue = INITIAL_NEEDS_VALUE,
            fun = INITIAL_NEEDS_VALUE
        };

        RecalculateMental();
    }

    #endregion

    #region 업데이트

    void Update()
    {
        if (employee == null || employee.State == EmployeeState.Dead || ResolveDepletedHealth()) return;

        UpdateNeeds(Time.deltaTime);
        // 정신력 0이어도 여기서 상태만 '정신 이상'으로 바꾸지 않는다 — 진행 중인 이상 없이 AI가 멈춰
        // 먹지도 자지도 못해 정신력이 회복되지 않고 굶어 쓰러졌다. 정신력 0은 EmployeeMental이 바로 이상을 일으킨다.
    }

    /// <summary>
    /// 매 프레임 욕구(배고픔, 피로)를 갱신하고 파생 효과를 적용합니다.
    /// </summary>
    /// <summary>잘 때 피로 회복 배율 — EmployeeAI가 침대/바닥에 맞춰 바꿈 (평소 1)</summary>
    public float RestRecoveryMultiplier { get; set; } = 1f;

    /// <summary>자는 중인지 (EmployeeAI가 설정) — 피로는 자는 동안만 회복, 깨어 있으면 줄어듦</summary>
    public bool IsSleeping { get; set; }

    private void UpdateNeeds(float deltaTime)
    {
        EmployeeData data = employee.Data;
        if (data == null) return;

        // 디버그: 욕구 감소 정지 — 감소분만 막고 수면·오락 회복은 그대로 둔다
        bool needsFrozen = DebugManager.IsBlocked(DebugFlag.NeedsDecay);

        // 허기 감소
        if (!needsFrozen && !DebugManager.IsBlocked(DebugFlag.Hunger))
        {
            float hungerDecay = data.hungerDecayRate * cachedHungerRateModifier;
            currentNeeds.hunger -= hungerDecay * deltaTime;
            currentNeeds.hunger = Mathf.Clamp(currentNeeds.hunger, 0f, 100f);
        }

        // 피로: 깨어 있는 동안 줄고, 자는 동안만 회복 (오락·세척·요양의 '쉬는 상태'는 잠이 아님)
        if (!IsSleeping && !needsFrozen)
        {
            float fatigueIncrease = data.fatigueIncreaseRate * cachedFatigueRateModifier;
            currentNeeds.fatigue -= fatigueIncrease * deltaTime;
            currentNeeds.fatigue = Mathf.Clamp(currentNeeds.fatigue, 0f, 100f);
        }
        else if (IsSleeping)
        {
            currentNeeds.fatigue += REST_FATIGUE_RECOVERY * RestRecoveryMultiplier * deltaTime;
            currentNeeds.fatigue = Mathf.Clamp(currentNeeds.fatigue, 0f, 100f);
        }

        // 재미: 오락으로만 차오르고, 그 외에는 항상 일정하게 감소한다.
        // (기준점 50은 수렴 지점이 아니라 정신력 보정이 0이 되는 지점일 뿐이다)
        FunConfig funCfg = EmployeeManager.instance?.FunConfig;
        if (funCfg != null && !needsFrozen)
        {
            currentNeeds.fun -= funCfg.decayPerSecond * deltaTime;
            currentNeeds.fun = Mathf.Clamp(currentNeeds.fun, 0f, 100f);
        }

        // ── 욕구 3종은 모두 여기서 정신력 상태형 모디파이어로 환산된다 ──
        // 정신 이상 판정(임계점)을 욕구가 직접 건드리는 경로는 없다. 욕구 → 정신력 → 발생 확률.

        // 기아: 배고픔 0이 되면 경고(정지) → STARVATION_GRACE 동안은 피해 없음 → 그 뒤 체력 지속 감소.
        // 정신력은 상태형 모디파이어 — 먹이면 즉시 원상복구된다
        if (currentNeeds.hunger <= 0f)
        {
            // 정지 중에는 시간이 쌓이지 않으므로 재개된 첫 프레임에만 경고한다.
            if (deltaTime > 0f && _starvingTime <= 0f) PushStarvationWarning();
            _starvingTime += deltaTime;
            if (_starvingTime > STARVATION_GRACE && ApplyHealthChange(-STARVATION_HEALTH_DECAY * deltaTime))
                return;
        }
        else _starvingTime = 0f;
        UpdateNeedPenalty(MentalReason.STARVATION, "굶주림",
            StarvationPenalty, currentNeeds.hunger <= 0f);

        UpdateSleepPenalty();
        UpdateFunModifier();
        UpdateTraitMoods(deltaTime);

        // 시간형 모디파이어 소멸 처리
        TickMentalModifiers(deltaTime);

        // 클램프 (정신력은 RecalculateMental이 담당)
        currentStats.health = Mathf.Clamp(currentStats.health, 0f, currentStats.maxHealth);
        RecalculateMental();

        OnNeedsChanged?.Invoke(currentNeeds);
        OnStatsChanged?.Invoke(currentStats);
    }

    /// <summary>
    /// 욕구 바닥 상태에 따른 상태형 정신력 페널티를 갱신합니다.
    /// 페널티 크기에는 특성의 정신력 감소 배율(mentalDecayMult)이 곱해집니다.
    /// </summary>
    private void UpdateNeedPenalty(string key, string displayName, float basePenalty, bool active)
    {
        SetConditionalMental(key, displayName, basePenalty * cachedMentalDecayMult, active);
    }

    /// <summary>
    /// 피로에 따른 정신력 페널티를 갱신합니다 (수면 부족 사다리, 상태형).
    ///
    /// 탈진(피로 0) 하나만 두면 수면 관리 실패가 너무 늦게 드러나기 때문에
    /// 그 앞에 두 칸을 더 뒀다. 세 칸 모두 <b>같은 키(EXHAUSTION)</b>를 쓰므로
    /// 단계가 바뀌어도 항목이 늘어나지 않고 값과 표시명만 갱신된다 — 중복 계산이 없다.
    ///   피로 &lt; 30 → 수면 부족 / &lt; 10 → 심한 수면 부족 / ≤ 0 → 탈진
    /// </summary>
    private void UpdateSleepPenalty()
    {
        float fatigue = currentNeeds.fatigue;

        float penalty;
        string label;

        if (fatigue <= 0f)                        { penalty = ExhaustionPenalty;    label = "탈진"; }
        else if (fatigue < SevereSleepThreshold)   { penalty = SevereSleepPenalty;   label = "심한 수면 부족"; }
        else if (fatigue < SleepDeprivedThreshold) { penalty = SleepDeprivedPenalty; label = "수면 부족"; }
        else                                       { penalty = 0f;                   label = null; }

        UpdateNeedPenalty(MentalReason.EXHAUSTION, label, penalty, label != null);
    }

    /// <summary>
    /// 재미에 따른 정신력 보정을 갱신합니다 (연속형, 상태형).
    ///
    /// <b>재미가 정신 이상에 관여하는 유일한 경로다.</b> 기준점(baseline)에서 멀어진 만큼
    /// 선형으로 정신력이 오르내리고, 그 정신력이 정신 이상 발생 확률을 정한다.
    /// 재미가 기준점으로 돌아오면 보정도 사라진다(값 0 → 항목 제거).
    ///
    /// 페널티(음수)에만 특성의 정신력 감소 배율(mentalDecayMult)이 곱해진다 —
    /// "정신력이 잘 깎이는 특성"이 보너스까지 키우면 방향이 뒤집히기 때문이다.
    /// </summary>
    private void UpdateFunModifier()
    {
        FunConfig cfg = EmployeeManager.instance?.FunConfig;
        if (cfg == null)
        {
            SetConditionalMental(MentalReason.FUN, null, 0f, false);
            return;
        }

        float offset = (currentNeeds.fun - cfg.baseline) * cfg.mentalPerFunPoint;
        offset = Mathf.Clamp(offset, cfg.minMentalOffset, cfg.maxMentalOffset);

        if (offset < 0f) offset *= cachedMentalDecayMult;

        bool active = !Mathf.Approximately(offset, 0f);
        string label = offset < 0f ? "무료함" : "즐거운 나날";

        // 재미는 매 프레임 조금씩 변한다. 그 미세한 변화까지 그대로 반영하면
        // 직원 수만큼 OnStatsChanged가 매 프레임 터지므로, 눈에 띄는 폭으로 움직였을 때만 갱신한다.
        // (합산 자체는 UpdateNeeds 끝의 RecalculateMental이 매 프레임 다시 하므로 정신력은 어긋나지 않는다)
        var existing = FindModifier(MentalReason.FUN);
        if (active && existing != null &&
            Mathf.Abs(existing.value - offset) < FUN_MODIFIER_EPSILON)
        {
            existing.displayName = label;
            return;
        }

        SetConditionalMental(MentalReason.FUN, label, offset, active);
    }

    /// <summary>
    /// 체력이 소진된 순간 처리해 같은 프레임의 요양과 회복이 사망을 되돌리지 못하게 합니다.
    /// </summary>
    private bool ResolveDepletedHealth()
    {
        if (currentStats.health > 0f) return false;
        if (employee.State == EmployeeState.Dead || employee.State == EmployeeState.Downed) return true;

        // 위장체 복제체는 죽거나 정신 붕괴하지 않고 정체를 드러낸다
        if (TryGetComponent<DisguisedEmployee>(out var disguise))
        {
            disguise.Reveal();
            return true;
        }

        // 체력 0은 사망이 아니라 쓰러짐 (사용자 결정) — 사망은 쓰러진 뒤 방치·추가 피해의 확률 판정에서 (EmployeeDowned)
        if (!TryGetComponent<EmployeeDowned>(out var downed)) downed = gameObject.AddComponent<EmployeeDowned>();
        downed.Down();
        OnStatsChanged?.Invoke(currentStats);
        return true;
    }

    private bool ApplyHealthChange(float amount)
    {
        currentStats.health = Mathf.Clamp(currentStats.health + amount, 0f, currentStats.maxHealth);
        return ResolveDepletedHealth();
    }

    #endregion

    #region 특성 효과

    /// <summary>
    /// 모든 특성의 효과를 계산하여 캐시합니다.
    /// EmployeeData 특성 + 해제된 스킬 부여 특성 모두 포함합니다.
    /// </summary>
    public void CalculateTraitModifiers(EmployeeData data)
    {
        // 배율 (곱연산 기준값 1.0)
        cachedHealthMult           = 1f;
        cachedMentalMult           = 1f;
        cachedDamageTakenMult      = 1f;
        cachedErosionDamageMult    = 1f;
        cachedMentalDecayMult      = 1f;
        cachedAbnormalResistMult   = 1f;
        cachedMoveSpeedMult        = 1f;
        cachedMeleeDamageMult      = 1f;
        cachedRangedDamageMult     = 1f;
        cachedAccuracyMult         = 1f;
        cachedAttackIntervalMult   = 1f;
        cachedAttackRangeBonus     = 0f;
        cachedPenetrationBonus     = 0f;
        cachedSelfMood             = 0f;
        cachedSelfMoodLabel        = null;
        cachedMoodToOthers         = 0f;
        cachedIgnoreColleagueMood  = false;
        cachedViolent              = false;
        cachedChefDishes           = false;
        cachedMeleeIntervalMult = cachedRangedIntervalMult = 1f;
        cachedMeleeAccuracyMult = cachedRangedAccuracyMult = cachedAimTimeMult = 1f;
        cachedCannotEquipMelee = cachedCannotEquipRanged = cachedNonViolent = false;
        cachedBonusYieldChance     = 0f;
        cachedMoodPerErosion = cachedErosionMoodMax = cachedMoodWhenNoErosion = 0f;
        cachedErosionMoodLabel     = null;
        // 가산·flat (1.0 또는 0 기준)
        cachedWorkSpeedModifier        = 1f;
        cachedHungerRateModifier       = 1f;
        cachedFatigueRateModifier      = 1f;
        cachedErosionIgnoreBonus       = 0f;
        cachedSkillGainRateModifier    = 1f;

        // EmployeeData 내장 특성
        if (data?.traits != null)
        {
            foreach (var trait in data.traits)
            {
                if (trait == null) continue;
                ApplyTraitEffects(trait.effects);
                if (trait.effects != null && !Mathf.Approximately(trait.effects.selfMood, 0f))
                    cachedSelfMoodLabel = cachedSelfMoodLabel == null ? trait.traitName : cachedSelfMoodLabel + "·" + trait.traitName;
            }
        }

        // 해제된 스킬 부여 특성
        if (skillState != null)
        {
            ApplyTraitEffects(skillState.GetActiveTraitEffects());
        }
    }

    /// <summary>
    /// 스킬 해제 등으로 특성 효과가 변경됐을 때 재계산합니다.
    /// EmployeeSkillState.Unlock()에서 호출됩니다.
    /// </summary>
    public void RecalculateModifiers()
    {
        CalculateTraitModifiers(employee?.Data);
    }

    private void ApplyTraitEffects(TraitEffects fx)
    {
        // 배율: 곱연산 누적
        cachedHealthMult         *= fx.healthMult;
        cachedMentalMult         *= fx.mentalMult;
        cachedDamageTakenMult    *= fx.damageTakenMult;
        cachedErosionDamageMult  *= fx.erosionDamageMult;
        cachedMentalDecayMult    *= fx.mentalDecayMult;
        cachedAbnormalResistMult *= fx.abnormalResistMult;
        cachedMoveSpeedMult      *= fx.moveSpeedMult;
        cachedMeleeDamageMult    *= fx.meleeDamageMult;
        cachedRangedDamageMult   *= fx.rangedDamageMult;
        cachedAccuracyMult       *= fx.accuracyMult;
        cachedAttackIntervalMult *= fx.attackIntervalMult;

        // 가산·flat: 기존 방식 유지
        cachedAttackRangeBonus   += fx.attackRangeBonus;
        cachedPenetrationBonus   += fx.penetrationBonus;
        cachedWorkSpeedModifier     += fx.globalWorkSpeedModifier / 100f;
        cachedHungerRateModifier    += fx.hungerRateModifier / 100f;
        cachedFatigueRateModifier   += fx.fatigueRateModifier / 100f;
        cachedErosionIgnoreBonus    += fx.erosionIgnoreBonus;
        cachedSkillGainRateModifier += fx.skillGainRateModifier / 100f;

        cachedSelfMood             += fx.selfMood;
        cachedMoodToOthers         += fx.moodToOthers;
        cachedIgnoreColleagueMood  |= fx.ignoreColleagueMood;
        cachedViolent              |= fx.violent;
        cachedChefDishes           |= fx.chefDishes;
        cachedMeleeIntervalMult    *= fx.meleeAttackIntervalMult;
        cachedRangedIntervalMult   *= fx.rangedAttackIntervalMult;
        cachedMeleeAccuracyMult    *= fx.meleeAccuracyMult;
        cachedRangedAccuracyMult   *= fx.rangedAccuracyMult;
        cachedAimTimeMult          *= fx.aimTimeMult;
        cachedCannotEquipMelee     |= fx.cannotEquipMelee;
        cachedCannotEquipRanged    |= fx.cannotEquipRanged;
        cachedNonViolent           |= fx.nonViolent;
        cachedBonusYieldChance     += fx.bonusYieldChance;
        if (fx.moodPerErosion > 0f)
        {
            cachedMoodPerErosion    = fx.moodPerErosion;
            cachedErosionMoodMax    = fx.erosionMoodMax;
            cachedMoodWhenNoErosion = fx.moodWhenNoErosion;
            cachedErosionMoodLabel  = fx.erosionMoodLabel;
        }
    }

    /// <summary>
    /// 특성이 거는 상태형 무드 3종 — 타고난 기질(본인), 동료의 기질(음침함·친절함), 침식 선호.
    /// 동료 기질은 다른 직원을 다 훑어야 해서 1초 간격으로만 갱신한다.
    /// </summary>
    private void UpdateTraitMoods(float deltaTime)
    {
        traitMoodTimer -= deltaTime;
        if (traitMoodTimer > 0f) return;
        traitMoodTimer = TRAIT_MOOD_INTERVAL;
        UpdateRoomMoods();

        SetConditionalMental(MentalReason.TRAIT, cachedSelfMoodLabel ?? "타고난 기질", cachedSelfMood,
            !Mathf.Approximately(cachedSelfMood, 0f));

        float aura = 0f;
        var all = EmployeeManager.instance != null ? EmployeeManager.instance.AllEmployees : null;
        if (all != null)
            foreach (var other in all)
                if (other != null && other != employee && other.StatsController != null)
                    aura += other.StatsController.CachedMoodToOthers;
        SetConditionalMental(MentalReason.COLLEAGUE_TRAIT, aura < 0f ? "동료의 음침함" : "동료의 친절함", aura,
            !Mathf.Approximately(aura, 0f));

        if (cachedMoodPerErosion > 0f)
        {
            float erosion = ErosionLevel;
            bool clean = erosion < 0.5f;
            float mood = clean ? cachedMoodWhenNoErosion : Mathf.Min(cachedErosionMoodMax, erosion * cachedMoodPerErosion);
            SetConditionalMental(MentalReason.EROSION_LOVE, clean ? "침식이 그립다" : cachedErosionMoodLabel, mood,
                !Mathf.Approximately(mood, 0f));
        }
        else SetConditionalMental(MentalReason.EROSION_LOVE, null, 0f, false);
    }

    /// <summary>방 환경이 거는 상태형 무드 2종 — 지금 있는 방, 개인 침실</summary>
    private void UpdateRoomMoods()
    {
        var rooms = RoomManager.instance;
        if (rooms == null || employee == null) return;

        // 문 칸은 방이 아니다 — 지나는 동안은 직전 방의 무드를 그대로 둔다
        var foot = employee.GetFootTile();
        if (rooms.IsAirCell(foot.x, foot.y))
        {
            var room = rooms.GetProfile(rooms.GetRoomId(foot.x, foot.y));
            int mood = room?.Mood ?? 0;
            SetConditionalMental(MentalReason.ROOM, "방 환경" + room?.MoodCause, mood, mood != 0);
        }

        var bed = SleepingBed.FindOwnedBy(employee);
        var bedroom = bed != null ? rooms.GetProfile(BuildingAddonUtil.GetRoomId(bed.GetComponent<Building>())) : null;
        int bedMood = bedroom != null && bedroom.PersonalOwner == employee ? bedroom.Mood : 0;
        SetConditionalMental(MentalReason.BEDROOM, "내 침실" + bedroom?.MoodCause, bedMood, bedMood != 0);
    }

    /// <summary>
    /// 특성에 의한 데미지 보정 계수를 반환합니다 (가산 %, 근접·원거리 공통).
    /// 무기 데미지에 곱해집니다 — 직원 자체가 공격력을 갖지는 않습니다.
    /// </summary>
    public float GetTraitDamageModifier()
    {
        float modifier = 0f;
        EmployeeData data = employee?.Data;
        if (data?.traits == null) return modifier;

        foreach (var trait in data.traits)
        {
            if (trait != null)
            {
                modifier += trait.effects.attackModifier / 100f;
            }
        }
        return modifier;
    }

    #endregion

    #region 공개 API

    /// <summary>
    /// 식사하여 허기를 회복합니다.
    /// </summary>
    public void Eat(float nutritionValue)
    {
        currentNeeds.hunger += nutritionValue;
        currentNeeds.hunger = Mathf.Clamp(currentNeeds.hunger, 0f, 100f);
        OnNeedsChanged?.Invoke(currentNeeds);
    }

    /// <summary>쓰러짐에서 깨어날 때 — 체력을 바로 정한다 (EmployeeDowned.Revive)</summary>
    public void SetHealthDirect(float value)
    {
        currentStats.health = Mathf.Clamp(value, 0f, currentStats.maxHealth);
        OnStatsChanged?.Invoke(currentStats);
    }

    /// <summary>상태 변화를 UI에 알린다 (사망 처리 등 외부에서)</summary>
    public void NotifyStatsChanged() => OnStatsChanged?.Invoke(currentStats);

    /// <summary>체력 수정</summary>
    public void ModifyHealth(float amount)
    {
        if (employee == null || employee.State == EmployeeState.Dead || ResolveDepletedHealth()) return;
        if (!ApplyHealthChange(amount))
            OnStatsChanged?.Invoke(currentStats);
    }

    /// <summary>
    /// 정신력을 일시적으로 변동시킵니다 (시간형 모디파이어).
    /// 같은 reasonKey로 반복 호출하면 값이 누산되고 지속 시간이 갱신됩니다 —
    /// 오락 시설처럼 매 프레임 조금씩 올리는 경우를 자연스럽게 처리하기 위함입니다.
    /// 지속 시간이 지나면 <b>원래 정신력으로 돌아옵니다.</b>
    /// </summary>
    /// <param name="amount">가감량 (양수 = 기분 좋아짐)</param>
    /// <param name="reasonKey">중복 방지 키 (MentalReason 상수 권장)</param>
    /// <param name="displayName">UI 표시용 이름</param>
    /// <param name="duration">지속 시간(초). 0 이하면 Config의 키별 기본값 사용</param>
    public void ModifyMental(float amount, string reasonKey = MentalReason.GENERIC,
                             string displayName = "일시적인 기분", float duration = 0f)
    {
        if (Mathf.Approximately(amount, 0f)) return;
        if (cachedIgnoreColleagueMood && MentalReason.IsFromColleague(reasonKey)) return;

        var cfg = MentalCfg;
        float dur = duration > 0f
            ? duration
            : (cfg != null ? cfg.GetDuration(reasonKey) : DEFAULT_MODIFIER_DURATION);

        var existing = FindModifier(reasonKey);
        if (existing != null)
        {
            existing.value += amount;
            existing.remainingTime = dur;
            existing.displayName = displayName;
        }
        else
        {
            mentalModifiers.Add(new MentalModifier
            {
                reasonKey = reasonKey,
                displayName = displayName,
                value = amount,
                remainingTime = dur
            });
        }

        RecalculateMental();
        OnStatsChanged?.Invoke(currentStats);
    }

    /// <summary>
    /// 시간형 모디파이어를 <b>쌓지 않고</b> 붙입니다 — 같은 원인이 되풀이돼도 값은 그대로이고 지속 시간만 다시 채워집니다.
    /// (ModifyMental은 같은 키로 부르면 값이 더해집니다. 물에 닿아 있는 내내 불리는 '축축함' 같은 것은 이쪽을 씁니다.)
    /// </summary>
    public void RefreshTimedMental(string reasonKey, string displayName, float value, float duration)
    {
        if (cachedIgnoreColleagueMood && MentalReason.IsFromColleague(reasonKey)) return;
        var existing = FindModifier(reasonKey);
        if (existing != null)
        {
            existing.remainingTime = duration;
            if (Mathf.Approximately(existing.value, value)) return; // 값이 같으면 시간만 갱신
            existing.value = value;
            existing.displayName = displayName;
        }
        else
        {
            mentalModifiers.Add(new MentalModifier
            {
                reasonKey = reasonKey,
                displayName = displayName,
                value = value,
                remainingTime = duration
            });
        }

        RecalculateMental();
        OnStatsChanged?.Invoke(currentStats);
    }

    /// <summary>
    /// 조건이 참인 동안만 유지되는 상태형 정신력 모디파이어를 설정합니다.
    /// active가 false가 되면 즉시 제거되어 <b>정신력이 원상복구</b>됩니다.
    /// 굶주림·탈진처럼 "상황을 해결하면 회복되는" 페널티에 사용합니다.
    /// </summary>
    public void SetConditionalMental(string reasonKey, string displayName, float value, bool active)
    {
        if (cachedIgnoreColleagueMood && MentalReason.IsFromColleague(reasonKey)) active = false;
        var existing = FindModifier(reasonKey);

        if (!active)
        {
            if (existing != null)
            {
                mentalModifiers.Remove(existing);
                RecalculateMental();
                OnStatsChanged?.Invoke(currentStats);
            }
            return;
        }

        if (existing == null)
        {
            mentalModifiers.Add(new MentalModifier
            {
                reasonKey = reasonKey,
                displayName = displayName,
                value = value,
                remainingTime = -1f      // 음수 = 상태형
            });
        }
        else if (!Mathf.Approximately(existing.value, value) || (displayName != null && existing.displayName != displayName))
        {
            existing.value = value;
            existing.remainingTime = -1f;
            if (displayName != null) existing.displayName = displayName;
        }
        else
        {
            return; // 변화 없음
        }

        RecalculateMental();
        OnStatsChanged?.Invoke(currentStats);
    }

    /// <summary>특정 정신력 모디파이어를 즉시 제거합니다.</summary>
    public void RemoveMentalModifier(string reasonKey)
    {
        var existing = FindModifier(reasonKey);
        if (existing == null) return;

        mentalModifiers.Remove(existing);
        RecalculateMental();
        OnStatsChanged?.Invoke(currentStats);
    }

    /// <summary>
    /// 현재 정신력을 재계산합니다: clamp(기본값 + Σ모디파이어, 0, 최대치).
    /// </summary>
    private void RecalculateMental()
    {
        float sum = 0f;
        for (int i = 0; i < mentalModifiers.Count; i++)
            sum += mentalModifiers[i].value;

        currentStats.mental = Mathf.Clamp(BaseMental + sum, 0f, currentStats.maxMental);
    }

    /// <summary>시간형 모디파이어의 남은 시간을 줄이고 만료된 것을 제거합니다.</summary>
    private void TickMentalModifiers(float deltaTime)
    {
        bool changed = false;

        for (int i = mentalModifiers.Count - 1; i >= 0; i--)
        {
            var m = mentalModifiers[i];
            if (m.IsConditional) continue;   // 상태형은 시간으로 사라지지 않는다

            m.remainingTime -= deltaTime;
            if (m.remainingTime <= 0f)
            {
                mentalModifiers.RemoveAt(i);
                changed = true;
            }
        }

        if (changed) RecalculateMental();
    }

    /// <summary>
    /// 시간형 모디파이어 하나의 시간만 흘립니다. 쓰러져 있는 동안은 Update가 통째로 멈춰 모든 기분 효과가
    /// 그대로 남는데, '진정'처럼 쓰러진 순간부터 시간을 재야 하는 효과는 이걸로 따로 줄인다.
    /// </summary>
    public void TickTimedModifier(string reasonKey, float deltaTime)
    {
        var m = FindModifier(reasonKey);
        if (m == null || m.IsConditional) return;
        m.remainingTime -= deltaTime;
        if (m.remainingTime > 0f) return;
        RemoveMentalModifier(reasonKey);
    }

    private MentalModifier FindModifier(string reasonKey)
    {
        for (int i = 0; i < mentalModifiers.Count; i++)
            if (mentalModifiers[i].reasonKey == reasonKey) return mentalModifiers[i];
        return null;
    }

    private static float StarvationPenalty
    {
        get
        {
            var cfg = MentalCfg;
            return cfg != null ? cfg.starvationPenalty : DEFAULT_STARVATION_PENALTY;
        }
    }

    private static float ExhaustionPenalty
    {
        get
        {
            var cfg = MentalCfg;
            return cfg != null ? cfg.exhaustionPenalty : DEFAULT_EXHAUSTION_PENALTY;
        }
    }

    internal static float SleepDeprivedThreshold
    {
        get
        {
            var cfg = MentalCfg;
            return cfg != null ? cfg.sleepDeprivedThreshold : DEFAULT_SLEEP_THRESHOLD;
        }
    }

    private static float SleepDeprivedPenalty
    {
        get
        {
            var cfg = MentalCfg;
            return cfg != null ? cfg.sleepDeprivedPenalty : DEFAULT_SLEEP_PENALTY;
        }
    }

    private static float SevereSleepThreshold
    {
        get
        {
            var cfg = MentalCfg;
            return cfg != null ? cfg.severeSleepDeprivedThreshold : DEFAULT_SEVERE_SLEEP_THRESHOLD;
        }
    }

    private static float SevereSleepPenalty
    {
        get
        {
            var cfg = MentalCfg;
            return cfg != null ? cfg.severeSleepDeprivedPenalty : DEFAULT_SEVERE_SLEEP_PENALTY;
        }
    }

    /// <summary>배고픔 수정</summary>
    public void ModifyHunger(float amount)
    {
        currentNeeds.hunger += amount;
        currentNeeds.hunger = Mathf.Clamp(currentNeeds.hunger, 0f, 100f);
        OnNeedsChanged?.Invoke(currentNeeds);
    }

    /// <summary>피로도 수정</summary>
    public void ModifyFatigue(float amount)
    {
        currentNeeds.fatigue += amount;
        currentNeeds.fatigue = Mathf.Clamp(currentNeeds.fatigue, 0f, 100f);
        OnNeedsChanged?.Invoke(currentNeeds);
    }

    /// <summary>재미 수정 (오락 시설 이용·약물 복용·이벤트 등)</summary>
    public void ModifyFun(float amount)
    {
        currentNeeds.fun += amount;
        currentNeeds.fun = Mathf.Clamp(currentNeeds.fun, 0f, 100f);
        OnNeedsChanged?.Invoke(currentNeeds);
    }

    /// <summary>침식 수치를 설정합니다. 0 = 회복, 양수 = 제노프스 등에 의한 침식 적용.</summary>
    public void SetErosion(float level)
    {
        currentStats.erosionLevel = Mathf.Max(0f, level);
        OnStatsChanged?.Invoke(currentStats);
    }

    /// <summary>현재 침식 수치</summary>
    public float ErosionLevel => currentStats.erosionLevel;

    /// <summary>
    /// 피로도에 따른 작업 속도 감소율을 반환합니다.
    /// 피로 20% 미만: 50%, 50% 미만: 75%, 이상: 100%.
    /// </summary>
    public float GetFatigueModifier()
    {
        if (currentNeeds.fatigue < 20f) return SEVERE_FATIGUE_SPEED;
        if (currentNeeds.fatigue < 50f) return MODERATE_FATIGUE_SPEED;
        return 1f;
    }

    /// <summary>
    /// 최대 스탯을 직접 증가시킵니다 (레벨업용).
    /// </summary>
    public void IncreaseMaxStats(int healthGain, int mentalGain)
    {
        currentStats.maxHealth += healthGain;
        currentStats.health = currentStats.maxHealth; // 레벨업 시 체력 회복
        currentStats.maxMental += mentalGain;

        // 정신력은 만점으로 채우지 않는다 — 기본값 + 모디파이어 결과가 곧 현재 정신력이므로,
        // 최대치가 올라간 만큼 기본값도 함께 올려 상대적 위치를 유지한다.
        baseMental += mentalGain;
        RecalculateMental();

        OnStatsChanged?.Invoke(currentStats);
    }

    #endregion

    #region 장비 보정

    /// <summary>
    /// 장비 슬롯에 대한 스탯 보정을 추가합니다.
    /// </summary>
    public void AddEquipmentModifier(EquipmentSlot slot, EquipmentStatModifier modifier)
    {
        // 기존 보정 제거 후 추가
        RemoveEquipmentModifier(slot);
        equipmentModifiers[slot] = modifier;
        ApplyEquipmentModifiers();
    }

    /// <summary>
    /// 장비 슬롯의 스탯 보정을 제거합니다.
    /// </summary>
    public void RemoveEquipmentModifier(EquipmentSlot slot)
    {
        if (!equipmentModifiers.ContainsKey(slot)) return;
        equipmentModifiers.Remove(slot);
        ApplyEquipmentModifiers();
    }

    /// <summary>
    /// 모든 장비 보정을 합산하여 스탯에 적용합니다.
    /// </summary>
    private void ApplyEquipmentModifiers()
    {
        // 기본 스탯에서 재계산
        EmployeeData data = employee?.Data;
        if (data == null) return;

        // 연구 전역 보너스(비율) — '직원 성장' 연구 라인이 여기서 실효를 갖는다
        var rt = ResearchTreeManager.instance;
        float researchHealthBonus = rt != null ? rt.GetStatBonus(ResearchStatType.EmployeeMaxHealthBonus) : 0f;

        float baseMaxHealth = data.maxHealth * cachedHealthMult * (1f + researchHealthBonus);
        float baseMaxMental = data.maxMental * cachedMentalMult;

        // 장비 절대값 보정 합산 (공격력은 더 이상 직원 스탯이 아니므로 여기서 다루지 않는다 —
        // 장비의 damageBonus는 EmployeeCombat이 무기 데미지에 직접 더한다)
        float equipHealthMod = 0f;
        float equipMentalMod = 0f;
        float equipWorkSpeedMod = 0f;
        float equipHungerRateMod = 0f;
        float equipFatigueRateMod = 0f;

        foreach (var kvp in equipmentModifiers)
        {
            equipHealthMod += kvp.Value.maxHealthModifier;
            equipMentalMod += kvp.Value.maxMentalModifier;
            equipWorkSpeedMod += kvp.Value.workSpeedModifier;
            equipHungerRateMod += kvp.Value.hungerRateModifier;
            equipFatigueRateMod += kvp.Value.fatigueRateModifier;
        }

        // 최대치 갱신 (체력/정신력은 절대값 가감)
        currentStats.maxHealth = Mathf.Max(1, baseMaxHealth + equipHealthMod);
        currentStats.maxMental = Mathf.Max(1, baseMaxMental + equipMentalMod);

        // 현재 체력이 새 최대치를 초과하지 않도록 클램프 (정신력은 RecalculateMental이 담당)
        currentStats.health = Mathf.Clamp(currentStats.health, 0f, currentStats.maxHealth);
        RecalculateMental();

        // 퍼센트 보정 — 특성/스킬 전부 재계산 후 장비 보정 합산
        CalculateTraitModifiers(data);

        cachedWorkSpeedModifier   += equipWorkSpeedMod / 100f;
        cachedHungerRateModifier  += equipHungerRateMod / 100f;
        cachedFatigueRateModifier += equipFatigueRateMod / 100f;

        OnStatsChanged?.Invoke(currentStats);
    }

    #endregion

    #region 저장/복원

    /// <summary>
    /// 저장 데이터에 스탯/욕구 정보를 기록합니다.
    /// </summary>
    public void PopulateSaveData(EmployeeSaveData data)
    {
        data.maxHealth = currentStats.maxHealth;
        data.currentHealth = currentStats.health;
        data.maxMental = (int)currentStats.maxMental;
        data.currentMental = (int)currentStats.mental;

        data.hunger = currentNeeds.hunger;
        data.starvingTime = currentNeeds.hunger <= 0f ? _starvingTime : 0f;
        data.fatigue = currentNeeds.fatigue;
        data.fun = currentNeeds.fun;

        // 정신력은 파생값이므로 기본값 + 모디파이어를 저장한다 (currentMental은 표시용 스냅샷)
        data.baseMental = baseMental;
        data.mentalModifiers = new List<MentalModifierSaveData>();
        foreach (var m in mentalModifiers)
        {
            data.mentalModifiers.Add(new MentalModifierSaveData
            {
                reasonKey = m.reasonKey,
                displayName = m.displayName,
                value = m.value,
                remainingTime = m.remainingTime
            });
        }
    }

    /// <summary>
    /// 저장 데이터에서 스탯/욕구를 복원합니다.
    /// </summary>
    public void RestoreFromSaveData(EmployeeSaveData data)
    {
        currentStats = new EmployeeStats
        {
            maxHealth = data.maxHealth,
            health = data.currentHealth,
            maxMental = data.maxMental,
            mental = data.currentMental
        };

        currentNeeds = new EmployeeNeeds
        {
            hunger = data.hunger,
            fatigue = data.fatigue,
            fun = data.fun
        };
        _starvingTime = currentNeeds.hunger <= 0f ? Mathf.Max(0f, data.starvingTime) : 0f;

        // 특성 보정 캐시 재계산
        Employee emp = GetComponent<Employee>();
        if (emp?.Data != null)
        {
            CalculateTraitModifiers(emp.Data);
        }

        // 정신력 복원 — 기본값 + 모디파이어에서 재계산한다 (currentMental은 신뢰하지 않음)
        baseMental = data.baseMental > 0f
            ? data.baseMental
            : (emp?.Data != null && emp.Data.baseMental > 0f
                ? emp.Data.baseMental * cachedMentalMult
                : FALLBACK_BASE_MENTAL * cachedMentalMult);

        mentalModifiers.Clear();
        if (data.mentalModifiers != null)
        {
            foreach (var m in data.mentalModifiers)
            {
                if (m == null || string.IsNullOrEmpty(m.reasonKey)) continue;
                mentalModifiers.Add(new MentalModifier
                {
                    reasonKey = m.reasonKey,
                    displayName = m.displayName,
                    value = m.value,
                    remainingTime = m.remainingTime
                });
            }
        }

        RecalculateMental();
    }

    #endregion
}

/// <summary>직원의 생활 기대감 — 단련장 레벨이 오를수록 높아져 기본 정신력이 낮아진다</summary>
public enum MentalExpectation { Low, Mid, High }
