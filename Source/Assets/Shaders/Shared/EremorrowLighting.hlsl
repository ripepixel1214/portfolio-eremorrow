#ifndef EREMORROW_LIGHTING_INCLUDED
#define EREMORROW_LIGHTING_INCLUDED

// 월드와 스프라이트가 동일한 조명 규칙을 사용
half3 QuantizeColor(half3 color, half steps)
{
    if (steps < 2.0h)
        return color;

    return floor(saturate(color) * (steps - 1.0h) + 0.5h) / (steps - 1.0h);
}

half ApplyMainLightBands(half diffuseFactor)
{
    if (_LightingSteps < 2.0h || _BandingStrength <= 0.0h)
        return diffuseFactor;

    half quantizedFactor = floor(saturate(diffuseFactor) * (_LightingSteps - 1.0h) + 0.5h)
        / (_LightingSteps - 1.0h);
    return lerp(diffuseFactor, quantizedFactor, _BandingStrength);
}

half3 CalculateStylizedMainLight(
    BRDFData brdfData,
    BRDFData brdfDataClearCoat,
    Light mainLight,
    half3 normalWS,
    half3 viewDirectionWS,
    half clearCoatMask,
    bool specularHighlightsOff,
    out half3 smoothSpecular)
{
    half3 smoothLighting = LightingPhysicallyBased(
        brdfData,
        brdfDataClearCoat,
        mainLight,
        normalWS,
        viewDirectionWS,
        clearCoatMask,
        specularHighlightsOff);

    half NdotL = saturate(dot(normalWS, mainLight.direction));
    half unshadowedDiffuseFactor = NdotL * mainLight.distanceAttenuation;
    half smoothDiffuseFactor = unshadowedDiffuseFactor * mainLight.shadowAttenuation;
    // 거리로 옅어지는 그림자는 명암 단계를 정한 뒤 반영
    half stylizedDiffuseFactor = ApplyMainLightBands(unshadowedDiffuseFactor) * mainLight.shadowAttenuation;

    half3 smoothDiffuse = brdfData.diffuse * mainLight.color * smoothDiffuseFactor;
    half shadowTintWeight = _LightingSteps < 2.0h
        ? 0.0h
        : saturate(1.0h - stylizedDiffuseFactor) * _ShadowTintStrength * _BandingStrength;
    half3 stylizedLightColor = mainLight.color * lerp(1.0h.xxx, _ShadowTint.rgb, shadowTintWeight);
    half3 stylizedDiffuse = brdfData.diffuse * stylizedLightColor * stylizedDiffuseFactor;

    smoothSpecular = max(smoothLighting - smoothDiffuse, 0.0h);
    return smoothSpecular + stylizedDiffuse;
}

// 캐릭터의 재질 표현에 이미 계산한 Main Light만 전달해 그림자 중복 샘플링 방지
struct MainLightParts
{
    half3 direction;
    half3 radiance;
    half3 diffuse;
    half3 specular;
};

half4 MasterSurfacePBR(InputData inputData, SurfaceData surfaceData, out MainLightParts parts)
{
    parts = (MainLightParts)0;
    #if defined(_SPECULARHIGHLIGHTS_OFF)
        bool specularHighlightsOff = true;
    #else
        bool specularHighlightsOff = false;
    #endif

    BRDFData brdfData;
    InitializeBRDFData(surfaceData, brdfData);

    BRDFData brdfDataClearCoat = CreateClearCoatBRDFData(surfaceData, brdfData);
    half4 shadowMask = CalculateShadowMask(inputData);
    AmbientOcclusionFactor aoFactor = CreateAmbientOcclusionFactor(inputData, surfaceData);
    uint meshRenderingLayers = GetMeshRenderingLayer();
    Light mainLight = GetMainLight(inputData, shadowMask, aoFactor);

    MixRealtimeAndBakedGI(mainLight, inputData.normalWS, inputData.bakedGI);

    LightingData lightingData = CreateLightingData(inputData, surfaceData);
    lightingData.giColor = GlobalIllumination(
        brdfData,
        brdfDataClearCoat,
        surfaceData.clearCoatMask,
        inputData.bakedGI,
        aoFactor.indirectAmbientOcclusion,
        inputData.positionWS,
        inputData.normalWS,
        inputData.viewDirectionWS,
        inputData.normalizedScreenSpaceUV);

    #ifdef _LIGHT_LAYERS
    if (IsMatchingLightLayer(mainLight.layerMask, meshRenderingLayers))
    #endif
    {
        lightingData.mainLightColor = CalculateStylizedMainLight(
            brdfData,
            brdfDataClearCoat,
            mainLight,
            inputData.normalWS,
            inputData.viewDirectionWS,
            surfaceData.clearCoatMask,
            specularHighlightsOff,
            parts.specular);
        parts.direction = mainLight.direction;
        parts.radiance = mainLight.color * mainLight.distanceAttenuation * mainLight.shadowAttenuation;
        parts.diffuse = max(0.0h.xxx, lightingData.mainLightColor - parts.specular);
    }

    #if defined(_ADDITIONAL_LIGHTS)
        uint pixelLightCount = GetAdditionalLightsCount();

        #if USE_CLUSTER_LIGHT_LOOP
        [loop]
        for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
        {
            CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
            Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);

            #ifdef _LIGHT_LAYERS
            if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
            #endif
            {
                lightingData.additionalLightsColor += LightingPhysicallyBased(
                    brdfData,
                    brdfDataClearCoat,
                    light,
                    inputData.normalWS,
                    inputData.viewDirectionWS,
                    surfaceData.clearCoatMask,
                    specularHighlightsOff);
            }
        }
        #endif

        LIGHT_LOOP_BEGIN(pixelLightCount)
            Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);

            #ifdef _LIGHT_LAYERS
            if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
            #endif
            {
                lightingData.additionalLightsColor += LightingPhysicallyBased(
                    brdfData,
                    brdfDataClearCoat,
                    light,
                    inputData.normalWS,
                    inputData.viewDirectionWS,
                    surfaceData.clearCoatMask,
                    specularHighlightsOff);
            }
        LIGHT_LOOP_END
    #endif

    #if defined(_ADDITIONAL_LIGHTS_VERTEX)
        lightingData.vertexLightingColor += inputData.vertexLighting * brdfData.diffuse;
    #endif

    #if REAL_IS_HALF
        return min(CalculateFinalColor(lightingData, surfaceData.alpha), HALF_MAX);
    #else
        return CalculateFinalColor(lightingData, surfaceData.alpha);
    #endif
}

half4 MasterSurfacePBR(InputData inputData, SurfaceData surfaceData)
{
    MainLightParts unused;
    return MasterSurfacePBR(inputData, surfaceData, unused);
}


#endif

