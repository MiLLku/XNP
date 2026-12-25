using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>방 용도 — 방 안의 건물이 정한다. 이름과 보너스가 있는 방은 Workshop~Bedroom뿐.</summary>
public enum RoomUse
{
    None, Workshop, Laboratory, Kitchen, Greenhouse, Bedroom,
    // 아래는 아직 방 이름이 없는 용도 — 다른 용도와 섞이면 다용도실이 되게만 쓴다
    Medical, Washing, Recreation, Training, Hiring, Husbandry, Extraction, Purification,
    Mixed
}

/// <summary>
/// 방 하나의 건물 목록과 용도. 저장하지 않고 방이 다시 계산되거나 건물 상태가 바뀔 때 새로 만든다
/// (<see cref="RoomManager.GetProfile"/>).
/// </summary>
public class RoomProfile
{
    /// <summary>방 안의 작동하는 건물 (기반시설 제외)</summary>
    public readonly List<Building> Buildings = new List<Building>();

    public RoomUse Use { get; private set; }

    /// <summary>용도는 하나인데 모자란 시설 (없으면 null)</summary>
    private string missing;

    // 방 종류별 조건 — 모든 줄을 채워야 한다. 수경 재배기는 밭 3개 몫이라 세 번 적는다.
    private static readonly Dictionary<RoomUse, (string label, int need, int[] ids)[]> Requirements =
        new Dictionary<RoomUse, (string, int, int[])[]>
    {
        { RoomUse.Workshop,   new[] { ("제련소", 1, new[] { 3300, 3310 }), ("대장간", 1, new[] { 3315, 3301 }), ("의류 제작대", 1, new[] { 3316, 3314 }) } },
        { RoomUse.Laboratory, new[] { ("연구대", 1, new[] { 4001, 4011, 4012 }), ("서가", 1, new[] { 4009 }) } },
        { RoomUse.Kitchen,    new[] { ("스토브", 1, new[] { 3306, 3307 }), ("창고", 1, new[] { 1001 }) } },
        { RoomUse.Greenhouse, new[] { ("밭 3개 또는 수경 재배기", 3, new[] { 3304, 3309, 3303, 3303, 3303 }) } },
        { RoomUse.Bedroom,    new[] { ("침대", 1, new[] { 3701, 3702, 3703 }) } },
    };

    public static string NameOf(RoomUse use)
    {
        switch (use)
        {
            case RoomUse.Workshop: return "제작소";
            case RoomUse.Laboratory: return "연구소";
            case RoomUse.Kitchen: return "조리실";
            case RoomUse.Greenhouse: return "재배실";
            case RoomUse.Bedroom: return "침실";
            case RoomUse.Mixed: return "다용도실";
            default: return "없음";
        }
    }

    /// <summary>칸 정보에 적을 문구 — "제작소", "없음 (제작소까지: 의류 제작대)"</summary>
    public string Label => missing ?? NameOf(Use);

    /// <summary>모든 방의 용도를 한 번에 다시 만든다</summary>
    public static void RebuildAll(RoomManager rooms, Dictionary<int, RoomProfile> profiles)
    {
        profiles.Clear();
        foreach (int id in rooms.Rooms.Keys) profiles[id] = new RoomProfile();

        foreach (var building in UnityEngine.Object.FindObjectsByType<Building>(FindObjectsSortMode.None))
        {
            if (building.buildingData == null || !building.IsFunctional || building.IsReleased
                || building.buildingData.category == BuildingCategory.Infrastructure) continue;
            if (profiles.TryGetValue(BuildingAddonUtil.GetRoomId(building), out var profile)) profile.Buildings.Add(building);
        }
        foreach (var profile in profiles.Values) profile.JudgeUse();
    }

    private void JudgeUse()
    {
        var uses = Buildings.Select(UseOf).Where(u => u != RoomUse.None).Distinct().ToList();
        if (uses.Count != 1)
        {
            Use = uses.Count == 0 ? RoomUse.None : RoomUse.Mixed;
            return;
        }
        if (!Requirements.TryGetValue(uses[0], out var needs)) return;

        var lacking = needs.Where(n => Buildings.Sum(b => n.ids.Count(id => id == b.buildingData.buildingID)) < n.need)
                           .Select(n => n.label).ToList();
        if (lacking.Count == 0) Use = uses[0];
        else missing = $"없음 ({NameOf(uses[0])}까지: {string.Join(", ", lacking)})";
    }

    /// <summary>건물이 정하는 용도 — 보관·전력·냉난방기·부속 건물·장식은 None(어느 방에 있어도 됨)</summary>
    private static RoomUse UseOf(Building building)
    {
        foreach (var part in building.GetComponents<MonoBehaviour>())
            switch (part)
            {
                case ProductionBuilding _:
                case CraftingTable _:
                case Incinerator _: return RoomUse.Workshop;
                case ResearchWorkbench _: return RoomUse.Laboratory;
                case CookingStation _: return RoomUse.Kitchen;
                case CropPlot _: return RoomUse.Greenhouse;
                case SleepingBed _: return RoomUse.Bedroom;
                case RecuperationBed _:
                case MedicalBed _: return RoomUse.Medical;
                case WashStation _: return RoomUse.Washing;
                case RecreationFacility _: return RoomUse.Recreation;
                case LevelUpStation _: return RoomUse.Training;
                case HiringOffice _: return RoomUse.Hiring;
                case Feeder _:
                case Incubator _: return RoomUse.Husbandry;
                case ErosionIncubator _:
                case VentExtractor _:
                case WaterPump _: return RoomUse.Extraction;
                case PurificationDevice _: return RoomUse.Purification;
            }
        return RoomUse.None;
    }
}
