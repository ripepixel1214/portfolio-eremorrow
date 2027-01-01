# 전체 코드 목록

[프로젝트](../README.md) / [소스 출처](SourceMap.md)

시뮬레이션과 LOD는 [World Simulation과 LOD](WorldSimulation.md), MRT 캡처와 아틀라스는 [실시간 픽셀 렌더링과 공용 아틀라스](RealtimePixelRendering.md)에서 설명과 함께 볼 수 있습니다.

## World Simulation과 LOD

- [Assets/Scripts/Core/Eremorrow.Core.asmdef](../Source/Assets/Scripts/Core/Eremorrow.Core.asmdef)
- [Assets/Scripts/Core/Application/World/WorldClock.cs](../Source/Assets/Scripts/Core/Application/World/WorldClock.cs)
- [Assets/Scripts/Core/Application/World/WorldEventQueue.cs](../Source/Assets/Scripts/Core/Application/World/WorldEventQueue.cs)
- [Assets/Scripts/Core/Application/World/WorldSimulation.cs](../Source/Assets/Scripts/Core/Application/World/WorldSimulation.cs)
- [Assets/Scripts/Core/Application/World/ResidentSimulationLod.cs](../Source/Assets/Scripts/Core/Application/World/ResidentSimulationLod.cs)
- [Assets/Scripts/Core/Application/World/Residents/ResidentIdentity.cs](../Source/Assets/Scripts/Core/Application/World/Residents/ResidentIdentity.cs)
- [Assets/Scripts/Core/Application/World/Residents/ResidentRegistry.cs](../Source/Assets/Scripts/Core/Application/World/Residents/ResidentRegistry.cs)
- [Assets/Scripts/Core/Application/World/Residents/ResidentActivitySystem.cs](../Source/Assets/Scripts/Core/Application/World/Residents/ResidentActivitySystem.cs)
- [Assets/Scripts/Unity/World/WorldStoryView.RegionalResidents.cs](../Source/Assets/Scripts/Unity/World/WorldStoryView.RegionalResidents.cs)

## 실시간 픽셀 렌더링과 공용 아틀라스

- [Assets/Scripts/Unity/Characters/CharacterPixelCaptureFeature.cs](../Source/Assets/Scripts/Unity/Characters/CharacterPixelCaptureFeature.cs)
- [Assets/Scripts/Unity/Characters/CharacterPixelAtlas.cs](../Source/Assets/Scripts/Unity/Characters/CharacterPixelAtlas.cs)
- [Assets/Scripts/Unity/Characters/RealtimePixelCharacterView.cs](../Source/Assets/Scripts/Unity/Characters/RealtimePixelCharacterView.cs)
- [Assets/Scripts/Unity/Characters/CameraFacingBillboard.cs](../Source/Assets/Scripts/Unity/Characters/CameraFacingBillboard.cs)

## 셰이더

- [Assets/Shaders/Characters/CharacterPixelCaptureMRT.shader](../Source/Assets/Shaders/Characters/CharacterPixelCaptureMRT.shader)
- [Assets/Shaders/Characters/Sprite3DLit.shader](../Source/Assets/Shaders/Characters/Sprite3DLit.shader)
- [Assets/Shaders/Characters/CharacterPixelAtlasCoordinates.hlsl](../Source/Assets/Shaders/Characters/CharacterPixelAtlasCoordinates.hlsl)
- [Assets/Shaders/Characters/CharacterBillboardDepth.hlsl](../Source/Assets/Shaders/Characters/CharacterBillboardDepth.hlsl)
- [Assets/Shaders/Characters/RealtimePixelOutlinePass.hlsl](../Source/Assets/Shaders/Characters/RealtimePixelOutlinePass.hlsl)
- [Assets/Shaders/Shared/EremorrowLighting.hlsl](../Source/Assets/Shaders/Shared/EremorrowLighting.hlsl)

## 테스트

- [Assets/Tests/EditMode/CoreAssemblyBoundaryTests.cs](../Source/Assets/Tests/EditMode/CoreAssemblyBoundaryTests.cs)
- [Assets/Tests/EditMode/ResidentSimulationLodTests.cs](../Source/Assets/Tests/EditMode/ResidentSimulationLodTests.cs)
- [Assets/Tests/EditMode/VillageSimulationTests.cs](../Source/Assets/Tests/EditMode/VillageSimulationTests.cs)
- [Assets/Tests/PlayMode/VillageSimulationLodTests.cs](../Source/Assets/Tests/PlayMode/VillageSimulationLodTests.cs)
