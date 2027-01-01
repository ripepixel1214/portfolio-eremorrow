using System;
using System.Collections.Generic;
using Eremorrow.Application.Persistence;

namespace Eremorrow.Application.World
{
    /// <summary>월드 시각에 맞춰 예약된 이벤트를 실행한다</summary>
    public sealed class WorldSimulation
    {
        private readonly WorldEventQueue events;
        private readonly Dictionary<VillageActor, (ResidentAi Ai, int Event)> residents = new();
        private int revision;

        public long SimulatedThrough => events.Now;
        public int Revision => unchecked(revision + Village.Revision + (Security?.Revision ?? 0));
        public long ProcessedEventCount { get; private set; }
        public int ScheduledEventCount => events.Count;
        internal VillageEconomy Village { get; }
        public WorldLife Life { get; }
        public WorldSecurity Security { get; }
        public ResidentRegistry ResidentRegistry { get; }
        public ResidentActivitySystem ResidentActivities { get; }
        public ResidentPresenceQuery Presence { get; }
        public ResidentWorldDefinition ResidentWorld { get; }
        public bool IsReplica => events.IsReplica;
        internal ResidentRoutineDirector Director { get; }
        internal RegionalRoutineDirector RegionalDirector { get; }
        internal ResidentWorldNavigator Navigator { get; }
        internal ResidentSpecialDirector SpecialDirector { get; }

        /// <summary>처리한 이벤트와 월드 시각을 알린다</summary>
        public event Action<WorldEvent, long> EventProcessed;

        internal WorldSimulation(PlayerLifeRules rules, GameplayCatalog catalog, WorldRules world, DialogueCatalog dialogue, long now,
            bool isReplica = false, ResidentWorldDefinition residentWorld = null, int weatherSeed = 0)
            : this(rules, catalog, world, dialogue, now, null, null, isReplica, residentWorld, weatherSeed)
        {
            AdvanceTo(now);
        }

        internal WorldSimulation(PlayerLifeRules rules, GameplayCatalog catalog, WorldRules world, DialogueCatalog dialogue, WorldSaveData saved, PlayerSaveData personal,
            bool isReplica = false, ResidentWorldDefinition residentWorld = null)
            : this(rules, catalog, world, dialogue, SavedTime(saved.village), saved, personal, isReplica, residentWorld, saved.weatherSeed)
        {
        }

        private WorldSimulation(PlayerLifeRules rules, GameplayCatalog catalog, WorldRules world, DialogueCatalog dialogue, long now,
            WorldSaveData savedWorld, PlayerSaveData personal, bool isReplica, ResidentWorldDefinition residentWorld, int weatherSeed)
        {
            events = new WorldEventQueue(now, isReplica);
            ResidentWorld = residentWorld ?? ResidentWorldDefinition.Empty;
            var saved = savedWorld?.village;
            Village = new VillageEconomy(catalog, world, events, saved, personal?.bag ?? default);
            Life = new WorldLife(rules, catalog, world, dialogue, events, Village, HasActiveRoutineAt, savedWorld, personal, isReplica,
                (actor, at) => Director?.RunDaily(actor, at), ResidentWorld.HasAuthoredData, weatherSeed);
            var legacyRestore = savedWorld != null && savedWorld.ResidentAIMigrationRequired;
            if (legacyRestore && Village.Workbench.hasJob)
                Village.AdoptLegacyResidentOperation(Village.Workbench.worker);
            var residentSave = savedWorld == null || legacyRestore
                ? ResidentWorld.HasAuthoredData
                    ? ResidentRoutineMigration.Build(world, ResidentWorld, saved, Village, Life, now)
                    : new ResidentSimulationSave { catalogVersion = ResidentWorld.Places.Version }
                : savedWorld.residentAI;
            if (legacyRestore)
            {
                residentSave.legacyFollowers = savedWorld.residentAI.legacyFollowers;
                residentSave.interactionLeases = savedWorld.residentAI.interactionLeases;
            }
            var regionalActors = Array.Empty<VillageActor>();
            if (ResidentWorld.HasAuthoredData)
            {
                residentSave = ResidentRoutineMigration.ExpandPilot(world, ResidentWorld, residentSave, Life, now, isReplica);
                regionalActors = RegionalRoutineDirector.ManagedActors(world, ResidentWorld);
                residentSave = ResidentRoutineMigration.ExpandRegional(world, ResidentWorld, residentSave, Life, now,
                    isReplica, regionalActors);
            }
            else if (residentSave.residents == null || residentSave.residents.Length != 0)
                throw new ArgumentException("작성된 경로 없이 공통 주민 활동을 복원할 수 없습니다");
            var geometryChanged = savedWorld != null && !isReplica && ResidentWorld.HasAuthoredData &&
                ResidentWorld.GeometryRevision.Length != 0 && residentSave.geometryVersion != ResidentWorld.GeometryRevision;
            if (isReplica && ResidentWorld.HasAuthoredData && residentSave.geometryVersion != ResidentWorld.GeometryRevision)
                throw new ArgumentException("동기화 주민 충돌 지형 버전 불일치");
            if (geometryChanged)
            {
                // 장거리 탐색 자료만 폐기하고 진행 중인 활동은 기존 통행 검증 경로로 처리
                foreach (var state in residentSave.residents) state.journey = null;
                residentSave.navigationBudgetMinute = -1;
                residentSave.navigationRemainingExpansions = 0;
                residentSave.navigationRemainingProbes = 0;
            }
            ResidentRegistry = new ResidentRegistry(residentSave);
            ResidentActivities = new ResidentActivitySystem(ResidentRegistry, ResidentWorld.Places, events, !isReplica);
            // 디렉터 생성 전에 치안 저장 복원, 소유 주민 확정, 활동 핸들러 등록을 먼저 마침
            Security = new WorldSecurity(this, world, events, savedWorld?.security);

            InnkeeperAi greta = null;
            if (ResidentWorld.HasAuthoredData)
            {
                Director = new ResidentRoutineDirector(this, world, events);
                Navigator = new ResidentWorldNavigator(this);
                RegionalDirector = new RegionalRoutineDirector(this, world, events, regionalActors);
                SpecialDirector = new ResidentSpecialDirector(this, world, events);
                Village.ConnectLife(Life, () => Director.IsShopOpen);
            }
            else
            {
                // 작성된 월드가 없는 순수 코드 검사용 이전 일과 경로
                greta = new InnkeeperAi(VillageActor.Greta, world, Life, Village,
                    saved?.greta ?? AtHome(VillagePlace.GretaHome, VillageOccupation.Innkeeper, now));
                var thoma = new ArtisanAi(VillageActor.Thoma, world, Life, Village,
                    saved?.thoma ?? AtHome(VillagePlace.ThomaHome, VillageOccupation.Artisan, now));
                if (saved != null)
                {
                    ValidateResident(greta.State, VillageOccupation.Innkeeper, now);
                    ValidateResident(thoma.State, VillageOccupation.Artisan, now);
                    ValidateWorkshopRoutine(thoma.State);
                }
                Village.ConnectLife(Life, () => greta.IsOpen);
                RegisterRoutine(greta);
                RegisterRoutine(thoma);
            }
            Presence = new ResidentPresenceQuery(this, residentSave, events);
            Life.ConnectResidentPresence(Presence, ResidentWorld);
            Life.ConnectSecurityObserver(Security);
            Life.SecurityActionHandler = ApplySecurityCooperativeAction;
            if (RegionalDirector != null)
            {
                Life.ConnectRegionalPoseReader(RegionalDirector.TryPose);
                Life.ConnectFreightCarrierReader(ReadCarrierPose);
            }
            // Presence와 Navigator 생성 후 치안 교차 검증과 이벤트 구독을 일과 디렉터보다 먼저 연결
            Security.Connect(geometryChanged);
            Director?.Connect(geometryChanged);
            Navigator?.Connect(residentSave);
            RegionalDirector?.Connect();
            SpecialDirector?.Connect();
            if (!isReplica)
            {
                ResidentActivities.StateChanged += ExchangeDuringMeeting;
                foreach (var resident in ResidentRegistry.Residents)
                    SynchronizeResidentMeeting(resident.Id, now, false);
            }
            if (isReplica) return;
            if (SpecialDirector != null)
            {
                Life.SpecialStoryChanged += SpecialDirector.Synchronize;
                SpecialDirector.Synchronize(VillageActor.Roan, now);
                SpecialDirector.Synchronize(VillageActor.Traveler, now);
            }
            if (Director == null)
            {
                Village.ResidentWorkCompleted += CompleteResidentWork;
                Village.ResidentWorkInterrupted += ResumeRoutine;
                Life.ResidentChanged += ReplanResident;
            }
            Life.InitializeAuthority();
            if (ResidentWorld.HasAuthoredData)
                Life.InitializeVillageFences(ResidentWorld.Geometry.FenceSeeds);
            if (greta != null && saved != null && greta.State.activity == VillageActivity.Lunch &&
                greta.State.place == VillagePlace.Inn && greta.OnDuty(now))
                ResumeRoutine(greta.Actor, now);
            Village.ScheduleInitialEvents();
            Life.ScheduleInitialEvents();
            Security.ScheduleInitialEvents();
            ResidentActivities.StartScheduling();
            if (savedWorld == null && ResidentWorld.HasAuthoredData)
                Life.PrepareResidentDialogue();
            if (savedWorld != null && Navigator != null) ResidentActivities.InvalidateMovement(now);
            if (geometryChanged && Director != null)
            {
                bool IsValidWorldAnchor(ResidentLocation loc) =>
                    Director.CanTraverseMovementPoint(loc) &&
                    ResidentWorld.Geometry.TryCapsuleSupport(loc, ResidentRoutineDirector.Clearance, loc.Position.y + .35f, out var anchorSupport) &&
                    float.IsFinite(anchorSupport) &&
                    MathF.Abs(loc.Position.y - anchorSupport) <= .35f;

                foreach (var resident in ResidentRegistry.Residents)
                {
                    if (!resident.RoutineEnabled || resident.HasActiveAction || resident.PlaceId.Length != 0 ||
                        resident.StationaryLocation.SpaceId != ResidentSpaces.World ||
                        IsValidWorldAnchor(resident.StationaryLocation))
                        continue;

                    var actor = (VillageActor)resident.Id.Value;
                    Presence.Interactions.ReleaseResident(actor);
                    ResidentPlace anchor = null;
                    var found = RegionalDirector != null && RegionalDirector.Owns(actor)
                        ? RegionalDirector.TryFindSafeAnchor(resident, now, IsValidWorldAnchor, out anchor)
                        : SpecialDirector != null && SpecialDirector.Owns(actor)
                            ? SpecialDirector.TryFindSafeAnchor(resident, IsValidWorldAnchor, out anchor)
                            : Director.TryFindSafeAnchor(resident, out anchor);
                    if (!found || !ResidentActivities.Relocate(resident.Id, anchor.Location, anchor.Id, now))
                        throw new ArgumentException("변경된 지형에서 주민의 이전 체류 위치를 복원할 수 없습니다: " + resident.Id.Value);
                }
            }
        }

        private FreightCarrierPose? ReadCarrierPose(VillageActor actor)
        {
            var id = ResidentId.FromActor(actor);
            if (RegionalDirector == null || !RegionalDirector.Owns(actor) ||
                !ResidentRegistry.TryGet(id, out var resident) ||
                !ResidentActivities.TryGetMotion(id, SimulatedThrough, out var location, out var facing, out var moving))
                return null;
            return new FreightCarrierPose(resident.PlaceId, location.Position, facing, moving, resident.HeldAt >= 0);
        }

        private void ExchangeDuringMeeting(ResidentId id, long at) => SynchronizeResidentMeeting(id, at, true);

        private void SynchronizeResidentMeeting(ResidentId id, long at, bool exchangeKnownIncidents)
        {
            Life.PruneResidentDialogues(meeting =>
                ResidentRegistry.TryGet(ResidentId.FromActor(meeting.speaker), out var first) &&
                ResidentRegistry.TryGet(ResidentId.FromActor(meeting.listener), out var second) &&
                first.State.action.meetingId == meeting.meetingId && second.State.action.meetingId == meeting.meetingId);
            if (!ResidentRegistry.TryGet(id, out var resident) || resident.HeldAt >= 0 ||
                resident.Phase != ResidentActionPhase.Performing) return;
            var action = resident.State.action;
            if (action.partnerId == 0 || action.meetingId.Length == 0 ||
                !ResidentRegistry.TryGet(new ResidentId(action.partnerId), out var partner) ||
                partner.Phase != ResidentActionPhase.Performing || partner.HeldAt >= 0 ||
                partner.State.action.partnerId != id.Value || partner.State.action.meetingId != action.meetingId)
                return;
            var distance = resident.StationaryLocation.Position.DistanceTo(partner.StationaryLocation.Position);
            var policy = Life.World.ResidentPolicy;
            var beganAt = Math.Max(action.arrivesAt, partner.State.action.arrivesAt);
            var rebuiltPresentation = false;
            if (resident.StationaryLocation.SpaceId == partner.StationaryLocation.SpaceId &&
                distance >= policy.meetingMinDistance && distance <= policy.meetingMaxDistance &&
                at - beganAt < policy.meetingEndMinutes * WorldClock.MillisecondsPerMinute)
                rebuiltPresentation = Life.ObserveResidentMeeting(action.meetingId, (VillageActor)id.Value, (VillageActor)partner.Id.Value, beganAt);
            if (exchangeKnownIncidents && !rebuiltPresentation)
                Life.ExchangeKnownIncidents((VillageActor)id.Value, (VillageActor)partner.Id.Value, at);
        }

        /// <summary>주민의 현재 장소와 행동을 반환한다</summary>
        public ResidentState GetResident(VillageActor actor) => Director != null ? Director.Project(actor) :
            residents.TryGetValue(actor, out var entry) ? entry.Ai.State : throw new ArgumentOutOfRangeException(nameof(actor));

        /// <summary>주민이 현재 등록된 직업 일과를 따르는지 반환한다</summary>
        public bool HasActiveRoutine(VillageActor actor) => HasActiveRoutineAt(actor, SimulatedThrough);

        /// <summary>두 주민이 함께 점심을 먹는 동안 현재 발화자와 대사를 반환한다</summary>
        public bool TryGetResidentSpeech(out VillageActor speaker, out string line) =>
            TryGetResidentSpeech(out speaker, out _, out line);

        /// <summary>함께 식사하는 주민의 발화자와 상대 및 대사를 반환한다</summary>
        public bool TryGetResidentSpeech(out VillageActor speaker, out VillageActor listener, out string line)
        {
            if (Director != null) return Director.TrySpeech(out speaker, out listener, out line);
            listener = default;
            speaker = default;
            line = string.Empty;
            var thoma = GetResident(VillageActor.Thoma);
            var greta = GetResident(VillageActor.Greta);
            if (thoma.activity != VillageActivity.Lunch || greta.activity != VillageActivity.Lunch ||
                thoma.place != VillagePlace.InnTable || greta.place != VillagePlace.InnTable ||
                !HasActiveRoutine(VillageActor.Thoma) || !HasActiveRoutine(VillageActor.Greta))
                return false;

            const long minute = WorldClock.MillisecondsPerMinute;
            var elapsed = SimulatedThrough - Math.Max(thoma.beganAt, greta.beganAt);
            var policy = Life.World.ResidentPolicy;
            if (elapsed < policy.meetingStartMinutes * minute || elapsed >= policy.meetingEndMinutes * minute)
                return false;

            if (Life.TryLegacyResidentSpeech(Math.Max(thoma.beganAt, greta.beganAt), elapsed,
                out speaker, out listener, out line)) return true;
            if (elapsed < policy.meetingSpeakerSwitchMinutes * minute)
            {
                speaker = VillageActor.Greta;
                listener = VillageActor.Thoma;
                line = Life.Dialogue.Get(DialogueKey.Ambient_Greta_Lunch);
            }
            else
            {
                speaker = VillageActor.Thoma;
                listener = VillageActor.Greta;
                line = Life.Dialogue.Get(DialogueKey.Ambient_Thoma_Lunch);
            }
            return true;
        }

        private bool HasActiveRoutineAt(VillageActor actor, long at) => Director != null ? Director.OnDuty(actor, at) :
            residents.TryGetValue(actor, out var entry) && entry.Ai.OnDuty(at);

        internal void SetReplicaRevision(int version)
        {
            revision = unchecked(version - Village.Revision);
            Life.SetReplicaRevision(version);
        }

        private ResidentWorldGeometry.Preparation preparation;
        internal ResidentWorldGeometry.Preparation PreparedMovement =>
            preparation?.Due == events.Now ? preparation : null;

        /// <summary>벌목으로 인한 경로 재검사에 앞서 프레임당 한 타일까지 준비한다</summary>
        public void PrepareResidentMovement()
        {
            if (IsReplica || Navigator == null || ResidentActivities == null) return;
            long now = events.Now;
            long due = Life.NextTreeHarvest(now);
            if (preparation != null && preparation.Due != due)
            {
                preparation.Dispose();
                preparation = null;
            }
            if (due == long.MaxValue || due - now > 5 * 60000L) return;
            preparation ??= new ResidentWorldGeometry.Preparation(ResidentWorld.Geometry, due,
                ResidentActivities.UpcomingMovement(due).GetEnumerator());
            preparation.Step();
        }

        internal void AdvanceTo(long target)
        {
            if (IsReplica)
                return;
            // 개발자 시계가 되돌아가도 처리한 작업과 거래 시각은 유지
            if (target < events.Now)
                return;

            while (true)
            {
                WorldEvent worldEvent;
                long at;
                Action<long> execute;
#if UNITY_EDITOR
                using (FixedStepTrace.Measure(FixedStepTrace.Phase.Dequeue))
#endif
                {
                    if (!events.TryDequeue(target, out worldEvent, out at, out execute)) break;
                }
                events.Now = at;
#if UNITY_EDITOR
                int notifyOrder;
                using (var action = FixedStepTrace.Measure(FixedStepTrace.Phase.Execute))
                {
                    action.Event(worldEvent, at);
                    notifyOrder = action.Order;
#endif
                    execute(at);
#if UNITY_EDITOR
                }
#endif
                revision++;
                ProcessedEventCount++;
#if UNITY_EDITOR
                using var notify = FixedStepTrace.Measure(FixedStepTrace.Phase.Notify);
                notify.Event(worldEvent, at, notifyOrder);
#endif
                EventProcessed?.Invoke(worldEvent, at);
            }

            events.Now = target;
        }

        internal VillageState Capture() => new VillageState
        {
            simulatedThrough = SimulatedThrough,
            thoma = Director == null ? GetResident(VillageActor.Thoma) : default,
            greta = Director == null ? GetResident(VillageActor.Greta) : default,
            workbench = Village.Workbench,
            thomaBag = Village.ThomaBag.Capture(),
            gretaStock = Village.GretaStock.Capture()
        };

        internal SecurityWorldSave CaptureSecurity(bool network = false) => Security.Capture(network);

        private VillageResult ApplySecurityCooperativeAction(CooperativeAction action) => action.kind switch
        {
            CooperativeActionKind.SecurityComply => Security.ComplyWarning(SecurityUnitId.FromPacked(action.target)),
            CooperativeActionKind.SecurityReturnItem => Security.ReturnStolenItemOnSpot(SecurityUnitId.FromPacked(action.target)),
            CooperativeActionKind.SecuritySurrender => Security.Surrender(SecurityUnitId.FromPacked(action.target)),
            CooperativeActionKind.SecurityFlee => Security.AttemptFlee(SecurityUnitId.FromPacked(action.target)),
            CooperativeActionKind.StrikeSecurityGuard => Security.StrikeSecurityGuard(SecurityUnitId.FromPacked(action.target), (WeaponKind)action.value),
            _ => VillageResult.InvalidRequest
        };

        internal ResidentSimulationSave CaptureResidents(bool network = false)
        {
            var saved = ResidentActivities.Capture(network);
            saved.geometryVersion = ResidentWorld.GeometryRevision;
            Presence.CaptureLegacyFollowers(saved);
            Navigator?.Capture(saved, network);
            if (network) saved.interactionLeases = Presence.Interactions.Capture();
            return saved;
        }

        private void RegisterRoutine(ResidentAi ai)
        {
            if (IsReplica)
            {
                residents.Add(ai.Actor, (ai, -1));
                return;
            }
            var slot = -1;
            slot = events.Register(WorldEventKind.ResidentRoutine, at => RunRoutine(ai, slot, at), ai.Actor);
            residents.Add(ai.Actor, (ai, slot));
            events.Schedule(slot, ai.State.endsAt);
        }

        private void RunRoutine(ResidentAi ai, int slot, long at)
        {
            ai.Plan(at);
            events.Schedule(slot, ai.State.endsAt);
        }

        private void ReplanResident(VillageActor actor, long at)
        {
            Village.CancelWorkBy(actor);
            ResumeRoutine(actor, at);
        }

        private void ResumeRoutine(VillageActor actor, long at)
        {
            if (residents.TryGetValue(actor, out var entry))
            {
                RunRoutine(entry.Ai, entry.Event, at);
                revision++;
            }
        }

        private void CompleteResidentWork(VillageActor actor, long at)
        {
            if (residents.TryGetValue(actor, out var entry))
                entry.Ai.CompleteWork(at);
        }

        private void ValidateWorkshopRoutine(ResidentState thoma)
        {
            var workbench = Village.Workbench;
            var hasJob = workbench.hasJob && workbench.worker == VillageActor.Thoma;
            if ((thoma.activity == VillageActivity.Working) != hasJob ||
                hasJob && (thoma.place != VillagePlace.Workshop || thoma.endsAt != workbench.finishesAt))
            {
                throw new ArgumentException("저장된 주민의 작업 상태가 올바르지 않습니다");
            }
        }

        private static void ValidateResident(ResidentState resident, VillageOccupation occupation, long now)
        {
            const long day = WorldClock.MillisecondsPerDay;
            var walking = resident.activity == VillageActivity.Walking;
            if (resident.occupation != occupation || !Enum.IsDefined(typeof(VillagePlace), resident.place) ||
                !Enum.IsDefined(typeof(VillagePlace), resident.destination) ||
                !Enum.IsDefined(typeof(VillageActivity), resident.activity) ||
                walking == (resident.place == resident.destination) || resident.beganAt < 0 || resident.beganAt > now ||
                resident.endsAt <= now || resident.endsAt - now > day || resident.lastWorkedDay < -1 || resident.lastWorkedDay > now / day)
            {
                throw new ArgumentException("저장된 주민 일과가 올바르지 않습니다");
            }
        }

        private static ResidentState AtHome(VillagePlace place, VillageOccupation occupation, long now) => new ResidentState
        {
            occupation = occupation, place = place, destination = place, beganAt = now, endsAt = now, lastWorkedDay = -1
        };

        private static long SavedTime(VillageState saved)
        {
            if (saved == null)
                throw new ArgumentException("저장된 버들나루 상태가 없습니다");

            _ = new WorldClock(saved.simulatedThrough);
            return saved.simulatedThrough;
        }
    }
}
