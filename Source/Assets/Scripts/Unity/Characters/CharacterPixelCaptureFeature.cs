using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Eremorrow.Presentation.Characters
{
    /// <summary>전용 카메라에서 캐릭터 색과 노멀을 한 번의 메시 렌더로 캡처한다</summary>
    public sealed class CharacterPixelCaptureFeature : ScriptableRendererFeature
    {
        [SerializeField] private Shader captureShader;

        private CapturePass capturePass;
        internal static CharacterPixelCaptureFeature Active { get; private set; }
        internal Shader CaptureShader => captureShader;

        public override void Create()
        {
            capturePass ??= new CapturePass { renderPassEvent = RenderPassEvent.AfterRenderingOpaques };
            Active = this;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (capturePass.Camera != null && renderingData.cameraData.camera == capturePass.Camera)
                renderer.EnqueuePass(capturePass);
        }

        internal bool TryCapture(Camera camera, UniversalRenderPipeline.SingleCameraRequest request, RTHandle normal,
            CharacterPixelAtlas atlas = null)
        {
            if (!isActive || capturePass.Camera != null)
                return false;

            capturePass.Camera = camera;
            capturePass.Normal = normal;
            capturePass.Atlas = atlas;
            capturePass.WasRecorded = false;
            try
            {
                RenderPipeline.SubmitRenderRequest(camera, request);
                return capturePass.WasRecorded;
            }
            finally
            {
                capturePass.Camera = null;
                capturePass.Normal = null;
                capturePass.Atlas = null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (Active == this)
                Active = null;
        }

        private sealed class CapturePass : ScriptableRenderPass
        {
            private static readonly ShaderTagId CaptureTag = new("CharacterPixelMRT");

            internal Camera Camera;
            internal RTHandle Normal;
            internal CharacterPixelAtlas Atlas;
            internal bool WasRecorded;

            private sealed class PassData
            {
                public RendererListHandle Renderers;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var cameraData = frameData.Get<UniversalCameraData>();
                var resources = frameData.Get<UniversalResourceData>();
                if (cameraData.camera != Camera || Normal == null ||
                    !resources.activeColorTexture.IsValid() || !resources.activeDepthTexture.IsValid())
                    return;

                // 새 실루엣 바깥에 이전 프레임의 노멀이 남지 않도록 초기화
                var normals = graph.ImportTexture(Normal, new ImportResourceParams
                {
                    clearOnFirstUse = true,
                    clearColor = Color.clear
                });
                var color = resources.activeColorTexture;
                using (var builder = graph.AddRasterRenderPass<PassData>("Character Pixel Capture MRT", out var passData))
                {
                    var rendering = frameData.Get<UniversalRenderingData>();
                    var sorting = new SortingSettings(Camera) { criteria = SortingCriteria.CommonOpaque };
                    var drawing = new DrawingSettings(CaptureTag, sorting);
                    var filtering = new FilteringSettings(RenderQueueRange.opaque, Camera.cullingMask);
                    passData.Renderers = graph.CreateRendererList(new RendererListParams(rendering.cullResults, drawing, filtering));

                    builder.UseRendererList(passData.Renderers);
                    builder.SetRenderAttachment(color, 0, AccessFlags.WriteAll);
                    builder.SetRenderAttachment(normals, 1, AccessFlags.Write);
                    builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.WriteAll);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                    {
                        context.cmd.ClearRenderTarget(RTClearFlags.All, Color.clear, 1f, 0);
                        context.cmd.DrawRendererList(data.Renderers);
                    });
                }

                if (Atlas != null)
                    Atlas.RecordOutline(graph, color, normals, resources.isActiveTargetBackBuffer);
                WasRecorded = true;
            }
        }
    }
}
