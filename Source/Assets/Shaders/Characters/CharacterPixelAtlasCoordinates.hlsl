#ifndef EREMORROW_CHARACTER_PIXEL_ATLAS_COORDINATES
#define EREMORROW_CHARACTER_PIXEL_ATLAS_COORDINATES

float2 CharacterAtlasClipXY(float2 atlasUV)
{
    float2 clipXY = atlasUV * 2.0 - 1.0;
#if UNITY_UV_STARTS_AT_TOP
    clipXY.y = -clipXY.y;
#endif
    return clipXY;
}

float2 CharacterAtlasSampleUV(float2 uv, float4 region, float2 texelSize)
{
    if (region.x >= 1.0)
        return uv;

    // 포인트 샘플링이 타일 경계에서 이웃 캐릭터를 읽는 것을 방지
    float2 halfTexel = abs(texelSize) * 0.5;
    return clamp(uv * region.xy + region.zw, region.zw + halfTexel, region.zw + region.xy - halfTexel);
}

#endif
