using UnityEngine;

/// <summary>
/// 소생 — 쓰러진 직원을 침대(본인 침대 또는 의료 침대)로 옮겨 소생시킨다 ('치료' 작업, 사용자 결정).
/// 실제 흐름(가서 들기 → 침대로 옮기기 → 소생)은 EmployeeWork.RescueWorkAsync가 한다.
/// 저장하지 않는다 — 불러온 뒤 MedicalManager가 다시 건다.
/// </summary>
public class RescueOrder : IWorkTarget, IExpiringWorkTarget
{
    /// <summary>소생에 걸리는 작업량(초, 작업 속도 1 기준) — 임시 값</summary>
    public const float RESUSCITATE_WORK = 20f;
    public const float SLEEPING_BED_WORK = 2f * RESUSCITATE_WORK;
    /// <summary>누일 침대 없이 쓰러진 자리 바닥에서 소생 — 본인 침대보다 더 느리다 (사용자 결정: 3배)</summary>
    public const float FLOOR_WORK = 3f * RESUSCITATE_WORK;

    /// <summary>플레이어가 '즉시 소생 진행'을 골랐다 — 침대가 있어도 옮기지 않고 그 자리 바닥에서 소생</summary>
    public bool ForceFloor { get; set; }

    /// <summary>바닥 소생 진행량(작업량 초) — 하던 사람이 끊겨도, 저장했다 불러와도 이어서 한다</summary>
    public float FloorProgress { get; set; }

    /// <summary>지금 바닥 소생 중인 직원 (저장용)</summary>
    public Employee FloorRescuer { get; set; }

    /// <summary>이번 소생이 바닥에서 이뤄지는지 — 즉시 소생을 골랐거나 누일 침대가 없음</summary>
    public bool RevivesOnFloor => ForceFloor || !FindBed(patient, out _, out _, out _);

    public readonly Employee patient;
    private bool completed;

    public RescueOrder(Employee patient) { this.patient = patient; }

    public bool IsExpired => completed || patient == null || !patient.IsDowned;

    public Vector3 GetWorkPosition() => patient != null ? patient.transform.position : Vector3.zero;
    public WorkType GetWorkType() => WorkType.Treatment;
    public float GetWorkTime() => RESUSCITATE_WORK;

    /// <summary>쓰러져 있으면 언제나 — 누일 침대가 없으면 바닥에서 소생한다 (예전엔 침대가 생길 때까지 아무도 오지 않아 죽었다)</summary>
    public bool IsWorkAvailable() => !IsExpired;

    public void CompleteWork(Employee worker) { completed = true; }
    public void CancelWork(Employee worker) { }

    /// <summary>
    /// 환자를 누일 침대 — 가장 가까운 사용 가능한 의료 침대, 없으면 환자에게 배정된 일반 침대.
    /// </summary>
    public static bool FindBed(Employee patient, out Vector3 position, out MedicalBed medical, out SleepingBed ordinary,
        Employee rescuer = null)
    {
        position = default;
        medical = null;
        ordinary = null;
        if (patient == null) return false;

        bool Allowed(Vector3 position) => patient.ZoneAssignment?.Allows(position) != false &&
            rescuer?.ZoneAssignment?.Allows(position) != false;

        float best = float.MaxValue;
        foreach (var bed in MedicalBed.All)
        {
            if (bed == null || !bed.IsOperating || !Allowed(bed.LiePosition)) continue;
            var occ = bed.Occupant;
            if (occ != null && occ != patient) continue;
            float d = Vector2.Distance(bed.LiePosition, patient.transform.position);
            if (d < best) { best = d; medical = bed; position = bed.LiePosition; }
        }
        if (medical != null) return true;

        var own = SleepingBed.FindOwnedBy(patient);
        if (own == null || !own.IsFunctional || !Allowed(own.SleepPosition)) return false;
        ordinary = own;
        position = own.SleepPosition;
        return true;
    }
}

/// <summary>
/// 치료 — 요양 중인 직원 곁에서 돌봐 회복을 빠르게 한다 (사용자 결정, 배율은 EmployeeAI.TREATMENT_HEAL_MULTIPLIER).
/// 흐름은 EmployeeWork.TreatWorkAsync. 저장하지 않는다.
/// </summary>
public class TreatOrder : IWorkTarget, IExpiringWorkTarget
{
    public readonly Employee patient;
    private readonly EmployeeAI patientAI;
    private bool completed;

    public TreatOrder(Employee patient)
    {
        this.patient = patient;
        patientAI = patient != null ? patient.GetComponent<EmployeeAI>() : null;
    }

    public bool PatientNeedsCare =>
        patient != null && !patient.IsIncapacitated && patientAI != null && patientAI.IsRecuperating &&
        patient.Stats.health < patient.Stats.maxHealth;

    public bool IsExpired => completed || !PatientNeedsCare;

    public Vector3 GetWorkPosition() => patient != null ? patient.transform.position : Vector3.zero;
    public WorkType GetWorkType() => WorkType.Treatment;
    public float GetWorkTime() => 1f;
    public bool IsWorkAvailable() => !IsExpired;

    /// <summary>돌보는 동안 매 프레임 — 회복 배율을 켠다</summary>
    public void Tend()
    {
        if (patientAI != null) patientAI.TreatedUntil = Time.time + 0.5f;
    }

    public void CompleteWork(Employee worker) { completed = true; }
    public void CancelWork(Employee worker) { }
}
