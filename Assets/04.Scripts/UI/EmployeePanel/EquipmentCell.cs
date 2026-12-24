using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>장비 목록 한 칸의 데이터 — 인스턴스와 지금 착용 중인 직원(없으면 보관소).</summary>
public class EquipmentEntry
{
    public EquipmentInstance instance;
    public EquipmentData data;

    /// <summary>착용 중인 직원 (보관소에 있으면 null)</summary>
    public Employee wearer;
    public Employee reservedEmployee;

    public bool IsWorn => wearer != null;
    public string Name => EquipmentQualities.Name(instance != null ? instance.quality : EquipmentQuality.Normal,
                                                  data != null && data.itemData != null ? data.itemData.itemName : "장비");
}

/// <summary>
/// 장비 목록 모으기·정렬.
///
/// <b>정렬</b>은 <see cref="Sort"/> 한 곳에서만 정합니다 — 나중에 정렬 방식(등급·내구도·착용 여부 등)을
/// 고르는 기능을 붙일 때 이 비교 함수만 바꿔 끼우면 됩니다.
/// </summary>
public static class EquipmentListing
{
    /// <summary>현재 정렬. 기본: 슬롯 종류 → 이름 → 인스턴스 번호</summary>
    public static Comparison<EquipmentEntry> Sort = DefaultSort;

    public static int DefaultSort(EquipmentEntry a, EquipmentEntry b)
    {
        int c = (a.data != null ? (int)a.data.slot : 0).CompareTo(b.data != null ? (int)b.data.slot : 0);
        if (c != 0) return c;
        c = string.CompareOrdinal(a.Name, b.Name);
        return c != 0 ? c : a.instance.instanceId.CompareTo(b.instance.instanceId);
    }

    /// <summary>보관소 장비 + 직원이 착용 중인 장비 전부를 정렬해 돌려줍니다.</summary>
    public static List<EquipmentEntry> CollectAll()
    {
        var list = new List<EquipmentEntry>();
        var db = GameDatabase.Instance;

        var storage = EquipmentStorageManager.instance;
        if (storage != null)
            foreach (var inst in storage.Pool)
                Add(list, inst, null, db, storage.GetReservedEmployee(inst.instanceId));

        if (EmployeeManager.instance != null)
            foreach (var emp in EmployeeManager.instance.AllEmployees)
            {
                if (emp == null || !emp.TryGetComponent(out EmployeeEquipment eq)) continue;
                foreach (EquipmentSlot slot in Enum.GetValues(typeof(EquipmentSlot)))
                {
                    var inst = eq.GetInstanceInSlot(slot);
                    if (inst != null) Add(list, inst, emp, db);
                }
            }

        list.Sort(Sort);
        return list;
    }

    /// <summary>장비 정보 창 — 능력치·내구도·지금 있는 곳을 그 칸 옆에 띄웁니다.</summary>
    public static void ShowInfo(EquipmentEntry entry, RectTransform cell)
    {
        if (entry == null || entry.data == null || entry.data.itemData == null) return;

        var lines = new List<string>();
        var quality = entry.instance.quality;
        float qm = entry.instance.QualityMultiplier;
        if (!entry.data.IsConsumable)
            lines.Add($"품질 {EquipmentQualities.Label(quality)} (성능·내구도 ×{qm:0.##})"
                      + (EmployeeEquipment.CanRepair(entry.instance) ? " · 수선 가능" : ""));
        if (!string.IsNullOrWhiteSpace(entry.data.description)) lines.Add(entry.data.description);
        if (entry.data.slot == EquipmentSlot.Weapon && entry.data.Damage > 0f) lines.Add($"피해 {entry.data.Damage * qm:F1}");
        if (entry.data.ErosionTolerance > 0) lines.Add($"견딜 수 있는 침식 {Mathf.RoundToInt(entry.data.ErosionTolerance * qm)} (착용 장비 합산)");
        if (entry.data.heatTolerance > 0) lines.Add($"견딜 수 있는 온도 +{Mathf.RoundToInt(entry.data.heatTolerance * qm)}도 (맨몸 기준에 합산)");
        if (entry.data.coldProtectionLevel > 0) lines.Add($"방한 +{entry.data.coldProtectionLevel}");
        if (entry.data.passiveEffects != null)
        {
            if (entry.data.DamageReduction > 0f) lines.Add($"피해 감소 {entry.data.DamageReduction * qm:F0}% (착용 장비 합산)");
            if (entry.data.passiveEffects.workTypeModifiers != null)
                foreach (var m in entry.data.passiveEffects.workTypeModifiers)
                    lines.Add($"{WorkTypeCategory.GetDisplayName(m.workType)} 속도 {m.speedModifier:+0;-0}%");
            if (entry.data.passiveEffects.ignoreWaterSlow) lines.Add("물속 감속 무시");
        }
        if (entry.data.statModifier.moveSpeedModifier != 0f) lines.Add($"이동 속도 {entry.data.statModifier.moveSpeedModifier:+0;-0}%");
        if (entry.data.IsConsumable)
        {
            var c = entry.data.consumable;
            string when = c.trigger == ConsumableTrigger.LowHealth ? $"체력 {c.threshold * 100f:F0}% 이하일 때" : $"침식이 유지 수치+{c.threshold:F0} 이상일 때";
            string what = (c.healthRestore > 0f ? $"체력 +{c.healthRestore:F0} " : "") + (c.erosionReduce > 0f ? $"침식 -{c.erosionReduce:F0}" : "");
            lines.Add($"1회용 — {when} 저절로 사용 ({what.Trim()})");
        }
        if (!entry.data.indestructible)
            lines.Add($"내구도 {Mathf.CeilToInt(entry.instance.durability)}/{Mathf.CeilToInt(entry.instance.MaxDurability(entry.data))}");

        var storage = EquipmentStorageManager.instance;
        lines.Add(entry.IsWorn
            ? $"착용 중: {entry.wearer.DisplayName}"
            : $"보관 위치: {(storage != null ? storage.GetStorageName(entry.instance) : "보관소")}");
        if (entry.reservedEmployee != null) lines.Add($"예약 직원: {entry.reservedEmployee.DisplayName}");

        ItemInfoPopup.ShowForRect(entry.data.itemData, cell, string.Join("\n", lines));
    }

    private static void Add(List<EquipmentEntry> list, EquipmentInstance inst, Employee wearer, GameDatabase db,
        Employee reservedEmployee = null)
    {
        if (inst == null) return;
        list.Add(new EquipmentEntry
        {
            instance = inst,
            data = db != null ? db.GetEquipmentData(inst.equipmentId) : null,
            wearer = wearer,
            reservedEmployee = reservedEmployee
        });
    }
}

/// <summary>
/// 장비 그리드 한 칸 — 장비 그림 · 우상단 정보(i) 버튼 · 우하단 착용 표시.
///
/// 정보 창과 착용 전용 아이콘은 아직 없습니다. 자리와 연결점만 있습니다:
///   정보 버튼 → Bind에 넘긴 onInfo (정보 창을 만들면 여기로 연결)
///   착용 표시 → wornIcon에 스프라이트를 넣으면 아이콘으로, 없으면 wornText 글자로
/// </summary>
public class EquipmentCell : MonoBehaviour
{
    [SerializeField] private Button button;
    [SerializeField] private Image icon;
    [Tooltip("아이콘이 없을 때 대신 보여 줄 이름")]
    [SerializeField] private TMP_Text nameLabel;
    [SerializeField] private Button infoButton;

    [Header("착용 표시 (우하단)")]
    [SerializeField] private GameObject wornMark;
    [SerializeField] private Image wornIcon;
    [SerializeField] private TMP_Text wornText;

    private Action onClick;
    private Action onInfo;

    public EquipmentEntry Entry { get; private set; }

    private void Awake()
    {
        if (button != null) button.onClick.AddListener(() => onClick?.Invoke());
        if (infoButton != null) infoButton.onClick.AddListener(() => onInfo?.Invoke());
    }

    /// <summary>칸을 채웁니다. entry가 null이면 빈 칸. burn이면 착용 표시 자리에 '소각'.</summary>
    public void Bind(EquipmentEntry entry, bool interactable, Action onClick, Action onInfo, bool burn = false)
    {
        Entry = entry;
        this.onClick = onClick;
        this.onInfo = onInfo;

        bool has = entry != null;
        if (button != null) button.interactable = has && interactable;
        if (infoButton != null) infoButton.gameObject.SetActive(has);

        Sprite sprite = has && entry.data != null && entry.data.itemData != null ? entry.data.itemData.itemIcon : null;
        if (icon != null)
        {
            icon.sprite = sprite;
            icon.enabled = sprite != null;
        }
        if (nameLabel != null)
        {
            nameLabel.text = has && sprite == null ? entry.Name : "";
            nameLabel.gameObject.SetActive(has && sprite == null);
        }

        SetStatus(has && entry.IsWorn, has && entry.reservedEmployee != null, burn);
    }

    private void SetStatus(bool worn, bool reserved, bool burn)
    {
        if (wornMark != null) wornMark.SetActive(worn || reserved || burn);
        bool hasIcon = wornIcon != null && wornIcon.sprite != null;
        if (wornIcon != null) wornIcon.enabled = worn && hasIcon;
        if (wornText != null)
        {
            wornText.text = burn ? "소각" : reserved ? "예약" : "착용";
            wornText.gameObject.SetActive(burn || reserved || (worn && !hasIcon));
        }
    }
}
