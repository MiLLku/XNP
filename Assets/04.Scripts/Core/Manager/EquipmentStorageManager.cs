using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// 장비 보관소 전역 매니저.
/// 미장착 장비 인스턴스 풀을 관리한다 (전역 풀 — 인벤토리/창고 패턴과 동일).
/// 직원이 장비를 장착/해제하려면 보관소 건물(ArmoryStorage)로 이동해야 한다.
///
/// 제작 연동: 제작 산출물이 장비(GameDatabase.allEquipmentData 등록)면
/// TryAddCraftOutput이 인벤토리 대신 이 풀에 새 인스턴스를 생성한다.
/// </summary>
public class EquipmentStorageManager : DestroySingleton<EquipmentStorageManager>, ISaveModule
{
    [Header("시작 지급")]
    [Tooltip("새 게임 시작 시 지급할 장비 목록 (StartingInventoryConfig.startingEquipment)")]
    [SerializeField] private StartingInventoryConfig startingConfig;

    [Header("디버그")]
    [SerializeField] private bool showDebugLogs = false;

    /// <summary>미장착 장비 인스턴스 풀</summary>
    private readonly List<EquipmentInstance> pool = new List<EquipmentInstance>();
    private readonly Dictionary<int, EmployeeAI> reservations = new Dictionary<int, EmployeeAI>();

    /// <summary>등록된 보관소 건물들</summary>
    private readonly List<ArmoryStorage> armories = new List<ArmoryStorage>();

    private int nextInstanceId = 1;

    #region 생명주기

    private void Start()
    {
        GrantStartingEquipment();
    }

    /// <summary>새 게임 시작 지급. 로드 시에는 Restore가 풀을 덮어쓰므로 새 게임에만 유효.</summary>
    private void GrantStartingEquipment()
    {
        if (startingConfig == null || startingConfig.startingEquipment == null) return;

        foreach (var entry in startingConfig.startingEquipment)
        {
            if (entry.equipment == null || entry.amount <= 0) continue;
            for (int i = 0; i < entry.amount; i++)
                CreateInstance(entry.equipment);
        }

        if (showDebugLogs)
            Debug.Log($"[EquipmentStorage] 시작 장비 지급 완료 (풀 {pool.Count}개)");
    }

    #endregion

    #region 보관소 등록

    public void RegisterArmory(ArmoryStorage armory)
    {
        if (armory != null && !armories.Contains(armory)) armories.Add(armory);
    }

    public void UnregisterArmory(ArmoryStorage armory)
    {
        armories.Remove(armory);
    }

    /// <summary>가동 중인 보관소가 하나라도 있는지</summary>
    public bool HasArmory()
    {
        return armories.Any(a => a != null && a.IsOperating);
    }

    /// <summary>가동 중인 보관소들의 보관 칸 합계</summary>
    public int Capacity
    {
        get
        {
            int total = 0;
            foreach (var armory in armories)
                if (armory != null && armory.IsOperating) total += armory.Capacity;
            return total;
        }
    }

    /// <summary>남은 보관 칸. 풀이 이미 넘쳐 있으면 0.</summary>
    public int FreeSlots => Mathf.Max(0, Capacity - pool.Count);

    /// <summary>보관 중인 장비 수 (착용 중인 것 제외)</summary>
    public int PooledCount => pool.Count;

    /// <summary>
    /// 이 산출물이 들어갈 칸이 있는지. 장비가 아니면 항상 true.
    /// 제작을 막지는 않는다 — 칸이 없으면 완성품을 제작대 옆 바닥에 둔다(TryAddCraftOutput의 dropPos).
    /// 제작 창 안내 문구와 바닥 장비 운반 판단에만 쓴다.
    /// </summary>
    public static bool HasRoomForCraft(ItemData output, int amount)
    {
        if (instance == null || output == null || GameDatabase.Instance == null) return true;
        if (GameDatabase.Instance.GetEquipmentData(output.itemID, logMissing: false) == null) return true;
        // ponytail: 제작 중인 장비는 세지 않는다 — 여러 곳에서 동시에 만들면 그만큼 넘칠 수 있다. 문제가 되면 예약 수를 더할 것.
        return instance.FreeSlots >= amount;
    }

    // 장비 재고는 전역 풀이라 장비마다 보관소를 따로 기록하지 않는다. 대신 보관 칸을 세는 방식 그대로
    // "풀 순서대로 보관소를 채운다"고 보고 장비의 자리를 정한다 — 앞에서부터 보관소마다 Capacity벌씩.
    // 칸이 모자라 넘친 장비는 마지막 보관소에 '칸 초과'로 이어 붙는다.

    /// <summary>풀의 index번째 장비가 놓인 보관소. 가동 중인 보관소가 없으면 null.</summary>
    private ArmoryStorage ArmoryForIndex(int index)
    {
        ArmoryStorage last = null;
        foreach (var armory in armories)
        {
            if (armory == null || !armory.IsOperating) continue;
            last = armory;
            if (index < armory.Capacity) return armory;
            index -= armory.Capacity;
        }
        return last; // 넘친 장비는 마지막 보관소 몫
    }

    /// <summary>그 보관소에 놓인 장비들 (보관함 창 표시용).</summary>
    public List<EquipmentInstance> GetInstancesIn(ArmoryStorage armory)
    {
        var result = new List<EquipmentInstance>();
        for (int i = 0; i < pool.Count; i++)
            if (ArmoryForIndex(i) == armory) result.Add(pool[i]);
        return result;
    }

    /// <summary>이름을 따로 정하지 않은 보관소의 기본 이름 — 건물 이름, 여러 채면 번호가 붙습니다.</summary>
    public string GetDefaultName(ArmoryStorage armory)
    {
        string name = "장비 보관소";
        if (armory != null && armory.TryGetComponent(out Building building) && building.buildingData != null)
            name = building.buildingData.buildingName;

        int operating = 0, number = 0;
        foreach (var other in armories)
        {
            if (other == null || !other.IsOperating) continue;
            operating++;
            if (other == armory) number = operating;
        }
        return operating > 1 && number > 0 ? $"{name} {number}" : name;
    }

    /// <summary>보관 중인 장비가 들어 있는 곳의 이름 (장비 정보 창 표시용).</summary>
    public string GetStorageName(EquipmentInstance inst)
    {
        int index = pool.IndexOf(inst);
        if (index < 0) return "";

        ArmoryStorage armory = ArmoryForIndex(index);
        if (armory == null) return "임시 보관 (보관소 없음)";
        return index < Capacity ? armory.StorageName : $"{armory.StorageName} (칸 초과)";
    }

    /// <summary>가장 가까운 가동 중인 보관소</summary>
    public ArmoryStorage GetNearestArmory(Vector2 position)
    {
        return armories
            .Where(a => a != null && a.IsOperating)
            .OrderBy(a => Vector2.Distance(position, a.transform.position))
            .FirstOrDefault();
    }

    #endregion

    #region 풀 관리

    /// <summary>새 장비 인스턴스를 생성해 풀에 추가합니다 (내구도 = 최대).</summary>
    public EquipmentInstance CreateInstance(EquipmentData data, EquipmentQuality quality = EquipmentQuality.Normal)
    {
        if (data == null || data.itemData == null) return null;

        var inst = new EquipmentInstance
        {
            instanceId = nextInstanceId++,
            equipmentId = data.itemData.itemID,
            quality = quality
        };
        inst.durability = inst.MaxDurability(data);
        pool.Add(inst);
        GameMessageBus.Publish(new EquipmentPoolChangedMessage());
        return inst;
    }

    /// <summary>
    /// 새 직원에게 시작 복장(StartingInventoryConfig.startingOutfit)을 입힙니다.
    /// 인스턴스를 새로 만들어 바로 입힘(보관소 칸을 차지하지 않음) — 시작 직원·이벤트 합류·채용 공통.
    ///   · hired = true (채용) — 진압봉을 못 드는 직원(총기광)은 진압봉 대신 시작 원거리 무기를 새로 쥔다.
    ///     시작 직원은 GiveStartingRangedWeapon이 1자루만 따로 나눠 주므로 false.
    /// 로드로 복원되는 직원은 이 경로를 타지 않습니다(EmployeeManager.SpawnEmployee에서만 호출).
    /// </summary>
    public void EquipStartingOutfit(Employee employee, bool hired = false)
    {
        var equipment = employee != null ? employee.Equipment : null;
        if (equipment == null || startingConfig == null || startingConfig.startingOutfit == null) return;

        foreach (var data in startingConfig.startingOutfit)
        {
            if (data == null || data.itemData == null || !equipment.IsSlotEmpty(data.slot)) continue;

            var item = data;
            var ranged = startingConfig.startingRangedWeapon;
            if (hired && item.slot == EquipmentSlot.Weapon && ranged != null && !string.IsNullOrEmpty(equipment.GetEquipBlockReason(item)))
                item = ranged;
            var inst = new EquipmentInstance
            {
                instanceId = nextInstanceId++,
                equipmentId = item.itemData.itemID,
                durability = item.MaxDurability
            };
            if (!equipment.EquipInstance(item.slot, inst))
                ReturnInstance(inst); // 특성상 못 입는 시작 장비(총기광의 진압봉 등)는 보관소로
        }
    }

    /// <summary>
    /// 새 게임 시작 직원 중 1명에게 최하급 원거리 무기를 쥐여 준다 — 근접 무기를 못 드는 직원(총기광)이 있으면 그 직원, 없으면 무작위.
    /// 들고 있던 무기는 보관소로.
    /// </summary>
    public void GiveStartingRangedWeapon(List<Employee> staff)
    {
        var weapon = startingConfig != null ? startingConfig.startingRangedWeapon : null;
        if (weapon == null || staff == null || staff.Count == 0) return;
        var able = staff.FindAll(e => e != null && e.StatsController != null && !e.StatsController.CannotEquip(WeaponClass.Ranged));
        if (able.Count == 0) return;
        Employee target = able.Find(e => e.StatsController.CannotEquip(WeaponClass.Melee)) ?? able[Random.Range(0, able.Count)];
        if (target == null || target.Equipment == null) return;
        var old = target.Equipment.UnequipToInstance(EquipmentSlot.Weapon);
        if (old != null) ReturnInstance(old);
        var inst = NewInstance(weapon);
        if (!target.Equipment.EquipInstance(EquipmentSlot.Weapon, inst)) ReturnInstance(inst);
        Debug.Log($"[EquipmentStorage] 시작 원거리 무기 {weapon.itemData.itemName} → {target.DisplayName}");
    }

    /// <summary>보관소에 넣지 않은 새 인스턴스 (바로 입힐 때 — 정화된 침식된 인간의 장비)</summary>
    public EquipmentInstance NewInstance(EquipmentData data)
    {
        if (data == null || data.itemData == null) return null;
        return new EquipmentInstance { instanceId = nextInstanceId++, equipmentId = data.itemData.itemID, durability = data.MaxDurability };
    }

    /// <summary>기존 인스턴스를 풀에 반납합니다 (장착 해제 시).</summary>
    public void ReturnInstance(EquipmentInstance inst)
    {
        if (inst == null) return;
        pool.Add(inst);
        GameMessageBus.Publish(new EquipmentPoolChangedMessage());
    }

    public EquipmentInstance GetPoolInstance(int instanceId) => pool.Find(i => i.instanceId == instanceId);

    public Employee GetReservedEmployee(int instanceId)
    {
        return reservations.TryGetValue(instanceId, out var owner) && owner != null
            ? owner.GetComponent<Employee>() : null;
    }

    public bool TryReserve(int instanceId, EmployeeAI requester, Employee expectedOwner)
    {
        if (GetPoolInstance(instanceId) == null) return false;
        reservations.TryGetValue(instanceId, out var previous);
        if (previous == requester) return true;
        if (previous != null && previous.GetComponent<Employee>() != expectedOwner) return false;

        GetPoolInstance(instanceId).markedForBurn = false; // 장착 지시가 소각보다 우선
        reservations[instanceId] = requester;
        if (previous != null) previous.CancelEquipChange();
        return true;
    }

    public void ReleaseReservation(int instanceId, EmployeeAI requester)
    {
        if (reservations.TryGetValue(instanceId, out var owner) && owner == requester)
            reservations.Remove(instanceId);
    }

    /// <summary>예약한 직원만 풀에서 장비를 꺼낼 수 있습니다.</summary>
    public EquipmentInstance TakeInstance(int instanceId, EmployeeAI requester)
    {
        if (!reservations.TryGetValue(instanceId, out var owner) || owner != requester) return null;
        reservations.Remove(instanceId);
        var inst = GetPoolInstance(instanceId);
        if (inst != null)
        {
            pool.Remove(inst);
            GameMessageBus.Publish(new EquipmentPoolChangedMessage());
        }
        return inst;
    }

    /// <summary>소각 체크를 켜고 끕니다. 보관소에 있고 장착 예약이 없는 장비만 켤 수 있습니다.</summary>
    public void MarkForBurn(EquipmentInstance inst, bool on)
    {
        if (inst == null || (on && (!pool.Contains(inst) || GetReservedEmployee(inst.instanceId) != null))) return;
        inst.markedForBurn = on;
    }

    /// <summary>장비를 보관소에서 영구히 없앱니다 (소각).</summary>
    public void DestroyInstance(EquipmentInstance inst)
    {
        if (!pool.Remove(inst)) return;
        reservations.Remove(inst.instanceId);
        GameMessageBus.Publish(new EquipmentPoolChangedMessage());
    }

    /// <summary>풀 전체 (읽기 전용)</summary>
    public IReadOnlyList<EquipmentInstance> Pool => pool;

    /// <summary>특정 슬롯에 장착 가능한 풀 인스턴스 목록</summary>
    public List<EquipmentInstance> GetPoolForSlot(EquipmentSlot slot)
    {
        var result = new List<EquipmentInstance>();
        foreach (var inst in pool)
        {
            var data = GameDatabase.Instance?.GetEquipmentData(inst.equipmentId);
            if (data != null && data.slot == slot) result.Add(inst);
        }
        return result;
    }

    /// <summary>
    /// 제작 산출물이 장비면 풀에 인스턴스로 추가합니다.
    /// CraftingTable/ProductionBuilding의 산출 지점에서 호출 — true면 인벤토리 추가를 생략할 것.
    /// qualityScore가 0 이상이면 개마다 품질을 굴리고 제작 완료 레터를 띄운다 (음수 = 제작이 아닌 입고, 평범함).
    /// 1회용 장비(다용도구)에는 품질이 없다.
    /// </summary>
    public static bool TryAddCraftOutput(ItemData item, int amount, float qualityScore = -1f, Vector3? dropPos = null)
    {
        if (instance == null || item == null || GameDatabase.Instance == null) return false;

        var equipData = GameDatabase.Instance.GetEquipmentData(item.itemID, logMissing: false);
        if (equipData == null) return false;

        // 보관소가 꽉 찼으면 제작 완성품은 제작대 옆 바닥에 둔다 (사용자 결정 — 필요 없는 장비는 소각로에서 없앤다).
        // 칸이 생기면 바닥 운반(HaulOrder)이 창고로 옮기고, 그때 AddItem → 여기(dropPos 없음)로 보관소에 들어온다.
        // shortcut: 바닥 아이템은 수량만 가져 품질은 운반 뒤 '평범함'이 된다 — 장비형 바닥 아이템이 생기면 인스턴스째 둘 것
        if (dropPos.HasValue && instance.FreeSlots < amount && DroppedItemManager.instance != null)
        {
            int toDrop = amount - instance.FreeSlots;
            for (int i = 0; i < toDrop; i++)
                DroppedItemManager.instance.SpawnItem(item, 1, dropPos.Value + new Vector3(Random.Range(-0.4f, 0.4f), 0f, 0f));
            NotificationManager.instance?.PushLetter(new Letter
            {
                title = "장비 보관소 가득 참",
                body = $"{item.itemName} {toDrop}개를 제작대 옆 바닥에 두었습니다. 보관소에 자리가 나면 창고로 옮깁니다.",
                type = LetterType.Neutral
            });
            Debug.Log($"[EquipmentStorage] 보관소 가득 — {item.itemName} x{toDrop} 바닥에 둠");
            amount -= toDrop;
            if (amount <= 0) return true;
        }

        bool rolled = qualityScore >= 0f && !equipData.IsConsumable;
        var names = new List<string>();
        for (int i = 0; i < amount; i++)
        {
            var q = rolled ? EquipmentQualities.Roll(qualityScore) : EquipmentQuality.Normal;
            instance.CreateInstance(equipData, q);
            names.Add(EquipmentQualities.Name(q, item.itemName));
        }

        if (rolled)
            NotificationManager.instance?.PushLetter(new Letter
            {
                title = "장비 제작 완료",
                body = $"{string.Join(", ", names)} — 장비 보관소에 들어갔습니다.",
                type = LetterType.Positive
            });
        Debug.Log($"[EquipmentStorage] 제작 장비 입고: {string.Join(", ", names)} (점수 {qualityScore:F1})");
        return true;
    }

    #endregion

    #region ISaveModule

    public int SaveOrder => 45; // 직원(장착 복원)보다 먼저

    public void Capture(SaveData data)
    {
        data.equipmentStorage = new EquipmentStorageSaveData
        {
            instances = new List<EquipmentInstance>(pool),
            nextInstanceId = nextInstanceId
        };
        foreach (var reservation in reservations)
        {
            var employee = GetReservedEmployee(reservation.Key);
            if (employee != null)
                data.equipmentStorage.reservations.Add(new EquipmentReservationSaveData
                {
                    instanceId = reservation.Key,
                    employeeId = employee.InstanceId
                });
        }
    }

    public void Restore(SaveData data)
    {
        pool.Clear();
        reservations.Clear();
        if (data.equipmentStorage != null)
        {
            if (data.equipmentStorage.instances != null)
                pool.AddRange(data.equipmentStorage.instances);
            nextInstanceId = Mathf.Max(1, data.equipmentStorage.nextInstanceId);
        }
        GameMessageBus.Publish(new EquipmentPoolChangedMessage());
    }

    public void PostRestore(SaveData data)
    {
        var orders = data.equipmentStorage?.reservations;
        var employees = EmployeeManager.instance;
        if (orders == null || employees == null || data.runStats?.ended == true) return;

        foreach (var order in orders)
        {
            var employee = employees.AllEmployees.FirstOrDefault(e => e != null && e.InstanceId == order.employeeId);
            var item = GetPoolInstance(order.instanceId);
            var equipment = item != null ? GameDatabase.Instance?.GetEquipmentData(item.equipmentId) : null;
            if (employee != null && equipment != null && employee.TryGetComponent(out EmployeeAI ai))
                ai.RequestEquipChange(equipment.slot, order.instanceId);
        }
    }

    #endregion
}
