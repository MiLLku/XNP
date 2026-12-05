using UnityEngine;

/// <summary>
/// 변이체의 방 침식 발원지 — 직원과 같은 규칙 (사용자 결정: 변이체 오라는 없애고 직원처럼 발원지로).
///   · 세기 = 변이 순간 원래 직원의 침식 수치 (저장됨). 방 침식은 이 값을 넘지 않는다(포화).
///   · 초당 유입량은 직원보다 빠르다(ErosionRecoveryConfig.mutantEmitPerSecond). 기준값은 직원과 같다(employeeEmitThreshold).
///   · 방 안에서만 오른다. 실외에서는 아무 일도 없다 (TerrainErosionManager 규칙).
///   · 제압되면 멈춘다. 죽어서 사라지면 등록이 풀린다.
/// </summary>
[RequireComponent(typeof(Xenops))]
public class MutantErosionEmitter : MonoBehaviour, ITerrainErosionSource
{
    private Xenops _xenops;
    private float _erosionLevel;

    /// <summary>원래 직원에게서 넘겨받은 침식 수치</summary>
    public float ErosionLevel => _erosionLevel;

    public void Init(float erosionLevel) => _erosionLevel = Mathf.Max(0f, erosionLevel);

    private void Awake() => _xenops = GetComponent<Xenops>();

    private void OnEnable() => TerrainErosionManager.instance?.RegisterSource(this);

    private void OnDisable() => TerrainErosionManager.instance?.UnregisterSource(this);

    private static ErosionRecoveryConfig Config
        => ErosionManager.instance != null ? ErosionManager.instance.RecoveryConfig : null;

    #region ITerrainErosionSource

    public Vector2Int TilePosition => new Vector2Int(
        Mathf.FloorToInt(transform.position.x),
        Mathf.FloorToInt(transform.position.y));

    public float ErosionPerSecond => Config != null ? Config.mutantEmitPerSecond : 0f;

    public float SaturationLevel => Mathf.Max(0.01f, _erosionLevel);

    public bool IsActive
        => isActiveAndEnabled
        && _xenops != null && _xenops.State != XenopsState.Subdued
        && Config != null
        && _erosionLevel > 0f
        && _erosionLevel >= Config.employeeEmitThreshold;

    public string SourceDisplayName => $"{(_xenops != null ? _xenops.DisplayName : "변이체")} (침식됨)";

    #endregion
}
