Shader "Hidden/Eremorrow/Characters/Pixel Capture MRT"
{
    Properties
    {
        [MainTexture] _MainTex("Base Texture", 2D) = "white" {}
        [NoScaleOffset] _MaterialMask("Material IDs", 2D) = "white" {}
        _NormalLightingSteps("Normal Lighting Steps", Float) = 4
        [HideInInspector] _PixelAtlasUV("Capture Atlas UV", Vector) = (1,1,0,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "CharacterPixelMRT"
            Tags { "LightMode"="CharacterPixelMRT" }
            Cull Back
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex CaptureVertex
            #pragma fragment CaptureFragment
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            #include "CharacterPixelAtlasCoordinates.hlsl"

            sampler2D _MainTex;
            sampler2D _MaterialMask;
            float4 _MainTex_ST;
            float _NormalLightingSteps;
            float4 _PixelAtlasUV;

            struct Attributes
            {
                float4 position : POSITION;
                float2 uv : TEXCOORD0;
                float3 normal : NORMAL;
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_FOG_COORDS(1)
                float3 normal : TEXCOORD2;
                float2 captureClip : TEXCOORD3;
            };

            struct CaptureTargets
            {
                fixed4 color : SV_Target0;
                fixed4 normal : SV_Target1;
            };

            Varyings CaptureVertex(Attributes input)
            {
                Varyings output;
                output.position = UnityObjectToClipPos(input.position);
                output.captureClip = output.position.xy / output.position.w;
                if (_PixelAtlasUV.x < 1.0)
                {
                    float2 center = CharacterAtlasClipXY(_PixelAtlasUV.zw + _PixelAtlasUV.xy * 0.5);
                    output.position.xy = output.position.xy * _PixelAtlasUV.xy + center * output.position.w;
                }
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                UNITY_TRANSFER_FOG(output, output.position);
                // 스프라이트 앞면 기준에 맞춰 뷰 공간 노멀 부호와 명암 단계를 유지
                float3 viewNormal = normalize(mul((float3x3)UNITY_MATRIX_IT_MV, input.normal));
                output.normal = normalize(float3(viewNormal.x, viewNormal.y, -viewNormal.z));
                return output;
            }

            CaptureTargets CaptureFragment(Varyings input)
            {
                if (_PixelAtlasUV.x < 1.0)
                    clip(1.0 - abs(input.captureClip));

                CaptureTargets output;
                fixed4 color = tex2D(_MainTex, input.uv);
                UNITY_APPLY_FOG(input.fogCoord, color);
                output.color = color;
                float3 encodedNormal = input.normal * 0.5 + 0.5;
                float steps = max(1.0, _NormalLightingSteps);
                if (steps > 1.0)
                {
                    encodedNormal = round(encodedNormal * (steps - 1.0)) / (steps - 1.0);
                    encodedNormal = normalize(encodedNormal * 2.0 - 1.0) * 0.5 + 0.5;
                }
                // 노멀 알파에 원본 UV의 재질 번호를 저장하고 흰색은 미지정으로 유지
                output.normal = half4(encodedNormal, tex2D(_MaterialMask, input.uv).r);
                return output;
            }
            ENDCG
        }
    }
    Fallback Off
}
