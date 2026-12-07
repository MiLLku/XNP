using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// 건설 가능한 바닥 타일 (사다리, 나무 바닥, 돌 바닥 등).
/// Building 컴포넌트와 함께 사용되며, 건설/철거 시스템과 연동됩니다.
/// 정적 레지스트리를 통해 위치 기반 바닥 타일 조회가 가능합니다.
/// </summary>
[RequireComponent(typeof(Building))]
public class FloorTile : MonoBehaviour
{
    #region 상수

    private const float DAMAGED_SPEED_MULTIPLIER = 0.5f;

    #endregion

    #region 필드

    [Header("바닥 타일 속성")]
    [Tooltip("이 바닥 타일의 타입. 수치는 같은 이름의 FloorTileDefinition 에셋에서 읽어옵니다.")]
    [SerializeField] private FloorTileType tileType;

    [Header("폴백 값 (정의 에셋이 없을 때만 사용)")]
    [Tooltip("이동 속도 배율 (1.0 = 기본 속도)")]
    [SerializeField] private float movementSpeedMultiplier = 1.0f;

    [Tooltip("통과 가능 여부 (사다리만 true)")]
    [SerializeField] private bool isPassable = false;

    [Tooltip("수직 이동 가능 여부 (사다리만 true)")]
    [SerializeField] private bool allowsVerticalMovement = false;

    private Building building;
    private FloorTileDefinition definition;
    private Vector2Int gridPosition;

    /// <summary>위치별 바닥 타일 정적 레지스트리</summary>
    private static Dictionary<Vector2Int, FloorTile> floorTileRegistry = new Dictionary<Vector2Int, FloorTile>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ClearStaticRegistry()
    {
        floorTileRegistry.Clear();
    }

    #endregion

    #region 프로퍼티

    /// <summary>바닥 타일 타입</summary>
    public FloorTileType TileType => tileType;

    /// <summary>설치된 그리드 좌표</summary>
    public Vector2Int GridPosition => gridPosition;

    /// <summary>기능 정상 여부</summary>
    public bool IsFunctional => building != null && building.IsFunctional;

    #endregion

    #region 생명주기

    void Awake()
    {
        building = GetComponent<Building>();
        definition = DefinitionDatabase.Instance?.GetFloor(tileType);
    }

    void Start()
    {
        gridPosition = new Vector2Int(
            Mathf.FloorToInt(transform.position.x),
            Mathf.FloorToInt(transform.position.y)
        );

        RegisterToRegistry();
    }

    void OnDestroy()
    {
        UnregisterFromRegistry();
    }

    #endregion

    #region 레지스트리

    private void RegisterToRegistry()
    {
        if (!floorTileRegistry.ContainsKey(gridPosition))
        {
            floorTileRegistry[gridPosition] = this;
            MapGenerator.instance?.GameMapInstance?.InvalidateNavigation();
            FoundationSupport.MarkColumn(gridPosition.x); // 바닥 타일은 칸 통지를 내지 않으므로 받침 감시에 따로 알린다
            SetTerrainStructureCell(true);
            Debug.Log($"[FloorTile] 바닥 타일 등록: {tileType} at {gridPosition}");
        }
    }

    private void UnregisterFromRegistry()
    {
        if (floorTileRegistry.TryGetValue(gridPosition, out var registered) && registered == this)
        {
            floorTileRegistry.Remove(gridPosition);
            MapGenerator.instance?.GameMapInstance?.InvalidateNavigation();
            FoundationSupport.MarkColumn(gridPosition.x);
            SetTerrainStructureCell(false);
            Debug.Log($"[FloorTile] 바닥 타일 제거: {tileType} at {gridPosition}");
        }
    }

    // 칸을 꽉 채우는 바닥만 지형과 직각으로 맞닿게 한다. 사다리(통과형)는 지형이 둥근 채로 둔다.
    private void SetTerrainStructureCell(bool occupied)
    {
        var def = Definition;
        if (def != null ? def.isPassable : isPassable) return;
        if (MapGenerator.instance == null) return; // 종료·씬 전환 중
        var mapRenderer = MapGenerator.instance.MapRendererInstance;
        if (mapRenderer == null) return;

        // 텍스처가 있는 바닥은 지형 셰이더가 이웃과 이어서 그린다 — 프리팹 스프라이트는 끈다
        bool drawnByTerrain = mapRenderer.SetStructureCell(gridPosition.x, gridPosition.y, occupied, tileType);
        if (drawnByTerrain && TryGetComponent(out SpriteRenderer sprite)) sprite.enabled = false;
    }

    /// <summary>
    /// 특정 위치의 바닥 타일을 조회합니다.
    /// </summary>
    /// <param name="position">조회할 그리드 좌표</param>
    /// <returns>바닥 타일 (없으면 null)</returns>
    public static FloorTile GetFloorTileAt(Vector2Int position)
    {
        floorTileRegistry.TryGetValue(position, out FloorTile tile);
        return tile;
    }

    /// <summary>
    /// 특정 위치에 바닥 타일이 있는지 확인합니다.
    /// </summary>
    /// <param name="position">확인할 그리드 좌표</param>
    public static bool HasFloorTileAt(Vector2Int position)
    {
        return floorTileRegistry.ContainsKey(position);
    }

    /// <summary>
    /// 레지스트리를 초기화합니다 (씬 전환 시).
    /// </summary>
    public static void ClearRegistry()
    {
        floorTileRegistry.Clear();
    }

    #endregion

    #region 타일 속성 조회

    /// <summary>
    /// 이 타일의 정의 에셋. 없으면 null이며 이 경우 프리팹의 폴백 값을 씁니다.
    /// </summary>
    private FloorTileDefinition Definition
    {
        get
        {
            if (definition == null)
                definition = DefinitionDatabase.Instance?.GetFloor(tileType);
            return definition;
        }
    }

    /// <summary>
    /// 이 타일이 방의 벽일 때 침식이 스며드는 정도.
    /// 건물 데이터가 있으면 그 값, 없으면(스탬프로 놓인 타일 등) 바닥 타일 정의의 값을 씁니다.
    /// </summary>
    public float ErosionPermeability
    {
        get
        {
            if (building != null && building.buildingData != null) return Mathf.Max(0f, building.buildingData.erosionPermeability);
            var def = Definition;
            return def != null ? Mathf.Max(0f, def.erosionPermeability) : 0.5f;
        }
    }

    /// <summary>
    /// 이동 속도 배율을 반환합니다.
    /// 건물이 비활성화 상태면 절반으로 감소합니다.
    /// </summary>
    public float GetMovementSpeedMultiplier()
    {
        var def = Definition;
        float baseSpeed = def != null ? def.movementSpeedMultiplier : movementSpeedMultiplier;

        if (building != null && !building.IsFunctional)
        {
            return baseSpeed * DAMAGED_SPEED_MULTIPLIER;
        }

        return baseSpeed;
    }

    /// <summary>
    /// 통과 가능 여부를 반환합니다.
    /// 건물이 비활성화 상태면 통과 불가입니다.
    /// </summary>
    public bool IsPassable()
    {
        if (building != null && !building.IsFunctional)
        {
            return false;
        }

        var def = Definition;
        return def != null ? def.isPassable : isPassable;
    }

    /// <summary>
    /// 수직 이동 가능 여부를 반환합니다.
    /// 건물이 비활성화 상태면 불가입니다.
    /// </summary>
    public bool AllowsVerticalMovement()
    {
        if (building != null && !building.IsFunctional)
        {
            return false;
        }

        var def = Definition;
        return def != null ? def.allowsVerticalMovement : allowsVerticalMovement;
    }

    #endregion
}
