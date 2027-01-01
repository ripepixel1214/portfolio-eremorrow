using System;
using System.Collections.Generic;

namespace Eremorrow.Application.World
{
    public sealed class ResidentActivityIntent
    {
        public string Kind { get; }
        public string TargetPlaceId { get; }
        public IReadOnlyList<string> SlotIds { get; }
        public long Duration { get; }
        /// <summary>월드 시계 1초당 이동 거리(m)</summary>
        public float Speed { get; }
        public float Clearance { get; }
        public long Deadline { get; }
        public bool UntilDeadline { get; }
        public int PartnerId { get; }
        public string MeetingId { get; }
        internal readonly string[] Slots;
        internal readonly string[] ExplicitEdges;
        public ResidentActivityIntent(
            string kind,
            string targetPlaceId,
            string[] slotIds,
            long duration,
            float speed,
            float clearance = .23f,
            long deadline = -1,
            bool untilDeadline = false,
            int partnerId = 0,
            string meetingId = "",
            string[] edgeIds = null)
        {
            if (string.IsNullOrWhiteSpace(kind) ||
                string.IsNullOrWhiteSpace(targetPlaceId) ||
                slotIds == null ||
                duration < 0 ||
                deadline < -1 ||
                untilDeadline && deadline < 0 ||
                partnerId < 0 ||
                meetingId == null ||
                (partnerId == 0) != (meetingId.Length == 0) ||
                !float.IsFinite(speed) ||
                speed <= 0 ||
                !float.IsFinite(clearance) ||
                clearance <= 0)
                throw new ArgumentException("유효하지 않은 활동 의도");
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var slot in slotIds)
                if (string.IsNullOrWhiteSpace(slot) || !unique.Add(slot))
                    throw new ArgumentException("중복 또는 빈 활동 슬롯");
            Kind = kind;
            TargetPlaceId = targetPlaceId;
            Slots = (string[])slotIds.Clone();
            SlotIds = Array.AsReadOnly(Slots);
            Duration = duration;
            Speed = speed;
            Clearance = clearance;
            Deadline = deadline;
            UntilDeadline = untilDeadline;
            PartnerId = partnerId;
            MeetingId = meetingId;
            ExplicitEdges = edgeIds == null ? null : (string[])edgeIds.Clone();
            if (ExplicitEdges != null)
                foreach (var edge in ExplicitEdges)
                    if (string.IsNullOrWhiteSpace(edge))
                        throw new ArgumentException("빈 지정 경로 ID");
        }
    }

    public interface IResidentActivityHandler
    {
        bool CanStart(ResidentRecord resident, long at);
        // 거절 시 효과를 남기지 않고 안정 작업 ID로 중복 시작 방지
        bool TryBegin(ResidentRecord resident, string stableOperationId, long at, out string operationId);
        bool CanResume(ResidentRecord resident, string operationId);
        // 경제, 관계 등의 확정 효과는 원본 operation에서 한 번만 반영
        void Complete(ResidentRecord resident, string operationId, long at);
        void Cancel(ResidentRecord resident, string operationId, long at);
    }

    public interface IResidentExternalActivityHandler : IResidentActivityHandler { }

    internal interface IResidentInteractionInterruptible : IResidentActivityHandler { }

    public sealed class ResidentActivitySystem
    {
        private sealed class Scheduled
        {
            internal int Arrival = -1, Complete = -1, Decision = -1;
        }
        private readonly ResidentRegistry registry;
        private readonly ResidentPlaceCatalog places;
        private readonly WorldEventQueue queue;
        private readonly bool authoritative;
        private readonly ResidentReservationTable reservations = new ResidentReservationTable();
        private readonly Dictionary<string, IResidentActivityHandler> handlers = new Dictionary<string, IResidentActivityHandler>(StringComparer.Ordinal);
        private readonly Dictionary<int, Scheduled> scheduled = new Dictionary<int, Scheduled>();
        private readonly Dictionary<int, (long generation, ResidentRoute route)> activeRoutes = new();
        private bool started;
        public Func<string, bool> RouteAvailable { private get; set; }
        public Func<string, RegionalPoint[], bool> ConnectorAvailable { private get; set; }
        internal Func<ResidentLocation, bool> MovementPointAvailable { private get; set; }
        public event Action<ResidentId, long> DecisionRequired;
        public event Action<ResidentId, long> StateChanged;
        internal event Action SchedulingStarted;
        public bool IsAuthoritative => authoritative;
        public bool IsStarted => started;
        public ResidentReservationTable Reservations => reservations;

        internal ResidentActivitySystem(ResidentRegistry registry, ResidentPlaceCatalog places, WorldEventQueue queue, bool authoritative)
        {
            this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
            this.places = places ?? throw new ArgumentNullException(nameof(places));
            this.queue = queue ?? throw new ArgumentNullException(nameof(queue));
            this.authoritative = authoritative;
            if (authoritative && queue.IsReplica)
                throw new ArgumentException("복제 큐에 권위 실행기 연결 불가");
            if (registry.Count > 0 && registry.CatalogVersion != places.Version)
                throw new ArgumentException("주민 경로 버전 불일치: 명시적 변환 필요");
            foreach (var resident in registry.Residents)
                ValidateRestored(resident);
            foreach (var resident in registry.Residents)
            {
                var a = resident.State.action;
                if (a.partnerId != 0 &&
                    (!resident.HasActiveAction ||
                     !registry.TryGet(new ResidentId(a.partnerId), out var peer) ||
                     !peer.HasActiveAction ||
                     peer.State.action.partnerId != resident.Id.Value ||
                     peer.State.action.meetingId != a.meetingId))
                    throw new ArgumentException("복원 만남 참조 불일치");
                if (resident.HeldAt >= 0 &&
                    (!resident.RoutineEnabled || resident.State.nextDecisionAt != -1 || a.partnerId != 0))
                    throw new ArgumentException("복원 정지 상태 불일치");
                if (resident.HeldAt > queue.Now)
                    throw new ArgumentException("복원 정지 시각 불일치");
            }
            registry.SetCatalogVersion(places.Version);
        }

        public void RegisterHandler(string kind, IResidentActivityHandler handler)
        {
            if (started || string.IsNullOrWhiteSpace(kind) || handler == null || handlers.ContainsKey(kind))
                throw new InvalidOperationException("활동 핸들러 등록 불가");
            handlers.Add(kind, handler);
        }

        internal void StartScheduling()
        {
            if (!authoritative || started)
                return;
            foreach (var resident in registry.Residents)
            {
                if (!resident.HasActiveAction)
                    continue;
                if (!handlers.TryGetValue(resident.ActionKind, out var handler))
                    throw new InvalidOperationException("복원 활동 핸들러 누락");
                if (resident.Phase == ResidentActionPhase.Performing &&
                    !handler.CanResume(resident, resident.OperationId))
                    throw new InvalidOperationException("복원 작업 참조 불일치");
            }
            started = true;
            foreach (var resident in registry.Residents)
            {
                if (!resident.RoutineEnabled)
                    continue;
                if (resident.Phase == ResidentActionPhase.Travelling && resident.HeldAt < 0)
                    ScheduleArrival(resident);
                else if (resident.Phase == ResidentActionPhase.Performing)
                    ScheduleCompletion(resident);
                else if (resident.HeldAt < 0 && resident.State.nextDecisionAt >= 0)
                    ScheduleDecision(resident, Math.Max(queue.Now, resident.State.nextDecisionAt));
            }
            SchedulingStarted?.Invoke();
        }

        internal bool TryAdd(ResidentSave state)
        {
            if (!authoritative || started || state == null) return false;
            var candidate = new ResidentRegistry(new ResidentSimulationSave { catalogVersion = places.Version, residents = new[] { state } });
            candidate.TryGet(new ResidentId(state.id), out var resident);
            if (resident.HasActiveAction) return false;
            ValidateRestored(resident);
            return registry.Add(state);
        }

        public bool TryGetLocation(ResidentId id, long at, out ResidentLocation location)
        {
            location = default;
            if (!registry.TryGet(id, out var resident))
                return false;
            var a = resident.State.action;
            if (a.phase != ResidentActionPhase.Travelling)
            {
                location = resident.StationaryLocation;
                return location.IsValid;
            }
            var progress = Progress(resident, at);
            if (a.connectorPoints.Length > 0)
            {
                location = new ResidentLocation(resident.State.spaceId, Sample(a.connectorPoints, progress));
                return true;
            }
            if (a.edgeIds.Length == 0)
            {
                location = resident.StationaryLocation;
                return location.IsValid;
            }
            if (!TryGetRoute(resident, out var route))
                return false;
            location = route.Sample(progress);
            return location.IsValid;
        }

        public bool TryGetMotion(ResidentId id, long at, out ResidentLocation location, out RegionalPoint facing, out bool moving)
        {
            facing = default;
            moving = false;
            if (!TryGetLocation(id, at, out location) || !registry.TryGet(id, out var resident))
                return false;
            moving = resident.Phase == ResidentActionPhase.Travelling && resident.HeldAt < 0;
            if (!moving)
                return true;
            var a = resident.State.action;
            var sampleAt = Math.Min(a.arrivesAt, at > long.MaxValue - 100 ? long.MaxValue : at + 100);
            if (!TryGetLocation(id, sampleAt, out var ahead) || ahead.SpaceId != location.SpaceId)
                return true;
            facing = new RegionalPoint(ahead.Position.x - location.Position.x, ahead.Position.y - location.Position.y, ahead.Position.z - location.Position.z);
            return true;
        }

        internal bool TryStartSpecialConnector(ResidentId id, string kind, ResidentLocation target, RegionalPoint[] points,
            float speed, long duration, long at, out string failure)
        {
            failure = string.Empty;
            if (!(ResidentSpecialKinds.Contains(kind) ||
                  ResidentSecurityKinds.Contains(kind) ||
                  kind == ResidentWorldNavigator.Transit) ||
                !CanTransit(id, kind, speed, at, out var resident) ||
                !target.IsValid ||
                target.SpaceId != resident.StationaryLocation.SpaceId ||
                duration < 1 ||
                points == null ||
                points.Length < 2)
            {
                failure = "특수 이동 상태 불일치";
                return false;
            }
            foreach (var point in points)
                if (!point.IsValid)
                {
                    failure = "특수 이동 좌표 무효";
                    return false;
                }
            if (points[0].DistanceTo(resident.State.position) > .001f ||
                points[points.Length - 1].DistanceTo(target.Position) > .001f ||
                ConnectorAvailable == null ||
                !ConnectorAvailable(target.SpaceId, (RegionalPoint[])points.Clone()))
            {
                failure = "특수 이동 형상 미검증";
                return false;
            }
            var travelValue = Math.Ceiling(Length(points) / speed * 1000d);
            if (!double.IsFinite(travelValue) ||
                travelValue >= long.MaxValue ||
                at > long.MaxValue - duration - Math.Max(1L, (long)travelValue))
            {
                failure = "특수 이동 시각 초과";
                return false;
            }
            var travel = Math.Max(1L, (long)travelValue);
            Commit(resident, new ResidentActionSave
            {
                kind = kind,
                phase = ResidentActionPhase.Travelling,
                connectorPoints = (RegionalPoint[])points.Clone(),
                startedAt = at,
                arrivesAt = at + travel,
                completesAt = at + travel + duration,
                duration = duration,
                speed = speed,
                clearance = .23f
            });
            return true;
        }

        private static bool FreeEndpoint(ResidentActionSave action) =>
            (ResidentSpecialKinds.Contains(action.kind) ||
             ResidentSecurityKinds.Contains(action.kind) ||
             action.kind == ResidentWorldNavigator.Transit) &&
            action.targetPlaceId.Length == 0 &&
            action.connectorPoints.Length >= 2 &&
            action.edgeIds.Length == 0 &&
            action.slotIds.Length == 0 &&
            action.partnerId == 0;

        private bool TryTarget(ResidentRecord resident, out ResidentLocation location)
        {
            var action = resident.State.action;
            if (FreeEndpoint(action))
            {
                location = new ResidentLocation(resident.State.spaceId, action.connectorPoints[action.connectorPoints.Length - 1]);
                return location.IsValid;
            }
            if (places.TryGetPlace(action.targetPlaceId, out var target))
            {
                location = target.Location;
                return true;
            }
            location = default;
            return false;
        }

        private bool TryGetRoute(ResidentRecord resident, out ResidentRoute route)
        {
            if (activeRoutes.TryGetValue(resident.Id.Value, out var cached) && cached.generation == resident.Generation)
            {
                route = cached.route;
                return true;
            }
            if (!places.TryResolveRoute(resident.State.action.edgeIds, out route)) return false;
            activeRoutes[resident.Id.Value] = (resident.Generation, route);
            return true;
        }

        internal bool TryStart(ResidentId id, ResidentActivityIntent intent, long at, out string failure)
        {
            if (!Prepare(id, intent, at, out var resident, out var action, out failure))
                return false;
            if (intent.PartnerId != 0)
            {
                failure = "만남은 원자적 예약 필요";
                return false;
            }
            if (!reservations.TryReserve(id, resident.Generation + 1, action.slotIds))
            {
                failure = "활동 슬롯 점유 중";
                return false;
            }
            Commit(resident, action);
            return true;
        }

        private bool Prepare(ResidentId id, ResidentActivityIntent intent, long at, out ResidentRecord resident, out ResidentActionSave action, out string failure)
        {
            resident = null;
            action = null;
            failure = string.Empty;
            if (!authoritative ||
                !started ||
                at != queue.Now ||
                intent == null ||
                !registry.TryGet(id, out resident) ||
                !resident.RoutineEnabled ||
                resident.HeldAt >= 0)
            {
                failure = "권위 또는 주민 상태 불일치";
                return false;
            }
            if (resident.HasActiveAction)
            {
                failure = "이미 수행 중인 활동";
                return false;
            }
            if (!handlers.ContainsKey(intent.Kind))
            {
                failure = "활동 핸들러 누락";
                return false;
            }
            if (!places.TryGetPlace(intent.TargetPlaceId, out var target) ||
                !places.TryGetPlace(resident.PlaceId, out var origin) ||
                !Same(origin.Location, resident.StationaryLocation))
            {
                failure = "확인된 출발 또는 도착 장소 없음";
                return false;
            }
            foreach (var slot in intent.Slots)
                if (!target.HasSlot(slot))
                {
                    failure = "도착 장소와 슬롯 불일치";
                    return false;
                }
            ResidentRoute route;
            if (intent.ExplicitEdges != null)
            {
                if (!places.TryResolveRoute(intent.ExplicitEdges, out route) ||
                    route.From != origin.Id ||
                    route.To != target.Id ||
                    !route.IsTraversable(Math.Max(.23f, intent.Clearance), RouteAvailable))
                {
                    failure = "지정 경로의 출발, 도착 또는 통행 불일치";
                    return false;
                }
            }
            else if (!places.TryFindRoute(origin.Id, target.Id, intent.Clearance, RouteAvailable, out route))
            {
                failure = "도달할 수 없는 장소";
                return false;
            }
            var duration = Math.Ceiling(route.Distance / intent.Speed * 1000d);
            if (duration >= long.MaxValue || resident.Generation == long.MaxValue)
            {
                failure = "이동 시각 또는 활동 세대 초과";
                return false;
            }
            var travel = Math.Max(1L, (long)duration);
            if (at > long.MaxValue - travel ||
                !EffectiveDuration(intent.Duration, intent.Deadline, intent.UntilDeadline, at + travel, out var effective))
            {
                failure = "도착 후 활동 시간 부족";
                return false;
            }
            action = new ResidentActionSave
            {
                kind = intent.Kind,
                phase = ResidentActionPhase.Travelling,
                targetPlaceId = target.Id,
                slotIds = (string[])intent.Slots.Clone(),
                edgeIds = route.CaptureEdgeIds(),
                startedAt = at,
                arrivesAt = at + travel,
                completesAt = at + travel + effective,
                duration = effective,
                speed = intent.Speed,
                clearance = intent.Clearance,
                deadline = intent.Deadline,
                untilDeadline = intent.UntilDeadline,
                partnerId = intent.PartnerId,
                meetingId = intent.MeetingId
            };
            return true;
        }

        private void Commit(ResidentRecord resident, ResidentActionSave action)
        {
            resident.State.generation++;
            resident.State.nextDecisionAt = -1;
            resident.State.action = action;
            var slots = Slots(resident.Id);
            if (slots.Decision >= 0)
            {
                queue.Release(slots.Decision);
                slots.Decision = -1;
            }
            ScheduleArrival(resident);
            StateChanged?.Invoke(resident.Id, queue.Now);
        }

        public bool TryStartPair(ResidentId first, ResidentActivityIntent firstIntent, ResidentId second, ResidentActivityIntent secondIntent, long at, out string failure)
        {
            failure = string.Empty;
            if (first == second ||
                firstIntent == null ||
                secondIntent == null ||
                (firstIntent.PartnerId != 0 || secondIntent.PartnerId != 0) &&
                (firstIntent.PartnerId != second.Value ||
                 secondIntent.PartnerId != first.Value ||
                 string.IsNullOrWhiteSpace(firstIntent.MeetingId) ||
                 firstIntent.MeetingId != secondIntent.MeetingId))
            {
                failure = "만남 의도 불일치";
                return false;
            }
            if (!Prepare(first, firstIntent, at, out var a, out var aa, out failure) ||
                !Prepare(second, secondIntent, at, out var b, out var ba, out failure))
                return false;
            if (Math.Min(aa.completesAt, ba.completesAt) <= Math.Max(aa.arrivesAt, ba.arrivesAt))
            {
                failure = "만남 수행 시간 미중첩";
                return false;
            }
            if (aa.slotIds.Length == 0 || ba.slotIds.Length == 0)
            {
                failure = "만남 개별 슬롯 누락";
                return false;
            }
            foreach (var slot in aa.slotIds)
                if (Array.IndexOf(ba.slotIds, slot) >= 0)
                {
                    failure = "만남 슬롯 중복";
                    return false;
                }
            if (!reservations.TryReserve(first, a.Generation + 1, aa.slotIds))
            {
                failure = "첫 만남 슬롯 점유 중";
                return false;
            }
            if (!reservations.TryReserve(second, b.Generation + 1, ba.slotIds))
            {
                reservations.Release(first, a.Generation + 1, aa.slotIds);
                failure = "둘째 만남 슬롯 점유 중";
                return false;
            }
            aa.partnerId = second.Value;
            ba.partnerId = first.Value;
            aa.meetingId = ba.meetingId = firstIntent.MeetingId.Length > 0
                ? firstIntent.MeetingId
                : Key(first, "meeting:" + (a.Generation + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + second.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + (b.Generation + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            Commit(a, aa);
            Commit(b, ba);
            return true;
        }

        private static bool EffectiveDuration(long duration, long deadline, bool untilDeadline, long arrival, out long effective)
        {
            effective = untilDeadline ? deadline - arrival : Math.Max(1L, duration);
            return effective > 0 && arrival <= long.MaxValue - effective && (deadline < 0 || arrival + effective <= deadline);
        }

        internal bool Cancel(ResidentId id, long generation, long at, string reason)
        {
            if (!authoritative ||
                !started ||
                at != queue.Now ||
                !registry.TryGet(id, out var resident) ||
                !resident.HasActiveAction ||
                resident.Generation != generation)
                return false;
            CancelActive(resident, at, reason);
            return true;
        }

        internal void InvalidateMovement(long at)
        {
            if (!authoritative || !started || MovementPointAvailable == null || at != queue.Now) return;
            foreach (var resident in registry.Residents)
            {
                if (resident.Phase != ResidentActionPhase.Travelling) continue;
                if (!RemainingMovementAvailable(resident, at))
                    CancelActive(resident, at, "이동 중 지형 변경");
            }
        }

        internal RegionalPoint[] RemainingConnector(ResidentRecord resident, long at)
        {
            var path = resident.State.action.connectorPoints;
            if (path.Length < 2) return path;
            var progress = Progress(resident, at);
            if (progress >= 1f) return new[] { path[path.Length - 1], path[path.Length - 1] };
            var remaining = Length(path) * progress;
            for (var i = 1; i < path.Length; i++)
            {
                var distance = path[i - 1].DistanceTo(path[i]);
                if (remaining < distance)
                {
                    var result = new RegionalPoint[path.Length - i + 1];
                    result[0] = path[i - 1].Along(path[i], distance > 0f ? remaining / distance : 0f);
                    Array.Copy(path, i, result, 1, path.Length - i);
                    return result;
                }
                remaining -= distance;
            }
            return new[] { path[path.Length - 1], path[path.Length - 1] };
        }

        // 실제 재검사와 같은 진행률과 간격으로 정적 지형만 예측
        internal IEnumerable<ResidentLocation> UpcomingMovement(long at)
        {
            foreach (var resident in registry.Residents)
            {
                if (resident.Phase != ResidentActionPhase.Travelling) continue;
                var action = resident.State.action;
                if (action.connectorPoints.Length != 0 || action.edgeIds.Length == 0 || action.arrivesAt < at ||
                    !TryGetRoute(resident, out var route)) continue;
                var generation = resident.Generation;
                var progress = Progress(resident, at);
                int count = MovementSamples(route, progress);
                for (int i = 0; i <= count; i++)
                {
                    if (resident.Generation != generation || resident.Phase != ResidentActionPhase.Travelling ||
                        resident.State.action != action || Progress(resident, at) != progress) break;
                    yield return route.Sample(progress + (1f - progress) * i / count);
                }
            }
        }

        private static int MovementSamples(ResidentRoute route, float progress) =>
            Math.Max(1, (int)Math.Ceiling(route.Distance * (1f - progress) / .25f));

        private bool RemainingMovementAvailable(ResidentRecord resident, long at)
        {
            var action = resident.State.action;
            if (action.connectorPoints.Length > 0)
                return ConnectorAvailable != null && ConnectorAvailable(resident.State.spaceId, RemainingConnector(resident, at));
            if (action.edgeIds.Length == 0) return true;
            if (!TryGetRoute(resident, out var route)) return false;
            var progress = Progress(resident, at);
            var count = MovementSamples(route, progress);
            for (var i = 0; i <= count; i++)
            {
                var location = route.Sample(progress + (1f - progress) * i / count);
                if (location.SpaceId == ResidentSpaces.World && !MovementPointAvailable(location)) return false;
            }
            return true;
        }

        private void CancelActive(ResidentRecord resident, long at, string reason)
        {
            if (!resident.HasActiveAction)
                return;
            if (!TryGetLocation(resident.Id, at, out var location))
                throw new InvalidOperationException("중단 위치 확인 실패");
            var a = resident.State.action;
            var wasPerforming = a.phase == ResidentActionPhase.Performing;
            if (a.phase == ResidentActionPhase.Travelling &&
                Progress(resident, at) < a.progressTo &&
                (a.edgeIds.Length > 0 || a.connectorPoints.Length > 0))
                resident.State.placeId = string.Empty;
            else if (a.phase == ResidentActionPhase.Travelling && Progress(resident, at) >= a.progressTo)
                resident.State.placeId = a.targetPlaceId;
            resident.State.spaceId = location.SpaceId;
            resident.State.position = location.Position;
            a.interruptedProgress = wasPerforming && FreeEndpoint(a) ? 1f : Progress(resident, at);
            Dissolve(resident, at);
            a.phase = ResidentActionPhase.Cancelled;
            a.failure = reason ?? string.Empty;
            Release(resident);
            if (wasPerforming && handlers.TryGetValue(a.kind, out var handler))
                handler.Cancel(resident, a.operationId, at);
            ScheduleDecision(resident, Next(at));
            StateChanged?.Invoke(resident.Id, at);
        }

        public bool TryFinishExternalOperation(ResidentId id, string operationId, VillageResult result, long at)
        {
            if (!authoritative ||
                !started ||
                at != queue.Now ||
                string.IsNullOrWhiteSpace(operationId) ||
                !registry.TryGet(id, out var resident) ||
                resident.Phase != ResidentActionPhase.Performing ||
                resident.OperationId != operationId ||
                !handlers.TryGetValue(resident.ActionKind, out var handler) ||
                !(handler is IResidentExternalActivityHandler))
                return false;
            var a = resident.State.action;
            Dissolve(resident, at, result == VillageResult.Success);
            a.phase = result == VillageResult.Success ? ResidentActionPhase.Completed : ResidentActionPhase.Failed;
            a.failure = result == VillageResult.Success ? string.Empty : result.ToString();
            Release(resident);
            if (result == VillageResult.Success)
                handler.Complete(resident, operationId, at);
            ScheduleDecision(resident, Next(at));
            StateChanged?.Invoke(resident.Id, at);
            return true;
        }

        public bool Hold(ResidentId id, long at)
        {
            if (!authoritative ||
                !started ||
                at != queue.Now ||
                !registry.TryGet(id, out var resident) ||
                resident.HeldAt >= 0 ||
                !resident.RoutineEnabled)
                return false;
            resident.State.heldAt = at;
            if (resident.State.action.partnerId != 0)
                CancelActive(resident, at, "플레이어 대화로 만남 중단");
            else if (resident.Phase == ResidentActionPhase.Performing &&
                handlers.TryGetValue(resident.ActionKind, out var handler) && handler is IResidentInteractionInterruptible)
                CancelActive(resident, at, "플레이어 대화로 노동 중단");
            if (scheduled.TryGetValue(id.Value, out var slots))
            {
                if (slots.Arrival >= 0)
                {
                    queue.Release(slots.Arrival);
                    slots.Arrival = -1;
                }
                if (slots.Decision >= 0)
                {
                    queue.Release(slots.Decision);
                    slots.Decision = -1;
                }
            }
            resident.State.nextDecisionAt = -1;
            StateChanged?.Invoke(resident.Id, at);
            return true;
        }

        public bool Resume(ResidentId id, long at)
        {
            if (!authoritative ||
                !started ||
                at != queue.Now ||
                !registry.TryGet(id, out var resident) ||
                resident.HeldAt < 0 ||
                at < resident.HeldAt)
                return false;
            if (resident.Phase == ResidentActionPhase.Travelling)
                ShiftTravel(resident.State.action, at - resident.HeldAt);
            resident.State.heldAt = -1;
            if (!resident.RoutineEnabled)
                return true;
            if (resident.Phase == ResidentActionPhase.Travelling)
                ScheduleArrival(resident);
            else if (!resident.HasActiveAction)
                ScheduleDecision(resident, Next(at));
            StateChanged?.Invoke(resident.Id, at);
            return true;
        }

        public ResidentSimulationSave Capture(bool network)
        {
            var save = registry.Capture(network);
            if (network)
                return save;
            foreach (var resident in save.residents)
            {
                if (resident.heldAt < 0)
                    continue;
                if (resident.action.phase == ResidentActionPhase.Travelling)
                    ShiftTravel(resident.action, queue.Now - resident.heldAt);
                resident.heldAt = -1;
                if (resident.routineEnabled &&
                    resident.action.phase != ResidentActionPhase.Travelling &&
                    resident.action.phase != ResidentActionPhase.Performing)
                    resident.nextDecisionAt = Next(queue.Now);
            }
            return save;
        }

        private static void ShiftTravel(ResidentActionSave action, long shift)
        {
            action.startedAt = checked(action.startedAt + shift);
            action.arrivesAt = checked(action.arrivesAt + shift);
            action.completesAt = checked(action.completesAt + shift);
        }

        public bool Disable(ResidentId id, long at, string reason)
        {
            if (!authoritative || at != queue.Now || !registry.TryGet(id, out var resident))
                return false;
            if (resident.HasActiveAction)
                CancelActive(resident, at, reason);
            else
                Dissolve(resident, at);
            resident.State.routineEnabled = false;
            resident.State.heldAt = -1;
            resident.State.nextDecisionAt = -1;
            Release(resident);
            return true;
        }

        public bool EnableAt(ResidentId id, ResidentLocation location, string placeId, long at)
        {
            if (!authoritative ||
                at != queue.Now ||
                !location.IsValid ||
                placeId == null ||
                !registry.TryGet(id, out var resident) ||
                resident.HasActiveAction ||
                resident.HeldAt >= 0)
                return false;
            if (resident.RoutineEnabled && !Same(location, resident.StationaryLocation))
                return false;
            if (placeId.Length > 0 && (!places.TryGetPlace(placeId, out var place) || !Same(place.Location, location)))
                return false;
            // 새 위치에서는 이전 경로 cursor를 복구 경로로 재사용하지 않음
            if (!Same(location, resident.StationaryLocation))
                resident.State.action = new ResidentActionSave();
            resident.State.placeId = placeId;
            resident.State.spaceId = location.SpaceId;
            resident.State.position = location.Position;
            resident.State.routineEnabled = true;
            resident.State.heldAt = -1;
            if (started)
                ScheduleDecision(resident, Next(at));
            else
                resident.State.nextDecisionAt = Next(at);
            return true;
        }

        internal bool Relocate(ResidentId id, ResidentLocation location, string placeId, long at)
        {
            if (!authoritative || !location.IsValid || placeId == null || !registry.TryGet(id, out var resident) ||
                resident.HasActiveAction || resident.HeldAt >= 0) return false;
            if (placeId.Length > 0 && (!places.TryGetPlace(placeId, out var place) || !Same(place.Location, location))) return false;
            resident.State.action = new ResidentActionSave();
            resident.State.placeId = placeId;
            resident.State.spaceId = location.SpaceId;
            resident.State.position = location.Position;
            if (resident.RoutineEnabled)
            {
                if (started) ScheduleDecision(resident, Next(at));
                else resident.State.nextDecisionAt = Next(at);
            }
            if (started) StateChanged?.Invoke(resident.Id, at);
            return true;
        }

        public bool TryRecover(ResidentId id, string transitKind, float speed, long at, out string failure)
        {
            failure = string.Empty;
            if (!CanTransit(id, transitKind, speed, at, out var resident))
            {
                failure = "이동 복귀 상태 불일치";
                return false;
            }
            var previous = resident.State.action;
            if (resident.PlaceId.Length > 0 ||
                previous.phase != ResidentActionPhase.Cancelled && previous.phase != ResidentActionPhase.Failed ||
                !places.TryGetPlace(previous.targetPlaceId, out var target))
            {
                failure = "보존된 이동 경로 없음";
                return false;
            }
            float distance;
            ResidentLocation expected;
            if (previous.connectorPoints.Length > 0)
            {
                if (ConnectorAvailable == null ||
                    !ConnectorAvailable(resident.State.spaceId, (RegionalPoint[])previous.connectorPoints.Clone()))
                {
                    failure = "복귀 연결 경로 차단";
                    return false;
                }
                distance = Length(previous.connectorPoints);
                expected = new ResidentLocation(resident.State.spaceId, Sample(previous.connectorPoints, previous.interruptedProgress));
            }
            else
            {
                if (!places.TryResolveRoute(previous.edgeIds, out var route) ||
                    route.To != target.Id ||
                    !route.IsTraversable(previous.clearance, RouteAvailable))
                {
                    failure = "복귀 경로 차단";
                    return false;
                }
                distance = route.Distance;
                expected = route.Sample(previous.interruptedProgress);
            }
            if (!Same(expected, resident.StationaryLocation))
            {
                failure = "실제 위치와 보존 cursor 불일치";
                return false;
            }
            return CommitTransit(resident, transitKind, target.Id, previous.edgeIds, previous.connectorPoints, previous.interruptedProgress, distance, speed, previous.clearance, at, out failure);
        }

        public bool TryStartConnector(ResidentId id, string transitKind, string targetPlaceId, RegionalPoint[] points, float speed, long at, out string failure)
        {
            failure = string.Empty;
            if (!CanTransit(id, transitKind, speed, at, out var resident) ||
                resident.PlaceId.Length > 0 ||
                points == null ||
                points.Length < 2 ||
                !places.TryGetPlace(targetPlaceId, out var target) ||
                target.Location.SpaceId != resident.State.spaceId)
            {
                failure = "연결 이동 상태 불일치";
                return false;
            }
            foreach (var point in points)
                if (!point.IsValid)
                {
                    failure = "연결 좌표 무효";
                    return false;
                }
            if (points[0].DistanceTo(resident.State.position) > .001f ||
                points[points.Length - 1].DistanceTo(target.Location.Position) > .001f ||
                ConnectorAvailable == null ||
                !ConnectorAvailable(resident.State.spaceId, (RegionalPoint[])points.Clone()))
            {
                failure = "연결 이동 형상 미검증";
                return false;
            }
            return CommitTransit(resident, transitKind, target.Id, Array.Empty<string>(), points, 0, Length(points), speed, .23f, at, out failure);
        }

        private bool CanTransit(ResidentId id, string kind, float speed, long at, out ResidentRecord resident)
        {
            resident = null;
            return authoritative &&
                started &&
                at == queue.Now &&
                float.IsFinite(speed) &&
                speed > 0 &&
                kind != null &&
                handlers.ContainsKey(kind) &&
                registry.TryGet(id, out resident) &&
                resident.RoutineEnabled &&
                resident.HeldAt < 0 &&
                !resident.HasActiveAction &&
                resident.Generation < long.MaxValue;
        }

        private bool CommitTransit(ResidentRecord resident, string kind, string target, string[] edges, RegionalPoint[] points, float from, float distance, float speed, float clearance, long at, out string failure)
        {
            failure = string.Empty;
            var milliseconds = Math.Ceiling(distance * (1 - from) / speed * 1000d);
            if (!double.IsFinite(milliseconds) ||
                milliseconds >= long.MaxValue ||
                at >= long.MaxValue - Math.Max(1L, (long)milliseconds))
            {
                failure = "복귀 이동 시각 초과";
                return false;
            }
            var travel = Math.Max(1L, (long)milliseconds);
            Commit(resident, new ResidentActionSave
            {
                kind = kind,
                phase = ResidentActionPhase.Travelling,
                targetPlaceId = target,
                edgeIds = (string[])edges.Clone(),
                connectorPoints = (RegionalPoint[])points.Clone(),
                progressFrom = from,
                startedAt = at,
                arrivesAt = at + travel,
                completesAt = at + travel + 1,
                duration = 1,
                speed = speed,
                clearance = clearance
            });
            return true;
        }

        private void Dissolve(ResidentRecord resident, long at, bool normalCompletion = false)
        {
            var a = resident.State.action;
            ResidentRecord peer = null;
            if (a.partnerId != 0 &&
                registry.TryGet(new ResidentId(a.partnerId), out var candidate) &&
                candidate.State.action.partnerId == resident.Id.Value &&
                candidate.State.action.meetingId == a.meetingId)
                peer = candidate;
            a.partnerId = 0;
            a.meetingId = string.Empty;
            if (peer == null)
                return;
            var other = peer.State.action;
            other.partnerId = 0;
            other.meetingId = string.Empty;
            // 같은 완료 이벤트의 상대만 자연 종결을 유지
            if (normalCompletion &&
                peer.Phase == ResidentActionPhase.Performing &&
                other.completesAt == at &&
                handlers.TryGetValue(other.kind, out var handler) &&
                !(handler is IResidentExternalActivityHandler))
                return;
            CancelActive(peer, at, "만남 상대 활동 종료");
        }

        private static float Progress(ResidentRecord resident, long at)
        {
            var a = resident.State.action;
            if (a.phase != ResidentActionPhase.Travelling) return a.interruptedProgress;
            if (resident.HeldAt >= 0) at = Math.Min(at, resident.HeldAt);
            var ratio = Math.Max(0, Math.Min(1, (double)(at - a.startedAt) / (a.arrivesAt - a.startedAt)));
            return (float)(a.progressFrom + (a.progressTo - a.progressFrom) * ratio);
        }

        private static float Length(RegionalPoint[] points)
        {
            var length = 0f;
            for (var i = 1; i < points.Length; i++) length += points[i - 1].DistanceTo(points[i]);
            return length;
        }

        private static RegionalPoint Sample(RegionalPoint[] points, float progress)
        {
            var remaining = Length(points) * Math.Max(0, Math.Min(1, progress));
            for (var i = 1; i < points.Length; i++)
            {
                var distance = points[i - 1].DistanceTo(points[i]);
                if (distance > 0 && remaining < distance) return points[i - 1].Along(points[i], remaining / distance);
                remaining -= distance;
            }
            return points[points.Length - 1];
        }

        private void ValidateRestored(ResidentRecord resident)
        {
            var state = resident.State;
            if (state.lastWorkedDay > queue.Now / WorldClock.MillisecondsPerDay ||
                state.routineEnabled && !resident.HasActiveAction && state.heldAt < 0 && state.nextDecisionAt < 0 &&
                !(state.action.kind == ResidentSpecialKinds.Quest && state.action.phase == ResidentActionPhase.None))
                throw new ArgumentException("복원 주민 결정 시각 또는 작업일 불일치");
            if (state.placeId.Length > 0 &&
                (!places.TryGetPlace(state.placeId, out var source) || !Same(source.Location, resident.StationaryLocation)))
                throw new ArgumentException("주민 체류 장소 불일치");
            if (!resident.HasActiveAction)
            {
                var old = state.action;
                if (state.placeId.Length == 0 && (old.phase == ResidentActionPhase.Cancelled || old.phase == ResidentActionPhase.Failed))
                {
                    if (old.connectorPoints.Length > 0)
                    {
                        if (!TryTarget(resident, out var end) ||
                            end.SpaceId != state.spaceId ||
                            old.connectorPoints[old.connectorPoints.Length - 1].DistanceTo(end.Position) > .001f ||
                            Sample(old.connectorPoints, old.interruptedProgress).DistanceTo(state.position) > .001f)
                            throw new ArgumentException("중단 연결 경로 cursor 불일치");
                    }
                    else if (old.edgeIds.Length > 0 &&
                        (!places.TryResolveRoute(old.edgeIds, out var oldRoute) ||
                         oldRoute.To != old.targetPlaceId ||
                         !oldRoute.IsTraversable(old.clearance) ||
                         !Same(oldRoute.Sample(old.interruptedProgress), resident.StationaryLocation)))
                        throw new ArgumentException("중단 경로 cursor 불일치");
                }
                return;
            }
            if (!state.routineEnabled)
                throw new ArgumentException("중단 일과에 진행 활동 존재");
            if (state.nextDecisionAt != -1)
                throw new ArgumentException("진행 활동과 결정 사건 중복");
            var a = state.action;
            if (a.startedAt > queue.Now ||
                (a.phase == ResidentActionPhase.Travelling
                    ? state.heldAt < 0 && a.arrivesAt <= queue.Now || state.heldAt >= 0 && (state.heldAt < a.startedAt || state.heldAt >= a.arrivesAt)
                    : a.arrivesAt > queue.Now || a.completesAt <= queue.Now))
                throw new ArgumentException("복원 활동 시각 불일치");
            if (!TryTarget(resident, out var targetLocation))
                throw new ArgumentException("활동 목적지 누락");
            places.TryGetPlace(a.targetPlaceId, out var target);
            foreach (var slot in a.slotIds)
                if (target == null || !target.HasSlot(slot))
                    throw new ArgumentException("복원 활동 슬롯 불일치");
            if (a.phase == ResidentActionPhase.Travelling)
            {
                if (a.operationId.Length != 0)
                    throw new ArgumentException("도착 전 작업 참조");
                if (a.connectorPoints.Length > 0)
                {
                    if (state.spaceId != targetLocation.SpaceId ||
                        a.connectorPoints[a.connectorPoints.Length - 1].DistanceTo(targetLocation.Position) > .001f ||
                        Sample(a.connectorPoints, a.progressFrom).DistanceTo(state.position) > .001f)
                        throw new ArgumentException("복원 연결 경로 불일치");
                    var duration = Math.Ceiling(Length(a.connectorPoints) * (a.progressTo - a.progressFrom) / a.speed * 1000d);
                    if (duration >= long.MaxValue || Math.Abs((a.arrivesAt - a.startedAt) - Math.Max(1L, (long)duration)) > 1)
                        throw new ArgumentException("복원 연결 속도와 시각 불일치");
                }
                else if (a.edgeIds.Length == 0)
                {
                    if (state.placeId != target.Id)
                        throw new ArgumentException("이동 경로 누락");
                }
                else
                {
                    if (!places.TryResolveRoute(a.edgeIds, out var route) ||
                        (state.placeId.Length > 0 ? route.From != state.placeId : !Same(route.Sample(a.progressFrom), resident.StationaryLocation)) ||
                        route.To != target.Id ||
                        !route.IsTraversable(a.clearance))
                        throw new ArgumentException("복원 이동 경로 불일치");
                    var duration = Math.Ceiling(route.Distance * (a.progressTo - a.progressFrom) / a.speed * 1000d);
                    if (duration >= long.MaxValue || Math.Abs((a.arrivesAt - a.startedAt) - Math.Max(1L, (long)duration)) > 1)
                        throw new ArgumentException("복원 이동 속도와 시각 불일치");
                }
            }
            else if (state.placeId != a.targetPlaceId || !Same(targetLocation, resident.StationaryLocation))
                throw new ArgumentException("수행 장소 불일치");
            if (!reservations.TryReserve(resident.Id, resident.Generation, a.slotIds))
                throw new ArgumentException("복원 활동 예약 충돌");
        }

        private void ScheduleArrival(ResidentRecord resident)
        {
            var id = resident.Id;
            var generation = resident.Generation;
            var slots = Slots(id);
            if (slots.Arrival >= 0)
                queue.Release(slots.Arrival);
            slots.Arrival = queue.Register(WorldEventKind.ResidentActivityArrival, at => Arrive(id, generation, at), (VillageActor)id.Value, Key(id, "arrival"));
            queue.Schedule(slots.Arrival, Math.Max(queue.Now, resident.State.action.arrivesAt));
        }

        private void Arrive(ResidentId id, long generation, long at)
        {
            if (!Valid(id, generation, ResidentActionPhase.Travelling, out var resident) || resident.HeldAt >= 0)
                return;
            var a = resident.State.action;
            if (at < a.arrivesAt)
                return;
            if (!TryTarget(resident, out var target) || !reservations.Owns(id, generation, a.slotIds) ||
                target.SpaceId == ResidentSpaces.World && MovementPointAvailable != null && !MovementPointAvailable(target) ||
                MovementPointAvailable == null && (a.connectorPoints.Length > 0 &&
                    (ConnectorAvailable == null || !ConnectorAvailable(resident.State.spaceId, (RegionalPoint[])a.connectorPoints.Clone())) ||
                    a.edgeIds.Length > 0 && (!places.TryResolveRoute(a.edgeIds, out var route) ||
                        !route.IsTraversable(a.clearance, RouteAvailable))))
            {
                Fail(resident, at, "도착 경로 또는 예약 무효");
                return;
            }
            resident.State.placeId = a.targetPlaceId;
            resident.State.spaceId = target.SpaceId;
            resident.State.position = target.Position;
            if (!EffectiveDuration(a.duration, a.deadline, a.untilDeadline, at, out var effective))
            {
                Fail(resident, at, "도착 후 활동 시간 부족");
                return;
            }
            var handler = handlers[a.kind];
            if (!handler.CanStart(resident, at))
            {
                Fail(resident, at, "도착 후 수행 조건 불충족");
                return;
            }
            var operationKey = Key(id, "operation:" + generation.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (!handler.TryBegin(resident, operationKey, at, out var operationId))
            {
                Fail(resident, at, "작업 시작 거절");
                return;
            }
            if (operationId == null)
                throw new InvalidOperationException("작업 참조 null 반환");
            a.operationId = operationId;
            a.phase = ResidentActionPhase.Performing;
            a.duration = effective;
            a.completesAt = checked(at + effective);
            // 재개 지연은 실제 수행 시작을 기준으로 반영
            a.arrivesAt = at;
            ScheduleCompletion(resident, true);
            StateChanged?.Invoke(resident.Id, at);
        }

        private void ScheduleCompletion(ResidentRecord resident, bool afterArrival = false)
        {
            if (handlers[resident.ActionKind] is IResidentExternalActivityHandler)
                return;
            var id = resident.Id;
            var generation = resident.Generation;
            var slots = Slots(id);
            if (slots.Complete >= 0)
                queue.Release(slots.Complete);
            slots.Complete = queue.Register(WorldEventKind.ResidentActivityComplete, at => Complete(id, generation, at), (VillageActor)id.Value, Key(id, "complete"));
            // 도착 단계에서 이미 지난 완료 단계로 같은 시각 이벤트를 되돌리지 않음
            queue.Schedule(slots.Complete, Math.Max(afterArrival ? Next(queue.Now) : queue.Now, resident.State.action.completesAt));
        }

        private void Complete(ResidentId id, long generation, long at)
        {
            if (!Valid(id, generation, ResidentActionPhase.Performing, out var resident))
                return;
            var a = resident.State.action;
            if (at < a.completesAt)
                return;
            if (!reservations.Owns(id, generation, a.slotIds) ||
                !handlers.TryGetValue(a.kind, out var handler) ||
                !handler.CanResume(resident, a.operationId))
            {
                Fail(resident, at, "완료 작업 또는 예약 무효");
                return;
            }
            Dissolve(resident, at, true);
            a.phase = ResidentActionPhase.Completed;
            Release(resident);
            handler.Complete(resident, a.operationId, at);
            ScheduleDecision(resident, Next(at));
            StateChanged?.Invoke(resident.Id, at);
        }

        private void Fail(ResidentRecord resident, long at, string reason)
        {
            var a = resident.State.action;
            if (a.phase == ResidentActionPhase.Travelling && (resident.State.placeId != a.targetPlaceId || FreeEndpoint(a)))
            {
                if (!TryGetLocation(resident.Id, at, out var location))
                    throw new InvalidOperationException("실패 위치 확인 불가");
                a.interruptedProgress = Progress(resident, at);
                resident.State.spaceId = location.SpaceId;
                resident.State.position = location.Position;
                resident.State.placeId = string.Empty;
            }
            var wasPerforming = a.phase == ResidentActionPhase.Performing;
            if (wasPerforming && FreeEndpoint(a))
                a.interruptedProgress = 1f;
            Dissolve(resident, at);
            a.phase = ResidentActionPhase.Failed;
            a.failure = reason;
            Release(resident);
            if (wasPerforming && handlers.TryGetValue(a.kind, out var handler))
                handler.Cancel(resident, a.operationId, at);
            ScheduleDecision(resident, Next(at));
            StateChanged?.Invoke(resident.Id, at);
        }

        internal void RequestDecision(ResidentId id, long at)
        {
            if (!authoritative || !started || !registry.TryGet(id, out var resident) || resident.HasActiveAction)
                return;
            ScheduleDecision(resident, Math.Max(Next(queue.Now), at));
        }

        internal void SuspendSpecial(ResidentId id)
        {
            if (!authoritative || !registry.TryGet(id, out var resident) || resident.HasActiveAction || resident.HeldAt >= 0)
                return;
            if (scheduled.TryGetValue(id.Value, out var slots) && slots.Decision >= 0)
            {
                queue.Release(slots.Decision);
                slots.Decision = -1;
            }
            // 퀘스트 대기 표식은 실제 위치를 유지하며 재개 이벤트까지 결정을 예약하지 않음
            resident.State.action = new ResidentActionSave { kind = ResidentSpecialKinds.Quest };
            resident.State.nextDecisionAt = -1;
        }

        private void ScheduleDecision(ResidentRecord resident, long at)
        {
            if (!resident.RoutineEnabled || resident.HeldAt >= 0)
            {
                resident.State.nextDecisionAt = -1;
                return;
            }
            resident.State.nextDecisionAt = at;
            if (!started)
                return;
            var id = resident.Id;
            var generation = resident.Generation;
            var slots = Slots(id);
            if (slots.Decision >= 0)
                queue.Release(slots.Decision);
            slots.Decision = queue.Register(WorldEventKind.ResidentActivityDecision, time =>
            {
                if (authoritative &&
                    registry.TryGet(id, out var current) &&
                    current.Generation == generation &&
                    current.RoutineEnabled &&
                    current.HeldAt < 0 &&
                    !current.HasActiveAction)
                {
                    current.State.nextDecisionAt = -1;
                    DecisionRequired?.Invoke(id, time);
                }
            }, (VillageActor)id.Value, Key(id, "decision"));
            queue.Schedule(slots.Decision, at);
        }

        private void Release(ResidentRecord resident)
        {
            reservations.Release(resident.Id, resident.Generation, resident.State.action.slotIds);
            activeRoutes.Remove(resident.Id.Value);
            if (!scheduled.TryGetValue(resident.Id.Value, out var slots))
                return;
            if (slots.Arrival >= 0)
                queue.Release(slots.Arrival);
            if (slots.Complete >= 0)
                queue.Release(slots.Complete);
            if (slots.Decision >= 0)
                queue.Release(slots.Decision);
            scheduled.Remove(resident.Id.Value);
        }

        private Scheduled Slots(ResidentId id)
        {
            if (!scheduled.TryGetValue(id.Value, out var slots))
            {
                slots = new Scheduled();
                scheduled.Add(id.Value, slots);
            }
            return slots;
        }

        private bool Valid(ResidentId id, long generation, ResidentActionPhase phase, out ResidentRecord resident)
        {
            resident = null;
            return authoritative &&
                started &&
                registry.TryGet(id, out resident) &&
                resident.Generation == generation &&
                resident.Phase == phase;
        }

        private static bool Same(ResidentLocation a, ResidentLocation b) => a.SpaceId == b.SpaceId && a.Position.DistanceTo(b.Position) <= .001f;

        private static string Key(ResidentId id, string suffix) => "resident:" + id.Value.ToString("D10", System.Globalization.CultureInfo.InvariantCulture) + ":" + suffix;

        private static long Next(long at) => checked(at + 1);
    }
}
