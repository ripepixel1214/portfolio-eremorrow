#ifndef EREMORROW_CHARACTER_BILLBOARD_DEPTH_INCLUDED
#define EREMORROW_CHARACTER_BILLBOARD_DEPTH_INCLUDED

float4 CharacterBillboardDepth(float3 positionWS, float4 positionCS)
{
    // 화면에 투영한 외형은 유지하고 발 위치의 수직면에서 깊이만 계산
    float3 originWS = TransformObjectToWorld(float3(0, 0, 0));
    float2 planeNormal = GetViewForwardDir().xz;
    float3 toCamera = GetWorldSpaceViewDir(positionWS);
    float divisor = dot(toCamera.xz, planeNormal);
    if (abs(divisor) < 0.0001)
        return positionCS;

    float distanceAlongRay = dot((originWS - positionWS).xz, planeNormal) / divisor;
    float4 planeCS = TransformWorldToHClip(positionWS + toCamera * distanceAlongRay);
    if (planeCS.w > 0.0001)
        positionCS.z = positionCS.w * planeCS.z / planeCS.w;
    return positionCS;
}

#endif
