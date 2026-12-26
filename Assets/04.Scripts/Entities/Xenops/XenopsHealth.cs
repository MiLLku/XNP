using UnityEngine;

/// <summary>
/// 개체형(Hostile) 제놉스 체력 컴포넌트.
/// 프리팹에 붙여두면 Start()에서 XenopsData를 읽어 자동 초기화합니다.
///
/// 피해 처리: TakeDamage(rawDamage) → 방어력 적용 → HP 차감 → 0 이하면 Die()
/// 사망 처리: XenopsManager.instance.RemoveXenops(xenops)
/// </summary>
[RequireComponent(typeof(Xenops))]
public class XenopsHealth : MonoBehaviour
{
    #region 직렬화 필드 (인스펙터 확인용)

    [Header("현재 상태 (읽기 전용)")]
    [SerializeField] private float currentHealth;
    [SerializeField] private float maxHealth;
    [SerializeField] private float defense;

    #endregion

    #region 내부 참조

    private Xenops _xenops;
    private bool _isDead = false;
    private bool _initialized = false;

    #endregion

    #region 프로퍼티

    public float CurrentHealth => currentHealth;
    public float MaxHealth     => maxHealth;
    /// <summary>체력 비율 (0~1)</summary>
    public float HealthRatio   => maxHealth > 0f ? currentHealth / maxHealth : 0f;
    public bool  IsDead        => _isDead;
    public float Defense       => defense;

    #endregion

    #region 초기화

    private void Awake()
    {
        _xenops = GetComponent<Xenops>();
    }

    private void Start()
    {
        // Xenops.Initialize가 이미 초기화했으면 유지 — 스폰 프레임에 받은 피해를 되돌리지 않는다
        if (_initialized) return;

        // XenopsData가 초기화된 뒤 Start에서 스탯 읽기 (프리팹 단독 배치 등 폴백 경로)
        if (_xenops?.Data != null && _xenops.Data.xenopsType == XenopsType.Hostile)
        {
            var stats = _xenops.Data.hostileStats;
            Initialize(stats.maxHealth, stats.defense);
        }
        else
        {
            // Hostile이 아닌데 컴포넌트가 붙어 있을 경우 경고
            Debug.LogWarning(
                $"[XenopsHealth] {gameObject.name}: Hostile 타입이 아닌데 XenopsHealth가 부착되어 있습니다.");
        }
    }

    /// <summary>불러온 체력 (최대 체력을 넘지 않게)</summary>
    public void SetCurrentHealth(float hp) => currentHealth = Mathf.Min(hp > 0f ? hp : 1f, maxHealth);

    /// <summary>외부(Xenops.Initialize)에서도 직접 호출 가능.</summary>
    public void Initialize(float hp, float def)
    {
        maxHealth     = hp;
        currentHealth = hp;
        defense       = Mathf.Clamp01(def);
        _isDead       = false;
        _initialized  = true;
    }

    #endregion

    #region 피해 처리

    /// <summary>
    /// 피해를 적용합니다.
    /// rawDamage → 방어력(관통력만큼 차감) 적용 → HP 차감 → 0 이하 시 사망.
    /// </summary>
    /// <param name="rawDamage">방어 적용 전 피해량. 0이면 빗나간 공격이므로 아무 일도 하지 않습니다.</param>
    /// <param name="penetration">방어 관통력 (0~1). 대상 방어율에서 이만큼 차감합니다.</param>
    /// <param name="attacker">때린 직원 (함정·수류탄처럼 없으면 null). 거점 경비가 반격할 대상입니다.</param>
    public void TakeDamage(float rawDamage, float penetration = 0f, Employee attacker = null)
    {
        if (_isDead) return;
        if (rawDamage <= 0f) return;   // 빗나감

        float effectiveDefense = Mathf.Clamp01(defense - Mathf.Clamp01(penetration));
        float actual = rawDamage * (1f - effectiveDefense);
        currentHealth -= actual;

        if (currentHealth <= 0f)
        {
            currentHealth = 0f;
            Die();
        }
        else if (attacker != null && TryGetComponent<EnemyNavigator>(out var nav)) nav.OnHitBy(attacker);
    }

    /// <summary>체력을 직접 회복합니다 (양수만 허용).</summary>
    public void Heal(float amount)
    {
        if (_isDead) return;
        currentHealth = Mathf.Min(currentHealth + Mathf.Abs(amount), maxHealth);
    }

    #endregion

    #region 사망

    /// <summary>체력과 무관하게 바로 죽인다 (침식된 인간 제압 시간 초과)</summary>
    public void ForceDie()
    {
        currentHealth = 0f;
        Die();
    }

    private void Die()
    {
        if (_isDead) return;
        // 침식된 인간은 처음 쓰러지면 제압 상태로 남는다 (정화 혈청 대상)
        var eroded = GetComponent<ErodedHuman>();
        if (eroded != null && eroded.InterceptDeath()) return;
        _isDead = true;
        eroded?.OnDied();

        // 드랍 처리
        TryDrop();
        TryDropRaidTrophy();
        TryDropErosionCrystal();
        HusbandryManager.instance?.OnXenopsDied(_xenops); // 불길한 알·침식된 인간 시체
        XenopsCodexManager.instance?.OnKilled(_xenops != null ? _xenops.Data : null); // 도감 연구도

        // XenopsManager에 제거 위임
        if (XenopsManager.instance != null)
            XenopsManager.instance.RemoveXenops(_xenops);
        else
            Destroy(gameObject);
    }

    private void TryDrop()
    {
        if (_xenops?.Data == null) return;
        var stats = _xenops.Data.hostileStats;
        if (stats.subdueDropItemId == 0) return;

        if (InventoryManager.instance != null && GameDatabase.Instance != null)
        {
            var item = GameDatabase.Instance.GetItemData(stats.subdueDropItemId);
            if (item != null)
                InventoryManager.instance.AddItem(item, stats.subdueDropAmount);
        }
    }

    /// <summary>위협 단계마다 오르는 침식 결정체 드랍 확률</summary>
    private const float CRYSTAL_CHANCE_PER_STAGE = 0.05f;
    /// <summary>침식 결정체 아이템 ID (GameDatabase)</summary>
    private const int EROSION_CRYSTAL_ITEM_ID = 105;

    /// <summary>
    /// 확률로 침식 결정체 1개를 바닥에 떨굽니다 — 직원이 창고로 운반.
    /// 방어구 재료가 거점 구조물(14일 이후)·사육에서만 나와 초반엔 방어구를 못 만들던 문제 (사용자 결정: 물량 적 드랍).
    /// </summary>
    private void TryDropErosionCrystal()
    {
        if (_xenops?.Data == null) return;
        float chance = _xenops.Data.hostileStats.erosionCrystalDropChance;
        if (chance <= 0f) return;
        int stage = RunStatsManager.instance != null ? RunStatsManager.instance.ThreatStage : 0;
        chance = Mathf.Clamp01(chance + CRYSTAL_CHANCE_PER_STAGE * stage);
        if (Random.value >= chance) return;

        var crystal = GameDatabase.Instance != null ? GameDatabase.Instance.GetItemData(EROSION_CRYSTAL_ITEM_ID) : null;
        if (crystal == null) return;
        ItemRefundHelper.SpawnRefunds(new System.Collections.Generic.Dictionary<ItemData, int> { { crystal, 1 } },
            transform.position, Vector2Int.one);
    }

    /// <summary>습격으로 온 적이면 확률로 전리품(레벨업 재료)을 바닥에 떨굽니다 — 직원이 창고로 운반.</summary>
    private void TryDropRaidTrophy()
    {
        var cfg = EmployeeManager.instance != null ? EmployeeManager.instance.LevelUpConfig : null;
        if (cfg == null || cfg.growthItem == null) return;
        if (RaidManager.instance == null || !RaidManager.instance.IsRaider(_xenops)) return;
        if (Random.value >= cfg.raidDropChance) return;

        ItemRefundHelper.SpawnRefunds(new System.Collections.Generic.Dictionary<ItemData, int> { { cfg.growthItem, 1 } },
            transform.position, Vector2Int.one);
    }

    #endregion
}
