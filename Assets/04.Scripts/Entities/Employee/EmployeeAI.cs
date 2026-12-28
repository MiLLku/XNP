using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using Cysharp.Threading.Tasks;

/// <summary>
/// 직원 행동 결정기.
///
/// 결정 우선순위:
///   0. Dead         → 아무것도 안 함
///   1. MentalBreak  → EmployeeMental이 처리
///   2. Drafted      → EmployeeDraft이 처리
///   3. 스케줄 활동  → 현재 시간대에 맞는 행동
///   4. 수행 불가 시 → Anything(자유 시간)으로 대체
///
/// 이벤트 기반 설계:
///   - HourChangedMessage      → 스케줄 재평가 (시간 전환 시 1회)
///   - 자유 시간 욕구 감시     → needsCheckInterval마다 소주기 확인
///   - Update 폴링 제거        → CPU 부담 대폭 감소
/// </summary>
public class EmployeeAI : MonoBehaviour
{
    #region 상수

    private const float FREE_MENTAL_RATIO        = 0.5f;
    private const float FREE_HUNGER_THRESHOLD    = 50f;
    private const float HUNGER_FULL_THRESHOLD    = 80f;
    /// <summary>자는 중이라도 배고픔이 이 아래면 깨서 먹는다 — 안 그러면 침대에서 굶어 죽는다</summary>
    private const float SLEEP_WAKE_HUNGER        = 10f;

    /// <summary>자유 시간 중 욕구 재확인 간격 (초). 스케줄 체크와 분리.</summary>
    private const float NEEDS_CHECK_INTERVAL = 8f;

    /// <summary>
    /// 침식 유지 수치를 이만큼 넘어야 세척하러 갑니다.
    /// 목표치에 딱 붙은 상태에서 세척을 반복하는 핑퐁을 막습니다.
    /// </summary>
    private const float WASH_TRIGGER_MARGIN = 5f;

    /// <summary>세척 시간대에 시설을 못 잡았을 때 재시도 간격 (초).</summary>
    private const float WASH_RETRY_INTERVAL = 5f;

    #endregion

    #region 정적 캐시 (FacilityRegistry 도입 전 임시 유지)

    private static readonly Dictionary<string, (GameObject[] objs, float time)> _tagCache
        = new Dictionary<string, (GameObject[], float)>();
    private const float TAG_CACHE_DURATION = 5f;

    private static GameObject[] FindWithTagCached(string tag)
    {
        float now = Time.time;
        if (_tagCache.TryGetValue(tag, out var entry) && now - entry.time < TAG_CACHE_DURATION)
            return entry.objs;

        var result = FacilityTag.FindAll(tag);
        _tagCache[tag] = (result, now);
        return result;
    }

    /// <summary>특정 태그 캐시를 즉시 무효화합니다 (시설 생성/파괴 시 호출).</summary>
    public static void InvalidateTagCache(string tag) => _tagCache.Remove(tag);

    /// <summary>모든 태그 캐시를 초기화합니다.</summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ClearStaticCache() => _tagCache.Clear();

    #endregion

    #region 필드

    [Header("AI 설정")]
    [SerializeField] private bool enableAutonomousBehavior = true;

    [Tooltip("스케줄이 Work일 때 자동 픽업 작업(채광/건설/제초/운반/철거/파종)을 자동으로 가져올지 여부. " +
             "전용 할당 작업(연구/제작)은 항상 플레이어가 명시적으로 등록한 직원만 수행합니다. " +
             "기본 true: 직원이 우선순위에 맞춰 자유롭게 자동 픽업 작업을 수행합니다.")]
    [SerializeField] private bool autoAssignWork = true;

    [Header("요양")]
    [Tooltip("체력이 최대치의 이 비율 미만이면 요양 대기 (작업 우선순위의 '요양'에 따라 요양 시설로 감)")]
    [SerializeField, Range(0f, 1f)] private float recuperateStartRatio = 0.7f;

    [Tooltip("요양 중 체력이 최대치의 이 비율에 닿으면 요양을 마침")]
    [SerializeField, Range(0f, 1f)] private float recuperateEndRatio = 1f;

    /// <summary>Idle 상태 재평가 간격 (초). 작업 완료 후 새 작업 탐색 주기.</summary>
    private const float WORK_REEVALUATE_INTERVAL = 2f;
    private float workReevaluateTimer;

    // ── 실패 백오프 ─────────────────────────────────────────────────────
    // 목적지에 갈 수 없을 때(경로 없음 등) 행동이 곧바로 Idle로 되돌아오는데,
    // OnStateChanged가 재평가 타이머를 0.1초로 당기므로 그대로 두면
    // "실패 → 즉시 재시도 → 실패"가 초당 10회 반복되며 A*를 낭비한다.
    // 실패가 이어질수록 재평가를 미뤄 이 루프를 끊는다.

    /// <summary>연속 실패 횟수 (성공적으로 무언가를 시작하면 0으로 초기화).</summary>
    private int consecutiveFailures;

    /// <summary>이 시각까지는 재평가를 미룬다.</summary>
    private float failureBackoffUntil;

    /// <summary>실패 1회당 늘어나는 대기 시간 (초).</summary>
    private const float FAILURE_BACKOFF_STEP = 2f;

    /// <summary>실패 백오프 상한 (초).</summary>
    private const float FAILURE_BACKOFF_MAX = 30f;

    [Header("디버그")]
    [SerializeField] private bool showDebugLogs = false;

    /// <summary>현재 수행 중인 스케줄 활동</summary>
    private ScheduleActivity currentExecutingActivity = ScheduleActivity.Anything;

    /// <summary>자유 시간 욕구 재확인 타이머</summary>
    private float needsCheckTimer;

    /// <summary>휴식 시간대에 '휴식보다 앞에 둔 작업'을 다시 찾는 주기 (초)</summary>
    private const float REST_WORK_CHECK_INTERVAL = 5f;
    /// <summary>깨웠는데 맡지 못했으면 이만큼 쉬고 다시 본다 (자다 깨다 반복 방지)</summary>
    private const float REST_WORK_RETRY = 10f;
    private float restWorkCheckTimer;

    /// <summary>진행 중인 오락 회복 루프의 취소원 (null = 오락 중 아님)</summary>
    /// <summary>진행 중인 오락 루프의 취소원 (null이면 오락 중 아님)</summary>
    private CancellationTokenSource recreationCts;

    /// <summary>진행 중인 세척 루프의 취소원 (null이면 세척 중 아님)</summary>
    private CancellationTokenSource washCts;

    /// <summary>점유 중인 세척 시설 (없으면 null)</summary>
    private WashStation currentWashStation;

    /// <summary>세척 시간대 재시도 타이머</summary>
    private float washRetryTimer;

    /// <summary>진행 중인 요양 루프의 취소원 (null이면 요양 중 아님)</summary>
    private CancellationTokenSource recuperateCts;

    /// <summary>요양 시설에서 회복 중인지 (치료 담당이 돌볼 대상)</summary>
    public bool IsRecuperating => recuperateCts != null;

    /// <summary>치료 담당이 돌보는 동안 요양 회복 배율 (임시 값)</summary>
    public const float TREATMENT_HEAL_MULTIPLIER = 2f;

    /// <summary>이 시각까지 치료를 받는 중 — 치료 담당이 매 프레임 늘린다 (TreatOrder)</summary>
    public float TreatedUntil { get; set; }

    /// <summary>점유 중인 요양 시설 (없으면 null)</summary>
    private RecuperationBed currentBed;
    private bool resumeRecuperation;

    /// <summary>자는 중 — 수면 시간대가 끝날 때까지 다른 판단을 하지 않는다</summary>
    private bool isSleeping;

    [Header("수면")]
    [Tooltip("침대 없이 바닥에서 잘 때 피로 회복 배율")]
    [SerializeField, Min(0.1f)] private float floorRecovery = 0.8f;
    [Tooltip("바닥에서 잠 — 기분 변화 (하루 동안)")]
    [SerializeField] private float floorSleepMood = -5f;

    /// <summary>배고파서 음식 찾으러 가는 중 (이 시각까지) — 도중에 또 보내지 않게. 콜백이 끊겨도 풀리도록 시각으로 둠</summary>
    private float seekingFoodUntil;
    private float hungerCheckTimer;
    private DroppedItem claimedFoodPile;
    private bool recoveringFromDraftExhaustion;

    /// <summary>할 일이 없어 어슬렁거리는 중 (걷는 동안 재미가 조금 참)</summary>
    private bool isWandering;
    /// <summary>한 번 걷고 나서 이 시각까지 서서 쉼</summary>
    private float wanderRestUntil;
    /// <summary>어슬렁거리기를 시작한 칸 — 이 둘레(반경)에서만 걸어 멀리 흘러가지 않게. 할 일이 생기면 풀림</summary>
    private Vector2Int? wanderAnchor;

    // 컴포넌트 참조
    private Employee employee;
    private EmployeeMovement movement;
    private EmployeeSchedule schedule;
    private EmployeeDraft draft;
    private EmployeeZoneAssignment zoneAssignment;

    /// <summary>시각 변경 메시지 구독 핸들 (OnDisable에서 해지)</summary>
    private IDisposable hourSubscription;
    private int pendingEquipmentId;
    private Action finishEquipmentMove;

    #endregion

    #region 초기화

    void Awake()
    {
        employee        = GetComponent<Employee>();
        movement        = GetComponent<EmployeeMovement>();
        schedule        = GetComponent<EmployeeSchedule>();
        draft           = GetComponent<EmployeeDraft>();
        zoneAssignment  = GetComponent<EmployeeZoneAssignment>();
    }

    void OnEnable()
    {
        hourSubscription = GameMessageBus.Subscribe<HourChangedMessage>(m => OnHourChanged(m.hour));

        if (employee != null)
            employee.OnStateChanged += OnEmployeeStateChanged;
    }

    void OnDisable()
    {
        CancelEquipChange();
        ReleaseFoodClaim();
        hourSubscription?.Dispose();
        hourSubscription = null;

        // 비활성화 중에는 세척·요양 슬롯을 계속 물고 있을 수 없다 (시설이 영구 만석이 된다)
        ReleaseWashSlot();
        ReleaseBedSlot();

        if (employee != null)
            employee.OnStateChanged -= OnEmployeeStateChanged;
    }

    void Start()
    {
        // 초기 결정 (게임 시작 시 첫 행동 부여)
        needsCheckTimer = NEEDS_CHECK_INTERVAL;
        workReevaluateTimer = WORK_REEVALUATE_INTERVAL;

        MakeDecision();
    }

    void OnDestroy()
    {
        recreationCts?.Cancel();
        DisposeRecreationTask();

        washCts?.Cancel();
        DisposeWashTask();
        ReleaseWashSlot();

        recuperateCts?.Cancel();
        DisposeRecuperateTask();
        ReleaseBedSlot();

        if (employee != null)
            employee.OnStateChanged -= OnEmployeeStateChanged;
    }

    /// <summary>
    /// 직원 상태 변화 핸들러.
    /// Working → Idle 등 작업 종료 직후 빠르게 다음 작업을 탐색하기 위해
    /// 재평가 타이머를 짧게 리셋합니다 (Update에서 처리).
    /// </summary>
    private void OnEmployeeStateChanged(EmployeeState newState)
    {
        if (newState != EmployeeState.Moving) CancelEquipChange();

        // 무언가를 실제로 시작했다면 그동안의 실패는 없던 일로 한다.
        if (newState == EmployeeState.Working ||
            newState == EmployeeState.Resting ||
            newState == EmployeeState.Eating)
        {
            consecutiveFailures = 0;
            failureBackoffUntil = 0f;
            return;
        }

        if (newState == EmployeeState.Idle)
        {
            // Idle 진입 즉시 재평가 (짧은 지연으로 동일 프레임 재할당 충돌 회피).
            // 단, 직전에 실패했다면 백오프가 끝날 때까지 미룬다.
            float delay = Mathf.Max(0.1f, failureBackoffUntil - Time.time);

            workReevaluateTimer = delay;
            needsCheckTimer = delay;   // Anything 모드(자유 시간)에서도 동일 적용
            washRetryTimer = delay;    // 세척 시간대 재시도에도 동일 적용
        }
    }

    /// <summary>
    /// 이동/행동 실패 처리 — 백오프를 걸고 Idle로 되돌립니다.
    /// EmployeeAI가 거는 모든 MoveTo의 onFailed는 이 메서드를 써야 합니다.
    /// (직접 SetState(Idle)만 하면 재평가가 0.1초 뒤에 다시 돌아 실패 루프가 됩니다.)
    /// </summary>
    private void OnActionFailed()
    {
        consecutiveFailures++;
        failureBackoffUntil = Time.time +
            Mathf.Min(FAILURE_BACKOFF_STEP * consecutiveFailures, FAILURE_BACKOFF_MAX);

        if (showDebugLogs)
            Debug.Log($"[AI] {employee.DisplayName}: 행동 실패 {consecutiveFailures}회 연속 → " +
                      $"{failureBackoffUntil - Time.time:F1}초 후 재평가");

        employee.SetState(EmployeeState.Idle);
    }

    #endregion

    #region 업데이트 — 욕구 감시 전용

    void Update()
    {
        if (finishEquipmentMove != null)
        {
            if (movement.IsMovingFor(finishEquipmentMove)) return;
            ClearEquipChange();
            if (!movement.IsMoving && employee.State == EmployeeState.Moving) employee.SetState(EmployeeState.Idle);
        }

        if (!enableAutonomousBehavior || employee == null) return;
        if (employee.IsIncapacitated)          return;
        if (employee.State == EmployeeState.MentalBreak)   return;
        if (draft != null && draft.IsDrafted)
        {
            InterruptForcedWorkWhenExhausted();
            return;
        }
        if (IsRespondingToThreat) return; // 적에게 반격·회피 중 — 새 일을 잡지 않는다
        if (TickReturnToZone()) return;

        if (recoveringFromDraftExhaustion &&
            (!isSleeping && employee.State != EmployeeState.Moving ||
             employee.Needs.fatigue >= EmployeeStatsController.SleepDeprivedThreshold))
        {
            recoveringFromDraftExhaustion = false;
            StopSleeping();
            if (employee.State == EmployeeState.Resting) employee.SetState(EmployeeState.Idle);
            MakeDecision();
        }

        // 수면은 순수하게 일정대로 — 수면 시간대가 끝나야(MakeDecision) 깬다. 그 전엔 욕구 판단도 하지 않는다
        if (isSleeping)
        {
            if (sleepingIn != null && !sleepingIn.IsFunctional) WakeUp(); // 침대가 물에 잠기거나 받침을 잃음
            else if (employee.State != EmployeeState.Resting) StopSleeping(); // 다른 이유로 깨움(징집·정신 이상 등)
            else if (!recoveringFromDraftExhaustion && TickRestWorkCheck()) return; // 휴식보다 앞에 둔 일이 생기면 깨어 한다
            else if (employee.Needs.hunger <= SLEEP_WAKE_HUNGER)
            {
                hungerCheckTimer -= Time.deltaTime;
                if (hungerCheckTimer <= 0f)
                {
                    hungerCheckTimer = NEEDS_CHECK_INTERVAL;
                    EatWhileSleeping();
                }
            }
            return;
        }

        TickWanderFun();

        // 배고픔은 스케줄과 무관하게 본다 — 소지 음식은 제자리에서, 없으면 찾아 먹고 하던 일로 복귀
        hungerCheckTimer -= Time.deltaTime;
        if (hungerCheckTimer <= 0f)
        {
            hungerCheckTimer = NEEDS_CHECK_INTERVAL;
            if (CheckHunger()) return;
        }

        // 자유 시간 중일 때만 욕구 소주기 재확인
        if (currentExecutingActivity == ScheduleActivity.Anything)
        {
            needsCheckTimer -= Time.deltaTime;
            if (needsCheckTimer <= 0f)
            {
                needsCheckTimer = NEEDS_CHECK_INTERVAL;
                if (!IsActivelyBusy())
                    ExecuteFreeTime();
            }
        }
        // Work 스케줄 중 Idle 상태이면 주기적으로 작업 재탐색
        // (작업 완료/취소 후 빠르게 다음 작업을 가져오기 위함)
        else if (currentExecutingActivity == ScheduleActivity.Work &&
                 employee.State == EmployeeState.Idle)
        {
            workReevaluateTimer -= Time.deltaTime;
            if (workReevaluateTimer <= 0f)
            {
                workReevaluateTimer = WORK_REEVALUATE_INTERVAL;
                ExecuteWork();
            }
        }
        // 휴식 시간대(수면·오락) — 휴식보다 앞에 둔 일을 마쳤거나 새로 생겼으면 다시 판단한다
        else if (IsRestActivity(currentExecutingActivity) &&
                 (employee.State == EmployeeState.Idle || recreationCts != null))
        {
            TickRestWorkCheck();
        }
        // 세척 시간대에 시설이 만석이거나 경로를 못 찾았으면 주기적으로 다시 시도한다.
        // (이 분기가 없으면 정시 판단 1회에 실패한 직원이 그 시간대 내내 방치된다)
        else if (currentExecutingActivity == ScheduleActivity.Wash &&
                 employee.State == EmployeeState.Idle &&
                 washCts == null)
        {
            washRetryTimer -= Time.deltaTime;
            if (washRetryTimer <= 0f)
            {
                washRetryTimer = WASH_RETRY_INTERVAL;
                ExecuteWash();
            }
        }
    }

    #endregion

    #region 시간 이벤트 핸들러

    /// <summary>
    /// HourChangedMessage 핸들러.
    /// 시간이 바뀔 때마다 스케줄을 재평가합니다.
    /// </summary>
    private void OnHourChanged(int newHour)
    {
        if (!enableAutonomousBehavior || employee == null) return;
        if (employee.IsIncapacitated)          return;
        if (employee.State == EmployeeState.MentalBreak)   return;
        if (draft != null && draft.IsDrafted)              return;
        if (IsRespondingToThreat)                          return;

        MakeDecision();
    }

    #endregion

    #region 행동 결정

    /// <summary>직접 시킨 일은 수면·오락 일정이 와도 끝까지 한다 — 피로가 바닥났을 때만 쉬러 간다</summary>
    private void InterruptForcedWorkWhenExhausted()
    {
        if (Time.deltaTime <= 0f || SaveManager.instance?.IsLoading == true ||
            draft.ForcedWorkType is not WorkType type ||
            employee.GetWorkPriority(type) < employee.GetWorkPriority(WorkType.Resting) ||
            employee.Needs.fatigue > 0f) return;

        draft.SetDrafted(false);
        recoveringFromDraftExhaustion = true;
        ExecuteActivity(ScheduleActivity.Sleep);
    }

    private const float ZONE_RETRY_INTERVAL = 5f;
    private float zoneRetryAt;
    private Action onArrivedInZone;

    /// <summary>
    /// 배정된 구역 밖이면 작업·식사·수면·오락보다 먼저 구역으로 걸어 들어간다 (사용자 결정). 들어가는 중이면 true.
    /// 길이 없으면 구역이 없는 것처럼 지내며 몇 초마다 다시 찾는다.
    /// </summary>
    private bool TickReturnToZone()
    {
        if (zoneAssignment == null || movement == null) return false;
        if (!zoneAssignment.IsOutside)
        {
            zoneRetryAt = 0f;
            return false;
        }
        if (onArrivedInZone != null && movement.IsMovingFor(onArrivedInZone)) return true;
        if (Time.time < zoneRetryAt) return !zoneAssignment.HasNoWayIn;
        // 들고 있던 짐이나 동료는 마저 옮긴다
        var work = employee.GetComponent<EmployeeWork>();
        if (work != null && work.HasAssignedWork && (work.CurrentWork == WorkType.Treatment || work.CarriedPile?.Count > 0)) return false;
        if (movement.IsFalling) return true;

        zoneRetryAt = Time.time + ZONE_RETRY_INTERVAL;
        zoneAssignment.HasNoWayIn = !movement.TryFindWayInto(zoneAssignment.HomeZone, out var tile);
        if (zoneAssignment.HasNoWayIn) return false;

        CancelCurrentAction();
        recoveringFromDraftExhaustion = false;
        employee.SetState(EmployeeState.Moving);
        onArrivedInZone = () => employee.SetState(EmployeeState.Idle);
        movement.MoveToExactTile(new Vector3(tile.x + 0.5f, tile.y, 0f), PathOptions.Default, onArrivedInZone, () =>
        {
            zoneRetryAt = Time.time + 0.5f;
            employee.SetState(EmployeeState.Idle);
        });
        return true;
    }

    private void MakeDecision()
    {
        if (draft?.IsDrafted == true || IsRespondingToThreat || TickReturnToZone()) return;
        if (recoveringFromDraftExhaustion) return;
        if (finishEquipmentMove != null && movement.IsMovingFor(finishEquipmentMove)) return;

        // 스케줄 활동 결정
        ScheduleActivity scheduledActivity = schedule != null
            ? schedule.GetCurrentActivity()
            : ScheduleActivity.Anything;

        // 자는 중이면 수면 시간대가 끝날 때만 깬다 (피로가 덜 찼어도 — 부족분은 플레이어 몫)
        // 단, 휴식보다 앞에 둔 작업(예: 치료)이 있으면 깨서 그 일부터 한다
        if (isSleeping)
        {
            if (scheduledActivity == ScheduleActivity.Sleep)
            {
                if (!TryWorkAboveRest() && !isSleeping) ExecuteSleep(); // 깨웠는데 맡지 못했으면 다시 잔다
                return;
            }
            StopSleeping();
            if (employee.State == EmployeeState.Resting) employee.SetState(EmployeeState.Idle);
        }

        // 맞아서 깬 직후엔 잠시 다시 자지 않는다
        if (scheduledActivity == ScheduleActivity.Sleep && Time.time < noSleepUntil)
            scheduledActivity = ScheduleActivity.Anything;

        // 수행 가능 여부 확인 → 불가 시 Anything 대체
        ScheduleActivity actualActivity = CanExecuteActivity(scheduledActivity)
            ? scheduledActivity
            : ScheduleActivity.Anything;

        if (showDebugLogs && DayCycle.instance != null)
        {
            string sub = actualActivity != scheduledActivity ? $" → 대체={actualActivity}" : "";
            Debug.Log($"[AI] {employee.DisplayName}: {DayCycle.instance.CurrentHour}시 스케줄={scheduledActivity}{sub}");
        }

        // 휴식 시간대 — 우선순위 줄에서 휴식보다 앞의 일은 쉬기 전에 한다
        if (IsRestActivity(actualActivity))
        {
            // 이미 하고 있는 그런 일(그리고 시작한 치료 — 옮기던 동료를 내려놓고 잘 수는 없다)은 끊지 않는다
            if (ShouldKeepWorkingThroughRest() || TryWorkAboveRest())
            {
                currentExecutingActivity = actualActivity;
                return;
            }
        }

        // 동일 활동 중이고 실제로 진행 중이면 유지
        if (actualActivity == currentExecutingActivity && IsActivelyBusy())
            return;

        needsCheckTimer = NEEDS_CHECK_INTERVAL;
        ExecuteActivity(actualActivity);
    }

    /// <summary>휴식 시간대 — 수면·오락 (우선순위 줄의 '휴식'에 해당)</summary>
    private static bool IsRestActivity(ScheduleActivity a)
        => a == ScheduleActivity.Sleep || a == ScheduleActivity.Recreation;

    /// <summary>
    /// 지금 하는 일을 휴식 시간이 돼도 이어갈지 — 휴식보다 앞에 둔 작업이거나, 이미 시작한 치료
    /// (쓰러진 동료를 옮기거나 소생하던 중에 자러 가면 동료가 죽는다).
    /// </summary>
    private bool ShouldKeepWorkingThroughRest()
    {
        var work = employee.GetComponent<EmployeeWork>();
        if (work == null || !work.HasAssignedWork) return false;
        WorkType type = work.CurrentWork;
        if (type == WorkType.None) return false;
        return type == WorkType.Treatment ||
               employee.GetWorkPriority(type) < employee.GetWorkPriority(WorkType.Resting);
    }

    /// <summary>
    /// 휴식 시간대에 휴식보다 앞에 둔 작업을 찾아 맡습니다. 자거나 놀던 중이면 깨웁니다.
    /// 맡을 작업물이 없으면 아무것도 건드리지 않습니다. 깨웠는데 맡지 못했으면 false — 호출부가 휴식을 다시 시작합니다.
    /// </summary>
    private bool TryWorkAboveRest()
    {
        if (!autoAssignWork || employee == null || Time.time < restRetryUntil) return false;
        var wsm = WorkSystemManager.instance;
        int rest = employee.GetWorkPriority(WorkType.Resting);
        if (wsm == null || rest <= 0 || !wsm.HasCandidateWork(employee, rest)) return false;

        var state = employee.State;
        if (state != EmployeeState.Idle && state != EmployeeState.Resting &&
            state != EmployeeState.Moving && state != EmployeeState.Working)
            return false; // 식사 중 등은 끝나고 본다

        CancelCurrentAction();
        if (employee.State == EmployeeState.Resting || employee.State == EmployeeState.Moving)
            employee.SetState(EmployeeState.Idle);

        int zoneId = zoneAssignment != null ? zoneAssignment.ActiveZoneId : -1;
        if (employee.State == EmployeeState.Idle && wsm.TryAssignWorkToEmployee(employee, zoneId, rest))
            return true;

        restRetryUntil = Time.time + REST_WORK_RETRY;
        return false;
    }

    private float restRetryUntil;

    /// <summary>휴식 시간대의 주기 재판단. 휴식을 깨고 일을 맡았으면 true.</summary>
    private bool TickRestWorkCheck()
    {
        restWorkCheckTimer -= Time.deltaTime;
        if (restWorkCheckTimer > 0f) return false;
        restWorkCheckTimer = REST_WORK_CHECK_INTERVAL;

        bool wasResting = isSleeping || recreationCts != null;
        MakeDecision();
        return wasResting && !isSleeping && recreationCts == null && employee.State != EmployeeState.Idle;
    }

    private bool IsActivelyBusy()
    {
        return employee.State == EmployeeState.Moving  ||
               employee.State == EmployeeState.Working ||
               employee.State == EmployeeState.Eating  ||
               employee.State == EmployeeState.Resting;
    }

    /// <summary>
    /// 스케줄 활동을 수행할 수 있는지 확인합니다.
    /// 구역이 할당된 경우 구역 내 시설만 확인합니다.
    /// </summary>
    private bool CanExecuteActivity(ScheduleActivity activity)
    {
        switch (activity)
        {
            case ScheduleActivity.Sleep:
                return true; // 침대가 없으면 제자리에서 잔다

            case ScheduleActivity.Recreation:
            {
                // 재미가 목표치에 닿았으면 오락 불필요.
                // 정신력은 따로 보지 않는다 — 오락은 재미만 올리고, 재미가 이미 꽉 찼다면
                // 시설에 가봐야 즉시 종료될 뿐이다(정신력은 재미 보정으로 이미 최대치).
                FunConfig funCfg = EmployeeManager.instance?.FunConfig;
                float funTarget = funCfg != null ? funCfg.recreationTargetFun : 90f;
                if (employee.Needs.fun >= funTarget) return false;

                return HasFacility(FacilityTag.Recreation);
            }

            case ScheduleActivity.Wash:
            {
                // 직원마다 정해둔 '침식 유지 수치'를 마진 이상 넘겼을 때만 씻으러 간다
                float washTarget = employee.ErosionController != null
                    ? employee.ErosionController.ErosionMaintainTarget
                    : 0f;
                if (employee.ErosionLevel <= washTarget + WASH_TRIGGER_MARGIN) return false;
                return HasFacility(FacilityTag.WashStation);
            }

            case ScheduleActivity.Work:
                return true;

            case ScheduleActivity.Anything:
                return true;

            default:
                return true;
        }
    }

    private bool HasFacility(string tag) =>
        FindWithTagCached(tag).Any(o => o != null && zoneAssignment?.Allows(o.transform.position) != false);

    #endregion

    #region 활동 실행

    private void ExecuteActivity(ScheduleActivity activity)
    {
        // 오락 진행 중 다른 활동으로 전환하면 오락을 중단
        if (activity != ScheduleActivity.Recreation)
        {
            StopRecreation();
        }

        // 세척 중 다른 활동으로 전환하면 세척을 중단하고 슬롯을 반납
        if (activity != ScheduleActivity.Wash)
        {
            StopWashing();
        }

        // 요양은 작업 우선순위의 일부라 Work/Anything 시간대에만 이어간다
        if (activity != ScheduleActivity.Work && activity != ScheduleActivity.Anything)
        {
            StopRecuperating();
        }

        currentExecutingActivity = activity;

        switch (activity)
        {
            case ScheduleActivity.Work:       ExecuteWork();       break;
            case ScheduleActivity.Sleep:      ExecuteSleep();      break;
            case ScheduleActivity.Recreation: ExecuteRecreation(); break;
            case ScheduleActivity.Wash:       ExecuteWash();       break;
            case ScheduleActivity.Anything:   ExecuteFreeTime();   break;
        }
    }

    // ─── Work ───

    private void ExecuteWork()
    {
        if (employee.State == EmployeeState.Working ||
            employee.State == EmployeeState.Moving)
        {
            if (showDebugLogs)
                Debug.Log($"[AI] {employee.DisplayName}: ExecuteWork 스킵 (state={employee.State})");
            return;
        }

        if (employee.State == EmployeeState.Idle)
        {
            // 요양 — 체력이 낮으면 요양보다 우선순위가 높은 작업만 먼저 하고, 없으면 요양 시설로 간다
            if (NeedsRecuperation())
            {
                int recPriority = employee.GetWorkPriority(WorkType.Recuperation);
                int zoneId = zoneAssignment != null ? zoneAssignment.ActiveZoneId : -1;

                if (!resumeRecuperation && autoAssignWork &&
                    (WorkSystemManager.instance?.TryAssignWorkToEmployee(employee, zoneId, recPriority) ?? false))
                    return;

                if (TryRecuperate()) return;
            }

            // 소지 음식이 모자라고 창고에 챙길 음식이 있으면 작업보다 먼저 챙긴다
            if (TryStockUpFood()) return;

            // ★ 자동 할당이 비활성화된 경우 플레이어 수동 할당만 허용
            if (!autoAssignWork)
            {
                if (showDebugLogs)
                    Debug.Log($"[AI] {employee.DisplayName}: 자동 작업 할당 비활성화 (autoAssignWork=false). " +
                              $"수동 할당 대기 중.");
                return;
            }

            int workZoneId = zoneAssignment != null ? zoneAssignment.ActiveZoneId : -1;

            if (showDebugLogs)
                Debug.Log($"[AI] {employee.DisplayName}: 자동 작업 할당 시도 (workZoneId={workZoneId})");

            bool assigned = WorkSystemManager.instance?.TryAssignWorkToEmployee(employee, workZoneId) ?? false;

            if (showDebugLogs)
                Debug.Log($"[AI] {employee.DisplayName}: 자동 작업 할당 결과={assigned}");

            // 할 일이 없으면 근처를 어슬렁거린다 — 짧게 걷고 잠깐 서기를 반복하므로 서 있는 틈에 일이 생기면 바로 잡는다
            if (!assigned) Wander();
        }
    }

    // ─── Wander ───

    /// <summary>근처(구역이 있으면 구역 안)의 아무 칸으로 조금 걸어갑니다. 못 가면 잠깐 쉬고 다음에 다시.</summary>
    private void Wander()
    {
        if (movement == null || Time.time < wanderRestUntil) return;

        FunConfig cfg = EmployeeManager.instance?.FunConfig;
        int radius = cfg != null ? cfg.wanderRadius : 6;
        Zone zone = zoneAssignment != null ? zoneAssignment.AssignedZone : null;
        var here = new Vector2Int(Mathf.FloorToInt(transform.position.x), Mathf.FloorToInt(transform.position.y));
        if (wanderAnchor == null) wanderAnchor = here;
        var anchor = wanderAnchor.Value;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            var tile = new Vector2Int(anchor.x + UnityEngine.Random.Range(-radius, radius + 1), anchor.y);
            if (tile == here) continue;
            if (zone != null && !zone.ContainsTile(tile)) continue;
            var map = MapGenerator.instance != null ? MapGenerator.instance.GameMapInstance : null;
            if (map != null && !map.IsPassableTile(tile.x, tile.y)) continue; // 벽·바위 칸은 고르지 않음

            isWandering = true;
            employee.SetState(EmployeeState.Moving);
            var target = new Vector3(tile.x + 0.5f, tile.y, 0f);
            PathOptions opts = zoneAssignment != null ? zoneAssignment.GetPathOptions() : null;
            if (opts != null) movement.MoveTo(target, opts, onComplete: EndWander, onFailed: EndWander);
            else              movement.MoveTo(target, onComplete: EndWander, onFailed: EndWander);
            return;
        }
        wanderRestUntil = Time.time + 2f;
    }

    private void EndWander()
    {
        isWandering = false;
        wanderRestUntil = Time.time + UnityEngine.Random.Range(2f, 5f);
        if (employee.State == EmployeeState.Moving) employee.SetState(EmployeeState.Idle);
    }

    /// <summary>
    /// 할 일 없이 어슬렁거리는 동안(걷기 + 잠깐 서 있기) 재미가 조금 찬다 (상한까지).
    /// '할 일 없음' = 작업/자유 시간대에 작업 없이 서 있거나 어슬렁 걸음 중.
    /// </summary>
    private void TickWanderFun()
    {
        bool hasWork = employee.TryGetComponent(out EmployeeWork w) && w.CurrentWork != WorkType.None;
        if (isWandering && (employee.State != EmployeeState.Moving || hasWork))
            isWandering = false; // 걷는 도중 작업이 잡혀 새 이동으로 바뀜(이전 콜백은 버려짐)

        bool idleTime = currentExecutingActivity == ScheduleActivity.Work || currentExecutingActivity == ScheduleActivity.Anything;
        bool loafing = employee.State == EmployeeState.Idle || (employee.State == EmployeeState.Moving && isWandering);
        if (!idleTime || hasWork || isSleeping) wanderAnchor = null; // 할 일이 생기면 다음 어슬렁거리기는 그 자리에서 새로
        if (!idleTime || !loafing || hasWork || isSleeping) return;

        FunConfig cfg = EmployeeManager.instance?.FunConfig;
        if (cfg == null || employee.Needs.fun >= cfg.wanderFunCap) return;
        employee.ModifyFun(Mathf.Min(cfg.wanderFunPerSecond * Time.deltaTime, cfg.wanderFunCap - employee.Needs.fun));
    }

    // ─── Sleep ───

    /// <summary>
    /// 자기 침대로 가서 잡니다. 침대가 없거나 못 가면 제자리에서 잡니다('바닥에서 잠' 디버프).
    /// 침대는 플레이어가 직접 배정한 것이라 구역 제한 없이 찾아갑니다.
    /// </summary>
    private void ExecuteSleep()
    {
        if (isSleeping) return;

        CancelCurrentAction();
        var bed = SleepingBed.FindOwnedBy(employee);
        if (bed == null || !bed.IsFunctional || movement == null || zoneAssignment?.Allows(bed.SleepPosition) == false)
        {
            StartSleeping(null);
            return;
        }

        employee.SetState(EmployeeState.Moving);
        movement.MoveTo(bed.SleepPosition,
            onComplete: () => StartSleeping(bed != null && bed.IsFunctional ? bed : null),
            onFailed:   () => StartSleeping(null));
    }

    private void StartSleeping(SleepingBed bed)
    {
        if (draft?.IsDrafted == true) return;
        isSleeping = true;
        sleepingIn = bed;
        var stats = employee.StatsController;
        if (stats != null)
        {
            stats.IsSleeping = true;
            stats.RestRecoveryMultiplier = bed != null ? bed.RecoveryMultiplier : floorRecovery;
            if (bed == null && !Mathf.Approximately(floorSleepMood, 0f))
            {
                const string FLOOR_KEY = "sleep_floor";
                float dayLength = DayCycle.instance != null ? DayCycle.instance.DayLengthInSeconds : 1000f;
                stats.RemoveMentalModifier(FLOOR_KEY);
                stats.ModifyMental(floorSleepMood, FLOOR_KEY, "바닥에서 잠", dayLength);
            }
        }
        employee.SetState(EmployeeState.Resting);
    }

    /// <summary>수면 상태만 푼다 (상태 전환은 호출부가)</summary>
    /// <summary>맞아서 깬 뒤 다시 잠들지 않는 시간 (게임 시간, 시)</summary>
    private const float WAKE_NO_SLEEP_HOURS = 2f;
    private float noSleepUntil;
    private SleepingBed sleepingIn; // 바닥에서 자면 null
    /// <summary>지금 누워 자는 침대 (깨어 있거나 바닥이면 null)</summary>
    public SleepingBed SleepingIn => isSleeping ? sleepingIn : null;

    /// <summary>
    /// 자다가 체력 피해를 받거나(Employee.TakeDamage에서 호출 — 침식 오라·굶주림은 해당 없음) 자던 침대가 사용 불가가 되면 깬다.
    /// 깬 뒤 행동은 평소 판단 그대로, 짧은 시간 동안만 다시 잠들지 않는다.
    /// </summary>
    public void WakeUp()
    {
        if (!isSleeping) return;
        StopSleeping();
        float dayLength = DayCycle.instance != null ? DayCycle.instance.DayLengthInSeconds : 1000f;
        noSleepUntil = Time.time + WAKE_NO_SLEEP_HOURS * dayLength / 24f;
        if (employee.State == EmployeeState.Resting) employee.SetState(EmployeeState.Idle);
        if (draft == null || !draft.IsDrafted) MakeDecision();
    }

    private void StopSleeping()
    {
        isSleeping = false;
        if (employee.StatsController != null)
        {
            employee.StatsController.IsSleeping = false;
            employee.StatsController.RestRecoveryMultiplier = 1f;
        }
    }


    // ─── Recreation ───

    /// <summary>
    /// 오락거리를 알아서 찾아 재미를 회복합니다.
    /// 선택: 우선순위(IFunSource.Priority) 높은 순 → 동률이면 거리순.
    ///   - 오락 시설: 이동 → 이용(초당 재미 회복) → 목표치 도달 또는 활동 전환 시 종료
    /// </summary>
    private void ExecuteRecreation()
    {
        if (recreationCts != null) return; // 이미 오락 중

        // 최선 시설 후보 (구역 필터 + 사용 가능 + 우선순위/거리 정렬)
        RecreationFacility bestFacility = SelectBestRecreationFacility();
        if (bestFacility == null) return;   // CanExecuteActivity가 걸러 Anything으로 대체됨

        GoUseRecreationFacility(bestFacility);
    }

    /// <summary>
    /// 사용 가능한 오락 시설 중 최선(우선순위 → 거리)을 반환합니다.
    /// 오락 구역이 할당돼 있으면 구역 내 시설만 후보로 삼습니다.
    /// </summary>
    private RecreationFacility SelectBestRecreationFacility()
    {
        var objs = FindWithTagCached(FacilityTag.Recreation);
        if (objs.Length == 0) return null;

        // 구역 필터 준비 (배정 구역이 있으면 그 안의 시설을 우선)
        Zone zone = zoneAssignment != null ? zoneAssignment.AssignedZone : null;

        RecreationFacility best = null;
        float bestDist = float.MaxValue;

        foreach (var obj in objs)
        {
            if (obj == null) continue;

            var facility = obj.GetComponent<RecreationFacility>();
            if (facility == null || !facility.CanUse(employee)) continue;

            // 구역 할당 시 구역 내 시설만
            if (zone != null)
            {
                var tile = new Vector2Int(
                    Mathf.FloorToInt(obj.transform.position.x),
                    Mathf.FloorToInt(obj.transform.position.y));
                if (!zone.ContainsTile(tile)) continue;
            }

            float dist = Vector2.Distance(transform.position, obj.transform.position);

            // 우선순위 높은 순 → 동률이면 가까운 순
            if (best == null ||
                facility.Priority > best.Priority ||
                (facility.Priority == best.Priority && dist < bestDist))
            {
                best = facility;
                bestDist = dist;
            }
        }

        return best;
    }

    /// <summary>시설로 이동해 오락 이용을 시작합니다.</summary>
    private void GoUseRecreationFacility(RecreationFacility facility)
    {
        if (movement == null || facility == null) return;

        CancelCurrentAction();
        employee.SetState(EmployeeState.Moving);

        // 구역 배정 시 구역 내 경로만 허용 
        PathOptions pathOpts = zoneAssignment != null ? zoneAssignment.GetPathOptions() : null;

        Action onArrive = () =>
        {
            // 이동 중 활동이 바뀌었으면 이용하지 않음
            if (currentExecutingActivity != ScheduleActivity.Recreation &&
                currentExecutingActivity != ScheduleActivity.Anything)
            {
                employee.SetState(EmployeeState.Idle);
                return;
            }
            recreationCts = CancellationTokenSource.CreateLinkedTokenSource(this.GetCancellationTokenOnDestroy());
            RecreationTickAsync(facility, recreationCts.Token).Forget();
        };
        Action onFailed = OnActionFailed;

        if (pathOpts != null)
            movement.MoveTo(facility.transform.position, pathOpts, onComplete: onArrive, onFailed: onFailed);
        else
            movement.MoveTo(facility.transform.position, onComplete: onArrive, onFailed: onFailed);
    }

    /// <summary>
    /// 시설 이용 루프 — 초당 재미를 회복하고,
    /// 목표치 도달·시설 사용 불가·상태 변화 시 종료합니다.
    /// </summary>
    private async UniTaskVoid RecreationTickAsync(RecreationFacility facility, CancellationToken ct)
    {
        employee.SetState(EmployeeState.Resting);

        FunConfig funCfg = EmployeeManager.instance?.FunConfig;
        float target = funCfg != null ? funCfg.recreationTargetFun : 90f;

        if (showDebugLogs)
            Debug.Log($"[AI] {employee.DisplayName}: 오락 시작 ({facility.name}, 재미 {employee.Needs.fun:F0} → 목표 {target:F0})");

        while (employee != null &&
               employee.State == EmployeeState.Resting &&
               facility != null && facility.IsOperating &&
               employee.Needs.fun < target)
        {
            // 재미만 올린다. 정신력은 재미가 오른 만큼 FunConfig 보정으로 따라 올라가므로
            // 여기서 따로 건드리면 같은 효과를 두 경로로 주게 된다.
            employee.ModifyFun(facility.FunPerSecond * Time.deltaTime);
            await UniTask.Yield(GameLoop.Frame, ct);
        }

        if (showDebugLogs && employee != null)
            Debug.Log($"[AI] {employee.DisplayName}: 오락 종료 (재미 {employee.Needs.fun:F0})");

        DisposeRecreationTask();
        if (employee != null && employee.State == EmployeeState.Resting)
            employee.SetState(EmployeeState.Idle);
    }

    /// <summary>진행 중인 오락을 중단합니다 (활동 전환 등).</summary>
    private void StopRecreation()
    {
        if (recreationCts == null) return;

        recreationCts.Cancel();
        DisposeRecreationTask();

        if (employee != null && employee.State == EmployeeState.Resting)
            employee.SetState(EmployeeState.Idle);
    }

    /// <summary>오락 루프의 취소원을 정리합니다 (정상 종료·중단 공통).</summary>
    private void DisposeRecreationTask()
    {
        recreationCts?.Dispose();
        recreationCts = null;
    }

    // ─── Wash ───

    /// <summary>
    /// 세척 시설로 이동해 침식을 씻어냅니다.
    ///
    /// 오락 시설과 같은 흐름이되, 세척은 동시 인원이 제한되므로 슬롯 예약이 하나 더 있습니다:
    ///   시설 선택(만석 제외) → 슬롯 예약 → 슬롯 좌표로 이동 → 도착 → 초당 침식 감소
    /// 만석이면 아무것도 하지 않고 Update의 재시도 타이머에 맡깁니다.
    /// </summary>
    private void ExecuteWash()
    {
        if (washCts != null) return; // 이미 세척 중

        // 주의: CancelCurrentAction은 반드시 슬롯 예약 '전'에 부른다.
        // 예약 후에 부르면 그 안의 StopWashing이 방금 잡은 슬롯을 도로 반납해 버린다.
        CancelCurrentAction();

        WashStation best = SelectBestWashStation();
        if (best == null) return;   // 시설 없음/전부 만석 → 재시도 타이머가 다시 시도

        int slot = best.TryReserveSlot(employee);
        if (slot < 0) return;

        currentWashStation = best;

        GoUseWashStation(best, slot);
    }

    /// <summary>
    /// 지금 쓸 수 있는 세척 시설 중 최선(우선순위 → 거리)을 반환합니다.
    /// CanUse가 만석을 걸러내므로 자연스럽게 여유 있는 시설로 분산됩니다.
    /// 구역이 배정돼 있으면 구역 내 시설만 후보로 삼습니다.
    /// </summary>
    private WashStation SelectBestWashStation()
    {
        var objs = FindWithTagCached(FacilityTag.WashStation);
        if (objs.Length == 0) return null;

        Zone zone = zoneAssignment != null ? zoneAssignment.AssignedZone : null;

        WashStation best = null;
        float bestDist = float.MaxValue;

        foreach (var obj in objs)
        {
            if (obj == null) continue;

            var station = obj.GetComponent<WashStation>();
            if (station == null || !station.CanUse(employee)) continue;

            if (zone != null)
            {
                var tile = new Vector2Int(
                    Mathf.FloorToInt(obj.transform.position.x),
                    Mathf.FloorToInt(obj.transform.position.y));
                if (!zone.ContainsTile(tile)) continue;
            }

            float dist = Vector2.Distance(transform.position, obj.transform.position);

            if (best == null ||
                station.Priority > best.Priority ||
                (station.Priority == best.Priority && dist < bestDist))
            {
                best = station;
                bestDist = dist;
            }
        }

        return best;
    }

    /// <summary>예약한 슬롯 좌표로 이동해 세척을 시작합니다.</summary>
    private void GoUseWashStation(WashStation station, int slot)
    {
        if (movement == null || station == null) { ReleaseWashSlot(); return; }

        employee.SetState(EmployeeState.Moving);

        PathOptions pathOpts = zoneAssignment != null ? zoneAssignment.GetPathOptions() : null;

        Action onArrive = () =>
        {
            // 이동 중 활동이 바뀌었으면 씻지 않는다 (오락과 달리 자유 시간에는 세척하지 않음)
            if (currentExecutingActivity != ScheduleActivity.Wash)
            {
                ReleaseWashSlot();
                employee.SetState(EmployeeState.Idle);
                return;
            }

            station.MarkArrived(employee);
            washCts = CancellationTokenSource.CreateLinkedTokenSource(this.GetCancellationTokenOnDestroy());
            WashTickAsync(station, washCts.Token).Forget();
        };

        Action onFailed = () =>
        {
            ReleaseWashSlot();
            OnActionFailed();
        };

        Vector3 slotPos = station.GetSlotPosition(slot);

        if (pathOpts != null)
            movement.MoveTo(slotPos, pathOpts, onComplete: onArrive, onFailed: onFailed);
        else
            movement.MoveTo(slotPos, onComplete: onArrive, onFailed: onFailed);
    }

    /// <summary>
    /// 세척 루프 — 초당 침식을 깎고 그만큼 침식 결정체를 산출합니다.
    /// 유지 수치 도달·시설 사용 불가·상태 변화 시 종료합니다.
    /// </summary>
    private async UniTaskVoid WashTickAsync(WashStation station, CancellationToken ct)
    {
        employee.SetState(EmployeeState.Resting);

        var erosion = employee.ErosionController;
        float target = erosion != null ? erosion.ErosionMaintainTarget : 0f;

        if (showDebugLogs)
            Debug.Log($"[AI] {employee.DisplayName}: 세척 시작 ({station.name}, 침식 {employee.ErosionLevel:F0} → 목표 {target:F0})");

        while (employee != null &&
               employee.State == EmployeeState.Resting &&
               station != null && station.IsOperating &&
               erosion != null &&
               employee.ErosionLevel > target)
        {
            float before = employee.ErosionLevel;
            float step   = Mathf.Min(station.ErosionClearPerSecond * Time.deltaTime, before - target);
            if (step <= 0f) break;

            erosion.ReduceErosion(step, "세척");
            station.ReportWashed(before - employee.ErosionLevel);

            await UniTask.Yield(GameLoop.Frame, ct);
        }

        // 부동소수 잔차를 없애고 목표치에 정확히 맞춘다 (target 0이면 내역까지 완전 초기화)
        if (erosion != null && employee != null && employee.ErosionLevel <= target + 0.5f)
            erosion.ClearErosionTo(target);

        if (showDebugLogs && employee != null)
            Debug.Log($"[AI] {employee.DisplayName}: 세척 종료 (침식 {employee.ErosionLevel:F0})");

        DisposeWashTask();
        ReleaseWashSlot();

        if (employee != null && employee.State == EmployeeState.Resting)
            employee.SetState(EmployeeState.Idle);
    }

    /// <summary>진행 중인 세척을 중단하고 슬롯을 반납합니다 (활동 전환 등).</summary>
    private void StopWashing()
    {
        // 취소는 await 지점에서 예외를 던지므로 WashTickAsync의 루프 뒤 코드가 실행되지 않는다.
        // 슬롯 반납은 반드시 여기서 명시적으로 해야 한다.
        if (washCts != null)
        {
            washCts.Cancel();
            DisposeWashTask();
        }

        bool held = currentWashStation != null;
        ReleaseWashSlot();

        if (held && employee != null && employee.State == EmployeeState.Resting)
            employee.SetState(EmployeeState.Idle);
    }

    /// <summary>세척 루프의 취소원을 정리합니다 (정상 종료·중단 공통).</summary>
    private void DisposeWashTask()
    {
        washCts?.Dispose();
        washCts = null;
    }

    /// <summary>점유 중인 세척 슬롯을 반납합니다 (잡고 있지 않으면 no-op).</summary>
    private void ReleaseWashSlot()
    {
        if (currentWashStation != null)
            currentWashStation.ReleaseSlot(employee);

        currentWashStation = null;
    }

    // ─── Recuperation ───

    internal void PopulateSaveData(EmployeeSaveData data)
    {
        data.recuperation = currentBed != null || resumeRecuperation
            ? EmployeeSaveData.RecuperationState.InProgress
            : EmployeeSaveData.RecuperationState.Inactive;
    }

    internal void RestoreFromSaveData(EmployeeSaveData data)
    {
        resumeRecuperation = data.recuperation == EmployeeSaveData.RecuperationState.InProgress;
        if (data.recuperation != EmployeeSaveData.RecuperationState.Unknown ||
            data.state != (int)EmployeeState.Resting) return;

        // 구 저장은 수면과 요양을 같은 상태로 기록했다. 작업 시간에 요양 슬롯에서 쉰 경우만 복원한다.
        var activity = GetComponent<EmployeeSchedule>()?.GetCurrentActivity();
        if (activity != ScheduleActivity.Work && activity != ScheduleActivity.Anything) return;
        var position = new Vector3(data.posX, data.posY, 0f);
        foreach (var bed in RecuperationBed.All)
        {
            if (bed == null || !bed.HasSlotAt(position)) continue;
            resumeRecuperation = true;
            break;
        }
    }

    /// <summary>
    /// 요양이 필요한지 — '요양' 작업이 켜져 있고 체력이 기준 미만이며 요양 시설이 하나라도 있을 때.
    /// </summary>
    private bool NeedsRecuperation()
    {
        var stats = employee.Stats;
        if (!employee.CanPerformWork(WorkType.Recuperation) ||
            stats.health >= stats.maxHealth * recuperateEndRatio)
        {
            resumeRecuperation = false;
            return false;
        }

        return RecuperationBed.All.Count > 0 &&
               (resumeRecuperation || stats.health < stats.maxHealth * recuperateStartRatio);
    }

    /// <summary>
    /// 요양 시설로 이동해 체력을 회복합니다. 세척과 같은 흐름:
    ///   시설 선택(만석 제외) → 슬롯 예약 → 슬롯 좌표로 이동 → 도착 → 초당 체력 회복
    /// 만석이면 false — 호출부가 평소 작업으로 넘어가고, 다음 재평가 때 다시 시도합니다.
    /// </summary>
    private bool TryRecuperate()
    {
        if (recuperateCts != null) return true; // 이미 요양 중

        var pathOptions = zoneAssignment?.GetPathOptions();
        RecuperationBed best = SelectBestBed(pathOptions, out int slot);
        if (best == null) return false;

        // CancelCurrentAction은 기존 예약을 해제하므로 새 슬롯 예약 전에 부른다.
        CancelCurrentAction();
        if (best.TryReserveSlot(employee, slot) < 0) return false;

        currentBed = best;
        GoUseBed(best, slot, pathOptions);
        return true;
    }

    /// <summary>지금 쓸 수 있는 요양 시설 중 최선(우선순위 → 거리). 구역이 배정돼 있으면 구역 내만.</summary>
    private RecuperationBed SelectBestBed(PathOptions pathOptions, out int bestSlot)
    {
        Zone zone = zoneAssignment != null ? zoneAssignment.AssignedZone : null;

        RecuperationBed best = null;
        bestSlot = -1;
        float bestDist = float.MaxValue;

        foreach (var bed in RecuperationBed.All)
        {
            if (bed == null || !bed.CanUse(employee)) continue;

            if (zone != null)
            {
                var tile = new Vector2Int(
                    Mathf.FloorToInt(bed.transform.position.x),
                    Mathf.FloorToInt(bed.transform.position.y));
                if (!zone.ContainsTile(tile)) continue;
            }

            int slot = bed.FindReachableSlot(employee, movement, pathOptions);
            if (slot < 0) continue;

            float dist = Vector2.Distance(transform.position, bed.GetSlotPosition(slot));

            if (best == null ||
                bed.Priority > best.Priority ||
                (bed.Priority == best.Priority && dist < bestDist))
            {
                best = bed;
                bestSlot = slot;
                bestDist = dist;
            }
        }

        return best;
    }

    /// <summary>예약한 슬롯 좌표로 이동해 요양을 시작합니다.</summary>
    private void GoUseBed(RecuperationBed bed, int slot, PathOptions pathOptions)
    {
        if (movement == null || bed == null) { ReleaseBedSlot(); return; }

        employee.SetState(EmployeeState.Moving);

        Vector3 slotPos = bed.GetSlotPosition(slot);

        Action onArrive = () =>
        {
            // 이동 중 수면·오락 등으로 활동이 바뀌었으면 요양하지 않는다
            if (currentExecutingActivity != ScheduleActivity.Work &&
                currentExecutingActivity != ScheduleActivity.Anything)
            {
                ReleaseBedSlot();
                employee.SetState(EmployeeState.Idle);
                return;
            }

            if (currentBed != bed || !bed.IsOperating || !bed.IsReservedBy(slot, employee) ||
                !movement.IsAtWorkPosition(slotPos))
            {
                ReleaseBedSlot();
                OnActionFailed();
                return;
            }

            bed.MarkArrived(employee);
            resumeRecuperation = false;
            recuperateCts = CancellationTokenSource.CreateLinkedTokenSource(this.GetCancellationTokenOnDestroy());
            RecuperateTickAsync(bed, slot, slotPos, recuperateCts.Token).Forget();
        };

        Action onFailed = () =>
        {
            ReleaseBedSlot();
            OnActionFailed();
        };

        movement.MoveToExactTile(slotPos, pathOptions, onComplete: onArrive, onFailed: onFailed);
    }

    /// <summary>요양 루프 — 가만히 서서 초당 체력을 회복합니다. 목표 도달·시설 사용 불가·상태 변화 시 종료.</summary>
    private async UniTaskVoid RecuperateTickAsync(RecuperationBed bed, int slot, Vector3 slotPos, CancellationToken ct)
    {
        employee.SetState(EmployeeState.Resting);

        var stats = employee.StatsController;

        if (showDebugLogs)
            Debug.Log($"[AI] {employee.DisplayName}: 요양 시작 ({bed.name}, 체력 {employee.Stats.health:F0}/{employee.Stats.maxHealth:F0})");

        while (employee != null &&
               employee.State == EmployeeState.Resting &&
               bed != null && bed.IsOperating && bed.IsReservedBy(slot, employee) &&
               movement.IsAtWorkPosition(slotPos) &&
               stats != null &&
               stats.Stats.health < stats.Stats.maxHealth * recuperateEndRatio)
        {
            float treat = Time.time < TreatedUntil ? TREATMENT_HEAL_MULTIPLIER : 1f;
            stats.ModifyHealth(bed.HealPerSecond * treat * Time.deltaTime);
            await UniTask.Yield(GameLoop.Frame, ct);
        }

        if (showDebugLogs && employee != null)
            Debug.Log($"[AI] {employee.DisplayName}: 요양 종료 (체력 {employee.Stats.health:F0})");

        DisposeRecuperateTask();
        ReleaseBedSlot();

        if (employee != null && employee.State == EmployeeState.Resting)
            employee.SetState(EmployeeState.Idle);
    }

    /// <summary>진행 중인 요양을 중단하고 슬롯을 반납합니다 (StopWashing과 같은 이유로 반납은 여기서 명시적으로).</summary>
    private void StopRecuperating()
    {
        if (recuperateCts != null)
        {
            recuperateCts.Cancel();
            DisposeRecuperateTask();
        }

        bool held = currentBed != null;
        ReleaseBedSlot();

        if (held && employee != null && employee.State == EmployeeState.Resting)
            employee.SetState(EmployeeState.Idle);
    }

    private void DisposeRecuperateTask()
    {
        recuperateCts?.Dispose();
        recuperateCts = null;
    }

    private void ReleaseBedSlot()
    {
        if (currentBed != null)
            currentBed.ReleaseSlot(employee);

        currentBed = null;
    }

    // ─── Free Time ───

    private void ExecuteFreeTime()
    {
        // 1. 배고픔 (최우선) — 소지 식량으로 먹거나, 없으면 창고에서 챙겨 먹는다.
        if (employee.Needs.hunger < FREE_HUNGER_THRESHOLD &&
            employee.State != EmployeeState.Eating)
        {
            if (HandleHunger()) return;
        }

        // 2. 피로 — 수면은 일정의 수면 시간대에만 (자유 시간에 낮잠 없음)

        // 3. 정신력
        if (employee.Stats.mental < employee.Stats.maxMental * FREE_MENTAL_RATIO &&
            employee.State != EmployeeState.Resting &&
            HasFacility(FacilityTag.Recreation))
        {
            ExecuteRecreation();
            return;
        }

        // 4. 침식 — 세척은 Wash 스케줄 시간대에만 한다.
        //    자유 시간에 끼워 넣으면 플레이어가 정한 세척 시간이 무의미해지므로 여기서는 다루지 않는다.

        // 4.3 재미 — 낮으면 스스로 오락 시설을 찾는다
        FunConfig freeFunCfg = EmployeeManager.instance?.FunConfig;
        if (freeFunCfg != null &&
            employee.Needs.fun < freeFunCfg.freeTimeFunThreshold &&
            employee.State != EmployeeState.Resting &&
            recreationCts == null &&
            CanExecuteActivity(ScheduleActivity.Recreation))
        {
            ExecuteRecreation();
            return;
        }

        // 4.5 필수 소지 설정만큼 미리 챙겨두기 (유도)
        if (TryStockUpFood()) return;

        // 5. 작업
        ExecuteWork();
    }

    #endregion

    #region 배고픔

    /// <summary>
    /// 배고픔 처리. 소지 식량이 있으면 그 자리에서 먹고,
    /// 없으면 가장 가까운 창고로 이동해 음식 1개를 챙긴 뒤 먹습니다.
    /// </summary>
    /// <returns>식사 행동을 시작했으면 true (다른 자유시간 행동을 막음).</returns>
    private bool HandleHunger()
    {
        var work = employee.GetComponent<EmployeeWork>();
        if (work == null) return false;

        // 1. 소지 식량이 있으면 즉시 먹기 (이동 불필요)
        if (work.HasFood)
        {
            EatHeldFood(work);
            return true;
        }

        // 2. 소지분이 없으면 창고로 이동해 챙긴 뒤 먹는다.
        return GoToStockpileForFood(work, eatAfterStocking: true);
    }

    /// <summary>
    /// 스케줄과 무관한 배고픔 확인 (자는 중 제외).
    /// 소지 음식이 있으면 하던 일을 그대로 두고 제자리에서 먹고,
    /// 없으면 하던 일을 멈추고 창고에서 찾아 먹은 뒤 지금 시간대의 활동으로 돌아갑니다.
    /// </summary>
    /// <returns>음식을 찾으러 떠났으면 true.</returns>
    private bool CheckHunger()
    {
        if (employee.Needs.hunger >= FREE_HUNGER_THRESHOLD || Time.time < seekingFoodUntil) return false;
        var work = employee.GetComponent<EmployeeWork>();
        if (work == null) return false;

        if (work.HasFood)
        {
            EatHeldFood(work, keepState: true);
            return false;
        }
        return GoToStockpileForFood(work, eatAfterStocking: true);
    }

    /// <summary>
    /// 굶주린 채 자는 직원 — 소지 음식은 누운 채 먹고, 없으면 일어나 창고에서 먹은 뒤
    /// 지금 시간대(수면)로 돌아가 다시 잔다. 먹을 것이 없으면 그대로 잔다.
    /// </summary>
    private void EatWhileSleeping()
    {
        var work = employee.GetComponent<EmployeeWork>();
        if (work == null) return;
        if (work.HasFood) { EatHeldFood(work, keepState: true); return; }
        if (Time.time >= seekingFoodUntil) GoToStockpileForFood(work, eatAfterStocking: true);
    }

    /// <summary>
    /// 식량 미소지 시 자유시간에 미리 1개 챙겨두는 '유도'. 작업 전에 호출합니다.
    /// 평소에 식량을 확보해 두면 작업 중 배고파질 때 창고 왕복 없이 즉시 먹을 수 있습니다.
    /// </summary>
    /// <returns>챙기러 가는 행동을 시작했으면 true.</returns>
    private bool TryStockUpFood()
    {
        var work = employee.GetComponent<EmployeeWork>();
        if (work == null) return false;
        // 필수 소지 설정(직원 관리창)만큼 채워져 있으면 스킵
        if (work.DesiredFoodCount <= 0 || work.HeldFoodCount >= work.DesiredFoodCount) return false;

        return GoToStockpileForFood(work, eatAfterStocking: false);
    }

    /// <summary>
    /// 가장 가까운 창고로 이동해 음식 1개를 소지 슬롯에 챙깁니다.
    /// 현재는 전역 단일 저장소 구조라 '음식이 인벤토리에 있으면 가장 가까운 아무 창고'로 갑니다.
    /// (창고별 개별 저장소로 확장하면 '음식 보유 창고 찾기'로 교체)
    /// </summary>
    /// <param name="work">대상 직원의 작업 컴포넌트</param>
    /// <param name="eatAfterStocking">true면 챙긴 직후 바로 섭취(배고픔 처리), false면 소지만(유도)</param>
    /// <returns>이동 행동을 시작했으면 true.</returns>
    private bool GoToStockpileForFood(EmployeeWork work, bool eatAfterStocking)
    {
        // 미리 챙길 때는 소지 기준(조리 음식만 등), 배고파서 먹을 때는 아무 음식 — 좋은 것부터 고름
        System.Predicate<ItemData> accept = f => work.CanHoldFood(f, forCarry: !eatAfterStocking);
        Vector2Int footTile = new Vector2Int(
            Mathf.FloorToInt(transform.position.x),
            Mathf.FloorToInt(transform.position.y));

        bool stockFood = InventoryManager.instance != null && InventoryManager.instance.HasFood(accept);
        bool CanReachFood(Vector3 position) => zoneAssignment?.Allows(position) != false &&
            (zoneAssignment?.HasZoneAssigned != true ||
             movement.CanReachExactTile(Vector2Int.FloorToInt(position)));
        Stockpile target = stockFood && StockpileManager.instance != null
            ? StockpileManager.instance.All.Where(s => s != null && s.IsOperational)
                .OrderBy(s => Vector2.Distance(footTile, s.GetDepositPosition()))
                .FirstOrDefault(s => ReachabilityMap.CanReach(footTile, s.GetDepositPosition()) &&
                    CanReachFood(s.GetDepositPosition()))
            : null;

        // 배고파서 먹을 때는 바닥 음식도 — 창고보다 가깝거나 창고에서 꺼낼 수 없으면 바닥 더미에서 바로 먹는다
        if (eatAfterStocking && DroppedItemManager.instance != null)
        {
            var floor = DroppedItemManager.instance.FindNearestAvailable(footTile, f => f.isFood && accept(f), CanReachFood);
            if (floor != null && (target == null ||
                Vector2.Distance(footTile, floor.transform.position) < Vector2.Distance(footTile, target.GetDepositPosition())))
                return GoToFloorFood(work, floor);
        }

        if (target == null) return false; // 먹을 음식이 없거나 닿는 창고 없음

        CancelCurrentAction();
        employee.SetState(EmployeeState.Moving);
        if (eatAfterStocking) seekingFoodUntil = Time.time + 60f;

        movement.MoveTo(target.GetDepositPosition(),
            onComplete: () =>
            {
                seekingFoodUntil = 0f;
                // 도착 후 창고(전역 저장소)에서 음식 1개를 꺼내 소지
                ItemData food = InventoryManager.instance.TakeBestFood(accept);
                if (food != null && work.StoreFood(food, 1) && eatAfterStocking)
                {
                    EatHeldFood(work);
                    // 창고에 온 김에 소지 설정만큼 채운다 (소지 기준에 맞는 음식만)
                    while (work.HeldFoodCount < work.DesiredFoodCount)
                    {
                        ItemData more = InventoryManager.instance.TakeBestFood(f => work.CanHoldFood(f, forCarry: true));
                        if (more == null) break;
                        work.StoreFood(more, 1);
                    }
                }
                employee.SetState(EmployeeState.Idle);

                // 먹으러 왔으면 하던 활동으로 복귀 (자유 시간은 Update 주기가 알아서 이어감)
                if (eatAfterStocking && currentExecutingActivity != ScheduleActivity.Anything)
                    ExecuteActivity(currentExecutingActivity);
            },
            onFailed: () =>
            {
                seekingFoodUntil = 0f;
                OnActionFailed();
            });

        return true;
    }

    /// <summary>바닥 음식 더미로 가서 1개를 집어 먹습니다 (가는 동안 운반 예약으로 다른 직원이 가져가지 않게).</summary>
    private bool GoToFloorFood(EmployeeWork work, DroppedItem pile)
    {
        CancelCurrentAction();
        pile.Claim();
        claimedFoodPile = pile;
        employee.SetState(EmployeeState.Moving);
        seekingFoodUntil = Time.time + 60f;

        movement.MoveTo(((IMaterialSource)pile).GetWithdrawPosition(),
            onComplete: () =>
            {
                seekingFoodUntil = 0f;
                ItemData food = pile != null && pile.isActiveAndEnabled ? pile.itemData : null;
                ReleaseFoodClaim();
                if (food != null)
                {
                    if (pile.Withdraw(food, 1) && work.StoreFood(food, 1)) EatHeldFood(work);
                }
                employee.SetState(EmployeeState.Idle);
                if (currentExecutingActivity != ScheduleActivity.Anything) ExecuteActivity(currentExecutingActivity);
            },
            onFailed: () =>
            {
                seekingFoodUntil = 0f;
                ReleaseFoodClaim();
                OnActionFailed();
            });
        return true;
    }

    /// <summary>
    /// 음식의 부가 효과 — 침식 작물처럼 침식이 조금 오르고 기분이 잠시 떨어집니다.
    /// 기분 효과는 겹치지 않습니다: 같은 음식을 또 먹으면 값은 그대로, 지속 시간만 새로 시작합니다.
    /// </summary>
    private void ApplyFoodSideEffects(ItemData food)
    {
        if (food == null) return;

        if (food.erosionOnEat > 0f && employee.ErosionController != null)
            employee.ErosionController.AddErosion(food.erosionOnEat, ErosionSource.FOOD, food.itemName);

        var stats = employee.StatsController;
        if (!Mathf.Approximately(food.moodOnEat, 0f) && stats != null)
        {
            string key = "food_" + food.itemID;
            float dayLength = DayCycle.instance != null ? DayCycle.instance.DayLengthInSeconds : 1000f;
            string label = string.IsNullOrEmpty(food.moodOnEatLabel) ? $"{Josa.Eul(food.itemName)} 먹음" : food.moodOnEatLabel;
            stats.RemoveMentalModifier(key);
            stats.ModifyMental(food.moodOnEat, key, label, food.moodOnEatHours * dayLength / 24f);
        }

        // 요리사의 요리 — 동료가 만든 정성이라 사이코패스는 받지 않는다 (키로 걸러짐)
        float chefMood = food.chefDish && InventoryManager.instance != null ? InventoryManager.instance.TakeChefMood(food) : 0f;
        if (chefMood > 0f && stats != null)
        {
            string chefKey = MentalReason.CHEF_FOOD_PREFIX + food.itemID;
            float dayLength = DayCycle.instance != null ? DayCycle.instance.DayLengthInSeconds : 1000f;
            stats.RemoveMentalModifier(chefKey);
            stats.ModifyMental(chefMood, chefKey, "요리사의 손맛", food.moodOnEatHours * dayLength / 24f);
        }

        // 생식 — 요리가 아닌 재료(베리 같은 채집물 포함)를 날로 먹음. 재료가 달라도 하나로 갱신 (중첩 없음)
        if (!food.IsMeal && stats != null && !Mathf.Approximately(food.rawMood, 0f))
        {
            const string RAW_KEY = "food_raw";
            float dayLength = DayCycle.instance != null ? DayCycle.instance.DayLengthInSeconds : 1000f;
            stats.RemoveMentalModifier(RAW_KEY);
            stats.ModifyMental(food.rawMood, RAW_KEY, "날것을 먹음", food.rawMoodHours * dayLength / 24f);
        }
    }

    /// <summary>소지 식량 1개를 소비해 배고픔을 회복합니다. keepState면 하던 일(작업·오락 등)을 그대로 둡니다.</summary>
    private void EatHeldFood(EmployeeWork work, bool keepState = false)
    {
        if (draft?.IsDrafted == true) return;
        ItemData food = work.HeldFood; // 소비 전에 읽어 둔다 (마지막 1개면 소비 후 null)
        int nutrition = work.ConsumeOneFood();
        if (nutrition <= 0)
        {
            employee.SetState(EmployeeState.Idle);
            return;
        }

        // 생식 — 요리가 아닌 재료는 영양 일부만 들어간다
        if (food != null && !food.IsMeal) nutrition = Mathf.Max(1, Mathf.RoundToInt(nutrition * food.rawNutritionRate));

        employee.Eat(nutrition);
        ApplyFoodSideEffects(food);
        if (!keepState) employee.SetState(EmployeeState.Idle);

        if (showDebugLogs)
            Debug.Log($"[AI] {employee.DisplayName}: 식사 (회복 +{nutrition}, 배고픔 {employee.Needs.hunger:F0}%, 남은 식량 {work.HeldFoodCount})");
    }

    #endregion

    #region 유틸리티

    /// <summary>적에게 반격·회피하는 중인지 (EmployeeCombat 자율 대응)</summary>
    private bool IsRespondingToThreat => employee != null && employee.Combat != null && employee.Combat.IsRespondingToThreat;

    /// <summary>적이 가까이 왔다 — 하던 일·휴식을 내려놓는다 (자다가도 깬다)</summary>
    internal void InterruptForThreat()
    {
        recoveringFromDraftExhaustion = false;
        CancelCurrentAction();
    }

    internal void InterruptForDraft()
    {
        recoveringFromDraftExhaustion = false;
        resumeRecuperation = false;
        CancelCurrentAction();
    }

    private void ReleaseFoodClaim()
    {
        if (claimedFoodPile != null) claimedFoodPile.Unclaim();
        claimedFoodPile = null;
    }

    private void CancelCurrentAction()
    {
        CancelEquipChange();
        StopRecreation(); // 오락 이용 중이었다면 중단 (아니면 no-op)
        StopWashing();    // 세척 중이었다면 중단하고 슬롯 반납 (아니면 no-op)
        StopRecuperating(); // 요양 중이었다면 중단하고 슬롯 반납 (아니면 no-op)

        if (isSleeping || employee.StatsController?.IsSleeping == true)
        {
            StopSleeping();
            if (employee.State == EmployeeState.Resting) employee.SetState(EmployeeState.Idle);
        }
        ReleaseFoodClaim();
        seekingFoodUntil = 0f;

        // 작업하러 걸어가던 중(Moving)이어도 맡은 작업은 내려놓는다 — 이동만 멈추면 작업이 배정된 채 남아
        // 이후 자동 배정이 '이미 작업 중'으로 건너뛰고 직원은 하루 종일 어슬렁거렸다 (배고파 밥 먹으러 갈 때 등)
        var work = employee.GetComponent<EmployeeWork>();
        if (employee.State == EmployeeState.Working || (work != null && work.HasAssignedWork))
            employee.CancelWork();

        if (employee.State == EmployeeState.Moving && movement != null)
            movement.StopMoving();
        isWandering = false;
        wanderAnchor = null;
    }

    #endregion

    #region 공개 API

    public void SetAutonomousBehavior(bool enabled)
    {
        enableAutonomousBehavior = enabled;
    }

    /// <summary>
    /// 장비 장착/해제 지시 (직원 관리창에서 호출).
    /// 하던 행동을 중단하고 가장 가까운 장비 보관소로 이동해 처리합니다.
    /// </summary>
    /// <param name="slot">대상 슬롯</param>
    /// <param name="poolInstanceId">장착할 보관소 풀 인스턴스 ID (0 = 해제만)</param>
    public bool RequestEquipChange(EquipmentSlot slot, int poolInstanceId, Employee expectedOwner = null)
    {
        var mgr = EquipmentStorageManager.instance;
        var equipment = employee != null ? employee.Equipment : null;
        if (mgr == null || movement == null || equipment == null || !isActiveAndEnabled ||
            employee.IsIncapacitated || employee.State == EmployeeState.MentalBreak ||
            employee.Draft?.BlocksAutonomousCombat == true ||
            RunStatsManager.instance?.HasEnded == true) return false;

        if (finishEquipmentMove != null && !movement.IsMovingFor(finishEquipmentMove))
            ClearEquipChange();
        if (poolInstanceId > 0 && poolInstanceId == pendingEquipmentId) return true;

        var armory = mgr.GetNearestArmory(transform.position);
        if (armory == null)
        {
            Debug.LogWarning($"[AI] {employee.DisplayName}: 장비 보관소가 없어 장착 지시를 수행할 수 없습니다.");
            return false;
        }

        if (poolInstanceId > 0)
        {
            var item = mgr.GetPoolInstance(poolInstanceId);
            var data = item != null ? GameDatabase.Instance?.GetEquipmentData(item.equipmentId) : null;
            if (data == null || data.slot != slot || equipment.GetEquipBlockReason(data) != null ||
                !mgr.TryReserve(poolInstanceId, this, expectedOwner)) return false;
        }

        CancelCurrentAction();
        employee.SetState(EmployeeState.Moving);
        pendingEquipmentId = poolInstanceId;

        bool failed = false;
        finishEquipmentMove = () =>
        {
            if (armory == null || !armory.IsOperating)
            {
                ClearEquipChange();
                failed = true;
                OnActionFailed();
                return;
            }

            if (poolInstanceId == 0)
                mgr.ReturnInstance(equipment.UnequipToInstance(slot));
            else
            {
                var item = mgr.TakeInstance(poolInstanceId, this);
                if (item != null)
                {
                    if (equipment.TryReplaceInstance(slot, item, out var previous))
                        mgr.ReturnInstance(previous);
                    else
                        mgr.ReturnInstance(item);
                }
            }

            ClearEquipChange();
            employee.SetState(EmployeeState.Idle);
        };
        movement.MoveTo(armory.transform.position, onComplete: finishEquipmentMove, onFailed: () =>
        {
            ClearEquipChange();
            failed = true;
            OnActionFailed();
        });
        return !failed;
    }

    public void CancelEquipChange()
    {
        if (finishEquipmentMove == null) return;

        bool ownsMovement = movement != null && movement.IsMovingFor(finishEquipmentMove);
        ClearEquipChange();
        if (!ownsMovement) return;

        movement.StopMoving();
        if (employee.State == EmployeeState.Moving) employee.SetState(EmployeeState.Idle);
    }

    private void ClearEquipChange()
    {
        EquipmentStorageManager.instance?.ReleaseReservation(pendingEquipmentId, this);
        pendingEquipmentId = 0;
        finishEquipmentMove = null;
    }

    /// <summary>외부(스케줄 변경 등)에서 즉시 재결정을 요청합니다.</summary>
    public void ForceReevaluate()
    {
        if (employee == null || employee.IsIncapacitated) return;
        MakeDecision();
    }

    public ScheduleActivity CurrentExecutingActivity => currentExecutingActivity;

    #endregion

    #region 디버그

    [ContextMenu("Print AI Status")]
    public void PrintAIStatus()
    {
        if (employee == null) { Debug.Log("[AI] Employee 없음"); return; }

        Debug.Log($"=== {employee.DisplayName} AI 상태 ===");
        Debug.Log($"소집: {(draft?.IsDrafted == true ? "소집중" : "해제")}");
        Debug.Log($"스케줄: {schedule?.GetCurrentActivity()} → 실행중: {currentExecutingActivity}");
        Debug.Log($"배고픔: {employee.Needs.hunger:F0}%  피로: {employee.Needs.fatigue:F0}%");
        Debug.Log($"정신력: {employee.Stats.mental:F0}/{employee.Stats.maxMental}  침식: {employee.ErosionLevel:F0}");
        Debug.Log($"상태: {employee.State}");
    }

    #endregion
}
