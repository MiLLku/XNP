using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 직원 전투 태세 서브 컴포넌트. 태세·직접 공격은 소집(Draft) 중에만 동작한다.
/// 소집되지 않은 직원은 설정한 대응(<see cref="ThreatResponse"/>: 반격/회피)에 따라
/// 가까이 온 적대 개체(침식체·침식된 인간·동료를 공격하는 직원)에 스스로 대응한다.
///
/// 점령은 방을 정리하고, 경계는 제자리에서 사거리 내 적에게 대응한다.
///
/// 전투 능력치는 <b>전적으로 무기(EquipmentData)가 보유</b>하고, 직원의 근접/원거리 숙련과
/// 전투 특성이 그 값을 조정한다 (직원 자체는 공격력을 갖지 않는다):
///   데미지   = 무기.baseDamage(+장비 가산) × 숙련 × 특성 × 연구
///   명중률   = 무기.accuracy × 숙련 × 특성   → 빗나가면 데미지 0
///   공격간격 = 무기.attackInterval ÷ 숙련 × 특성
///   사거리   = 무기.attackRange + 특성(특수)
///   관통력   = 무기.penetration + 특성(특수)  → 대상 방어율에서 차감
/// 제압/처치는 XenopsHealth 기존 경로 그대로 (동일 취급 — 사용자 확정).
/// 기준값: EmployeeManager.CombatConfig(SO). 태세 저장은 Phase 5(세이브 v6)에서.
/// </summary>
[RequireComponent(typeof(Employee))]
public class EmployeeCombat : MonoBehaviour
{
    private Employee employee;
    private EmployeeDraft draft;
    private EmployeeMovement movement;
    private EmployeeEquipment equipment;
    private EmployeeGrowth growth;
    private EmployeeStatsController stats;

    private CombatStance stance = CombatStance.None;
    private Vector2Int occupiedRoomCell;
    private Xenops orderedTarget;
    private int restoredTargetId;

    private float scanTimer;
    private float attackTimer;
    private Xenops target;
    private bool movingToTarget;
    private readonly HashSet<Xenops> moveChaseCandidates = new();

    /// <summary>접근 경로를 못 찾았을 때 다시 시도할 시각 — 닿지 않는 적에게 매 프레임 경로를 구하며 경고를 쏟던 것을 막는다</summary>
    private float approachRetryAt;
    private const float APPROACH_RETRY_DELAY = 2f;
    private const float MELEE_CHASE_RANGE = 3f;

    // 사격 조준 — 매 사격 전에 aimTime 동안 멈춰 서서 조준한다
    private Xenops aimTarget;
    private float aimTimer;

    /// <summary>조준 중인지 (UI·디버그용)</summary>
    public bool IsAiming => aimTarget != null;

    /// <summary>전투 결격(비폭력주의) — 피해를 주는 행동을 하지 않는다</summary>
    private bool NonViolent => stats != null && stats.IsNonViolent;

    /// <summary>현재 태세</summary>
    public CombatStance Stance => stance;

    // ─── 자율 대응 (소집 아닐 때) ───
    private ThreatResponse threatResponse = ThreatResponse.Counter;
    private bool respondingToThreat;
    private float threatScanTimer;
    private Xenops threatXenops;
    private Employee threatEmployee;
    private bool evading;
    private float evadeRetryAt;
    private float threatLostTime;   // 위협이 안 보인 누적 시간 — 잠깐 가려졌다고 바로 일로 돌아가지 않게

    /// <summary>대응을 시작하는 최소 감지 반경 — 무기 사거리가 더 길면 사거리</summary>
    private const float THREAT_RADIUS_MIN = 6f;
    /// <summary>대응 중에는 이만큼 더 멀어져야 끝낸다 (경계에서 들락날락 방지)</summary>
    private const float THREAT_RELEASE_MARGIN = 2f;
    private const float THREAT_LOST_GRACE = 3f;   // 이만큼 위협이 안 보여야 대응을 끝낸다
    /// <summary>회피할 때 위협에서 떨어지려는 거리</summary>
    private const float EVADE_DISTANCE = 10f;

    /// <summary>적이 가까이 왔을 때의 대응 설정. 비폭력주의는 항상 회피.</summary>
    public ThreatResponse ThreatResponse
    {
        get => NonViolent ? ThreatResponse.Evade : threatResponse;
        set => threatResponse = value;
    }

    /// <summary>설정값 그대로 (비폭력주의 강제 전) — 저장용</summary>
    public ThreatResponse ThreatResponseSetting => threatResponse;

    /// <summary>비폭력주의라 회피로 고정됐는지 (UI 표시용)</summary>
    public bool IsThreatResponseForced => NonViolent;

    /// <summary>지금 적에게 반격·회피하느라 일을 멈춘 상태인지 — 자율 행동(EmployeeAI)이 새 일을 잡지 않는다</summary>
    public bool IsRespondingToThreat => respondingToThreat;

    /// <summary>위협 감지 반경 = max(6, 무기 사거리)</summary>
    public float ThreatRadius => Mathf.Max(THREAT_RADIUS_MIN, GetAttackRange());

    private static CombatConfig Cfg => EmployeeManager.instance != null ? EmployeeManager.instance.CombatConfig : null;

    #region 초기화

    private void Awake()
    {
        employee  = GetComponent<Employee>();
        draft     = GetComponent<EmployeeDraft>();
        movement  = GetComponent<EmployeeMovement>();
        equipment = GetComponent<EmployeeEquipment>();
        growth    = GetComponent<EmployeeGrowth>();
        stats     = GetComponent<EmployeeStatsController>();

        // Start가 아닌 Awake에서 구독 — 스폰 직후 같은 프레임에 소집되면 이벤트를 놓친다
        if (draft != null) draft.OnDraftChanged += OnDraftChanged;
    }

    private void OnDestroy()
    {
        if (draft != null) draft.OnDraftChanged -= OnDraftChanged;
    }

    private void OnDraftChanged(bool drafted) => ClearOrders();

    #endregion

    public bool CanUseStance(CombatStance mode)
    {
        if (draft == null || !draft.IsDrafted || draft.BlocksAutonomousCombat ||
            employee.IsIncapacitated || NonViolent) return false;

        return mode == CombatStance.Guard ||
            (mode == CombatStance.Occupy &&
             (stance == mode || RoomManager.instance?.GetRoom(movement.GetFootTile()) != null));
    }

    public bool SetStance(CombatStance mode)
    {
        if (!CanUseStance(mode)) return false;
        bool turnOff = stance == mode;
        ClearOrders();
        draft.CancelPlayerMove();
        if (turnOff) return true;

        stance = mode;
        if (mode == CombatStance.Occupy)
            occupiedRoomCell = movement.GetFootTile();
        return true;
    }

    internal bool CanOrderAttack(Xenops enemy) => draft != null && draft.IsDrafted &&
        !draft.BlocksAutonomousCombat && !employee.IsIncapacitated && !NonViolent && IsHostile(enemy);

    /// <summary>길도 없고 쏠 자리도 없으면 false (우클릭 메뉴용)</summary>
    internal bool CanReachToAttack(Xenops enemy) => CanHit(enemy) ||
        (IsRangedWeapon
            ? TryFindFiringPosition(enemy.transform, new PathOptions(), out _)
            : movement.TryGetApproachTile(Vector2Int.FloorToInt(enemy.transform.position), out _));

    internal void OrderAttack(Xenops enemy)
    {
        if (!CanOrderAttack(enemy)) return;
        ClearOrders();
        draft.CancelPlayerMove();
        orderedTarget = enemy;
    }

    internal void ClearOrders()
    {
        respondingToThreat = false;
        threatXenops = null;
        threatEmployee = null;
        evading = false;
        StopApproach();
        stance = CombatStance.None;
        orderedTarget = null;
        restoredTargetId = 0;
        target = null;
        aimTarget = null;
        aimTimer = 0f;
        scanTimer = 0f;
        moveChaseCandidates.Clear();
        approachRetryAt = 0f;
    }

    private void SetTarget(Xenops enemy)
    {
        if (target == enemy) return;
        target = enemy;
        aimTarget = null;
        aimTimer = 0f;
    }

    internal static bool IsHostile(Xenops enemy)
    {
        if (enemy == null || !enemy.isActiveAndEnabled || enemy.State == XenopsState.Subdued ||
            enemy.Data?.xenopsType != XenopsType.Hostile) return false;
        var health = enemy.GetComponent<XenopsHealth>();
        return health != null && !health.IsDead;
    }

    private void Update()
    {
        if (Time.deltaTime <= 0f || SaveManager.instance?.IsLoading == true || draft == null) return;

        // 소집 중엔 자율 대응을 하지 않는다 (소집 시 ClearOrders가 정리)
        if (!draft.IsDrafted)
        {
            TickThreatResponse(Time.deltaTime);
            return;
        }

        if (draft.BlocksAutonomousCombat ||
            employee.IsIncapacitated || NonViolent || draft.PlayerMove != null) return;

        if (restoredTargetId != 0)
        {
            orderedTarget = XenopsManager.instance?.GetXenopsByInstanceId(restoredTargetId);
            restoredTargetId = 0;
        }

        attackTimer -= Time.deltaTime;
        scanTimer -= Time.deltaTime;
        if (scanTimer <= 0f)
        {
            scanTimer = Cfg != null ? Cfg.targetScanInterval : 0.5f;
            EvaluateCombat();
        }
        UpdateAim(Time.deltaTime);
    }

    private void EvaluateCombat()
    {
        if (stance == CombatStance.Guard)
        {
            SetTarget(FindTarget(null, out _));
            if (target != null) TryAttack(target);
            return;
        }

        if (stance == CombatStance.Occupy)
        {
            var room = RoomManager.instance?.GetRoom(occupiedRoomCell);
            if (room == null)
            {
                ClearOrders();
                return;
            }

            var enemy = FindTarget(room, out bool hasHostiles, movingToTarget);
            if (movingToTarget && enemy == null) return;
            if (!hasHostiles)
            {
                draft.SetDrafted(false);
                return;
            }
            Engage(enemy, room.Id);
            return;
        }

        if (!IsHostile(orderedTarget))
        {
            orderedTarget = null;
            StopApproach();
            SetTarget(null);
            return;
        }
        Engage(orderedTarget, findFiringPosition: IsRangedWeapon);
    }

    private void Engage(Xenops enemy, int? roomId = null, bool findFiringPosition = false)
    {
        if (target != enemy)
        {
            StopApproach();
            approachRetryAt = 0f;
        }
        SetTarget(enemy);
        if (enemy == null) return;
        if (CanHit(enemy))
        {
            StopApproach();
            TryAttack(enemy);
        }
        else
        {
            Approach(enemy.transform, roomId, findFiringPosition);
        }
    }

    private bool CanHit(Xenops enemy) => CanHitTarget(enemy.transform);

    internal bool CanHitTarget(Transform target) =>
        IsRangedWeapon
            ? Vector2.Distance(transform.position, target.position) <= GetAttackRange() && HasClearLine(target)
            : CombatTargeting.CanReachInMelee(transform.position, target.position, GetAttackRange());

    #region 자율 대응 — 반격 / 회피

    private void TickThreatResponse(float dt)
    {
        if (!CanRespondToThreat())
        {
            if (respondingToThreat) EndThreatResponse();
            return;
        }

        attackTimer -= dt;
        threatScanTimer -= dt;
        if (threatScanTimer <= 0f)
        {
            threatScanTimer = Cfg != null ? Cfg.targetScanInterval : 0.5f;
            EvaluateThreat();
        }
        if (respondingToThreat && threatXenops != null) UpdateAim(dt);
    }

    /// <summary>스스로 대응할 수 있는 상태인지 — 쓰러짐·정신 이상·소생(동료를 옮기는 중)은 제외</summary>
    private bool CanRespondToThreat()
    {
        if (employee.IsIncapacitated || TryGetComponent<DisguisedEmployee>(out _)) return false; // 위장체는 스스로 대응하지 않는다
        var state = employee.State;
        if (state == EmployeeState.MentalBreak || state == EmployeeState.Drafted) return false;
        var work = employee.GetComponent<EmployeeWork>();
        // 동료를 살리는 중이면 끝까지 한다 (내려놓으면 동료가 죽는다)
        if (work != null && work.HasAssignedWork && work.CurrentWork == WorkType.Treatment) return false;
        return true;
    }

    private void EvaluateThreat()
    {
        float radius = ThreatRadius + (respondingToThreat ? THREAT_RELEASE_MARGIN : 0f);
        if (!FindThreat(radius, out var xen, out var emp))
        {
            if (!respondingToThreat) return;
            // 엄폐물 뒤로 잠깐 숨거나 반경 가장자리를 오가는 적 때문에 일↔대응을 반복하지 않게:
            // 일정 시간 안 보이고, 피하는 이동도 끝났을 때만 하던 일로 돌아간다
            threatLostTime += Cfg != null ? Cfg.targetScanInterval : 0.5f;
            if (threatLostTime >= THREAT_LOST_GRACE && !evading) EndThreatResponse();
            return;
        }
        threatLostTime = 0f;

        if (!respondingToThreat) BeginThreatResponse();
        if (threatXenops != xen || threatEmployee != emp)
        {
            StopApproach();
            approachRetryAt = 0f;
        }
        threatXenops = xen;
        threatEmployee = emp;
        Transform threat = xen != null ? xen.transform : emp.transform;

        if (ThreatResponse == ThreatResponse.Evade) Evade(threat.position);
        else if (xen != null) Engage(xen);
        else CounterEmployee(emp);
    }

    /// <summary>
    /// 반경 안에서 보이는(지형·닫힌 문에 가리지 않은) 가장 가까운 위협.
    /// 적대 침식체(침식된 인간 포함)와, 동료 공격·광란 중인 직원.
    /// </summary>
    private bool FindThreat(float radius, out Xenops xen, out Employee emp)
    {
        xen = null;
        emp = null;
        float best = radius;

        var hostiles = XenopsManager.instance?.GetXenopsByType(XenopsType.Hostile);
        if (hostiles != null)
            foreach (var enemy in hostiles)
            {
                if (!IsHostile(enemy)) continue;
                float d = Vector2.Distance(transform.position, enemy.transform.position);
                if (d > best || !HasClearLine(enemy.transform)) continue;
                best = d;
                xen = enemy;
            }

        var all = EmployeeManager.instance?.AllEmployees;
        if (all != null)
            foreach (var other in all)
            {
                if (!IsHostileEmployee(other)) continue;
                float d = Vector2.Distance(transform.position, other.transform.position);
                if (d > best || !HasClearLine(other.transform)) continue;
                best = d;
                emp = other;
                xen = null;
            }

        return xen != null || emp != null;
    }

    private bool IsHostileEmployee(Employee other) =>
        other != null && other != employee && !other.IsIncapacitated &&
        other.State == EmployeeState.MentalBreak &&
        other.GetComponent<EmployeeMental>()?.IsAttackingColleagues == true;

    private void BeginThreatResponse()
    {
        respondingToThreat = true;
        threatLostTime = 0f;
        evading = false;
        evadeRetryAt = 0f;
        approachRetryAt = 0f;
        // 하던 일·휴식·식사를 내려놓는다 (자다가도 깬다)
        var ai = employee.GetComponent<EmployeeAI>();
        if (ai != null) ai.InterruptForThreat();
        else employee.CancelWork();
        movement?.StopMoving();
        if (employee.State != EmployeeState.Idle) employee.SetState(EmployeeState.Idle);
        Debug.Log($"[Combat] {employee.DisplayName}: 적 접근 — {(ThreatResponse == ThreatResponse.Evade ? "회피" : "반격")}");
    }

    /// <summary>위협이 사라졌다 — 하던 일(스케줄)로 돌아간다</summary>
    private void EndThreatResponse()
    {
        respondingToThreat = false;
        threatXenops = null;
        threatEmployee = null;
        target = null;
        aimTarget = null;
        aimTimer = 0f;
        StopApproach();
        if (evading) movement?.StopMoving();
        evading = false;
        if (employee.IsIncapacitated || employee.State == EmployeeState.MentalBreak ||
            employee.State == EmployeeState.Drafted) return;
        if (employee.State == EmployeeState.Moving) employee.SetState(EmployeeState.Idle);
        employee.GetComponent<EmployeeAI>()?.ForceReevaluate();
    }

    /// <summary>동료를 공격하는 직원에게 반격 — 쓰러지면(제압) 더 때리지 않는다. 이후는 일반 소생 흐름.</summary>
    private void CounterEmployee(Employee enemy)
    {
        SetTarget(null);
        if (!CanHitTarget(enemy.transform))
        {
            Approach(enemy.transform, null);
            return;
        }
        StopApproach();
        if (attackTimer > 0f) return;
        attackTimer = GetAttackInterval();

        float distance = Vector2.Distance(transform.position, enemy.transform.position);
        bool hit = Random.value <= GetAccuracy(distance);
        GainCombatExp(hit);
        if (IsRangedWeapon && !FireRangedShot(enemy.transform, hit)) hit = false;
        equipment?.NotifyAttackPerformed();
        if (!hit) return;

        var weapon = Weapon;
        enemy.TakeDamage(GetAttackDamage() * (weapon != null ? weapon.RangeDamageMultiplier(distance) : 1f));
    }

    /// <summary>위협 반대쪽으로 EVADE_DISTANCE 이상 떨어진, 설 수 있고 갈 수 있는 칸으로 피한다</summary>
    private void Evade(Vector3 threatPos)
    {
        if (movement == null) return;
        float current = Vector2.Distance(transform.position, threatPos);
        if (evading && movement.IsMoving) return;
        if (current >= EVADE_DISTANCE || Time.time < evadeRetryAt) return;

        var pf = movement.Pathfinder;
        Vector2Int foot = movement.GetFootTile();
        int dir = transform.position.x >= threatPos.x ? 1 : -1;
        if (Mathf.Approximately(transform.position.x, threatPos.x)) dir = Random.value < 0.5f ? 1 : -1;

        foreach (int sign in new[] { dir, -dir })
            for (int dx = Mathf.CeilToInt(EVADE_DISTANCE); dx >= 3; dx -= 2)
                for (int dy = 0; dy <= 8; dy++)
                    foreach (int sy in new[] { 1, -1 })
                    {
                        var cell = new Vector2Int(foot.x + sign * dx, foot.y + sy * dy);
                        if (pf == null || !pf.IsValidPosition(cell)) continue;
                        Vector3 dest = new Vector3(cell.x + 0.5f, cell.y, 0f);
                        if (Vector2.Distance(dest, threatPos) <= current + 2f) continue;
                        if (!movement.CanReachExactTile(cell)) continue;

                        evading = true;
                        employee.SetState(EmployeeState.Moving);
                        movement.MoveTo(dest,
                            onComplete: () => { evading = false; if (employee.State == EmployeeState.Moving) employee.SetState(EmployeeState.Idle); },
                            onFailed: () => { evading = false; evadeRetryAt = Time.time + APPROACH_RETRY_DELAY; if (employee.State == EmployeeState.Moving) employee.SetState(EmployeeState.Idle); });
                        return;
                    }

        evadeRetryAt = Time.time + APPROACH_RETRY_DELAY; // 피할 곳이 없다 — 잠시 뒤 다시
    }

    #endregion

    private Xenops FindTarget(Room room, out bool hasHostiles, bool whileApproaching = false)
    {
        hasHostiles = false;
        var hostiles = XenopsManager.instance?.GetXenopsByType(XenopsType.Hostile);
        if (hostiles == null) return null;

        Xenops attackable = null, approachable = null;
        float attackDistance = float.PositiveInfinity, approachDistance = float.PositiveInfinity;
        bool canSwitchToChase = whileApproaching && !IsRangedWeapon;
        if (canSwitchToChase)
        {
            moveChaseCandidates.RemoveWhere(enemy => !IsHostile(enemy) ||
                Vector2.Distance(transform.position, enemy.transform.position) > MELEE_CHASE_RANGE);
            if (IsHostile(target) &&
                Vector2.Distance(transform.position, target.transform.position) <= MELEE_CHASE_RANGE)
                moveChaseCandidates.Add(target);
        }
        else if (!whileApproaching)
            moveChaseCandidates.Clear();

        foreach (var enemy in hostiles)
        {
            if (!IsHostile(enemy)) continue;
            Vector2Int cell = Vector2Int.FloorToInt(enemy.transform.position);
            if (room != null && RoomManager.instance.GetRoom(cell) != room) continue;
            hasHostiles = true;

            float distance = Vector2.Distance(transform.position, enemy.transform.position);
            if (distance < attackDistance && CanHit(enemy))
            {
                attackable = enemy;
                attackDistance = distance;
            }
            else if (attackable == null && room != null && distance < approachDistance &&
                     (whileApproaching
                         ? canSwitchToChase && enemy != target && distance <= MELEE_CHASE_RANGE &&
                           !moveChaseCandidates.Contains(enemy)
                         : movement.CanReachExactTile(cell, new PathOptions { allowedRoomId = room.Id })))
            {
                approachable = enemy;
                approachDistance = distance;
            }
        }
        if (whileApproaching && attackable == null && approachable != null)
        {
            moveChaseCandidates.Add(approachable);
            var cell = Vector2Int.FloorToInt(approachable.transform.position);
            if (!movement.CanReachExactTile(cell, new PathOptions { allowedRoomId = room.Id })) return null;
        }
        return attackable ?? approachable;
    }

    #region 전투 능력치 계산 — 기본값은 무기, 조정은 숙련·특성

    /// <summary>현재 장착 무기 (없으면 null = 맨손).</summary>
    private EquipmentData Weapon
        => equipment != null ? equipment.GetItemInSlot(EquipmentSlot.Weapon) : null;

    /// <summary>현재 무기에 대응하는 숙련 종류. 맨손은 근접.</summary>
    private CombatSkillType CurrentSkill
    {
        get
        {
            var w = Weapon;
            return CombatAptitude.FromWeaponClass(w != null ? w.weaponClass : WeaponClass.Melee);
        }
    }

    /// <summary>현재 무기 숙련 레벨 (1~10).</summary>
    private int CurrentSkillLevel
        => growth != null ? growth.GetCombatLevel(CurrentSkill) : 1;

    /// <summary>
    /// 숙련 레벨을 배율로 환산합니다. Lv.1 = 1.0배, Lv.MAX = (1 + bonusAtMax)배.
    /// 항목(데미지·명중률·공격속도)마다 다른 계수를 쓸 수 있습니다.
    /// </summary>
    private static float SkillFactor(int level, float bonusAtMax)
    {
        int max = CombatAptitude.MAX_LEVEL;
        if (max <= 1) return 1f;

        float t = Mathf.Clamp01((level - 1f) / (max - 1f));
        return 1f + bonusAtMax * t;
    }

    /// <summary>공격 사거리 = 무기 사거리 + 특성 가감.</summary>
    /// <remarks>침식 이상 행동(건물·동료 공격)도 같은 수치를 쓰도록 공개되어 있다.</remarks>
    public float GetAttackRange()
    {
        var w = Weapon;
        float baseRange = w != null ? w.attackRange : (Cfg != null ? Cfg.unarmedRange : 1.5f);
        float traitBonus = stats != null ? stats.CachedAttackRangeBonus : 0f;
        return Mathf.Max(0.5f, baseRange + traitBonus);
    }

    /// <summary>공격 간격 = 무기 간격 ÷ 숙련 배율 × 특성 배율. 짧을수록 빠름.</summary>
    /// <remarks>침식 이상 행동(건물·동료 공격)도 같은 수치를 쓰도록 공개되어 있다.</remarks>
    public float GetAttackInterval()
    {
        var w = Weapon;
        float baseInterval = w != null ? w.attackInterval : (Cfg != null ? Cfg.unarmedInterval : 1.2f);

        float speedFactor = SkillFactor(CurrentSkillLevel,
            Cfg != null ? Cfg.attackSpeedBonusAtMaxLevel : 0.5f);
        float traitMult = stats != null ? stats.GetAttackIntervalMult(IsRangedWeapon) : 1f;

        return Mathf.Max(0.05f, baseInterval / Mathf.Max(0.01f, speedFactor) * traitMult);
    }

    /// <summary>데미지 = 무기 데미지 × 숙련 배율 × 특성 배율 × (1 + 특성 가산%) × (1 + 연구 보너스).</summary>
    /// <remarks>침식 이상 행동(건물·동료 공격)도 같은 수치를 쓰도록 공개되어 있다.</remarks>
    public float GetAttackDamage()
    {
        var w = Weapon;
        var wInst = w != null && equipment != null ? equipment.GetInstanceInSlot(EquipmentSlot.Weapon) : null;
        float baseDamage = w != null ? w.Damage * (wInst != null ? wInst.QualityMultiplier : 1f) : (Cfg != null ? Cfg.unarmedDamage : 3f);

        // 무기가 아닌 장비(장갑·반지 등)의 데미지 가산
        if (equipment != null) baseDamage += equipment.GetTotalDamageBonus();

        float skillFactor = SkillFactor(CurrentSkillLevel,
            Cfg != null ? Cfg.damageBonusAtMaxLevel : 0.5f);

        float traitMult = 1f;
        if (stats != null)
        {
            traitMult = CurrentSkill == CombatSkillType.Ranged
                ? stats.CachedRangedDamageMult
                : stats.CachedMeleeDamageMult;
            traitMult *= 1f + stats.GetTraitDamageModifier();
        }

        var rt = ResearchTreeManager.instance;
        float researchBonus = rt != null ? rt.GetStatBonus(ResearchStatType.EmployeeAttackPowerBonus) : 0f;

        return Mathf.Max(0f, baseDamage * skillFactor * traitMult * (1f + researchBonus));
    }

    /// <summary>
    /// 명중률 = 무기 명중률 × 숙련 배율 × 특성 배율 (× 사격이면 거리 감쇠) — 0~1 클램프.
    /// 거리 감쇠: 붙어 있으면 1, 사거리 끝에서 CombatConfig.rangedAccuracyAtMaxRange.
    /// </summary>
    public float GetAccuracy(float distance = 0f)
    {
        var w = Weapon;
        float baseAccuracy = w != null ? w.accuracy : (Cfg != null ? Cfg.unarmedAccuracy : 0.8f);

        float skillFactor = SkillFactor(CurrentSkillLevel,
            Cfg != null ? Cfg.accuracyBonusAtMaxLevel : 0.5f);
        bool ranged = IsRangedWeapon;
        float traitMult = stats != null ? stats.GetAccuracyMult(ranged) : 1f;

        float falloff = 1f;
        if (ranged)
        {
            float t = Mathf.Clamp01(distance / Mathf.Max(0.5f, GetAttackRange()));
            falloff = Mathf.Lerp(1f, Cfg != null ? Cfg.rangedAccuracyAtMaxRange : 0.75f, t);
        }

        return Mathf.Clamp01(baseAccuracy * skillFactor * traitMult * falloff);
    }

    /// <summary>원거리 무기를 들고 있는지 (맨손은 근접)</summary>
    private bool IsRangedWeapon
    {
        get { var w = Weapon; return w != null && w.weaponClass == WeaponClass.Ranged; }
    }

    /// <summary>조준 시간 = 무기 조준 시간 × 특성 배율 (총기광 0.5). 근접은 0</summary>
    public float GetAimTime()
    {
        var w = Weapon;
        if (w == null || w.weaponClass != WeaponClass.Ranged) return 0f;
        return Mathf.Max(0f, w.aimTime * (stats != null ? stats.CachedAimTimeMult : 1f));
    }

    /// <summary>관통력 = 무기 관통력 + 특성 가산 (0~1 클램프).</summary>
    private float GetPenetration()
    {
        var w = Weapon;
        float basePen = w != null ? w.penetration : 0f;
        float traitBonus = stats != null ? stats.CachedPenetrationBonus : 0f;
        return Mathf.Clamp01(basePen + traitBonus);
    }

    #endregion

    #region 공격 및 접근

    private void TryAttack(Xenops victim)
    {
        if (NonViolent) return;
        if (attackTimer > 0f) return;

        // 사격은 먼저 조준한다 — 조준이 끝나면 UpdateAim이 쏜다
        if (GetAimTime() > 0f)
        {
            if (aimTarget != victim) { aimTarget = victim; aimTimer = 0f; }
            return;
        }

        PerformAttack(victim);
    }

    /// <summary>
    /// 조준 진행 — 대상이 죽거나 사거리를 벗어나거나 사수가 움직이면 조준이 풀린다.
    /// 조준 도중 사선이 막혔으면 발사하지 않는다.
    /// 다 차면 쏘고, 다음 사격은 공격 간격 뒤 다시 조준부터.
    /// </summary>
    private void UpdateAim(float dt)
    {
        if (aimTarget == null) return;

        var h = aimTarget.GetComponent<XenopsHealth>();
        bool lost = !IsHostile(aimTarget) || h == null || h.IsDead
                    || aimTarget != target
                    || Vector2.Distance(transform.position, aimTarget.transform.position) > GetAttackRange()
                    || (movement != null && movement.IsMoving)
                    || GetAimTime() <= 0f;
        if (lost) { aimTarget = null; aimTimer = 0f; return; }

        aimTimer += dt;
        if (aimTimer < GetAimTime()) return;

        var victim = aimTarget;
        aimTarget = null;
        aimTimer = 0f;
        if (!HasClearLine(victim.transform)) return;
        PerformAttack(victim);
    }

    private void PerformAttack(Xenops victim)
    {
        attackTimer = GetAttackInterval();

        var health = victim.GetComponent<XenopsHealth>();
        if (health == null || health.IsDead) { target = null; return; }

        bool ranged = IsRangedWeapon;
        if (!ranged && !CanHit(victim)) { target = null; return; }

        // 명중 판정 — 빗나가면 데미지 0. 근접은 헛치고, 사격은 탄이 대상 옆으로 지나간다.
        float distance = Vector2.Distance(transform.position, victim.transform.position);
        bool hitSuccess = Random.value <= GetAccuracy(distance);
        var weapon = Weapon;
        float damage = hitSuccess ? GetAttackDamage() * (weapon != null ? weapon.RangeDamageMultiplier(distance) : 1f) : 0f;

        GainCombatExp(hitSuccess);

        // 원거리: 발사 순간 즉시 판정 — 지형·닫힌 문에 막히면 빗나간다 (투사체 없음, 탄도선만)
        if (ranged && !FireRangedShot(victim, hitSuccess))
        {
            if (hitSuccess) Debug.Log($"[Combat] {employee.DisplayName}: 사선이 막혀 빗나감");
            hitSuccess = false;
        }

        equipment?.NotifyAttackPerformed();               // 무기 내구도 소모

        if (!hitSuccess)
        {
            Debug.Log($"[Combat] {employee.DisplayName}: 공격이 빗나감");
            return;
        }

        health.TakeDamage(damage, GetPenetration(), employee);
        equipment?.TriggerAbilities(AbilityTriggerType.OnHit);

        if (health.IsDead) target = null;
    }

    /// <summary>공격 결과에 따라 전투 숙련 경험치를 지급합니다.</summary>
    private void GainCombatExp(bool hitSuccess)
    {
        if (growth == null) return;

        var cfg = Cfg;
        int exp = hitSuccess
            ? (cfg != null ? cfg.expPerHit : 3)
            : (cfg != null ? cfg.expPerMiss : 1);

        if (exp > 0) growth.GainCombatExperience(CurrentSkill, exp);
    }

    /// <summary>몸 높이에서 대상 몸 가운데까지 지형·건설물(바닥·벽·천장·닫힌 문)이 가로막지 않는지</summary>
    private bool HasClearLine(Transform target) =>
        !RangedShot.IsBlocked(EyePoint(), AimPointOf(target), out _);

    private Vector2 EyePoint() => transform.position + new Vector3(0f, 0.3f, 0f);

    private static Vector2 AimPointOf(Transform target)
    {
        var col = target.GetComponent<Collider2D>();
        return col != null ? (Vector2)col.bounds.center : (Vector2)target.position;
    }

    /// <summary>
    /// 원거리 사격 — 탄도선을 그리고, 대상까지 사선이 열려 있으면 true.
    /// 빗나간 사격은 대상 옆으로 비껴 간 선을 그린다 (피해 없음).
    /// </summary>
    private bool FireRangedShot(Xenops victim, bool hitSuccess) => FireRangedShot(victim.transform, hitSuccess);

    private bool FireRangedShot(Transform victim, bool hitSuccess)
    {
        // 발밑 타일 칸이 아니라 몸 높이에서 쏜다
        Vector2 origin = EyePoint();
        Vector2 aim = AimPointOf(victim);
        var color = new Color(1f, 0.92f, 0.6f, 0.9f);

        if (RangedShot.IsBlocked(origin, aim, out var blockPoint))
        {
            RangedShot.DrawTracer(origin, blockPoint, color);
            return false;
        }
        if (!hitSuccess)
        {
            Vector2 dir = RangedShot.MissDirection(aim - origin);
            Vector2 end = origin + dir.normalized * (Vector2.Distance(origin, aim) + 1.5f);
            if (RangedShot.IsBlocked(origin, end, out var missBlock)) end = missBlock;
            RangedShot.DrawTracer(origin, end, color);
            return true;
        }
        RangedShot.DrawTracer(origin, aim, color);
        return true;
    }

    private void Approach(Transform enemy, int? roomId, bool findFiringPosition = false)
    {
        if (movement == null || movingToTarget || Time.time < approachRetryAt) return;

        var options = new PathOptions { allowedRoomId = roomId };
        Vector3 destination = enemy.position;
        if (findFiringPosition && !TryFindFiringPosition(enemy, options, out destination))
        {
            approachRetryAt = Time.time + APPROACH_RETRY_DELAY;
            return;
        }

        void OnComplete() => movingToTarget = false;
        void OnFailed()
        {
            movingToTarget = false;
            approachRetryAt = Time.time + APPROACH_RETRY_DELAY;
        }

        movingToTarget = true;
        if (findFiringPosition)
            movement.MoveToExactTile(destination, options, OnComplete, OnFailed);
        else
            movement.MoveTo(destination, options, OnComplete, OnFailed);
    }

    private bool TryFindFiringPosition(Transform enemy, PathOptions options, out Vector3 destination)
    {
        float range = GetAttackRange();
        Vector2 enemyPosition = enemy.position;
        Vector2 aimPoint = AimPointOf(enemy);
        Vector2 origin = transform.position;
        var candidates = new List<Vector2Int>();
        for (int y = Mathf.CeilToInt(enemyPosition.y - range); y <= Mathf.FloorToInt(enemyPosition.y + range); y++)
        for (int x = Mathf.CeilToInt(enemyPosition.x - range - 0.5f); x <= Mathf.FloorToInt(enemyPosition.x + range - 0.5f); x++)
        {
            var cell = new Vector2Int(x, y);
            if (movement.Pathfinder?.IsValidPosition(cell) != true) continue;
            var position = new Vector2(x + 0.5f, y);
            if ((position - enemyPosition).sqrMagnitude > range * range ||
                RangedShot.IsBlocked(position + Vector2.up * 0.3f, aimPoint, out _)) continue;
            candidates.Add(cell);
        }

        candidates.Sort((a, b) =>
            (new Vector2(a.x + 0.5f, a.y) - origin).sqrMagnitude.CompareTo(
                (new Vector2(b.x + 0.5f, b.y) - origin).sqrMagnitude));
        foreach (var cell in candidates)
        {
            if (!movement.CanReachExactTile(cell, options)) continue;
            destination = new Vector3(cell.x + 0.5f, cell.y, 0f);
            return true;
        }

        destination = default;
        return false;
    }

    private void StopApproach()
    {
        if (movingToTarget && movement != null)
        {
            movement.StopMoving();
            movingToTarget = false;
        }
    }

    #endregion

    #region 저장/로드

    /// <summary>EmployeeSaveData에 전투 태세를 기록합니다.</summary>
    public void PopulateSaveData(EmployeeSaveData data)
    {
        data.combatStance = (int)stance;
        data.combatRoomX = occupiedRoomCell.x;
        data.combatRoomY = occupiedRoomCell.y;
        data.combatTargetId = orderedTarget != null ? orderedTarget.InstanceId : restoredTargetId;
        data.threatResponse = (int)threatResponse;
    }

    public void RestoreFromSaveData(EmployeeSaveData data)
    {
        stance = data.combatStance == (int)CombatStance.Occupy ? CombatStance.Occupy :
            data.combatStance == (int)CombatStance.Guard ? CombatStance.Guard : CombatStance.None;
        occupiedRoomCell = new Vector2Int(data.combatRoomX, data.combatRoomY);
        restoredTargetId = data.combatTargetId;
        threatResponse = data.threatResponse == (int)ThreatResponse.Evade ? ThreatResponse.Evade : ThreatResponse.Counter;
    }

    #endregion
}
