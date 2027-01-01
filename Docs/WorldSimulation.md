# World Simulation과 LOD

[프로젝트](../README.md) / [전체 코드](CodeIndex.md)

## 씬과 분리한 World Simulation

실내로 이동해 월드 씬이 내려가거나, 심리스 월드에서 플레이어가 멀어져 캐릭터가 보이지 않아도 NPC의 이동과 작업은 이어져야 했습니다. [Eremorrow.Core.asmdef](../Source/Assets/Scripts/Core/Eremorrow.Core.asmdef#L13)에 `"noEngineReferences": true`를 설정해 시뮬레이션 코드가 UnityEngine을 참조하지 않게 나눴습니다.

[CoreAssemblyBoundaryTests.cs](../Source/Assets/Tests/EditMode/CoreAssemblyBoundaryTests.cs#L16)의 `CoreAssembly_DoesNotReferenceUnityEngine` 테스트로 어셈블리 참조 목록에 UnityEngine이 들어가지 않았는지 확인합니다.

## 이벤트 큐와 시각

[WorldClock.cs](../Source/Assets/Scripts/Core/Application/World/WorldClock.cs)는 첫날 자정부터 누적한 밀리초(`long`)로 날짜와 시각을 계산합니다. [WorldEventQueue.cs](../Source/Assets/Scripts/Core/Application/World/WorldEventQueue.cs)는 등록된 대상마다 다음 이벤트 하나를 Min-Heap에 담아 둡니다.

- 슬롯에 `HeapIndex`를 같이 넣어 [Schedule](../Source/Assets/Scripts/Core/Application/World/WorldEventQueue.cs#L84)과 [Cancel](../Source/Assets/Scripts/Core/Application/World/WorldEventQueue.cs#L114)이 O(log N)으로 끝납니다.
- [Before](../Source/Assets/Scripts/Core/Application/World/WorldEventQueue.cs#L208)에서 `(At, Phase, Kind, StableKey)` 순으로 정렬해 같은 시각에 이벤트가 겹쳐도 항상 같은 순서로 처리합니다.
- [Phase](../Source/Assets/Scripts/Core/Application/World/WorldEventQueue.cs#L199)는 작업 완료/만료(`1`) -> 이동 도착(`2`) -> 다음 행동 결정(`4`) 순서입니다. 주민 활동 이벤트 4종(`Complete`, `Arrival`, `Decision`, `InteractionExpired`)은 이미 지난 단계로 같은 시각에 되돌아가지 않게 다음 밀리초로 미룹니다.

[WorldSimulation.cs](../Source/Assets/Scripts/Core/Application/World/WorldSimulation.cs#L314)의 `AdvanceTo`는 목표 시각 이하의 이벤트만 꺼내 실행합니다. 복제 세션(`IsReplica`)은 이벤트를 예약하거나 실행하지 않고 호스트가 보낸 상태만 반영합니다.

## 이동 중 예외와 행동 재결정

이동 도착이나 작업 완료 시점을 미리 예약하면 그 사이에 경로가 막히거나 목적지 예약이 취소될 수 있습니다. [ResidentActivitySystem.cs](../Source/Assets/Scripts/Core/Application/World/Residents/ResidentActivitySystem.cs)와 [ResidentRegistry.cs](../Source/Assets/Scripts/Core/Application/World/Residents/ResidentRegistry.cs)에서는 행동 번호(`generation`)와 예약 테이블로 이전 예약을 걸러냅니다.

1. [Commit](../Source/Assets/Scripts/Core/Application/World/Residents/ResidentActivitySystem.cs#L435)에서 `generation`을 1 올리고 이동 도착 이벤트를 예약합니다.
2. [Arrive](../Source/Assets/Scripts/Core/Application/World/Residents/ResidentActivitySystem.cs#L1069)와 [Complete](../Source/Assets/Scripts/Core/Application/World/Residents/ResidentActivitySystem.cs#L1132)는 [Valid](../Source/Assets/Scripts/Core/Application/World/Residents/ResidentActivitySystem.cs#L1256)로 `ResidentId`, `generation`, 현재 단계(`ResidentActionPhase`)를 확인합니다. 이미 바뀌거나 취소된 이전 예약은 그냥 건너뜁니다.
3. 도착했을 때 경로가 막혀 있거나 [ResidentReservationTable](../Source/Assets/Scripts/Core/Application/World/Residents/ResidentRegistry.cs#L260) 소유권과 수행 조건이 맞지 않으면 [Fail](../Source/Assets/Scripts/Core/Application/World/Residents/ResidentActivitySystem.cs#L1154)에서 예약을 풀고 [ScheduleDecision](../Source/Assets/Scripts/Core/Application/World/Residents/ResidentActivitySystem.cs#L1200)으로 다음 행동을 다시 정합니다.

## 거리별 화면 갱신 (Simulation LOD)

논리 상태는 C#에서 그대로 돌리고, Unity 씬에서 위치와 애니메이션을 맞추는 주기만 [ResidentSimulationLod.cs](../Source/Assets/Scripts/Core/Application/World/ResidentSimulationLod.cs)로 나눴습니다.

- [ResidentSimulationLod](../Source/Assets/Scripts/Core/Application/World/ResidentSimulationLod.cs#L20)는 진입/이탈 거리에 히스테리시스를 둬서 경계 부근에서 근거리/원거리가 자꾸 바뀌지 않게 했습니다. 거리는 제곱 값으로 비교해 제곱근 연산을 피합니다.
- [ShouldRefresh](../Source/Assets/Scripts/Core/Application/World/ResidentSimulationLod.cs#L33)는 근거리, 상호작용 중, 월드 `revision` 변경, 원거리 주기 도달, 진입 거리 이내 중 하나일 때만 갱신합니다.
- [Refresh](../Source/Assets/Scripts/Core/Application/World/ResidentSimulationLod.cs#L38)에서 다음 모드를 정하고 원거리 다음 갱신 시각을 잡습니다.
- [WorldStoryView.RegionalResidents.cs](../Source/Assets/Scripts/Unity/World/WorldStoryView.RegionalResidents.cs#L124)의 `DrawRegionalResident`에서 실제로 이 정책을 씁니다. 먼 주민은 비활성 상태로 두고 위치만 주기적으로 맞추며, 대화 중이거나 치안 대응 중인 주민은 바로 근거리로 올려 매 프레임 상태를 갱신하고 가시 거리 안에 들어오면 오브젝트를 켭니다.

## 테스트

- [ResidentSimulationLodTests.cs](../Source/Assets/Tests/EditMode/ResidentSimulationLodTests.cs): 원거리 주기 대기와 `revision` 변경 시 즉시 갱신([L9](../Source/Assets/Tests/EditMode/ResidentSimulationLodTests.cs#L9)), 진입/이탈 거리 분리([L23](../Source/Assets/Tests/EditMode/ResidentSimulationLodTests.cs#L23)), 상호작용 시 근거리 승격([L41](../Source/Assets/Tests/EditMode/ResidentSimulationLodTests.cs#L41))
- [VillageSimulationTests.cs](../Source/Assets/Tests/EditMode/VillageSimulationTests.cs): 1분 단위 진행과 저장 복원 일괄 진행이 3일차 15:00까지 같은 이벤트 목록과 저장 상태를 만드는지([L222](../Source/Assets/Tests/EditMode/VillageSimulationTests.cs#L222)), 취소된 작업을 교체하고 복원해도 이전 작업이 완료되지 않는지([L249](../Source/Assets/Tests/EditMode/VillageSimulationTests.cs#L249))
- [VillageSimulationLodTests.cs](../Source/Assets/Tests/PlayMode/VillageSimulationLodTests.cs): 근거리 주민([L27](../Source/Assets/Tests/PlayMode/VillageSimulationLodTests.cs#L27)), 원거리 이동 후 저장/재시작([L33](../Source/Assets/Tests/PlayMode/VillageSimulationLodTests.cs#L33)), 월드 씬 언로드 후 복귀([L39](../Source/Assets/Tests/PlayMode/VillageSimulationLodTests.cs#L39))에서 생산과 거래 결과가 기준 시뮬레이션과 같은지
