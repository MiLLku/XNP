using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 적이 추적·공격할 대상 종류. ErosionShooterBehavior 인스펙터에서 설정합니다.
/// [Flags]라 복수 선택이 가능합니다 (예: 직원 + 건설물 동시 추적).
/// </summary>
[System.Flags]
public enum TrackTargetType
{
    None     = 0,
    /// <summary>직원</summary>
    Employee = 1 << 0,
    /// <summary>건설물</summary>
    Building = 1 << 1,
}

/// <summary>
/// 침식 투사체 발사형 적 행동 컴포넌트 (IXenopsBehavior 구현).
///
/// 동작:
///   1. 가장 가까운 공격 대상(직원/건설물)을 주기적으로 선정해 그쪽으로 전진
///   2. 박스 사정거리(좌우 attackRangeX·상하 attackRangeY) 안 + 시야 확보 시 정지 후 발사
///   3. 진행 경로에 넘을 수 없는 벽이 사정거리 안에 들어오면, 부딪히기 전에 멈춰서
///      그 벽을 공격해 파괴한다 (지형 타일·건설물 모두 파괴)
///   4. 수직 장애물은 최대 3칸까지 도약 돌파 (비행·사다리 불가)
///   5. 일정 시간 어떤 공격도 못 하면 대상을 '도달 불가'로 일시 제외하고 다음 대상으로 전환
///   6. 범위 침식 오라는 HostileErosionAura가 독립적으로 처리
///
/// 필요 컴포넌트 (프리팹):
///   Xenops, XenopsHealth, HostileErosionAura, Rigidbody2D, CircleCollider2D
///   ErosionShooterData SO (xenopsType = Hostile)
/// </summary>
[RequireComponent(typeof(Xenops))]
[RequireComponent(typeof(Rigidbody2D))]
[RequireComponent(typeof(HostileErosionAura))]
public class ErosionShooterBehavior : MonoBehaviour, IXenopsBehavior, IWeaponWielder
{
    // ─── 인스펙터 설정 ────────────────────────────
    [Header("추적 설정")]
    [Tooltip("이 적이 추적·공격할 대상 종류 (복수 선택 가능)")]
    [SerializeField] private TrackTargetType trackingTargets = TrackTargetType.Building;

    [Header("공격 사정거리 (박스)")]
    [Tooltip("좌우(가로) 사정거리 — 칸 수")]
    [SerializeField] private float attackRangeX = 4f;
    [Tooltip("상하(세로) 사정거리 — 칸 수")]
    [SerializeField] private float attackRangeY = 3f;

    [Header("디버그")]
    [Tooltip("AI 동작 디버그 로그 출력 (1초 간격)")]
    [SerializeField] private bool debugLog = true;

    // ─── IXenopsBehavior ──────────────────────────
    public XenopsType BehaviorType => XenopsType.Hostile;
    public bool IsActive => _isActive;

    // ─── 컴포넌트 참조 ───────────────────────────
    private Xenops             _xenops;
    private ErosionShooterData _data;
    private EnemyNavigator _nav;

    /// <summary>방해 습격 소속 — 장치 우선 조준을 하지 않는다</summary>
    private Rigidbody2D        _rb;
    private Animator           _animator;
    private SpriteRenderer     _sr;
    private CircleCollider2D   _collider;
    private bool               _isActive;

    // ─── 애니메이터 파라미터 해시 ────────────────
    private static readonly int AnimAttack = Animator.StringToHash("Attack");

    // ─── 캐시된 스탯 ────────────────────────────
    private float _moveSpeed;
    private float _attackInterval;
    private float _projectileSpeed;
    private float _projectileLifetime;
    private float _erosionOnHit;
    private float _healthDamageOnHit;
    private float _unreachableTimeout;

    // ─── 타겟 시스템 ─────────────────────────────
    /// <summary>현재 공격 대상 (Employee 또는 Building)</summary>
    private Component _lockedTarget;

    /// <summary>현재 타겟 교전 경과 시간 — 발사 성공 시 0으로 리셋</summary>
    private float _engageTimer;

    /// <summary>재타겟 주기 타이머</summary>
    private float _retargetTimer;

    /// <summary>'도달 불가' 판정된 대상의 제외 만료 시각 (Time.time 기준)</summary>
    private readonly Dictionary<Component, float> _blacklist = new Dictionary<Component, float>();

    private const float RETARGET_INTERVAL  = 0.5f;
    private const float BLACKLIST_DURATION = 8f;

    // ─── 런타임 ──────────────────────────────────
    private float _cooldownTimer;
    private float _aimTimer;   // 조준 진행 — 사거리·시야를 벗어나면 0으로
    private float _debugLogTimer;
    private const float DEBUG_LOG_INTERVAL = 1f;

    // ─── 높이 이동 (수직 최대 3칸 돌파) ───────────
    /// <summary>넘을 수 있는 최대 수직 높이 (타일)</summary>
    private const int MAX_STEP_HEIGHT = 3;
    private float _gravity;
    private float _stepUpCooldown;
    private const float STEP_UP_COOLDOWN = 0.4f;

    /// <summary>TryStepUp 결과 — 장애물없음 / 도약함 / 가로막힘(4칸+·천장) / 처리불가(쿨다운·공중)</summary>
    private enum StepResult { NoObstacle, Stepped, Blocked, Busy }

    // 침식된 인간 — 무기 값 (Start 전에 오면 Start 뒤에 적용)
    private bool _weaponSet;
    private float _wDamage, _wInterval, _wRange, _wMoveMult = 1f;

    public void ApplyWeapon(float damage, float interval, float range, float moveMult)
    {
        _weaponSet = true;
        _wDamage = damage; _wInterval = interval; _wRange = range; _wMoveMult = moveMult;
        ApplyWeaponNow();
    }

    private void ApplyWeaponNow()
    {
        if (!_weaponSet || _data == null) return;
        _healthDamageOnHit = _wDamage;
        _attackInterval = Mathf.Max(0.1f, _wInterval);
        attackRangeX = _wRange;
        _moveSpeed = _data.hostileStats.moveSpeed * _wMoveMult;
    }

    // ─────────────────────────────────────────────
    #region 초기화

    private void Awake()
    {
        _xenops   = GetComponent<Xenops>();
        _rb       = GetComponent<Rigidbody2D>();
        _nav      = GetComponent<EnemyNavigator>() ?? gameObject.AddComponent<EnemyNavigator>();
        _nav.CanRaidAttackFrom = CanRaidAttackFrom;
        _nav.UsesRangedAttacks = true;
        _animator = GetComponent<Animator>();
        _sr       = GetComponent<SpriteRenderer>();
        _collider = GetComponent<CircleCollider2D>();
    }

    private void Start()
    {
        _data = _xenops?.Data as ErosionShooterData;

        if (debugLog)
            Debug.Log($"[ErosionShooter:{name}] Start — xenops={(_xenops != null)}, " +
                      $"xenopsData={(_xenops != null && _xenops.Data != null ? _xenops.Data.GetType().Name : "NULL")}, " +
                      $"ErosionShooterData 캐스트={(_data != null)}");

        if (_data == null)
        {
            Debug.LogError($"[ErosionShooterBehavior] {name}: ErosionShooterData가 할당되지 않았습니다.");
            enabled = false;
            return;
        }
        // 데이터에 추적 대상이 따로 정해져 있으면 프리팹 설정보다 우선 (변이체: 직원·건물 중 가장 가까운 것)
        if (_data.trackingOverride != TrackTargetType.None) trackingTargets = _data.trackingOverride;

        // 스탯 캐시
        var s           = _data.hostileStats;
        _moveSpeed      = s.moveSpeed;
        _attackInterval = s.attackSpeed > 0f ? 1f / s.attackSpeed : 2f;

        _projectileSpeed    = _data.projectileSpeed;
        _projectileLifetime = _data.projectileLifetime;
        _erosionOnHit       = _data.erosionOnHit;
        _healthDamageOnHit  = _data.healthDamageOnHit;

        ApplyWeaponNow();

        // 도달 불가 판정 시간 — 공격 간격의 3배 또는 최소 5초
        _unreachableTimeout = Mathf.Max(5f, _attackInterval * 3f);

        // 높이 이동용 중력 캐시 (도약 속도는 돌파 높이별로 계산)
        _gravity = Mathf.Abs(Physics2D.gravity.y) * _rb.gravityScale;

        // ── OnStateChanged 구독으로 활성화 자동 처리 ──
        _xenops.OnStateChanged += HandleXenopsStateChanged;

        // 이미 Active 상태로 스폰된 경우 (저장 데이터 복원 등)
        if (_xenops.State == XenopsState.Active)
            OnActivated();

        if (debugLog)
            Debug.Log($"[ErosionShooter:{name}] Start 완료 — isActive={_isActive}, " +
                      $"moveSpeed={_moveSpeed}, 사정거리=({attackRangeX}x{attackRangeY}), " +
                      $"건물피해(침식+체력)={_erosionOnHit + _healthDamageOnHit}, xenopsState={_xenops.State}");
    }

    private void OnDestroy()
    {
        if (_xenops != null)
            _xenops.OnStateChanged -= HandleXenopsStateChanged;
    }

    #endregion

    // ─────────────────────────────────────────────
    #region IXenopsBehavior

    public void OnActivated()
    {
        if (_isActive) return;
        _isActive = true;
        if (debugLog) Debug.Log($"[ErosionShooter:{name}] OnActivated → isActive=true");
    }

    public void OnDeactivated()
    {
        if (!_isActive) return;
        _isActive = false;
        _rb.linearVelocity = Vector2.zero;
        _lockedTarget = null;
        if (debugLog) Debug.Log($"[ErosionShooter:{name}] OnDeactivated → isActive=false");
    }

    public void UpdateBehavior() { }

    #endregion

    // ─────────────────────────────────────────────
    #region Xenops 상태 핸들러

    private void HandleXenopsStateChanged(XenopsState state)
    {
        if (state == XenopsState.Active)
            OnActivated();
        else if (_isActive)
            OnDeactivated();
    }

    #endregion

    // ─────────────────────────────────────────────
    #region AI 루프

    private void Update()
    {
        bool doLog = false;
        if (debugLog)
        {
            _debugLogTimer -= Time.deltaTime;
            if (_debugLogTimer <= 0f) { _debugLogTimer = DEBUG_LOG_INTERVAL; doLog = true; }
        }

        if (!_isActive)
        {
            if (doLog)
                Debug.Log($"[ErosionShooter:{name}] INACTIVE — Update 중단 " +
                          $"(xenopsState={(_xenops != null ? _xenops.State.ToString() : "?")}, enabled={enabled})");
            return;
        }
        if (_xenops != null && _xenops.State == XenopsState.Subdued)
        {
            if (doLog) Debug.Log($"[ErosionShooter:{name}] SUBDUED — Update 중단");
            return;
        }

        float dt = Time.deltaTime;
        _nav.Tick(dt);
        if (_stepUpCooldown > 0f) _stepUpCooldown -= dt;
        if (_cooldownTimer  > 0f) _cooldownTimer  -= dt;

        // ── 0. 미끼에 끌리는 중 — 쏘지 않고 미끼 쪽으로만 ──
        if (_nav.IsLured)
        {
            _lockedTarget = null;
            if (!_nav.Steer(_moveSpeed)) _rb.linearVelocity = new Vector2(0f, _rb.linearVelocity.y);
            return;
        }

        if (_nav.UsesLocalRaidTactics || _nav.HasPath)
        {
            UpdateLocalRaid(dt);
            return;
        }

        // ── 1. 타겟 선정 — 가장 가까운 공격 대상 (주기적 재평가) ──
        _retargetTimer -= dt;
        if (_lockedTarget == null || !IsTargetAlive(_lockedTarget) || _retargetTimer <= 0f)
        {
            AcquireNearestTarget();
            _retargetTimer = RETARGET_INTERVAL;
        }

        // ── 2. 타겟 없음 → 정지 ──
        if (_lockedTarget == null)
        {
            _rb.linearVelocity = new Vector2(0f, _rb.linearVelocity.y);
            if (doLog)
                Debug.Log($"[ErosionShooter:{name}] 타겟 없음 — 정지 " +
                          $"(employees={(EmployeeManager.instance != null ? EmployeeManager.instance.AllEmployees.Count.ToString() : "EmployeeManager=null")}, " +
                          $"mask={trackingTargets})");
            return;
        }

        // ── 3. 거리·시야 평가 (박스 사정거리) ──
        Vector2 myPos   = transform.position;
        Vector2 tgtPos  = AimPoint(_lockedTarget);
        float   dx      = Mathf.Abs(tgtPos.x - myPos.x);
        float   dy      = Mathf.Abs(tgtPos.y - myPos.y);
        bool    inRange = dx <= attackRangeX && dy <= attackRangeY;
        bool    los     = inRange && HasLineOfSight(_lockedTarget);

        _engageTimer += dt;

        if (doLog)
            Debug.Log($"[ErosionShooter:{name}] target={_lockedTarget.name}, dx={dx:F2}, dy={dy:F2}, " +
                      $"사정거리=({attackRangeX}x{attackRangeY}), inRange={inRange}, los={los}, " +
                      $"vel={_rb.linearVelocity}, pos={myPos}, engage={_engageTimer:F1}");

        if (inRange && los)
        {
            // ── 4a. 공격 — 정지 후 타겟에 발사 ──
            _rb.linearVelocity = new Vector2(0f, _rb.linearVelocity.y);
            if (_cooldownTimer <= 0f)
            {
                _aimTimer += dt;
                if (_aimTimer >= _data.rangedAimTime)
                {
                    _aimTimer = 0f;
                    FireProjectile(tgtPos, _data.RollRangedHit());
                }
            }
        }
        else
        {
            _aimTimer = 0f;
            // ── 4b. 이동 / 벽 공격 — 사거리 밖이거나 시야가 막힘 ──
            float dir = Mathf.Sign(tgtPos.x - myPos.x);
            if (Mathf.Approximately(dir, 0f))
                dir = (_sr != null && _sr.flipX) ? -1f : 1f; // 수직으로만 떨어진 경우

            var navWall = _nav.TargetBuilding;
            if (navWall != null && EnemyNavigator.DistanceToBuilding(myPos, navWall) <= attackRangeX && HasLineOfSight(navWall))
            {
                // 길을 막은 건물(닫힌 문·벽) → 멈춰서 쏜다. 가깝기만 하고 가려졌으면(위층 시설) 길을 따라 더 간다
                _rb.linearVelocity = new Vector2(0f, _rb.linearVelocity.y);
                if (_cooldownTimer <= 0f)
                    FireProjectile((Vector2)navWall.transform.position + new Vector2(0.5f, 0.5f));
                _engageTimer = 0f;
            }
            else if (_nav.Steer(_moveSpeed))
            {
                // 타일 경로를 따라 이동 (오르내림·사다리 포함)
            }
            else if (ScanBlockingWall(dir, out Vector2 wallPoint))
            {
                // 사정거리 안에 넘을 수 없는 벽 → 부딪히기 전에 정지하고 벽을 공격
                _rb.linearVelocity = new Vector2(0f, _rb.linearVelocity.y);
                if (_cooldownTimer <= 0f)
                {
                    FireProjectile(wallPoint);
                    if (doLog) Debug.Log($"[ErosionShooter:{name}] 가로막힌 벽 → 사거리에서 정지·공격 @ {wallPoint}");
                }
            }
            else
            {
                // 가까운 1~3칸 장애물은 도약 돌파, 그 외에는 타겟 쪽으로 전진
                StepResult step = TryStepUp(dir, doLog, out Vector2 stepWall);
                if (step == StepResult.Blocked)
                {
                    // 폴백 — 바로 앞 4칸+ 벽 (스캔이 못 잡은 근접 케이스) → 정지·공격
                    _rb.linearVelocity = new Vector2(0f, _rb.linearVelocity.y);
                    if (_cooldownTimer <= 0f)
                        FireProjectile(stepWall);
                }
                else
                {
                    _rb.linearVelocity = new Vector2(dir * _moveSpeed, _rb.linearVelocity.y);
                }
            }

            // ── 4c. 도달 불가 판정 — 일정 시간 아무 공격도 못하면 타겟 교체 ──
            if (_engageTimer >= _unreachableTimeout)
            {
                _blacklist[_lockedTarget] = Time.time + BLACKLIST_DURATION;
                if (debugLog)
                    Debug.Log($"[ErosionShooter:{name}] 도달 불가 → {_lockedTarget.name} 일시 제외, 재타겟");
                _lockedTarget = null;
                AcquireNearestTarget();
            }
        }

        // ── 5. 타겟 방향으로 스프라이트 정렬 ──
        if (_sr != null && _lockedTarget != null)
            _sr.flipX = _lockedTarget.transform.position.x < transform.position.x;
    }

    private void UpdateLocalRaid(float dt)
    {
        var target = (Component)_nav.TargetEmployee ?? _nav.TargetBuilding;
        if (_lockedTarget != target) _aimTimer = 0f;
        _lockedTarget = target;
        // 턱을 뛰어오르는 중에는 쏘지 않고 길을 마저 간다 — 공중에서만 보이는 대상을 조준하려고 멈추면
        // 조준이 끝나기 전에 떨어져, 습격이 끝나지 않고 제자리 도약만 되풀이했다
        bool jumping = _nav.HasPath && _rb.gravityScale > 0f && Mathf.Abs(_rb.linearVelocity.y) > 0.05f;
        if (jumping || !IsTargetAlive(target) || !CanRaidAttackFrom(transform.position, target))
        {
            _aimTimer = 0f;
            if (!_nav.Steer(_moveSpeed)) _rb.linearVelocity = new Vector2(0f, _rb.linearVelocity.y);
            return;
        }

        _rb.linearVelocity = new Vector2(0f, _rb.linearVelocity.y);
        var aim = RaidAimPoint(transform.position, target);
        if (_sr != null) _sr.flipX = aim.x < transform.position.x;
        if (_cooldownTimer > 0f) return;
        _aimTimer += dt;
        if (_aimTimer < _data.rangedAimTime) return;
        _aimTimer = 0f;
        FireProjectile(aim, _data.RollRangedHit(), target as Building);
    }

    /// <summary>
    /// 가장 가까운 공격 대상을 선정합니다.
    /// '도달 불가' 목록은 우선 제외하되, 모두 제외되면 그중 최근접을 사용해 계속 전진합니다.
    /// </summary>
    private void AcquireNearestTarget()
    {
        Component next = FindNearestTarget(excludeBlacklisted: true)
                      ?? FindNearestTarget(excludeBlacklisted: false);

        if (next != _lockedTarget)
        {
            if (debugLog)
                Debug.Log($"[ErosionShooter:{name}] 타겟 변경 → {(next != null ? next.name : "NULL")}");
            _lockedTarget = next;
            _engageTimer  = 0f;
        }
    }

    /// <summary>
    /// trackingTargets 마스크에 해당하는 가장 가까운 대상을 찾습니다.
    /// 직원은 방어 태세 어그로 가중 유효 거리(CombatTargeting)로 비교합니다.
    /// </summary>
    private Component FindNearestTarget(bool excludeBlacklisted)
    {
        Component nearest  = null;
        float     bestDist = float.MaxValue;
        Vector2   myPos    = transform.position;

        if ((trackingTargets & TrackTargetType.Employee) != 0 && EmployeeManager.instance != null)
        {
            foreach (var emp in EmployeeManager.instance.AllEmployees)
            {
                if (!CombatTargeting.IsTargetable(emp)) continue;
                if (excludeBlacklisted && IsBlacklisted(emp)) continue;
                float d = CombatTargeting.EffectiveDistance(myPos, emp);
                if (d < bestDist) { bestDist = d; nearest = emp; }
            }
        }
        if ((trackingTargets & TrackTargetType.Building) != 0)
        {
            var buildings = UnityEngine.Object.FindObjectsByType<Building>();
            foreach (var b in buildings)
            {
                // 부술 수 없는 건물(맵에 찍힌 바닥 등 데이터 없음·체력 0)을 노리면 영영 쏘며 습격이 끝나지 않는다 — EnemyNavigator와 같은 기준
                if (b == null || !b.CanTakeDamage) continue;
                if (excludeBlacklisted && IsBlacklisted(b)) continue;
                // 정화 가동 중인 장치는 가깝게 여겨 우선 노린다.
                float scale = PurificationThreat.TargetDistanceScale(b);
                float d = Vector2.Distance((Vector2)b.transform.position, myPos) * scale;
                if (d < bestDist) { bestDist = d; nearest = b; }
            }
        }
        return nearest;
    }

    /// <summary>대상이 '도달 불가'로 일시 제외 중인지 확인합니다 (만료 시 자동 정리).</summary>
    private bool IsBlacklisted(Component target)
    {
        if (!_blacklist.TryGetValue(target, out float expiry)) return false;
        if (Time.time >= expiry)
        {
            _blacklist.Remove(target);
            return false;
        }
        return true;
    }

    /// <summary>대상이 아직 유효한가 (직원: 생존, 건설물: 미파괴).</summary>
    private static bool IsTargetAlive(Component target)
    {
        if (target == null) return false;
        if (target is Employee emp) return !emp.IsIncapacitated;
        if (target is Building building) return building.CanTakeDamage;
        return true;
    }

    /// <summary>
    /// 지정 위치를 향해 침식 사격 (타겟·벽 공통) — 발사 순간 즉시 판정, 투사체 없음 (RangedShot).
    /// hit=false면 옆으로 비껴 쏜다. 사선 위 처음 닿는 직원·건물·지형이 맞는다.
    /// </summary>
    private void FireProjectile(Vector2 targetPos, bool hit = true, Building intendedBuilding = null)
    {
        // 공격 애니메이션 트리거 (이동→공격, 종료 후 자동 복귀)
        if (_animator != null)
            _animator.SetTrigger(AnimAttack);

        Vector2 origin = transform.position;
        Vector2 direction = (targetPos - origin).normalized;
        if (!hit) direction = RangedShot.MissDirection(direction);
        float mult = _xenops != null ? _xenops.StatMultiplier : 1f; // 초반 약화 배율 — 체력 피해에만
        float reach = Mathf.Max(attackRangeX, _projectileSpeed * _projectileLifetime);
        Vector2 end = RangedShot.FireErosionShot(_xenops, origin, direction, reach,
            _erosionOnHit, _healthDamageOnHit * mult, _erosionOnHit + _healthDamageOnHit * mult,
            hit ? intendedBuilding : null);
        RangedShot.DrawTracer(origin, end, new Color(0.75f, 0.35f, 1f, 0.9f));

        _cooldownTimer = _attackInterval;
        _engageTimer   = 0f; // 공격(타겟·벽) = 진행 중 → 도달 불가 타이머 리셋
    }

    #endregion

    // ─────────────────────────────────────────────
    #region 전방 벽 스캔

    /// <summary>
    /// 이동 방향 attackRangeX 칸 안에 '넘을 수 없는'(4칸 이상) 벽이 있으면 true.
    /// 부딪히기 전에 사정거리에서 멈춰 벽을 공격하기 위한 판정입니다.
    /// </summary>
    /// <param name="wallPoint">가로막은 벽의 충돌 지점 (공격 목표)</param>
    private bool ScanBlockingWall(float dir, out Vector2 wallPoint)
    {
        wallPoint = default;

        Vector2 center  = _rb.position;
        Vector2 forward = new Vector2(Mathf.Sign(dir), 0f);
        float   skin    = (_collider != null ? _collider.radius : 0.3f) + 0.05f;

        // 몸 높이 전방 — 사정거리(attackRangeX) 안의 솔리드 벽 탐지
        var bodyHit = Physics2D.Raycast(center + forward * skin, forward, attackRangeX);
        if (!IsSolidWall(bodyHit.collider)) return false;

        // 스텝 한계 위 — 같은 거리까지 막혀 있으면 4칸+ (도약으로 못 넘음)
        Vector2 highOrigin = new Vector2(center.x + forward.x * skin, center.y + MAX_STEP_HEIGHT + 0.5f);
        var highHit = Physics2D.Raycast(highOrigin, forward, bodyHit.distance + 0.5f);
        if (!IsSolidWall(highHit.collider)) return false; // 위쪽이 열림 → 넘을 수 있는 벽 → 통과 시도

        wallPoint = bodyHit.point;
        return true;
    }

    /// <summary>콜라이더가 솔리드 벽(지형·건설물)인지 — 트리거·자신·직원·제노프스는 제외.</summary>
    private bool IsSolidWall(Collider2D col)
    {
        if (col == null) return false;
        if (col.isTrigger) return false;
        if (col.gameObject == gameObject) return false;
        if (col.GetComponentInParent<Employee>() != null) return false;
        if (col.GetComponentInParent<Xenops>()   != null) return false;
        return true;
    }

    #endregion

    // ─────────────────────────────────────────────
    #region 높이 이동 (Step-Up, 최대 3칸)

    /// <summary>
    /// 이동 방향의 장애물을 평가하고, 넘을 수 있으면(1~3칸) 수직 도약합니다.
    /// - 장애물 없음/트리거/직원/제노프스 → NoObstacle
    /// - 1~3칸 장애물 + 천장 여유 → 도약 후 Stepped
    /// - 4칸 이상이거나 천장이 막힘 → Blocked (wallPoint에 벽 충돌 지점 반환)
    /// - 쿨다운/공중 → Busy
    /// </summary>
    /// <param name="wallPoint">결과가 Blocked일 때 가로막은 벽의 충돌 지점</param>
    private StepResult TryStepUp(float moveDir, bool log, out Vector2 wallPoint)
    {
        wallPoint = default;

        if (_stepUpCooldown > 0f)
        {
            if (log) Debug.Log($"[ErosionShooter:{name}] StepUp: 쿨다운 ({_stepUpCooldown:F2}s)");
            return StepResult.Busy;
        }
        // 수직 속도가 크면 이미 점프/낙하 중
        if (Mathf.Abs(_rb.linearVelocity.y) > 1.5f)
        {
            if (log) Debug.Log($"[ErosionShooter:{name}] StepUp: 공중/점프 중 (vel.y={_rb.linearVelocity.y:F2})");
            return StepResult.Busy;
        }

        Vector2 center  = _rb.position;
        Vector2 forward = new Vector2(Mathf.Sign(moveDir), 0f);

        // 레이는 자기 콜라이더 '밖'에서 시작한다.
        // (queriesStartInColliders=true 환경에서 _rb.position은 자기 콜라이더 내부라
        //  레이가 자기 자신을 거리 0으로 먼저 맞아 StepUp이 항상 중단됨)
        float   skin       = (_collider != null ? _collider.radius : 0.3f) + 0.05f;
        Vector2 wallOrigin = center + forward * skin;

        // ── 전방 장애물 확인 (중심 높이, 자기 콜라이더 밖에서 시작) ──
        var wallHit = Physics2D.Raycast(wallOrigin, forward, 0.75f);
        if (wallHit.collider == null)                          return StepResult.NoObstacle;
        if (wallHit.collider.isTrigger)                        return StepResult.NoObstacle;
        if (wallHit.collider.gameObject == gameObject)         return StepResult.NoObstacle;
        if (wallHit.collider.GetComponent<Employee>() != null) return StepResult.NoObstacle;
        if (wallHit.collider.GetComponent<Xenops>()   != null) return StepResult.NoObstacle;

        // ── 넘을 수 있는 가장 낮은 높이(1~MAX_STEP_HEIGHT) 탐색 ──
        int clearHeight = 0;
        for (int h = 1; h <= MAX_STEP_HEIGHT; h++)
        {
            var sideHit = Physics2D.Raycast(center + Vector2.up * (h + 0.1f), forward, 0.75f);
            if (sideHit.collider == null || sideHit.collider.isTrigger)
            {
                clearHeight = h;
                break;
            }
        }
        if (clearHeight == 0)
        {
            // 4칸 이상 — 넘지 못함 → 가로막힘
            wallPoint = wallHit.point;
            if (log) Debug.Log($"[ErosionShooter:{name}] StepUp: 4칸+ 장애물 → 가로막힘 ({wallHit.collider.name})");
            return StepResult.Blocked;
        }

        // ── 천장 확인 (도약에 필요한 수직 공간, 자기 콜라이더 밖에서 시작) ──
        var ceilHit = Physics2D.Raycast(center + Vector2.up * skin, Vector2.up, clearHeight + 0.4f);
        if (ceilHit.collider != null && !ceilHit.collider.isTrigger)
        {
            wallPoint = wallHit.point;
            if (log) Debug.Log($"[ErosionShooter:{name}] StepUp: 천장 막힘 ({ceilHit.collider.name}) → 가로막힘");
            return StepResult.Blocked;
        }

        // ── 수직 충격량 적용 (clearHeight 만큼 도약) ────
        // v = sqrt(2 g h), 타일 윗면을 확실히 넘도록 0.4 여유를 더한다.
        float jumpSpeed = Mathf.Sqrt(2f * _gravity * (clearHeight + 0.4f));
        _rb.linearVelocity = new Vector2(_rb.linearVelocity.x, jumpSpeed);
        _stepUpCooldown    = STEP_UP_COOLDOWN;
        if (log) Debug.Log($"[ErosionShooter:{name}] StepUp 도약! clearHeight={clearHeight}, jumpSpeed={jumpSpeed:F2}");
        return StepResult.Stepped;
    }

    #endregion

    // ─────────────────────────────────────────────
    #region 시야 판정

    /// <summary>
    /// 타겟까지 직선 경로에 장애물이 없는지 확인합니다.
    /// solid 콜라이더(건물, 타일맵 등)가 먼저 감지되면 false.
    /// </summary>
    private bool HasLineOfSight(Component target)
        => HasLineOfSight(transform.position, AimPoint(target), target);

    private bool CanRaidAttackFrom(Vector2 origin, Component target)
    {
        var aim = RaidAimPoint(origin, target);
        var delta = aim - origin;
        return Mathf.Abs(delta.x) <= attackRangeX && Mathf.Abs(delta.y) <= attackRangeY &&
            EnemyNavigator.HasTileLineOfSight(origin, aim) && HasLineOfSight(origin, aim, target);
    }

    private static Vector2 RaidAimPoint(Vector2 origin, Component target) =>
        target is Building building ? EnemyNavigator.BuildingSurface(origin, building, 0.05f) : AimPoint(target);

    private bool HasLineOfSight(Vector2 origin, Vector2 targetPos, Component target)
    {
        Vector2 dir = targetPos - origin;
        float   dist = dir.magnitude;

        // 자신 콜라이더를 무시하기 위해 약간 앞에서 시작
        float offset = Mathf.Min(0.6f, dist * 0.5f);
        Vector2 start = origin + dir.normalized * offset;

        RaycastHit2D[] hits = Physics2D.RaycastAll(start, dir.normalized, dist - offset);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        foreach (var hit in hits)
        {
            if (hit.collider == null) continue;
            if (hit.collider.gameObject == gameObject) continue;         // 자신
            if (hit.collider.isTrigger) continue;                        // 트리거 무시
            if (IsColliderOf(hit.collider, target)) return true;         // 타겟 도달 = LOS OK
            // 나무·풀숲은 탄(RangedShot)이 지나가므로 시야도 막지 않는다 — 풀숲 안에서 마주 선 채 서로 멈춰 있었다
            if (hit.collider.GetComponentInParent<PlantBase>() != null) continue;
            return false; // 다른 물체 먼저 감지 = 시야 차단
        }

        return true; // 아무것도 없으면 LOS OK
    }

    /// <summary>노릴 지점 — 몸 가운데. 발밑(직원)·왼쪽 아래 모서리(건물)를 노리면 탄이 가는 길에 땅에 먼저 닿는다</summary>
    private static Vector2 AimPoint(Component target)
    {
        var col = target.GetComponent<Collider2D>();
        return col != null ? (Vector2)col.bounds.center : (Vector2)target.transform.position;
    }

    /// <summary>콜라이더가 지정 타겟(Employee/Building)에 속하는지 확인합니다.</summary>
    private static bool IsColliderOf(Collider2D col, Component target)
    {
        if (target == null) return false;
        if (target is Employee)
            return col.GetComponentInParent<Employee>() == target;
        if (target is Building)
            return col.GetComponentInParent<Building>() == target;
        return false;
    }

    #endregion
}
