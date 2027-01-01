using System;

namespace Eremorrow.Application.World
{
    public enum ResidentSimulationMode { Far, Near }

    /// <summary>거리와 상태 변화에 따라 주민의 세부 이동 갱신을 배정한다</summary>
    public sealed class ResidentSimulationLod
    {
        private readonly float enterDistanceSquared;
        private readonly float leaveDistanceSquared;
        private readonly double farInterval;
        private long lastRevision = long.MinValue;
        private double nextRefresh;

        public ResidentSimulationMode Mode { get; private set; } = ResidentSimulationMode.Far;
        public long NearUpdates { get; private set; }
        public long FarUpdates { get; private set; }

        public ResidentSimulationLod(float enterDistance, float leaveDistance, double farInterval)
        {
            if (!(enterDistance > 0) || !(leaveDistance >= enterDistance) || float.IsInfinity(leaveDistance))
                throw new ArgumentOutOfRangeException(nameof(leaveDistance));
            if (!(farInterval > 0) || double.IsInfinity(farInterval))
                throw new ArgumentOutOfRangeException(nameof(farInterval));

            enterDistanceSquared = enterDistance * enterDistance;
            leaveDistanceSquared = leaveDistance * leaveDistance;
            this.farInterval = farInterval;
        }

        /// <summary>이번 프레임에 이동 상태를 다시 계산할지 반환한다</summary>
        public bool ShouldRefresh(double realTime, long revision, float distanceSquared, bool interacting = false) =>
            interacting || Mode == ResidentSimulationMode.Near || revision != lastRevision ||
            realTime >= nextRefresh || distanceSquared <= enterDistanceSquared;

        /// <summary>현재 거리로 LOD를 정하고 다음 원거리 갱신 시각을 예약한다</summary>
        public void Refresh(double realTime, long revision, float distanceSquared, bool interacting = false)
        {
            var threshold = Mode == ResidentSimulationMode.Near ? leaveDistanceSquared : enterDistanceSquared;
            Mode = interacting || distanceSquared <= threshold ? ResidentSimulationMode.Near : ResidentSimulationMode.Far;
            lastRevision = revision;
            nextRefresh = realTime + farInterval;
            if (Mode == ResidentSimulationMode.Near)
                NearUpdates++;
            else
                FarUpdates++;
        }
    }
}
