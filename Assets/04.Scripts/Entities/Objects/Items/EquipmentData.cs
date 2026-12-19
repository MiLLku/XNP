using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 장비 데이터 ScriptableObject.
/// 일반 아이템을 장비로 확장하여 스탯 보정, 패시브 효과, 능력을 정의합니다.
///
/// 사용법:
///   1. Create > StampSystem > Equipment Data 로 생성
///   2. itemData에 기반 ItemData SO 할당
///   3. slot, statModifier, passiveEffects, abilities 설정
///   4. GameDatabase.allEquipmentData에 등록
/// </summary>
[CreateAssetMenu(fileName = "NewEquipment", menuName = "StampSystem/Equipment Data")]
public class EquipmentData : ScriptableObject
{
    [Header("기본 정보")]
    [Tooltip("기반 아이템 데이터 (ID, 이름, 아이콘)")]
    public ItemData itemData;

    [TextArea(2, 4)]
    [Tooltip("장비 설명")]
    public string description;

    [Tooltip("장착 슬롯")]
    public EquipmentSlot slot;

    [Header("전투 (무기/방어구)")]
    [Tooltip("무기 분류 — 가용 전투 태세와 적용될 숙련(근접/원거리)을 결정")]
    public WeaponClass weaponClass = WeaponClass.Melee;

    // ── 전투 능력치는 전적으로 무기가 보유한다. 직원의 근접/원거리 숙련은 이 값들을 '조정'할 뿐이다. ──

    [Tooltip("기본 데미지. 직원 숙련과 전투 특성이 여기에 배율로 곱해집니다.")]
    [Min(0f)] public float baseDamage = 10f;

    [Tooltip("기본 명중률 (0~1). 빗나가면 데미지 0으로 처리됩니다.")]
    [Range(0f, 1f)] public float accuracy = 0.9f;

    [Tooltip("방어 관통력 (0~1). 대상의 방어율에서 이만큼 차감합니다. 0.3이면 방어 30%p 무시.")]
    [Range(0f, 1f)] public float penetration = 0f;

    [Tooltip("공격 사거리 (타일). 근접 ~1.5, 원거리 6~8")]
    [Min(0.5f)] public float attackRange = 1.5f;

    [Tooltip("공격 간격 (초)")]
    [Min(0.1f)] public float attackInterval = 1.2f;

    [Tooltip("조준 시간 (초, 원거리 전용) — 매 사격 전에 멈춰 서서 조준. 대상이 사거리를 벗어나거나 움직이면 처음부터")]
    [Min(0f)] public float aimTime = 0f;

    [Tooltip("거리별 피해 배율 (원거리 전용, 산탄총) — 가까이(FALLOFF_NEAR 타일 이내) 배율. 둘 다 1이면 거리 무관")]
    [Min(0f)] public float nearDamageMult = 1f;

    [Tooltip("거리별 피해 배율 — 최대 사거리에서의 배율. 사이는 선형")]
    [Min(0f)] public float farDamageMult = 1f;

    public const float FALLOFF_NEAR = 2f;

    /// <summary>거리에 따른 피해 배율 (산탄총: 가까울수록 세고 멀수록 약하다)</summary>
    public float RangeDamageMultiplier(float distance)
    {
        if (weaponClass != WeaponClass.Ranged || (nearDamageMult == 1f && farDamageMult == 1f)) return 1f;
        float t = Mathf.InverseLerp(FALLOFF_NEAR, Mathf.Max(FALLOFF_NEAR + 0.1f, attackRange), distance);
        return Mathf.Lerp(nearDamageMult, farDamageMult, t);
    }

    [Tooltip("방어형 장비 — 보유 시 '방어' 태세 활성 (감쇄 증폭 + 어그로)")]
    public bool isDefensiveGear = false;

    [Header("환경 보호")]
    [Tooltip("방한 레벨. 레벨 1당 견디는 하한이 TemperatureConfig.degreesPerProtectionLevel 만큼 내려갑니다.")]
    [Min(0)] public int coldProtectionLevel = 0;

    [Tooltip("견딜 수 있는 온도 가산(℃). 착용 장비끼리 합산해 맨몸 기준(TemperatureConfig.comfortMax)에 더합니다.\n" +
             "칸 온도가 그 합 이하면 더위 페널티가 없습니다. 예: 맨몸 35 + 내열 슈트 I 15 = 50도까지.")]
    [Min(0)] public int heatTolerance = 0;

    [Tooltip("견딜 수 있는 침식. 착용 장비끼리 합산합니다.\n" +
             "방 침식과 적 공격 한 번의 침식은 이 값을 넘은 만큼만 받고, 적 오라는 하나하나 비교해 이 값보다 작으면 막고 같거나 크면 그 오라를 전부 받습니다.")]
    [Min(0)] public int erosionTolerance = 0;

    [Tooltip("착용하면 적(제놉스)의 공격 대상 선정에서 빠집니다. 광역 피해(폭발·산성 등)는 그대로 받습니다.")]
    public bool hiddenFromXenops = false;

    [Header("내구도")]
    [Tooltip("최대 내구도. 작업 마모·전투 소모로 감소하며 0이 되면 파괴됩니다.")]
    [Min(1)] public float maxDurability = 100f;

    [Tooltip("파괴 불가 (유니크 장비) — 내구도가 감소하지 않습니다.")]
    public bool indestructible = false;

    [Tooltip("작업 중 초당 마모량 (0.02 = 100 내구도 기준 약 83분 작업)")]
    [Min(0f)] public float workWearPerSecond = 0.02f;

    [Tooltip("전투 소모량 — 무기: 공격 1회당 / 방어구: 피격 1회당")]
    [Min(0f)] public float combatWearPerHit = 1f;

    // shortcut: 수선 시스템은 보류 — 틀(진입점 EmployeeEquipment.Repair)만 있고 건물·작업·UI·연구 없음. 수선대·'수선' 작업을 만들 때 연결.
    // 수선 가능 여부는 장비 종류가 아니라 개체의 품질로 정한다 — '전설적'만 (EmployeeEquipment.CanRepair).
    [Header("수선 (보류 — 틀만)")]
    [Tooltip("내구도를 최대로 되돌리는 데 드는 수선 자원 (보류)")]
    public List<ResourceCost> repairCost = new List<ResourceCost>();

    [Header("스탯 보정")]
    [Tooltip("장착 시 직원 스탯 변경")]
    public EquipmentStatModifier statModifier;

    [Header("패시브 효과")]
    [Tooltip("항상 적용되는 특성")]
    public EquipmentPassiveEffects passiveEffects;

    [Header("1회용 (다용도구)")]
    [Tooltip("조건이 되면 저절로 쓰이고 사라지는 장비. trigger가 None이면 일반 장비입니다.")]
    public EquipmentConsumable consumable = new EquipmentConsumable();

    [Header("능력")]
    [Tooltip("액티브/트리거 기반 스킬 목록")]
    public List<EquipmentAbility> abilities = new List<EquipmentAbility>();

    /// <summary>1회용 장비인지</summary>
    public bool IsConsumable => consumable != null && consumable.trigger != ConsumableTrigger.None;

    [Header("금속 단계 (레벨 스케일링)")]
    [Tooltip("0 = 금속 아님(배율 없음). 1 구리 · 2 청동 · 3 은 · 4 철 · 5 정련 합금 · 6 침정석 · 7 침정 합금 · 8 에테리온.\n" +
             "피해·피해 감소에 성능 배율, 최대 내구도에 내구 배율, 착용 장비(무기 제외)의 견딜 수 있는 침식에 보너스가 붙는다.")]
    [Range(0, MAX_METAL_TIER)] public int metalTier = 0;

    public const int MAX_METAL_TIER = 8;
    // shortcut: 임시 수치 (Notion 22 「금속 테크 사다리 v2」) — 단계 0은 금속 아님
    private static readonly float[] PerformanceByTier = { 1f, 1.0f, 1.3f, 1.5f, 1.8f, 2.2f, 2.6f, 3.1f, 3.8f };
    private static readonly float[] DurabilityByTier  = { 1f, 1.0f, 1.4f, 1.6f, 2.2f, 2.6f, 3.0f, 3.4f, 4.5f };
    private static readonly int[]   ErosionBonusByTier = { 0, 0, 0, 3, 0, 2, 6, 4, 8 };

    private int Tier => Mathf.Clamp(metalTier, 0, MAX_METAL_TIER);
    public float PerformanceMultiplier => PerformanceByTier[Tier];
    public float DurabilityMultiplier => DurabilityByTier[Tier];

    /// <summary>실효 피해 (기본 피해 × 성능 배율)</summary>
    public float Damage => baseDamage * PerformanceMultiplier;
    /// <summary>실효 피해 감소 % (× 성능 배율, 합산은 100%에서 자른다)</summary>
    public float DamageReduction => passiveEffects != null ? passiveEffects.damageReduction * PerformanceMultiplier : 0f;
    /// <summary>실효 최대 내구도 (× 내구 배율)</summary>
    public float MaxDurability => maxDurability * DurabilityMultiplier;
    /// <summary>실효 견딜 수 있는 침식 (착용 장비만 단계 보너스)</summary>
    public int ErosionTolerance => erosionTolerance + (slot != EquipmentSlot.Weapon ? ErosionBonusByTier[Tier] : 0);
}

/// <summary>
/// 장비 스탯 보정.
/// 장착 시 직원의 기본 스탯에 가감합니다.
/// </summary>
[Serializable]
public struct EquipmentStatModifier
{
    [Tooltip("최대 체력 변경 (절대값)")]
    public float maxHealthModifier;

    [Tooltip("최대 정신력 변경 (절대값)")]
    public float maxMentalModifier;

    [Tooltip("무기 데미지 가산 (절대값). 직원 공격력이 아니라 '무기 데미지'에 더해집니다.\n" +
             "장갑·반지처럼 무기가 아닌 장비가 공격을 보조할 때 사용하세요.")]
    public int damageBonus;

    [Tooltip("전체 작업 속도 보정 (%)")]
    public float workSpeedModifier;

    [Tooltip("배고픔 감소 속도 보정 (%)")]
    public float hungerRateModifier;

    [Tooltip("피로 증가 속도 보정 (%)")]
    public float fatigueRateModifier;

    [Tooltip("이동 속도 보정 (%)")]
    public float moveSpeedModifier;

    /// <summary>모든 값이 0인지 확인</summary>
    public bool IsEmpty =>
        maxHealthModifier == 0f && maxMentalModifier == 0f && damageBonus == 0 &&
        workSpeedModifier == 0f && hungerRateModifier == 0f && fatigueRateModifier == 0f &&
        moveSpeedModifier == 0f;
}

/// <summary>
/// 장비 패시브 효과.
/// 장착 중 항상 적용되는 특성입니다.
/// </summary>
[Serializable]
public class EquipmentPassiveEffects
{
    [Header("환경")]
    [Tooltip("야간 작업 가능")]
    public bool enableNightWork;

    [Tooltip("비 보호")]
    public bool rainProtection;

    [Header("전투")]
    [Tooltip("피해 감소 (%)")]
    [Range(0, 100)]
    public float damageReduction;

    [Header("자원")]
    [Tooltip("추가 산출 확률 (0~1)")]
    [Range(0, 1)]
    public float bonusYieldChance;

    [Header("작업")]
    [Tooltip("작업 타입별 속도 보정")]
    public WorkSpeedModifier[] workTypeModifiers;

    [Header("이동")]
    [Tooltip("물속 감속 무시 (용암은 그대로 느려짐)")]
    public bool ignoreWaterSlow;
}

/// <summary>1회용 장비가 저절로 쓰이는 조건</summary>
public enum ConsumableTrigger
{
    /// <summary>1회용이 아님</summary>
    None,

    /// <summary>체력이 최대치의 일정 비율 이하로 떨어지면</summary>
    LowHealth,

    /// <summary>직원 침식이 '침식 유지 수치 + 문턱' 이상이면</summary>
    HighErosion,

    /// <summary>저절로 쓰이지 않음 — 플레이어 명령으로 쓴다 (정화 수류탄: 소집 직원 우클릭)</summary>
    Command
}

/// <summary>
/// 1회용 장비(다용도구 칸) — 조건이 되면 저절로 쓰이고 사라집니다.
/// 다 쓴 뒤 보관소에서 같은 장비를 자동으로 다시 끼우지는 않습니다.
/// </summary>
[Serializable]
public class EquipmentConsumable
{
    [Tooltip("저절로 쓰이는 조건. None이면 1회용이 아닙니다.")]
    public ConsumableTrigger trigger = ConsumableTrigger.None;

    [Tooltip("조건 값 — LowHealth: 최대 체력 대비 비율(0.3 = 30% 이하) / HighErosion: 침식 유지 수치에 더하는 값(30이면 유지 수치+30 이상)")]
    public float threshold;

    [Tooltip("쓰면 회복하는 체력")]
    [Min(0f)] public float healthRestore;

    [Tooltip("쓰면 줄어드는 직원 침식")]
    [Min(0f)] public float erosionReduce;
}

/// <summary>
/// 장비 능력 (액티브/트리거 스킬).
/// 발동 조건에 따라 자동 또는 수동으로 발동됩니다.
/// </summary>
[Serializable]
public class EquipmentAbility
{
    [Header("기본 정보")]
    [Tooltip("능력 이름")]
    public string abilityName;

    [TextArea(1, 3)]
    [Tooltip("능력 설명")]
    public string description;

    [Tooltip("아이콘")]
    public Sprite icon;

    [Header("발동 조건")]
    [Tooltip("발동 조건 타입")]
    public AbilityTriggerType triggerType;

    [Tooltip("패시브 트리거 발동 확률 (0~1, Active는 무시)")]
    [Range(0, 1)]
    public float triggerChance = 1f;

    [Header("효과")]
    [Tooltip("효과 종류")]
    public AbilityEffectType effectType;

    [Tooltip("효과 수치 (피해량, 회복량, 보호막 HP 등)")]
    public float effectValue;

    [Tooltip("효과 범위 (AoE 계열)")]
    public float effectRadius;

    [Tooltip("효과 지속 시간 (보호막, 버프 등)")]
    public float duration;

    [Header("쿨다운")]
    [Tooltip("재사용 대기 시간 (초)")]
    public float cooldown = 10f;
}
