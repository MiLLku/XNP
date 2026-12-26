using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 침식 포집기 — 닫힌 방의 <b>고정 침식</b>(깊이에서 오는 침식)을 낮춥니다.
///
/// 한 대가 '침식 × 칸'으로 <see cref="capacity"/>만큼 맡으므로 넓은 방일수록 덜 낮아집니다.
/// 공기에 섞인 침식(식물·직원)은 건드리지 않습니다 — 그쪽은 환풍기의 몫입니다.
/// 낮춘 양은 <see cref="TerrainErosionManager"/>가 매 틱 다시 셈하므로, 멈추거나 방이 뚫리면 바로 돌아옵니다.
/// </summary>
[RequireComponent(typeof(Building))]
public class ErosionCollector : MonoBehaviour, IBuildingFunction
{
    /// <summary>켜져 있는 포집기 전부</summary>
    public static readonly List<ErosionCollector> All = new List<ErosionCollector>();

    [Tooltip("한 대가 낮추는 양 (침식 × 고정 침식이 있는 칸 수)")]
    [Min(0f)] [SerializeField] private float capacity = 3000f;

    private Building building;
    private PowerConsumer power;

    public float Capacity => capacity;

    /// <summary>이 기기가 선 방 (실외면 null)</summary>
    public Room CurrentRoom => RoomManager.instance != null
        ? RoomManager.instance.GetRoom(Vector2Int.FloorToInt(transform.position)) : null;

    private bool IsPowered => power == null || power.IsPowered;

    public bool IsOperating => isActiveAndEnabled && building.IsFunctional && IsPowered && CurrentRoom != null;

    private void Awake()
    {
        building = GetComponent<Building>();
        power = GetComponent<PowerConsumer>();
    }

    private void OnEnable() => All.Add(this);
    private void OnDisable() => All.Remove(this);

    /// <summary>칸 정보에 적을 상태 문구</summary>
    public string DescribeStatus()
    {
        if (!isActiveAndEnabled || !building.IsFunctional) return "멈춤 — 사용 불가";
        if (!IsPowered) return "멈춤 — 전력 부족";
        Room room = CurrentRoom;
        if (room == null) return "멈춤 — 닫힌 방이 아님";
        if (room.StrataCells == 0) return "낮출 고정 침식이 없는 방";
        return $"이 방의 고정 침식 {room.StrataErosion:0.#} → {room.FixedErosion:0.#}";
    }

    public void OnBuildingDisabled() { }
    public void OnBuildingEnabled() { }
}
