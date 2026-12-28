using System.Collections.Generic;
using UnityEngine;
using System.Linq;

/// <summary>
/// 건물 기본 클래스.
/// 건설 완료 후 생성되는 실제 건물 오브젝트로, 체력/기능 관리/타일 점유를 담당합니다.
///
/// 기능 스크립트 연동:
///   - IBuildingFunction 인터페이스를 구현한 컴포넌트를 자동 감지
///   - Inspector에서 수동 지정한 스크립트와 병합하여 관리
///   - 기반 파괴 시 모든 기능 스크립트를 비활성화
///
/// 상태 흐름:
///   Initialize → Functional (정상)
///                  ↓ OnFoundationDestroyed() — 받침(발밑 땅)이 사라짐 / TickFlood() — 물에 잠김 (FoundationSupport가 감시)
///               Disabled (비활성) → RestoreFoundation() → Functional
///                  ↓ TakeDamage() (체력 0)
///               DestroyBuilding() → 오브젝트 제거
/// </summary>
[RequireComponent(typeof(SpriteRenderer), typeof(Collider2D))]
public class Building : MonoBehaviour, IHeatSource
{
    #region 상수

    /// <summary>비활성 상태의 스프라이트 투명도</summary>
    private const float DISABLED_ALPHA = 0.5f;

    /// <summary>활성 상태의 스프라이트 투명도</summary>
    private const float ACTIVE_ALPHA = 1.0f;

    /// <summary>파괴 시 자원 반환 비율 (50%)</summary>
    private const int RESOURCE_RETURN_DIVISOR = 2;

    #endregion

    #region 필드 및 설정

    [Header("건물 데이터")]
    [Tooltip("이 건물의 원본 데이터 (프리팹 인스펙터에서 수동 연결)")]
    public BuildingData buildingData;

    [Header("기능 스크립트 (선택사항)")]
    [Tooltip("수동으로 지정할 기능 스크립트 (자동 감지와 병행 사용)")]
    [SerializeField] private List<MonoBehaviour> manualFunctionalScripts;

    [Header("디버그")]
    [SerializeField] private bool showDebugInfo = false;

    /// <summary>스프라이트 렌더러</summary>
    private SpriteRenderer _spriteRenderer;
    private Sprite _idleSprite;
    private PowerBattery _battery;

    /// <summary>콜라이더 (클릭 상호작용용)</summary>
    private Collider2D _collider;

    /// <summary>현재 체력</summary>
    private int _currentHealth;

    /// <summary>건물 기능 활성화 여부</summary>
    private bool _isFunctional = true;

    /// <summary>타일 점유 해제 완료 여부 (이중 해제 방지)</summary>
    private bool _tilesReleased = false;

    /// <summary>자동으로 감지된 IBuildingFunction 컴포넌트 목록</summary>
    private List<IBuildingFunction> _buildingFunctions;

    /// <summary>모든 기능 스크립트 목록 (자동 감지 + 수동 지정)</summary>
    private List<MonoBehaviour> _allFunctionalScripts;

    /// <summary>런타임 고유 ID (세이브/로드 및 크로스레퍼런스용)</summary>
    private int _instanceId = -1;

    /// <summary>초기화 완료 여부 (Awake + SpawnBuilding 이중 초기화 방지)</summary>
    private bool _isInitialized = false;

    /// <summary>플레이어가 정한 이름 (비어 있으면 기본 이름)</summary>
    private string _customName = "";

    /// <summary>위치별 건물 정적 레지스트리 (이동속도·수직이동 조회용). FloorTile 레지스트리 패턴을 일반 건물로 일반화.</summary>
    private static readonly Dictionary<Vector2Int, Building> buildingRegistry = new Dictionary<Vector2Int, Building>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ClearBuildingRegistry() => buildingRegistry.Clear();

    #endregion

    #region 프로퍼티

    /// <summary>건물 기능 활성화 여부</summary>
    public bool IsFunctional => _isFunctional;

    /// <summary>
    /// 부서짐 — 체력 0이 됐지만 사라지지 않고 '사용 불가'로 남은 상태 (지금은 창고만, 사용자 결정).
    /// 기능은 꺼지고, 직원이 건설 일로 수리하면(<see cref="BuildingRepairOrder"/>) 체력 가득·사용 가능으로 돌아온다.
    /// </summary>
    public bool IsBroken => _broken;

    /// <summary>철거·파괴되어 곧 사라질 건물인지</summary>
    public bool IsReleased => _tilesReleased;
    private bool _broken;
    private WorkOrder _repairOrder;

    public bool NeedsRepair => !_tilesReleased && buildingData != null && buildingData.maxHealth > 0
        && (_broken || (_currentHealth > 0 && _currentHealth < buildingData.maxHealth));
    public float RepairWorkRequired => buildingData != null ? buildingData.ConstructionWorkAmount : 0.01f;
    public float RepairWorkDone { get; private set; }

    /// <summary>현재 체력</summary>
    public int CurrentHealth => _currentHealth;

    /// <summary>받침을 잃어도 체력이 남은 파괴 가능한 건물은 피해를 받는다.</summary>
    public bool CanTakeDamage => !_tilesReleased && _currentHealth > 0 &&
        buildingData != null && buildingData.maxHealth > 0;

    /// <summary>체력 비율 (0~1)</summary>
    public float HealthPercentage => (buildingData != null && buildingData.maxHealth > 0)
        ? (float)_currentHealth / buildingData.maxHealth
        : 0f;

    /// <summary>런타임 고유 ID</summary>
    public int InstanceId => _instanceId;

    /// <summary>플레이어가 이름을 따로 정했는지</summary>
    public bool HasCustomName => !string.IsNullOrEmpty(_customName);

    /// <summary>표시 이름. 따로 정하지 않았으면 건물 종류 이름입니다. 빈 문자열을 넣으면 기본 이름으로 돌아갑니다.</summary>
    public string DisplayName
    {
        get => HasCustomName ? _customName : buildingData != null ? buildingData.buildingName : name;
        set => _customName = value != null ? value.Trim() : "";
    }

    /// <summary>이름을 바꿀 수 있는 건물인지 — 바닥 타일·사다리(FloorTile), 전선, 문은 제외합니다.</summary>
    public bool CanRename => GetComponent<FloorTile>() == null && GetComponent<PowerWire>() == null
                          && GetComponentInChildren<Door>() == null;

    #endregion

    #region 초기화

    void Awake()
    {
        _spriteRenderer = GetComponent<SpriteRenderer>();
        _idleSprite = _spriteRenderer.sprite;
        _collider = GetComponent<Collider2D>();

        // IBuildingFunction을 구현한 모든 컴포넌트 자동 감지
        _buildingFunctions = GetComponents<IBuildingFunction>().ToList();

        // 모든 기능 스크립트 통합 (자동 감지 + 수동 지정)
        _allFunctionalScripts = new List<MonoBehaviour>();

        foreach (var func in _buildingFunctions)
        {
            if (func is MonoBehaviour script)
            {
                _allFunctionalScripts.Add(script);
            }
        }

        // 수동으로 지정한 스크립트 추가 (중복 제거)
        if (manualFunctionalScripts != null)
        {
            foreach (var script in manualFunctionalScripts)
            {
                if (script != null && !_allFunctionalScripts.Contains(script))
                {
                    _allFunctionalScripts.Add(script);
                }
            }
        }

        if (buildingData != null)
        {
            Initialize(buildingData);
        }
        else
        {
            // 프리팹에 buildingData가 미연결된 경우 SpawnBuilding()에서 Initialize()를 직접 호출합니다.
            // (정상 흐름 — 에러가 아닙니다)
        }

        if (showDebugInfo)
        {
            Debug.Log($"[Building] {name}: 자동 감지된 기능 {_buildingFunctions.Count}개, " +
                     $"수동 지정된 기능 {manualFunctionalScripts?.Count ?? 0}개");
        }
    }

    /// <summary>
    /// 건물을 초기화합니다.
    /// BuildingData를 설정하고 체력을 최대로 채운 뒤 타일을 점유합니다.
    ///
    /// 호출 경로:
    ///   A) 프리팹에 buildingData가 연결된 경우 → Awake()에서 자동 호출
    ///   B) 프리팹에 buildingData가 없는 경우  → SpawnBuilding()에서 직접 호출
    ///   두 경로 모두 안전하게 처리됩니다 (_isInitialized 가드).
    /// </summary>
    /// <param name="data">건물 데이터</param>
    public void Initialize(BuildingData data)
    {
        if (_isInitialized) return; // 이중 초기화 방지 (Awake + SpawnBuilding 중복 호출 시)
        _isInitialized = true;

        buildingData = data;
        _currentHealth = data.maxHealth;
        _isFunctional = true;
        this.name = $"{data.buildingName} ({this.gameObject.GetEntityId()})";

        // ── 콜라이더 트리거 설정 ───────────────────────────────────────────────
        // 통행 가능 건물(바닥 타일, 사다리, 다리 등)은 트리거 콜라이더를 사용합니다.
        // 이유: Solid 콜라이더이면 직원이 이동 중(Kinematic) 타일에 닿을 때
        //       OnCollisionEnter2D가 발생 → StopMoving() 호출 → 이동 중단 버그.
        //       트리거로 설정하면 물리 충돌이 없어 이동이 끊기지 않습니다.
        //       (마우스 클릭 이벤트는 트리거 콜라이더에서도 정상 동작합니다.)
        if (_collider != null)
            _collider.isTrigger = !data.blocksMovement;

        // 클릭·철거 드래그 범위를 차지하는 칸에 맞춘다 — 프리팹마다 콜라이더가 0이거나 어긋나 있었다.
        // 통행을 막는 건물은 물리 충돌이 걸려 있어 프리팹 값을 그대로 쓴다. 가시 함정은 일부러 낮다.
        if (!data.blocksMovement && _collider is BoxCollider2D box && !TryGetComponent<SpikeTrap>(out _))
        {
            box.size = data.size;
            box.offset = (Vector2)data.size * 0.5f;
        }

        _powerConsumer = GetComponent<PowerConsumer>();
        _powerProducer = GetComponent<PowerProducer>();
        _production = GetComponent<ProductionBuilding>();
        _incinerator = GetComponent<Incinerator>();
        _climateUnit = GetComponent<ClimateControlUnit>();
        _battery = GetComponent<PowerBattery>();

        RegisterToGameMap();
        RegisterHeatSource();
    }

    /// <summary>
    /// 건물을 클릭하면 이름 바를 띄웁니다. 건물 기능 쪽 OnMouseDown이 여는 정보 창과는 별개로 불리며,
    /// 이름 바가 그 프레임에 열린 창을 찾아 그 위에 붙습니다.
    /// </summary>
    void OnMouseDown()
    {
        if (UIManager.PointerOverUI || !CanRename) return;
        if (InteractionManager.instance != null && InteractionManager.instance.GetCurrentMode() != InteractionManager.InteractMode.Normal) return;
        BuildingNameBar.Request(this);
    }

    void Start()
    {
        // 새로 생성된 건물에 instanceId 부여 (복원된 건물은 이미 설정됨)
        if (_instanceId < 0 && SaveManager.instance != null)
        {
            _instanceId = SaveManager.instance.GenerateInstanceId();
        }
        // 지형 렌더러가 대신 그리는 바닥은 주기적으로 검사하지 않는다.
        if (buildingData != null && buildingData.erodedSprite != null && !TryGetComponent<FloorTile>(out _))
        {
            RefreshArtwork();
            InvokeRepeating(nameof(RefreshArtwork), 0.1f + (_instanceId & 15) * 0.025f, 0.5f);
        }
        if (_instanceId >= 0 && RuntimeIDRegistry.instance != null)
        {
            RuntimeIDRegistry.instance.Register(_instanceId, this);
        }
    }

    internal void RefreshArtwork()
    {
        if (buildingData == null || buildingData.erodedSprite == null ||
            _spriteRenderer == null || !_spriteRenderer.enabled || _tilesReleased) return;
        bool eroded = TerrainErosionManager.IsErodedAt(HeatTilePosition + HeatFootprint / 2);
        bool active = buildingData.activeSprite != null && IsArtworkActive();
        Sprite next = eroded
            ? (active && buildingData.erodedActiveSprite != null ? buildingData.erodedActiveSprite : buildingData.erodedSprite)
            : (active ? buildingData.activeSprite : _idleSprite);
        if (_spriteRenderer.sprite != next) _spriteRenderer.sprite = next;
    }

    private bool IsArtworkActive()
    {
        if (buildingData is DoorData && TryGetComponent(out Door door)) return door.ShowsOpenSprite;
        if (!_isFunctional || (_powerConsumer != null && !_powerConsumer.IsPowered)) return false;
        if (_powerProducer != null) return _powerProducer.CurrentOutput > 0;
        if (_battery != null) return _battery.CurrentCharge > 0f;
        if (_climateUnit != null) return _climateUnit.HasFuel && _climateUnit.Load > 0f;
        foreach (var function in _buildingFunctions)
            if (function.IsOperating) return true;
        // 작업등처럼 별도 기능이나 전원 없이 효과를 주는 장식물.
        return _buildingFunctions.Count == 0;
    }

    #endregion

    #region 저장/복원

    /// <summary>
    /// 현재 상태를 저장 데이터로 변환합니다.
    /// IBuildingExtraSerializable 컴포넌트가 있으면 그 상태를 extraData(JSON)에 저장합니다.
    /// </summary>
    public BuildingSaveData CreateSaveData()
    {
        string extra = "";
        var extras = GetComponents<IBuildingExtraSerializable>();
        if (extras != null && extras.Length > 0 && extras[0] != null)
        {
            extra = extras[0].SerializeExtra() ?? "";
            // 여러 개면 첫 번째만 저장된다 — 첫 번째가 나머지를 품어 저장해야 한다 (ErosionVent가 연료 잔량을 품는 방식 참고)
        }

        return new BuildingSaveData
        {
            instanceId = _instanceId,
            dataId = buildingData.buildingID,
            gridX = Mathf.FloorToInt(transform.position.x),
            gridY = Mathf.FloorToInt(transform.position.y),
            currentHealth = _currentHealth,
            maxHealth = buildingData.maxHealth,
            isFunctional = _isFunctional,
            flooded = _flooded,
            broken = _broken,
            repairWork = RepairWorkDone,
            customName = _customName,
            extraData = extra
        };
    }

    /// <summary>맵 개체로 복원되는 건물(시작 방 문 등)의 깎인 체력만 되돌린다</summary>
    public void RestoreHealth(int health, int savedMax, float repairWork)
    {
        if (buildingData != null) _currentHealth = Mathf.Max(1, ScaleSavedHealth(health, savedMax));
        RestoreRepairWork(repairWork);
    }

    /// <summary>저장 뒤 최대 체력이 바뀐 건물은 같은 비율로 옮긴다 — 멀쩡하던 벽이 통째로 '수리 필요'가 되지 않게</summary>
    private int ScaleSavedHealth(int health, int savedMax)
    {
        int max = buildingData != null ? buildingData.maxHealth : 0;
        if (savedMax <= 0) savedMax = LegacyMaxHealth(buildingData != null ? buildingData.buildingID : 0, max);
        if (max <= 0 || savedMax <= 0 || savedMax == max || health <= 0) return health;
        return Mathf.Clamp(Mathf.CeilToInt((float)health / savedMax * max), 1, max);
    }

    /// <summary>최대 체력을 저장하지 않던 세이브 — 벽 단계를 나누기 전의 값</summary>
    private static int LegacyMaxHealth(int buildingId, int current) => buildingId switch
    {
        2006 or 3002 => 80,
        3001 or 3010 => 100,
        3003 => 150,
        3004 => 200,
        3009 => 120,
        3011 => 140,
        _ => current
    };

    /// <summary>
    /// 저장된 데이터로 상태를 복원합니다.
    /// Instantiate + Awake(Initialize) 이후에 호출됩니다.
    /// extraData가 비어있지 않으면 IBuildingExtraSerializable로 복원합니다.
    /// </summary>
    public void RestoreState(BuildingSaveData saveData)
    {
        _instanceId = saveData.instanceId;
        _currentHealth = ScaleSavedHealth(saveData.currentHealth, saveData.maxHealth);
        _customName = saveData.customName ?? "";

        if (saveData.broken)
        {
            Break(silent: true);
        }
        else
        {
            // 부서짐이 아닌 '사용 불가'는 받침을 잃었거나 물에 잠긴 경우다 — 받침 잃음으로 복원하고,
            // 불러오기가 끝나면 FoundationSupport가 지금 지형으로 다시 계산해 받침이 있으면 되살린다
            if (!saveData.isFunctional) OnFoundationDestroyed(silent: true);
        }
        if (saveData.flooded) { _flooded = true; Disable(); } // 물이 빠졌으면 TickFlood가 되살린다

        RestoreRepairWork(saveData.repairWork);

        if (_instanceId >= 0 && RuntimeIDRegistry.instance != null)
        {
            RuntimeIDRegistry.instance.Register(_instanceId, this);
        }

        // 추가 상태 복원 (CraftingTable 등)
        if (!string.IsNullOrEmpty(saveData.extraData))
        {
            var extras = GetComponents<IBuildingExtraSerializable>();
            if (extras != null && extras.Length > 0 && extras[0] != null)
            {
                try
                {
                    extras[0].DeserializeExtra(saveData.extraData);
                }
                catch (System.Exception e)
                {
                    Debug.LogError($"[Building] {name}: extraData 복원 실패 — {e.Message}");
                }
            }
        }
    }

    #endregion

    #region 기반 파괴/복구

    /// <summary>받침(발밑 땅)이 사라져 사용 불가인 상태 — 땅이 돌아오면 <see cref="RestoreFoundation"/>로 되살아난다</summary>
    public bool IsFoundationLost => _foundationLost;
    private bool _foundationLost;

    /// <summary>받침 검사 대상인지 — 짓는 조건(ConstructionManager.CanPlaceAt)과 같이 requiresFloorSupport 건물만</summary>
    public bool NeedsFloorSupport => buildingData != null && buildingData.requiresFloorSupport && !buildingData.allowOverlap && !_tilesReleased;

    /// <summary>발판 칸(맨 아래 줄) 바로 아래가 모두 단단한 땅인지 — ConstructionManager.CanPlaceAt과 같은 규칙</summary>
    public bool HasFloorSupport(GameMap map) => HasFloorSupport(map, buildingData, transform.position);

    /// <summary>같은 규칙을 아직 짓는 중인 현장에도 쓴다</summary>
    internal static bool HasFloorSupport(GameMap map, BuildingData data, Vector3 origin)
    {
        if (map == null || data == null) return true;
        int bx = Mathf.FloorToInt(origin.x), gy = Mathf.FloorToInt(origin.y) - 1;
        if (gy < 0) return false;
        for (int x = 0; x < data.size.x; x++)
            if (!map.IsSolidGround(bx + x, gy)) return false;
        return true;
    }

    /// <summary>
    /// 받침(발밑 땅)이 사라졌을 때 — 부수지 않고 '사용 불가'로 둔다 (사용자 결정 2026-11-24).
    /// 기능은 끄고 반투명으로 보이되, 클릭·해체·공격이 가능하도록 콜라이더를 남긴다.
    /// </summary>
    public void OnFoundationDestroyed(bool silent = false)
    {
        if (_foundationLost) return;
        _foundationLost = true;
        Disable();

        if (silent || buildingData == null) return;
        Debug.Log($"[Building] {buildingData.buildingName}의 받침이 사라져 사용 불가 상태가 됩니다.");
        NotificationManager.instance?.PushLetter(new Letter
        {
            title = $"{DisplayName} 받침이 사라져 사용 불가",
            body = "발밑 땅이 사라져 이 건물을 쓸 수 없습니다. 아래를 다시 메우면 되살아납니다.",
            type = LetterType.Neutral
        });
    }

    /// <summary>받침이 돌아왔을 때 — 부서진 상태가 아니면 다시 쓸 수 있게 한다</summary>
    public void RestoreFoundation()
    {
        if (!_foundationLost) return;
        _foundationLost = false;
        if (buildingData != null) Debug.Log($"[Building] {buildingData.buildingName}의 받침이 돌아와 다시 사용 가능합니다.");
        RepairFoundation();
    }

    private const int FLOOD_CONFIRM_TICKS = 3; // 물 높이가 출렁여도 켜졌다 꺼지지 않게 — 이만큼 이어져야 바꾼다
    private bool _flooded;
    private int _floodTicks;

    /// <summary>물에 잠겨 사용 불가인 상태 — 받침 잃음·부서짐과 따로 세므로 겹치면 모두 풀려야 되살아난다</summary>
    public bool IsFlooded => _flooded;

    /// <summary>
    /// 1초마다 FoundationSupport가 부른다. 맨 아래 줄의 한 칸이라도 직원 머리까지 잠기면 사용 불가, 빠지면 복구.
    /// 기반시설(문·함정 등)과 받침이 필요 없는 양수기는 제외. 새로 잠겼으면 true.
    /// </summary>
    internal bool TickFlood(FluidManager fluid)
    {
        if (!NeedsFloorSupport || buildingData.category == BuildingCategory.Infrastructure) return false;
        int bx = Mathf.FloorToInt(transform.position.x), by = Mathf.FloorToInt(transform.position.y);
        bool under = false;
        for (int x = 0; x < buildingData.size.x && !under; x++) under = fluid.IsSubmerged(bx + x, by);

        if (under == _flooded) { _floodTicks = 0; return false; }
        if (++_floodTicks < FLOOD_CONFIRM_TICKS) return false;
        _floodTicks = 0;
        _flooded = under;
        if (under) Disable();
        else RepairFoundation();
        return under;
    }

    /// <summary>사용 불가로 만든다 (부서짐·받침 잃음·물에 잠김 공용) — 클릭·해체·공격이 되도록 콜라이더는 남긴다</summary>
    private void Disable()
    {
        SetVisualState(false);
        if (_isFunctional)
        {
            _isFunctional = false;
            DisableAllFunctions();
        }
        if (_collider != null) _collider.enabled = true;
        // 창고 스크립트는 켜 둔다 — 꺼내기·보관함 창·수리 작업물 걸기를 그 스크립트가 한다 (넣기는 IsOperational이 막는다)
        if (TryGetComponent(out Stockpile stockpile)) stockpile.enabled = true;
    }

    /// <summary>
    /// 기능을 다시 켭니다 (부서짐 수리·받침 복구·물 빠짐 공용).
    /// 받침이 없거나 물에 잠겼거나 아직 부서져 있으면 켜지 않습니다.
    /// </summary>
    public void RepairFoundation()
    {
        if (_isFunctional || _broken || _foundationLost || _flooded) return;

        _isFunctional = true;
        Debug.Log($"[Building] {buildingData.buildingName}이(가) 다시 사용 가능합니다.");

        SetVisualState(true);
        _collider.enabled = true;
        EnableAllFunctions();
    }

    #endregion

    #region 피해/파괴

    /// <summary>
    /// 건물에 피해를 입힙니다.
    /// 체력이 0 이하가 되면 건물이 파괴됩니다.
    /// </summary>
    /// <param name="amount">피해량</param>
    public void TakeDamage(int amount)
    {
        if (amount <= 0 || !CanTakeDamage) return;

        // 디버그: 무적
        if (DebugManager.IsBlocked(DebugFlag.Damage)) return;

        _currentHealth -= amount;
        Debug.Log($"[Building] {buildingData.buildingName}이(가) {amount}의 피해를 받았습니다. (남은 체력: {_currentHealth}/{buildingData.maxHealth})");

        if (_currentHealth <= 0)
        {
            // 창고는 사라지지 않고 부서진 채 남는다 — 재고가 바닥에 쏟아지지 않게 (사용자 결정)
            if (GetComponent<Stockpile>() != null) Break();
            else DestroyBuilding();
        }
        else EnsureRepairOrder();
    }

    /// <summary>비를 맞아 낡는다 — floorRatio 아래로는 깎지 않아 비로 부서지지는 않는다</summary>
    internal void WearFromRain(float ratio, float floorRatio)
    {
        if (!_isFunctional || buildingData == null || buildingData.maxHealth <= 0 || DebugManager.IsBlocked(DebugFlag.Damage)) return;
        int floor = Mathf.CeilToInt(buildingData.maxHealth * floorRatio);
        int worn = Mathf.Max(floor, _currentHealth - Mathf.Max(1, Mathf.RoundToInt(buildingData.maxHealth * ratio)));
        if (worn >= _currentHealth) return;
        _currentHealth = worn;
        EnsureRepairOrder();
    }

    /// <summary>부서짐 — 사용 불가로 남긴다 (클릭은 되도록 콜라이더는 남긴다)</summary>
    public void Break(bool silent = false)
    {
        _currentHealth = 0;
        _broken = true;
        Disable();

        if (!silent)
        {
            EnsureRepairOrder();
            string bName = buildingData != null ? buildingData.buildingName : name;
            NotificationManager.instance?.PushLetter(new Letter
            {
                title = $"{bName} 부서짐",
                body = $"{Josa.I(DisplayName)} 부서져 사용할 수 없습니다. 안의 물건은 꺼낼 수 있지만 넣을 수는 없습니다.\n" +
                       "직원이 자재 없이 건설 일로 수리하면 다시 쓸 수 있습니다.",
                type = LetterType.Threat
            });
        }
    }

    internal void EnsureRepairOrder()
    {
        var work = WorkSystemManager.instance;
        if (!NeedsRepair || work == null || work.HasWorkOrder(_repairOrder)) return;

        _repairOrder = work.CreateWorkOrder($"수리: {DisplayName}", WorkType.Building, 0, 2);
        _repairOrder.AddTarget(new BuildingRepairOrder(this));
    }

    internal void ChangeRepairWork(float amount)
    {
        if (NeedsRepair) RepairWorkDone = Mathf.Clamp(RepairWorkDone + amount, 0f, RepairWorkRequired);
    }

    private void RestoreRepairWork(float work)
    {
        RepairWorkDone = NeedsRepair ? Mathf.Clamp(work, 0f, RepairWorkRequired) : 0f;
    }

    /// <summary>체력을 회복하고 부서진 건물의 기능을 다시 켭니다.</summary>
    public void Repair()
    {
        if (!NeedsRepair) return;
        bool wasBroken = _broken;
        _broken = false;
        _currentHealth = buildingData.maxHealth;
        RepairWorkDone = 0f;
        _repairOrder = null;
        if (wasBroken) RepairFoundation();
    }

    /// <summary>
    /// 건물을 파괴합니다.
    /// 타일 점유 해제, 일부 자원 반환 후 오브젝트를 제거합니다.
    /// </summary>
    private void DestroyBuilding()
    {
        string bName = buildingData != null ? buildingData.buildingName : name;
        Debug.Log($"[Building] {bName}이(가) 파괴되었습니다!");

        ReleaseOccupiedTiles();

        // TODO [이펙트]: 파괴 이펙트 추가
        // Instantiate(destructionEffect, transform.position, Quaternion.identity);

        ReturnPartialResources();
        GetComponent<Stockpile>()?.SpillIfLastStockpile();

        Destroy(gameObject);
    }

    /// <summary>
    /// 부서진 건물의 건설 비용을 전부 돌려줍니다 — 손해는 다시 짓는 시간뿐 (사용자 결정).
    /// </summary>
private void ReturnPartialResources()
    {
        // 인벤토리 직접 추가 대신 바닥 드롭으로 전환됨.
        // 직원이 운반(Hauling)해야 인벤토리에 들어옵니다.
        BuildingDropHelper.SpawnDestructionDrops(buildingData, transform.position, fullRefund: true);
    }

    #endregion

    #region 시각 효과

    /// <summary>
    /// 건물의 시각적 활성/비활성 상태를 설정합니다.
    /// </summary>
    /// <param name="isActive">활성 여부 (true: 불투명, false: 반투명)</param>
    private void SetVisualState(bool isActive)
    {
        Color color = _spriteRenderer.color;
        color.a = isActive ? ACTIVE_ALPHA : DISABLED_ALPHA;
        _spriteRenderer.color = color;
    }

    #endregion

    #region 기능 스크립트 관리

    /// <summary>
    /// 모든 기능 스크립트를 비활성화합니다.
    /// IBuildingFunction.OnBuildingDisabled()를 호출한 뒤 스크립트를 비활성화합니다.
    /// </summary>
    private void DisableAllFunctions()
    {
        if (RoomManager.instance != null) RoomManager.instance.MarkProfilesDirty();
        foreach (var function in _buildingFunctions)
        {
            function.OnBuildingDisabled();
        }

        Debug.Log($"[Building] {_allFunctionalScripts.Count}개의 기능 스크립트를 비활성화합니다.");
        foreach (var script in _allFunctionalScripts)
        {
            if (script != null)
            {
                script.enabled = false;
            }
        }
    }

    /// <summary>
    /// 모든 기능 스크립트를 활성화합니다.
    /// 스크립트를 활성화한 뒤 IBuildingFunction.OnBuildingEnabled()를 호출합니다.
    /// </summary>
    private void EnableAllFunctions()
    {
        if (RoomManager.instance != null) RoomManager.instance.MarkProfilesDirty();
        Debug.Log($"[Building] {_allFunctionalScripts.Count}개의 기능 스크립트를 활성화합니다.");
        foreach (var script in _allFunctionalScripts)
        {
            if (script != null)
            {
                script.enabled = true;
            }
        }

        foreach (var function in _buildingFunctions)
        {
            function.OnBuildingEnabled();
        }
    }

    #endregion

    #region 타일 점유

    /// <summary>
    /// 건물 영역의 타일을 GameMap에 점유 등록합니다.
    /// </summary>
    private void RegisterToGameMap()
    {
        if (buildingData == null || MapGenerator.instance == null) return;
        // 전선 등 오버레이 설치물은 점유 그리드를 사용하지 않습니다 (PowerWire 자체 레지스트리로 위치 관리).
        if (buildingData.allowOverlap) return;

        GameMap gameMap = MapGenerator.instance.GameMapInstance;
        Vector2Int basePos = new Vector2Int(
            Mathf.FloorToInt(transform.position.x),
            Mathf.FloorToInt(transform.position.y)
        );

        for (int x = 0; x < buildingData.size.x; x++)
        {
            for (int y = 0; y < buildingData.size.y; y++)
            {
                int tx = basePos.x + x;
                int ty = basePos.y + y;
                gameMap.MarkTileOccupied(tx, ty, buildingData.blocksMovement);
                buildingRegistry[new Vector2Int(tx, ty)] = this; // 이동속도·수직이동 조회용
                // 차단 건물(blocksMovement=true)은 지형처럼 위를 밟고 지나갈 수 있도록
                // FloorSupportGrid에 등록합니다. 통과 건물(가구)은 발판이 아닙니다 —
                // 바닥·다리·사다리의 지지는 FloorTile 레지스트리가 별도로 제공합니다.
                // 건설 예정지는 여기에 포함되지 않습니다.
                if (buildingData.blocksMovement)
                    gameMap.MarkFloorSupport(tx, ty, true);
            }
        }

        // Fog of War — 건물 풋프린트 + 주변 buildingRadius 영역의 안개를 제거합니다.
        // 건물이 파괴되기 전까지는 영구적으로 비춤 (참조 카운터 +1).
        FogOfWarManager.instance?.AddBuildingSight(basePos, buildingData.size);
        Debug.Log($"[Building] '{buildingData.buildingName}' 시야 등록 (pos={basePos}, size={buildingData.size})");

        // 신축 건물이 LOS를 차단하므로 주변 직원의 시야를 즉시 재계산합니다.
        // (직원이 움직이지 않는 상태에서도 새로 가려진 타일이 즉시 안개로 덮이게 함)
        RefreshNearbyEmployeeSight(basePos);
    }

    /// <summary>
    /// 이 건물의 영향 범위 내에 있는 직원들의 시야를 재계산합니다.
    /// 새 건물이 LOS를 차단하면 직원 가만히 있어도 영향이 즉시 반영됩니다.
    /// </summary>
    private void RefreshNearbyEmployeeSight(Vector2Int basePos)
    {
        if (EmployeeManager.instance == null || FogOfWarManager.instance == null) return;

        // 직원 시야 반경(기본 5) 보다 여유롭게 잡아 경계 직원도 포함
        const int CHECK_RADIUS_SQ = 12 * 12;

        foreach (var emp in EmployeeManager.instance.AllEmployees)
        {
            if (emp == null) continue;
            Vector3Int footTile3 = emp.GetFootTile();
            int dx = footTile3.x - basePos.x;
            int dy = footTile3.y - basePos.y;
            if (dx * dx + dy * dy <= CHECK_RADIUS_SQ)
            {
                FogOfWarManager.instance.RefreshEmployeeSight(new Vector2Int(footTile3.x, footTile3.y));
            }
        }
    }

    /// <summary>점유 표시만 다시 한다 (세이브 로드 직후 — 버려진 맵 개체의 지연 파괴가 같은 칸을 지웠을 때). 시야 등록은 건드리지 않는다.</summary>
    public void ReapplyOccupancy()
    {
        if (buildingData == null || buildingData.allowOverlap || MapGenerator.instance == null) return;
        GameMap gameMap = MapGenerator.instance.GameMapInstance;
        int bx = Mathf.FloorToInt(transform.position.x), by = Mathf.FloorToInt(transform.position.y);
        for (int x = 0; x < buildingData.size.x; x++)
            for (int y = 0; y < buildingData.size.y; y++)
            {
                gameMap.MarkTileOccupied(bx + x, by + y, buildingData.blocksMovement);
                if (buildingData.blocksMovement) gameMap.MarkFloorSupport(bx + x, by + y, true);
            }
    }

    /// <summary>
    /// 건물 영역의 타일 점유를 GameMap에서 해제합니다.
    /// </summary>
    private void UnregisterFromGameMap()
    {
        if (buildingData == null || MapGenerator.instance == null) return;
        // 오버레이 설치물은 점유한 적이 없으므로 해제도 불필요합니다.
        if (buildingData.allowOverlap) return;

        GameMap gameMap = MapGenerator.instance.GameMapInstance;
        Vector2Int basePos = new Vector2Int(
            Mathf.FloorToInt(transform.position.x),
            Mathf.FloorToInt(transform.position.y)
        );

        for (int x = 0; x < buildingData.size.x; x++)
        {
            for (int y = 0; y < buildingData.size.y; y++)
            {
                var rpos = new Vector2Int(basePos.x + x, basePos.y + y);
                gameMap.UnmarkTileOccupied(rpos.x, rpos.y);
                if (buildingRegistry.TryGetValue(rpos, out var rb) && rb == this)
                    buildingRegistry.Remove(rpos);
            }
        }

        // Fog of War — 건물 시야 카운터 -1 (다른 건물/직원이 같은 타일을 비추면 그대로 유지됨)
        FogOfWarManager.instance?.RemoveBuildingSight(basePos, buildingData.size);
    }

    /// <summary>
    /// 건물이 차지하던 타일 점유를 해제합니다.
    /// </summary>
    private void ReleaseOccupiedTiles()
    {
        if (_tilesReleased) return;
        _tilesReleased = true;
        UnregisterFromGameMap();
    }

    #region IHeatSource

    /// <summary>열원 위치 — 건물 좌하단 칸</summary>
    public Vector2Int HeatTilePosition => new Vector2Int(
        Mathf.FloorToInt(transform.position.x),
        Mathf.FloorToInt(transform.position.y));

    /// <summary>건물이 차지하는 칸 수</summary>
    public Vector2Int HeatFootprint => buildingData != null ? buildingData.size : Vector2Int.one;

    /// <summary>초당 열 출력 (BuildingData 설정값)</summary>
    public float HeatOutput => buildingData != null ? buildingData.heatOutput : 0f;

    /// <summary>
    /// 지금 열을 내고 있는지.
    /// 고장났거나 <b>전력이 끊기면</b> 멈춥니다 — 냉난방기는 정전되는 순간 방이 식기(또는 데워지기) 시작합니다.
    /// </summary>
    public bool IsHeatActive
    {
        get
        {
            if (!_isFunctional || buildingData == null || buildingData.heatOutput == 0f) return false;

            // 전력을 쓰는 건물이면 공급이 끊긴 동안 가동하지 않는다
            if (_powerConsumer != null && !_powerConsumer.IsPowered) return false;

            // 나무 연료식 공조기(간이 냉각기)는 연료가 떨어지면 멈춘다
            if (_climateUnit != null && !_climateUnit.HasFuel) return false;

            // 제련소·대장간 같은 생산 건물은 제작 중일 때만, 발전기는 연료를 태울 때만 열을 낸다
            if (_production != null && !_production.IsOperating) return false;
            if (_incinerator != null && !_incinerator.IsOperating) return false;
            if (_powerProducer != null && _powerProducer.CurrentOutput <= 0) return false;

            return true;
        }
    }

    /// <summary>
    /// 목표 온도를 쓰는지.
    /// 냉난방기(<see cref="ClimateControlUnit"/>)가 붙어 있으면 플레이어 지정값을 쓰므로 항상 true입니다.
    /// </summary>
    public bool HasHeatTarget => _climateUnit != null
        || (buildingData != null && buildingData.useHeatTarget);

    /// <summary>
    /// 이 건물이 방을 데우거나 식힐 수 있는 한계 온도(℃).
    /// 냉난방기가 붙어 있으면 플레이어가 지정한 값이 우선합니다.
    /// </summary>
    public float HeatTargetTemperature => _climateUnit != null
        ? _climateUnit.TargetTemperature
        : (buildingData != null ? buildingData.heatTargetTemperature : 22f);

    /// <summary>플레이어가 목표를 지정하는 능동 공조기인지</summary>
    public bool IsClimateControl => _climateUnit != null;

    /// <summary>전력 소비 컴포넌트 캐시 (없으면 null — 전력이 필요 없는 건물)</summary>
    private PowerConsumer _powerConsumer;
    private PowerProducer _powerProducer;
    private ProductionBuilding _production;
    private Incinerator _incinerator;

    /// <summary>냉난방기 컴포넌트 캐시 (없으면 null — 목표 온도를 BuildingData에서 읽는다)</summary>
    private ClimateControlUnit _climateUnit;

    /// <summary>
    /// 열 출력이 있는 건물이면 온도 시스템에 등록합니다.
    /// 프리팹마다 컴포넌트를 붙일 필요 없이 BuildingData에 값만 넣으면 동작합니다.
    /// </summary>
    private void RegisterHeatSource()
    {
        if (buildingData == null || buildingData.heatOutput == 0f) return;
        TemperatureManager.instance?.RegisterSource(this);
    }

    private void UnregisterHeatSource()
    {
        TemperatureManager.instance?.UnregisterSource(this);
    }

    #endregion

    // ── 위치별 건물 조회 (이동속도·수직이동 일반화) ───────────────────────

    /// <summary>점유 그리드에 올라 있는 모든 건물을 모은다 (오버레이 설치물 제외)</summary>
    public static void CollectAll(HashSet<Building> into)
    {
        foreach (var b in buildingRegistry.Values)
            if (b != null) into.Add(b);
    }

    /// <summary>해당 칸을 점유한 건물을 반환합니다 (없으면 null).</summary>
    public static Building GetBuildingAt(Vector2Int pos)
    {
        buildingRegistry.TryGetValue(pos, out Building b);
        return b;
    }

    /// <summary>해당 칸 건물의 이동속도 배율 (없으면 1.0, 비활성 건물이면 절반 감속).</summary>
    public static float GetSpeedMultiplierAt(Vector2Int pos)
    {
        if (buildingRegistry.TryGetValue(pos, out Building b) && b != null && b.buildingData != null)
        {
            float m = b.buildingData.movementSpeedMultiplier;
            if (!b._isFunctional) m *= 0.5f;
            return m > 0f ? m : 1f;
        }
        return 1f;
    }

    /// <summary>해당 칸 건물이 수직 이동(사다리)을 허용하는지 여부.</summary>
    public static bool AllowsVerticalMovementAt(Vector2Int pos)
    {
        if (buildingRegistry.TryGetValue(pos, out Building b) && b != null && b.buildingData != null && b._isFunctional)
            return b.buildingData.allowsVerticalMovement;
        return false;
    }

    #endregion

    #region 생명주기

    void OnDestroy()
    {
        var work = WorkSystemManager.instance;
        if (work != null && work.HasWorkOrder(_repairOrder))
            work.RemoveWorkOrder(_repairOrder, isCancellation: true);

        if (_instanceId >= 0 && RuntimeIDRegistry.instance != null)
        {
            RuntimeIDRegistry.instance.Unregister(_instanceId, this);
        }
        ReleaseOccupiedTiles();
        UnregisterHeatSource();
    }

    #endregion
}
