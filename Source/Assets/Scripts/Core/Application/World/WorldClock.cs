using System;

namespace Eremorrow.Application.World
{
    /// <summary>월드의 현재 날짜와 시각을 관리한다</summary>
    public sealed class WorldClock
    {
        public const long MillisecondsPerMinute = 60_000;
        public const int MinutesPerHour = 60;
        public const int MinutesPerDay = 24 * MinutesPerHour;
        public const long MillisecondsPerHour = MinutesPerHour * MillisecondsPerMinute;
        public const long MillisecondsPerDay = MinutesPerDay * MillisecondsPerMinute;

        private static readonly DateTime CalendarStart = new DateTime(1, 3, 1);
        private static readonly long MaximumMilliseconds =
            (DateTime.MaxValue.Ticks - CalendarStart.Ticks) / TimeSpan.TicksPerMillisecond;

        private double remainder;

        /// <summary>첫날 자정부터 누적된 게임 시간을 반환한다</summary>
        public long TotalMilliseconds { get; private set; }

        /// <summary>첫날을 1일로 하는 누적 일차를 반환한다</summary>
        public long DayNumber => TotalMilliseconds / MillisecondsPerDay + 1;

        /// <summary>월드 시각에 해당하는 그레고리력 날짜를 반환한다</summary>
        public DateTime Date => DateAt(TotalMilliseconds);

        internal static DateTime DateAt(long time) => CalendarStart.AddDays(time / MillisecondsPerDay);

        /// <summary>월에 해당하는 현재 계절을 반환한다</summary>
        public WorldSeason Season => Date.Month switch
        {
            >= 3 and <= 5 => WorldSeason.Spring,
            >= 6 and <= 8 => WorldSeason.Summer,
            >= 9 and <= 11 => WorldSeason.Autumn,
            _ => WorldSeason.Winter
        };

        /// <summary>현재 날짜의 시간 진행 비율을 반환한다</summary>
        public double DayFraction => (TotalMilliseconds % MillisecondsPerDay) / (double)MillisecondsPerDay;

        /// <summary>지정한 월드 시각에서 시계를 시작한다</summary>
        public WorldClock(long initialMilliseconds)
        {
            if (initialMilliseconds < 0 || initialMilliseconds > MaximumMilliseconds)
                throw new ArgumentOutOfRangeException(nameof(initialMilliseconds));

            TotalMilliseconds = initialMilliseconds;
        }

        internal WorldClock(long initialMilliseconds, double remainder) : this(initialMilliseconds)
        {
            if (double.IsNaN(remainder) || remainder < 0d || remainder >= 1d)
                throw new ArgumentOutOfRangeException(nameof(remainder));

            this.remainder = remainder;
        }

        internal double Remainder => remainder;

        internal void Advance(double milliseconds)
        {
            if (double.IsNaN(milliseconds) || double.IsInfinity(milliseconds) || milliseconds < 0)
                throw new ArgumentOutOfRangeException(nameof(milliseconds));

            var elapsed = milliseconds + remainder;
            var wholeMilliseconds = checked((long)elapsed);
            var next = checked(TotalMilliseconds + wholeMilliseconds);
            if (next > MaximumMilliseconds)
                throw new OverflowException("월드 달력이 표현할 수 있는 날짜를 초과했습니다");

            TotalMilliseconds = next;
            remainder = elapsed - wholeMilliseconds;
        }

#if UNITY_EDITOR
        /// <summary>날짜 이동 대상으로 선택할 수 있는 월의 일수를 반환한다</summary>
        public int GetDaysInDebugMonth(int month) => DateTime.DaysInMonth(GetDebugTargetYear(month), month);

        internal bool TrySetDate(int month, int day)
        {
            if (month < 1 || month > 12 || day < 1 || day > GetDaysInDebugMonth(month))
                return false;

            var target = new DateTime(GetDebugTargetYear(month), month, day);
            var days = (target - CalendarStart).Days;
            TotalMilliseconds = days * MillisecondsPerDay + TotalMilliseconds % MillisecondsPerDay;
            return true;
        }

        private int GetDebugTargetYear(int month)
        {
            var year = Date.Year;
            // 첫해 시작일보다 앞선 월은 첫 겨울의 날짜로 해석
            return year == CalendarStart.Year && month < CalendarStart.Month ? year + 1 : year;
        }

        internal void SetTimeOfDay(int minuteOfDay)
        {
            if (minuteOfDay < 0 || minuteOfDay >= MinutesPerDay)
                throw new ArgumentOutOfRangeException(nameof(minuteOfDay));

            var dayStart = TotalMilliseconds - TotalMilliseconds % MillisecondsPerDay;
            TotalMilliseconds = checked(dayStart + minuteOfDay * MillisecondsPerMinute);
            remainder = 0;
        }
#endif
    }
}
