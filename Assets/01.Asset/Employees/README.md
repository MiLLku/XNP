# 직원 아트 사용법

먼저 Examples/Employee_Uniform.prefab을 Prefab Mode로 열어 원화 기준 조립 상태를 확인한다. 이 폴더에는 직원 생성 로직이나 물리 컴포넌트가 없다. 기본 게임 프리팹과 씬에 연결하지 않았다.

## 복장 선택

| 예시 | 복장 |
| --- | --- |
| Employee_Uniform | 기본 작업복 |
| Employee_Inner | 내의 |
| Employee_Winter | 방한복 |
| Employee_Thermal | 내열복 |
| Employee_Hazard | 방호복 |
| Employee_Armor | 갑옷 |

복장 폴더의 torso를 Waist/Coat에, upper를 양쪽 Shoulder의 Sleeve에, lower를 양쪽 Elbow의 Cuff에 각각 넣는다. 뒤쪽 팔과 다리는 겹침이 보이도록 조금 어둡게 설정했다. 예시들은 같은 관절 이름을 공유한다.

## 파츠 교체

- 발바닥의 중앙이 원점이고 키는 약 2 Unity 단위다. 관절 크기와 방향은 부모 Transform에서 조정한다. SpriteRenderer는 Sliced와 테두리 0을 사용하므로 파츠 교체 후 기존 Size를 유지한다.
- Waist/Head/Face에 Face1~8 중 하나를 넣는다. 감은 눈은 Sleep이다.
- Waist/Head/Hair에 Hair1~12를 넣고 Reference/Hair.csv에 맞게 위치를 바꾼다. Offset은 Head 기준 Unity 단위다. Reference/Palette.csv의 RGB 값은 0~1 범위이며 Hair 렌더러의 Color에 적용한다.
- Waist/NearShoulder/Elbow/Wrist/Grip/Tool이 손잡이 기준점이다. 야전삽을 숨기려면 Tool을 끈다. 새 도구는 Tool 자식으로 두고 손잡이를 원점에 맞춘다.
- Preview/Idle.png는 기본 작업복을 한 장으로 합친 정지 그림이다. 200 PPU이며 피벗은 발밑 중앙이다.

## 동작 참고

Reference/Poses.csv는 대기, 걷기, 작업 시작과 끝, 삽 들어올리기와 내려치기, 수면 자세를 기록한 참고표다. 각 행은 파츠 중심의 최종 위치와 크기이며 원점은 발밑 중앙, 단위는 Unity 단위, 회전은 반시계 방향 각도다. 부모 관절의 로컬 좌표에 직접 대입하지 않는다. 예시 프리팹에는 자동 재생기나 애니메이션 클립이 없다.
