using System;
using System.Collections.Generic;

namespace Eremorrow.Application.World
{
    // 같은 시각에는 작업 완료와 이주 도착을 반영한 뒤 생활 이벤트와 일과를 처리
    public enum WorldEventKind { WorkCompleted, ResidentArrival, WorldLife, ResidentRoutine, WorkbenchRepaired, RegionalEconomy, RegionalMeal, FreightArrival, FreightDispatch, RegionalResource, SecurityDeadline, ResidentActivityComplete, ResidentActivityArrival, ResidentActivityDecision, ResidentInteractionExpired }

    /// <summary>처리한 월드 이벤트의 종류와 대상 주민을 식별한다</summary>
    public readonly struct WorldEvent
    {
        public WorldEventKind Kind { get; }
        public VillageActor Resident { get; }

        internal WorldEvent(WorldEventKind kind, VillageActor resident)
        {
            Kind = kind;
            Resident = resident;
        }
    }

    /// <summary>등록된 대상마다 다음 이벤트 하나를 시각순으로 관리한다</summary>
    internal sealed class WorldEventQueue
    {
        private struct Slot
        {
            internal WorldEvent Event;
            internal string StableKey;
            internal int Id;
            internal Action<long> Execute;
            internal long At;
            internal int HeapIndex;
        }

        private Slot[] slots = new Slot[4];
        private int[] heap = new int[4];
        private int registered;
        private int nextId;
        private readonly Dictionary<int, int> handles = new();
        private readonly Stack<int> free = new();
        private readonly HashSet<(WorldEventKind, string)> keys = new();
        private long processingAt = -1;
        private int processingPhase = -1;
        internal bool IsReplica { get; }
        internal int Count { get; private set; }
        internal long Now { get; set; }

        internal WorldEventQueue(long start, bool isReplica = false)
        {
            Now = start;
            IsReplica = isReplica;
        }

        internal int Register(WorldEventKind kind, Action<long> execute, VillageActor resident = default, string stableKey = null)
        {
            if (execute == null) throw new ArgumentNullException(nameof(execute));
            stableKey ??= ((int)resident).ToString("D10", System.Globalization.CultureInfo.InvariantCulture);
            if (!keys.Add((kind, stableKey)))
                throw new ArgumentException("같은 사건 종류의 안정 ID가 중복되었습니다: " + stableKey, nameof(stableKey));
            if (registered == slots.Length && free.Count == 0)
            {
                Array.Resize(ref slots, slots.Length * 2);
                Array.Resize(ref heap, slots.Length);
            }
            var index = free.Count > 0 ? free.Pop() : registered++;
            var id = checked(nextId++);
            slots[index] = new Slot { Event = new WorldEvent(kind, resident), Execute = execute,
                StableKey = stableKey, Id = id, HeapIndex = -1 };
            handles.Add(id, index);
            return id;
        }

        internal void Release(int id)
        {
            if (!handles.TryGetValue(id, out var index)) return;
            Cancel(id);
            keys.Remove((slots[index].Event.Kind, slots[index].StableKey));
            handles.Remove(id);
            slots[index] = default;
            slots[index].HeapIndex = -1;
            free.Push(index);
        }

        internal void Schedule(int id, long at)
        {
            if (at < Now)
                throw new ArgumentOutOfRangeException(nameof(at));

            if (!handles.TryGetValue(id, out var slotIndex)) throw new ArgumentException("해제된 사건입니다", nameof(id));
            if (IsReplica) return;
            ref var slot = ref slots[slotIndex];
            // 새 실행 이벤트는 이미 처리한 단계로 같은 시각에 되돌아가지 않음
            if (IsActivity(slot.Event.Kind) && at == processingAt && Phase(slot.Event.Kind) <= processingPhase)
                at = checked(at + 1);
            var index = slot.HeapIndex;
            if (index >= 0)
            {
                var previous = slot.At;
                slot.At = at;
                if (at < previous)
                    SiftUp(index);
                else if (at > previous)
                    SiftDown(index);
                return;
            }

            index = Count++;
            slot.At = at;
            slot.HeapIndex = index;
            heap[index] = slotIndex;
            SiftUp(index);
        }

        internal void Cancel(int id)
        {
            if (!handles.TryGetValue(id, out var slotIndex)) return;
            var index = slots[slotIndex].HeapIndex;
            if (index < 0)
                return;

            slots[slotIndex].HeapIndex = -1;
            Count--;
            if (index == Count)
                return;

            heap[index] = heap[Count];
            slots[heap[index]].HeapIndex = index;
            if (index > 0 && Before(heap[index], heap[(index - 1) / 2]))
                SiftUp(index);
            else
                SiftDown(index);
        }

        internal bool TryDequeue(long through, out WorldEvent worldEvent, out long at, out Action<long> execute)
        {
            if (Count == 0 || slots[heap[0]].At > through)
            {
                worldEvent = default;
                at = 0;
                execute = null;
                return false;
            }

            var slotIndex = heap[0];
            worldEvent = slots[slotIndex].Event;
            at = slots[slotIndex].At;
            execute = slots[slotIndex].Execute;
            processingPhase = processingAt == at ? Math.Max(processingPhase, Phase(worldEvent.Kind)) : Phase(worldEvent.Kind);
            processingAt = at;
            Cancel(slots[slotIndex].Id);
            return true;
        }

        private void SiftUp(int index)
        {
            while (index > 0)
            {
                var parent = (index - 1) / 2;
                if (!Before(heap[index], heap[parent]))
                    return;
                Swap(index, parent);
                index = parent;
            }
        }

        private void SiftDown(int index)
        {
            while (index * 2 + 1 < Count)
            {
                var child = index * 2 + 1;
                if (child + 1 < Count && Before(heap[child + 1], heap[child]))
                    child++;
                if (!Before(heap[child], heap[index]))
                    return;
                Swap(index, child);
                index = child;
            }
        }

        private void Swap(int first, int second)
        {
            var id = heap[first];
            heap[first] = heap[second];
            heap[second] = id;
            slots[heap[first]].HeapIndex = first;
            slots[heap[second]].HeapIndex = second;
        }

        private static bool IsActivity(WorldEventKind kind) => kind switch
        {
            WorldEventKind.ResidentActivityComplete => true,
            WorldEventKind.ResidentActivityArrival => true,
            WorldEventKind.ResidentActivityDecision => true,
            WorldEventKind.ResidentInteractionExpired => true,
            _ => false
        };

        // 기존 이벤트 종류의 선후관계를 보존하고 신규 이벤트만 명시적 단계에 배치
        private static int Phase(WorldEventKind kind) => kind switch
        {
            WorldEventKind.ResidentActivityComplete => 1,
            WorldEventKind.ResidentInteractionExpired => 1,
            WorldEventKind.ResidentActivityArrival => 2,
            WorldEventKind.ResidentActivityDecision => 4,
            _ => 1
        };

        private bool Before(int first, int second)
        {
            ref var a = ref slots[first];
            ref var b = ref slots[second];
            if (a.At != b.At)
                return a.At < b.At;
            var phaseA = Phase(a.Event.Kind);
            var phaseB = Phase(b.Event.Kind);
            if (phaseA != phaseB) return phaseA < phaseB;
            if (a.Event.Kind != b.Event.Kind) return a.Event.Kind < b.Event.Kind;
            return string.CompareOrdinal(a.StableKey, b.StableKey) < 0;
        }
    }
}
