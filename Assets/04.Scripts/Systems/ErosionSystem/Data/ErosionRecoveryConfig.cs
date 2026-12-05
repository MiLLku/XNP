using UnityEngine;

/// <summary>
/// 침식 회복 파라미터 ScriptableObject.
///
/// <b>침식 회복 경로는 셋뿐이다 (2026-07-29 확정):</b>
///   ① <b>매우 느린 자연 회복</b> — 단, 하한 아래로는 내려가지 않는다
///   ② <b>세척 시설</b>에서 세척 작업 수행 → 침식 0
///   ③ 무작위 이벤트 (기존 EventSystem의 효과로 처리)
/// 휴식·포스트레이드 보너스 회복은 이 원칙에 따라 제거됐다.
///
/// 하한이 있으므로 <b>세척 시설 없이는 침식을 완전히 지울 수 없다.</b>
/// 하한은 게임 진행에 따라 낮아진다 (연구 + 런타임 감소량 — ErosionManager.EffectiveRecoveryFloor 참고).
///
/// 생성: Create > StampSystem > Erosion Recovery Config
/// </summary>
[CreateAssetMenu(fileName = "ErosionRecoveryConfig", menuName = "StampSystem/Erosion Recovery Config")]
public class ErosionRecoveryConfig : ScriptableObject
{
    #region 자연 회복

    [Header("자연 회복 (매우 느림)")]
    [Tooltip("오라 범위 밖에서 이 시간(초) 경과 후 자연 회복 시작")]
    [Min(0)] public float outOfAuraDuration = 33f;

    [Tooltip("자연 회복 속도 (침식 / 초).\n" +
             "0.1이면 게임 하루(600초)에 60 회복 — 침식 200을 빼는 데 3일 이상 걸린다.")]
    [Min(0f)] public float naturalRecoveryPerSecond = 0.06f;

    [Tooltip("자연 회복 하한 — 이 수치 아래로는 자연 회복이 내려가지 않는다.\n" +
             "여기서 더 지우려면 세척 시설이 필요하다.\n" +
             "게임 진행에 따라 연구·런타임 감소량만큼 낮아진다 (ErosionManager가 계산).")]
    [Min(0f)] public float naturalRecoveryFloor = 50f;

    #endregion

    #region 아이템 즉시 회복

    [Header("실외 기본 침식")]
    [Tooltip("기지 바로 바깥의 기본 침식 수치. 평상시에는 고정이며 이벤트로만 바뀝니다. 밀폐된 방은 여기서 출발하고, 그 뒤로는 실외와 완전히 분리됩니다(전도 없음).")]
    [Min(0f)] public float outdoorErosionBase = 10f;

    [Header("실외 침식 — 좌우 그라디언트")]
    [Tooltip("기지에서 좌우로 멀어질수록 실외 침식이 오르게 할지.\n" +
             "깊이가 온도 축이라면 좌우는 침식 축입니다 — 멀리 나갈수록 위험하고 보상이 큰 숲이 됩니다.")]
    public bool useHorizontalGradient = true;

    [Tooltip("기지 주변 안전지대의 반경(칸). 이 안쪽은 기본 침식 그대로입니다.")]
    [Min(0f)] public float safeZoneRadius = 40f;

    [Tooltip("안전지대 밖으로 한 칸 멀어질 때마다 오르는 침식량")]
    [Min(0f)] public float erosionPerTileFromBase = 0.35f;

    [Tooltip("좌우 그라디언트로 도달할 수 있는 최대 실외 침식. 맵 끝까지 나갔을 때의 값입니다.")]
    [Min(0f)] public float maxOutdoorErosion = 60f;

    [Tooltip("실외 칸의 실효 침식 상한. 실효 침식 = 좌우 그라디언트 + 그 칸 지층 기본 침식(침식 동굴 30, 심부 35, 경계 70, 최하층 140)이고, 합이 이 값을 넘지 않습니다.")]
    [Min(0f)] public float maxEffectiveErosion = 250f;

    [Tooltip("방 침식 상한. 0이면 씬의 TerrainErosionManager 값(200)을 쓴다. 깊은 곳을 3단계 방어구로도 위험하게 두려고 300 (사용자 결정).")]
    [Min(0f)] public float roomErosionCap = 300f;

    [Header("환경 노출 (방 침식 + 타일 침식)")]
    [Tooltip("유효 침식 1당 초당 받는 침식량. 예: 0.01이면 침식 50인 방에서 초당 0.5씩 오릅니다.")]
    [Min(0f)] public float exposurePerErosionPoint = 0.01f;

    [Tooltip("환경 노출 판정 주기(초). 짧을수록 즉각적이지만 총량은 같습니다.")]
    [Min(0.1f)] public float exposureCheckInterval = 1f;

    [Header("아이템 즉시 회복")]
    [Tooltip("정화 약품 사용 시 즉시 회복되는 침식 수치 (아이템 미구현 — 향후 소모품 경로용)")]
    [Min(0)] public float purificationItemAmount = 80f;

    #endregion

    #region 방 침식 유입

    [Header("방 침식 유입 — 침식된 직원")]
    [Tooltip("직원의 침식이 이 값 이상이면 자기가 있는 방의 침식을 올리는 발원지가 됩니다. 0 = 침식이 조금이라도 있으면 (사용자 결정: 직원은 현재 침식 수치만큼 내뿜는다).")]
    [Min(0f)] public float employeeEmitThreshold = 0f;

    [Tooltip("발원지가 된 직원 한 명이 방에 넣는 초당 침식량.\n방 침식은 그 직원의 침식 수치를 넘지 않습니다.")]
    [Min(0f)] public float employeeEmitPerSecond = 0.03f;

    [Header("방 침식 유입 — 변이체")]
    [Tooltip("변이체 한 마리가 방에 넣는 초당 침식량 (직원보다 빠르게 — 사용자 결정).\n방 침식은 그 변이체의 침식 수치(변이 순간 원래 직원의 침식)를 넘지 않습니다. 기준값은 직원과 같습니다.")]
    [Min(0f)] public float mutantEmitPerSecond = 0.5f;

    [Header("방 침식 유입 — 문")]
    [Tooltip("문이 여닫히는 순간 양쪽 공간의 침식이 섞이는 비율 (0~1). 한쪽이 실외면 방만 바깥 값으로 끌려갑니다.")]
    [Range(0f, 1f)] public float doorErosionExchangeRate = 0.05f;

    [Header("방 침식 유입 — 벽")]
    [Tooltip("벽을 통해 방 침식이 바깥(그 자리의 실외·지층 침식) 쪽으로 끌려가는 속도 배율.\n" +
             "실제 속도 = 이 값 × (벽 접촉면들의 침식 투과율 합 ÷ 방 칸 수). 0이면 벽으로는 스며들지 않습니다.")]
    [Min(0f)] public float wallSeepRate = 0.003f;

    #endregion

    #region 전파 오라

    [Header("침식 전파 오라 (4단계)")]
    [Tooltip("4단계 직원이 주변 직원에게 침식을 옮기는 판정 주기 (초).\n" +
             "초당 전파량(ErosionStageConfig.auraErosionPerSecond)에 이 값을 곱해 한 번에 적용하므로,\n" +
             "주기를 늘려도 시간당 총 전파량은 같고 판정 빈도만 줄어든다.")]
    [Min(0.1f)] public float propagationCheckInterval = 8f;

    #endregion
}
