using UnityEngine;

/// <summary>
/// 철거 작업 명령.
/// 건물을 철거하고 자원을 일부 반환합니다.
///
/// <b>작업량 누적 방식</b>(IProgressiveWork) — 진행도가 이 오더(=건물 하나)에 쌓이므로
/// 직원이 중간에 떠나도 철거 진행이 사라지지 않고 다른 직원이 이어받는다.
/// </summary>
[System.Serializable]
public class DemolishOrder : IWorkTarget, IProgressiveWork
{
    #region 상수

    private const float DEMOLISH_WORK_AMOUNT = 5f;
    private const int RESOURCE_RETURN_DIVISOR = 2;

    #endregion

    #region 필드

    /// <summary>철거 대상 건물</summary>
    public Building building;
    public ExplorationCache cache;

    /// <summary>작업 위치</summary>
    public Vector3 position;

    /// <summary>작업 우선순위</summary>
    public int priority;

    /// <summary>완료 여부</summary>
    public bool completed;

    /// <summary>배정된 직원</summary>
    public Employee assignedWorker;

    /// <summary>이 건물에 누적된 철거 작업량 (직원이 떠나도 유지)</summary>
    public float accumulatedWork;

    #endregion

    #region IWorkTarget 구현

    /// <inheritdoc/>
    public Vector3 GetWorkPosition() => position;

    /// <inheritdoc/>
    public WorkType GetWorkType() => WorkType.Building; // 철거는 건설 작업에 합쳐짐

    /// <inheritdoc/>
    public float GetWorkTime() => DEMOLISH_WORK_AMOUNT;

    /// <inheritdoc/>
    public bool IsWorkAvailable() => !completed && (building != null || (cache != null && cache.CanDemolish));

    #endregion

    #region IProgressiveWork 구현 — 진행도는 이 건물에 누적된다

    /// <inheritdoc/>
    public float GetWorkAmount() => DEMOLISH_WORK_AMOUNT;

    /// <inheritdoc/>
    public float GetAccumulatedWork() => accumulatedWork;

    /// <inheritdoc/>
    public void AddWork(float amount)
    {
        if (amount <= 0f || completed) return;
        accumulatedWork = Mathf.Min(DEMOLISH_WORK_AMOUNT, accumulatedWork + amount);
    }

    /// <inheritdoc/>
    public void ReduceWork(float amount)
    {
        if (amount <= 0f || completed) return;
        accumulatedWork = Mathf.Max(0f, accumulatedWork - amount);
    }

    /// <inheritdoc/>
    public void CompleteWork(Employee worker)
    {
        if (!IsWorkAvailable()) return;
        completed = true;

        if (building != null)
        {
            string buildingName = building.buildingData?.buildingName ?? "Unknown";
            ReturnResources();
            ReleaseTileOccupation();
            building.GetComponent<Stockpile>()?.SpillIfLastStockpile();
            GameObject.Destroy(building.gameObject);
            Debug.Log($"[DemolishOrder] 철거 완료: {buildingName}");
        }
        else cache.Demolish();

        assignedWorker = null;
    }

    /// <inheritdoc/>
    public void CancelWork(Employee worker)
    {
        assignedWorker = null;
    }

    #endregion

    #region 내부 헬퍼

    /// <summary>
    /// 건설 비용을 전부 돌려줍니다 — 부서질 때와 같이 손해는 다시 짓는 시간뿐 (사용자 결정).
    /// </summary>
private void ReturnResources()
    {
        // 인벤토리 직접 추가 대신 바닥 드롭으로 전환됨.
        // 직원이 운반(Hauling)해야 인벤토리에 들어옵니다.
        if (building == null) return;
        BuildingDropHelper.SpawnDestructionDrops(building.buildingData, building.transform.position, fullRefund: true);
    }

    /// <summary>
    /// 건물이 차지하던 타일의 점유 상태를 해제합니다.
    /// </summary>
    private void ReleaseTileOccupation()
    {
        if (MapGenerator.instance == null || building == null) return;

        GameMap gameMap = MapGenerator.instance.GameMapInstance;
        if (gameMap == null) return;

        Vector2Int cellPos = new Vector2Int(
            Mathf.FloorToInt(building.transform.position.x),
            Mathf.FloorToInt(building.transform.position.y)
        );

        // 시작 기지의 바닥·사다리는 스탬프로 깔려 buildingData가 없다(1칸) — 예전엔 여기서 빠져나가
        // 철거한 칸이 보이지 않는 막힌 칸으로 남고 길찾기 지도도 갱신되지 않았다
        Vector2Int size = building.buildingData != null ? building.buildingData.size : Vector2Int.one;
        for (int y = 0; y < size.y; y++)
        {
            for (int x = 0; x < size.x; x++)
            {
                gameMap.UnmarkTileOccupied(cellPos.x + x, cellPos.y + y);
            }
        }
    }

    #endregion
}
