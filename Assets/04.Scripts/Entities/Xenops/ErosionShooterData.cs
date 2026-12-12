using UnityEngine;

/// <summary>
/// 침식 투사체 발사형 적 전용 데이터 (XenopsData 서브클래스).
/// Unity 에디터에서 Create > StampSystem > ErosionShooter Data 로 생성합니다.
///
/// 공통 전투 스탯은 XenopsData.hostileStats에서 읽습니다.
///   - moveSpeed           : 이동 속도
///   - attackRange         : 발사 사거리
///   - attackSpeed         : 발사 속도 (회/초)
///   - aoeErosionPerSecond / aoeErosionRange : 범위 오라 (HostileErosionAura 사용)
/// </summary>
[CreateAssetMenu(fileName = "NewErosionShooter", menuName = "StampSystem/ErosionShooter Data")]
public class ErosionShooterData : XenopsData
{
    [Header("투사체 설정 — 프리팹은 사용 안 함: 즉시 판정(RangedShot). 속도×수명 = 사선 최대 길이")]
    [Tooltip("투사체 프리팹 (사용 안 함 — 남겨 둠)")]
    public GameObject projectilePrefab;

    [Tooltip("투사체 이동 속도 (units/초)")]
    [Min(1f)] public float projectileSpeed = 8f;

    [Tooltip("투사체 최대 생존 시간 (초)")]
    [Min(0.5f)] public float projectileLifetime = 3f;

    [Tooltip("피격 1회당 적용되는 침식량")]
    [Min(0f)] public float erosionOnHit = 12f;

    [Tooltip("피격 1회당 체력 직접 피해량 — 메인은 침식, 체력 피해는 최소치")]
    [Min(0f)] public float healthDamageOnHit = 1f;

    [Tooltip("벽·건설물 명중 시 가하는 구조물 피해량 (Building.TakeDamage). 지형 타일은 1발에 파괴됨)")]
    [Min(0f)] public float structureDamage = 50f;

    [Header("추적 대상")]
    [Tooltip("None이면 프리팹 설정(ErosionShooterBehavior.trackingTargets)을 따른다. 같은 프리팹을 쓰는 적끼리 노리는 대상을 다르게 할 때 쓴다 (예: 변이체는 직원·건물 중 가장 가까운 것 — 사용자 결정).")]
    public TrackTargetType trackingOverride = TrackTargetType.None;

    public override float HitErosion => erosionOnHit;
}
