using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>
/// 적 길찾기 — 직원과 같은 타일 이동 규칙(옆 걸음 ±2칸, 사다리)으로 목표까지 경로를 잡고,
/// 물리로 움직이는 적 행동(그래플러·스피터·침식 사수)에 "지금 어느 쪽으로 가라"를 알려준다.
///
/// 진격 중인 습격 적은 가까운 건물 쪽으로 가며 주변에서 공격하거나 돌파한다.
/// 경비와 야생 개체는 각자의 추적 경로를 사용한다.
///
/// 이동 중에는 교전에 들어가거나 남은 경로가 끊길 때 기존 경로를 바꾼다.
/// </summary>
public partial class EnemyNavigator : MonoBehaviour
{
    private const float REPATH_INTERVAL = 1.5f;
    private const float ENGAGEMENT_SCAN_INTERVAL = 0.35f;
    private const float WAYPOINT_REACH_X = 0.2f;
    private const float CLIMB_SPEED = 2.5f;
    private const float BUILD_TIME = 2f;   // shortcut: 임시 수치 — 발판 한 칸 까는 시간
    private const float BUILD_REACH = 2.5f;
    private const float REPATH_RETRY = 0.3f;
    private const float BLOCKED_FLOOR_RETRY = 5f;
    private const int MAX_BREACH_TARGETS = 3;
    private const float DIG_TIME = 1.5f;   // shortcut: 임시 수치 — 지형 한 칸 파는 시간
    private const float DIG_REACH = 4f;    // 뛰어오를 칸의 머리 높이까지 닿게

    // [돌파][발판] 조합별 길찾기
    private static TilePathfinder _walkFinder, _breachFinder, _buildFinder, _breachBuildFinder, _digFinder, _digBuildFinder;
    // 굴착만 — 건물은 부수지 못하는 적용 (DigsWhenStranded)
    private static TilePathfinder _digOnlyFinder, _digOnlyBuildFinder;
    private static GameMap _finderMap;

    private Xenops _xenops;
    private Rigidbody2D _rb;
    private float _repathTimer;
    private const float BODY_RADIUS = 0.26f; // 적 프리팹 공통 충돌 반지름 (크기 1 기준)
    private Vector2 _stillFrom;
    private float _stillTimer;
    private const float STILL_REPATH_SECONDS = 2f;
    private float _baseGravity = 1f;
    private bool _climbing;
    private float _buildTimer;
    private float _digTimer;
    private bool _digPath; // 지금 경로가 굴착 경로인지 (걷는 길에서는 파지 않는다)
    private readonly List<Vector2Int> _path = new List<Vector2Int>();
    private TilePathfinder _routeFinder;
    private Vector2Int _lastPathCell;
    private int _pathNavVersion;
    private float _engagementScanTimer;
    private readonly HashSet<Employee> _chaseCandidates = new();
    private Employee _targetEmployee, _rangedEngagement;
    private readonly List<(Vector2Int cell, float until)> _blockedFloors = new();
    private Vector2Int? _floorToBackAwayFrom;

    /// <summary>노리는 직원 (걸어서 닿거나, 돌파해서 가려는 대상)</summary>
    public Employee TargetEmployee
    {
        get => _rangedEngagement != null ? _rangedEngagement : _targetEmployee;
        private set => _targetEmployee = value;
    }

    /// <summary>지금 부술 건물 (길을 막은 건물, 또는 직원이 없을 때 노리는 건물). 없으면 null</summary>
    public Building TargetBuilding { get; private set; }

    /// <summary>따라갈 경로가 있는지</summary>
    public bool HasPath => _path.Count > 0;

    /// <summary>적이 기지를 향해 진격하는 습격에 참가한다.</summary>
    public bool PreferBuildings { get; set; }

    /// <summary>진격 중에 주변 적과 진입로를 찾는 가로·세로 범위 (타일).</summary>
    public float EngageRadius { get; set; } = SABOTAGE_ENGAGE_RADIUS;
    private const float SABOTAGE_ENGAGE_RADIUS = 3f;

    /// <summary>지키기 (거점 습격 경비) — 이 자리 GuardRadius 안에 들어온 직원만 노리고, 없으면 자리로 돌아간다. null이면 해제</summary>
    public Vector2? GuardAnchor { get; set; }
    public float GuardRadius { get; set; } = 7f;
    public bool IsGuarding => GuardAnchor.HasValue;

    /// <summary>데이터로는 땅을 못 파는 적이 잠시 자연 지형만 팔 수 있게 한다 (사수를 잃은 침식 호위병 — EscortGuard)</summary>
    public bool DigsWhenStranded
    {
        get => _digsWhenStranded;
        set
        {
            if (_digsWhenStranded == value) return;
            _digsWhenStranded = value;
            if (!_digPath && !value) return;
            // 파던 길은 버리고, 새로 팔 수 있게 됐으면 바로 다시 찾는다
            _digPath = false;
            _path.Clear();
            _repathTimer = 0f;
        }
    }
    private bool _digsWhenStranded;

    private bool CanDig => _xenops == null || _xenops.Data == null || _xenops.Data.canDigTerrain || _digsWhenStranded;

    /// <summary>지키는 중에 직원에게 맞으면 반경 밖이라도 그 직원을 노린다 (거점 경비)</summary>
    public bool RetaliatesWhenHit { get; set; }
    private const float RETALIATE_SECONDS = 10f;
    private Employee _attacker;
    private float _retaliateTimer;

    /// <summary>직원에게 맞았다 — RETALIATE_SECONDS 동안 그 직원을 노린다</summary>
    public void OnHitBy(Employee attacker)
    {
        if (!RetaliatesWhenHit || !IsGuarding || IsLured || !CombatTargeting.IsTargetable(attacker)) return;
        bool idle = _retaliateTimer <= 0f && _targetEmployee == null;
        _attacker = attacker;
        _retaliateTimer = RETALIATE_SECONDS;
        if (!idle) return;
        _path.Clear();
        _repathTimer = 0f;
    }

    /// <summary>노려도 되는 직원인지 — 지키는 중이면 반경 안이거나 방금 때린 직원만</summary>
    private bool CanTargetStaff(Employee employee) =>
        CombatTargeting.IsTargetable(employee) &&
        (!IsGuarding || (_retaliateTimer > 0f && employee == _attacker) ||
         Vector2.Distance(employee.transform.position, GuardAnchor.Value) <= GuardRadius);

    private void TickRetaliation(float dt)
    {
        if (_retaliateTimer <= 0f) return;
        _retaliateTimer = CombatTargeting.IsTargetable(_attacker) ? _retaliateTimer - dt : 0f;
        if (_retaliateTimer > 0f) return;
        _attacker = null;
        if (!IsGuarding || (_targetEmployee != null && CanTargetStaff(_targetEmployee))) return;
        // 쫓기를 그만두고 자리로 돌아간다
        TargetEmployee = null;
        TargetBuilding = null;
        _rangedEngagement = null;
        _path.Clear();
        _repathTimer = 0f;
    }

    // 유인(증식 핵 미끼) — 끝날 때까지 지키기를 미끼 지점(반경 0 = 직원을 노리지 않음)으로 덮어쓰고, 끝나면 되돌린다
    private float _lureTimer;
    private Vector2 _lurePoint;
    private Vector2? _lureSavedAnchor;
    private float _lureSavedRadius;

    /// <summary>미끼에 끌려가는 중인지</summary>
    public bool IsLured => _lureTimer > 0f;

    /// <summary>seconds 동안 point로 끌려간다 (직원을 노리지 않음)</summary>
    public void Lure(Vector2 point, float seconds)
    {
        if (!IsLured) { _lureSavedAnchor = GuardAnchor; _lureSavedRadius = GuardRadius; }
        _lurePoint = point;
        GuardAnchor = point;
        GuardRadius = 0f;
        _path.Clear();
        _rangedEngagement = null;
        _retaliateTimer = 0f;
        _lureTimer = seconds;
        _repathTimer = 0f;
    }

    /// <summary>다음 경유점에 서려면 먼저 깔아야 하는 발판 칸. 없으면 null</summary>
    /// <summary>다음 경유점으로 가려면 먼저 파야 하는 지형 칸 (그 칸 기둥에서 몸이 지나갈 칸). 없으면 null</summary>
    public Vector2Int? PendingDig
    {
        get
        {
            if (!_digPath || _path.Count == 0 || _digFinder == null) return null;
            var wp = _path[0];
            var foot = Foot;
            // 경유점 칸의 몸(발판 칸은 남긴다), 옆으로 지나가거나 떨어지는 높이까지
            for (int y = wp.y; y <= Mathf.Max(foot.y, wp.y) + 1; y++)
                if (_digFinder.IsDiggable(new Vector2Int(wp.x, y))) return new Vector2Int(wp.x, y);
            // 뛰어오를 때 제 머리 위
            for (int y = foot.y + 2; y <= wp.y + 1; y++)
                if (_digFinder.IsDiggable(new Vector2Int(foot.x, y))) return new Vector2Int(foot.x, y);
            return null;
        }
    }

    public Vector2Int? PendingFloor
        => _path.Count > 0 && _buildFinder != null && _buildFinder.NeedsBuiltFloor(_path[0]) ? _path[0] + Vector2Int.down : (Vector2Int?)null;

    private bool InBuildReach(Vector2Int cell, float reach = BUILD_REACH)
        => Vector2.Distance(transform.position, new Vector2(cell.x + 0.5f, cell.y + 0.5f)) <= reach;

    private void Awake()
    {
        _xenops = GetComponent<Xenops>();
        _rb = GetComponent<Rigidbody2D>();
        if (_rb != null)
        {
            _baseGravity = _rb.gravityScale;
            // 직원·떨어진 아이템과 같은 방식 — 기본(Discrete)이면 높은 곳에서 떨어질 때 지형 칸 안에 박힌다
            _rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
        }
        _repathTimer = Random.Range(0f, REPATH_INTERVAL); // 개체마다 계산 시점을 흩뜨린다
    }

    private static Vector2Int FootOf(Vector3 p) => new Vector2Int(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y));

    private Vector2Int Foot => FootOf(transform.position);

    private static bool EnsureFinders()
    {
        var map = MapGenerator.instance != null ? MapGenerator.instance.GameMapInstance : null;
        if (map == null) return false;
        if (_finderMap != map)
        {
            _finderMap = map;
            _walkFinder = new TilePathfinder(map) { RequirePhysicalClearance = true };
            _breachFinder = new TilePathfinder(map) { RequirePhysicalClearance = true, BreachMode = true };
            _buildFinder = new TilePathfinder(map) { RequirePhysicalClearance = true, BuildMode = true };
            _breachBuildFinder = new TilePathfinder(map) { RequirePhysicalClearance = true, BreachMode = true, BuildMode = true };
            _digFinder = new TilePathfinder(map) { RequirePhysicalClearance = true, BreachMode = true, DigMode = true };
            _digBuildFinder = new TilePathfinder(map) { RequirePhysicalClearance = true, BreachMode = true, DigMode = true, BuildMode = true };
            _digOnlyFinder = new TilePathfinder(map) { RequirePhysicalClearance = true, DigMode = true };
            _digOnlyBuildFinder = new TilePathfinder(map) { RequirePhysicalClearance = true, DigMode = true, BuildMode = true };
        }
        return true;
    }

    /// <summary>지나간 경유점을 지우고, 이동 중에는 교전과 경로 무효화만 확인한다.</summary>
    public void Tick(float dt)
    {
        if (dt <= 0f) return;

        if (IsLured && (_lureTimer -= dt) <= 0f)
        {
            // 그사이 지키기가 풀렸으면(거점 구조물 파괴) 되살리지 않는다
            if (GuardAnchor.HasValue && GuardAnchor.Value == _lurePoint) { GuardAnchor = _lureSavedAnchor; GuardRadius = _lureSavedRadius; }
            _path.Clear();
            _repathTimer = 0f;
        }
        TickRetaliation(dt);
        _repathTimer -= dt;
        var foot = Foot;
        while (_path.Count > 0)
        {
            var wp = _path[0];
            bool reachedX = Mathf.Abs(wp.x + 0.5f - transform.position.x) <= WAYPOINT_REACH_X;
            if (wp != foot && (!reachedX || wp.y > foot.y)) break;
            // 아래로 파 내려가는 중 — 다 파기 전에 지우면 팔 칸을 잊고 그 자리에 멈춘다
            if (wp.y < foot.y && PendingDig.HasValue) break;
            _lastPathCell = wp;
            _path.RemoveAt(0);
            _stillFrom = transform.position;
            _stillTimer = 0f;
        }

        bool targetGone = (!ReferenceEquals(_targetEmployee, null) && (_targetEmployee == null || _targetEmployee.IsIncapacitated)) ||
            (!ReferenceEquals(TargetBuilding, null) && (TargetBuilding == null || !TargetBuilding.CanTakeDamage));
        if (targetGone)
        {
            TargetEmployee = null;
            TargetBuilding = null;
        }

        if (targetGone || (_path.Count > 0 && (HasInvalidRoute() || OffPath() || StoodStill(dt))))
        {
            _chaseCandidates.Clear();
            _path.Clear();
            _repathTimer = 0f;
        }
        if (_path.Count > 0)
        {
            _engagementScanTimer -= dt;
            if (_engagementScanTimer <= 0f)
            {
                _engagementScanTimer = ENGAGEMENT_SCAN_INTERVAL;
                CheckMovingEngagement();
            }
        }
        else
        {
            _rangedEngagement = null;
            if (_repathTimer <= 0f)
            {
                _repathTimer = REPATH_INTERVAL;
                _searchedFar = false;
                Replan();
                if (_searchedFar) _repathTimer = REPATH_INTERVAL * Mathf.Max(1f, Time.timeScale);
            }
        }

        if (_rangedEngagement != null) return;

        // 앞을 막은 지형은 파낸다
        var dig = PendingDig;
        if (dig.HasValue && InBuildReach(dig.Value, DIG_REACH))
        {
            _digTimer += dt;
            if (_digTimer >= DIG_TIME)
            {
                _digTimer = 0f;
                DigOut(dig.Value);
            }
            return;
        }
        _digTimer = 0f;

        // 다음 칸 발밑이 비었으면 멈춰서 발판을 깐다
        var floor = PendingFloor;
        if (floor.HasValue && InBuildReach(floor.Value))
        {
            _buildTimer += dt;
            if (_buildTimer >= BUILD_TIME)
            {
                _buildTimer = 0f;
                var field = ErosionFloorField.instance;
                if (field == null || !field.TryPlace(floor.Value))
                {
                    _blockedFloors.RemoveAll(entry => entry.cell == floor.Value);
                    _blockedFloors.Add((floor.Value, Time.time + BLOCKED_FLOOR_RETRY));
                    if (_rb != null && ErosionFloorField.HasBodyAt(floor.Value, _rb))
                        _floorToBackAwayFrom = floor;
                    _path.Clear();
                    _repathTimer = 0f;
                }
            }
        }
        else _buildTimer = 0f;
    }

    /// <summary>
    /// 길이 남았는데 한참 제자리인지 — 쓰러진 직원·다른 몸에 막히거나 턱 위로 밀려나면 남은 길로는 못 간다.
    /// 길이 남아 있는 동안은 다시 찾지 않아서, 이것이 없으면 습격이 끝날 때까지 서 있었다.
    /// </summary>
    private bool StoodStill(float dt)
    {
        Vector2 here = transform.position;
        // 수직 이동은 경유점 도달로 확인한다. 제자리 도약의 높이 변화는 진행으로 세지 않는다.
        bool moved = Mathf.Abs(here.x - _stillFrom.x) > 0.5f;
        if (moved || _digTimer > 0f || _buildTimer > 0f || _rangedEngagement != null)
        {
            _stillFrom = here;
            _stillTimer = 0f;
            return false;
        }
        _stillTimer += dt;
        if (_stillTimer < STILL_REPATH_SECONDS) return false;
        _stillTimer = 0f;
        return true;
    }

    private bool HasInvalidRoute()
    {
        if (UsesLocalRaidTactics && !_digPath &&
            (IsClosedDoor(_path[0]) || IsClosedDoor(_path[0] + Vector2Int.up))) return true;
        if (_finderMap == null || _pathNavVersion == _finderMap.NavVersion) return false;
        _pathNavVersion = _finderMap.NavVersion;
        var from = _lastPathCell;
        foreach (var to in _path)
        {
            if (!_routeFinder.CanTraverseStep(from, to) ||
                (UsesLocalRaidTactics && !_digPath && (IsClosedDoor(to) || IsClosedDoor(to + Vector2Int.up))))
                return true;
            from = to;
        }
        return false;
    }

    /// <summary>
    /// 경로 계산 출발 칸 — 발 위치 칸에 설 수 없으면(도약·낙하 중, 비탈) 가까운 설 수 있는 칸으로 맞춘다.
    /// 공중에서 계산하면 출발 칸이 무효라 경로가 통째로 실패했다.
    /// </summary>
    private Vector2Int? StandCell()
    {
        var foot = Foot;
        if (_walkFinder.IsValidPosition(foot)) return foot;
        for (int dy = 1; dy <= 4; dy++)
        {
            var below = foot + Vector2Int.down * dy;
            if (_walkFinder.IsValidPosition(below)) return below;
            if (!_walkFinder.IsSpaceClear(below.x, below.y, allowDestruction: false)) break; // 바닥 너머 아래 굴은 떨어질 곳이 아니다
        }
        foreach (var d in new[] { Vector2Int.up, Vector2Int.left, Vector2Int.right, new Vector2Int(-1, -1), new Vector2Int(1, -1) })
            if (_walkFinder.IsValidPosition(foot + d)) return foot + d;
        return null;
    }

    /// <summary>
    /// 높이 1칸 틈에 낀 적이 머리 위 지형을 판다. 다른 적이 머리 위 칸에 발판을 깔면 몸은 들어가도
    /// 길찾기로는 설 수 없는 칸이 되어, 습격이 끝날 때까지 그 자리에 서 있었다.
    /// 지형 칸 안에 박힌 적(예전 저장)은 제 칸부터 판다.
    /// </summary>
    private void TryClearHeadroom()
    {
        if (_rb == null || Mathf.Abs(_rb.linearVelocity.y) > 0.05f ||
            _xenops == null || _xenops.Data == null || !CanDig) return;
        var foot = Foot;
        var head = foot + Vector2Int.up;
        if (!_walkFinder.IsSpaceClear(foot.x, foot.y, allowDestruction: false) && _digFinder.IsDiggable(foot)) DigOut(foot);
        else if (_walkFinder.HasFooting(foot) && _digFinder.IsDiggable(head)) DigOut(head);
    }

    /// <summary>몸이 지형 칸 안에 들어가 있으면 맞닿은 설 수 있는 칸으로 옮긴다 (위 먼저). 없으면 TryClearHeadroom이 판다.</summary>
    private void FreeFromTerrain()
    {
        var foot = Foot;
        if (_walkFinder.IsValidPosition(foot) || foot.x < 0 || foot.y < 0 || foot.x >= GameMap.MAP_WIDTH || foot.y >= GameMap.MAP_HEIGHT
            || _finderMap.TileGrid[foot.x, foot.y] == 0) return;
        foreach (var d in new[] { Vector2Int.up, Vector2Int.left, Vector2Int.right, new Vector2Int(-1, 1), new Vector2Int(1, 1) })
        {
            var c = foot + d;
            if (!_walkFinder.IsValidPosition(c)) continue;
            transform.position = new Vector3(c.x + 0.5f, c.y + 0.3f, transform.position.z);
            if (_rb != null) _rb.linearVelocity = Vector2.zero;
            return;
        }
    }

    private bool _searchedFar;

    /// <summary>닿지 못한 목표 — 실패한 탐색은 반복 상한까지 돌므로(수백 ms) 적들이 나눠 쓰고 잠시 다시 찾지 않는다</summary>
    private static readonly List<(TilePathfinder finder, Vector2Int from, Vector2Int goal, float until, int nav, bool detour)> FailedGoals
        = new List<(TilePathfinder, Vector2Int, Vector2Int, float, int, bool)>();
    private const float FAILED_GOAL_SECONDS = 5f; // 실제 시간
    private const float FAILED_GOAL_SECONDS_STATIC = 30f; // 지형·건물이 그대로인 동안 — 다시 찾아도 결과가 같다
    private const int FAILED_GOAL_RADIUS = 2;
    private const int FAILED_FROM_RADIUS = 30;

    /// <summary>돌파·발판 경로 탐색 — 조금 전 가까이에서 실패한 목표는 바로 null. blockedSteps는 밟지 않을 칸(실패는 같은 출발 칸끼리만 나눠 쓴다)</summary>
    private List<Vector2Int> FindForcedPath(TilePathfinder finder, Vector2Int from, Vector2Int goal, HashSet<Vector2Int> blockedSteps = null)
    {
        bool detour = blockedSteps != null;
        if (finder.BuildMode && _blockedFloors.Count > 0)
            return finder.FindPath(from, goal, null, logFailure: false,
                canUseStep: tile => CanUseFloorStep(finder, tile) && (!detour || !blockedSteps.Contains(tile)));

        FailedGoals.RemoveAll(f => Time.unscaledTime >= f.until
            && (f.nav != _finderMap.NavVersion || Time.unscaledTime >= f.until + FAILED_GOAL_SECONDS_STATIC - FAILED_GOAL_SECONDS));
        foreach (var f in FailedGoals)
            if (f.finder == finder && f.detour == detour && (!detour || f.from == from)
                && Mathf.Abs(f.goal.x - goal.x) <= FAILED_GOAL_RADIUS && Mathf.Abs(f.goal.y - goal.y) <= FAILED_GOAL_RADIUS
                && Mathf.Abs(f.from.x - from.x) <= FAILED_FROM_RADIUS && Mathf.Abs(f.from.y - from.y) <= FAILED_FROM_RADIUS)
                return null;

        _searchedFar = true;
        var p = finder.FindPath(from, goal, null, logFailure: false,
            canUseStep: detour ? tile => !blockedSteps.Contains(tile) : null);
        if (p == null) FailedGoals.Add((finder, from, goal, Time.unscaledTime + FAILED_GOAL_SECONDS, _finderMap.NavVersion, detour));
        return p;
    }

    private void Replan()
    {
        if (!EnsureFinders() || EmployeeManager.instance == null) return;

        FreeFromTerrain();
        // 공중이라 설 칸을 못 찾으면 지금 길을 유지하고 곧 다시
        var stand = StandCell();
        if (!stand.HasValue)
        {
            _repathTimer = REPATH_RETRY;
            TryClearHeadroom();
            return;
        }
        var foot = stand.Value;

        _path.Clear();
        _lastPathCell = foot;
        _stillFrom = transform.position;
        _stillTimer = 0f;
        _routeFinder = _walkFinder;
        _pathNavVersion = _finderMap.NavVersion;
        _digPath = false;
        _blockedFloors.RemoveAll(entry => entry.until <= Time.time);
        TargetEmployee = null;
        TargetBuilding = null;
        var reach = ReachabilityMap.Current;
        bool canBreach = _xenops == null || _xenops.Data == null || _xenops.Data.canBreachBuildings;
        bool canBuild = (_xenops == null || _xenops.Data == null || _xenops.Data.canBuildFloor)
                        && ErosionFloorField.instance != null;

        if (UsesLocalRaidTactics)
        {
            PlanLocalRaid(foot, canBuild);
            return;
        }

        var forcedFinder = canBreach ? (canBuild ? _breachBuildFinder : _breachFinder) : (canBuild ? _buildFinder : null);

        // 직원을 가까운 순으로 (지키는 중이면 지키는 반경 안의 직원과 방금 때린 직원만)
        var staff = new List<Employee>();
        foreach (var e in EmployeeManager.instance.AllEmployees)
            if (CanTargetStaff(e)) staff.Add(e);
        if (IsGuarding && staff.Count == 0)
        {
            // 들어온 직원이 없으면 자리로 — 2칸 넘게 벗어났을 때만
            float away = Vector2.Distance(transform.position, GuardAnchor.Value);
            if (away > 2f)
            {
                var home = FootOf(GuardAnchor.Value);
                var p = FindWalkPath(foot, home);
                if (p != null) _path.AddRange(p);
                else if (RetaliatesWhenHit && away > GuardRadius && forcedFinder != null && (p = FindForcedPath(forcedFinder, foot, home)) != null)
                {
                    // 쫓다가 구덩이로 떨어져 걸어서는 못 돌아간다 — 발판을 깔거나 부수며 돌아간다
                    // 반경 안이면 거기서 지킨다: 자리의 발밑이 사라졌으면 못 찾는 길을 되풀이해 찾아 화면이 끊긴다
                    _routeFinder = forcedFinder;
                    _path.AddRange(p);
                    StopBeforeBlocker(foot);
                }
            }
            if (_path.Count == 0) TryBackAwayFromFloor(foot);
            return;
        }
        staff.Sort((a, b) => Vector2.Distance(transform.position, a.transform.position)
                              .CompareTo(Vector2.Distance(transform.position, b.transform.position)));

        // 0. 브리칭형(자폭체) — 직원보다 벽을 먼저: 가장 가까운 막는 건물(벽·문)을, 없으면 가장 가까운 건물을 노린다
        if (_xenops != null && _xenops.Data != null && _xenops.Data.prefersBreaching && PlanBreachTarget(foot, canBuild)) return;

        // 1. 걸어서 닿는 직원
        foreach (var e in staff)
        {
            var ef = FootOf(e.transform.position);
            if (reach != null && !reach.IsReachable(foot, ef)) continue;
            var p = FindWalkPath(foot, ef);
            if (p == null) continue;
            TargetEmployee = e;
            _path.AddRange(p);
            TargetBuilding = FirstClosedDoorOnPath(); // 길 위의 닫힌 문은 부수고 지나간다
            return;
        }
        // 2. 돌파·발판 경로 — 가장 가까운 직원에게, 처음 막는 건물을 부수고 빈 발밑엔 발판을 깐다
        // 실패한 탐색은 반복 상한까지 돌므로(발판 모드는 하늘도 칸이다) 가까운 몇 명만 본다
        for (int i = 0; forcedFinder != null && i < Mathf.Min(staff.Count, MAX_BREACH_TARGETS); i++)
        {
            var e = staff[i];
            var p = FindForcedPath(forcedFinder, foot, FootOf(e.transform.position));
            if (p == null) continue;
            _routeFinder = forcedFinder;
            TargetEmployee = e;
            _path.AddRange(p);
            if (StopBeforeBlocker(foot)) return;
        }

        // 3. 걸어서 닿는 가장 가까운 플레이어 건물 (지키는 중이면 건물은 노리지 않는다)
        Building best = null; float bestD = float.MaxValue; List<Vector2Int> bestPath = null;
        foreach (var b in IsGuarding ? System.Array.Empty<Building>() : UnityEngine.Object.FindObjectsByType<Building>(FindObjectsSortMode.None))
        {
            if (b == null || !b.CanTakeDamage) continue;
            float d = Vector2.Distance(transform.position, b.transform.position);
            if (d >= bestD) continue;
            var bf = FootOf(b.transform.position);
            if (reach != null && !reach.IsReachable(foot, bf) && !reach.IsReachable(foot, bf + Vector2Int.up)) continue;
            var p = FindWalkPath(foot, bf);
            if (p == null) continue;
            best = b; bestD = d; bestPath = p;
        }
        if (best != null) { TargetBuilding = best; _path.AddRange(bestPath); return; }

        // 3-1. 막힌 기지 — 벽·문을 부숴서라도 시설로 (습격은 기지를 부수러 온다 — 굴에 숨은 직원을 파러 가는 것은 그다음)
        if (!IsGuarding && PlanSabotageTarget(foot, canBreach, canBuild)) return;

        // 4. 막힌 굴 — 자연 지형을 파며 가장 가까운 직원 쪽으로 (길 위의 건물은 부순다)
        var digFinder = canBreach ? _digFinder : _digOnlyFinder;
        for (int i = 0; CanDig && i < Mathf.Min(staff.Count, MAX_BREACH_TARGETS); i++)
        {
            var p = FindForcedPath(digFinder, foot, FootOf(staff[i].transform.position));
            if (p == null) continue;
            TargetEmployee = staff[i];
            _routeFinder = digFinder;
            _path.AddRange(p);
            _digPath = true;
            if (StopBeforeBlocker(foot)) return;
        }

        TryBackAwayFromFloor(foot);
    }

    /// <summary>두 지점 사이에 시야를 막는 칸(지형·벽)이 없는지 — 양 끝 칸은 보지 않는다</summary>
    public static bool HasTileLineOfSight(Vector2 from, Vector2 to)
    {
        var map = MapGenerator.instance != null ? MapGenerator.instance.GameMapInstance : null;
        if (map == null) return true;
        Vector2Int a = Vector2Int.FloorToInt(from), b = Vector2Int.FloorToInt(to);
        int steps = Mathf.CeilToInt(Vector2.Distance(from, to) / 0.25f);
        for (int i = 1; i < steps; i++)
        {
            var c = Vector2Int.FloorToInt(Vector2.Lerp(from, to, i / (float)steps));
            if (c == a || c == b) continue;
            if (c.x < 0 || c.x >= GameMap.MAP_WIDTH || c.y < 0 || c.y >= GameMap.MAP_HEIGHT) return false;
            if (map.TileGrid[c.x, c.y] != 0 && !map.IsLadder(c.x, c.y)) return false;
            if (map.DoesTileBlockMovement(c.x, c.y)) return false;
            if (FloorTile.GetFloorTileAt(c)?.IsPassable() == false) return false;
            var building = Building.GetBuildingAt(c);
            if (building != null && building.TryGetComponent(out Door door) && !door.IsPassable) return false;
        }
        return true;
    }

    /// <summary>지형 한 칸을 없앤다 (침식 사수 탄처럼 자원 없음)</summary>
    private void DigOut(Vector2Int c)
    {
        var mr = MapGenerator.instance != null ? MapGenerator.instance.MapRendererInstance : null;
        if (_finderMap == null || mr == null) return;
        // 채굴 주문이 걸린 칸도 판다 — 건너뛰면 그 앞에서 끝없이 파는 시늉만 한다 (없어진 칸의 주문은 자원 없이 끝난다)
        _finderMap.SetTile(c.x, c.y, 0);
        _finderMap.UnmarkTileOccupied(c.x, c.y);
        mr.UpdateTileVisual(c.x, c.y);
    }

    /// <summary>
    /// 브리칭형 목표: 막는 건물(벽·닫힌 문 — 칸이 이동을 막는 것)을 가까운 순으로 먼저, 그다음 나머지 건물.
    /// 돌파·발판 경로로 가며, 그 길에 먼저 막아선 건물이 있으면 그것이 목표가 된다. 경로가 없으면 false.
    /// </summary>
    private bool PlanBreachTarget(Vector2Int foot, bool canBuild)
    {
        var cands = new List<Building>();
        foreach (var b in UnityEngine.Object.FindObjectsByType<Building>(FindObjectsSortMode.None))
            if (b != null && b.CanTakeDamage) cands.Add(b);
        cands.Sort((a, b) =>
        {
            int wa = IsBlockingBuilding(a) ? 0 : 1, wb = IsBlockingBuilding(b) ? 0 : 1;
            if (wa != wb) return wa.CompareTo(wb);
            return Vector2.Distance(transform.position, a.transform.position).CompareTo(Vector2.Distance(transform.position, b.transform.position));
        });

        var finder = canBuild ? _breachBuildFinder : _breachFinder;
        for (int i = 0; i < Mathf.Min(cands.Count, MAX_BREACH_TARGETS); i++)
        {
            var p = FindForcedPath(finder, foot, FootOf(cands[i].transform.position));
            if (p == null) continue;
            _routeFinder = finder;
            _path.AddRange(p);
            if (StopBeforeBlocker(foot, cands[i])) return true;
        }
        return false;
    }

    /// <summary>
    /// 방해 습격 목표: 기반시설(바닥·사다리·문·전선 — Infrastructure)을 뺀 시설을 가까운 순으로.
    /// 걸어서 닿으면 걷고, 아니면 돌파·발판 경로(길을 막는 건물은 부수고 간다). 닿는 시설이 없으면 false.
    /// </summary>
    private bool PlanSabotageTarget(Vector2Int foot, bool canBreach, bool canBuild)
    {
        var cands = new List<Building>();
        foreach (var b in UnityEngine.Object.FindObjectsByType<Building>(FindObjectsSortMode.None))
            if (b != null && b.CanTakeDamage
                && b.buildingData.category != BuildingCategory.Infrastructure) cands.Add(b);
        cands.Sort((a, b) => Vector2.Distance(transform.position, a.transform.position)
                                   .CompareTo(Vector2.Distance(transform.position, b.transform.position)));

        var reach = ReachabilityMap.Current;
        var breach = canBreach ? (canBuild ? _breachBuildFinder : _breachFinder) : (canBuild ? _buildFinder : null);
        for (int i = 0; i < Mathf.Min(cands.Count, MAX_BREACH_TARGETS); i++)
        {
            var bf = FootOf(cands[i].transform.position);
            List<Vector2Int> p = null;
            if (reach == null || reach.IsReachable(foot, bf) || reach.IsReachable(foot, bf + Vector2Int.up))
                p = FindWalkPath(foot, bf);
            if (p != null) { TargetBuilding = cands[i]; _path.AddRange(p); return true; }
            if (breach == null) continue;
            p = FindForcedPath(breach, foot, bf);
            if (p == null) continue;
            _routeFinder = breach;
            _path.AddRange(p);
            if (StopBeforeBlocker(foot, cands[i])) return true;
        }
        return false;
    }

    private List<Vector2Int> FindWalkPath(Vector2Int from, Vector2Int goal) =>
        _walkFinder.FindPath(from, goal, null, logFailure: false,
            canUseStep: _blockedFloors.Count == 0 ? null : tile => CanUseFloorStep(_walkFinder, tile));

    private bool IsBlockingBuilding(Building b)
    {
        var c = FootOf(b.transform.position);
        return _finderMap != null && (_finderMap.DoesTileBlockMovement(c.x, c.y) || b.GetComponent<Door>() != null);
    }

    private Building FirstClosedDoorOnPath()
    {
        foreach (var c in _path)
        {
            var b = Building.GetBuildingAt(c);
            if (b == null || !b.CanTakeDamage) continue;
            var door = b.GetComponent<Door>();
            if (door != null && !door.IsPassable) return b;
        }
        return null;
    }

    private Building FirstBlockingBuildingOnPath()
    {
        foreach (var c in _path)
        {
            var b = BlockingBuildingAt(c);
            if (b != null) return b;
        }
        return null;
    }

    /// <summary>그 칸에 서는 몸(두 칸)을 막는, 부술 수 있는 건물</summary>
    private static Building BlockingBuildingAt(Vector2Int c)
    {
        var map = _finderMap;
        for (int dy = 0; dy <= 1; dy++)
        {
            var cell = c + new Vector2Int(0, dy);
            if (!TilePathfinder.IsBreachable(cell)) continue;
            var b = Building.GetBuildingAt(cell);
            bool blocks = map.DoesTileBlockMovement(cell.x, cell.y) || map.TileGrid[cell.x, cell.y] != 0
                          || (b.GetComponent<Door>() != null && !b.GetComponent<Door>().IsPassable);
            if (blocks) return b;
        }
        return null;
    }

    /// <summary>
    /// 찾은 길을 첫 막는 건물(없으면 fallback) 앞에서 자르고 그 건물을 노린다.
    /// 이미 그 앞인데 칠 수 없으면 첫걸음을 바꿔 한 번 더 찾는다. 그래도 없으면 길과 목표를 비우고 false.
    /// </summary>
    private bool StopBeforeBlocker(Vector2Int foot, Building fallback = null)
    {
        for (bool detoured = false; ; detoured = true)
        {
            var goal = _path.Count > 0 ? _path[_path.Count - 1] : foot;
            TargetBuilding = FirstBlockingBuildingOnPath() ?? fallback;
            if (TargetBuilding == null) return true;
            TrimPathBefore(TargetBuilding);
            if (_path.Count > 0 || CanAttackFromHere(TargetBuilding) ||
                (_targetEmployee != null && CanAttackFromHere(_targetEmployee))) return true;

            var detour = detoured ? null : FindDetour(foot, goal);
            if (detour != null) { _path.AddRange(detour); continue; }
            TargetEmployee = null;
            TargetBuilding = null;
            _routeFinder = _walkFinder;
            _digPath = false;
            return false;
        }
    }

    private bool CanAttackFromHere(Component target) =>
        CanRaidAttackFrom == null || CanRaidAttackFrom(transform.position, target);

    /// <summary>여기서 칠 수 없는 건물에 막힌 첫걸음을 빼고 같은 목표로 다시 찾은 길</summary>
    private List<Vector2Int> FindDetour(Vector2Int foot, Vector2Int goal)
    {
        var blocked = new HashSet<Vector2Int>();
        foreach (var next in _routeFinder.GetMovementNeighbors(foot))
        {
            var b = BlockingBuildingAt(next);
            if (b != null && !CanAttackFromHere(b)) blocked.Add(next);
        }
        return blocked.Contains(goal) ? null : FindForcedPath(_routeFinder, foot, goal, blocked);
    }

    /// <summary>부술 건물 앞에서 멈추도록 그 건물 칸부터 뒤는 지운다</summary>
    private void TrimPathBefore(Building b)
    {
        for (int i = 0; i < _path.Count; i++)
            if (Building.GetBuildingAt(_path[i]) == b || Building.GetBuildingAt(_path[i] + Vector2Int.up) == b)
            {
                // 뛰어올라야 하는 첫 칸의 머리 위가 그 건물이면 그 칸은 남긴다 — 아래에 서서는 손이 닿지 않아 끝없이 멈춰 있었다
                if (i == 0 && _path[0].y > _lastPathCell.y && Building.GetBuildingAt(_path[0]) != b) i++;
                _path.RemoveRange(i, _path.Count - i);
                return;
            }
    }

    /// <summary>
    /// 경로를 따라 몸을 움직인다 — 가로 속도, 높은 경유점이면 도약, 바로 위면 사다리 오르기.
    /// 경로가 없으면 false (호출한 쪽이 예전 방식대로 움직인다).
    /// </summary>
    public bool Steer(float moveSpeed)
    {
        if (_rb == null || _path.Count == 0) { StopClimb(); return false; }

        // 지형을 파는 중 — 제자리
        var dig = PendingDig;
        if (dig.HasValue && InBuildReach(dig.Value, DIG_REACH))
        {
            StopClimb();
            _rb.linearVelocity = new Vector2(0f, _rb.linearVelocity.y);
            return true;
        }

        // 발판을 까는 중 — 제자리
        var floor = PendingFloor;
        if (floor.HasValue && InBuildReach(floor.Value))
        {
            StopClimb();
            _rb.linearVelocity = new Vector2(0f, _rb.linearVelocity.y);
            return true;
        }

        var wp = _path[0];
        var foot = Foot;
        float dx = wp.x + 0.5f - transform.position.x;

        // 사다리 칸에 있거나 사다리로 오르내림 — 중력을 끄고 경유점 쪽으로 타고 간다 (사다리 콜라이더는 OnCollisionEnter2D에서 무시)
        // 같은 높이로 사다리를 벗어날 때도 이 방식이어야 사다리 꼭대기 옆 바닥 모서리에 걸리지 않는다
        // 발 칸은 몸 중심 기준이라 실제 발보다 한 칸 위로 잡힐 수 있다 — 바로 아래 사다리 꼭대기도 본다
        bool ladderHere = IsClimbable(foot) || IsClimbable(foot + Vector2Int.up) || IsClimbable(foot + Vector2Int.down);
        // 공중에서 현재 칸보다 낮은 칸을 출발점으로 잡았더라도, 사다리 진입로가 열릴 때까지 떨어진다.
        bool enteringLadder = wp.y != foot.y && IsClimbable(wp)
            && (wp.y > foot.y || wp.x == foot.x || _walkFinder.HasClearDropEntry(foot, wp));
        if (ladderHere || enteringLadder)
        {
            _climbing = true;
            _rb.gravityScale = 0f;
            float dy = wp.y + 0.35f - transform.position.y; // 몸 중심이 발보다 약 0.27 위 — 바닥 모서리를 넘을 만큼
            // 사다리 칸으로 옮기고 → 높이를 맞추고 → 경유점 칸으로 (대각선으로 가면 위아래 바닥 모서리에 걸린다)
            int climbX = wp.y > foot.y ? (ladderHere ? foot.x : wp.x) : (IsClimbable(wp) || IsClimbable(wp + Vector2Int.up) ? wp.x : foot.x);
            float toClimbX = climbX + 0.5f - transform.position.x;
            float cvx, cvy;
            if (Mathf.Abs(dy) > 0.1f && Mathf.Abs(toClimbX) > 0.1f) { cvx = toClimbX * 4f; cvy = 0f; }
            else if (Mathf.Abs(dy) > 0.1f) { cvx = toClimbX * 4f; cvy = dy * 4f; }
            else { cvx = dx * 4f; cvy = dy * 4f; }
            _rb.linearVelocity = new Vector2(Mathf.Clamp(cvx, -moveSpeed, moveSpeed), Mathf.Clamp(cvy, -CLIMB_SPEED, CLIMB_SPEED));
            return true;
        }
        StopClimb();

        // 사다리 진입에 해당하지 않는 위쪽 경유점 아래에서는 옆 칸으로 물러나 도약한다.
        if (wp.x == foot.x && wp.y > foot.y)
        {
            float away = dx > 0f ? -1f : 1f;
            // 물러날 쪽이 벽이면 반대쪽으로 — 벽만 밀며 서 있게 된다
            if (EnsureFinders() && !_walkFinder.IsSpaceClear(foot.x + (int)away, foot.y, allowDestruction: false)) away = -away;
            _rb.linearVelocity = new Vector2(away * moveSpeed, _rb.linearVelocity.y);
            return true;
        }

        float dir = Mathf.Abs(dx) > 0.05f ? Mathf.Sign(dx) : 0f;
        float vy = _rb.linearVelocity.y;
        bool grounded = Mathf.Abs(vy) < 0.05f;
        if (wp.y > foot.y && grounded)
        {
            float h = wp.y - foot.y + 0.4f;
            float g = Mathf.Abs(Physics2D.gravity.y * _rb.gravityScale);
            vy = Mathf.Sqrt(2f * g * h);
        }
        // 옆면에 몸을 밀어붙이면 마찰로 붙어 오르지도 떨어지지도 못한다 — 몸 높이의 옆 칸이 막혀 있으면 제 칸 가운데서 수직으로만
        // 몸 중심이 턱 높이를 넘었어도 발끝이 걸리면 마찬가지라 발끝부터 본다
        float vx = dir * moveSpeed;
        if (dir != 0f && EnsureFinders())
        {
            int sideX = foot.x + (int)dir;
            float reach = BODY_RADIUS * Mathf.Abs(transform.lossyScale.x) - 0.06f;
            int top = Mathf.Max(wp.y - 1, Mathf.FloorToInt(transform.position.y + reach));
            for (int y = Mathf.FloorToInt(transform.position.y - reach); y <= top; y++)
                if (!_walkFinder.IsSpaceClear(sideX, y, allowDestruction: false))
                {
                    vx = (foot.x + 0.5f - transform.position.x) * 4f;
                    break;
                }
        }
        _rb.linearVelocity = new Vector2(vx, vy);
        return true;
    }

    /// <summary>땅에 선 채로 다음 경유점이 한 걸음(옆 1칸·위 2칸)보다 멀다 — 떨어지거나 밀려 길에서 벗어났다</summary>
    private bool OffPath()
    {
        if (_path.Count == 0 || _rb == null || Mathf.Abs(_rb.linearVelocity.y) > 0.05f ||
            Foot == _lastPathCell || !_walkFinder.IsValidPosition(Foot)) return false;
        var wp = _path[0];
        var foot = Foot;
        return Mathf.Abs(wp.x - foot.x) > 1 || wp.y - foot.y > 2;
    }

    private static bool IsClimbable(Vector2Int c)
    {
        var ft = FloorTile.GetFloorTileAt(c);
        return (ft != null && ft.AllowsVerticalMovement()) || Building.AllowsVerticalMovementAt(c);
    }

    private void StopClimb()
    {
        if (!_climbing || _rb == null) return;
        _climbing = false;
        _rb.gravityScale = _baseGravity;
    }

    /// <summary>건물까지의 거리 (가장 가까운 칸 기준)</summary>
    public static float DistanceToBuilding(Vector3 from, Building b)
    {
        if (b == null) return float.MaxValue;
        var size = b.buildingData != null ? b.buildingData.size : Vector2Int.one;
        Vector3 p = b.transform.position;
        float cx = Mathf.Clamp(from.x, p.x, p.x + size.x);
        float cy = Mathf.Clamp(from.y, p.y, p.y + size.y);
        return Vector2.Distance(from, new Vector2(cx, cy));
    }

    private void OnDisable() => StopClimb();

    /// <summary>
    /// 길찾기상 지나갈 수 있는 것(나무·식물·통과 건물)에 몸이 걸리면 그 충돌을 끈다. 떨어진 아이템은 레이어 충돌 매트릭스에서 이미 꺼져 있다.
    /// 지형·바닥 타일·막는 건물·발판 건물·문은 그대로 부딪힌다.
    /// </summary>
    private void OnCollisionEnter2D(Collision2D c)
    {
        if (PassesThrough(c.collider)) Physics2D.IgnoreCollision(c.otherCollider, c.collider);
    }

    private const float SPAWN_OVERLAP_RADIUS = 0.6f; // 가장 큰 적의 몸보다 조금 넓게

    /// <summary>
    /// 나타난(불러온) 자리에 이미 겹친 나무·식물은 첫 물리 스텝 전에 충돌을 끈다.
    /// OnCollisionEnter2D는 한 번 밀려난 뒤에 불려서, 그 한 번에 땅속으로 들어갔다.
    /// </summary>
    private void Start()
    {
        if (!TryGetComponent(out Collider2D own) || !EnsureFinders()) return;
        foreach (var other in Physics2D.OverlapCircleAll(transform.position, SPAWN_OVERLAP_RADIUS))
            if (other != own && !other.isTrigger && PassesThrough(other)) Physics2D.IgnoreCollision(own, other);
    }

    private static bool PassesThrough(Collider2D other)
    {
        if (other is TilemapCollider2D || other is CompositeCollider2D) return false;
        if (other.attachedRigidbody != null && other.attachedRigidbody.bodyType == RigidbodyType2D.Dynamic) return false;
        var floorTile = other.GetComponentInParent<FloorTile>();
        if (floorTile != null) return floorTile.AllowsVerticalMovement(); // 사다리는 타고 지나간다
        if (other.GetComponentInParent<Door>() != null) return false;

        var b = other.GetComponentInParent<Building>();
        if (b == null || _finderMap == null) return true;
        var cell = FootOf(b.transform.position);
        return !_finderMap.DoesTileBlockMovement(cell.x, cell.y) && !_finderMap.IsFloorSupport(cell.x, cell.y);
    }

}
