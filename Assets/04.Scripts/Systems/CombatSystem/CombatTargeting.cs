using UnityEngine;

/// <summary>
/// 전투 사거리 판정과 적의 직원 타겟 선정 공통 헬퍼.
///
/// 새 적 행동을 추가할 때 직원 타겟이 필요하면 FindNearestEmployee 직접 구현 대신
/// PickEmployeeTarget을 사용할 것.
/// </summary>
public static class CombatTargeting
{
    private const float MeleeMaxHeightDifference = 1.2f;
    private static readonly Vector2 MeleeContactOffset = Vector2.up * 0.3f;

    public static bool CanReachInMelee(Vector2 from, Vector2 to, float range)
    {
        return Mathf.Abs(to.x - from.x) <= range
            && Mathf.Abs(to.y - from.y) <= MeleeMaxHeightDifference
            && !RangedShot.IsBlocked(from + MeleeContactOffset, to + MeleeContactOffset, out _);
    }

    public static float EffectiveDistance(Vector2 from, Employee emp) =>
        Vector2.Distance(from, emp.transform.position);

    /// <summary>적이 노릴 수 있는 직원인지 — 사망·위장 외투 착용자 제외 (광역 피해는 이 판정을 거치지 않는다)</summary>
    public static bool IsTargetable(Employee emp)
    {
        if (emp == null || emp.IsIncapacitated) return false;
        var eq = emp.GetComponent<EmployeeEquipment>();
        return eq == null || !eq.IsHiddenFromXenops;
    }

    /// <summary>
    /// 최근접 직원을 선정합니다 (사망 제외).
    /// </summary>
    /// <param name="from">탐색 기준점 (적 위치)</param>
    /// <param name="maxRadius">실거리 기준 탐색 반경 제한 (기본: 무제한)</param>
    public static Employee PickEmployeeTarget(Vector2 from, float maxRadius = float.MaxValue)
    {
        if (EmployeeManager.instance == null) return null;

        Employee best = null;
        float bestScore = float.MaxValue;

        foreach (var emp in EmployeeManager.instance.AllEmployees)
        {
            if (!IsTargetable(emp)) continue;
            if (Vector2.Distance(from, emp.transform.position) > maxRadius) continue;

            float score = EffectiveDistance(from, emp);
            if (score < bestScore) { bestScore = score; best = emp; }
        }
        return best;
    }
}
