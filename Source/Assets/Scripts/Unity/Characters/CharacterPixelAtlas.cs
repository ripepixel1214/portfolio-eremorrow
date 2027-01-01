using System;
using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Eremorrow.Presentation.Characters
{
    /// <summary>갱신할 캐릭터 포즈를 공용 카메라와 아틀라스에 그린다</summary>
    [DefaultExecutionOrder(1000)]
    internal sealed class CharacterPixelAtlas : MonoBehaviour
    {
        private const int InitialGrid = 3;
        private const int TileSize = RealtimePixelCharacterView.Resolution;
        private static readonly ProfilerMarker BatchMarker = new("Eremorrow.CharacterPixel.AtlasBatch");
        private static readonly int CaptureColor = Shader.PropertyToID("_PixelCaptureColor");
        private static readonly int CaptureNormal = Shader.PropertyToID("_PixelCaptureNormal");
        private static readonly int CaptureSize = Shader.PropertyToID("_PixelCaptureSize");
        private static readonly int CaptureRegion = Shader.PropertyToID("_PixelCaptureRegion");
        private static CharacterPixelAtlas shared;

        internal sealed class Slot
        {
            internal readonly int Index;
            internal readonly RealtimePixelCharacterView View;
            internal readonly MaterialPropertyBlock OutlineInput = new();
            internal RectInt Rect;
            internal bool Pending;

            internal Slot(int index, RealtimePixelCharacterView view)
            {
                Index = index;
                View = view;
            }
        }

        private sealed class OutlinePassData
        {
            internal TextureHandle Color;
            internal TextureHandle Normal;
            internal RenderTexture DirectColor;
            internal List<Slot> Slots;
            internal int Size;
        }

        private readonly List<Slot> slots = new(InitialGrid * InitialGrid);
        private readonly List<Slot> pending = new(InitialGrid * InitialGrid);
        private Camera captureCamera;
        private CharacterPixelCaptureFeature feature;
        private UniversalRenderPipeline.SingleCameraRequest request;
        private Targets targets;
        private int rendererIndex;
        private int activeCount;

        internal RenderTexture Color => targets.Color;
        internal RenderTexture Normal => targets.Normal;
        internal RenderTexture OutlinedColor => targets.OutlinedColor;
        internal RenderTexture OutlinedNormal => targets.OutlinedNormal;

        internal static bool TryAttach(
            RealtimePixelCharacterView view, CharacterPixelCaptureFeature capture, int renderer, int layer,
            out CharacterPixelAtlas atlas, out Slot slot)
        {
            atlas = null;
            slot = null;
            if (shared == null)
            {
                var stage = new GameObject("Character Pixel Atlas");
                stage.transform.position = RealtimePixelCharacterView.CaptureOrigin;
                DontDestroyOnLoad(stage);
                shared = stage.AddComponent<CharacterPixelAtlas>();
                if (!shared.Initialize(capture, renderer, layer))
                {
                    Destroy(stage);
                    shared = null;
                    return false;
                }
            }

            if (shared.feature != capture || shared.rendererIndex != renderer || !shared.TryRent(view, out slot))
                return false;

            atlas = shared;
            return true;
        }

        internal void Queue(Slot slot)
        {
            if (slot.Pending)
                return;

            slot.Pending = true;
            pending.Add(slot);
        }

        internal void Release(Slot slot)
        {
            if (slots[slot.Index] != slot)
                return;

            if (slot.Pending)
                pending.Remove(slot);
            slots[slot.Index] = null;
            slot.Pending = false;
            activeCount--;
        }

        private bool Initialize(CharacterPixelCaptureFeature capture, int renderer, int layer)
        {
            feature = capture;
            rendererIndex = renderer;
            captureCamera = RealtimePixelCharacterView.CreateCaptureCamera(transform, renderer, layer, "Character Pixel Atlas Camera");
            captureCamera.aspect = 1f;
            request = new UniversalRenderPipeline.SingleCameraRequest();
            return TryResize(InitialGrid) && RenderPipeline.SupportsRenderRequest(captureCamera, request);
        }

        private bool TryRent(RealtimePixelCharacterView view, out Slot slot)
        {
            slot = null;
            int index = slots.IndexOf(null);
            if (index < 0)
                index = slots.Count;

            if (index == targets.Grid * targets.Grid && !TryResize(targets.Grid + 1))
                return false;

            slot = new Slot(index, view);
            if (index == slots.Count)
                slots.Add(slot);
            else
                slots[index] = slot;
            activeCount++;
            Bind(slot);
            return true;
        }

        private bool TryResize(int grid)
        {
            if (grid * TileSize > SystemInfo.maxTextureSize)
                return false;

            var resized = new Targets(grid);
            if (!resized.Create())
            {
                resized.Release();
                return false;
            }

            var old = targets;
            targets = resized;
            request.destination = resized.Color;
            foreach (var slot in slots)
            {
                if (slot == null)
                    continue;

                Bind(slot);
                Queue(slot);
            }
            old?.Release();
            return true;
        }

        private void Bind(Slot slot)
        {
            var rect = new RectInt(slot.Index % targets.Grid * TileSize, slot.Index / targets.Grid * TileSize, TileSize, TileSize);
            slot.Rect = rect;
            float scale = 1f / targets.Grid;
            var uv = new Vector4(scale, scale, rect.x / (float)targets.Size, rect.y / (float)targets.Size);
            slot.View.BindAtlas(targets.OutlinedColor, targets.OutlinedNormal, uv);
            slot.OutlineInput.SetVector(CaptureSize, new Vector4(targets.Size, targets.Size, 0f, 0f));
            slot.OutlineInput.SetVector(CaptureRegion, new Vector4(rect.x, rect.y, rect.width, rect.height));
        }

        private void LateUpdate()
        {
            if (activeCount == 0)
            {
                Destroy(gameObject);
                return;
            }

            try
            {
                if (!targets.IsCreated)
                {
                    if (!targets.Create())
                        throw new InvalidOperationException("캐릭터 아틀라스 텍스처 복원 실패");

                    foreach (var slot in slots)
                        if (slot != null)
                            Queue(slot);
                }

                if (pending.Count == 0)
                    return;

                using (BatchMarker.Auto())
                    CapturePending();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception, this);
                for (int index = 0; index < slots.Count; index++)
                    slots[index]?.View.FallbackFromAtlas();
            }
        }

        private void CapturePending()
        {
            try
            {
                foreach (var slot in pending)
                    slot.View.SetCaptureVisible(true);

                if (!feature || !feature.TryCapture(captureCamera, request, targets.NormalHandle, this))
                    throw new InvalidOperationException("공용 카메라의 MRT 캡처 패스 실행 실패");
            }
            finally
            {
                foreach (var slot in pending)
                    slot.View.SetCaptureVisible(false);
            }

            foreach (var slot in pending)
            {
                slot.Pending = false;
                slot.View.CompleteCapture();
            }
            pending.Clear();
        }

        internal void RecordOutline(RenderGraph graph, TextureHandle color, TextureHandle normal, bool directTarget)
        {
            using var builder = graph.AddRasterRenderPass<OutlinePassData>("Character Pixel Atlas Outline", out var passData);
            passData.Color = color;
            passData.Normal = normal;
            passData.DirectColor = directTarget ? targets.Color : null;
            passData.Slots = pending;
            passData.Size = targets.Size;
            builder.UseTexture(color);
            builder.UseTexture(normal);

            // 갱신 대상 밖의 타일을 다음 월드 프레임까지 보존
            builder.SetRenderAttachment(graph.ImportTexture(targets.OutlinedColorHandle), 0, AccessFlags.Write);
            builder.SetRenderAttachment(graph.ImportTexture(targets.OutlinedNormalHandle), 1, AccessFlags.Write);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc(static (OutlinePassData data, RasterGraphContext context) =>
            {
                Texture colorInput = data.DirectColor != null ? (Texture)data.DirectColor : data.Color;
                Texture normalInput = data.Normal;
                context.cmd.SetViewport(new Rect(0f, 0f, data.Size, data.Size));
                foreach (var slot in data.Slots)
                {
                    slot.OutlineInput.SetTexture(CaptureColor, colorInput);
                    slot.OutlineInput.SetTexture(CaptureNormal, normalInput);
                    slot.View.DrawAtlasOutline(context.cmd, slot.OutlineInput);
                }
            });
        }

        private void OnDestroy()
        {
            if (shared == this)
                shared = null;

            targets?.Release();
        }

        private sealed class Targets
        {
            internal readonly int Grid;
            internal readonly int Size;
            internal readonly RenderTexture Color;
            internal readonly RenderTexture Normal;
            internal readonly RenderTexture OutlinedColor;
            internal readonly RenderTexture OutlinedNormal;
            internal readonly RTHandle NormalHandle;
            internal readonly RTHandle OutlinedColorHandle;
            internal readonly RTHandle OutlinedNormalHandle;

            internal Targets(int grid)
            {
                Grid = grid;
                Size = grid * TileSize;
                Color = RealtimePixelCharacterView.MakeTarget("Character Pixel Atlas Color", RenderTextureReadWrite.sRGB, size: Size);
                Normal = RealtimePixelCharacterView.MakeTarget("Character Pixel Atlas Normal", RenderTextureReadWrite.Linear, 0, Size);
                OutlinedColor = RealtimePixelCharacterView.MakeTarget("Character Pixel Atlas Outlined Color", RenderTextureReadWrite.sRGB, 0, Size);
                OutlinedNormal = RealtimePixelCharacterView.MakeTarget("Character Pixel Atlas Outlined Normal", RenderTextureReadWrite.Linear, 0, Size);
                NormalHandle = RTHandles.Alloc(Normal);
                OutlinedColorHandle = RTHandles.Alloc(OutlinedColor);
                OutlinedNormalHandle = RTHandles.Alloc(OutlinedNormal);
            }

            internal bool IsCreated => Color.IsCreated() && Normal.IsCreated() && OutlinedColor.IsCreated() && OutlinedNormal.IsCreated();

            internal bool Create() =>
                EnsureCreated(Color) && EnsureCreated(Normal) && EnsureCreated(OutlinedColor) && EnsureCreated(OutlinedNormal);

            internal void Release()
            {
                NormalHandle.Release();
                OutlinedColorHandle.Release();
                OutlinedNormalHandle.Release();
                RealtimePixelCharacterView.ReleaseTarget(Color);
                RealtimePixelCharacterView.ReleaseTarget(Normal);
                RealtimePixelCharacterView.ReleaseTarget(OutlinedColor);
                RealtimePixelCharacterView.ReleaseTarget(OutlinedNormal);
            }

            private static bool EnsureCreated(RenderTexture target) => target.IsCreated() || target.Create();
        }
    }
}
