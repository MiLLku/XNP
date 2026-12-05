/// <summary>소집 전투 명령. 0~3은 이전 세이브에서 쓰던 태세 값이다.</summary>
public enum CombatStance
{
    None = 4,
    Occupy = 5,
    Guard = 6,
}

/// <summary>무기 분류 — 가용 태세와 교전 방식 결정.</summary>
public enum WeaponClass
{
    Melee = 0, //근거리
    Ranged = 1, //원거리
}
