Shader "Eremorrow/Characters/Sprite 3D Lit"
{
    Properties
    {
        [PerRendererData] [MainTexture] _MainTex("Sprite Texture", 2D) = "white" {}
        [PerRendererData] [Normal] _NormalMap("Secondary Normal Map", 2D) = "bump" {}
        [MainColor] _Color("Tint", Color) = (1,1,1,1)
        _NormalScale("Normal Strength", Range(0,1)) = 1
        _Cutoff("Alpha Cutoff", Range(0.01,1)) = 0.5
        _Smoothness("Smoothness", Range(0,0.55)) = 0
        _Metallic("Metallic", Range(0,0.5)) = 0
        _AlbedoSteps("Albedo Steps", Range(0,32)) = 0
        _LightingSteps("Lighting Steps", Range(0,16)) = 4
        _BandingStrength("Lighting Banding Strength", Range(0,1)) = 0.75
        _ShadowTint("Shadow Tint", Color) = (0.85,0.9,1,1)
        _ShadowTintStrength("Shadow Tint Strength", Range(0,1)) = 0.15
        [ToggleOff(_RECEIVE_SHADOWS_OFF)] _ReceiveShadows("Receive Shadows", Float) = 1
        [HideInInspector] _RendererColor("Renderer Color", Color) = (1,1,1,1)
        [HideInInspector] _RealtimePixel("Realtime Pixel", Float) = 0
        [HideInInspector] _HasMaterialMask("Material IDs", Float) = 0
        [HideInInspector] _PixelAtlasUV("Capture Atlas UV", Vector) = (1,1,0,0)
        [IntRange] _OutlineWidth("Realtime Outline Width (px)", Range(0,3)) = 0
        _OutlineBrightness("Realtime Outline Brightness", Range(0,1)) = 0.30
        _ReadabilityFloor("Character fill night and day", Vector) = (0.22, 0.45, 0, 0)
    }
    SubShader
    {
        Tags
        {
            "RenderPipeline"="UniversalPipeline"
            "UniversalMaterialType"="Lit"
            "RenderType"="TransparentCutout"
            "Queue"="AlphaTest"
            "CanUseSpriteAtlas"="True"
            "DisableBatching"="True"
        }
        Cull Off
        ZWrite On
        ZTest LEqual

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceData.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
        #include "CharacterBillboardDepth.hlsl"
        TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
        TEXTURE2D(_NormalMap); SAMPLER(sampler_NormalMap);
        #include "CharacterPixelAtlasCoordinates.hlsl"
        float _EremorrowRainStrength;
        CBUFFER_START(UnityPerMaterial)
            half4 _Color;
            half4 _ShadowTint;
            half _NormalScale;
            half _Cutoff;
            half _Smoothness;
            half _Metallic;
            half _AlbedoSteps;
            half _LightingSteps;
            half _BandingStrength;
            half _ShadowTintStrength;
            half _ReceiveShadows;
            half _RealtimePixel;
            half _HasMaterialMask;
            float4 _PixelAtlasUV;
            float4 _MainTex_TexelSize;
            half _OutlineWidth;
            half _OutlineBrightness;
            half4 _ReadabilityFloor;
        CBUFFER_END
            half _HarborCharacterFill;
            half _WillowferryPathFill;
        #include "../Shared/EremorrowLighting.hlsl"

        struct Attributes
        {
            float3 positionOS : POSITION;
            float2 uv : TEXCOORD0;
            half4 color : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };
        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            float3 positionWS : TEXCOORD1;
            half3 rightWS : TEXCOORD2;
            half3 upWS : TEXCOORD3;
            half3 frontWS : TEXCOORD4;
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
            float4 shadowCoord : TEXCOORD5;
            #endif
            half4 fogAndVertexLight : TEXCOORD6;
            half4 color : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };
        Varyings SpriteVertex(Attributes input)
        {
            Varyings output = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, output);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            float2 flip = _RealtimePixel > 0.5h ? float2(1, 1) : unity_SpriteProps.xy;
            VertexPositionInputs positions = GetVertexPositionInputs(UnityFlipSprite(input.positionOS, flip));
            output.positionCS = CharacterBillboardDepth(positions.positionWS, positions.positionCS);
            output.positionWS = positions.positionWS;
            output.uv = input.uv;
            output.color = _RealtimePixel > 0.5h ? _Color : input.color * _Color * unity_SpriteColor;
            // 캡처 카메라 방향의 +Z 노멀을 스프라이트 앞면인 로컬 -Z에 대응
            output.rightWS = TransformObjectToWorldDir(float3(flip.x,0,0));
            output.upWS = TransformObjectToWorldDir(float3(0,flip.y,0));
            output.frontWS = TransformObjectToWorldNormal(float3(0,0,-1));
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
            output.shadowCoord = GetShadowCoord(positions);
            #endif
            output.fogAndVertexLight = half4(ComputeFogFactor(positions.positionCS.z), VertexLighting(positions.positionWS, output.frontWS));
            return output;
        }
        half4 SpriteColor(Varyings input)
        {
            float2 uv = CharacterAtlasSampleUV(input.uv, _PixelAtlasUV, _MainTex_TexelSize.xy);
            half4 color = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv) * input.color;
            clip(color.a - _Cutoff);
            return color;
        }
        // 단일 색 텍스처에서 높이와 색으로 머리카락, 천, 가죽의 반응을 연속적으로 근사
        half3 SurfaceWeights(half3 rgb, half height)
        {
            half value = max(rgb.r, max(rgb.g, rgb.b));
            half chroma = (value - min(rgb.r, min(rgb.g, rgb.b))) / max(value, .01h);
            half dark = (1.0h - smoothstep(.26h, .65h, value)) * smoothstep(.012h, .056h, value);
            half crown = smoothstep(.61h, .70h, height);
            half cloth = (1.0h - smoothstep(.33h, .62h, chroma)) * smoothstep(.22h, .58h, value);
            half leather = smoothstep(.025h, .15h, rgb.r - rgb.b) * dark * (1.0h - smoothstep(.52h, .61h, height));
            return half3(crown * dark, cloth, leather);
        }
        half3 SpriteNormal(Varyings input, half3 rgb, out half3 weights, out half metal, out half id)
        {
            float2 uv = CharacterAtlasSampleUV(input.uv, _PixelAtlasUV, _MainTex_TexelSize.xy);
            half4 packed = SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv);
            // 피부 1, 머리카락 2, 천 3, 가죽 4, 금속 5. 미지정 장비는 기존 응답 유지
            id = _HasMaterialMask > .5h ? round(packed.a * 255.0h) : 255.0h;
            weights = id >= 1 && id <= 5
                ? 1.0h - saturate(abs(id - half3(2, 3, 4)))
                : SurfaceWeights(rgb, input.uv.y);
            metal = id == 5 ? 1.0h : 0.0h;
            // 캡처의 XY에서 임포트된 노멀맵과 같은 양의 Z 복원
            half relief = saturate(_NormalScale * (1.0h + dot(weights, half3(2.65h, 2.1h, 2.6h)) + 2.4h * metal));
            half3 normalTS = _RealtimePixel > 0.5h
                ? UnpackNormalMapRGorAG(half4(packed.rg, 1.0h, 1.0h), relief)
                : UnpackNormalScale(packed, _NormalScale);
            // 텍스처는 뒤집지 않고 표면 방향만 반전된 메시 기준으로 보정
            return NormalizeNormalPerPixel(normalTS.x * input.rightWS + normalTS.y * input.upWS + normalTS.z * input.frontWS);
        }
        half3 PixelMainLightDelta(MainLightParts sun, InputData lighting, half3 up, half3 albedo,
            half id, half rain)
        {
            // Diffuse 단계 사이에 짧은 전이를 두고 Indirect Light와 그림자 농도는 유지
            half facing = saturate(dot(lighting.normalWS, sun.direction));
            half lightBand = smoothstep(.32h, .47h, facing) + smoothstep(.68h, .82h, facing);
            half contrast = id == 3 ? .075h : .14h;
            half3 delta = sun.diffuse * ((lightBand - 1.0h) * contrast);
            #if !defined(_SPECULARHIGHLIGHTS_OFF)
            half3 h = SafeNormalize(lighting.viewDirectionWS + sun.direction);
            // 캡처 노멀의 완만한 기울기에 맞춰 반사 중심을 시선 쪽으로 보정
            half3 reflectionAxis = SafeNormalize(lerp(lighting.viewDirectionWS, h, .67h));
            half alignment = saturate(dot(lighting.normalWS, reflectionAxis));
            half3 tint = albedo / max(.10h, max(albedo.r, max(albedo.g, albedo.b)));
            half3 shine;
            if (id == 2)
            {
                // 머리카락의 밝은 띠는 화면 좌표 대신 머리 곡면과 빛의 방향을 따라 이동
                half slope = dot(lighting.normalWS - reflectionAxis, up);
                half ribbon = (1.0h - smoothstep(.04h, .145h, abs(slope))) * smoothstep(.84h, .972h, alignment);
                shine = lerp(tint, half3(1,.91,.84), .54h) * (.009h + .067h * ribbon);
            }
            else if (id == 3)
            {
                shine = lerp(tint, 1.0h.xxx, .2h) * (.009h * smoothstep(.68h, .94h, alignment));
            }
            else if (id == 4)
            {
                shine = lerp(tint, half3(1,.91,.79), .5h) * (.041h * smoothstep(.945h, .995h, alignment));
            }
            else
            {
                half edge = smoothstep(.89h, .97h, alignment);
                half core = smoothstep(.977h, .998h, alignment);
                shine = lerp(tint, 1.0h.xxx, .64h) * (.085h * edge + .23h * core);
            }
            // 짙은 윤곽선까지 Specular가 번지지 않도록 바탕 명도에 따라 감쇠
            shine *= smoothstep(.008h, .062h, Luminance(albedo));
            half strength = .78h - .22h * rain;
            delta += (sun.radiance * facing * shine - sun.specular) * strength;
            #endif
            return delta;
        }

        half4 SpriteFragment(Varyings input) : SV_Target
        {
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            half4 baseColor = SpriteColor(input);
            SurfaceData surface = (SurfaceData)0;
            surface.albedo = QuantizeColor(baseColor.rgb, _AlbedoSteps);
            surface.metallic = _Metallic;
            surface.smoothness = _Smoothness;
            surface.occlusion = 1;
            surface.alpha = 1;
            InputData lighting = (InputData)0;
            lighting.positionWS = input.positionWS;
            lighting.positionCS = input.positionCS;
            half3 weights;
            half metal;
            half id;
            lighting.normalWS = SpriteNormal(input, baseColor.rgb, weights, metal, id);
            if (_RealtimePixel < .5h)
                weights = 0.0h.xxx;
            surface.metallic = lerp(surface.metallic, .48h, metal);
            surface.smoothness = lerp(surface.smoothness, .46h, metal);
            surface.smoothness = lerp(surface.smoothness, .235h, weights.x);
            surface.smoothness = lerp(surface.smoothness, .16h, weights.z);
            surface.smoothness *= 1.0h - .75h * weights.y;
            half rain = saturate(_EremorrowRainStrength) * step(.5h, _RealtimePixel);
            half exposed = smoothstep(.1h, .85h, lighting.normalWS.y);
            surface.smoothness = lerp(surface.smoothness, .44h, rain * exposed * .55h);
            surface.albedo *= 1.0h - rain * (.075h + .065h * exposed);
            lighting.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
            lighting.shadowCoord = input.shadowCoord;
            #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
            // 픽셀마다 캐스케이드를 선택해 서로 다른 타일의 좌표가 섞이지 않게 함
            lighting.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
            #endif
            lighting.fogCoord = input.fogAndVertexLight.x;
            lighting.vertexLighting = input.fogAndVertexLight.yzw;
            lighting.bakedGI = SampleSH(lighting.normalWS);
            lighting.shadowMask = unity_ProbesOcclusion;
            lighting.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
            MainLightParts sun;
            half4 result = MasterSurfacePBR(lighting, surface, sun);
            if (_RealtimePixel > 0.5h)
            {
                if (id >= 2 && id <= 5)
                    result.rgb += PixelMainLightDelta(sun, lighting, input.upWS, surface.albedo, id, rain);
                // 실제 조명이 기준 명도에 못 미치는 픽셀에만 Indirect Light를 보충
                half sky = Luminance(max(0.0h.xxx, SampleSH(half3(0, 1, 0))));
                half day = smoothstep(0.08h, 0.26h, sky);
                // 넓은 명암 덩어리를 유지하면서 하체에는 지면색, 위쪽 면에는 하늘빛 반영
                half lower = 1.0h - smoothstep(.10h, .52h, input.uv.y);
                half3 groundTint = lerp(half3(1,.78,.52), half3(.49,.84,1), saturate(_HarborCharacterFill));
                half3 ambient = max(0.0h.xxx, lighting.bakedGI);
                half3 fill = groundTint * lower * (.18h + .16h * saturate(-lighting.normalWS.y));
                fill += half3(.70,.86,1) * exposed * (.15h + .22h * rain);
                result.rgb += surface.albedo * min(ambient, 1.0h.xxx) * fill;
                result.rgb *= 1.0h - lower * .16h;
                // 밝은 포장면에서는 중간톤을 유지하고 직사광의 흰 면만 완만하게 압축
                half peak = max(result.r, max(result.g, result.b));
                result.rgb *= rcp(1.0h + max(0.0h, peak - .54h) * .32h);
                half3 bouncedColor = lerp(half3(0.72h, 0.84h, 1.0h), half3(0.91h, 0.94h, 1.0h), day);
                half2 floor = _ReadabilityFloor.xy + half2(0.080h, 0.059h) * saturate(_HarborCharacterFill);
                floor.x += 0.19h * saturate(_WillowferryPathFill);
                half3 bouncedLight = surface.albedo * bouncedColor * lerp(floor.x, floor.y, day);
                half floorY = Luminance(bouncedLight);
                half missing = saturate((floorY - Luminance(result.rgb)) / max(floorY, 0.0001h));
                result.rgb += bouncedLight * missing;
            }
            result.rgb = MixFog(result.rgb, lighting.fogCoord);
            return result;
        }
        half4 SpriteDepth(Varyings input) : SV_Target
        {
            SpriteColor(input);
            return input.positionCS.z;
        }
        half4 SpriteDepthNormals(Varyings input) : SV_Target
        {
            half4 baseColor = SpriteColor(input);
            half3 weights;
            half metal;
            half id;
            half3 normalWS = SpriteNormal(input, baseColor.rgb, weights, metal, id);
            #if defined(_GBUFFER_NORMALS_OCT)
                float2 oct = PackNormalOctQuadEncode(normalWS);
                return half4(PackFloat2To888(saturate(oct * 0.5 + 0.5)), 0);
            #else
                return half4(normalWS, 0);
            #endif
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex SpriteVertex
            #pragma fragment SpriteFragment
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex SpriteVertex
            #pragma fragment SpriteDepth
            #pragma multi_compile_instancing
            ENDHLSL
        }
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormalsOnly" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex SpriteVertex
            #pragma fragment SpriteDepthNormals
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile_instancing
            ENDHLSL
        }
        Pass
        {
            Name "RealtimePixelOutline"
            Tags { "LightMode"="RealtimePixelOutline" }
            ZWrite Off
            ZTest Always
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex OutlineVertex
            #pragma fragment OutlineFragment
            #include "RealtimePixelOutlinePass.hlsl"
            ENDHLSL
        }
        Pass
        {
            Name "RealtimePixelAreaResolve"
            Tags { "LightMode"="RealtimePixelAreaResolve" }
            Cull Off
            ZWrite Off
            ZTest Always
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex AreaVertex
            #pragma fragment AreaFragment

            TEXTURE2D(_PixelCaptureColor);
            TEXTURE2D(_PixelCaptureNormal);

            struct AreaTargets
            {
                half4 color : SV_Target0;
                half4 normal : SV_Target1;
            };

            float4 AreaVertex(uint vertexId : SV_VertexID) : SV_POSITION
            {
                return GetFullScreenTriangleVertexPosition(vertexId);
            }

            AreaTargets AreaFragment(float4 positionCS : SV_POSITION)
            {
                int2 origin = int2(positionCS.xy) * 2;
                float3 rgb = 0.0;
                float3 normal = 0.0;
                float coverage = 0.0;
                float4 ids = -1.0;
                [unroll]
                for (int y = 0; y < 2; ++y)
                {
                    [unroll]
                    for (int x = 0; x < 2; ++x)
                    {
                        int2 pixel = origin + int2(x, y);
                        float4 color = LOAD_TEXTURE2D(_PixelCaptureColor, pixel);
                        float4 packedNormal = LOAD_TEXTURE2D(_PixelCaptureNormal, pixel);
                        ids[y * 2 + x] = color.a >= .5 ? packedNormal.a : -1.0;
                        rgb += color.rgb * color.a;
                        normal += (packedNormal.xyz * 2.0 - 1.0) * color.a;
                        coverage += color.a;
                    }
                }

                // 네 샘플 중 두 개가 채워졌으면 50% 알파 컷을 통과한다.
                float mask = step(2.0, coverage);
                AreaTargets output;
                output.color = half4(rgb * (mask / max(1.0, coverage)), mask);
                float lengthSquared = dot(normal, normal);
                normal = lengthSquared > 1e-6 ? normal * rsqrt(lengthSquared) : float3(0.0, 0.0, 1.0);
                // 2×2 축소 시 재질 번호를 평균내지 않고 유효 표본의 최빈값을 선택
                float winner = 1.0;
                float best = 0.0;
                if (_HasMaterialMask > .5h)
                {
                    [unroll]
                    for (int i = 0; i < 4; ++i)
                    {
                        float votes = dot(1.0 - step(.001, abs(ids - ids[i])), float4(1,1,1,1));
                        if (ids[i] >= 0.0 && votes > best)
                        {
                            best = votes;
                            winner = ids[i];
                        }
                    }
                }
                output.normal = half4((normal * 0.5 + 0.5) * mask, mask * winner);
                return output;
            }
            ENDHLSL
        }

    }
    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
