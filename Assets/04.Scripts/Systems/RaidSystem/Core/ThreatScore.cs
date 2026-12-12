using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 습격 점수 (림월드식) = (직원 가치 + 자원 가치 + 건물 가치) × 난이도 배수 × 플레이 시간 보정 (× 정화 가동 중 배수).
/// 습격 결과(승리·사망)에 따른 별도 보정은 두지 않는다 — 승리 보상이 기지 가치를 올리고, 사망은 직원 가치로 이미 반영된다 (사용자 결정).
///   · 직원 가치: 살아 있는 직원마다 (작업 적성 레벨 합 + 전투 숙련 레벨 합 + 착용 장비 수 × 장비 가치 × 품질 배율)
///   · 자원 가치: 창고 재고 × 아이템 가치(<see cref="ItemValue"/>) + 장비 보관소의 장비 × 장비 가치
///   · 건물 가치: 기능하는 플레이어 건물의 건설 비용 합
/// 위협 단계(Ⅰ~Ⅴ)는 보정 전 총 가치로 정한다 (<see cref="RaidManager.StageForValue"/>, 회차 최대 유지).
/// 마리 수는 RaidManager가 이 점수를 습격 종류의 한 마리당 점수로 나눠 정한다.
/// </summary>
public static class ThreatScore
{
    /// <summary>장비 하나의 가치 (장비에 가치 값이 없어 고정)</summary>
    public const float EQUIPMENT_VALUE = 10f;

    /// <summary>만든 물건에 더해지는 노동 가치 (제작 시간 1초당) — 노동력도 가치 (사용자 결정)</summary>
    public const float LABOR_VALUE_PER_SECOND = 0.1f;

    private static Dictionary<ItemData, float> _itemValues;   // 처음 쓸 때 한 번 계산

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetItemValues() => _itemValues = null;

    [Serializable]
    public struct Breakdown
    {
        public float staff, resources, buildings;   // 가치
        public float diffMult, timeMult;            // 배수
        public float purifyMult;                    // 정화 가동 중 배수 (PurificationThreat, 평소 1)
        public float total;
        public string difficulty;

        public float Value => staff + resources + buildings;

        public override string ToString()
            => $"위협 {total:F0} ({difficulty}) = (직원 {staff:F0} + 자원 {resources:F0} + 건물 {buildings:F0} = {Value:F0}) × 난이도 {diffMult:F3} × 시간 {timeMult:F2}"
               + (purifyMult > 1f ? $" × 정화 {purifyMult:F2}" : "");
    }

    /// <summary>지금 기지 상태로 점수를 낸다</summary>
    public static Breakdown Compute(ThreatDifficulty d)
    {
        float day = DayCycle.instance != null ? DayCycle.instance.Day + DayCycle.instance.TimeNormalized : 1f;
        var b = Compute(d, day, StaffValue(), ResourceValue(), BuildingValue());
        // 정화 가동 중엔 날이 갈수록 습격이 커진다 — 위협 단계(기지 가치 문턱)는 그대로
        b.purifyMult = PurificationThreat.ThreatMultiplier;
        b.total *= b.purifyMult;
        return b;
    }

    /// <summary>값을 직접 넣어 점수를 낸다 (테스트·표 뽑기용)</summary>
    public static Breakdown Compute(ThreatDifficulty d, float day, float staff, float resources, float buildings)
    {
        var b = new Breakdown { staff = staff, resources = resources, buildings = buildings, purifyMult = 1f };
        if (d == null) { b.diffMult = 1f; b.timeMult = 1f; b.total = 20f; b.difficulty = "-"; return b; }
        b.difficulty = d.displayName;
        b.diffMult = d.valueMultiplier;
        b.timeMult = d.TimeMultiplier(day);
        b.total = b.Value * b.diffMult * b.timeMult;
        return b;
    }

    /// <summary>보정 전 총 가치 (위협 단계 판정용)</summary>
    public static float TotalValue() => StaffValue() + ResourceValue() + BuildingValue();

    public static float StaffValue()
    {
        float v = 0f;
        if (EmployeeManager.instance == null) return v;
        foreach (var e in EmployeeManager.instance.AllEmployees)
        {
            if (e == null || e.State == EmployeeState.Dead) continue;
            if (e.Growth != null)
            {
                foreach (WorkType wt in Enum.GetValues(typeof(WorkType))) v += e.Growth.GetAptitudeLevel(wt);
                v += e.Growth.GetCombatLevel(CombatSkillType.Melee) + e.Growth.GetCombatLevel(CombatSkillType.Ranged);
            }
            var eq = e.GetComponent<EmployeeEquipment>();
            if (eq == null) continue;
            foreach (EquipmentSlot s in Enum.GetValues(typeof(EquipmentSlot)))
                if (eq.GetItemInSlot(s) != null) v += EQUIPMENT_VALUE * eq.QualityMult(s);
        }
        return v;
    }

    /// <summary>
    /// 아이템 1개의 가치. 원자재는 <see cref="ItemData.baseValue"/>,
    /// 만드는 물건은 (재료 가치 합 + 제작 시간 × 노동 가치) ÷ 나오는 개수 — 레시피가 여럿이면 가장 싼 것.
    /// </summary>
    public static float ItemValue(ItemData item)
    {
        var db = GameDatabase.Instance;
        if (item == null || db == null) return 0f;
        _itemValues ??= new Dictionary<ItemData, float>();
        if (_itemValues.TryGetValue(item, out float cached)) return cached;

        _itemValues[item] = item.baseValue;   // 레시피가 서로 물려도 무한히 돌지 않게 먼저 넣어 둔다
        if (db.HasEquipmentData(item.itemID)) return _itemValues[item] = 1f;   // 장비는 보관소에서 따로 센다 (EQUIPMENT_VALUE)

        float best = float.MaxValue;
        foreach (var r in db.GetAllRecipeData())
        {
            if (r == null || r.outputItem != item || r.requiredMaterials == null) continue;
            float cost = r.craftingTime * LABOR_VALUE_PER_SECOND;
            foreach (var m in r.requiredMaterials) cost += m.amount * ItemValue(m.item);
            best = Mathf.Min(best, cost / Mathf.Max(1, r.outputAmount));
        }
        if (db.allCookingRecipeData != null)
            foreach (var r in db.allCookingRecipeData)
            {
                if (r == null || (r.output != item && r.erosionOutput != item && r.chefOutput != item && r.chefErosionOutput != item)) continue;
                // 재료 종류를 가리지 않으므로 가장 싼 조리 재료로 친다
                float ingredient = float.MaxValue;
                foreach (var i in db.GetAllItemData())
                    if (i != null && i.isFood && i.foodKind == FoodKind.Ingredient) ingredient = Mathf.Min(ingredient, i.baseValue);
                if (ingredient == float.MaxValue) ingredient = 0f;
                best = Mathf.Min(best, (r.cookTime * LABOR_VALUE_PER_SECOND + r.ingredientCount * ingredient) / Mathf.Max(1, r.outputCount));
            }
        return _itemValues[item] = best < float.MaxValue ? best : item.baseValue;
    }

    public static float ResourceValue()
    {
        float v = 0f;
        if (InventoryManager.instance != null)
            foreach (var kv in InventoryManager.instance.GetAllItems()) v += kv.Value * ItemValue(kv.Key);
        if (EquipmentStorageManager.instance != null) v += EquipmentStorageManager.instance.PooledCount * EQUIPMENT_VALUE;
        return v;
    }

    public static float BuildingValue()
    {
        float v = 0f;
        foreach (var b in UnityEngine.Object.FindObjectsByType<Building>(FindObjectsSortMode.None))
        {
            if (b == null || b.buildingData == null || !b.IsFunctional || b.buildingData.requiredResources == null) continue;
            foreach (var c in b.buildingData.requiredResources) v += c.amount;
        }
        return v;
    }
}
