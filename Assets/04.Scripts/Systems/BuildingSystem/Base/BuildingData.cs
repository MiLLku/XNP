using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

/// <summary>
/// 건물 데이터 (ScriptableObject).
/// 건물의 기본 정보, 설치 정보, 건설 비용, 게임플레이 스탯을 정의합니다.
/// StampSystem 메뉴에서 생성 가능합니다.
/// </summary>
[System.Serializable]
[CreateAssetMenu(fileName = "NewBuildingData", menuName = "StampSystem/Building Data")]
public class BuildingData : ScriptableObject
{
    #region 기본 정보

    [Header("기본 정보")]
    [Tooltip("건물을 식별하는 고유 ID (예: 3001)")]
    public int buildingID;

    [Tooltip("UI에 표시될 건물의 이름")]
    public string buildingName;

    [Tooltip("UI에 표시될 건물 아이콘")]
    public Sprite icon;

    [Tooltip("가동 중 / 침식 / 침식 중 가동. 기본 그림은 프리팹의 SpriteRenderer를 사용합니다.")]
    public Sprite activeSprite;
    public Sprite erodedSprite;
    public Sprite erodedActiveSprite;

    [Tooltip("빌드 메뉴 정렬용 카테고리")]
    public BuildingCategory category;

    [TextArea(3, 5)]
    [Tooltip("UI에 표시될 건물 설명")]
    public string description;

    #endregion

    #region 설치 정보

    [Header("설치 정보")]
    [Tooltip("건설이 완료되었을 때 생성될 실제 프리팹 (예: Chest_3x2.prefab)")]
    public GameObject buildingPrefab;

    [Tooltip("건물이 차지하는 타일 크기")]
    public Vector2Int size = Vector2Int.one;

    [Tooltip("건설 기준점(Pivot)")]
    public Vector2Int pivot = Vector2Int.zero;

    #endregion

    #region 건설 비용

    [Header("건설 비용")]
    [Tooltip("건설에 필요한 총 작업량.\n" +
             "직원이 초당 투입하는 작업량(작업 속도)만큼 깎여 나가며, 0이 되면 완성됩니다.\n" +
             "작업 속도 1인 직원 기준으로는 이 값이 곧 초 단위 소요 시간과 같습니다.\n" +
             "진행도는 건설 현장에 누적되므로 직원이 떠나도 사라지지 않습니다.")]
    [FormerlySerializedAs("constructionTime")]
    public float workAmount = 5f;
    public float ConstructionWorkAmount => Mathf.Max(0.01f, workAmount);

    [Tooltip("건설에 필요한 자원 목록")]
    public List<ResourceCost> requiredResources;

    #endregion

    #region 게임플레이 스탯

    [Header("게임플레이 스탯")]
    [Tooltip("건물의 최대 체력")]
    public int maxHealth = 100;

    [Header("이동 설정")]
    [Tooltip("직원의 이동을 막는지 여부.\n" +
             "• true  : 차단형 — 직원과 절대 겹칠 수 없고, 대신 지형처럼 위를 밟고 지나갈 수 있습니다.\n" +
             "• false : 통과형 — 직원이 겹쳐 지나갈 수 있지만 위는 발판이 아닙니다 (가구·오락시설 등).\n" +
             "  통과 중 감속은 movementSpeedMultiplier로 설정합니다.\n" +
             "  (문처럼 '시간을 소모해 통과'하는 조건부 통과는 false + Door 컴포넌트 조합)")]
    public bool blocksMovement = true;

    [Tooltip("건설 시 아래 타일에 지면이 필요한지 여부.\n" +
             "• true  : 자연 지형 또는 바닥 건물이 바로 아래 있어야 배치 가능 (작업대 등 일반 건물)\n" +
             "• false : 공중·허공에도 배치 가능 (바닥 타일, 사다리, 다리 등 기반 시설)")]
    public bool requiresFloorSupport = true;

    [Tooltip("이 건물 위를 지나갈 때 적용할 이동속도 배율 (1.0=기본, <1 감속).\n" +
             "통과 가능(blocksMovement=false) 건물에만 의미 — 울타리·사다리 등.")]
    public float movementSpeedMultiplier = 1.0f;

    [Tooltip("사다리처럼 수직 이동(층 이동)을 허용하는지 여부.")]
    public bool allowsVerticalMovement = false;

    #endregion

    #region 파괴 페이백

    [Header("파괴/철거 페이백")]
    [Tooltip("건물 파괴·철거 시 바닥에 드롭되는 재료 목록. 비어있으면 requiredResources × paybackRatio로 자동 계산됩니다.")]
    public List<ResourceCost> destructionDrops = new List<ResourceCost>();

    [Tooltip("destructionDrops가 비어있을 때 사용할 페이백 비율 (0~1). 0.5 = 건설 비용의 50%")]
    [Range(0f, 1f)]
    public float paybackRatio = 0.5f;

    #endregion

    #region 전력

    [Header("온도")]

    [Tooltip("초당 열 출력. 0이면 열원이 아닙니다. 양수=난방, 음수=냉방. 목표 온도에서 멀 때의 평형은 주변온도 + 출력/누출계수이므로 잘 막힌 방일수록 더 뜨거워집니다.")]
    public float heatOutput = 0f;

    [Tooltip("이 건물이 방의 벽일 때의 열 전도율. 낮을수록 단열재입니다. (돌=1.0 기준)")]
    public float heatConductivity = 0.8f;

    [Tooltip("이 건물이 방의 벽일 때 침식이 스며드는 정도. 0 = 완전 차단, 1 = 흙 기준. 낮을수록 방을 잘 지킵니다.")]
    [Min(0f)] public float erosionPermeability = 0.5f;

    [Header("특수 배치 조건")]
    [Tooltip("바로 아래가 이 타일이어야 지을 수 있습니다. Air로 두면 제약 없음(기본).\n" +
             "가스 분출구 위에만 짓는 발전소처럼 지형 자원을 점유하는 건물에 씁니다. " +
             "풋프린트 열 중 하나라도 이 타일 위에 있으면 통과합니다.")]
    public TileType requiredTileBelow = TileType.Air;

    [Tooltip("이 지층(StrataDefinition.codeName)에서만 지을 수 있습니다. 비우면 제약 없음(기본).\n" +
             "풋프린트 칸이 전부 이 지층이어야 합니다. 예: 완전 정화 장치 = Abyss(최하층)")]
    public string requiredStrataCode = "";

    /// <summary>
    /// 풋프린트가 전부 <see cref="requiredStrataCode"/> 지층 안인지. 제약이 없거나 지층 정보를 못 구하면 true.
    /// </summary>
    public bool IsInRequiredStrata(int gridX, int gridY)
    {
        if (string.IsNullOrEmpty(requiredStrataCode) || MapGenerator.instance == null) return true;
        for (int x = 0; x < size.x; x++)
        for (int y = 0; y < size.y; y++)
        {
            var strata = MapGenerator.instance.GameplayStrataAt(gridX + x, gridY + y);
            if (strata == null || strata.codeName != requiredStrataCode) return false;
        }
        return true;
    }

    /// <summary>지층 제약 안내 문구 (예: "최하층에만 지을 수 있습니다"). 제약이 없으면 null.</summary>
    public string RequiredStrataMessage
    {
        get
        {
            if (string.IsNullOrEmpty(requiredStrataCode)) return null;
            string label = requiredStrataCode;
            var db = DefinitionDatabase.Instance;
            if (db != null)
                foreach (var s in db.strata)
                    if (s != null && s.codeName == requiredStrataCode) { label = s.Label; break; }
            return $"{label}에만 지을 수 있습니다";
        }
    }

    [Tooltip("목표 온도를 쓸지. 끄면 상한 없이 계속 밉니다. ClimateControlUnit이 붙은 건물은 플레이어 지정값이 우선합니다.")]
    public bool useHeatTarget = false;

    [Tooltip("이 건물이 방을 데울(난방) 또는 식힐(냉방) 수 있는 한계 온도(℃). 목표에 가까워질수록 출력이 줄어듭니다.")]
    public float heatTargetTemperature = 22f;

    [Header("냉난방기 (ClimateControlUnit이 붙은 건물만)")]
    [Tooltip("대기 전력(W). 부하가 0이어도 이만큼은 먹습니다.")]
    public int climateIdleWatts = 60;

    [Tooltip("목표 온도와 방의 자연 평형 온도가 1도 차이날 때마다 추가되는 전력(W)")]
    public float climateWattsPerDegree = 12f;

    [Tooltip("최대 전력(W). 부하가 아무리 커도 여기서 멈춥니다.")]
    public int climateMaxWatts = 600;

    [Header("전력")]
    [Tooltip("이 건물이 가동에 필요로 하는 전력(W). 0이면 전력을 소비하지 않습니다.\n" +
             "0보다 크면 프리팹에 PowerConsumer 컴포넌트를 함께 부착하세요.")]
    public int powerConsumption = 0;

    [Tooltip("기존 건축물(바닥·벽·일반 건물)과 같은 타일에 겹쳐 설치할 수 있는지 여부.\n" +
             "• true  : 점유 그리드를 사용하지 않는 오버레이 설치물 (전선 등). 별도 레지스트리로 위치를 관리합니다.\n" +
             "• false : 일반 건물 (한 타일을 단독 점유).")]
    public bool allowOverlap = false;

    #endregion

    #region 해금

    [Header("해금")]
    [Tooltip("연구로 해금해야 건설 목록에 나타나는지 여부." + "\n" +
             "false(기본) : 처음부터 건설 가능" + "\n" +
             "true : ResearchBuildingUnlockEffect로 해금될 때까지 건설 UI에서 숨김" + "\n" +
             "반전 네이밍인 이유 — 새 bool은 기존 에셋에서 false로 역직렬화되므로," + "\n" +
             "이 방향이어야 기존 건물들이 그대로 기본 해금 상태로 남습니다.")]
    public bool requiresResearch = false;

    #endregion

    #region 방 환경

    [Header("방 환경")]
    [Tooltip("방 환경 점수. 가구·장식은 방에 있으면 더해지고(종류마다 maxPerRoom개까지), 기반시설 타일은 방을 두른 칸의 평균에 들어간다")]
    public float environmentValue = 0f;

    #endregion

    #region 부속 건물

    [Header("부속 건물 (같은 방 안의 본 건물을 돕는다)")]
    [Tooltip("이 건물이 부속으로 돕는 본 건물 ID 목록 (예: 작업 조명 → 대장간·제련소…). 비우면 부속이 아님")]
    public int[] addonForBuildingIds = new int[0];

    [Tooltip("본 건물 작업 속도 보너스 (0.1 = +10%). 같은 종류는 maxPerRoom개까지 더한다")]
    [Min(0f)] public float addonWorkSpeedBonus = 0f;

    [Tooltip("이 용도의 방에서만 돕는다 (예: 도구 선반 → 제작소). None이면 어느 방에서나")]
    public RoomUse addonRoomUse = RoomUse.None;

    [Tooltip("한 방에서 세는 최대 개수 — 더 지어도 넘는 것은 효과가 없다")]
    [Min(1)] public int maxPerRoom = 1;

    #endregion
}
