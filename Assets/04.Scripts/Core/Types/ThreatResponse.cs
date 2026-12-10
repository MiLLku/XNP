/// <summary>
/// 소집되지 않은 직원이 적대 개체(침식체·침식된 인간·동료를 공격하는 직원)를 가까이서 봤을 때의 대응.
/// 직원 설정창에서 고르고, 소집 중에는 무시된다.
/// </summary>
public enum ThreatResponse
{
    /// <summary>반격 — 하던 일을 멈추고 공격한다 (기본값)</summary>
    Counter = 0,
    /// <summary>회피 — 하던 일을 멈추고 반대쪽으로 피한다</summary>
    Evade = 1,
}
