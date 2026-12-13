using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 제노프스 데이터 템플릿 (ScriptableObject).
/// Unity 에디터에서 Create > StampSystem > Xenops Data 로 생성합니다.
///
/// 모든 제노프스는 최소 1개의 이로운 효과(benefits)와
/// 최소 1개의 해로운 효과(drawbacks)를 가져야 합니다.
/// </summary>
[CreateAssetMenu(fileName = "NewXenops", menuName = "StampSystem/Xenops Data")]
public class XenopsData : ScriptableObject
{
    #region 기본 정보

    [Header("기본 정보")]
    [Tooltip("제노프스 ID (GameIDRegistry.Xenops 범위: 6000~6999)")]
    public int xenopsID;

    [Tooltip("제노프스 이름")]
    public string xenopsName;

    [TextArea(2, 4)]
    [Tooltip("제노프스 설명")]
    public string description;

    [Tooltip("아이콘")]
    public Sprite icon;

    [Tooltip("제노프스 타입")]
    public XenopsType xenopsType;

    [Tooltip("난이도 등급 (F~S)")]
    public XenopsGrade grade = XenopsGrade.D;

    [Tooltip("프리팹 (타입별 Behavior 컴포넌트가 부착된 상태)")]
    public GameObject prefab;

    #endregion

    #region 효과

    [Header("효과")]
    [Tooltip("이로운 효과 목록 (최소 1개)")]
    public List<XenopsEffect> benefits = new List<XenopsEffect>();

    [Tooltip("해로운 효과 목록 (최소 1개)")]
    public List<XenopsEffect> drawbacks = new List<XenopsEffect>();

    #endregion

    #region 건물 공격

    [Header("건물 공격")]
    [Tooltip("직원에게 가는 길이 막히면 가로막는 건물(벽·문 등)을 부수고 들어온다")]
    public bool canBreachBuildings = true;

    [Tooltip("넘지 못하는 낭떠러지·높은 벽 앞에서 침식 발판을 깔아 다리·계단을 만든다")]
    public bool canBuildFloor = true;

    [Tooltip("돌파·발판으로도 닿을 곳이 없으면(막힌 굴) 자연 지형을 파며 직원 쪽으로 파고든다 (자원 없음)")]
    public bool canDigTerrain = true;

    [Tooltip("브리칭형 — 직원보다 벽(막는 건물)을 먼저 노린다 (EnemyNavigator 0단계, 자폭체)")]
    public bool prefersBreaching = false;

    #endregion

    #region 원거리 사격 (원거리 적 전용 — 침식 사수·스피터)

    [Header("원거리 사격 (원거리 적 전용)")]
    [Tooltip("매 사격 전에 멈춰 서서 조준하는 시간 (초). 대상이 사거리를 벗어나면 처음부터")]
    [Min(0f)] public float rangedAimTime = 0.6f;

    [Tooltip("명중률 (0~1). 빗나가면 피해 없음 — 투사체는 대상 옆으로 비껴 날아간다")]
    [Range(0f, 1f)] public float rangedAccuracy = 0.8f;

    /// <summary>이번 사격이 맞는지 굴린다</summary>
    public bool RollRangedHit() => Random.value <= rangedAccuracy;

    /// <summary>공격 한 번의 침식량 — 근접은 hostileStats, 원거리 적은 각자 데이터</summary>
    public virtual float HitErosion => hostileStats != null ? hostileStats.meleeErosionOnHit : 0f;

    #endregion

    #region 도감

    [Header("도감 (연구도 0~100% — 100%면 이 제놉스의 장비 연구 3개가 열림)")]
    [Tooltip("처음 보는 개체가 시야에 들어올 때 오르는 연구도 (개체당 1회). 위협도가 높을수록 크게.")]
    [Min(0f)] public float codexObservePercent = 3f;

    [Tooltip("한 마리 처치할 때 오르는 연구도. 위협도 2(보통) 기준 8 → 처치만으로 약 13마리.")]
    [Min(0f)] public float codexKillPercent = 8f;

    #endregion

    #region 해석 시스템

    [Header("해석 시스템")]
    [Tooltip("최대 해석도 레벨")]
    [Min(1)]
    public int maxInterpretationLevel = 10;

    [Tooltip("레벨 1→2에 필요한 기본 경험치")]
    [Min(1)]
    public int baseExpRequired = 50;

    [Tooltip("상호작용 1회당 획득 경험치")]
    [Min(1)]
    public int expPerInteraction = 10;

    #endregion

    #region 장비형 설정

    [Header("장비형 설정 (Equipment 전용)")]
    [Tooltip("장비 슬롯 (장비형 전용)")]
    public EquipmentSlot equipmentSlot;

    #endregion

    #region 환경/잠입체 설정

    [Header("환경/잠입체 설정")]
    [Tooltip("효과 영향 범위 (환경형)")]
    [Min(0)]
    public float effectRadius = 3f;

    [Tooltip("자원 소모/생산 간격 — 초 (잠입체)")]
    [Min(0.1f)]
    public float infiltrateInterval = 30f;

    #endregion

    #region 개체형 전투 스탯

    [Header("개체형 전투 스탯 (Hostile 전용)")]
    [Tooltip("이동속도·체력·방어력·공격 스탯 및 범위 침식 설정.\nxenopsType이 Hostile일 때만 사용됩니다.")]
    public HostileCombatStats hostileStats = new HostileCombatStats();

    #endregion

    #region 에디터 검증

    private void OnValidate()
    {
        if (!GameIDRegistry.Xenops.IsValid(xenopsID) && xenopsID != 0)
        {
            Debug.LogWarning(
                $"[XenopsData] {xenopsName}: ID {xenopsID}는 Xenops 범위(6000~6999)에 속하지 않습니다!");
        }

        // Hostile 타입(전투 개체)은 직원 장착/연구 대상이 아니므로 benefits/drawbacks 불필요
        if (xenopsType != XenopsType.Hostile)
        {
            if (benefits.Count == 0)
                Debug.LogWarning($"[XenopsData] {xenopsName}: 이로운 효과가 없습니다! 최소 1개 필요.");

            if (drawbacks.Count == 0)
                Debug.LogWarning($"[XenopsData] {xenopsName}: 해로운 효과가 없습니다! 최소 1개 필요.");
        }
    }

    #endregion
}

// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// 개체형(Hostile) 제놉스 전투 스탯.
/// XenopsData.hostileStats 필드로 사용됩니다.
/// </summary>
[System.Serializable]
public class HostileCombatStats
{
    [Header("이동")]
    [Tooltip("이동 속도 (units/second)")]
    [Min(0)] public float moveSpeed = 2f;

    [Header("체력 / 방어")]
    [Tooltip("최대 체력")]
    [Min(1)] public float maxHealth = 100f;

    [Tooltip("방어력 (0~1, 받는 피해 감소율. 0.3 = 30% 감소)")]
    [Range(0f, 1f)] public float defense = 0f;

    [Header("공격")]
    [Tooltip("공격 속도 (회/초)")]
    [Min(0.01f)] public float attackSpeed = 1f;

    [Tooltip("공격력 (1회 체력 피해량)")]
    [Min(0)] public float attackDamage = 10f;

    [Tooltip("공격 사거리 (블럭 수)")]
    [Min(0)] public float attackRange = 1f;

    [Tooltip("크기 (블럭 수)")]
    [Min(1)] public int size = 1;

    [Tooltip("근접 적이 벽·건물에 주는 피해 (0 = 공격력과 같음). 사람에게는 약해도 벽은 뚫어야 하는 적에 쓴다")]
    [Min(0)] public float structureDamage = 0f;

    [Tooltip("근접 공격 한 번이 직원에게 주는 침식량 (0 = 없음, 원거리 적은 각자 데이터를 쓴다)")]
    [Min(0)] public float meleeErosionOnHit = 0f;

    [Header("범위 침식 (모든 개체형 공통)")]
    [Tooltip("오라 — 범위 안 직원에게 붙는 침식량. 견딜 수 있는 침식이 이 값보다 커야 막는다. 위협 단계와 무관한 고정값")]
    [Min(0)] public float aoeErosionPerSecond = 2f;

    [Tooltip("범위 침식 반경 (블럭 수)")]
    [Min(0)] public float aoeErosionRange = 3f;

    [Tooltip("절대 침식 오라 — 반경(aoeErosionRange) 안의 직원에게 초당 이만큼 침식을 올린다. 방어구의 침식 무시와 개체당 상한을 무시하고, 범위를 벗어나도 돌려주지 않는다. 여러 마리면 합산. 0 = 없음 (사용자 결정: 직원이 변이한 변이체용)")]
    [Min(0)] public float absoluteErosionAuraPerSecond = 0f;

    [Tooltip("이 개체 하나가 직원 한 명에게 줄 수 있는 침식 총량(오라 + 공격). 음수면 60.")]
    public float erosionCapPerEmployee = -1f;

    /// <summary>직원 한 명당 이 개체에게서 받을 수 있는 침식 상한</summary>
    public float ErosionCapPerEmployee => erosionCapPerEmployee >= 0f ? erosionCapPerEmployee : 60f; // shortcut: 임시 수치

    [Header("드랍")]
    [Tooltip("제압/사망 시 드랍 아이템 ID (0 = 없음)")]
    public int subdueDropItemId = 0;

    [Tooltip("드랍 수량")]
    [Min(0)] public int subdueDropAmount = 1;

    [Tooltip("처치 시 침식 결정체(방어구 재료) 1개를 바닥에 떨굴 확률. 0이면 안 떨굼.\n" +
             "위협 단계마다 XenopsHealth.CRYSTAL_CHANCE_PER_STAGE만큼 오른다 — 초반 방어구 재료의 주 공급원(물량 적)")]
    [Range(0f, 1f)] public float erosionCrystalDropChance = 0f;
}
