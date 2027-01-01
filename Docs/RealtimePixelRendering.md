# 실시간 픽셀 렌더링과 공용 아틀라스

[프로젝트](../README.md) / [전체 코드](CodeIndex.md)

## 런타임 MRT 캡처

미리 뽑아 둔 스프라이트 시트는 의상이나 애니메이션을 고칠 때마다 3D 모델을 다시 렌더링해야 했습니다. 그래서 3D 캐릭터를 런타임에 캡처해 셰이더로 픽셀화하고, 원본 클립만 바꿔도 바로 반영되게 바꿨습니다.

[CharacterPixelCaptureFeature.cs](../Source/Assets/Scripts/Unity/Characters/CharacterPixelCaptureFeature.cs#L72)는 URP RenderGraph의 `AddRasterRenderPass`([L87](../Source/Assets/Scripts/Unity/Characters/CharacterPixelCaptureFeature.cs#L87))로 MRT 패스를 등록합니다. 전용 Orthographic 카메라로 캐릭터를 한 번만 그리면서 Color(`SV_Target0`)와 Normal(`SV_Target1`)을 함께 기록하고, `static` 렌더 람다([L100](../Source/Assets/Scripts/Unity/Characters/CharacterPixelCaptureFeature.cs#L100))를 써서 클로저 할당을 피합니다.

[CharacterPixelCaptureMRT.shader](../Source/Assets/Shaders/Characters/CharacterPixelCaptureMRT.shader#L57)는 스프라이트 앞면 방향에 맞춰 뷰 공간 노멀의 Z 부호를 뒤집어 기록하고([L71](../Source/Assets/Shaders/Characters/CharacterPixelCaptureMRT.shader#L71)), 노멀 알파 채널에 재질 마스크 번호를 같이 넣습니다([L92](../Source/Assets/Shaders/Characters/CharacterPixelCaptureMRT.shader#L92)).

## 축소 경로와 3D 조명

- **128×128 축소 경로:** [Sprite3DLit.shader](../Source/Assets/Shaders/Characters/Sprite3DLit.shader#L357)의 `RealtimePixelAreaResolve` 패스(`AreaFragment` [L381](../Source/Assets/Shaders/Characters/Sprite3DLit.shader#L381))는 128×128 개별 캡처에서 `areaResolveAt128` 옵션이 켜졌을 때(`RealtimePixelCharacterView.cs` [L972](../Source/Assets/Scripts/Unity/Characters/RealtimePixelCharacterView.cs#L972)) 256×256 캡처 결과를 2×2 Box Filter로 줄입니다. 네 샘플 중 두 개 이상 채워진 픽셀만 남겨(`step(2.0, coverage)`) 실루엣을 또렷하게 두고, 재질 번호는 평균내지 않고 유효한 픽셀 중 가장 많이 나온 값을 씁니다. 256×256 공용 아틀라스 경로는 이 패스를 거치지 않습니다.
- **World Normal 조명:** [SpriteVertex](../Source/Assets/Shaders/Characters/Sprite3DLit.shader#L98)는 Billboard Quad의 로컬 축(`rightWS`, `upWS`, `frontWS`)을 월드 좌표로 넘깁니다. [SpriteNormal](../Source/Assets/Shaders/Characters/Sprite3DLit.shader#L138)의 실시간 경로(`_RealtimePixel > 0.5h`)는 RG 채널에서 양의 Z를 복원(`UnpackNormalMapRGorAG`)한 뒤 World Normal로 변환합니다. [SpriteFragment](../Source/Assets/Shaders/Characters/Sprite3DLit.shader#L200)는 [EremorrowLighting.hlsl](../Source/Assets/Shaders/Shared/EremorrowLighting.hlsl#L68)의 `MasterSurfacePBR`을 불러 환경과 같은 Directional Light/Additional Light/그림자 규칙으로 캐릭터를 밝힙니다.
- **깊이 보정:** [CharacterBillboardDepth.hlsl](../Source/Assets/Shaders/Characters/CharacterBillboardDepth.hlsl#L4)은 화면에 보이는 외형은 유지하면서 발 위치의 수직면을 기준으로 깊이를 계산해 빌보드가 바닥이나 벽과 어색하게 겹치지 않게 합니다.

## 공용 아틀라스 캡처

실시간 캡처로 바꾼 뒤에는 NPC가 여럿 동시에 움직일 때 캐릭터마다 캡처 카메라를 호출하는 비용이 생겼습니다.

- **화면 안 변경 대상만 큐에 추가:** [RealtimePixelCharacterView.cs](../Source/Assets/Scripts/Unity/Characters/RealtimePixelCharacterView.cs#L313)의 `IsVisibleToGameCamera`는 프레임당 한 번 구한 카메라 Frustum으로 화면 안 캐릭터만 남깁니다. [CapturePose](../Source/Assets/Scripts/Unity/Characters/RealtimePixelCharacterView.cs#L489)는 클립, 프레임, 방향, 장비가 실제로 바뀐 경우에만 큐에 올립니다.
- **3×3 아틀라스와 확장:** 256×256 경로는 [CreateCaptureOutput](../Source/Assets/Scripts/Unity/Characters/RealtimePixelCharacterView.cs#L928)에서 [CharacterPixelAtlas.cs](../Source/Assets/Scripts/Unity/Characters/CharacterPixelAtlas.cs)에 슬롯을 빌립니다. 처음 [3×3 그리드](../Source/Assets/Scripts/Unity/Characters/CharacterPixelAtlas.cs#L15)가 차면 [TryResize](../Source/Assets/Scripts/Unity/Characters/CharacterPixelAtlas.cs#L140)로 키우고 기존 슬롯을 다시 큐에 넣습니다. [CapturePending](../Source/Assets/Scripts/Unity/Characters/CharacterPixelAtlas.cs#L212)은 대기 중인 캐릭터만 공용 캡처 카메라에 보이게 해서 1회 호출로 갱신합니다.
- **외곽선 패스 타일 보존:** [RecordOutline](../Source/Assets/Scripts/Unity/Characters/CharacterPixelAtlas.cs#L236)은 이번 프레임에 갱신한 타일 영역만 [RealtimePixelOutlinePass.hlsl](../Source/Assets/Shaders/Characters/RealtimePixelOutlinePass.hlsl#L59)로 덮어써 나머지 타일을 그대로 둡니다.
- **Texture Bleeding 방지:** 한 텍스처에 여러 캐릭터가 들어가므로 Point 샘플링 때 옆 타일 픽셀이 읽힐 수 있습니다. [CharacterPixelAtlasCoordinates.hlsl](../Source/Assets/Shaders/Characters/CharacterPixelAtlasCoordinates.hlsl#L13)에서 Half-Texel UV 클램핑으로 각 타일 가장자리 픽셀 중심 안쪽만 샘플링합니다([L19](../Source/Assets/Shaders/Characters/CharacterPixelAtlasCoordinates.hlsl#L19)).

## 성능 비교

같은 장면에서 NPC 9명이 동시에 포즈를 갱신할 때 개별 캡처와 공용 아틀라스를 비교했습니다.

| 지표 | 개별 캡처 | 공용 아틀라스 |
| --- | ---: | ---: |
| 동시 갱신 카메라 요청 | 9회 | 1회 |
| 프레임 간격 (상위 5%) | 38.27 ms | 27.48 ms |
| 전체 CPU 시간 (상위 5%) | 33.52 ms | 25.25 ms |

Unity Editor Play(PC 품질) 환경에서 측정한 수치이며, 빌드 환경에서는 차이가 날 수 있습니다.
