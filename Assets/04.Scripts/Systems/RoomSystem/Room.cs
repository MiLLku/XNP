using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 밀폐된 공간 하나.
///
/// 실외는 방이 아닙니다 — 하늘이나 맵 가장자리에 닿는 공간은 <see cref="RoomManager.OUTDOOR_ID"/>로
/// 처리되며 Room 객체를 갖지 않습니다.
///
/// 환경 수치(온도·침식)는 <b>방마다 값 하나</b>입니다. 타일별로 나누지 않습니다.
/// 방이 합쳐지거나 갈라질 때는 칸 수 가중 평균으로 이어받으므로,
/// 벽을 트면 희석되고 벽을 세우면 양쪽이 같은 값에서 출발합니다.
/// </summary>
public class Room
{
    /// <summary>방 고유 번호. 재계산할 때마다 새로 부여되므로 <b>세이브에 저장하면 안 됩니다.</b></summary>
    public int Id { get; private set; }

    /// <summary>이 방에 속한 칸 목록</summary>
    public readonly List<Vector2Int> Cells = new List<Vector2Int>();

    /// <summary>방의 부피 (칸 수). 가중 평균과 열용량 계산에 쓰입니다.</summary>
    public int CellCount => Cells.Count;

    /// <summary>
    /// 세이브 복원 시 방을 다시 찾기 위한 대표 좌표.
    /// 방에서 가장 왼쪽 아래 칸이라 같은 지형이면 같은 칸이 뽑힙니다.
    /// </summary>
    public Vector2Int Representative { get; private set; }

    /// <summary>
    /// 방과 맞닿은 고체 칸 목록 — <b>접촉면 단위</b>입니다.
    /// 같은 벽 칸이 여러 번 들어올 수 있고, 그것이 맞습니다(맞닿은 면이 넓을수록 열이 많이 샙니다).
    /// </summary>
    public readonly List<Vector2Int> BoundaryFaces = new List<Vector2Int>();

    /// <summary>
    /// 방 테두리에 있는 흙(흙·잔디흙) 칸 수 — 접촉면이 아니라 <b>칸 단위</b>(같은 칸은 한 번만).
    /// 침식 동굴 환경 판정(<c>RoomManager.IsErodedHabitat</c>)에 쓰이며 방이 재계산될 때 갱신됩니다.
    /// </summary>
    public int DirtBorderCount;

    /// <summary>
    /// 벽을 통해 침식이 스며드는 정도 — 접촉면 투과율 합 ÷ 칸 수. 방이 재계산될 때 갱신됩니다.
    /// 0이면 완전 차단. 넓은 방일수록, 벽 재질이 좋을수록 작습니다.
    /// </summary>
    public float ErosionLeak;

    /// <summary>
    /// 경계를 통해 열이 새는 정도. 접촉면들의 전도율 합이며 방이 재계산될 때 갱신됩니다.
    /// 0이면 완전 밀폐 — 목표 온도가 없는 열원만 있으면 온도가 끝없이 오릅니다.
    /// (목표 온도를 가진 열원이 하나라도 있으면 그 목표에서 멈춥니다.)
    /// </summary>
    public float LeakConductance;

    /// <summary>
    /// 경계 타일이 스스로 내는 열 (초당) — <b>목표 온도별로 묶은 것</b>. 방이 재계산될 때 갱신됩니다.
    /// 뜨거운 광맥에 맞닿을수록 커집니다.
    ///
    /// 목표 온도에 따른 출력 감쇠는 방의 현재 온도에 의존하므로 미리 하나로 합칠 수 없습니다.
    /// 실제로는 방 하나에 1~3개 항목뿐입니다.
    /// </summary>
    public readonly List<EnvironmentHeatBucket> EnvironmentHeat = new List<EnvironmentHeatBucket>();

    /// <summary>방 온도 (Phase 2)</summary>
    public float Temperature;

    /// <summary>
    /// 마지막 틱에 쓴 이 방의 주변 온도 — <b>깊이가 반영된 값</b>입니다.
    /// 열원이 하나도 없을 때 이 방이 수렴할 온도이며, 오버레이·디버그 표시에 씁니다.
    /// </summary>
    public float AmbientTemperature;

    /// <summary>
    /// 냉난방기를 <b>제외</b>했을 때 이 방이 수렴할 온도. 매 온도 틱에 갱신됩니다.
    /// 냉난방기의 부하(= 목표와의 차이)를 재는 기준이며, 그 차이가 전력 소모를 정합니다.
    /// </summary>
    public float NaturalEquilibrium;

    /// <summary>온도가 한 번이라도 정해졌는지. false면 TemperatureManager가 주변 온도로 채웁니다.</summary>
    public bool TemperatureInitialized;

    /// <summary>
    /// 공기에 섞인 침식 — 좌우 그라디언트에서 온 것 + 발원지·직원. 섞이고 환기되고 스며드는 것은 이 값뿐입니다.
    /// 깊이에서 오는 고정 침식은 칸마다 따로 더해집니다 (<see cref="TerrainErosionManager.GetRoomErosionAt(int,int)"/>).
    /// </summary>
    public float AirErosion;

    /// <summary>이 방 칸들의 고정 침식(지층 침식) 평균 — 포집기가 낮추기 전 값. 방이 재계산될 때 갱신됩니다.</summary>
    public float StrataErosion;

    /// <summary>고정 침식이 있는 칸 수</summary>
    public int StrataCells;

    /// <summary>침식 포집기가 칸마다 낮추는 고정 침식</summary>
    public float CollectedErosion;

    /// <summary>포집기가 낮춘 뒤의 고정 침식 평균</summary>
    public float FixedErosion;

    /// <summary>방을 값 하나로 볼 때의 침식 = 공기 침식 + 고정 침식 평균. 칸 하나의 값은 TerrainErosionManager에 물을 것.</summary>
    public float Erosion => AirErosion + FixedErosion;

    /// <summary>
    /// 경계 타일이 스스로 뿜는 침식 (초당). 방이 재계산될 때 갱신됩니다.
    /// 발열(<see cref="EnvironmentHeat"/>)과 같은 방식이며, 오염된 지형에 넓게 맞닿을수록 커집니다.
    /// </summary>
    public float TerrainErosionRate;

    /// <summary>지형 침식이 올릴 수 있는 한계치. 0 이하면 한계 없음(시한폭탄).</summary>
    public float TerrainErosionSaturation;

    /// <summary>문으로 이어진 이웃 방 번호. 실외와 이어져 있으면 <see cref="RoomManager.OUTDOOR_ID"/>가 들어갑니다.</summary>
    public readonly HashSet<int> DoorLinks = new HashSet<int>();

    /// <summary>
    /// 이 방 칸들의 평균 Y. 깊이 = 지표 기준 Y - 이 값이며, 주변 온도가 여기서 나옵니다.
    /// 칸이 없으면 0이 아니라 지표 높이를 쓰도록 호출부에서 걸러야 하므로 CellCount를 먼저 봅니다.
    /// </summary>
    public float AverageY => Cells.Count > 0 ? (float)cellYSum / Cells.Count : 0f;

    /// <summary>
    /// 이 방 칸들의 평균 X. 기지에서의 좌우 거리를 재는 데 쓰며,
    /// 실외 침식의 좌우 그라디언트가 이 값을 기준으로 계산됩니다.
    /// </summary>
    public float AverageX => Cells.Count > 0 ? (float)cellXSum / Cells.Count : 0f;

    /// <summary>AddCell에서 누적하는 좌표 합. 450×300 맵이면 최대 약 6000만이라 int로 충분합니다.</summary>
    private int cellYSum;
    private int cellXSum;

    public Room(int id)
    {
        Id = id;
    }

    /// <summary>칸을 추가하고 대표 좌표·평균 Y 누적값을 갱신합니다.</summary>
    public void AddCell(Vector2Int cell)
    {
        if (Cells.Count == 0) Representative = cell;
        else if (cell.y < Representative.y || (cell.y == Representative.y && cell.x < Representative.x))
            Representative = cell;

        Cells.Add(cell);
        cellYSum += cell.y;
        cellXSum += cell.x;
    }

    public override string ToString()
        => $"Room#{Id} ({CellCount}칸, 대표={Representative}, 온도={Temperature:F1}, 침식={Erosion:F1})";
}

/// <summary>
/// 방 경계 타일이 내는 열을 <b>목표 온도별로</b> 묶은 항목.
/// 같은 목표 온도를 가진 접촉면들의 출력을 하나로 합쳐 둡니다.
/// </summary>
public struct EnvironmentHeatBucket
{
    /// <summary>초당 열 출력의 합</summary>
    public float output;

    /// <summary>이 열이 방을 데울 수 있는 한계 온도(℃)</summary>
    public float target;

    /// <summary>목표 온도를 쓰는지. false면 상한 없이 계속 데웁니다.</summary>
    public bool limited;
}
