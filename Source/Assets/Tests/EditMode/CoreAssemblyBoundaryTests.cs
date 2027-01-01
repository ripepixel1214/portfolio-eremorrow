using System;
using System.Linq;
using System.IO;
using System.Reflection;
using Eremorrow.Application.Persistence;
using Eremorrow.Application.Session;
using Eremorrow.Application.World;
using Eremorrow.Infrastructure.Persistence;
using NUnit.Framework;

namespace Eremorrow.Tests.EditMode
{
    public sealed class CoreAssemblyBoundaryTests
    {
        [Test]
        public void CoreAssembly_DoesNotReferenceUnityEngine()
        {
            var coreAssembly = Assembly.Load("Eremorrow.Core");
            var referencesUnityEngine = coreAssembly
                .GetReferencedAssemblies()
                .Any(reference => reference.Name.StartsWith("UnityEngine", StringComparison.Ordinal));

            Assert.That(referencesUnityEngine, Is.False);
        }

        [Test]
        public void GameSession_CompletesInitialWorldLoad()
        {
            var session = new GameSession(PlayerLifeTestRules.Definitions);
            var lastNotifiedState = GameSessionState.Created;
            session.StateChanged += state => lastNotifiedState = state;

            session.BeginWorldLoad();
            session.CompleteWorldLoad();

            Assert.That(session.State, Is.EqualTo(GameSessionState.Running));
            Assert.That(lastNotifiedState, Is.EqualTo(GameSessionState.Running));
        }

        [Test]
        public void GameSession_RejectsCompletionBeforeWorldLoad()
        {
            var session = new GameSession(PlayerLifeTestRules.Definitions);

            Assert.Throws<InvalidOperationException>(session.CompleteWorldLoad);
        }

        [Test]
        public void AtomicFileSaveStore_ReplacesExistingSlot()
        {
            var testDirectory = Path.Combine(Path.GetTempPath(), "EremorrowTests", Guid.NewGuid().ToString("N"));

            try
            {
                var store = new AtomicFileSaveStore(testDirectory);

                store.Write("slot", "first");
                store.Write("slot", "second");

                Assert.That(store.TryRead("slot", out var contents), Is.True);
                Assert.That(contents, Is.EqualTo("second"));
                Assert.That(File.Exists(Path.Combine(testDirectory, "slot.json.tmp")), Is.False);
            }
            finally
            {
                if (Directory.Exists(testDirectory))
                    Directory.Delete(testDirectory, true);
            }
        }

        [Test]
        public void IndependentStoresSeeOnlyCompleteSavesAndLeaveOtherFilesAlone()
        {
            var directory = Path.Combine(Path.GetTempPath(), "EremorrowTests", Guid.NewGuid().ToString("N"));
            try
            {
                var first = new AtomicFileSaveStore(directory);
                var second = new AtomicFileSaveStore(directory);
                var a = new string('가', 32768);
                var b = new string('나', 32768);
                first.Write("world", a);
                second.Write("cooperative-world", "other slot");
                var other = Path.Combine(directory, "world.json.tmp");
                File.WriteAllText(other, "unrelated");
                System.Threading.Tasks.Parallel.Invoke(() => Save(first, a), () => Save(second, b));
                Assert.AreEqual("unrelated", File.ReadAllText(other));
                Assert.True(second.TryRead("cooperative-world", out var contents));
                Assert.AreEqual("other slot", contents);
                Assert.AreEqual(3, Directory.GetFiles(directory).Length);

                void Save(AtomicFileSaveStore store, string value)
                {
                    for (var i = 0; i < 4; i++)
                    {
                        store.Write("world", value);
                        if (!store.TryRead("world", out var read) || read != a && read != b)
                            throw new InvalidDataException("부분 기록 노출");
                    }
                }
            }
            finally
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
        }

#if UNITY_EDITOR_WIN
        [Test]
        public void LockedSlotKeepsLastSaveAndCanBeReplacedAfterUnlock()
        {
            var directory = Path.Combine(Path.GetTempPath(), "EremorrowTests", Guid.NewGuid().ToString("N"));
            try
            {
                var store = new AtomicFileSaveStore(directory);
                store.Write("world", "이전 기록");
                var file = Path.Combine(directory, "world.json");
                var previous = File.ReadAllBytes(file);
                using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Assert.Catch<IOException>(() => store.Write("world", "기록 시도"));
                CollectionAssert.AreEqual(previous, File.ReadAllBytes(file));
                Assert.AreEqual(1, Directory.GetFiles(directory).Length);
                Assert.True(new AtomicFileSaveStore(directory).TryRead("world", out var contents));
                Assert.AreEqual("이전 기록", contents);
                store.Write("world", "다음 기록");
                Assert.True(store.TryRead("world", out contents));
                Assert.AreEqual("다음 기록", contents);
                Assert.AreEqual(1, Directory.GetFiles(directory).Length);
            }
            finally
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
        }
#endif

        [Test]
        public void InterruptedReplacementReadsOnlyPairedPreviousSlotWithoutTouchingEitherFile()
        {
            var directory = Path.Combine(Path.GetTempPath(), "EremorrowTests", Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(directory);
                var store = new AtomicFileSaveStore(directory);
                var attempt = Path.Combine(directory, "world.json." + Guid.NewGuid().ToString("N"));
                File.WriteAllText(attempt + ".bak", "previous");
                File.WriteAllText(Path.Combine(directory, "world.json.other.bak"), "ignore");
                File.WriteAllText(Path.Combine(directory, "world.json.other.tmp"), "ignore");
                Assert.False(store.TryRead("world", out _));
                File.WriteAllText(attempt + ".tmp", "partial");
                Assert.False(store.TryRead("cooperative-world", out _));
                Assert.True(store.TryRead("world", out var contents));
                Assert.AreEqual("previous", contents);
                Assert.False(File.Exists(Path.Combine(directory, "world.json")));
                store.Write("world", "new");
                Assert.True(store.TryRead("world", out contents));
                Assert.AreEqual("new", contents);
                Assert.AreEqual("previous", File.ReadAllText(attempt + ".bak"));
                Assert.AreEqual("partial", File.ReadAllText(attempt + ".tmp"));
            }
            finally
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
        }

        [Test]
        public void AtomicFileSaveStore_RejectsPathTraversal()
        {
            var store = new AtomicFileSaveStore(Path.GetTempPath());

            Assert.Throws<ArgumentException>(() => store.Write("../outside", "data"));
        }

        [Test]
        public void SaveGameService_RejectsUnsupportedSchema()
        {
            var data = new SaveGameData { schemaVersion = SaveGameData.CurrentSchemaVersion + 1 };
            var service = new SaveGameService(new StubFileStore(), new StubSerializer(data));

            Assert.Throws<NotSupportedException>(() => service.TryLoad("slot", out _));
        }

        [Test]
        public void GameSession_ReplicaHasNoPendingAuthorityEventsBeforeConnection()
        {
            var host = new GameSession(PlayerLifeTestRules.Definitions);
            var replica = new GameSession(host.Definitions, host.CaptureSave(), isReplica: true);
            Assert.That(replica.IsReplica, Is.True);
            Assert.That(replica.Simulation.Life.IsReplica, Is.True);
            Assert.That(replica.Simulation.ScheduledEventCount, Is.Zero);
            Assert.That(replica.Simulation.ProcessedEventCount, Is.Zero);
        }

        [Test]
        public void SaveGameService_DoesNotTreatMissingV3ResidentsAsLegacy()
        {
            var data = new SaveGameData();
            var service = new SaveGameService(new StubFileStore(), new StubSerializer(data));
            Assert.Throws<ArgumentException>(() => service.TryLoad("slot", out _));
        }

        [Test]
        public void SaveGameService_LoadsV2WithoutWritingOriginal()
        {
            var data = new SaveGameData { schemaVersion = 2 };
            data.world.worldId = "preserved";
            var store = new StubFileStore();
            var service = new SaveGameService(store, new StubSerializer(data));
            Assert.That(service.TryLoad("slot", out var migrated), Is.True);
            Assert.That(migrated.schemaVersion, Is.EqualTo(SaveGameData.CurrentSchemaVersion));
            Assert.That(migrated.world.worldId, Is.EqualTo("preserved"));
            Assert.That(migrated.world.residentAI.schemaVersion, Is.Zero);
            Assert.That(store.Writes, Is.Zero);
        }

        private sealed class StubFileStore : ISaveFileStore
        {
            public int Writes { get; private set; }
            public bool TryRead(string slotName, out string contents)
            {
                contents = "data";
                return true;
            }

            public void Write(string slotName, string contents)
            {
                Writes++;
            }
        }

        private sealed class StubSerializer : ISaveGameSerializer
        {
            private readonly SaveGameData data;

            public StubSerializer(SaveGameData data)
            {
                this.data = data;
            }

            public string Serialize(SaveGameData source)
            {
                return "data";
            }

            public SaveGameData Deserialize(string contents)
            {
                return data;
            }
        }
    }
}
