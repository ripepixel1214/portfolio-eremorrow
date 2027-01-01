using System;
using System.Collections.Generic;

namespace Eremorrow.Application.World
{
    public enum ResidentActionPhase { None, Travelling, Performing, Completed, Failed, Cancelled }

    [Serializable]
    public sealed class ResidentSimulationSave
    {
        public const int CurrentSchemaVersion = 2;
        public int schemaVersion = CurrentSchemaVersion;
        public ResidentInteractionLease[] interactionLeases = Array.Empty<ResidentInteractionLease>();
        public string catalogVersion = string.Empty;
        public string geometryVersion = string.Empty;
        public ResidentSave[] residents = Array.Empty<ResidentSave>();
        public long navigationBudgetMinute = -1;
        public int navigationRemainingExpansions;
        public int navigationRemainingProbes;
        public LegacyResidentFollowSave[] legacyFollowers = Array.Empty<LegacyResidentFollowSave>();
    }

    [Serializable]
    public sealed class ResidentSave
    {
        public int id;
        public string homePlaceId = string.Empty;
        public bool routineEnabled = true;
        public long heldAt = -1;
        public long lastWorkedDay = -1;
        public string placeId = string.Empty;
        public string spaceId = string.Empty;
        public RegionalPoint position;
        public long generation;
        public long nextDecisionAt = -1;
        public ResidentActionSave action = new ResidentActionSave();
        public ResidentJourneySave journey;
    }

    [Serializable]
    public sealed class ResidentActionSave
    {
        public string kind = string.Empty;
        public ResidentActionPhase phase;
        public string targetPlaceId = string.Empty;
        public string[] slotIds = Array.Empty<string>();
        public string[] edgeIds = Array.Empty<string>();
        public long startedAt, arrivesAt, completesAt;
        public long duration;
        public float speed;
        public float clearance;
        public string operationId = string.Empty;
        public string failure = string.Empty;
        public long deadline = -1;
        public bool untilDeadline;
        public int partnerId;
        public string meetingId = string.Empty;
        public float progressFrom;
        public float progressTo = 1f;
        public float interruptedProgress;
        public RegionalPoint[] connectorPoints = Array.Empty<RegionalPoint>();
    }

    public sealed class ResidentRecord
    {
        internal readonly ResidentSave State;
        internal ResidentRecord(ResidentSave state) { State = state; }
        public ResidentId Id => new ResidentId(State.id);
        public string HomePlaceId => State.homePlaceId;
        public bool RoutineEnabled => State.routineEnabled;
        public long HeldAt => State.heldAt;
        public long LastWorkedDay => State.lastWorkedDay;
        public string PlaceId => State.placeId;
        public long Generation => State.generation;
        public ResidentActionPhase Phase => State.action.phase;
        public string ActionKind => State.action.kind;
        public string TargetPlaceId => State.action.targetPlaceId;
        public string OperationId => State.action.operationId;
        public bool HasActiveAction => Phase == ResidentActionPhase.Travelling || Phase == ResidentActionPhase.Performing;
        public ResidentLocation StationaryLocation => new ResidentLocation(State.spaceId, State.position);
        public ResidentSave Capture() => ResidentRegistry.Copy(State);
    }

    public sealed class ResidentRegistry
    {
        private readonly SortedDictionary<int, ResidentRecord> residents = new SortedDictionary<int, ResidentRecord>();
        public int Count => residents.Count;
        public IEnumerable<ResidentRecord> Residents => residents.Values;
        public string CatalogVersion { get; private set; }

        public ResidentRegistry(ResidentSimulationSave save = null)
        {
            save = save ?? new ResidentSimulationSave();
            if (save.schemaVersion != ResidentSimulationSave.CurrentSchemaVersion ||
                save.residents == null ||
                save.catalogVersion == null)
                throw new ArgumentException("지원하지 않는 주민 저장 형식");
            CatalogVersion = save.catalogVersion;
            foreach (var source in save.residents)
            {
                Validate(source);
                if (residents.ContainsKey(source.id))
                    throw new ArgumentException("중복 주민 ID");
                residents.Add(source.id, new ResidentRecord(Copy(source)));
            }
        }

        public bool TryGet(ResidentId id, out ResidentRecord resident) => residents.TryGetValue(id.Value, out resident);

        internal void SetCatalogVersion(string version) { CatalogVersion = version; }

        internal bool Add(ResidentSave source)
        {
            Validate(source);
            if (residents.ContainsKey(source.id))
                return false;
            residents.Add(source.id, new ResidentRecord(Copy(source)));
            return true;
        }

        public ResidentSimulationSave Capture(bool network = false)
        {
            var result = new ResidentSimulationSave { catalogVersion = CatalogVersion, residents = new ResidentSave[Count] };
            var i = 0;
            foreach (var resident in residents.Values)
                result.residents[i++] = Copy(resident.State, network);
            return result;
        }

        private static void Validate(ResidentSave state)
        {
            if (state == null ||
                !new ResidentId(state.id).IsValid ||
                state.generation < 0 ||
                state.nextDecisionAt < -1 ||
                state.heldAt < -1 ||
                state.lastWorkedDay < -1 ||
                state.homePlaceId == null ||
                state.placeId == null ||
                string.IsNullOrWhiteSpace(state.spaceId) ||
                !state.position.IsValid)
                throw new ArgumentException("유효하지 않은 주민 상태");
            if (state.journey != null && !state.journey.IsValid)
                throw new ArgumentException("유효하지 않은 주민 장거리 이동 상태");
            if (state.journey != null)
            {
                foreach (var point in state.journey.waypoints)
                    if (!point.IsValid)
                        throw new ArgumentException("유효하지 않은 주민 장거리 경로");
                foreach (var edge in state.journey.blocked)
                    if (edge == null || !edge.from.IsValid || !edge.to.IsValid)
                        throw new ArgumentException("유효하지 않은 차단 경로");
            }
            var a = state.action;
            if (a == null ||
                a.kind == null ||
                a.targetPlaceId == null ||
                a.slotIds == null ||
                a.edgeIds == null ||
                a.operationId == null ||
                a.failure == null ||
                a.meetingId == null ||
                a.connectorPoints == null ||
                a.deadline < -1 ||
                a.untilDeadline && a.deadline < 0 ||
                a.partnerId < 0 ||
                (a.partnerId == 0) != (a.meetingId.Length == 0) ||
                a.partnerId == state.id ||
                !float.IsFinite(a.progressFrom) ||
                !float.IsFinite(a.progressTo) ||
                !float.IsFinite(a.interruptedProgress) ||
                a.progressFrom < 0 ||
                a.progressFrom > a.progressTo ||
                a.progressTo != 1 ||
                a.interruptedProgress < 0 ||
                a.interruptedProgress > 1 ||
                !Enum.IsDefined(typeof(ResidentActionPhase), a.phase))
                throw new ArgumentException("유효하지 않은 주민 활동");
            foreach (var point in a.connectorPoints)
                if (!point.IsValid)
                    throw new ArgumentException("유효하지 않은 연결 경로 좌표");
            if (a.connectorPoints.Length == 1 ||
                a.connectorPoints.Length > 0 && a.edgeIds.Length > 0)
                throw new ArgumentException("연결 경로 중복 또는 누락");
            if (a.phase == ResidentActionPhase.Travelling || a.phase == ResidentActionPhase.Performing)
            {
                var free = (ResidentSpecialKinds.Contains(a.kind) ||
                            ResidentSecurityKinds.Contains(a.kind) ||
                            a.kind == ResidentWorldNavigator.Transit) &&
                    a.targetPlaceId.Length == 0 &&
                    a.connectorPoints.Length >= 2 &&
                    a.edgeIds.Length == 0 &&
                    a.slotIds.Length == 0 &&
                    a.partnerId == 0;
                if (state.generation == 0 ||
                    string.IsNullOrWhiteSpace(a.kind) ||
                    string.IsNullOrWhiteSpace(a.targetPlaceId) && !free ||
                    a.startedAt < 0 ||
                    (a.phase == ResidentActionPhase.Travelling ? a.arrivesAt <= a.startedAt : a.arrivesAt < a.startedAt) ||
                    a.duration <= 0 ||
                    a.completesAt < a.arrivesAt ||
                    a.duration != a.completesAt - a.arrivesAt ||
                    !float.IsFinite(a.speed) ||
                    a.speed <= 0 ||
                    !float.IsFinite(a.clearance) ||
                    a.clearance <= 0)
                    throw new ArgumentException("주민 활동 시각 또는 이동 계약 불일치");
                var slots = new HashSet<string>(StringComparer.Ordinal);
                foreach (var slot in a.slotIds)
                    if (string.IsNullOrWhiteSpace(slot) || !slots.Add(slot))
                        throw new ArgumentException("중복 또는 빈 예약 슬롯");
                foreach (var edge in a.edgeIds)
                    if (string.IsNullOrWhiteSpace(edge))
                        throw new ArgumentException("빈 경로 ID");
            }
        }

        internal static ResidentSave Copy(ResidentSave s, bool network = false) => new ResidentSave
        {
            id = s.id,
            homePlaceId = s.homePlaceId,
            routineEnabled = s.routineEnabled,
            heldAt = s.heldAt,
            lastWorkedDay = s.lastWorkedDay,
            placeId = s.placeId,
            spaceId = s.spaceId,
            position = s.position,
            generation = s.generation,
            nextDecisionAt = s.nextDecisionAt,
            action = CopyAction(s.action),
            journey = s.journey?.Copy(network)
        };

        internal static ResidentActionSave CopyAction(ResidentActionSave a) => new ResidentActionSave
        {
            kind = a.kind,
            phase = a.phase,
            targetPlaceId = a.targetPlaceId,
            slotIds = (string[])a.slotIds.Clone(),
            edgeIds = (string[])a.edgeIds.Clone(),
            startedAt = a.startedAt,
            arrivesAt = a.arrivesAt,
            completesAt = a.completesAt,
            duration = a.duration,
            speed = a.speed,
            clearance = a.clearance,
            operationId = a.operationId,
            failure = a.failure,
            deadline = a.deadline,
            untilDeadline = a.untilDeadline,
            partnerId = a.partnerId,
            meetingId = a.meetingId,
            progressFrom = a.progressFrom,
            progressTo = a.progressTo,
            interruptedProgress = a.interruptedProgress,
            connectorPoints = (RegionalPoint[])a.connectorPoints.Clone()
        };
    }

    public sealed class ResidentReservationTable
    {
        private readonly struct Owner
        {
            internal readonly ResidentId Id;
            internal readonly long Generation;

            internal Owner(ResidentId id, long generation)
            {
                Id = id;
                Generation = generation;
            }
        }

        private readonly Dictionary<string, Owner> slots = new Dictionary<string, Owner>(StringComparer.Ordinal);

        public bool IsReserved(string slot) => slots.ContainsKey(slot ?? string.Empty);

        internal bool TryReserve(ResidentId id, long generation, string[] requested)
        {
            foreach (var slot in requested)
                if (slots.TryGetValue(slot, out var owner) &&
                    (owner.Id != id || owner.Generation != generation))
                    return false;
            foreach (var slot in requested)
                slots[slot] = new Owner(id, generation);
            return true;
        }

        internal bool Owns(ResidentId id, long generation, string[] requested)
        {
            foreach (var slot in requested)
                if (!slots.TryGetValue(slot, out var owner) ||
                    owner.Id != id ||
                    owner.Generation != generation)
                    return false;
            return true;
        }

        internal void Release(ResidentId id, long generation, string[] requested)
        {
            foreach (var slot in requested)
                if (slots.TryGetValue(slot, out var owner) &&
                    owner.Id == id &&
                    owner.Generation == generation)
                    slots.Remove(slot);
        }
    }
}
