TEXTURE2D(_PixelCaptureColor);
TEXTURE2D(_PixelCaptureNormal);
float4 _PixelCaptureSize;
float4 _PixelCaptureRegion;

struct OutlineTargets
{
    half4 color : SV_Target0;
    half4 normal : SV_Target1;
};

float4 OutlineVertex(uint vertexId : SV_VertexID) : SV_POSITION
{
    if (_PixelCaptureRegion.z <= 0.0)
        return GetFullScreenTriangleVertexPosition(vertexId);

    static const float2 corners[6] = {
        float2(0, 0), float2(1, 0), float2(0, 1),
        float2(0, 1), float2(1, 0), float2(1, 1)
    };
    float2 atlasUV = (_PixelCaptureRegion.xy + corners[vertexId] * _PixelCaptureRegion.zw) / _PixelCaptureSize.xy;
    return float4(CharacterAtlasClipXY(atlasUV), UNITY_NEAR_CLIP_VALUE, 1.0);
}

half4 FindOutlineColor(int2 pixel, int2 minPixel, int2 maxPixel, half4 body, out half4 edgeNormal)
{
    edgeNormal = half4(0.5h, 0.5h, 1.0h, 1.0h);
    // 가까운 실루엣 픽셀을 우선하고 바깥 모서리의 각진 팽창을 제한
    static const int2 offsets[] =
    {
        int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1),
        int2(1, 1), int2(-1, 1), int2(1, -1), int2(-1, -1),
        int2(2, 0), int2(-2, 0), int2(0, 2), int2(0, -2),
        int2(2, 1), int2(2, -1), int2(-2, 1), int2(-2, -1),
        int2(1, 2), int2(-1, 2), int2(1, -2), int2(-1, -2),
        int2(3, 0), int2(-3, 0), int2(0, 3), int2(0, -3)
    };
    const bool emphasized = _OutlineWidth >= 3.0h;
    const int count = emphasized ? 24 : _OutlineWidth >= 2.0h ? 12 : _OutlineWidth >= 1.0h ? 8 : 0;
    [loop]
    for (int i = 0; i < count; ++i)
    {
        int2 adjacent = clamp(pixel + offsets[i], minPixel, maxPixel);
        half4 edge = LOAD_TEXTURE2D(_PixelCaptureColor, adjacent);
        if (edge.a >= _Cutoff)
        {
            // 윤곽도 본체와 같은 방향으로 빛을 받도록 경계면의 노멀을 전달
            edgeNormal = LOAD_TEXTURE2D(_PixelCaptureNormal, adjacent);
            half upward = saturate(edgeNormal.y * 2.0h - 1.0h);
            half3 ink = edge.rgb * lerp(_OutlineBrightness, 1.0h, emphasized ? 0.0h : .12h + .32h * upward);
            if (emphasized)
                ink = max(ink, half3(0.025h, 0.029h, 0.040h));
            return half4(ink, edge.a);
        }
    }
    return body;
}

OutlineTargets OutlineFragment(float4 positionCS : SV_POSITION)
{
    int2 pixel = int2(positionCS.xy);
    half4 body = LOAD_TEXTURE2D(_PixelCaptureColor, pixel);
    OutlineTargets output;
    int2 minPixel = int2(_PixelCaptureRegion.xy);
    int2 size = _PixelCaptureRegion.z > 0.0 ? int2(_PixelCaptureRegion.zw) : int2(_PixelCaptureSize.xy);
    int2 maxPixel = minPixel + size - 1;
    if (body.a >= _Cutoff)
    {
        // 같은 색면 안에서만 명암을 묶고 눈, 옷깃, 실루엣의 경계를 보존
        static const int2 crossOffsets[4] = { int2(1,0), int2(-1,0), int2(0,1), int2(0,-1) };
        half4 center = LOAD_TEXTURE2D(_PixelCaptureNormal, pixel);
        float3 colors = body.rgb * 2.0;
        float3 normals = center.xyz * 2.0;
        float sum = 2.0;
        [unroll]
        for (int i = 0; i < 4; ++i)
        {
            int2 at = clamp(pixel + crossOffsets[i], minPixel, maxPixel);
            half4 sampleColor = LOAD_TEXTURE2D(_PixelCaptureColor, at);
            half3 delta = abs(sampleColor.rgb - body.rgb);
            half contrast = max(delta.x, max(delta.y, delta.z)) / (.055h + max(body.r, max(body.g, body.b)));
            half weight = step(_Cutoff, sampleColor.a) * (1.0h - smoothstep(.17h, .52h, contrast));
            half4 neighbor = LOAD_TEXTURE2D(_PixelCaptureNormal, at);
            if (_HasMaterialMask > .5h && neighbor.a != center.a)
                weight = 0;
            colors += sampleColor.rgb * weight;
            normals += neighbor.xyz * weight;
            sum += weight;
        }
        output.color = body;
        output.color.rgb = lerp(body.rgb, colors / sum, .52h);
        output.normal = half4(normals / sum, center.a);
    }
    else
    {
        output.color = FindOutlineColor(pixel, minPixel, maxPixel, body, output.normal);
    }
    return output;
}
