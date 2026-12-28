using UnityEngine;

/// <summary>
/// 직원 외형 데이터. 생성될 때 무작위로 정해져 그 직원에게 계속 남습니다. 옷은 입은 장비를 따릅니다(EmployeeLook).
/// EmployeeData에 직렬화되어 인스펙터 및 무작위 생성 양쪽에서 사용됩니다.
/// </summary>
[System.Serializable]
public class EmployeeAppearance
{
    [Header("헤어")]
    [Tooltip("헤어 스타일 스프라이트. null이면 직원 ID로 하나를 고릅니다.")]
    public Sprite hairSprite;

    [Tooltip("헤어 색상 (Sprite에 multiply 적용)")]
    public Color hairColor = Color.black;

    [Header("얼굴")]
    [Tooltip("얼굴 스프라이트. null이면 직원 ID로 하나를 고릅니다.")]
    public Sprite faceSprite;
}
