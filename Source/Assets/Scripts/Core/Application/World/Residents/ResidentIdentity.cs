using System;

namespace Eremorrow.Application.World
{
    public readonly struct ResidentId : IEquatable<ResidentId>, IComparable<ResidentId>
    {
        public int Value { get; }
        public bool IsValid => Value > (int)VillageActor.Player;
        public ResidentId(int value) { Value = value; }
        public static ResidentId FromActor(VillageActor actor) => new ResidentId((int)actor);
        public bool Equals(ResidentId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is ResidentId other && Equals(other);
        public override int GetHashCode() => Value;
        public int CompareTo(ResidentId other) => Value.CompareTo(other.Value);
        public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public static bool operator ==(ResidentId a, ResidentId b) => a.Equals(b);
        public static bool operator !=(ResidentId a, ResidentId b) => !a.Equals(b);
    }

    public readonly struct ResidentLocation
    {
        public string SpaceId { get; }
        public RegionalPoint Position { get; }
        public bool IsValid => !string.IsNullOrWhiteSpace(SpaceId) && Position.IsValid;
        public ResidentLocation(string spaceId, RegionalPoint position) { SpaceId = spaceId ?? string.Empty; Position = position; }
    }

    public static class ResidentSpaces
    {
        public const string World = "world";
        public const string WorldScenePath = "Assets/Scenes/World.unity";
        public const string InteriorPrefix = "interior:";
        public static string Interior(string id) => InteriorPrefix + id;
        private static readonly System.Collections.Generic.Dictionary<VillagePlace, string> villageIds =
            MakeIds<VillagePlace>("village:");
        private static readonly System.Collections.Generic.Dictionary<StoryPlace, string> storyIds =
            MakeIds<StoryPlace>("story:");
        public static string Village(VillagePlace place) => villageIds.TryGetValue(place, out var id) ? id : string.Empty;
        public static string Story(StoryPlace place) => storyIds.TryGetValue(place, out var id) ? id : string.Empty;
        private static System.Collections.Generic.Dictionary<T, string> MakeIds<T>(string prefix) where T : Enum
        {
            var result = new System.Collections.Generic.Dictionary<T, string>();
            foreach (T value in Enum.GetValues(typeof(T)))
                result.Add(value, prefix + Convert.ToInt32(value).ToString(System.Globalization.CultureInfo.InvariantCulture));
            return result;
        }
    }
}
