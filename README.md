# Eremorrow

여러 지역이 이어진 오픈월드에서 농사, 제작, 거래와 마을 복구를 즐기며 NPC들과 교류하는 2.5D 생활 시뮬레이션 게임입니다.

<table align="center" width="100%">
  <tr>
    <th width="360">구분</th>
    <th width="840">내용</th>
  </tr>
  <tr>
    <td>개발</td>
    <td>2026.07~</td>
  </tr>
  <tr>
    <td>구성</td>
    <td>1인 개발</td>
  </tr>
  <tr>
    <td>환경</td>
    <td>Unity 6, C#, HLSL</td>
  </tr>
</table>

## 주요 구현

- **World Simulation:** 실내로 이동하거나 플레이어가 멀어져도 NPC 이동과 작업이 끊기지 않도록 시뮬레이션 코드를 Unity와 분리했습니다. 이벤트 큐로 도착과 완료 시점을 처리하고, 중간에 조건이 바뀌면 예약을 풀고 다음 행동을 다시 정합니다. [시뮬레이션 코드](Docs/WorldSimulation.md)
- **Simulation LOD:** 논리 상태는 계속 돌리되 화면 표시만 플레이어 거리에 따라 나눴습니다. 가까운 주민과 상호작용 중인 주민은 매 프레임 갱신하고, 먼 주민은 숨긴 채 일정 주기와 상태가 바뀔 때만 맞춥니다.
- **실시간 픽셀 렌더링:** 의상이나 애니메이션을 고칠 때마다 스프라이트 시트를 다시 뽑지 않도록, 3D 캐릭터를 런타임에 캡처해 픽셀화했습니다. URP RenderGraph MRT 패스로 Color와 Normal을 한 번에 받아 2D 픽셀 캐릭터에 3D 조명을 적용했습니다. [렌더링 파이프라인](Docs/RealtimePixelRendering.md)
- **공용 아틀라스 최적화:** NPC가 여럿 움직일 때 캐릭터마다 캡처 카메라를 돌리면 부하가 커서, 화면 안에 있고 포즈나 장비가 바뀐 캐릭터만 모아 3×3 아틀라스에 카메라 1회 호출로 갱신했습니다. [아틀라스와 성능 비교](Docs/RealtimePixelRendering.md)

## 구현 상세와 코드

<table align="center" width="100%">
  <tr>
    <th width="360">기능</th>
    <th width="840">설명</th>
  </tr>
  <tr>
    <td><a href="Docs/WorldSimulation.md">World Simulation과 LOD</a></td>
    <td>어셈블리 분리, 이벤트 큐, 예약 해제와 재결정, 거리별 화면 갱신</td>
  </tr>
  <tr>
    <td><a href="Docs/RealtimePixelRendering.md">실시간 픽셀 렌더링과 공용 아틀라스</a></td>
    <td>MRT 캡처, 128×128 축소 경로, World Normal 조명, 3×3 아틀라스와 측정 결과</td>
  </tr>
  <tr>
    <td><a href="Docs/CodeIndex.md">전체 코드 목록</a></td>
    <td>기능별 코드 파일과 테스트</td>
  </tr>
  <tr>
    <td><a href="Docs/SourceMap.md">소스 출처</a></td>
    <td>원본 커밋과 구성 안내</td>
  </tr>
</table>
