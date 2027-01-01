using System.Collections.Generic;
using Eremorrow.Application.World;
using Eremorrow.Presentation.Characters;
using Eremorrow.Presentation.Bootstrap;
using UnityEngine;

namespace Eremorrow.Presentation.World
{
    internal sealed partial class WorldStoryView
    {
        private sealed class RegionalView
        {
            internal readonly View view;
            internal readonly VillageActor actor;
            internal readonly ResidentSimulationLod simulation = new(54f, 64f, .5);
            internal long visualAt = -1;
            internal long lastAt = -1;
            internal long optionMinute = -1;
            internal int optionRevision = -1;
            internal bool wasInteracting;

            internal RegionalView(View view, VillageActor actor) { this.view = view; this.actor = actor; }
        }

        private readonly Dictionary<VillageActor, RegionalView> regionalViews = new();
        private RegionalRoutineCatalog regionalCatalog;
        private readonly List<RegionalView> independentResidents = new();

        // 작업대와 접수대는 고정된 이야기 지점이다. 주민은 일과와 대화 점유 위치를 따로 쓴다.
        private void BindRegionalResidents(WorldStoryAssets catalog, Transform parent)
        {
            foreach (var entry in catalog.RegionalResidents)
            {
                if (!VillageActors.IsNpc(entry.actor) || entry.prefab == null ||
                    !entry.prefab.TryGetComponent<CharacterAnimationDriver>(out _))
                {
                    Debug.LogError("지역 주민 표시 에셋 확인 필요 " + entry.actor, this);
                    continue;
                }
                var entity = Instantiate(entry.prefab, parent, false);
                entity.SetActive(false);
                entity.name = LifeCatalog.ActorName(entry.actor);
                entity.layer = LayerMask.NameToLayer(NpcCollision.LayerName);
                foreach (var collider in entity.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                if (!entity.TryGetComponent<CharacterNameTag>(out var tag))
                    tag = entity.AddComponent<CharacterNameTag>();
                tag.SetDisplayName(entity.name);
                var body = entity.AddComponent<CapsuleCollider>();
                body.center = Vector3.up * .7f;
                body.radius = .23f;
                body.height = 1.4f;
                var trigger = entity.AddComponent<CapsuleCollider>();
                trigger.center = Vector3.up * .7f;
                trigger.radius = .35f;
                trigger.height = 1.4f;
                trigger.isTrigger = true;
                entity.AddComponent<WorldLifeTarget>().Configure(LifeTargetKind.Resident, (int)entry.actor,
                    entity.name, 2.35f);
                var driver = entity.GetComponent<CharacterAnimationDriver>();
                driver.SetLocomotionState(LocomotionState.Idle);
                driver.TrySetFacingDirection(FacingDirection.Front);
                independentResidents.Add(new RegionalView(new View
                {
                    root = entity, animation = driver, guard = -1, regional = true
                }, entry.actor));
            }
        }

        internal Transform RegionalActorTransform(VillageActor actor) => regionalViews.TryGetValue(actor, out var view)
            ? view.view.root.transform : null;

        internal void DrawRegionalResidents(WorldLife life, Vector3 observer)
        {
            var catalog = life.World.RegionalRoutines;
            if (regionalCatalog != catalog)
            {
                regionalViews.Clear();
                regionalCatalog = catalog;
                foreach (var resident in independentResidents)
                    if (!catalog.Contains(resident.actor) || !regionalViews.TryAdd(resident.actor, resident))
                        Debug.LogError("지역 주민 일과 연결 확인 필요 " + resident.actor, this);
                foreach (var view in views)
                {
                    var actor = WorldLife.ActorAtStoryPlace(view.place);
                    view.regional = view.guard < 0 && view.animation != null && catalog.Contains(actor);
                    if (view.regional) regionalViews.Add(actor, new RegionalView(view, actor));
                }
            }

            foreach (var resident in regionalViews.Values)
                DrawRegionalResident(life, resident, observer);
        }

        internal void DrawActiveSecurityActors(WorldLife life, Vector3 observer)
        {
            var simulation = GameBootstrap.CurrentSession?.Simulation;
            var security = simulation?.Security;
            if (security == null) return;
            foreach (var view in views)
            {
                if (view.regional || view.guard >= 0 || view.target == null || !view.target.IsResident) continue;
                var actor = WorldLife.ActorAtStoryPlace(view.place);
                if (actor == default || !security.IsActiveResponder(actor)) continue;
                if (!simulation.Presence.TryGet(actor, out var pose) || !pose.Available ||
                    pose.Location.SpaceId != ResidentSpaces.World)
                    continue;
                var previous = view.root.transform.position;
                var current = ResidentWorldLocation.Point(pose.Location);
                view.root.transform.position = current;
                if (!view.root.activeSelf && (current - observer).sqrMagnitude <= 64f * 64f)
                    view.root.SetActive(true);
                if (view.root.activeSelf && view.animation != null)
                {
                    var direction = current - previous;
                    direction.y = 0f;
                    var walking = pose.Activity == VillageActivity.Walking || direction.sqrMagnitude > .000001f;
                    view.animation.SetLocomotionState(walking ? LocomotionState.Walk : LocomotionState.Idle);
                    if (walking && direction.sqrMagnitude > .000001f && worldCamera != null)
                        view.animation.FaceWorldDirection(direction, worldCamera.transform);
                }
            }
        }

        private void DrawRegionalResident(WorldLife life, RegionalView resident, Vector3 observer)
        {
            var view = resident.view;
            var root = view.root;
            var previous = root.transform.position;
            var distanceSquared = (previous - observer).sqrMagnitude;
            var simulation = GameBootstrap.CurrentSession?.Simulation;
            var securityActive = simulation?.Security?.IsActiveResponder(resident.actor) == true;
            var interacting = WorldLifeView.HasResidentInteraction(resident.actor) || securityActive;
            var revision = simulation != null ? unchecked(life.Revision + simulation.Security.Revision) : life.Revision;
            var realTime = Time.unscaledTimeAsDouble;
            if (!resident.simulation.ShouldRefresh(realTime, revision, distanceSquared, interacting || resident.wasInteracting)) return;
            resident.wasInteracting = interacting;

            var now = life.Now;
            if (simulation == null || !simulation.Presence.TryGet(resident.actor, out var pose))
            {
                if (root.activeSelf) root.SetActive(false);
                return;
            }
            var current = ResidentWorldLocation.Point(pose.Location);
            resident.simulation.Refresh(realTime, revision, root.activeSelf ? distanceSquared : (current - observer).sqrMagnitude,
                interacting);
            var near = resident.simulation.Mode == ResidentSimulationMode.Near;
            resident.lastAt = now;
            var visible = near && pose.Available && pose.Location.SpaceId == ResidentSpaces.World &&
                (current - observer).sqrMagnitude <= 64f * 64f;
            if (!visible)
            {
                if (root.activeSelf) root.SetActive(false);
                root.transform.position = current;
                return;
            }

            var walking = pose.Activity == VillageActivity.Walking;
            root.transform.position = current;
            var direction = root.transform.position - previous;
            direction.y = 0f;
            if (!WorldLifeView.ApplyInteractionFacing(resident.actor, view.animation, worldCamera))
            {
                view.animation.SetLocomotionState(walking && direction.sqrMagnitude > .000001f ? LocomotionState.Walk : LocomotionState.Idle);
                if (walking && direction.sqrMagnitude > .000001f && worldCamera != null)
                    view.animation.FaceWorldDirection(direction, worldCamera.transform);
            }

            var minute = now / WorldClock.MillisecondsPerMinute;
            if (view.target != null && (!root.activeSelf || resident.optionMinute != minute || resident.optionRevision != life.Revision))
            {
                view.target.SetOptions(life, life.StationActions(view.place));
                resident.optionMinute = minute;
                resident.optionRevision = life.Revision;
            }
            if (!root.activeSelf) root.SetActive(true);
        }
    }
}
