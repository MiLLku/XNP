using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// 건설 현장 (청사진).
/// 배치된 후 직원이 작업을 완료하면 실제 건물로 변환됩니다.
///
/// 상태 흐름:
///   Blueprint → InProgress → Completed (→ 실제 건물 생성 → 건설 현장 제거)
///
/// 예약 시스템:
///   - ConstructionManager에서 배치 시 자원 예약 ID를 받음
///   - 완료 시 ConsumeReservation으로 실제 소모
///   - 취소 시 CancelReservation으로 예약 해제 (자원 손실 없음)
/// </summary>
[RequireComponent(typeof(SpriteRenderer), typeof(BoxCollider2D))]
public class ConstructionSite : MonoBehaviour, IMaterialReceiver
{
    #region 상수

    /// <summary>청사진 스프라이트의 정렬 순서</summary>
    private const int BLUEPRINT_SORTING_ORDER = 5;

    #endregion

    #region 필드 및 설정

    [Header("건설 정보")]
    [SerializeField] private BuildingData buildingData;
    [SerializeField] private Vector3Int gridPosition; // 왼쪽 아래 기준

    [Header("상태")]
    [SerializeField] private ConstructionState state = ConstructionState.Blueprint;
    [Tooltip("진행 비율 (0~1). accumulatedWork에서 파생되는 표시용 값")]
    [SerializeField] private float constructionProgress = 0f;

    [Tooltip("누적된 작업량. 직원이 떠나도 남으며 다른 직원이 이어받는다")]
    [SerializeField] private float accumulatedWork = 0f;

    [Header("시각 설정")]
    [SerializeField] private Color blueprintColor = new Color(0.5f, 0.8f, 1f, 0.5f);
    [SerializeField] private Color inProgressColor = new Color(1f, 0.9f, 0.5f, 0.7f);
    [Tooltip("자재 전달 위치에 창고에서 닿을 수 없을 때")]
    [SerializeField] private Color unreachableColor = new Color(1f, 0.35f, 0.35f, 0.6f);

    private const float REACH_CHECK_INTERVAL = 2f;
    private float _reachCheckTimer;
    private TextMesh _problemMarker;

    /// <summary>자재 전달 위치에 어느 창고에서도 닿을 수 없고 닿는 더미도 모자람 — 자재가 영영 오지 않는다</summary>
    public bool IsUnreachable { get; private set; }

    /// <summary>발밑 땅이 사라져 공사와 자재 운반을 멈춘 상태 — FoundationSupport가 켜고 끈다</summary>
    public bool IsFoundationLost { get; private set; }

    internal void SetFoundationLost(bool value)
    {
        if (IsFoundationLost == value) return;
        IsFoundationLost = value;
        RefreshProblemMarker();
        if (value) Debug.Log($"[ConstructionSite] 받침 없음: {buildingData?.buildingName} {gridPosition} — 공사를 멈춥니다");
    }

    // 컴포넌트
    private SpriteRenderer spriteRenderer;
    private BoxCollider2D boxCollider;

    // 작업 관련
    private WorkOrder workOrder;
    private BuildOrder buildOrder;

    /// <summary>
    /// InventoryManager에서 발급받은 자원 예약 ID.
    /// -1이면 예약 없음. 완료 시 ConsumeReservation으로 소모됨.
    /// </summary>
    private int reservationId = -1;

    /// <summary>런타임 고유 ID (세이브/로드 및 크로스레퍼런스용)</summary>
    private int _instanceId = -1;

    /// <summary>타일 해제 완료 여부 (이중 해제 방지)</summary>
    private bool _tilesReleased = false;

    // ── 자재 운반(출고) 상태 ──────────────────────────────────────────────
    [Header("자재 운반 설정")]
    [Tooltip("자재 운반 작업물 최대 동시 작업자 수")]
    [SerializeField] private int withdrawMaxWorkers = 3;
    [Tooltip("자재 운반 작업물 우선순위 (낮을수록 우선)")]
    [SerializeField] private int withdrawPriority = 3;

    /// <summary>아직 도착하지 않은 자재 (모두 0이 되면 IsMaterialsReady=true)</summary>
    private readonly Dictionary<ItemData, int> _pendingMaterials = new Dictionary<ItemData, int>();

    /// <summary>이미 도착한 자재 (취소 시 환불 드롭으로 사용)</summary>
    private readonly Dictionary<ItemData, int> _deliveredMaterials = new Dictionary<ItemData, int>();

    /// <summary>자재 운반 WorkOrder (모두 도착 후 자동 정리)</summary>
    private WorkOrder _withdrawWorkOrder;

    /// <summary>모든 자재가 사이트에 도착했는지 여부</summary>
    public bool IsMaterialsReady { get; private set; } = false;

    #endregion

    #region 상태 열거형

    /// <summary>건설 현장의 상태</summary>
    public enum ConstructionState
    {
        /// <summary>청사진 (배치됨, 작업 대기)</summary>
        Blueprint,
        /// <summary>건설 중</summary>
        InProgress,
        /// <summary>완료됨</summary>
        Completed
    }

    #endregion

    #region 프로퍼티

    /// <summary>건설 완료 여부</summary>
    public bool IsCompleted => state == ConstructionState.Completed;

    /// <summary>건물 데이터</summary>
    public BuildingData BuildingData => buildingData;

    /// <summary>그리드 위치 (왼쪽 아래 기준)</summary>
    public Vector3Int GridPosition => gridPosition;

    /// <summary>현재 건설 상태</summary>
    public ConstructionState State => state;

    /// <summary>건설 진행도 (0~1)</summary>
    public float Progress => constructionProgress;

    /// <summary>할당된 작업 주문</summary>
    public WorkOrder WorkOrder => workOrder;

    /// <summary>런타임 고유 ID</summary>
    public int InstanceId => _instanceId;

    /// <summary>자원 예약 ID</summary>
    public int ReservationId => reservationId;

    #endregion

    #region 초기화

    void Awake()
    {
        spriteRenderer = GetComponent<SpriteRenderer>();
        boxCollider = GetComponent<BoxCollider2D>();
    }

    /// <summary>
    /// 건설 현장을 초기화합니다.
    /// 스프라이트, 콜라이더, 타일 점유, 작업 주문을 설정합니다.
    /// </summary>
    /// <param name="data">건물 데이터</param>
    /// <param name="gridPos">배치할 그리드 좌표</param>
    public void Initialize(BuildingData data, Vector3Int gridPos)
    {
        buildingData = data;
        gridPosition = gridPos;
        state = ConstructionState.Blueprint;
        constructionProgress = 0f;
        accumulatedWork = 0f;

        gameObject.name = $"ConstructionSite_{data.buildingName}_{gridPos.x}_{gridPos.y}";

        SetupVisuals();
        SetupCollider();
        RefreshBlockingPlants(); // 칸에 걸친 나무·풀은 바로 제초 지시 (통행 막기 여부도 여기서 정해진다)
        OccupyTiles();
        CreateWorkOrder();

        // instanceId 발급 및 등록
        if (SaveManager.instance != null)
        {
            _instanceId = SaveManager.instance.GenerateInstanceId();
        }
        if (_instanceId >= 0 && RuntimeIDRegistry.instance != null)
        {
            RuntimeIDRegistry.instance.Register(_instanceId, this);
        }

        Debug.Log($"[ConstructionSite] 건설 현장 생성: {data.buildingName} at {gridPos}");
    }

    /// <summary>
    /// 자원 예약 ID를 설정하고 자재 운반(WithdrawOrder)을 요청합니다.
    /// (ConstructionManager에서 reservation 발급 직후 호출)
    /// </summary>
    /// <param name="id">자원 예약 ID</param>
    public void SetReservationId(int id)
    {
        reservationId = id;
        RequestMaterialDeliveries();
    }

    /// <summary>
    /// 필요한 자재마다 WithdrawOrder를 생성해 WorkSystemManager에 등록합니다.
    /// 자재가 필요 없는 건물은 즉시 IsMaterialsReady=true 처리합니다.
    /// </summary>
    private void RequestMaterialDeliveries()
    {
        _pendingMaterials.Clear();
        _deliveredMaterials.Clear();
        IsMaterialsReady = false;

        if (buildingData?.requiredResources == null || buildingData.requiredResources.Count == 0)
        {
            // 자재 없는 건물 → 즉시 시작 가능
            IsMaterialsReady = true;
            return;
        }

        foreach (var cost in buildingData.requiredResources)
        {
            if (cost.item == null || cost.amount <= 0) continue;
            _pendingMaterials[cost.item] = cost.amount;
        }

        if (_pendingMaterials.Count == 0)
        {
            IsMaterialsReady = true;
            return;
        }

        if (WorkSystemManager.instance == null)
        {
            Debug.LogError("[ConstructionSite] WorkSystemManager가 없어 자재 운반을 요청할 수 없습니다.");
            return;
        }

        _withdrawWorkOrder = WorkSystemManager.instance.CreateWorkOrder(
            $"건설 자재 운반: {buildingData.buildingName}",
            WorkType.Hauling,
            maxWorkers: withdrawMaxWorkers,
            priority:   withdrawPriority
        );

        foreach (var cost in buildingData.requiredResources)
        {
            if (cost.item == null || cost.amount <= 0) continue;
            var request = new MaterialRequest(cost.item, cost.amount, this, reservationId);
            var task    = new WithdrawOrder(request);
            _withdrawWorkOrder.AddTarget(task);
        }

        Debug.Log($"[ConstructionSite] '{buildingData.buildingName}' 자재 운반 요청 생성 ({_pendingMaterials.Count}종)");
    }

    #endregion

    #region 식물 정리 — 칸에 걸친 나무·풀을 먼저 뽑는다

    private const float PLANT_CHECK_INTERVAL = 1f;
    private float _nextPlantCheck;
    private bool _hasBlockingPlants;

    /// <summary>
    /// 건물 칸에 걸친 식물(재배 칸 작물 제외)이 남아 있는지. 남아 있으면 건설을 시작하지 않는다.
    /// 1초마다 다시 보며, 아직 작업이 걸리지 않은 식물에는 제초(뿌리째 — 묘목·다 자랐으면 수확물이 떨어짐)를 지시한다.
    /// 불러온 현장도 첫 확인 때 같은 처리를 받는다.
    /// </summary>
    public bool HasBlockingPlants
    {
        get
        {
            if (Time.time >= _nextPlantCheck) RefreshBlockingPlants();
            return _hasBlockingPlants;
        }
    }

    private void RefreshBlockingPlants()
    {
        _nextPlantCheck = Time.time + PLANT_CHECK_INTERVAL;
        _hasBlockingPlants = false;
        if (buildingData == null || buildingData.allowOverlap || state == ConstructionState.Completed) return;
        ScanBlockingPlants();
    }

    private void ScanBlockingPlants()
    {

        var center = new Vector2(gridPosition.x + buildingData.size.x * 0.5f, gridPosition.y + buildingData.size.y * 0.5f);
        var size = new Vector2(buildingData.size.x - 0.1f, buildingData.size.y - 0.1f); // 옆 칸 식물은 제외
        var wsm = WorkSystemManager.instance;
        List<Vector3Int> tiles = null;
        List<IWorkTarget> targets = null;

        foreach (var col in Physics2D.OverlapBoxAll(center, size, 0f))
        {
            var plant = col != null ? col.GetComponent<PlantBase>() : null;
            if (plant == null || plant.Host != null) continue;
            _hasBlockingPlants = true;

            var cell = new Vector3Int(plant.Cell.x, plant.Cell.y, 0);
            if (wsm == null || wsm.HasHarvestTaskFor(plant)) continue; // 이미 수확·제초가 걸려 있음 (칸 기준은 이 현장 건설 작업과 겹침)
            (tiles ??= new List<Vector3Int>()).Add(cell);
            (targets ??= new List<IWorkTarget>()).Add(new HarvestOrder
            {
                target = plant,
                position = plant.transform.position,
                priority = 4,
                weed = true
            });
        }

        if (tiles == null) return;
        var visual = wsm.CreateWorkOrderWithVisual($"제초: {buildingData.buildingName} 자리 ({tiles.Count}개)", WorkType.Weeding, 0, tiles, 4);
        visual?.WorkOrder.AddTargets(targets);
    }

    #endregion

    #region 시각/물리 설정

    private void SetupVisuals()
    {
        if (buildingData.buildingPrefab != null)
        {
            SpriteRenderer prefabRenderer = buildingData.buildingPrefab.GetComponent<SpriteRenderer>();
            if (prefabRenderer != null)
            {
                spriteRenderer.sprite = prefabRenderer.sprite;
                // 늘여 그리는 건물(손그림 아트)은 크기도 같이 — 안 그러면 원본 해상도 크기로 크게 그려진다
                spriteRenderer.drawMode = prefabRenderer.drawMode;
                if (prefabRenderer.drawMode != SpriteDrawMode.Simple) spriteRenderer.size = prefabRenderer.size;
            }
        }

        spriteRenderer.color = blueprintColor;
        spriteRenderer.sortingOrder = BLUEPRINT_SORTING_ORDER;
    }

    private void SetupCollider()
    {
        Vector2 size = new Vector2(buildingData.size.x, buildingData.size.y);
        boxCollider.size = size;
        boxCollider.offset = new Vector2(size.x / 2f, size.y / 2f);
        boxCollider.isTrigger = true;
    }

    #endregion

    #region 타일 점유

    /// <summary>
    /// 건물 영역의 타일을 점유 상태로 표시합니다.
    /// </summary>
    private void OccupyTiles()
    {
        if (MapGenerator.instance == null) return;
        // 전선 등 오버레이 설치물은 점유 그리드를 사용하지 않습니다 (PowerWire 자체 레지스트리로 관리).
        if (buildingData != null && buildingData.allowOverlap) return;

        GameMap gameMap = MapGenerator.instance.GameMapInstance;

        // 청사진은 길을 막지 않는다 — 막는 건물(벽·문)도 완공되는 순간부터 막는다 (사용자 결정).
        // 막으면 청사진 자신이 자재 운반 길을 끊어 영영 지어지지 않을 수 있었다.

        for (int x = 0; x < buildingData.size.x; x++)
        {
            for (int y = 0; y < buildingData.size.y; y++)
            {
                int tileX = gridPosition.x + x;
                int tileY = gridPosition.y + y;
                gameMap.MarkTileOccupied(tileX, tileY, blocksMovement: false);
            }
        }
    }

    /// <summary>
    /// 건물 영역의 타일 점유를 해제합니다.
    /// </summary>
    private void ReleaseTiles()
    {
        if (_tilesReleased) return;
        _tilesReleased = true;
        if (MapGenerator.instance == null) return;
        // 오버레이 설치물은 점유한 적이 없으므로 해제도 불필요합니다 (기존 건물 점유를 건드리지 않도록).
        if (buildingData != null && buildingData.allowOverlap) return;

        GameMap gameMap = MapGenerator.instance.GameMapInstance;

        for (int x = 0; x < buildingData.size.x; x++)
        {
            for (int y = 0; y < buildingData.size.y; y++)
            {
                int tileX = gridPosition.x + x;
                int tileY = gridPosition.y + y;
                gameMap.UnmarkTileOccupied(tileX, tileY);
            }
        }
    }

    #endregion

    #region 작업 주문

    /// <summary>
    /// WorkSystemManager에 BuildOrder를 등록합니다.
    /// </summary>
    private void CreateWorkOrder()
    {
        if (WorkSystemManager.instance == null)
        {
            Debug.LogError("[ConstructionSite] WorkSystemManager가 없습니다!");
            return;
        }

        buildOrder = new BuildOrder
        {
            constructionSite = this,
            buildingData = buildingData,
            position = GetWorkPosition(),
            priority = 5,
            completed = false
        };

        // 건설은 자동 픽업 작업이므로 maxWorkers 제한이 적용되지 않음.
        // 단일 건설 현장에는 BuildOrder가 1개뿐이므로 자연스럽게 1명만 작업하게 됨.
        workOrder = WorkSystemManager.instance.CreateWorkOrder(
            $"건설: {buildingData.buildingName}",
            WorkType.Building,
            maxWorkers: 1,
            priority: 5
        );

        workOrder.AddTarget(buildOrder);

        Debug.Log($"[ConstructionSite] 작업물 생성 완료: {workOrder.orderName}");
    }

    /// <summary>
    /// 작업 위치를 반환합니다 (건물 왼쪽 아래 기준).
    /// </summary>
    /// <returns>작업 위치 (월드 좌표)</returns>
    public Vector3 GetWorkPosition()
    {
        return new Vector3(gridPosition.x, gridPosition.y, 0);
    }

    #endregion

    #region 건설 진행

    /// <summary>
    /// 건설 작업이 시작될 때 호출됩니다.
    /// 상태를 InProgress로 변경하고 시각 효과를 업데이트합니다.
    /// </summary>
    public void StartConstruction()
    {
        if (state != ConstructionState.Blueprint) return;

        state = ConstructionState.InProgress;
        spriteRenderer.color = CurrentColor;

        Debug.Log($"[ConstructionSite] 건설 시작: {buildingData.buildingName}");
    }

    /// <summary>완료에 필요한 총 작업량 (BuildingData.workAmount).</summary>
    public float WorkAmount => buildingData != null ? buildingData.ConstructionWorkAmount : 5f;

    /// <summary>지금까지 누적된 작업량.</summary>
    public float AccumulatedWork => accumulatedWork;

    /// <summary>
    /// 작업량을 투입합니다. 직원이 초당 작업 속도만큼 넣습니다.
    ///
    /// 진행도는 <b>이 현장에 남습니다</b> — 직원이 밥을 먹으러 가거나 소집되어 떠나도
    /// 지금까지 한 작업은 사라지지 않고, 다른 직원이 이어받을 수 있습니다.
    /// </summary>
    public void AddWork(float amount)
    {
        if (amount <= 0f || state == ConstructionState.Completed) return;

        accumulatedWork = Mathf.Min(WorkAmount, accumulatedWork + amount);
        constructionProgress = Mathf.Clamp01(accumulatedWork / WorkAmount);
    }

    /// <summary>
    /// 누적 작업량을 되돌립니다 (침식 이상 행동 '작업 중단' 등).
    /// 완료된 현장은 영향을 받지 않으며 0 미만으로 내려가지 않습니다.
    /// </summary>
    public void ReduceWork(float amount)
    {
        if (amount <= 0f || state == ConstructionState.Completed) return;

        accumulatedWork = Mathf.Max(0f, accumulatedWork - amount);
        constructionProgress = WorkAmount > 0f ? Mathf.Clamp01(accumulatedWork / WorkAmount) : 0f;
    }

    /// <summary>
    /// 건설이 완료될 때 호출됩니다.
    /// 자재는 직원이 운반 시 InventoryManager에서 이미 차감되었으므로
    /// 예약은 ConsumeReservation이 아닌 CancelReservation으로 해제합니다.
    /// </summary>
    public void CompleteConstruction()
    {
        if (state == ConstructionState.Completed) return;

        constructionProgress = 1f;
        accumulatedWork = WorkAmount;
        if (!TryClearFootprint())
        {
            _awaitingClear = true; // 안에 선 사람이 비킬 때까지 Update에서 기다린다
            return;
        }

        state = ConstructionState.Completed;

        Debug.Log($"[ConstructionSite] 건설 완료, 실제 건물 생성: {buildingData.buildingName}");

        // 자재 차감은 직원이 Withdraw 시점에 이미 완료됨 → 예약 잠금만 해제
        if (reservationId >= 0 && InventoryManager.instance != null)
        {
            InventoryManager.instance.CancelReservation(reservationId);
            reservationId = -1;
        }

        // 자재 운반 WorkOrder는 정상 흐름이면 이미 모두 완료/제거되어 있지만 안전하게 정리
        if (_withdrawWorkOrder != null && WorkSystemManager.instance != null)
        {
            WorkSystemManager.instance.RemoveWorkOrder(_withdrawWorkOrder, isCancellation: false);
            _withdrawWorkOrder = null;
        }

        // 건설 현장 타일 해제 후 건물 생성 (이중 점유 방지)
        ReleaseTiles();
        SpawnBuilding();

        if (ConstructionManager.instance != null)
        {
            ConstructionManager.instance.OnConstructionCompleted(this);
        }

        Destroy(gameObject);
    }

    /// <summary>
    /// 건설을 취소합니다.
    /// 예약 + 자재 운반 작업물 모두 취소합니다.
    /// 이미 직원이 운반해 도착한 자재는 사이트가 사라지면서 함께 손실됩니다(추후 환불 흐름 추가 가능).
    /// </summary>
    public void CancelConstruction()
    {
        Debug.Log($"[ConstructionSite] 건설 취소: {buildingData.buildingName}");

        // 자재 운반 WorkOrder 취소 (운반 중인 직원은 carryPile을 가장 가까운 창고로 반납)
        if (_withdrawWorkOrder != null && WorkSystemManager.instance != null)
        {
            WorkSystemManager.instance.RemoveWorkOrder(_withdrawWorkOrder, isCancellation: true);
            _withdrawWorkOrder = null;
        }

        // 이미 도착한 자재 환불 (DroppedItem으로 사이트 위치에 떨어뜨림 → 직원이 가까운 창고로 재운반)
        if (_deliveredMaterials.Count > 0)
        {
            Vector2Int siteSize = buildingData != null ? buildingData.size : Vector2Int.one;
            ItemRefundHelper.SpawnRefunds(_deliveredMaterials, transform.position, siteSize);
            _deliveredMaterials.Clear();
        }

        _pendingMaterials.Clear();
        IsMaterialsReady = false;

        // 예약 취소 (아직 출고되지 않은 자재의 잠금 해제)
        if (reservationId >= 0 && InventoryManager.instance != null)
        {
            InventoryManager.instance.CancelReservation(reservationId);
            Debug.Log($"[ConstructionSite] 자원 예약 #{reservationId} 취소됨");
            reservationId = -1;
        }

        if (workOrder != null && WorkSystemManager.instance != null)
        {
            WorkSystemManager.instance.RemoveWorkOrder(workOrder);
        }

        ReleaseTiles();
        Destroy(gameObject);
    }

    // ─── IMaterialReceiver ──────────────────────────────────────────────────

    private GameMap deliveryMap;
    private TilePathfinder deliveryPathfinder;
    private int deliveryNavVersion = -1;
    private readonly Dictionary<Vector2Int, Vector3?> deliveryPositions = new();

    private TilePathfinder GetDeliveryPathfinder()
    {
        var map = MapGenerator.instance?.GameMapInstance;
        if (map == null) return null;
        if (deliveryMap != map)
        {
            deliveryMap = map;
            deliveryPathfinder = new TilePathfinder(map);
            deliveryNavVersion = -1;
        }
        return deliveryPathfinder;
    }

    private IEnumerable<Vector2Int> GetDeliveryCandidates(TilePathfinder pathfinder)
    {
        Vector2Int size = buildingData != null ? buildingData.size : Vector2Int.one;
        int x = gridPosition.x, y = gridPosition.y;
        var below = new Vector2Int(x + size.x / 2, y - 1);

        var candidates = new[]
        {
            new Vector2Int(x - 1, y),
            new Vector2Int(x + size.x, y),
            new Vector2Int(x + size.x / 2, y),
            new Vector2Int(x + size.x / 2, y + size.y),
            below,
            new Vector2Int(x - 1, y - 1),
            new Vector2Int(x + size.x, y - 1),
            // 건설 작업 범위(위 2칸·아래 1칸)와 맞춘다 — 방 천장, 같은 높이로 잇는 바닥(다리)
            new Vector2Int(x + size.x / 2, y - 2),
            new Vector2Int(x - 1, y - 2),
            new Vector2Int(x + size.x, y - 2),
            OverEdge(x - 1, x),
            OverEdge(x + size.x, x + size.x - 1)
        };

        // 옆 바닥 위에 서서 발 한 칸 아래로 건넨다 — 청사진 윗칸이 막혀 있으면 손이 닿지 않는다
        Vector2Int OverEdge(int standX, int edgeX)
            => y + size.y < GameMap.MAP_HEIGHT && deliveryMap.TileGrid[edgeX, y + size.y] == 0 ? new Vector2Int(standX, y + size.y) : below;

        // 공중 건설에는 발밑 사다리를 우선하고, 사다리 연장·수리에는 옆의 완공 사다리도 우선한다.
        bool ladderBelow = pathfinder.IsLadder(below);
        if (ladderBelow) yield return below;
        bool buildingLadder = buildingData != null && (buildingData.allowsVerticalMovement ||
            buildingData.buildingPrefab?.GetComponent<FloorTile>()?.AllowsVerticalMovement() == true);
        foreach (var candidate in candidates)
            if (buildingLadder && candidate != below && pathfinder.IsLadder(candidate))
                yield return candidate;

        foreach (var candidate in candidates)
            if (!(candidate == below && ladderBelow) && (!buildingLadder || !pathfinder.IsLadder(candidate)))
                yield return candidate;
    }

    public Vector3 GetDeliveryPosition()
    {
        if (TryGetStockpileDeliveryPosition(out var position)) return position;
        return TryGetStandableDeliveryTile(out var tile) ? DeliveryWorldPosition(tile) : GetWorkPosition();
    }

    private bool TryGetStandableDeliveryTile(out Vector2Int tile)
    {
        var pathfinder = GetDeliveryPathfinder();
        if (pathfinder != null)
        {
            foreach (var candidate in GetDeliveryCandidates(pathfinder))
            {
                if (!pathfinder.IsValidPosition(candidate)) continue;
                tile = candidate;
                return true;
            }
        }

        tile = default;
        return false;
    }

    public bool TryGetDeliveryPosition(Vector2Int from, out Vector3 position)
    {
        position = default;
        var pathfinder = GetDeliveryPathfinder();
        if (pathfinder == null || !pathfinder.IsValidPosition(from)) return false;

        if (deliveryNavVersion != deliveryMap.NavVersion)
        {
            deliveryPositions.Clear();
            deliveryNavVersion = deliveryMap.NavVersion;
        }
        if (deliveryPositions.TryGetValue(from, out var cached))
        {
            position = cached.GetValueOrDefault();
            return cached.HasValue;
        }

        var reach = ReachabilityMap.Current;
        foreach (var tile in GetDeliveryCandidates(pathfinder))
        {
            if (!pathfinder.IsValidPosition(tile)) continue;
            if (from != tile &&
                (reach?.IsReachable(from, tile) == false ||
                 pathfinder.FindPath(from, tile, PathOptions.Default, allowGoalFallback: false, logFailure: false) == null))
                continue;

            position = DeliveryWorldPosition(tile);
            deliveryPositions[from] = position;
            return true;
        }

        deliveryPositions[from] = null;
        return false;
    }

    private static Vector3 DeliveryWorldPosition(Vector2Int tile) => new Vector3(tile.x + 0.5f, tile.y, 0f);

    internal bool HasReachableMaterials(ItemData item, int amount, int stockCount, EmployeeMovement worker = null)
    {
        if (!TryGetStandableDeliveryTile(out _)) return false;

        bool CanUseSource(IMaterialSource source)
        {
            var tile = Vector2Int.FloorToInt(source.GetWithdrawPosition());
            return TryGetDeliveryPosition(tile, out _) && (worker == null || worker.CanReachExactTile(tile));
        }

        var stockpiles = StockpileManager.instance;
        int reachable = 0;
        if (stockCount > 0 && stockpiles != null)
        {
            foreach (var stockpile in stockpiles.All)
            {
                if (stockpile == null || !stockpile.CanWithdraw || !CanUseSource(stockpile)) continue;
                reachable = stockCount;
                break; // 모든 창고는 전역 재고를 공유한다.
            }
        }

        if (reachable >= amount) return true;
        int outside = MaterialSourceRegistry.instance?.GetTotalAvailable(item, CanUseSource) ?? 0;
        return reachable + outside >= amount;
    }

    private bool TryGetStockpileDeliveryPosition(out Vector3 position)
    {
        var stockpiles = StockpileManager.instance;
        if (stockpiles != null)
        {
            foreach (var stockpile in stockpiles.All)
            {
                if (stockpile != null && stockpile.CanWithdraw &&
                    TryGetDeliveryPosition(Vector2Int.FloorToInt(stockpile.GetWithdrawPosition()), out position))
                    return true;
            }
        }
        position = default;
        return false;
    }

    private void Update()
    {
        if (state != ConstructionState.Completed && _awaitingClear) { if (!IsFoundationLost) UpdateAwaitingClear(); return; }
        if (state == ConstructionState.Completed || IsMaterialsReady) { SetUnreachable(false); return; }
        _reachCheckTimer -= Time.deltaTime;
        if (_reachCheckTimer > 0f) return;
        _reachCheckTimer = REACH_CHECK_INTERVAL;

        var pathfinder = GetDeliveryPathfinder();
        if (pathfinder == null) return;
        var stockpiles = StockpileManager.instance;
        if (stockpiles == null || !stockpiles.HasAnyStockpile)
        {
            SetUnreachable(!TryGetStandableDeliveryTile(out _));
            return;
        }
        SetUnreachable(!TryGetStockpileDeliveryPosition(out _) && !HasDeliveryUnderway());
    }

    /// <summary>창고와 끊긴 곳이라도 근처 더미로 자재가 오고 있거나, 거기 닿는 직원이 있어 올 수 있는지</summary>
    private bool HasDeliveryUnderway() => _withdrawWorkOrder != null &&
        (_withdrawWorkOrder.assignedWorkers.Count > 0 || _withdrawWorkOrder.targets.Exists(t => t.IsWorkAvailable() && AnyoneCanDeliver(t as WithdrawOrder)));

    /// <summary>막힌 틈 안에 떨어진 더미는 자리까지 이어져 있어도 아무도 가지러 갈 수 없다</summary>
    private static bool AnyoneCanDeliver(WithdrawOrder order) => EmployeeManager.instance == null || order == null ||
        EmployeeManager.instance.AllEmployees.Exists(e => e != null && !e.IsIncapacitated && order.CanAssignDeliveryWorker(e));

    /// <summary>접근 불가 표시 — 청사진을 붉게 칠하고 머리 위에 '!'</summary>
    private void SetUnreachable(bool value)
    {
        if (IsUnreachable == value) return;
        IsUnreachable = value;
        RefreshProblemMarker();
        if (value) Debug.Log($"[ConstructionSite] 접근 불가: {buildingData?.buildingName} — 자재 전달 위치에 창고에서 닿을 수 없음");
    }

    private void RefreshProblemMarker()
    {
        spriteRenderer.color = CurrentColor;
        bool show = IsUnreachable || IsFoundationLost;
        if (show && _problemMarker == null)
        {
            var marker = new GameObject("ProblemMarker");
            marker.transform.SetParent(transform, false);
            Vector2 size = buildingData != null ? (Vector2)buildingData.size : Vector2.one;
            marker.transform.localPosition = new Vector3(size.x * 0.5f, size.y + 0.4f, 0f);
            _problemMarker = marker.AddComponent<TextMesh>();
            _problemMarker.color = Color.red;
            _problemMarker.anchor = TextAnchor.MiddleCenter;
            _problemMarker.fontSize = 64;
            _problemMarker.fontStyle = FontStyle.Bold;
            marker.GetComponent<MeshRenderer>().sortingOrder = BLUEPRINT_SORTING_ORDER + 1;
        }
        if (_problemMarker == null) return;
        _problemMarker.text = IsFoundationLost ? "받침 없음" : "!";
        _problemMarker.characterSize = IsFoundationLost ? 0.06f : 0.15f;
        _problemMarker.gameObject.SetActive(show);
    }

    private Color CurrentColor => IsUnreachable || IsFoundationLost ? unreachableColor
        : state == ConstructionState.InProgress ? inProgressColor : blueprintColor;

    public bool IsRequestStillValid()
    {
        return this != null && state != ConstructionState.Completed;
    }

    public void OnMaterialDelivered(ItemData itemData, int amount)
    {
        if (itemData == null || amount <= 0) return;

        // 도착 자재 누적 기록 (취소 시 환불용)
        if (_deliveredMaterials.TryGetValue(itemData, out int already))
            _deliveredMaterials[itemData] = already + amount;
        else
            _deliveredMaterials[itemData] = amount;

        // 도착한 만큼은 창고에서 이미 빠졌다 — 예약에서도 덜어내야 같은 자재가 두 번 계산되지 않는다
        if (reservationId > 0)
            InventoryManager.instance?.ReleasePartialReservation(reservationId, itemData, amount);

        if (_pendingMaterials.TryGetValue(itemData, out int remaining))
        {
            remaining -= amount;
            if (remaining <= 0) _pendingMaterials.Remove(itemData);
            else                _pendingMaterials[itemData] = remaining;

            Debug.Log($"[ConstructionSite] '{buildingData.buildingName}' 자재 도착: {itemData.itemName}×{amount} (남은 종류: {_pendingMaterials.Count})");
        }

        if (_pendingMaterials.Count == 0 && !IsMaterialsReady)
        {
            IsMaterialsReady = true;
            Debug.Log($"[ConstructionSite] '{buildingData.buildingName}' 모든 자재 도착 → 건설 시작 가능");

            // 자재 운반 WorkOrder는 모든 태스크 완료 시 자동 정리되지만, 명시적으로 해제
            if (_withdrawWorkOrder != null && WorkSystemManager.instance != null)
            {
                WorkSystemManager.instance.RemoveWorkOrder(_withdrawWorkOrder, isCancellation: false);
                _withdrawWorkOrder = null;
            }
        }
    }

    public void OnMaterialRequestFailed(ItemData itemData, int amount)
    {
        // 자재 운반 실패는 일시적일 수 있으니 사이트를 즉시 취소하지 않습니다.
        // (해당 WithdrawOrder 태스크는 큐에 남아 다른 직원이 재시도할 수 있음)
        Debug.LogWarning($"[ConstructionSite] '{buildingData?.buildingName}' 자재 운반 실패: {itemData?.itemName}×{amount} — 재시도 대기");
    }

    #endregion

    #region 직원 위치 보정

    private const float CLEAR_CHECK_INTERVAL = 0.5f;
    private const float CLEAR_WAIT = 5f; // 게임 초 — 이만큼 기다려도 못 비키면(쓰러짐·작업 중·적) 옆 칸으로 옮긴다
    private const int EXIT_SEARCH_CELLS = 200;
    private bool _awaitingClear;
    private float _clearTimer;
    private float _clearWaited;

    /// <summary>
    /// 막는 건물을 세울 칸에 선 직원·적을 비키게 한다. 비었으면 true.
    /// 통행 가능 건물(다리·사다리)은 안에 서 있어도 지장이 없어 늘 true.
    /// </summary>
    private bool TryClearFootprint()
    {
        if (!buildingData.blocksMovement) return true;
        var pathfinder = GetDeliveryPathfinder();
        if (pathfinder == null) return true;

        bool clear = true, force = _clearWaited >= CLEAR_WAIT;
        if (EmployeeManager.instance != null)
            foreach (var emp in EmployeeManager.instance.AllEmployees)
            {
                var movement = emp != null && emp.State != EmployeeState.Dead ? emp.GetComponent<EmployeeMovement>() : null;
                if (movement == null) continue;
                var foot = movement.GetFootTile();
                if (!InFootprint(foot) && !InFootprint(foot + Vector2Int.up)) continue;
                if (!TryFindExit(pathfinder, foot, out var exit)) { clear = false; continue; }
                if (force)
                {
                    movement.StopMoving();
                    emp.transform.position = new Vector3(exit.x + 0.5f, exit.y, 0f);
                    continue;
                }
                clear = false;
                if (!movement.IsMoving && (emp.State == EmployeeState.Idle || emp.State == EmployeeState.Drafted))
                    movement.MoveTo(new Vector3(exit.x + 0.5f, exit.y, 0f));
            }

        foreach (var xenops in FindObjectsByType<Xenops>(FindObjectsSortMode.None))
        {
            var foot = Vector2Int.FloorToInt(xenops.transform.position);
            if (!InFootprint(foot)) continue;
            if (!force || !TryFindExit(pathfinder, foot, out var exit)) { clear = false; continue; }
            xenops.transform.position = new Vector3(exit.x + 0.5f, exit.y + 0.3f, 0f);
        }
        return clear;
    }

    private bool InFootprint(Vector2Int cell)
        => cell.x >= gridPosition.x && cell.x < gridPosition.x + buildingData.size.x
           && cell.y >= gridPosition.y && cell.y < gridPosition.y + buildingData.size.y;

    /// <summary>걸어서 갈 수 있는 가장 가까운 바깥 칸 (발·몸 모두 건물 밖)</summary>
    private bool TryFindExit(TilePathfinder pathfinder, Vector2Int from, out Vector2Int exit)
    {
        var seen = new HashSet<Vector2Int> { from };
        var queue = new Queue<Vector2Int>();
        queue.Enqueue(from);
        while (queue.Count > 0 && seen.Count < EXIT_SEARCH_CELLS)
        {
            var cell = queue.Dequeue();
            if (!InFootprint(cell) && !InFootprint(cell + Vector2Int.up) && !InFootprint(cell + Vector2Int.down)
                && pathfinder.IsValidPosition(cell)) { exit = cell; return true; }
            foreach (var next in pathfinder.GetMovementNeighbors(cell))
                if (seen.Add(next)) queue.Enqueue(next);
        }
        exit = default;
        return false;
    }

    private void UpdateAwaitingClear()
    {
        _clearTimer -= Time.deltaTime;
        _clearWaited += Time.deltaTime;
        if (_clearTimer > 0f || (SaveManager.instance != null && SaveManager.instance.IsLoading)) return;
        _clearTimer = CLEAR_CHECK_INTERVAL;
        CompleteConstruction();
    }

    #endregion

    #region 건물 생성

    /// <summary>
    /// 실제 건물 프리팹을 인스턴스화합니다.
    /// </summary>
    private void SpawnBuilding()
    {
        if (buildingData.buildingPrefab == null)
        {
            Debug.LogError($"[ConstructionSite] buildingPrefab이 없습니다: {buildingData.buildingName}");
            ReleaseTiles();
            return;
        }

        Vector3 worldPos = new Vector3(gridPosition.x, gridPosition.y, 0);

        Transform parent = null;
        if (MapGenerator.instance != null && MapGenerator.instance.MapRendererInstance != null)
        {
            parent = MapGenerator.instance.MapRendererInstance.entityParent;
        }

        GameObject buildingObj = Instantiate(buildingData.buildingPrefab, worldPos, Quaternion.identity, parent);

        Building building = buildingObj.GetComponent<Building>();
        if (building != null)
        {
            building.Initialize(buildingData);
        }

        Debug.Log($"[ConstructionSite] 건물 생성 완료: {buildingData.buildingName} at {worldPos}");
    }

    #endregion

    #region 저장/복원

    /// <summary>
    /// 현재 상태를 저장 데이터로 변환합니다.
    /// 자재 운반 상태(pending/delivered/ready)도 함께 직렬화하여 복원 시 이어갈 수 있게 합니다.
    /// </summary>
    public ConstructionSiteSaveData CreateSaveData()
    {
        var data = new ConstructionSiteSaveData
        {
            instanceId = _instanceId,
            buildingDataId = buildingData.buildingID,
            gridX = gridPosition.x,
            gridY = gridPosition.y,
            state = (int)state,
            progress = constructionProgress,
            workOrderId = workOrder != null ? workOrder.orderId : -1,
            reservationId = reservationId,
            isMaterialsReady = IsMaterialsReady
        };

        foreach (var kv in _pendingMaterials)
        {
            if (kv.Key == null || kv.Value <= 0) continue;
            data.pendingMaterials.Add(new ItemStackSaveData
            {
                itemId = kv.Key.itemID,
                amount = kv.Value
            });
        }
        foreach (var kv in _deliveredMaterials)
        {
            if (kv.Key == null || kv.Value <= 0) continue;
            data.deliveredMaterials.Add(new ItemStackSaveData
            {
                itemId = kv.Key.itemID,
                amount = kv.Value
            });
        }

        return data;
    }

    /// <summary>
    /// 저장된 데이터로 건설 현장을 복원합니다.
    /// 작업 주문은 생성하지 않습니다 (WorkSystemManager에서 별도 복원).
    ///
    /// 자재 운반 상태(pending/delivered/ready)도 복원합니다.
    /// </summary>
    public void RestoreFromSaveData(ConstructionSiteSaveData saveData, BuildingData data)
    {
        buildingData = data;
        gridPosition = new Vector3Int(saveData.gridX, saveData.gridY, 0);
        state = (ConstructionState)saveData.state;
        constructionProgress = saveData.progress;
        // 진행 비율에서 누적 작업량을 되살린다 (직원이 이어서 지을 수 있도록)
        accumulatedWork = Mathf.Clamp01(saveData.progress) * WorkAmount;
        reservationId = saveData.reservationId;
        _instanceId = saveData.instanceId;

        gameObject.name = $"ConstructionSite_{data.buildingName}_{gridPosition.x}_{gridPosition.y}";

        SetupVisuals();
        SetupCollider();
        OccupyTiles();

        // 상태에 따른 시각 업데이트
        if (state == ConstructionState.InProgress)
        {
            spriteRenderer.color = inProgressColor;
        }

        if (_instanceId >= 0 && RuntimeIDRegistry.instance != null)
        {
            RuntimeIDRegistry.instance.Register(_instanceId, this);
        }

        // ── 자재 운반 상태 복원 ──────────────────────────────────────────
        _pendingMaterials.Clear();
        _deliveredMaterials.Clear();
        IsMaterialsReady = saveData.isMaterialsReady;
        _awaitingClear = IsMaterialsReady && saveData.progress >= 1f; // 다 지었지만 안에 선 사람을 기다리던 현장

        var db = GameDatabase.Instance;
        if (db != null)
        {
            if (saveData.pendingMaterials != null)
            {
                foreach (var s in saveData.pendingMaterials)
                {
                    ItemData itm = db.GetItemData(s.itemId);
                    if (itm != null && s.amount > 0)
                        _pendingMaterials[itm] = s.amount;
                }
            }
            if (saveData.deliveredMaterials != null)
            {
                foreach (var s in saveData.deliveredMaterials)
                {
                    ItemData itm = db.GetItemData(s.itemId);
                    if (itm != null && s.amount > 0)
                        _deliveredMaterials[itm] = s.amount;
                }
            }
        }
    }

    /// <summary>
    /// 작업 시스템의 복원이 끝난 뒤 미도착 자재 운반을 다시 등록합니다.
    /// </summary>
    internal void RestoreMaterialDeliveries()
    {
        if (_pendingMaterials.Count == 0 || IsMaterialsReady) return;
        if (WorkSystemManager.instance == null) return;
        if (_withdrawWorkOrder != null && WorkSystemManager.instance.HasWorkOrder(_withdrawWorkOrder)) return;

        _withdrawWorkOrder = WorkSystemManager.instance.CreateWorkOrder(
            $"건설 자재 운반(재개): {buildingData.buildingName}",
            WorkType.Hauling,
            maxWorkers: withdrawMaxWorkers,
            priority:   withdrawPriority
        );

        foreach (var kv in _pendingMaterials)
        {
            if (kv.Key == null || kv.Value <= 0) continue;
            var request = new MaterialRequest(kv.Key, kv.Value, this, reservationId);
            _withdrawWorkOrder.AddTarget(new WithdrawOrder(request));
        }

        Debug.Log($"[ConstructionSite] '{buildingData.buildingName}' 자재 운반 재개 ({_pendingMaterials.Count}종)");
    }

    /// <summary>
    /// 복원 시 WorkOrder를 외부에서 연결합니다 (WorkSystemManager.PostRestore에서 호출).
    /// </summary>
    public void SetWorkOrder(WorkOrder order)
    {
        workOrder = order;
    }

    #endregion

    #region 생명주기

    void OnDestroy()
    {
        if (_instanceId >= 0 && RuntimeIDRegistry.instance != null)
        {
            RuntimeIDRegistry.instance.Unregister(_instanceId, this);
        }
    }

    #endregion

    #region 마우스 상호작용

    /// <summary>
    /// 클릭 시 작업 할당 UI를 엽니다.
    /// </summary>
    void OnMouseDown()
    {
        // UI 위 클릭은 월드로 흘리지 않는다 (OnMouseDown은 EventSystem을 거치지 않는다)
        if (UIManager.PointerOverUI) return;

        if (state == ConstructionState.Completed) return;

        if (workOrder != null && WorkSystemManager.instance != null)
        {
            WorkSystemManager.instance.ShowAssignmentUI(workOrder, null);
        }
    }

    void OnMouseEnter()
    {
        if (state == ConstructionState.Completed) return;

        Color hoverColor = spriteRenderer.color;
        hoverColor.a = Mathf.Min(1f, hoverColor.a + 0.2f);
        spriteRenderer.color = hoverColor;
    }

    void OnMouseExit()
    {
        if (state == ConstructionState.Completed) return;

        spriteRenderer.color = CurrentColor;
    }

    #endregion
}
