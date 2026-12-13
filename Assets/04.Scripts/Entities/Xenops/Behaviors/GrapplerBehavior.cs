using UnityEngine;

/// <summary>
/// 그러플러 행동 컴포넌트 (IXenopsBehavior 구현).
/// 제일 기본적인 근접 개체형 제놉스.
///
/// 동작:
///   - 가장 가까운 직원을 X축으로 추적
///   - attackRange(1블럭) 이내에 들어오면 공격 (체력 피해만)
///   - 직원이 없으면 Idle
///
/// 필요 컴포넌트 (프리팹):
///   Xenops, XenopsHealth, HostileErosionAura, Rigidbody2D, Collider2D
/// </summary>
[RequireComponent(typeof(Xenops))]
[RequireComponent(typeof(Rigidbody2D))]
public class GrapplerBehavior : MonoBehaviour, IWeaponWielder, IXenopsBehavior
{
    // ─── IXenopsBehavior ──────────────────────
    public XenopsType BehaviorType => XenopsType.Hostile;
    public bool IsActive => _isActive;

    // ─── 상태 ─────────────────────────────────
    private enum State { Idle, Chasing, Attacking, Cooldown }

    private Xenops    _xenops;
    private Rigidbody2D _rb;
    private EnemyNavigator _nav;
    private bool      _isActive;

    // 스탯 (Start에서 XenopsData로부터 읽음)
    private float _moveSpeed;
    private float _attackDamage;

    /// <summary>초반 약화 배율이 붙은 피해 (Xenops.StatMultiplier)</summary>
    private float Damage => _attackDamage * (_xenops != null ? _xenops.StatMultiplier : 1f);

    /// <summary>벽·건물에 주는 피해 — 따로 정하지 않았으면 공격 피해와 같다</summary>
    private float StructureDamage
    {
        get
        {
            float s = _xenops != null && _xenops.Data != null ? _xenops.Data.hostileStats.structureDamage : 0f;
            return s > 0f ? s * _xenops.StatMultiplier : Damage;
        }
    }
    private float _attackRange;
    private float _attackInterval; // 1 / attackSpeed

    // 런타임
    private State    _state      = State.Idle;
    private Employee _target;
    private float    _cooldownTimer;

    // ─────────────────────────────────────────
    #region 초기화

    private void Awake()
    {
        _xenops = GetComponent<Xenops>();
        _rb     = GetComponent<Rigidbody2D>();
        _nav    = GetComponent<EnemyNavigator>() ?? gameObject.AddComponent<EnemyNavigator>();
        _nav.CanRaidAttackFrom = CanRaidAttackFrom;
    }

    private void Start()
    {
        if (_xenops?.Data?.hostileStats == null) return;
        var s = _xenops.Data.hostileStats;
        _moveSpeed      = s.moveSpeed;
        _attackDamage   = s.attackDamage;
        _attackRange    = s.attackRange;
        _attackInterval = s.attackSpeed > 0f ? 1f / s.attackSpeed : 1f;
        ApplyWeaponNow();
    }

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
        if (!_weaponSet || _xenops?.Data?.hostileStats == null) return;
        _attackDamage = _wDamage;
        _attackInterval = Mathf.Max(0.1f, _wInterval);
        _attackRange = _wRange;
        _moveSpeed = _xenops.Data.hostileStats.moveSpeed * _wMoveMult;
    }

    #endregion

    // ─────────────────────────────────────────
    #region IXenopsBehavior

    public void OnActivated()
    {
        _isActive = true;
        _state    = State.Idle;
    }

    public void OnDeactivated()
    {
        _isActive = false;
        _rb.linearVelocity = Vector2.zero;
    }

    public void UpdateBehavior()
    {
        if (!_isActive) return;

        switch (_state)
        {
            case State.Idle:
            case State.Chasing:
                UpdateChase();
                break;

            case State.Attacking:
                Attack();
                break;

            case State.Cooldown:
                UpdateCooldown();
                break;
        }
    }

    #endregion

    // ─────────────────────────────────────────
    #region AI

    private void UpdateChase()
    {
        // 길을 막은 건물(닫힌 문·벽) — 닿으면 부순다
        var wall = _nav.TargetBuilding;
        if (wall != null && CanHitBuilding(transform.position, wall))
        {
            _rb.linearVelocity = new Vector2(0f, _rb.linearVelocity.y);
            _state = State.Attacking;
            return;
        }

        _target = _nav.TargetEmployee ?? (_nav.HasPath ? null : FindNearestEmployee());

        if (_target == null && wall == null)
        {
            // 지키는 중이면 자리로 돌아가는 길을 따른다
            if (!_nav.Steer(_moveSpeed)) _rb.linearVelocity = new Vector2(0f, _rb.linearVelocity.y);
            _state       = State.Idle;
            return;
        }

        if (_target != null && CanHitEmployee(_target))
        {
            _rb.linearVelocity = new Vector2(0f, _rb.linearVelocity.y);
            _state       = State.Attacking;
        }
        else
        {
            if (!_nav.Steer(_moveSpeed))
            {
                float dir = _target != null && !_nav.UsesLocalRaidTactics
                    ? Mathf.Sign(_target.transform.position.x - transform.position.x) : 0f;
                _rb.linearVelocity = new Vector2(dir * _moveSpeed, _rb.linearVelocity.y);
            }
            _state       = State.Chasing;
        }
    }

    private bool CanHitEmployee(Employee employee) =>
        CombatTargeting.CanReachInMelee(transform.position, employee.transform.position, _attackRange);

    private bool CanRaidAttackFrom(Vector2 from, Component target) =>
        target is Building building ? CanHitBuilding(from, building) :
        CombatTargeting.CanReachInMelee(from, target.transform.position, _attackRange);

    private bool CanHitBuilding(Vector2 from, Building building)
    {
        Vector2 contact = from + Vector2.up * 0.3f;
        Vector2 surface = EnemyNavigator.BuildingSurface(contact, building, 0.05f);
        return EnemyNavigator.DistanceToBuilding(from, building) <= _attackRange + 0.6f &&
            Mathf.Abs(surface.y - contact.y) <= 1.2f && EnemyNavigator.HasTileLineOfSight(contact, surface);
    }

    private void Attack()
    {
        var wall = _nav.TargetBuilding;
        if (wall != null && CanHitBuilding(transform.position, wall))
        {
            wall.TakeDamage(Mathf.Max(1, Mathf.RoundToInt(StructureDamage)));
            _cooldownTimer = _attackInterval;
            _state         = State.Cooldown;
            return;
        }

        if (_target == null || _target.IsIncapacitated)
        {
            _state = State.Idle;
            return;
        }

        if (!CanHitEmployee(_target))
        {
            _state = State.Chasing;
            return;
        }

        _target.TakeDamage(Damage);
        float erosion = _xenops != null && _xenops.Data != null ? _xenops.Data.HitErosion : 0f;
        if (erosion > 0f && _target != null)
            _target.ErosionController?.AddErosionFrom(_xenops, erosion, ErosionSource.MELEE, "침식 근접 피격");
        _cooldownTimer = _attackInterval;
        _state         = State.Cooldown;
    }

    private void UpdateCooldown()
    {
        _cooldownTimer -= Time.deltaTime;
        if (_cooldownTimer <= 0f)
            _state = State.Chasing;
    }

    // ─────────────────────────────────────────
    private Employee FindNearestEmployee()
    {
        // 지키는 중·시설을 노리는 중엔 반경 안 직원만 (EnemyNavigator가 고름)
        if (_nav.IsGuarding || _nav.PreferBuildings) return null;
        // 방어 태세 직원 어그로 가중 (CombatTargeting 공통 헬퍼)
        return CombatTargeting.PickEmployeeTarget(transform.position);
    }

    #endregion

    // ─────────────────────────────────────────
    #region Unity Update

    // 다른 Hostile Behavior들과 동일하게 스스로 구동한다.
    // (스턴은 Xenops.Stun이 이 컴포넌트의 enabled를 꺼서 정지시킨다)
    private void Update()
    {
        if (_isActive) _nav.Tick(Time.deltaTime);
        UpdateBehavior();
    }

    #endregion
}
