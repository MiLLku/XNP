using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>
/// 채광 작업 명령.
/// 지정된 타일을 채굴하고, 드롭 아이템을 인벤토리에 추가합니다.
/// 채굴 후 타일은 AIR로 변경되며, 직원 낙하는 EmployeeMovement에서 자동 처리됩니다.
/// </summary>
[System.Serializable]
public class MiningOrder : IWorkTarget
{
    #region 상수

    private const float MINING_WORK_TIME = 3f;
    private const int AIR_TILE_ID = 0;

    /// <summary>채광 예약된 블럭에 입히는 빨간 필터</summary>
    private static readonly Color DESIGNATED_TINT = new Color(1f, 0.45f, 0.45f, 1f);

    #endregion

    #region 필드

    /// <summary>채굴 대상 타일 좌표</summary>
    public Vector3Int position;

    /// <summary>채굴 대상 타일 ID</summary>
    public int tileID;

    /// <summary>작업 우선순위</summary>
    public int priority;

    /// <summary>완료 여부</summary>
    public bool completed;

    /// <summary>배정된 직원</summary>
    public Employee assignedWorker;

    #endregion

    #region IWorkTarget 구현

    /// <inheritdoc/>
    public Vector3 GetWorkPosition() => new Vector3(position.x, position.y, 0);

    /// <inheritdoc/>
    public WorkType GetWorkType() => WorkType.Mining;

    /// <inheritdoc/>
    /// <remarks>
    /// 기본 시간 × 타일 경도. 깊은 층 광물일수록 오래 걸리며, 이것이 '깊이 게이트'의 본체다.
    /// 상쇄 수단: 직원 채광 스킬(WorkAbilities.miningSpeed) + 연구 MiningSpeedBonus.
    /// </remarks>
    public float GetWorkTime() => MINING_WORK_TIME * TileHardness.Get(tileID);

    /// <inheritdoc/>
    public bool IsWorkAvailable() => !completed;

    internal bool IsSafeWorkPosition(Vector2Int foot, TilePathfinder pathfinder) =>
        foot.x != position.x || foot.y != position.y + 1 || pathfinder?.IsLadder(foot) == true;

    internal bool CanRemoveSupport()
    {
        var manager = EmployeeManager.instance;
        if (manager == null) return true;
        foreach (var employee in manager.AllEmployees)
        {
            if (employee == null || employee.State == EmployeeState.Dead) continue;
            var foot = employee.GetFootTile();
            if (foot.x != position.x || foot.y != position.y + 1) continue;
            var movement = employee.GetComponent<EmployeeMovement>();
            if (!IsSafeWorkPosition(new Vector2Int(foot.x, foot.y), movement?.Pathfinder)) return false;
        }
        return true;
    }

    internal bool KeepsReturnPath(EmployeeMovement worker)
    {
        var foot = worker.GetFootTile();
        return KeepsReturnPath(worker.Pathfinder, new Vector2Int(foot.x, foot.y));
    }

    /// <summary>from에 서서 이 칸을 캐고 나서도 창고로 걸어 돌아갈 수 있는지 (작업 고르기에서 미리 보는 용도)</summary>
    internal bool KeepsReturnPath(TilePathfinder before, Vector2Int from)
    {
        var map = MapGenerator.instance?.GameMapInstance;
        var stockpiles = StockpileManager.instance;
        var removed = new Vector2Int(position.x, position.y);
        if (map == null || stockpiles == null || before == null ||
            !before.IsValidPosition(removed + Vector2Int.up)) return true;

        var after = new TilePathfinder(map, removed);
        bool hadReturnPath = false;
        foreach (var stockpile in stockpiles.All)
        {
            if (stockpile == null || !stockpile.IsOperational) continue;
            var goal = Vector2Int.FloorToInt(stockpile.GetWithdrawPosition());
            if (!before.IsValidPosition(goal)) continue;

            if (after.IsValidPosition(from) && after.FindPath(from, goal, PathOptions.Default,
                    allowGoalFallback: false, logFailure: false) != null) return true;
            if (!hadReturnPath && ReachabilityMap.Current?.IsReachable(from, goal) != false)
                hadReturnPath = before.FindPath(from, goal, PathOptions.Default,
                    allowGoalFallback: false, logFailure: false) != null;
        }

        // 이미 갱도에 갇힌 직원은 길을 새로 내는 채광을 할 수 있다.
        return !hadReturnPath;
    }

    /// <inheritdoc/>
    public void CompleteWork(Employee worker)
    {
        if (completed) return;

        Vector3Int footTile3 = worker != null ? worker.GetFootTile() : Vector3Int.zero;

        if (worker != null)
        {
            Debug.Log($"[MiningOrder] 채굴완료 직원발위치={footTile3}, 채굴타겟={position}, " +
                      $"거리: dx={Mathf.Abs(position.x - footTile3.x)}, dy={position.y - footTile3.y}");
        }

        completed = true;
        assignedWorker = null;

        ExecuteMining(worker);

        // 채광으로 지형이 바뀌면 LOS가 달라집니다.
        // UpdateEmployeeSight의 diff 계산은 '현재' 지형으로 inFrom을 재계산하므로
        // 이전에 막혀 있던 타일이 inFrom==inTo==true가 되어 안개가 갱신되지 않는 버그를 막기 위해
        // 직원의 현재 위치에서 시야를 완전히 재계산합니다.
        if (worker != null && FogOfWarManager.instance != null)
        {
            var feet2 = new Vector2Int(footTile3.x, footTile3.y);
            FogOfWarManager.instance.RefreshEmployeeSight(feet2);
        }
    }

    /// <inheritdoc/>
    public void CancelWork(Employee worker)
    {
        assignedWorker = null;
    }

    #endregion

    #region 예약 표시

    /// <summary>이 타일의 채광 예약 필터를 켜거나 끕니다.</summary>
    public void SetDesignated(bool on) => SetDesignatedTint(position, on);

    /// <summary>
    /// 지형 타일맵의 해당 칸에 채광 예약 필터(빨간색)를 입히거나 지웁니다.
    /// 타일 에셋의 LockColor를 풀어야 셀 색이 먹는다 — SetTile로 타일이 바뀌면 원래대로 돌아간다.
    /// </summary>
    public static void SetDesignatedTint(Vector3Int tile, bool on)
    {
        if (MapGenerator.instance == null) return;
        MapRenderer renderer = MapGenerator.instance.MapRendererInstance;
        if (renderer == null || renderer.MainTilemap == null) return;

        Tilemap tilemap = renderer.MainTilemap;
        tilemap.SetTileFlags(tile, TileFlags.None);
        tilemap.SetColor(tile, on ? DESIGNATED_TINT : Color.white);
    }

    #endregion

    #region 내부 헬퍼

    /// <summary>
    /// 실제 채광 로직을 실행합니다.
    /// 타일을 AIR로 변경하고, 드롭 아이템을 인벤토리에 추가합니다.
    /// </summary>
    private void ExecuteMining(Employee worker)
    {
        if (MapGenerator.instance == null)
        {
            Debug.LogError("[MiningOrder] MapGenerator.instance가 null입니다!");
            return;
        }

        GameMap gameMap = MapGenerator.instance.GameMapInstance;
        MapRenderer mapRenderer = MapGenerator.instance.MapRendererInstance;
        ResourceManager resourceManager = MapGenerator.instance.ResourceManagerInstance;

        if (gameMap == null || mapRenderer == null || resourceManager == null)
        {
            Debug.LogError("[MiningOrder] 필수 컴포넌트가 null입니다!");
            return;
        }

        if (position.x < 0 || position.x >= GameMap.MAP_WIDTH ||
            position.y < 0 || position.y >= GameMap.MAP_HEIGHT)
        {
            Debug.LogWarning($"[MiningOrder] 유효하지 않은 위치: {position}");
            return;
        }

        int currentTileID = gameMap.TileGrid[position.x, position.y];
        if (currentTileID == AIR_TILE_ID)
        {
            Debug.LogWarning($"[MiningOrder] 타일이 이미 제거됨: {position}");
            return;
        }

        DropMinedResource(resourceManager, worker != null && Random.value < worker.BonusYieldChance ? 2 : 1);

        gameMap.SetTile(position.x, position.y, AIR_TILE_ID);
        gameMap.UnmarkTileOccupied(position.x, position.y);
        mapRenderer.UpdateTileVisual(position.x, position.y);
        SetDesignated(false);

        Debug.Log($"[MiningOrder] 채광 완료: {position} (TileID: {tileID})");
    }

    /// <summary>
    /// 채굴된 자원을 바닥에 드롭합니다.
    /// DroppedItemManager가 있으면 DroppedItem으로 스폰 (직원이 창고로 운반).
    /// 없으면 인벤토리에 직접 추가 (폴백).
    /// </summary>
private void DropMinedResource(ResourceManager resourceManager, int amount)
    {
        // 새 API: tileID → ItemData 직접 조회 (ClickableItem 경유 제거)
        ItemData itemData = resourceManager.GetTileDropItem(tileID);
        if (itemData == null) return;

        Vector3 dropPos = new Vector3(position.x + 0.5f, position.y + 0.5f, 0f);

        // DroppedItemManager가 있으면 바닥에 드롭 → 직원이 운반
        if (DroppedItemManager.instance != null)
        {
            DroppedItemManager.instance.SpawnItem(itemData, amount, dropPos);
            Debug.Log($"[MiningOrder] 드롭 스폰: {itemData.itemName} @ {dropPos}");
            return;
        }

        // 폴백: 인벤토리에 직접 추가
        InventoryManager.instance?.AddItem(itemData, amount);
    }

    #endregion
}
