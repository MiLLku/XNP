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
/// 방 하나의 건물 목록과 용도, 환경 점수. 저장하지 않고 방이 다시 계산되거나 건물 상태가 바뀔 때 새로 만든다
/// (<see cref="RoomManager.GetProfile"/>).
/// </summary>
public class RoomProfile
{
    /// <summary>방 안의 작동하는 건물 (기반시설 제외)</summary>
    public readonly List<Building> Buildings = new List<Building>();

    public RoomUse Use { get; private set; }

    /// <summary>용도는 하나인데 모자란 시설 (없으면 null)</summary>
    private string missing;

    private readonly Room room;
    private SleepingBed onlyBed;
    private float? wallScore;

    private RoomProfile(Room room) => this.room = room;

    /// <summary>개인 침실의 주인 — 침대가 하나뿐인 침실이고 그 침대에 주인이 있을 때만 (아니면 null)</summary>
    public Employee PersonalOwner => Use == RoomUse.Bedroom && onlyBed != null ? onlyBed.Owner : null;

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

    #region 환경

    private const float NATURAL_WALL = -3f;
    private const float STARTER_WALL = 3f; // 시작 방 구조물은 건물 데이터가 없다
    private const int FULL_FURNITURE_CELLS = 40; // 가구 점수를 온전히 받는 방 크기

    // 점수가 이 값 이상이면 그 등급
    private static readonly (float min, string label, int mood)[] Grades =
        { (10, "훌륭함", 5), (5, "좋음", 3), (2, "보통", 1), (float.MinValue, "열악", 0) };
    private const int WORST_MOOD = -5;

    private string intruder;  // 1초마다 새로 찾는다 (MarkIntruders)
    private bool erosionFloor;

    /// <summary>방을 '최악'으로 만드는 것 (없으면 null) — 있으면 점수를 모두 무시한다</summary>
    private string Threat
    {
        get
        {
            if (intruder != null) return intruder;
            _ = WallScore; // 벽을 훑으면서 침식 발판도 찾는다
            return erosionFloor ? "침식 발판" : null;
        }
    }

    /// <summary>방을 두른 칸의 평균 점수 (칸마다 한 번, 문 제외)</summary>
    private float WallScore => wallScore ?? (wallScore = JudgeWalls()).Value;
    // 방이 FULL_FURNITURE_CELLS보다 크면 넓은 만큼 옅어진다 — 문 없이 이어진 기지가 장식 몇 개로 '좋음'이 되지 않게
    private float FurnitureScore => Buildings.Where(b => b != null).GroupBy(b => b.buildingData)
        .Sum(g => Mathf.Min(g.Count(), g.Key.maxPerRoom) * g.Key.environmentValue)
        * Mathf.Min(1f, (float)FULL_FURNITURE_CELLS / Mathf.Max(1, room.CellCount));
    private (float min, string label, int mood) Grade { get { float score = WallScore + FurnitureScore; return Grades.First(g => score >= g.min); } }

    /// <summary>이 방이 주는 정신력</summary>
    public int Mood => Threat != null ? WORST_MOOD : Grade.mood;

    /// <summary>정신력 내역에 붙일 원인 — " (침식체)", 평소엔 빈 문자열</summary>
    public string MoodCause => Threat != null ? $" ({Threat})" : "";

    /// <summary>"좋음 5 (벽 +2, 가구 +3), 무드 +3" 또는 "최악 (침식 발판), 무드 -5"</summary>
    public string EnvironmentLabel
        => (Threat != null ? $"최악 ({Threat})"
            : $"{Grade.label} {WallScore + FurnitureScore:0.#} (벽 {WallScore:+0.#;-0.#;0}, 가구 {FurnitureScore:+0.#;-0.#;0})") + $", 무드 {Mood:+0;-0;0}";

    /// <summary>
    /// 적대 침식체나 야생 침식 식물이 안에 있는 방을 표시한다. 방마다 칸을 훑지 않고 개체 목록을 한 번 훑는다.
    /// 숨은 위장체는 침식체 목록에 없으므로 드러나지 않는다 — 침식 발원지 목록으로 바꾸면 단서가 새니 쓰지 말 것.
    /// </summary>
    public static void MarkIntruders(RoomManager rooms, Dictionary<int, RoomProfile> profiles)
    {
        foreach (var profile in profiles.Values) profile.intruder = null;

        foreach (var plant in UnityEngine.Object.FindObjectsByType<PlantBase>(FindObjectsSortMode.None))
            if (plant.Host == null && (plant is ErosionPlantEntity || plant.Definition?.spawnConditions?.orErodedHabitat == true)
                && profiles.TryGetValue(rooms.GetRoomId(plant.Cell), out var profile)) profile.intruder = "침식 식물";

        if (XenopsManager.instance == null) return;
        foreach (var enemy in XenopsManager.instance.ActiveXenops)
            if (EmployeeCombat.IsHostile(enemy)
                && profiles.TryGetValue(rooms.GetRoomId(Vector2Int.FloorToInt(enemy.transform.position)), out var profile)) profile.intruder = "침식체";
    }

    private float JudgeWalls()
    {
        float sum = 0f;
        int count = 0;
        GameMap map = MapGenerator.instance.GameMapInstance;
        foreach (var cell in room.BoundaryFaces.Distinct())
        {
            var building = Building.GetBuildingAt(cell);
            if (building != null && building.GetComponent<Door>() != null) continue;

            if (map.TileGrid[cell.x, cell.y] == (int)TileType.ErosionFloor) erosionFloor = true;
            count++;
            var data = building != null ? building.buildingData : null;
            if (data != null) sum += data.category == BuildingCategory.Infrastructure ? data.environmentValue : 0;
            else sum += map.TileGrid[cell.x, cell.y] != (int)TileType.Air ? NATURAL_WALL : STARTER_WALL;
        }
        return count > 0 ? Mathf.Round(sum / count * 10f) / 10f : 0f;
    }

    #endregion

    /// <summary>모든 방의 용도를 한 번에 다시 만든다</summary>
    public static void RebuildAll(RoomManager rooms, Dictionary<int, RoomProfile> profiles)
    {
        profiles.Clear();
        foreach (var pair in rooms.Rooms) profiles[pair.Key] = new RoomProfile(pair.Value);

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
        var beds = Buildings.Select(b => b.GetComponent<SleepingBed>()).Where(b => b != null).ToList();
        onlyBed = beds.Count == 1 ? beds[0] : null;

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
