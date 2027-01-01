using System;
using System.Collections.Generic;
using Eremorrow.Application.World;
using Eremorrow.Presentation.Environment;
using Eremorrow.Presentation.Player;
using Eremorrow.Presentation.World;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.Serialization;

namespace Eremorrow.Presentation.Characters
{
    /// <summary>캐릭터 포즈를 픽셀 텍스처로 그려 월드에 표시한다</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CharacterAnimationDriver))]
    public partial class RealtimePixelCharacterView : MonoBehaviour
    {
        // 표시 쿼드의 PPU와 피벗에 사용하는 기준 해상도
        internal const int Resolution = 256;
        private const int MinCaptureResolution = 32;
        private const int CaptureDepthBits = 24;
        private const float CaptureHalfSize = 1f;
        private const string CaptureLayerName = "PlayerPixelCapture";
        private const string WeaponPrefabPrefix = "Pf_HandWeapon_";
        private const string ToolPrefabPrefix = "Pf_HandTool_";
        private const string BowSocketName = "BowSocket";
        private const string ArrowOnStringName = "ArrowOnString";
        internal static readonly Vector3 CaptureOrigin = new(0f, -80f, 0f);
        private static readonly Plane[] CameraPlanes = new Plane[6];
        private static Camera frustumCamera;
        private static int frustumFrame = -1;

        private static readonly Quaternion CaptureTilt = Quaternion.Euler(15f, 0f, 0f);
        private static readonly Quaternion BowFacing = Quaternion.Euler(0f, 90f, 0f);
        private static readonly ProfilerMarker RefreshMarker = new("Eremorrow.CharacterPixel.Refresh");
        private static readonly ProfilerMarker EquipMarker = new("Eremorrow.CharacterPixel.Equip");
        private static readonly int MainTex = Shader.PropertyToID("_MainTex");
        private static readonly int NormalMap = Shader.PropertyToID("_NormalMap");
        private static readonly int RealtimePixel = Shader.PropertyToID("_RealtimePixel");
        private static readonly int NormalLightingSteps = Shader.PropertyToID("_NormalLightingSteps");
        private static readonly int OutlineWidth = Shader.PropertyToID("_OutlineWidth");
        private static readonly int PixelCaptureColor = Shader.PropertyToID("_PixelCaptureColor");
        private static readonly int PixelCaptureNormal = Shader.PropertyToID("_PixelCaptureNormal");
        private static readonly int PixelCaptureSize = Shader.PropertyToID("_PixelCaptureSize");
        private static readonly int PixelAtlasUv = Shader.PropertyToID("_PixelAtlasUV");
        private static readonly int SoleMask = Shader.PropertyToID("_SoleMask");
        private static readonly int SoleMapping = Shader.PropertyToID("_SoleMapping");
        private MeshRenderer footShadow;
        private MaterialPropertyBlock originalShadow, shadowBlock;
        private Vector2 shadowOffset;
        // 스크립트 재로드 시 속성 블록과 함께 바인딩 상태도 초기화
        [NonSerialized] private Texture shadowSource;
        private Vector4 shadowRegion;
        private static readonly Vector4 FullTextureUv = new(1f, 1f, 0f, 0f);

        [Serializable]
        private struct Motion
        {
            public AnimationClip clip;
            [Min(1)] public int frames;
        }

        [Serializable]
        private struct FarmMotion
        {
            public AnimationClip clip;
            [Min(2)] public int frames;
            [Min(1)] public int contactFrame;
            [Min(0f)] public float contactSeconds;
            public bool twoHanded;
            public bool fingerGrip;
        }

        private readonly struct RestTransform
        {
            private readonly Transform bone;
            private readonly Vector3 position;
            private readonly Quaternion rotation;
            private readonly Vector3 scale;

            internal RestTransform(Transform bone)
            {
                this.bone = bone;
                position = bone.localPosition;
                rotation = bone.localRotation;
                scale = bone.localScale;
            }

            internal void BlendRotation(float weight) =>
                bone.localRotation = Quaternion.Slerp(bone.localRotation, rotation, weight);

            internal void Restore()
            {
                bone.SetLocalPositionAndRotation(position, rotation);
                bone.localScale = scale;
            }
        }

        [SerializeField] private GameObject captureRig;
        [SerializeField] private Texture2D maskSource;
        [SerializeField] private Texture2D materialMask;
#if UNITY_EDITOR
        public static Func<Texture2D, bool> EditorMaskAllowed { get; set; }
#endif
        private static readonly int MaterialMask = Shader.PropertyToID("_MaterialMask");
        private static readonly int HasMaterialMask = Shader.PropertyToID("_HasMaterialMask");
        private bool maskBound;
        [SerializeField] private UniversalRenderPipelineAsset capturePipeline;
        [SerializeField, Min(0)] private int captureRendererIndex;
        [SerializeField] private Shader captureNormalShader;
        [SerializeField] private MeshRenderer worldView;
        [SerializeField] private MeshRenderer revealView;
        [SerializeField] private Vector2 pivot;
        [SerializeField] private Vector2 swingPivot;
        [SerializeField, Min(1f)] private float pixelsPerUnit;
        [SerializeField, Delayed, Tooltip("픽셀 캡처 한 변의 크기 (32~256). Play 모드에서 입력을 확정하면 바로 적용합니다.")]
        private int pixelCaptureResolution = Resolution;
        [SerializeField, Tooltip("128px 출력에 256px 캡처를 2×2 Area로 축소합니다.")]
        private bool areaResolveAt128;
        [SerializeField] private Vector3 modelOffset;
        [SerializeField] private Vector3 swingModelOffset;
        [SerializeField] private Motion idle;
        [SerializeField] private Motion walk;
        [SerializeField] private Motion run;
        [SerializeField] private AnimationClip slash;
        [SerializeField] private AnimationClip daggerThrust;
        [SerializeField] private AnimationClip spearThrust;
        [SerializeField] private AnimationClip bowShot;
        [SerializeField] private FarmMotion till;
        [SerializeField] private FarmMotion sow;
        [SerializeField] private FarmMotion water;
        [SerializeField] private FarmMotion harvest;
        [SerializeField] private AnimationClip harvestPick;
        [SerializeField] private AnimationClip harvestReap;
        [SerializeField] private AnimationClip harvestDig;
        [SerializeField] private GameObject rodPrefab;
        private GameObject fishingRod;
        private MeshRenderer rodRenderer;
        private FishingStage visibleLine;
        private GameObject sickle;

        [Header("한 주기당 표시 포즈 수 (접촉 시점 고정)")]
        [FormerlySerializedAs("slashFps"), SerializeField, Min(2)] private int slashPoses = 6;
        [FormerlySerializedAs("daggerThrustFps"), SerializeField, Min(2)] private int daggerThrustPoses = 6;
        [FormerlySerializedAs("spearThrustFps"), SerializeField, Min(2)] private int spearThrustPoses = 6;
        [FormerlySerializedAs("bowShotFps"), SerializeField, Min(2)] private int bowShotPoses = 6;
        [FormerlySerializedAs("tillFps"), SerializeField, Min(2)] private int tillPoses = 6;
        [FormerlySerializedAs("sowFps"), SerializeField, Min(2)] private int sowPoses = 6;
        [FormerlySerializedAs("waterFps"), SerializeField, Min(2)] private int waterPoses = 6;
        [FormerlySerializedAs("harvestFps"), SerializeField, Min(2)] private int harvestPoses = 6;

        private CharacterAnimationDriver driver;
        private Transform rightWrist;
        internal float HandleReach { get; set; }
        private CameraFacingBillboard billboard;
        private PlayerSwingAnimation swing;
        private GameObject stage;
        private GameObject actor;
        private readonly Dictionary<WeaponKind, GameObject> heldWeapons = new();
        private readonly Dictionary<ItemId, GameObject> heldTools = new();
        private Transform bowSocket;
        private GameObject arrowOnString;
        private SkinnedMeshRenderer bowString;
        private int bowDraw = -1;
        private Renderer[] captureRenderers;
        private Material[][] sourceMaterials;
        private Material[][] normalMaterials;
        private Camera captureCamera;
        private UniversalRenderPipeline.SingleCameraRequest captureRequest;
        private CharacterPixelCaptureFeature mrtCapture;
        private Dictionary<Material, Material> mrtMaterials;
        private RTHandle mrtNormalTarget;
        private CharacterPixelAtlas atlas;
        private CharacterPixelAtlas.Slot atlasSlot;
        private bool atlasUnavailable;
        private Texture captureNormalOverride;
        private int activeCaptureResolution;
        private int outlinePass;
        private RenderTexture colorTarget;
        private RenderTexture normalTarget;
        private RenderTexture outlinedColorTarget;
        private RenderTexture outlinedNormalTarget;
        private CommandBuffer outlineCommands;
        private RenderTexture areaColorSource;
        private RenderTexture areaNormalSource;
        private CommandBuffer areaResolveCommands;
        private Material normalMaterial;
        private Material worldMaterial;
        private Material revealMaterial;
        private Mesh quad;
        private MeshFilter worldMesh;
        private MeshFilter revealMesh;
        private Material worldSource;
        private Material revealSource;
        private CharacterEquipmentGrip equipmentGrip;
        private CharacterPoseRetarget retarget;
        private SkinnedMeshRenderer gripMesh;
        private SkinnedMeshRenderer bowHand;
        private int stringGrip = -1;
        private int rightGrip = -1;
        private int leftGrip = -1;
        private RestTransform[] hoeCarryArm = Array.Empty<RestTransform>();
        private RestTransform[] hoeCarryFingers = Array.Empty<RestTransform>();
        private RestTransform[] hoeFreeArm = Array.Empty<RestTransform>();
        private RestTransform[] rigRestPose = Array.Empty<RestTransform>();
        private (SkinnedMeshRenderer skin, bool enabled)[] restSkins = Array.Empty<(SkinnedMeshRenderer, bool)>();
        private RestTransform[] rightFingers = Array.Empty<RestTransform>();
        private RestTransform[] leftFingers = Array.Empty<RestTransform>();
        private AnimationClip previousClip;
        private int previousFrame = -1;
        private float previousSampleTime = -1f;
        private FacingDirection previousFacing;
        private WeaponKind? visibleWeapon;
        private ItemId visibleTool;
        private bool visibleTwoHanded;
        private bool visibleFingerGrip;
        private double motionStartedAt;
        private double previousMotionTick;
        internal bool HasCapture { get; private set; }
        internal int CaptureCount { get; private set; }
        internal int PoseIndex => previousFrame;

        private int RequestedCaptureResolution => Mathf.Clamp(pixelCaptureResolution, MinCaptureResolution, Resolution);
#if UNITY_EDITOR
        internal static Texture EditorNormalOverride { get; set; }
        internal static bool EditorForceSeparateCapture { get; set; }
        internal static bool EditorForceIndividualMrt { get; set; }
#endif

        protected void Awake()
        {
            if (worldView == null || !worldView.TryGetComponent(out worldMesh))
            {
                Debug.LogError("캐릭터 픽셀 표시용 메시가 연결되지 않았습니다", this);
                enabled = false;
                return;
            }
            worldSource = worldView.sharedMaterial;
            // 표시 루트와 같은 물리 개체에 속한 지면 그림자만 연결
            var owner = transform.parent;
            if (owner != null && owner.TryGetComponent<Rigidbody>(out _))
            {
                for (int i = 0; i < owner.childCount; ++i)
                {
                    if (!owner.GetChild(i).TryGetComponent<MeshRenderer>(out var child) ||
                        child.sharedMaterial == null || !child.sharedMaterial.HasProperty(SoleMask))
                        continue;
                    footShadow = child;
                    break;
                }
            }
            worldView.enabled = false;
            if (revealView != null)
            {
                revealMesh = revealView.GetComponent<MeshFilter>();
                revealSource = revealView.sharedMaterial;
                revealView.enabled = false;
            }

            driver = GetComponent<CharacterAnimationDriver>();
            if (!TryGetComponent(out billboard))
                worldView.TryGetComponent(out billboard);
            swing = GetComponent<PlayerSwingAnimation>();
        }

        private void OnValidate() => pixelCaptureResolution = RequestedCaptureResolution;

        protected void OnDisable() => ReleaseCapture();

        protected void LateUpdate()
        {
            if (capturePipeline == null || GraphicsSettings.currentRenderPipeline != capturePipeline)
            {
                Debug.LogError("현재 렌더 파이프라인에 캐릭터 픽셀 캡처가 연결되지 않았습니다", this);
                enabled = false;
                return;
            }

            if (!IsVisibleToGameCamera())
                return;

            try
            {
                if (atlasSlot != null && atlas == null)
                    FallbackFromAtlas();

                if (stage == null)
                {
                    // 도착 실패로 되돌리는 씬도 언로드가 끝나기 전에는 LateUpdate를 받는다.
                    var scene = gameObject.scene;
                    if (!scene.IsValid() || !scene.isLoaded)
                        return;
                    CreateCapture();
                }
                else if (activeCaptureResolution != RequestedCaptureResolution)
                {
                    ReleaseCaptureOutput();
                    CreateCaptureOutput(LayerMask.NameToLayer(CaptureLayerName));
                }

                UpdateCapture();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception, this);
                enabled = false;
            }
        }

        private bool IsVisibleToGameCamera()
        {
            var camera = billboard != null ? billboard.TargetCamera : null;
            if (camera == null)
                camera = Camera.main;
            if (camera == null || !camera.isActiveAndEnabled ||
                (camera.cullingMask & (1 << gameObject.layer)) == 0)
                return false;

            if (frustumFrame != Time.frameCount || frustumCamera != camera)
            {
                GeometryUtility.CalculateFrustumPlanes(camera, CameraPlanes);
                frustumCamera = camera;
                frustumFrame = Time.frameCount;
            }

            // 현재 포즈뿐 아니라 휘두르는 소품까지 포함할 수 있는 범위
            var scale = transform.lossyScale;
            float size = Resolution / Mathf.Max(1f, pixelsPerUnit) *
                Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            var bounds = new Bounds(transform.position + Vector3.up * (size * 0.5f), Vector3.one * (size * 2f));
            return GeometryUtility.TestPlanesAABB(CameraPlanes, bounds);
        }

        private void UpdateCapture()
        {
            var facing = driver.Facing;
            // 손잡이를 쥐는 동안 자신의 채집 자세에서 손을 뻗는 구간만 사용한다. 실제 장비는 바꾸지 않는다.
            if (HandleReach > 0f && harvestPick != null)
            {
                int frameIndex = Mathf.RoundToInt(Mathf.Clamp01(HandleReach) * 6);
                CapturePose(harvestPick, 12, frameIndex, facing, null, false,
                    sampleTime: harvestPick.length * frameIndex / 12f);
                return;
            }
            var swinging = swing != null && swing.IsSwinging;
            var shore = swing != null && !swinging && fishingRod ? WorldLifeView.Active : null;
            var line = shore != null ? shore.LocalFishing(transform) : FishingStage.Idle;
            var fishing = line is FishingStage.Waiting or FishingStage.Biting;
            if (fishing) facing = FacingDirection.SideLeft;
            var farming = swinging && swing.FarmAction != FarmActionKind.None;
            var weaponSwing = swinging && !farming;
            var motion = GetMotion(fishing ? LocomotionState.Idle : driver.Locomotion);
            WeaponKind? weapon = swing == null || farming || fishing ? null : weaponSwing ? swing.SwingWeapon : swing.SelectedWeapon;
            var item = swing == null || weaponSwing || fishing ? default : farming ? swing.ActionItem : swing.SelectedItem;
            var tool = item is ItemId.Hoe or ItemId.WateringCan ? item : default;
            var farmMotion = farming ? GetFarmMotion(swing.FarmAction, swing.ActiveHarvest) : default;
            if (farming && swing.FarmAction == FarmActionKind.Harvest)
                tool = HarvestTool(swing.ActiveHarvest);
            var clip = farming ? farmMotion.clip : weaponSwing ? GetAttackClip(weapon) : motion.clip;
            var tick = Time.timeAsDouble;
            if (clip != previousClip)
                motionStartedAt = tick;
            else if (driver.StrideRate != 1f && driver.Locomotion != LocomotionState.Idle)
                motionStartedAt += (tick - previousMotionTick) * (1f - driver.StrideRate);
            previousMotionTick = tick;

            var frames = swinging ? ActionPoses(weapon, swing.FarmAction).count : motion.frames;
            var time = Time.timeAsDouble - motionStartedAt;
            var frame = swinging
                ? swing.DisplayFrame(frames)
                : LoopPoseAt(time, clip.length, frames);
            var sampleTime = SampleTime(clip, frame, frames, weaponSwing, farmMotion);
            CapturePose(clip, frames, frame, facing, weapon, weaponSwing, tool, farming && farmMotion.twoHanded,
                sampleTime, farming && farmMotion.fingerGrip, weaponSwing && swing.ArrowDrawn, line);
            if (fishing)
            {
                // 캡처의 기울기와 끝부분 잘림 보정을 거꾸로 적용해 실제로 보이는 낚싯대 끝에 줄을 연결한다.
                var tip = fishingRod.transform.TransformPoint(-.999f, .397f, 0);
                shore.DrawFishingLine(ProjectToWorld(tip), line);
            }
        }

        internal bool TryGetWrist(out Vector3 point)
        {
            point = default;
            if (rightWrist == null || stage == null || worldView == null) return false;
            point = ProjectToWorld(rightWrist.position);
            return true;
        }

        private Vector3 ProjectToWorld(Vector3 capturePoint)
        {
            var projected = Quaternion.Inverse(CaptureTilt) * (capturePoint - stage.transform.position - Vector3.up * .85f);
            var pixel = ((Vector2)projected / (2f * CaptureHalfSize) + Vector2.one * .5f) * Resolution;
            return worldView.transform.TransformPoint((pixel - pivot) / pixelsPerUnit);
        }

        private (int count, string path) ActionPoses(WeaponKind? weapon, FarmActionKind action)
        {
            var setting = action switch
            {
                FarmActionKind.Till => (tillPoses, nameof(tillPoses)),
                FarmActionKind.Sow => (sowPoses, nameof(sowPoses)),
                FarmActionKind.Water => (waterPoses, nameof(waterPoses)),
                FarmActionKind.Harvest => (harvestPoses, nameof(harvestPoses)),
                _ => weapon switch
                {
                    WeaponKind.Dagger => (daggerThrustPoses, nameof(daggerThrustPoses)),
                    WeaponKind.HuntingSpear => (spearThrustPoses, nameof(spearThrustPoses)),
                    WeaponKind.HuntingBow => (bowShotPoses, nameof(bowShotPoses)),
                    _ => (slashPoses, nameof(slashPoses))
                }
            };
            return (Mathf.Max(2, setting.Item1), setting.Item2);
        }

        private static ItemId HarvestTool(HarvestStyle style) => style == HarvestStyle.Dig ? ItemId.Hoe : default;

        // 네 동작은 수확 판정과 접촉 시점을 공유한다.
        private FarmMotion HarvestMotion(HarvestStyle style)
        {
            var motion = harvest;
            motion.clip = style switch
            {
                HarvestStyle.Pick => harvestPick,
                HarvestStyle.Reap => harvestReap,
                HarvestStyle.Dig => harvestDig,
                _ => harvest.clip
            };
            motion.twoHanded = motion.fingerGrip = style == HarvestStyle.Dig;
            return motion;
        }

        private FarmMotion GetFarmMotion(FarmActionKind action, HarvestStyle style = default) => action switch
        {
            FarmActionKind.Till => till,
            FarmActionKind.Sow => sow,
            FarmActionKind.Water => water,
            FarmActionKind.Harvest => HarvestMotion(style),
            _ => default
        };

        internal bool TryGetFarmTiming(FarmActionKind action, out float duration, out int frames, out int contactFrame,
            out float contactSeconds, HarvestStyle style = default)
        {
            var motion = GetFarmMotion(action, style);
            duration = motion.clip != null ? motion.clip.length : 0f;
            frames = motion.frames;
            contactFrame = motion.contactFrame;
            contactSeconds = motion.contactSeconds;
            return contactSeconds > 0f && contactSeconds < duration && contactFrame > 0 && contactFrame < frames;
        }

        private static float SampleTime(AnimationClip clip, int pose, int count, bool attack, FarmMotion farm)
        {
            if (!attack && farm.clip == null)
                return clip.length * pose / count;

            // 표시 포즈 수가 달라져도 원본 클립의 접촉 순간을 유지
            var contact = attack ? PlayerSwingAnimation.ContactPose(count)
                : PlayerSwingAnimation.ContactPose(count, farm.contactFrame, farm.frames);
            var seconds = attack ? clip.length * PlayerSwingAnimation.ImpactFrame / PlayerSwingAnimation.FrameCount
                : farm.contactSeconds;
            return pose < contact ? seconds * pose / contact
                : seconds + (clip.length - seconds) * (pose - contact) / (count - contact);
        }

        private Motion GetMotion(LocomotionState state) => state switch
        {
            LocomotionState.Walk => walk,
            LocomotionState.Run => run,
            _ => idle
        };

        private AnimationClip GetAttackClip(WeaponKind? weapon) => weapon switch
        {
            WeaponKind.Dagger => daggerThrust,
            WeaponKind.HuntingSpear => spearThrust,
            WeaponKind.HuntingBow => bowShot,
            _ => slash
        };

        private static int LoopPoseAt(double elapsed, float duration, int frames) =>
            (int)((elapsed % duration) / duration * frames);

        private bool CapturePose(AnimationClip clip, int frames, int frame, FacingDirection facing,
            WeaponKind? weapon, bool swinging, ItemId tool = default, bool twoHanded = false, float sampleTime = -1f,
            bool fingerGrip = false, bool arrowDrawn = false, FishingStage line = FishingStage.Idle)
        {
            if (fishingRod == null || equipmentGrip == null) line = FishingStage.Idle;
            // 같은 포즈에서 발사해도 화살과 손 모양을 다시 캡처
            var arrowChanged = arrowOnString != null && arrowOnString.activeSelf != arrowDrawn;
            if (sampleTime < 0f)
                sampleTime = clip.length * frame / frames;
            if (!arrowChanged && clip == previousClip && frame == previousFrame && sampleTime == previousSampleTime && facing == previousFacing &&
                line == visibleLine && weapon == visibleWeapon && tool == visibleTool && twoHanded == visibleTwoHanded &&
                fingerGrip == visibleFingerGrip && HasCapture && HasCaptureTargets())
                return false;

            using (RefreshMarker.Auto())
            {
                var reaping = harvestReap != null && clip == harvestReap;
                var fishing = line is FishingStage.Waiting or FishingStage.Biting;
                var equipmentChanged = line != visibleLine || weapon != visibleWeapon || tool != visibleTool ||
                    (sickle != null && sickle.activeSelf != reaping);
                var gripChanged = arrowChanged || twoHanded != visibleTwoHanded || fingerGrip != visibleFingerGrip;
                var hoeChanged = tool != visibleTool && (tool == ItemId.Hoe || visibleTool == ItemId.Hoe);
                var resetGrip = equipmentGrip != null && equipmentGrip.Applied;
                var poseChanged = resetGrip || hoeChanged || arrowChanged || clip != previousClip || frame != previousFrame || sampleTime != previousSampleTime ||
                    (rightFingers.Length != 0 || leftFingers.Length != 0) && (equipmentChanged || gripChanged);
                // 다음 클립이 키를 갖지 않는 장비 위치와 스킨 표시 상태까지 복원
                if (resetGrip || clip != previousClip || (hoeChanged && visibleTool == ItemId.Hoe))
                    RestoreRig();
                var useSupport = swinging || twoHanded;
                if (poseChanged)
                {
                    SamplePose(clip, sampleTime);
                    if (tool == ItemId.Hoe)
                        useSupport = ApplyHoePose(clip, sampleTime, twoHanded);
                }

                GameObject heldModel = null;
                if (fishing)
                    heldModel = fishingRod;
                else if (weapon.HasValue)
                    heldWeapons.TryGetValue(weapon.Value, out heldModel);
                else if (reaping)
                    heldModel = sickle;
                else if (tool != default)
                    heldTools.TryGetValue(tool, out heldModel);
                var holdingBow = weapon == WeaponKind.HuntingBow;
                var release = holdingBow && swinging ? PlayerSwingAnimation.ContactPose(frames) : 0;
                if (poseChanged || equipmentChanged || gripChanged)
                {
                    var gripRight = !fingerGrip && heldModel != null && (!holdingBow || arrowDrawn);
                    var gripLeft = !fingerGrip && (holdingBow || twoHanded || swinging && weapon != WeaponKind.Dagger);
                    // 레거시 그립은 기본 손가락 자세에서만 블렌드셰이프 적용
                    if (gripRight)
                        RestorePose(rightFingers);
                    if (gripLeft)
                        RestorePose(leftFingers);
                    if (rightGrip >= 0)
                        gripMesh.SetBlendShapeWeight(rightGrip, gripRight ? 100f : 0f);
                    if (leftGrip >= 0)
                        gripMesh.SetBlendShapeWeight(leftGrip, gripLeft ? 100f : 0f);
                }

                var captureOffset = swinging ? swingModelOffset : modelOffset;
                actor.transform.SetLocalPositionAndRotation(captureOffset, Quaternion.Euler(0f, CaptureYaw(facing), 0f));
                if (swing != null && equipmentChanged)
                {
                    using (EquipMarker.Auto())
                    {
                        if (visibleWeapon.HasValue && heldWeapons.TryGetValue(visibleWeapon.Value, out var previousModel))
                            previousModel.SetActive(false);
                        if (visibleTool != default && heldTools.TryGetValue(visibleTool, out var previousTool))
                            previousTool.SetActive(false);
                        if (fishingRod != null && !fishing && fishingRod.activeSelf)
                            fishingRod.SetActive(false);
                        if (sickle != null && !reaping && sickle.activeSelf)
                            sickle.SetActive(false);
                        if (heldModel != null && !heldModel.activeSelf)
                            heldModel.SetActive(true);
                    }
                }
                if (holdingBow)
                {
                    bowSocket.rotation = actor.transform.rotation * BowFacing;
                    if (!arrowDrawn && release > 0 && frame == release && bowHand != null)
                        bowHand.SetBlendShapeWeight(stringGrip, 0f);
                    var bowDrawProgress = arrowDrawn && release > 0 ? Mathf.SmoothStep(0f, 1f, frame / (float)release) : 0f;
                    bowString.SetBlendShapeWeight(bowDraw, bowDrawProgress * 100f);
                    arrowOnString.transform.localPosition = new Vector3(.225f + .13f * bowDrawProgress, .032f, .018f);
                }
                if (arrowChanged)
                    arrowOnString.SetActive(arrowDrawn);
                if (fishing)
                    equipmentGrip.HoldRod(line == FishingStage.Biting);
                if (equipmentGrip != null)
                    equipmentGrip.Apply(heldModel, useSupport, weapon.HasValue && !swinging, holdingBow);

                var offset = swinging && swingPivot != Vector2.zero ? (pivot - swingPivot) / pixelsPerUnit : Vector2.zero;
                var shaft = fishing ? rodRenderer : weapon == WeaponKind.HuntingSpear
                    ? heldModel.GetComponent<MeshRenderer>() : null;
                if (shaft != null)
                {
                    // 긴 장비의 끝을 캡처에 담고 표시 위치에서 이동량을 상쇄
                    var bounds = shaft.bounds;
                    const float edge = CaptureHalfSize - .05f;
                    var center = stage.transform.position.x;
                    var shift = Mathf.Clamp(0f, center - edge - bounds.min.x, center + edge - bounds.max.x);
                    actor.transform.localPosition += Vector3.right * shift;
                    offset.x -= shift * Resolution / (2f * CaptureHalfSize * pixelsPerUnit);
                }
                worldView.transform.localPosition = offset;
                if (revealView != null)
                    revealView.transform.localPosition = offset;

                previousClip = clip;
                previousFrame = frame;
                previousSampleTime = sampleTime;
                previousFacing = facing;
                visibleLine = line;
                visibleWeapon = weapon;
                visibleTool = tool;
                visibleTwoHanded = twoHanded;
                visibleFingerGrip = fingerGrip;
                if (atlas != null)
                    atlas.Queue(atlasSlot);
                else
                {
                    RenderPose();
                    CompleteCapture();
                }
            }
            return true;
        }

        private static void RestorePose(RestTransform[] pose)
        {
            foreach (var bone in pose)
                bone.Restore();
        }

        private void SamplePose(AnimationClip clip, float time)
        {
            if (retarget != null)
                retarget.Sample(clip, time, clip != idle.clip && clip != walk.clip && clip != run.clip, clip == walk.clip);
            else
                clip.SampleAnimation(actor, time);
        }

        private void CacheRestPose(Transform rightHand, Transform leftHand)
        {
            var skins = new List<(SkinnedMeshRenderer, bool)>();
            foreach (var renderer in captureRenderers)
                if (renderer is SkinnedMeshRenderer skin)
                    skins.Add((skin, skin.enabled));
            restSkins = skins.ToArray();

            var visited = new HashSet<Transform>();
            var rest = new List<RestTransform>();
            foreach (var model in heldWeapons.Values)
                rest.Add(new RestTransform(model.transform));
            if (sickle != null)
                rest.Add(new RestTransform(sickle.transform));
            if (fishingRod != null)
                rest.Add(new RestTransform(fishingRod.transform));
            foreach (var model in heldTools.Values)
                rest.Add(new RestTransform(model.transform));
            var right = new List<RestTransform>(15);
            var left = new List<RestTransform>(15);
            // 스킨이 공유하는 본은 한 번만 기록하고 손가락 초기화는 그립 스킨에 한정
            foreach (var (skin, _) in restSkins)
            foreach (var bone in skin.bones)
            {
                for (var node = bone; node != null && node != actor.transform && visited.Add(node); node = node.parent)
                    rest.Add(new RestTransform(node));
                if (skin != gripMesh || bone == null)
                    continue;
                if (rightHand != null && bone != rightHand && bone.IsChildOf(rightHand))
                    right.Add(new RestTransform(bone));
                if (leftHand != null && bone != leftHand && bone.IsChildOf(leftHand))
                    left.Add(new RestTransform(bone));
            }
            rigRestPose = rest.ToArray();
            rightFingers = right.ToArray();
            leftFingers = left.ToArray();
            if (till.clip == null || !heldTools.ContainsKey(ItemId.Hoe))
                return;

            // 장착 자세는 작업 시작 시 오른팔과 대기 시 왼팔을 조합
            try
            {
                SamplePose(till.clip, 0f);
                hoeCarryArm = CacheArm(rightHand);
                // 손가락 리그의 첫 그립을 이동 중에도 유지하고 장비 소켓은 제외
                if (till.fingerGrip && rightGrip < 0)
                {
                    var fingers = new List<RestTransform>(15);
                    visited.Clear();
                    foreach (var (skin, _) in restSkins)
                    foreach (var bone in skin.bones)
                        if (bone != null && bone != rightHand && bone.IsChildOf(rightHand) && visited.Add(bone))
                            fingers.Add(new RestTransform(bone));
                    hoeCarryFingers = fingers.ToArray();
                }
                SamplePose(idle.clip, 0f);
                hoeFreeArm = CacheArm(leftHand);
            }
            finally
            {
                RestoreRig();
            }
        }

        private void RestoreRig()
        {
            RestorePose(rigRestPose);
            foreach (var (skin, enabledAtRest) in restSkins)
                if (skin.enabled != enabledAtRest)
                    skin.enabled = enabledAtRest;
        }

        private static RestTransform[] CacheArm(Transform hand)
        {
            if (hand == null)
                throw new InvalidOperationException("괭이 장착에 필요한 손 본이 없습니다");
            var arm = new RestTransform[4];
            for (int i = 0; i < arm.Length; i++, hand = hand.parent)
                arm[i] = new RestTransform(hand);
            return arm;
        }

        private bool ApplyHoePose(AnimationClip clip, float time, bool working)
        {
            if (!working)
            {
                foreach (var bone in hoeCarryArm)
                    bone.BlendRotation(1f);
                foreach (var bone in hoeCarryFingers)
                    bone.BlendRotation(1f);
                return false;
            }

            if (clip != till.clip && clip != harvestDig)
                return true;
            // 작업 양끝에서만 한손 자세로 연결하고 접촉 전후에는 원본 양손 자세 유지
            var reach = 1f - Mathf.Clamp01(time / (till.contactSeconds * .33f));
            var recovery = Mathf.InverseLerp(till.contactSeconds + (clip.length - till.contactSeconds) * .35f,
                clip.length, time);
            foreach (var bone in hoeFreeArm)
                bone.BlendRotation(Mathf.Max(reach * .55f, recovery));
            foreach (var bone in hoeCarryArm)
                bone.BlendRotation(recovery);
            return reach < .5f && recovery < .5f;
        }

        private bool HasCaptureTargets() =>
            atlas != null ||
            (colorTarget.IsCreated() && (normalTarget == null || normalTarget.IsCreated()) &&
             (areaResolveCommands == null || (areaColorSource.IsCreated() && areaNormalSource.IsCreated())) &&
             (outlineCommands == null || (outlinedColorTarget.IsCreated() && outlinedNormalTarget.IsCreated())));

        private void BindFootShadow()
        {
            if (footShadow == null)
                return;

            // 윤곽 확장 전의 발 위치를 표시 메시의 피벗과 동작 보정에 맞춤
            Texture source = atlas != null ? atlas.Color : colorTarget;
            Vector2 offset = worldView.transform.localPosition;
            Vector4 region = atlas != null ? worldMaterial.GetVector(PixelAtlasUv) : FullTextureUv;
            if (ReferenceEquals(shadowSource, source) && shadowOffset == offset && shadowRegion == region)
                return;
            // 아틀라스 교체로 텍스처가 먼저 파괴되어도 원래 그림자 설정을 보존
            if (ReferenceEquals(shadowSource, null))
            {
                originalShadow ??= new MaterialPropertyBlock();
                shadowBlock ??= new MaterialPropertyBlock();
                footShadow.GetPropertyBlock(originalShadow);
                footShadow.GetPropertyBlock(shadowBlock);
            }
            shadowSource = source;
            shadowOffset = offset;
            shadowRegion = region;
            Vector2 origin = (pivot - offset * pixelsPerUnit) / Resolution;
            shadowBlock.SetTexture(SoleMask, source);
            shadowBlock.SetVector(PixelAtlasUv, region);
            shadowBlock.SetVector(SoleMapping, new Vector4(origin.x, origin.y, pixelsPerUnit / Resolution, 0f));
            footShadow.SetPropertyBlock(shadowBlock);
        }

        internal void CompleteCapture()
        {
            BindFootShadow();
            CaptureCount++;
            if (HasCapture)
                return;

            worldView.enabled = true;
            if (revealView != null)
                revealView.enabled = true;
            HasCapture = true;
        }

        private void CreateCapture()
        {
            int layer = LayerMask.NameToLayer(CaptureLayerName);
            if (layer < 0 || captureRig == null || captureNormalShader == null || pixelsPerUnit <= 0f ||
                worldSource == null || (revealView != null && (revealSource == null || revealMesh == null)) ||
                idle.clip == null || walk.clip == null || run.clip == null ||
                (swing != null && (slash == null || daggerThrust == null || spearThrust == null || bowShot == null)))
                throw new InvalidOperationException("캐릭터 픽셀 캡처에 필요한 레이어, 리그, 머티리얼 또는 클립이 없습니다");

            stage = new GameObject("Character Pixel Capture");
            SceneManager.MoveGameObjectToScene(stage, gameObject.scene);
            stage.transform.position = CaptureOrigin;
            actor = Instantiate(captureRig, stage.transform);
            equipmentGrip = actor.GetComponent<CharacterEquipmentGrip>();
            retarget = actor.GetComponent<CharacterPoseRetarget>();
            if (retarget != null)
                retarget.Initialize();
            if (equipmentGrip != null)
            {
                equipmentGrip.Initialize();
                if (swing != null && rodPrefab != null)
                {
                    fishingRod = equipmentGrip.AttachRod(rodPrefab);
                    if (fishingRod != null) rodRenderer = fishingRod.GetComponentInChildren<MeshRenderer>(true);
                }
            }
            foreach (var animator in actor.GetComponentsInChildren<Animator>(true))
                animator.enabled = false;

            Transform rightHand = null;
            Transform leftHand = null;
            foreach (var node in actor.GetComponentsInChildren<Transform>(true))
            {
                node.gameObject.layer = layer;
                if (swing != null && node.name == ToolPrefabPrefix + "Sickle" && node.parent?.name == "WeaponSocket")
                {
                    sickle = node.gameObject;
                    sickle.SetActive(false);
                }
                if (node.name == "RightHand") rightWrist = rightHand = node;
                else if (node.name == "LeftHand") leftHand = node;
                if (swing != null && node.name == BowSocketName)
                    bowSocket = node;
                if (swing != null && node.name == ArrowOnStringName && node.parent?.name == WeaponPrefabPrefix + WeaponKind.HuntingBow)
                    arrowOnString = node.gameObject;
                if (swing != null && node.parent != null && (node.parent.name == "WeaponSocket" || node.parent.name == BowSocketName) &&
                    node.name.StartsWith(WeaponPrefabPrefix, StringComparison.Ordinal) &&
                    Enum.TryParse<WeaponKind>(node.name.Substring(WeaponPrefabPrefix.Length), out var weapon))
                {
                    heldWeapons.Add(weapon, node.gameObject);
                    node.gameObject.SetActive(false);
                }
                if (swing != null && node.parent != null && node.parent.name == "WeaponSocket" &&
                    node.name.StartsWith(ToolPrefabPrefix, StringComparison.Ordinal) &&
                    Enum.TryParse<ItemId>(node.name.Substring(ToolPrefabPrefix.Length), out var tool))
                {
                    heldTools.Add(tool, node.gameObject);
                    node.gameObject.SetActive(false);
                }
            }

            if (swing != null && (heldWeapons.Count != WeaponCatalog.QuickSlots.Count || bowSocket == null || arrowOnString == null))
                throw new InvalidOperationException("남주 캡처 리그에 무기 또는 장전 화살이 연결되지 않았습니다");
            if (swing != null)
            {
                bowString = heldWeapons[WeaponKind.HuntingBow].GetComponent<SkinnedMeshRenderer>();
                bowDraw = bowString != null ? bowString.sharedMesh.GetBlendShapeIndex("BowDraw") : -1;
                if (bowDraw < 0)
                    throw new InvalidOperationException("사냥활에 시위 당기기 블렌드 셰이프가 연결되지 않았습니다");
                if (((till.clip != null || harvest.clip != null) && !heldTools.ContainsKey(ItemId.Hoe)) ||
                    (water.clip != null && !heldTools.ContainsKey(ItemId.WateringCan)) ||
                    (harvestReap != null && sickle == null))
                    throw new InvalidOperationException("농사 동작의 손 장비 모델이 연결되지 않았습니다");
            }

            normalMaterial = new Material(captureNormalShader);
            normalMaterial.SetFloat(NormalLightingSteps, 4f);
            captureRenderers = actor.GetComponentsInChildren<Renderer>(true);
            sourceMaterials = new Material[captureRenderers.Length][];
            normalMaterials = new Material[captureRenderers.Length][];
            for (int index = 0; index < captureRenderers.Length; index++)
            {
                var renderer = captureRenderers[index];
                renderer.forceRenderingOff = true;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                sourceMaterials[index] = renderer.sharedMaterials;
                normalMaterials[index] = new Material[sourceMaterials[index].Length];
                Array.Fill(normalMaterials[index], normalMaterial);
                if (renderer is SkinnedMeshRenderer skinned)
                {
                    var drawGrip = skinned.sharedMesh.GetBlendShapeIndex("RightStringGrip");
                    if (drawGrip >= 0)
                    {
                        bowHand = skinned;
                        stringGrip = drawGrip;
                    }
                    var grip = skinned.sharedMesh.GetBlendShapeIndex("RightHandWeaponGrip");
                    if (grip >= 0)
                    {
                        gripMesh = skinned;
                        rightGrip = grip;
                        leftGrip = skinned.sharedMesh.GetBlendShapeIndex("LeftHandWeaponGrip");
                    }
                    skinned.updateWhenOffscreen = false;
                    skinned.forceMatrixRecalculationPerRender = true;
                }
            }
            if (swing != null)
                CacheRestPose(rightHand, leftHand);

#if UNITY_EDITOR
            if (!inspectorCapture)
                captureNormalOverride = EditorNormalOverride;
#endif
            if (captureNormalOverride == null)
                CreateMrtMaterials();

            quad = BuildQuad();
            worldMaterial = MakeDisplayMaterial(worldSource);
            // NPC와 동물 스프라이트는 플레이어 가림 실루엣이 비치지 않도록 가림 제외 큐 사용
            if (revealView == null)
                worldMaterial.renderQueue = CharacterCoverFeature.CoverRenderQueue;
            worldMaterial.SetFloat(HasMaterialMask, maskBound ? 1f : 0f);
            outlinePass = worldMaterial.FindPass("RealtimePixelOutline");
            if (revealView != null)
                revealMaterial = MakeDisplayMaterial(revealSource);

            CreateCaptureOutput(layer);

            worldMesh.sharedMesh = quad;
            worldView.sharedMaterial = worldMaterial;
            if (revealView != null)
            {
                revealMesh.sharedMesh = quad;
                revealView.sharedMaterial = revealMaterial;
            }
        }

        private void CreateCaptureOutput(int layer)
        {
            activeCaptureResolution = RequestedCaptureResolution;
            bool useAtlas = activeCaptureResolution == Resolution && !atlasUnavailable && mrtCapture != null && outlinePass >= 0;
#if UNITY_EDITOR
            useAtlas &= !inspectorCapture && !EditorForceIndividualMrt;
#endif
            if (!useAtlas || !CharacterPixelAtlas.TryAttach(this, mrtCapture, captureRendererIndex, layer, out atlas, out atlasSlot))
                CreateIndividualCapture(layer, captureNormalOverride);
        }

        internal static Camera CreateCaptureCamera(Transform parent, int rendererIndex, int layer, string name)
        {
            var cameraObject = new GameObject(name);
            cameraObject.transform.SetParent(parent, false);
            // 캡처 투영을 유지하면서 카메라의 Near Clip Plane을 모델 앞에 배치
            cameraObject.transform.SetLocalPositionAndRotation(
                new Vector3(0f, 0.85f, 0f) - CaptureTilt * Vector3.forward * 3f, CaptureTilt);
            var captureCamera = cameraObject.AddComponent<Camera>();
            captureCamera.enabled = false;
            captureCamera.orthographic = true;
            captureCamera.orthographicSize = CaptureHalfSize;
            captureCamera.nearClipPlane = 0.01f;
            captureCamera.farClipPlane = 6f;
            captureCamera.clearFlags = CameraClearFlags.SolidColor;
            captureCamera.backgroundColor = Color.clear;
            captureCamera.cullingMask = 1 << layer;
            captureCamera.useOcclusionCulling = false;
            captureCamera.allowHDR = false;
            captureCamera.allowMSAA = false;
            var cameraData = captureCamera.GetUniversalAdditionalCameraData();
            cameraData.SetRenderer(rendererIndex);
            cameraData.renderShadows = false;
            cameraData.renderPostProcessing = false;
            cameraData.requiresColorOption = CameraOverrideOption.Off;
            cameraData.requiresDepthOption = CameraOverrideOption.Off;
            return captureCamera;
        }

        private void CreateIndividualCapture(int layer, Texture displayNormal)
        {
            SetCaptureUv(FullTextureUv);
            captureCamera = CreateCaptureCamera(stage.transform, captureRendererIndex, layer, "Character Pixel Camera");
            int areaPass = worldMaterial.FindPass("RealtimePixelAreaResolve");
            bool useArea = areaResolveAt128 && activeCaptureResolution == 128 && displayNormal == null &&
                areaPass >= 0 && SystemInfo.supportedRenderTargetCount >= 2;
            // D3D12에서 독립 MRT 출력이 잘리지 않도록 축소와 외곽선에 같은 크기의 깊이 버퍼 공유
            colorTarget = MakeTarget("Character Pixel Color", RenderTextureReadWrite.sRGB,
                CaptureDepthBits, activeCaptureResolution);
            if (displayNormal == null)
            {
                normalTarget = MakeTarget("Character Pixel Normal", RenderTextureReadWrite.Linear,
                    mrtCapture != null ? 0 : CaptureDepthBits, activeCaptureResolution);
                if (useArea)
                    CreateAreaResolve(areaPass);
                if (mrtCapture != null)
                    mrtNormalTarget = RTHandles.Alloc(areaNormalSource != null ? areaNormalSource : normalTarget);
                displayNormal = normalTarget;
            }
            captureRequest = new UniversalRenderPipeline.SingleCameraRequest { destination = areaColorSource != null ? areaColorSource : colorTarget };
            if (!RenderPipeline.SupportsRenderRequest(captureCamera, captureRequest))
                throw new InvalidOperationException("현재 렌더 파이프라인에서 캐릭터 픽셀 카메라를 사용할 수 없습니다");
            worldMaterial.SetTexture(MainTex, colorTarget);
            worldMaterial.SetTexture(NormalMap, displayNormal);
            CreateOutline();
            if (revealMaterial != null)
                revealMaterial.SetTexture(MainTex, outlinedColorTarget != null ? outlinedColorTarget : colorTarget);
        }

        private void CreateAreaResolve(int pass)
        {
            int sourceSize = activeCaptureResolution * 2;
            areaColorSource = MakeTarget("Character Pixel Area Source Color", RenderTextureReadWrite.sRGB,
                CaptureDepthBits, sourceSize);
            areaNormalSource = MakeTarget("Character Pixel Area Source Normal", RenderTextureReadWrite.Linear,
                mrtCapture != null ? 0 : CaptureDepthBits, sourceSize);

            var input = new MaterialPropertyBlock();
            input.SetTexture(PixelCaptureColor, areaColorSource);
            input.SetTexture(PixelCaptureNormal, areaNormalSource);
            areaResolveCommands = new CommandBuffer { name = "Character Pixel Area Resolve" };
            areaResolveCommands.SetRenderTarget(
                new RenderTargetIdentifier[] { colorTarget, normalTarget }, colorTarget);
            // 이전 렌더의 Scissor Rect를 독립 타깃에 적용하지 않도록 해제
            areaResolveCommands.DisableScissorRect();
            areaResolveCommands.SetViewport(new Rect(0f, 0f, activeCaptureResolution, activeCaptureResolution));
            areaResolveCommands.DrawProcedural(Matrix4x4.identity, worldMaterial, pass, MeshTopology.Triangles, 3, 1, input);
        }

        private void CreateMrtMaterials()
        {
#if UNITY_EDITOR
            if (!inspectorCapture && EditorForceSeparateCapture)
                return;
#endif
            var feature = CharacterPixelCaptureFeature.Active;
            if (SystemInfo.supportedRenderTargetCount < 2 ||
                feature == null || !feature.isActive || feature.CaptureShader == null || !feature.CaptureShader.isSupported)
                return;

            foreach (var materials in sourceMaterials)
                foreach (var material in materials)
                    if (material == null || material.shader.name != "Unlit/Texture" ||
                        material.renderQueue != (int)RenderQueue.Geometry)
                        return;

            // 원본 색 텍스처와 UV 설정을 캡처 리그의 MRT 머티리얼에 복사
            mrtMaterials = new Dictionary<Material, Material>();
            for (int index = 0; index < captureRenderers.Length; index++)
            {
                var sources = sourceMaterials[index];
                var targets = new Material[sources.Length];
                for (int slot = 0; slot < sources.Length; slot++)
                {
                    var source = sources[slot];
                    if (!mrtMaterials.TryGetValue(source, out var target))
                    {
                        target = new Material(feature.CaptureShader)
                        {
                            mainTexture = source.mainTexture,
                            mainTextureScale = source.mainTextureScale,
                            mainTextureOffset = source.mainTextureOffset
                        };
                        target.SetFloat(NormalLightingSteps, 4f);
                        // 본체와 동일한 원본 UV를 쓰는 재질만 연결해 장비의 별도 텍스처를 보호
                        if (materialMask != null && maskSource != null && source.mainTexture == maskSource
#if UNITY_EDITOR
                            && (EditorMaskAllowed?.Invoke(materialMask) ?? true)
#endif
                            )
                        {
                            target.SetTexture(MaterialMask, materialMask);
                            maskBound = true;
                        }
                        mrtMaterials.Add(source, target);
                    }
                    targets[slot] = target;
                }
                captureRenderers[index].sharedMaterials = targets;
            }

            mrtCapture = feature;
            if (materialMask != null && !maskBound)
                Debug.LogWarning("캐릭터 재질 마스크의 원본 텍스처가 캡처 리그와 일치하지 않습니다", this);
        }

        internal void BindAtlas(RenderTexture displayColor, RenderTexture displayNormal, Vector4 uv)
        {
            SetCaptureUv(uv);
            worldMaterial.SetTexture(MainTex, displayColor);
            worldMaterial.SetTexture(NormalMap, displayNormal);
            if (revealMaterial == null)
                return;

            revealMaterial.SetTexture(MainTex, displayColor);
        }

        private void SetCaptureUv(Vector4 uv)
        {
            if (mrtMaterials != null)
                foreach (var material in mrtMaterials.Values)
                    material.SetVector(PixelAtlasUv, uv);
            worldMaterial.SetVector(PixelAtlasUv, uv);
            if (revealMaterial != null)
                revealMaterial.SetVector(PixelAtlasUv, uv);
        }

        internal void DrawAtlasOutline(RasterCommandBuffer commands, MaterialPropertyBlock input)
        {
            commands.DrawProcedural(Matrix4x4.identity, worldMaterial, outlinePass, MeshTopology.Triangles, 6, 1, input);
        }

        internal void SetCaptureVisible(bool visible)
        {
            foreach (var renderer in captureRenderers)
                renderer.forceRenderingOff = !visible;
        }

        internal void FallbackFromAtlas()
        {
            atlasUnavailable = true;
            ReleaseCapture();
        }

        private void RenderPose()
        {
            var captureColor = areaColorSource != null ? areaColorSource : colorTarget;
            var captureNormal = areaNormalSource != null ? areaNormalSource : normalTarget;
            if (!EnsureTarget(colorTarget) || !EnsureTarget(normalTarget) ||
                !EnsureTarget(areaColorSource) || !EnsureTarget(areaNormalSource))
                throw new InvalidOperationException($"{activeCaptureResolution}×{activeCaptureResolution} 캐릭터 캡처 텍스처를 만들 수 없습니다");

            try
            {
                SetCaptureVisible(true);

                captureRequest.destination = captureColor;
                if (mrtCapture == null || !mrtCapture.TryCapture(captureCamera, captureRequest, mrtNormalTarget))
                {
                    if (mrtNormalTarget != null)
                    {
                        for (int index = 0; index < captureRenderers.Length; index++)
                            captureRenderers[index].sharedMaterials = sourceMaterials[index];
                        ReleaseMrtCapture();
                        captureNormal.Release();
                        captureNormal.depth = CaptureDepthBits;
                        if (!captureNormal.Create())
                            throw new InvalidOperationException("대체 노멀 캡처 텍스처를 만들 수 없습니다");
                    }

                    RenderPipeline.SubmitRenderRequest(captureCamera, captureRequest);
                    if (normalTarget != null)
                    {
                        for (int index = 0; index < captureRenderers.Length; index++)
                            captureRenderers[index].sharedMaterials = normalMaterials[index];

                        captureRequest.destination = captureNormal;
                        RenderPipeline.SubmitRenderRequest(captureCamera, captureRequest);
                    }
                }
            }
            finally
            {
                for (int index = 0; index < captureRenderers.Length; index++)
                {
                    if (mrtCapture == null && normalTarget != null)
                        captureRenderers[index].sharedMaterials = sourceMaterials[index];
                    captureRenderers[index].forceRenderingOff = true;
                }
            }

            if (areaResolveCommands != null)
                ExecuteCapturePass(areaResolveCommands, colorTarget.sRGB);

            if (outlineCommands != null)
            {
                if ((!outlinedColorTarget.IsCreated() && !outlinedColorTarget.Create()) ||
                    (!outlinedNormalTarget.IsCreated() && !outlinedNormalTarget.Create()))
                    throw new InvalidOperationException("캐릭터 픽셀 외곽선 텍스처를 만들 수 없습니다");

                ExecuteCapturePass(outlineCommands, outlinedColorTarget.sRGB);
            }
        }

        private static bool EnsureTarget(RenderTexture target) =>
            target == null || target.IsCreated() || target.Create();

        private static void ExecuteCapturePass(CommandBuffer commands, bool sRgb)
        {
            bool previousSrgbWrite = GL.sRGBWrite;
            try
            {
                GL.sRGBWrite = sRgb;
                Graphics.ExecuteCommandBuffer(commands);
            }
            finally
            {
                GL.sRGBWrite = previousSrgbWrite;
            }
        }

        private void CreateOutline()
        {
            if (normalTarget == null || SystemInfo.supportedRenderTargetCount < 2 ||
                !worldMaterial.HasProperty(OutlineWidth) || worldMaterial.GetFloat(OutlineWidth) < 1f)
                return;

            if (outlinePass < 0)
                return;

            outlinedColorTarget = MakeTarget("Character Pixel Outlined Color", RenderTextureReadWrite.sRGB, 0, activeCaptureResolution);
            outlinedNormalTarget = MakeTarget("Character Pixel Outlined Normal", RenderTextureReadWrite.Linear, 0, activeCaptureResolution);
            worldMaterial.SetTexture(MainTex, outlinedColorTarget);
            worldMaterial.SetTexture(NormalMap, outlinedNormalTarget);

            // 카메라 캡처 결과에서 색과 외곽선 노멀을 함께 합성
            var input = new MaterialPropertyBlock();
            input.SetTexture(PixelCaptureColor, colorTarget);
            input.SetTexture(PixelCaptureNormal, normalTarget);
            input.SetVector(PixelCaptureSize, new Vector4(activeCaptureResolution, activeCaptureResolution, 0f, 0f));
            outlineCommands = new CommandBuffer { name = "Character Pixel Outline" };
            var outputs = new RenderTargetIdentifier[] { outlinedColorTarget, outlinedNormalTarget };
            outlineCommands.SetRenderTarget(outputs, colorTarget);
            outlineCommands.DisableScissorRect();
            outlineCommands.SetViewport(new Rect(0f, 0f, activeCaptureResolution, activeCaptureResolution));
            outlineCommands.DrawProcedural(Matrix4x4.identity, worldMaterial, outlinePass, MeshTopology.Triangles, 3, 1, input);
        }

        private Mesh BuildQuad()
        {
            float size = Resolution / pixelsPerUnit;
            Vector2 bottom = -pivot / pixelsPerUnit;
            return new Mesh
            {
                name = "Character Pixel Quad",
                vertices = new[]
                {
                    new Vector3(bottom.x, bottom.y, 0f), new Vector3(bottom.x, bottom.y + size, 0f),
                    new Vector3(bottom.x + size, bottom.y + size, 0f), new Vector3(bottom.x + size, bottom.y, 0f)
                },
                uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right },
                triangles = new[] { 0, 1, 2, 0, 2, 3 }
            };
        }

        private Material MakeDisplayMaterial(Material source)
        {
            var material = new Material(source);
            material.SetFloat(RealtimePixel, 1f);
            return material;
        }

        internal static RenderTexture MakeTarget(
            string textureName, RenderTextureReadWrite colorSpace, int depthBits = CaptureDepthBits, int size = Resolution)
        {
            return new RenderTexture(size, size, depthBits, RenderTextureFormat.ARGB32, colorSpace)
            {
                name = textureName,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
        }

        private static float CaptureYaw(FacingDirection facing)
        {
            return facing switch
            {
                FacingDirection.Front => 180f,
                FacingDirection.Back => 0f,
                FacingDirection.SideLeft => 247f,
                _ => 113f
            };
        }

        private void ReleaseCaptureOutput()
        {
            if (footShadow != null && !ReferenceEquals(shadowSource, null))
            {
                footShadow.SetPropertyBlock(originalShadow.isEmpty ? null : originalShadow);
                shadowBlock.Clear();
            }
            shadowSource = null;
            if (atlas != null)
                atlas.Release(atlasSlot);
            atlas = null;
            atlasSlot = null;
            outlineCommands?.Release();
            outlineCommands = null;
            areaResolveCommands?.Release();
            areaResolveCommands = null;
            ReleaseMrtNormalTarget();
            ReleaseOwnedObject(areaColorSource);
            ReleaseOwnedObject(areaNormalSource);
            areaColorSource = null;
            areaNormalSource = null;
            ReleaseOwnedObject(colorTarget);
            ReleaseOwnedObject(normalTarget);
            ReleaseOwnedObject(outlinedColorTarget);
            ReleaseOwnedObject(outlinedNormalTarget);
            if (captureCamera != null)
                ReleaseOwnedObject(captureCamera.gameObject);
            captureCamera = null;
            captureRequest = null;
            colorTarget = null;
            normalTarget = null;
            outlinedColorTarget = null;
            outlinedNormalTarget = null;
            if (worldView != null)
                worldView.enabled = false;
            if (revealView != null)
                revealView.enabled = false;
            HasCapture = false;
        }

        private void ReleaseCapture()
        {
            ReleaseCaptureOutput();
            ReleaseMrtCapture();
            rightWrist = null;
            ReleaseOwnedObject(stage);
            if (worldView != null)
            {
                worldView.sharedMaterial = worldSource;
                if (worldMesh != null)
                    worldMesh.sharedMesh = null;
            }
            if (revealView != null)
            {
                revealView.sharedMaterial = revealSource;
                if (revealMesh != null)
                    revealMesh.sharedMesh = null;
            }
            ReleaseOwnedObject(worldMaterial);
            ReleaseOwnedObject(revealMaterial);
            ReleaseOwnedObject(normalMaterial);
            ReleaseOwnedObject(quad);
            stage = null;
            captureNormalOverride = null;
            worldMaterial = null;
            revealMaterial = null;
            normalMaterial = null;
            quad = null;
            previousClip = null;
            previousFrame = -1;
            previousSampleTime = -1f;
            visibleLine = FishingStage.Idle;
            fishingRod = null;
            rodRenderer = null;
            visibleWeapon = null;
            visibleTool = default;
            visibleTwoHanded = false;
            visibleFingerGrip = false;
            bowHand = null;
            stringGrip = -1;
            gripMesh = null;
            equipmentGrip = null;
            retarget = null;
            rightGrip = leftGrip = -1;
            rigRestPose = rightFingers = leftFingers = Array.Empty<RestTransform>();
            hoeCarryArm = hoeCarryFingers = hoeFreeArm = Array.Empty<RestTransform>();
            restSkins = Array.Empty<(SkinnedMeshRenderer, bool)>();
            heldWeapons.Clear();
            heldTools.Clear();
            sickle = null;
            bowSocket = null;
            arrowOnString = null;
            bowString = null;
            bowDraw = -1;
        }

        private void ReleaseMrtNormalTarget()
        {
            mrtNormalTarget?.Release();
            mrtNormalTarget = null;
        }

        private void ReleaseMrtCapture()
        {
            ReleaseMrtNormalTarget();
            mrtCapture = null;
            maskBound = false;
            if (worldMaterial != null)
                worldMaterial.SetFloat(HasMaterialMask, 0f);
            if (mrtMaterials == null)
                return;

            foreach (var material in mrtMaterials.Values)
                ReleaseOwnedObject(material);
            mrtMaterials = null;
        }

        private void ReleaseOwnedObject(UnityEngine.Object instance)
        {
            if (instance == null)
                return;
            if (instance is RenderTexture texture)
                texture.Release();
#if UNITY_EDITOR
            if (inspectorCapture)
            {
                DestroyImmediate(instance);
                return;
            }
#endif
            Destroy(instance);
        }

        internal static void ReleaseTarget(RenderTexture target)
        {
            if (target == null)
                return;

            target.Release();
            Destroy(target);
        }
    }
}
