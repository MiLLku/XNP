using UnityEngine;

/// <summary>
/// 채굴/수확으로 바닥에 떨어진 재료 아이템.
///
/// 동작:
///   - 스폰 시 DroppedItemManager에 자동 등록 → Haul WorkOrder 태스크 생성
///   - 직원이 운반을 수락하면 Claim() → IsClaimed = true (중복 할당 방지)
///   - 직원이 운반 취소 시 Unclaim()
///   - 직원이 픽업 완료 시 Remove() → 오브젝트 파괴
///
/// 비주얼:
///   - 스프라이트 없이 원형 SpriteRenderer + 아이템 아이콘 색상으로 표현
///
/// 물리:
///   - Awake에서 Rigidbody2D + CircleCollider2D를 자동 추가 (prefab에 없어도 동작)
///   - Rigidbody2D는 dynamic + gravityScale=2 로 중력 적용 → 바닥에 떨어짐
///   - DroppedItems 레이어 — 아이템끼리·직원·적과의 충돌은 Physics2D 충돌 매트릭스에서 꺼 둠
///   - 바닥에 멈추면 Kinematic으로 정착(물리 계산 제외), 발밑이 비면 다시 Dynamic으로 떨어짐
/// </summary>
public class DroppedItem : MonoBehaviour, IPoolable, IMaterialSource
{
    #region 상수

    /// <summary>중력 가속도 배율 (1=기본). 빠르게 떨어지도록 2로 설정.</summary>
    private const float GRAVITY_SCALE = 2f;

    /// <summary>충돌 반경 (월드 단위)</summary>
    private const float COLLIDER_RADIUS = 0.25f;

    /// <summary>렌더 순서 — 지형·벽 타일맵(0) 위, 하이라이트(10)·안개(20) 아래</summary>
    private const int SORTING_ORDER = 3;

    #endregion

    #region 필드

    /// <summary>아이템 데이터</summary>
    public ItemData itemData;

    /// <summary>아이템 수량</summary>
    public int quantity = 1;

    /// <summary>현재 직원이 운반 예약 중인지 여부 (중복 할당 방지)</summary>
    public bool IsClaimed { get; private set; }

    private SpriteRenderer _spriteRenderer;
    private Rigidbody2D    _rigidbody;
    private CircleCollider2D _collider;

    #endregion

    #region 초기화

    void Awake()
    {
        _spriteRenderer = GetComponent<SpriteRenderer>();
        EnsurePhysicsComponents();
    }

    /// <summary>
    /// prefab에 Rigidbody2D / CircleCollider2D가 없으면 자동으로 부착하고,
    /// 중력 + 회전 잠금 + 비-트리거 충돌 설정을 적용합니다.
    /// </summary>
    private void EnsurePhysicsComponents()
    {
        // Rigidbody2D: 중력 적용
        _rigidbody = GetComponent<Rigidbody2D>();
        if (_rigidbody == null)
            _rigidbody = gameObject.AddComponent<Rigidbody2D>();

        _rigidbody.bodyType        = RigidbodyType2D.Dynamic;
        _rigidbody.gravityScale    = GRAVITY_SCALE;
        _rigidbody.freezeRotation  = true; // 회전 잠금
        _rigidbody.collisionDetectionMode = CollisionDetectionMode2D.Continuous;

        // CircleCollider2D: 바닥/벽과 충돌 (트리거 아님)
        _collider = GetComponent<CircleCollider2D>();
        if (_collider == null)
            _collider = gameObject.AddComponent<CircleCollider2D>();

        _collider.isTrigger = false;
        _collider.radius    = COLLIDER_RADIUS;

        // 전용 레이어 — 충돌 매트릭스에서 아이템끼리·직원·적과는 꺼져 있고 지형·바닥과만 부딪힌다
        int layer = LayerMask.NameToLayer("DroppedItems");
        if (layer >= 0) gameObject.layer = layer;
    }


void Start()
    {
        // 풀링 흐름에서는 SpawnItem이 명시적으로 Register/ApplyVisual을 호출하므로
        // 여기서는 자동 등록을 하지 않습니다. 씬에 직접 배치된 DroppedItem만
        // 한 번 등록하기 위한 폴백입니다.
        if (DroppedItemManager.instance != null && !DroppedItemManager.instance.IsRegistered(this))
        {
            ApplyVisual();
            DroppedItemManager.instance.Register(this);
        }
    }

    void OnDestroy()
    {
        DroppedItemManager.instance?.Unregister(this);
    }

    #endregion

    #region 공개 API

    /// <summary>
    /// 아이템을 초기화합니다 (SpawnItem에서 호출).
    /// </summary>
public void Initialize(ItemData data, int qty = 1)
    {
        itemData = data;
        quantity = qty;
        IsClaimed = false; // 풀 재사용 시 예약 상태 리셋

        if (_spriteRenderer == null)
            _spriteRenderer = GetComponent<SpriteRenderer>();

        ApplyVisual();

        // 바닥 더미도 제작·건설의 자재 공급원이다.
        // 데이터가 채워진 뒤에 등록해야 GetStoredAmount가 올바른 값을 낸다.
        MaterialSourceRegistry.instance?.Register(this);
    }

    /// <summary>직원이 이 아이템의 운반을 예약합니다.</summary>
    public void Claim()   => IsClaimed = true;

    /// <summary>운반 예약을 해제합니다 (취소 시).</summary>
    public void Unclaim() => IsClaimed = false;

    #region IMaterialSource
    // 바닥에 떨어진 더미도 제작·건설의 자재 공급원이 됩니다 —
    // 창고로 한 번 옮겨진 뒤에야 쓸 수 있던 제약을 없앱니다.
    //
    // 운반 예약(IsClaimed)된 더미는 이미 다른 직원이 창고로 가져가는 중이므로
    // 자재 공급원에서는 제외합니다 (같은 물건을 두 번 세지 않도록).

    public bool IsSourceAvailable => IsAvailable && itemData != null && quantity > 0;

    // 더미가 바닥 타일에 살짝 묻혀(y=239.94 등) 발밑 칸이 땅 타일로 잡히면 이동이 실패한다 → 칸 위쪽으로 올려 잡는다
    public Vector3 GetWithdrawPosition() => transform.position + new Vector3(0f, 0.25f, 0f);

    public int GetStoredAmount(ItemData item)
        => item != null && item == itemData ? quantity : 0;

    /// <summary>요청량을 전부 댈 수 있을 때만 꺼냅니다 (반쪽 출고 금지).</summary>
    public bool Withdraw(ItemData item, int amount)
    {
        if (item == null || item != itemData || amount <= 0) return false;
        if (quantity < amount) return false;

        quantity -= amount;
        if (quantity <= 0) Remove();
        return true;
    }

    #endregion

    /// <summary>픽업 완료 후 오브젝트를 파괴합니다.</summary>
public void Remove()
    {
        var mgr = DroppedItemManager.instance;
        if (mgr != null)
            mgr.Despawn(this);
        else
            Destroy(gameObject);
    }

// ─── IPoolable ────────────────────────────────────────────────────────
    /// <summary>풀에서 꺼낼 때 호출. SpawnItem이 곧이어 Initialize로 데이터를 채웁니다.</summary>
    public void OnSpawn()
    {
        IsClaimed = false;
        SetSettled(false); // 풀에서 꺼낸 더미는 다시 떨어지는 상태로 시작
    }

    /// <summary>풀로 반환되기 직전 호출. 다음 재사용 시 잔존 데이터로 인한 오작동 방지.</summary>
    public void OnDespawn()
    {
        MaterialSourceRegistry.instance?.Unregister(this);
        if (TryGetComponent(out SpriteOutline outline)) outline.SetVisible(false); // 호버 중 회수돼도 외곽선이 남지 않게

        IsClaimed = false;
        itemData  = null;
        quantity  = 0;
    }


    /// <summary>운반 가능한 상태인지 여부.</summary>
    public bool IsAvailable => !IsClaimed && this != null && gameObject.activeSelf;

    #endregion

    #region 정착 (물리 끄기)

    // 바닥에 멈춘 더미도 Dynamic이면 타일맵·식물 충돌체가 바뀔 때마다 깨어나 다시 잠들지 못했다
    // (채굴이 이어지는 기지에서 180개가 전부 깨어 있어 배속 때 프레임이 3까지 떨어짐).
    // 멈춘 뒤에는 Kinematic으로 바꿔 물리 계산에서 빼고, 발밑이 비면 다시 Dynamic으로 떨어뜨린다.

    private const float SETTLE_CHECK_INTERVAL = 0.5f;
    private const float SETTLE_SPEED_SQR = 0.0004f; // 0.02/s
    private static readonly Collider2D[] _groundHits = new Collider2D[4];
    private float _nextSettleCheck;
    private bool _settled;

    void Update()
    {
        if (_rigidbody == null || Time.time < _nextSettleCheck) return;
        _nextSettleCheck = Time.time + SETTLE_CHECK_INTERVAL;

        if (_settled) { if (!HasGroundBelow()) SetSettled(false); }
        else if (_rigidbody.linearVelocity.sqrMagnitude < SETTLE_SPEED_SQR && HasGroundBelow()) SetSettled(true);
    }

    private void SetSettled(bool settled)
    {
        _settled = settled;
        if (_rigidbody == null) return;
        _rigidbody.bodyType = settled ? RigidbodyType2D.Kinematic : RigidbodyType2D.Dynamic;
        _rigidbody.linearVelocity = Vector2.zero;
        if (!settled) _rigidbody.gravityScale = GRAVITY_SCALE;
    }

    /// <summary>충돌체 바로 아래에 받쳐 주는 지형·바닥이 있는지 (아이템·직원·적·트리거 제외).</summary>
    private bool HasGroundBelow()
    {
        if (_collider == null) return false;
        var b = _collider.bounds;
        var filter = new ContactFilter2D { useTriggers = false, useLayerMask = true, layerMask = Physics2D.GetLayerCollisionMask(gameObject.layer) };
        int n = Physics2D.OverlapBox(new Vector2(b.center.x, b.min.y - 0.05f), new Vector2(b.size.x * 0.5f, 0.06f), 0f, filter, _groundHits);
        for (int i = 0; i < n; i++) if (_groundHits[i] != null && _groundHits[i] != _collider) return true;
        return false;
    }

    #endregion

    #region 비주얼

    private void ApplyVisual()
    {
        if (_spriteRenderer == null) return;

        // dropPrefab이 자체 sprite를 갖고 있으면 그대로 사용 (정상 흐름).
        // ItemData.itemIcon은 UI 표시용이므로 덮어쓰지 않습니다.
        //
        // 폴백: prefab 없이 코드로 생성된 경우(_spriteRenderer.sprite == null)
        // 또는 dropPrefab의 SpriteRenderer가 비어있는 경우에 한해 itemIcon으로 채웁니다.
        if (_spriteRenderer.sprite == null && itemData?.itemIcon != null)
            _spriteRenderer.sprite = itemData.itemIcon;

        // 지형·배경 벽 타일맵(order 0)과 같으면 벽 뒤에 묻혀 안 보인다 — 프리팹 값과 무관하게 위로 올린다
        _spriteRenderer.sortingOrder = SORTING_ORDER;

        // 색상은 prefab이 가진 값을 유지 (덮어쓰지 않음)
    }

    #endregion
}
