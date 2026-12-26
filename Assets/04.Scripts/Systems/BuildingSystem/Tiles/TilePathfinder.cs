using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 타일 기반 A* 길찾기 시스템
/// 직원은 2칸 높이를 차지하므로, 이동 시 수직 2칸 공간이 필요합니다.
///
/// 성능 최적화:
///   - openList: 이진 최소 힙(MinHeap) — 매 반복 O(log n) 추출
///   - openSet:  Dictionary — O(1) 멤버십 확인 (List.Contains 대체)
///   - closedSet: HashSet — O(1) 방문 확인
/// </summary>
public class TilePathfinder
{
    private GameMap gameMap;
    private readonly Vector2Int? removedTerrain;
    private const int EMPLOYEE_HEIGHT = 2;

    // 물리로 움직이는 적은 낙하 진입로와 도약할 머리 위 공간이 필요하다.
    internal bool RequirePhysicalClearance { get; set; }

    /// <summary>
    /// 돌파 모드 (적 전용 인스턴스) — 플레이어가 지은 건물(벽·문·바닥 등)을 비용을 치르고 지나갈 수 있는 칸으로 본다.
    /// 길이 막혔을 때 "어느 건물을 부수면 닿는가"를 찾는 데 쓴다. 자연 지형은 그대로 막힌다.
    /// </summary>
    public bool BreachMode;

    /// <summary>돌파 모드에서 건물 한 칸을 지나가는 추가 비용 — 돌아가는 길이 있으면 그쪽을 고른다</summary>
    private const float BREACH_COST = 12f;

    /// <summary>
    /// 발판 모드 (적 전용 인스턴스) — 발밑이 빈 칸도 "발판을 깔면 설 수 있는 칸"으로 보고 비용을 치르고 지나간다.
    /// 낭떠러지에 다리를 놓거나 높은 벽 앞에 계단을 쌓는 길을 찾는다. 돌파 모드와 같이 켜면 더 싼 쪽을 섞어 고른다.
    /// </summary>
    public bool BuildMode;

    /// <summary>발판 모드에서 발판 한 칸을 까는 추가 비용 (건물 한 칸 돌파 12보다 조금 싸다)</summary>
    private const float BUILD_COST = 10f;

    /// <summary>
    /// 굴착 모드 (적 전용, 마지막 수단) — 캘 수 있는 자연 지형 칸을 비용을 치르고 지나가는 칸으로 본다.
    /// 돌파·발판으로도 닿지 않는 막힌 굴에서 직원 쪽으로 파고드는 길을 찾는다.
    /// </summary>
    public bool DigMode;

    /// <summary>굴착 모드에서 지형 한 칸을 파는 추가 비용</summary>
    private const float DIG_COST = 6f;

    /// <summary>적이 파낼 수 있는 자연 지형 칸인지 (건물 칸·캘 수 없는 암반 제외)</summary>
    public bool IsDiggable(Vector2Int pos)
    {
        if (!IsInBounds(pos)) return false;
        int id = gameMap.TileGrid[pos.x, pos.y];
        if (id == 0 || Building.GetBuildingAt(pos) != null) return false;
        var def = TileDefinitionLookup.Find(id);
        return def != null && def.isMineable;
    }

    /// <summary>발판 모드에서 뛰어내릴 수 있는 최대 높이</summary>
    private const int MAX_ENEMY_DROP = 8;

    /// <summary>발판을 깔 수 있는 빈 칸인지 (지형·건물·바닥 타일·용암 없음)</summary>
    private bool IsFloorBuildable(int x, int y)
    {
        var p = new Vector2Int(x, y);
        return IsInBounds(p) && gameMap.TileGrid[x, y] == 0 && !gameMap.IsTileOccupied(x, y)
               && !FloorTile.HasFloorTileAt(p) && Building.GetBuildingAt(p) == null && !FluidManager.IsLavaAt(x, y);
    }

    /// <summary>발판 모드에서 이 칸에 서려면 발밑에 발판을 새로 깔아야 하는지</summary>
    public bool NeedsBuiltFloor(Vector2Int pos)
    {
        if (!BuildMode || pos.y < 1 || !IsInBounds(pos)) return false;
        return !HasFooting(pos.x, pos.y) && IsFloorBuildable(pos.x, pos.y - 1);
    }

    /// <summary>플레이어가 지은, 부술 수 있는 건물이 그 칸에 있는지</summary>
    public static bool IsBreachable(Vector2Int pos)
    {
        var b = Building.GetBuildingAt(pos);
        return b != null && b.CanTakeDamage;
    }

    // ── 최소 힙 ─────────────────────────────────────────────────────────

    private class PathNode
    {
        public Vector2Int position;
        public PathNode parent;
        public float gCost;
        public float hCost;
        public float fCost => gCost + hCost;
        public int heapIndex; // 힙 내 위치 추적용

        public PathNode(Vector2Int pos)
        {
            position = pos;
        }
    }

    /// <summary>
    /// fCost 기준 이진 최소 힙.
    /// 동일 fCost는 hCost로 2차 정렬합니다.
    /// </summary>
    private class MinHeap
    {
        private readonly List<PathNode> _items = new List<PathNode>();

        public int Count => _items.Count;

        public void Push(PathNode node)
        {
            node.heapIndex = _items.Count;
            _items.Add(node);
            BubbleUp(_items.Count - 1);
        }

        public PathNode Pop()
        {
            PathNode top = _items[0];
            int last = _items.Count - 1;
            _items[0] = _items[last];
            _items[0].heapIndex = 0;
            _items.RemoveAt(last);
            if (_items.Count > 0) SiftDown(0);
            return top;
        }

        /// <summary>노드의 비용이 낮아졌을 때 힙 순서를 복원합니다.</summary>
        public void UpdateNode(PathNode node)
        {
            BubbleUp(node.heapIndex);
        }

        private void BubbleUp(int i)
        {
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (Compare(_items[i], _items[parent]) < 0)
                {
                    Swap(i, parent);
                    i = parent;
                }
                else break;
            }
        }

        private void SiftDown(int i)
        {
            int count = _items.Count;
            while (true)
            {
                int left  = 2 * i + 1;
                int right = 2 * i + 2;
                int smallest = i;

                if (left  < count && Compare(_items[left],  _items[smallest]) < 0) smallest = left;
                if (right < count && Compare(_items[right], _items[smallest]) < 0) smallest = right;

                if (smallest == i) break;
                Swap(i, smallest);
                i = smallest;
            }
        }

        private void Swap(int a, int b)
        {
            PathNode tmp = _items[a];
            _items[a] = _items[b];
            _items[b] = tmp;
            _items[a].heapIndex = a;
            _items[b].heapIndex = b;
        }

        private static int Compare(PathNode a, PathNode b)
        {
            int c = a.fCost.CompareTo(b.fCost);
            return c != 0 ? c : a.hCost.CompareTo(b.hCost);
        }
    }

    // ────────────────────────────────────────────────────────────────────

    public TilePathfinder(GameMap map)
        : this(map, null)
    {
    }

    internal TilePathfinder(GameMap map, Vector2Int? removedTerrain)
    {
        gameMap = map;
        this.removedTerrain = removedTerrain;
    }

    /// <summary>PathOptions 없이 탐색 (기존 호환용).</summary>
    public List<Vector2Int> FindPath(Vector2Int start, Vector2Int goal)
    {
        return FindPath(start, goal, null);
    }

    internal float GetPathCost(Vector2Int start, Vector2Int goal, bool allowGoalFallback, PathOptions options)
    {
        if (start == goal && IsValidPosition(start) && options?.Allows(start) != false) return 0f;

        var path = FindPath(start, goal, options, allowGoalFallback, logFailure: false);
        if (path == null) return float.PositiveInfinity;

        float cost = 0f;
        foreach (var tile in path)
        {
            cost += GetMovementCost(start, tile);
            start = tile;
        }
        return cost;
    }

    /// <summary>
    /// PathOptions를 적용하여 A* 탐색합니다.
    /// options가 null이면 제한 없는 전역 탐색을 수행합니다.
    /// </summary>
    public List<Vector2Int> FindPath(Vector2Int start, Vector2Int goal, PathOptions options,
        bool allowGoalFallback = true, bool logFailure = true, System.Predicate<Vector2Int> canUseStep = null)
    {
        if (options?.Allows(goal) == false) return null;
        if (!IsValidPosition(goal))
        {
            if (!allowGoalFallback) return null;
            Vector2Int? nearestValid = FindNearestValidPosition(goal, options);
            if (nearestValid.HasValue)
                goal = nearestValid.Value;
            else
                return null;
        }

        if (!IsValidPosition(start))
        {
            // 건설된 타일 위에 서 있을 수 있음 — 한 칸 위로 보정 시도
            Vector2Int startAbove = new Vector2Int(start.x, start.y + 1);
            if (IsValidPosition(startAbove))
            {
                if (logFailure) Debug.LogWarning($"[Pathfinder] 시작 위치 보정: {start} → {startAbove}");
                start = startAbove;
            }
            else
            {
                if (logFailure) Debug.LogWarning($"[Pathfinder] 시작 위치가 유효하지 않음: {start}");
                return null;
            }
        }

        var openHeap = new MinHeap();
        var openSet  = new Dictionary<Vector2Int, PathNode>();  // O(1) 멤버십
        var closedSet = new HashSet<Vector2Int>();
        var allNodes  = new Dictionary<Vector2Int, PathNode>();

        PathNode startNode = new PathNode(start) { gCost = 0, hCost = GetHeuristic(start, goal) };
        openHeap.Push(startNode);
        openSet[start]  = startNode;
        allNodes[start] = startNode;

        int iterations  = 0;
        const int MAX   = 10000;

        while (openHeap.Count > 0 && iterations < MAX)
        {
            iterations++;
            // 발판 모드는 하늘까지 칸이라, 막힌 굴 속 목표면 반복 상한까지 헛돈다 — 목표 쪽이 막혔는지 먼저 본다
            if (iterations == SEAL_CHECK_AT && BuildMode && !DigMode && IsGoalSealed(start, goal)) return null;

            PathNode current = openHeap.Pop();
            openSet.Remove(current.position);

            if (current.position == goal)
                return ReconstructPath(current);

            closedSet.Add(current.position);

            var steps = GetSteps(current.position);
            for (int i = 0; i < steps.to.Count; i++)
            {
                Vector2Int neighbor = steps.to[i];
                if (closedSet.Contains(neighbor) || canUseStep?.Invoke(neighbor) == false) continue;

                float moveCost = AllowsStep(current.position, neighbor, options) ? steps.cost[i] : float.MaxValue;
                if (moveCost >= float.MaxValue) continue; // 완전 차단 타일 건너뜀

                float tentativeG = current.gCost + moveCost;

                PathNode neighborNode;
                if (!allNodes.TryGetValue(neighbor, out neighborNode))
                {
                    neighborNode = new PathNode(neighbor);
                    allNodes[neighbor] = neighborNode;
                }

                if (tentativeG >= neighborNode.gCost && openSet.ContainsKey(neighbor))
                    continue;

                neighborNode.parent = current;
                neighborNode.gCost  = tentativeG;
                neighborNode.hCost  = GetHeuristic(neighbor, goal);

                if (openSet.ContainsKey(neighbor))
                {
                    openHeap.UpdateNode(neighborNode);
                }
                else
                {
                    openHeap.Push(neighborNode);
                    openSet[neighbor] = neighborNode;
                }
            }
        }

        if (!logFailure || BreachMode || BuildMode || DigMode) return null;
        if (iterations >= MAX)
            Debug.LogWarning($"[Pathfinder] 최대 반복 횟수 초과: {start} -> {goal}");
        else
            Debug.LogWarning($"[Pathfinder] 경로 없음: {start} -> {goal}");

        return null;
    }

    /// <summary>start에서 걸어갈 수 있는 칸 가운데 조건에 맞는, 길 비용이 가장 적은 칸</summary>
    internal bool TryFindNearest(Vector2Int start, System.Predicate<Vector2Int> match, out Vector2Int found)
    {
        found = default;
        if (!IsValidPosition(start)) start += Vector2Int.up; // FindPath와 같은 시작 위치 보정
        if (!IsValidPosition(start)) return false;

        var heap = new MinHeap();
        var nodes = new Dictionary<Vector2Int, PathNode> { [start] = new PathNode(start) };
        var closed = new HashSet<Vector2Int>();
        heap.Push(nodes[start]);
        while (heap.Count > 0)
        {
            var current = heap.Pop();
            if (match(current.position)) { found = current.position; return true; }
            closed.Add(current.position);
            foreach (var next in GetNeighbors(current.position))
            {
                if (closed.Contains(next)) continue;
                float cost = GetMovementCost(current.position, next);
                if (cost >= float.MaxValue) continue;
                cost += current.gCost;
                if (nodes.TryGetValue(next, out var node))
                {
                    if (cost >= node.gCost) continue;
                    node.gCost = cost;
                    heap.UpdateNode(node);
                }
                else
                {
                    node = nodes[next] = new PathNode(next) { gCost = cost };
                    heap.Push(node);
                }
            }
        }
        return false;
    }

    /// <summary>발판 모드 탐색이 이만큼 돌고도 못 찾으면 목표가 막혔는지 확인한다</summary>
    private const int SEAL_CHECK_AT = 500;
    /// <summary>막힘 확인에서 훑는 최대 칸 수 — 넘으면 트인 곳으로 보고 탐색을 계속한다</summary>
    private const int SEAL_CHECK_CELLS = 400;

    /// <summary>
    /// 목표에서 거꾸로 훑어 출발 칸에 닿기 전에 막다른지 (발판 모드 이동 규칙보다 느슨하게 봐서, 갈 수 있는 길을 막혔다고 하지 않는다).
    /// </summary>
    private bool IsGoalSealed(Vector2Int start, Vector2Int goal)
    {
        var seen = new HashSet<Vector2Int> { goal };
        var queue = new Queue<Vector2Int>();
        queue.Enqueue(goal);
        while (queue.Count > 0)
        {
            var cell = queue.Dequeue();
            for (int dx = -1; dx <= 1; dx++)
            {
                // 옆 칸에서 위아래 2칸까지 걸어오거나 MAX_ENEMY_DROP칸 위에서 뛰어내린다. 같은 열은 한 칸씩
                int low = dx == 0 ? -1 : -2, high = dx == 0 ? 1 : MAX_ENEMY_DROP;
                for (int dy = low; dy <= high; dy++)
                {
                    var from = new Vector2Int(cell.x + dx, cell.y + dy);
                    if (seen.Contains(from)) continue;
                    if (from == start) return false;
                    if (!IsValidPosition(from)) continue;
                    if (seen.Count >= SEAL_CHECK_CELLS) return false;
                    seen.Add(from);
                    queue.Enqueue(from);
                }
            }
        }
        return true;
    }

    private Vector2Int? FindNearestValidPosition(Vector2Int target, PathOptions options)
    {
        for (int radius = 1; radius <= 3; radius++)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                for (int dy = -radius; dy <= radius; dy++)
                {
                    if (Mathf.Abs(dx) != radius && Mathf.Abs(dy) != radius) continue;

                    Vector2Int candidate = target + new Vector2Int(dx, dy);
                    if (IsValidPosition(candidate) && options?.Allows(candidate) != false)
                        return candidate;
                }
            }
        }
        return null;
    }

    private List<Vector2Int> ReconstructPath(PathNode endNode)
    {
        var path = new List<Vector2Int>();
        PathNode current = endNode;
        while (current != null)
        {
            path.Add(current.position);
            current = current.parent;
        }
        path.Reverse();
        if (path.Count > 0) path.RemoveAt(0);
        return path;
    }

    private float GetHeuristic(Vector2Int from, Vector2Int to)
    {
        float h = Mathf.Abs(to.x - from.x) + Mathf.Abs(to.y - from.y);
        // 굴착 모드는 거의 모든 칸이 지나갈 수 있어 탐색이 넓게 퍼진다 — 목표 쪽으로 기울여(최적은 포기) 빨리 찾는다
        return DigMode ? h * DIG_COST : h;
    }

    // 한 프레임에 길을 수백 번 찾아도 칸마다 이웃·비용을 한 번만 셈한다. 용암·물은 NavVersion에 안 잡혀 프레임이 바뀌면 버린다.
    private static readonly Dictionary<Vector2Int, (List<Vector2Int> to, float[] cost)> stepCache =
        new Dictionary<Vector2Int, (List<Vector2Int> to, float[] cost)>();
    private static (GameMap map, int frame, int navVersion) stepCacheKey;

    /// <summary>이 칸에서 갈 수 있는 이웃 칸과 걸음 비용 (구역 제한 미적용). 돌려준 목록을 고치지 말 것</summary>
    private (List<Vector2Int> to, float[] cost) GetSteps(Vector2Int pos)
    {
        // 이동 규칙이 다른 탐색(적·캐낸 뒤 가정)은 기억을 함께 쓰지 않는다
        bool shared = !RequirePhysicalClearance && !BreachMode && !BuildMode && !DigMode && removedTerrain == null;
        if (shared)
        {
            var key = (gameMap, Time.frameCount, gameMap.NavVersion);
            if (!key.Equals(stepCacheKey))
            {
                stepCache.Clear();
                stepCacheKey = key;
            }
            else if (stepCache.TryGetValue(pos, out var known)) return known;
        }

        var to = GetNeighbors(pos);
        var cost = new float[to.Count];
        for (int i = 0; i < cost.Length; i++) cost[i] = GetMovementCost(pos, to[i]);
        if (shared) stepCache[pos] = (to, cost);
        return (to, cost);
    }

    private List<Vector2Int> GetNeighbors(Vector2Int pos)
    {
        var neighbors = new List<Vector2Int>();

        Vector2Int[] horizontalDirs = { new Vector2Int(1, 0), new Vector2Int(-1, 0) };

        foreach (var dir in horizontalDirs)
        {
            TryAdd(neighbors, pos, pos + dir);
            TryAdd(neighbors, pos, pos + dir + new Vector2Int(0,  1));
            TryAdd(neighbors, pos, pos + dir + new Vector2Int(0,  2));
            TryAdd(neighbors, pos, pos + dir + new Vector2Int(0, -1));
            TryAdd(neighbors, pos, pos + dir + new Vector2Int(0, -2));

            // 발판 모드(적)는 높은 곳에서 그냥 뛰어내린다 — 내려가는 계단까지 깔지 않게
            if (BuildMode && IsSpaceClear(pos.x + dir.x, pos.y) && IsSpaceClear(pos.x + dir.x, pos.y + 1))
                for (int drop = 3; drop <= MAX_ENEMY_DROP; drop++)
                {
                    var to = pos + dir + new Vector2Int(0, -drop);
                    if (!IsInBounds(to) || !IsSpaceClear(to.x, to.y + EMPLOYEE_HEIGHT)) break; // 떨어질 길이 막힘
                    if (CanStandAt(to.x, to.y) && HasFooting(to.x, to.y)) { neighbors.Add(to); break; }
                }
        }

        TryAdd(neighbors, pos, pos + new Vector2Int(0,  1));
        TryAdd(neighbors, pos, pos + new Vector2Int(0, -1));
        if (RequirePhysicalClearance) TryAdd(neighbors, pos, pos + new Vector2Int(0, 2));

        return neighbors;
    }

    private void TryAdd(List<Vector2Int> list, Vector2Int from, Vector2Int to)
    {
        if (CanMoveTo(from, to)) list.Add(to);
    }

    private bool CanMoveTo(Vector2Int from, Vector2Int to)
    {
        if (!IsInBounds(to))       return false;
        if (!IsValidPosition(to))  return false;

        int heightDiff     = to.y - from.y;
        int horizontalDiff = Mathf.Abs(to.x - from.x);

        if (heightDiff == 0 && horizontalDiff == 1)
            return CanWalkHorizontally(from, to);

        if (horizontalDiff == 1 && Mathf.Abs(heightDiff) <= 2)
            return CanMoveDiagonal(from, to, heightDiff);

        if (horizontalDiff == 0 && Mathf.Abs(heightDiff) == 1)
            return heightDiff > 0 ? CanClimbUp(to) : CanClimbDown(from, to);

        // 물리로 움직이는 적은 빈 칸 하나를 사이에 둔 사다리에 바로 올라탈 수 있다.
        if (RequirePhysicalClearance && horizontalDiff == 0 && heightDiff == 2)
            return !IsLadder(from + Vector2Int.up) &&
                IsSpaceClear(from.x, from.y + 1, allowDestruction: false) && CanClimbUp(to);

        return false;
    }

    private bool CanMoveDiagonal(Vector2Int from, Vector2Int to, int heightDiff)
    {
        if (!IsValidPosition(to))    return false;
        if (Mathf.Abs(heightDiff) > 2) return false;
        if (heightDiff < 0 && RequirePhysicalClearance && !HasClearDropEntry(from, to)) return false;

        if (heightDiff > 0)
        {
            if (RequirePhysicalClearance && !IsLadder(from) && !IsLadder(to))
            {
                // 턱 아래에서는 옆 칸으로 들어가기 전에 현재 칸에서 턱 높이까지 올라야 한다.
                // 굴착 모드는 머리 위를 파고 오른다 (EnemyNavigator.PendingDig가 그 칸을 판다)
                for (int y = from.y + EMPLOYEE_HEIGHT; y <= to.y; y++)
                    if (!IsSpaceClear(from.x, y, allowDestruction: false) && !CanDigThrough(from.x, y)) return false;
            }
            for (int y = from.y + 1; y <= to.y; y++)
                if (!IsSpaceClear(to.x, y + EMPLOYEE_HEIGHT - 1)) return false;
        }

        return true;
    }

    internal bool HasClearDropEntry(Vector2Int from, Vector2Int to)
    {
        for (int y = to.y + EMPLOYEE_HEIGHT; y < from.y + EMPLOYEE_HEIGHT; y++)
            if (!IsSpaceClear(to.x, y, allowDestruction: false) && !CanDigThrough(to.x, y)) return false;

        return true;
    }

    /// <summary>
    /// 굴착 모드에서 몸이 지나갈 자연 지형 — 파고 지나간다고 본다.
    /// 이게 없으면 기둥 꼭대기·좁은 턱에 선 땅굴 적은 옆 칸 위가 지형으로 막혀 내려가지도 오르지도 못해
    /// 이웃 칸이 0개가 되고, 경로를 못 찾은 채 습격이 끝날 때까지 서 있었다.
    /// </summary>
    private bool CanDigThrough(int x, int y) => DigMode && IsDiggable(new Vector2Int(x, y));

    private bool CanWalkHorizontally(Vector2Int from, Vector2Int to)
        => IsValidPosition(to);

    private bool CanClimbUp(Vector2Int to)
    {
        if (!IsLadder(to)) return false;

        for (int i = 1; i <= EMPLOYEE_HEIGHT; i++)
            if (!IsSpaceClear(to.x, to.y + i)) return false;

        return true;
    }

    private bool CanClimbDown(Vector2Int from, Vector2Int to)
    {
        FloorTile currentLadder = FloorTile.GetFloorTileAt(new Vector2Int(from.x, from.y + 1));
        FloorTile toLadder      = FloorTile.GetFloorTileAt(to);

        bool hasLadder = (currentLadder != null && currentLadder.AllowsVerticalMovement()) ||
                         (toLadder      != null && toLadder.AllowsVerticalMovement());

        if (hasLadder)        return IsValidPosition(to);
        if (from.y - to.y == 1) return IsValidPosition(to);
        return false;
    }

    internal bool IsSpaceClear(int x, int y, bool allowDestruction = true)
    {
        var tile = new Vector2Int(x, y);
        if (!IsInBounds(tile)) return false;
        if (allowDestruction && BreachMode && IsBreachable(tile)) return true;
        if (allowDestruction && DigMode && IsDiggable(tile)) return true;

        int tileId = removedTerrain == tile ? 0 : gameMap.TileGrid[x, y];
        if (tileId == 0)
        {
            if (gameMap.DoesTileBlockMovement(x, y)) return false;
            // 다리·캣워크 같은 설치 타일은 지형 그리드에서 공기여도 몸이 통과할 수 없다.
            return !HasBlockingFloorTile(tile);
        }

        FloorTile floorTile = FloorTile.GetFloorTileAt(tile);
        if (floorTile != null && floorTile.IsPassable()) return true;
        return gameMap.IsLadder(x, y);
    }

    private bool CanStandAt(int x, int y)
    {
        if (!IsInBounds(new Vector2Int(x, y))) return false;
        if (y < 1) return false;
        if (!HasFooting(x, y) && !(BuildMode && IsFloorBuildable(x, y - 1))) return false;

        for (int i = 0; i < EMPLOYEE_HEIGHT; i++)
        {
            int checkY = y + i;
            if (!IsInBounds(new Vector2Int(x, checkY))) return false;
            if (!IsSpaceClear(x, checkY))               return false;
            if (FluidManager.IsLavaAt(x, checkY))       return false; // 용암은 피해 간다 (물은 비용만 — GetMovementCost)
        }

        return true;
    }

    internal bool HasFooting(Vector2Int foot) => HasFooting(foot.x, foot.y);

    private bool HasFooting(int x, int y)
    {
        var ground = new Vector2Int(x, y - 1);
        bool hasGround = removedTerrain == ground
            ? gameMap.IsFloorSupport(x, y - 1) || FloorTile.HasFloorTileAt(ground)
            : gameMap.IsSolidGround(x, y - 1);
        return hasGround || IsLadder(new Vector2Int(x, y)) || IsLadder(ground);
    }

    internal bool IsLadder(Vector2Int tile)
    {
        if (!IsInBounds(tile)) return false;
        var floor = FloorTile.GetFloorTileAt(tile);
        return (floor != null && floor.AllowsVerticalMovement()) ||
               Building.AllowsVerticalMovementAt(tile) ||
               (removedTerrain != tile && gameMap.IsLadder(tile.x, tile.y));
    }

    internal bool HasBodyClearance(Vector2Int foot)
    {
        for (int i = 0; i < EMPLOYEE_HEIGHT; i++)
        {
            var tile = foot + new Vector2Int(0, i);
            if (!IsInBounds(tile)) return false;

            // 청사진은 경로를 막을 수 있어도 낙하를 막는 고체가 아니다.
            if (gameMap.TileGrid[tile.x, tile.y] == 0)
            {
                if (gameMap.IsFloorSupport(tile.x, tile.y) && gameMap.DoesTileBlockMovement(tile.x, tile.y))
                    return false;
                if (HasBlockingFloorTile(tile)) return false;
            }
            else if (!gameMap.IsLadder(tile.x, tile.y) && FloorTile.GetFloorTileAt(tile)?.IsPassable() != true)
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasBlockingFloorTile(Vector2Int tile) =>
        FloorTile.GetFloorTileAt(tile)?.IsPassable() == false;

    public bool IsValidPosition(Vector2Int pos) => CanStandAt(pos.x, pos.y);

    /// <summary>
    /// pos에서 한 걸음에 갈 수 있는 이웃 타일들 (순수 지형 기준 — 구역 정책 미적용).
    ///
    /// ReachabilityMap이 연결 성분을 만들 때 A*와 <b>완전히 동일한</b> 이동 규칙을 쓰도록 공개합니다.
    /// 두 규칙이 어긋나면 실제로 갈 수 있는 곳을 도달 불가로 오판하게 되므로,
    /// 이동 규칙을 바꿀 때는 반드시 GetNeighbors 하나만 고치세요.
    /// </summary>
    public List<Vector2Int> GetMovementNeighbors(Vector2Int pos) => GetNeighbors(pos);

    internal bool CanTraverseStep(Vector2Int from, Vector2Int to)
    {
        if (from == to) return IsValidPosition(to);
        if (BuildMode && from.y - to.y > 2) return GetNeighbors(from).Contains(to);
        return CanMoveTo(from, to);
    }

    private float GetMovementCost(Vector2Int from, Vector2Int to, PathOptions options = null)
    {
        float baseCost = 1f;

        FloorTile floorTile = FloorTile.GetFloorTileAt(to);
        if (floorTile != null)
        {
            float speedMult = floorTile.GetMovementSpeedMultiplier();
            if (speedMult > 0) baseCost /= speedMult;
        }
        else
        {
            // FloorTile이 없으면 일반 건물(작업대·울타리 등)의 이동속도 배율 적용
            float buildingMult = Building.GetSpeedMultiplierAt(to);
            if (buildingMult > 0) baseCost /= buildingMult;
        }

        // 물속은 느린 만큼 비싸고, 머리까지 잠기는 곳은 더 비싸다 — 마른 길이 있으면 그쪽으로 간다
        if (FluidManager.instance != null) baseCost *= FluidManager.instance.GetPathCostAt(to.x, to.y);

        int heightDifference = Mathf.Abs(to.y - from.y);
        if (heightDifference > 0) baseCost += heightDifference * 1f;

        if (BreachMode && (IsBreachable(to) || IsBreachable(to + Vector2Int.up))) baseCost += BREACH_COST;
        if (BuildMode && NeedsBuiltFloor(to)) baseCost += BUILD_COST;
        if (DigMode)
        {
            if (IsDiggable(to)) baseCost += DIG_COST;
            if (IsDiggable(to + Vector2Int.up)) baseCost += DIG_COST;
        }

        if (!AllowsStep(from, to, options)) return float.MaxValue;

        return baseCost;
    }

    internal static bool AllowsStep(Vector2Int from, Vector2Int to, PathOptions options)
    {
        if (options == null || (options.allowedZoneIds == null && !options.allowedRoomId.HasValue &&
            !options.requiredPatientZoneId.HasValue))
            return true;
        if (from == to) return true; // 구역 배정 당시 바깥에 있으면 인접한 구역 칸으로 진입 가능
        if (!options.Allows(to)) return false;

        // 대각선 계단과 긴 하강도 실제 발이 지나는 칸을 확인한다.
        var start = new Vector2(from.x + 0.5f, from.y + 0.04f);
        var end = new Vector2(to.x + 0.5f, to.y + 0.04f);
        int steps = 4 * Mathf.Max(Mathf.Abs(to.x - from.x), Mathf.Abs(to.y - from.y));
        for (int i = 1; i < steps; i++)
        {
            var cell = Vector2Int.FloorToInt(Vector2.Lerp(start, end, i / (float)steps));
            if (cell != from && !options.Allows(cell)) return false;
        }
        return true;
    }

    private bool IsInBounds(Vector2Int pos)
    {
        return pos.x >= 0 && pos.x < GameMap.MAP_WIDTH &&
               pos.y >= 0 && pos.y < GameMap.MAP_HEIGHT;
    }
}
