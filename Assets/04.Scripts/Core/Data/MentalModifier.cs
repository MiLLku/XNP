using System;

/// <summary>
/// 정신력 변동 하나를 나타내는 항목.
///
/// 정신력은 절대 수치를 직접 깎고 채우는 값이 아니다. 직원마다 <b>기본값</b>(EmployeeData.baseMental, 예: 50)이 있고,
/// 현재 정신력은 거기에 활성 모디파이어를 전부 더한 결과다:
/// <code>정신력 = clamp(기본값 + Σ모디파이어, 0, 최대치)</code>
///
/// 따라서 정신력 변동은 <b>영구적이지 않다</b>. 두 방식으로 원상복구된다:
///   • <b>상태형</b>(remainingTime &lt; 0) — 조건이 참인 동안만 붙어 있다. 굶주림·탈진처럼
///     <b>상황을 해결하면</b> 자동으로 사라진다.
///   • <b>시간형</b>(remainingTime ≥ 0) — 지속 시간이 지나면 사라진다. 오락·감정 폭발 목격처럼
///     <b>효과가 끝나면</b> 원래대로 돌아온다.
/// </summary>
[Serializable]
public class MentalModifier
{
    /// <summary>중복 방지 키. 같은 키로 다시 추가하면 새 항목이 쌓이지 않고 기존 항목이 갱신된다.</summary>
    public string reasonKey;

    /// <summary>UI 표시용 이름 (예: "굶주림", "오락을 즐김")</summary>
    public string displayName;

    /// <summary>정신력 가감량. 음수면 페널티, 양수면 보너스.</summary>
    public float value;

    /// <summary>남은 지속 시간(초). 음수면 상태형(조건이 해소될 때까지 유지).</summary>
    public float remainingTime;

    /// <summary>상태형(조건 기반) 모디파이어인지 여부.</summary>
    public bool IsConditional => remainingTime < 0f;
}

/// <summary>
/// 정신력 모디파이어 저장 데이터.
/// </summary>
[Serializable]
public class MentalModifierSaveData
{
    public string reasonKey;
    public string displayName;
    public float value;
    public float remainingTime;
}

/// <summary>
/// 코드가 등록하는 모디파이어의 표준 키.
/// 문자열 오타로 중복 항목이 생기는 것을 막기 위해 상수로 모아둔다.
/// </summary>
public static class MentalReason
{
    /// <summary>굶주림 (상태형 — 배가 차면 사라짐)</summary>
    public const string STARVATION = "starvation";

    /// <summary>
    /// 수면 부족 (상태형 — 자고 나면 사라짐).
    /// 피로가 낮을수록 페널티가 커지는 사다리이며, 탈진(피로 0)이 그 마지막 칸이다.
    /// 단계가 바뀌면 같은 키의 값과 표시명만 갱신된다.
    /// </summary>
    public const string EXHAUSTION = "exhaustion";

    /// <summary>
    /// 재미 (상태형 — 기준점으로 돌아오면 사라짐).
    /// 기준점(FunConfig.baseline) 아래면 페널티, 위면 보너스가 붙는 연속형 항목.
    /// </summary>
    public const string FUN = "fun";

    /// <summary>추위 (상태형 — 따뜻한 곳으로 가거나 방한 장비를 갖추면 사라짐)</summary>
    public const string COLD = "cold";

    /// <summary>더위 (상태형 — 시원한 곳으로 가거나 방열 장비를 갖추면 사라짐)</summary>
    public const string HEAT = "heat";

    /// <summary>축축함 (시간형 — 물에 닿거나 비를 맞으면 붙고, 젖어 있는 동안은 지속 시간이 계속 다시 채워짐)</summary>
    public const string DAMP = "damp";

    /// <summary>동료의 감정 폭발 목격 (시간형)</summary>
    public const string OUTBURST = "outburst";

    /// <summary>제놉스 효과 (시간형)</summary>
    public const string XENOPS = "xenops";

    /// <summary>이벤트 등 출처가 특정되지 않은 일시적 기분 (시간형)</summary>
    public const string GENERIC = "mood";

    /// <summary>
    /// 정신차림 (시간형) — 정신 이상을 한 차례 겪고 난 뒤 붙는 큰 폭의 안정 버프.
    /// 이게 붙어 있는 동안은 정신 비율이 임계점 위로 올라가 다시 터지지 않는다.
    /// </summary>
    public const string COMPOSURE = "composure";

    /// <summary>
    /// 진정 (시간형, 1게임일) — 동료를 공격하던 광란 직원이 쓰러져 제압되면 붙는다.
    /// 정신력을 거의 가득(90%)까지 끌어올려, 그동안 플레이어가 회복·세척을 시킬 수 있게 한다 (사용자 결정).
    /// </summary>
    public const string SUBDUED_CALM = "subdued_calm";

    /// <summary>타고난 기질 — 우울함·긍정적·낙천적 등 특성이 늘 거는 무드 (상태형)</summary>
    public const string TRAIT = "trait";

    /// <summary>동료의 기질 — 음침함·친절함 직원이 다른 직원에게 거는 무드 (상태형)</summary>
    public const string COLLEAGUE_TRAIT = "colleague_trait";

    /// <summary>침식 선호 — 침식 수치에 비례하는 무드 (상태형)</summary>
    public const string EROSION_LOVE = "erosion_love";

    /// <summary>방 환경 — 지금 있는 방의 환경 등급 (상태형)</summary>
    public const string ROOM = "room";

    /// <summary>내 침실 — 개인 침실의 환경 등급, 주인이 어디에 있든 (상태형)</summary>
    public const string BEDROOM = "bedroom";

    /// <summary>요리사의 요리를 먹음 (시간형). 뒤에 아이템 ID가 붙는다</summary>
    public const string CHEF_FOOD_PREFIX = "chef_food_";

    /// <summary>다른 직원 때문에 생긴 무드인지 — 사이코패스는 이걸 받지 않는다</summary>
    public static bool IsFromColleague(string key)
        => key == OUTBURST || key == COLLEAGUE_TRAIT || (key != null && key.StartsWith(CHEF_FOOD_PREFIX));
}
