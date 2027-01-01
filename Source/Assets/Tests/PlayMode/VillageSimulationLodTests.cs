using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Eremorrow.Application.Persistence;
using Eremorrow.Application.Session;
using Eremorrow.Application.World;
using Eremorrow.Infrastructure.Persistence;
using Eremorrow.Presentation.Bootstrap;
using Eremorrow.Presentation.Characters;
using Eremorrow.Presentation.Persistence;
using Eremorrow.Presentation.Village;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Eremorrow.Tests.PlayMode
{
    public sealed partial class VillageTransitionTests
    {
        private const BindingFlags LodMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        [UnityTest, Category("SimulationLod")]
        public IEnumerator NearResidentsMatchReferenceProductionAndTrade()
        {
            yield return CompareResidentEconomy(leaveVillage: false);
        }

        [UnityTest, Category("SimulationLod")]
        public IEnumerator FarResidentsMatchReferenceAfterSavingAndRestartingBootstrap()
        {
            yield return CompareResidentEconomy(leaveVillage: true);
        }

        [UnityTest, Category("SimulationLod")]
        public IEnumerator UnloadedWorldCompletesTheSameWorkAndTradeBeforeReturning()
        {
            yield return null;
            var actual = bootstrap.Session;
            var reference = RunningCopy(actual);
            var (workStarts, workFinishes, sale) = FirstThomaWork(actual);
            AdvanceEconomy(actual, reference, workStarts + (workFinishes - workStarts) / 2);
            Assert.That(actual.Village.Workbench.finishesAt, Is.EqualTo(workFinishes));
            var originalView = UnityEngine.Object.FindAnyObjectByType<VillageSceneView>();

            Assert.That(SceneManager.SetActiveScene(runnerScene), Is.True);
            yield return SceneManager.UnloadSceneAsync(SceneManager.GetSceneByPath(World));
            Assert.That(SceneManager.GetSceneByPath(World).isLoaded, Is.False);
            Assert.That(UnityEngine.Object.FindAnyObjectByType<VillageSceneView>(), Is.Null);
            AdvanceEconomy(actual, reference, workFinishes);
            Assert.That(actual.Village.Count(InventoryId.ThomaBag, ItemId.Firewood), Is.EqualTo(3));
            AssertEconomy(reference, actual);
            AdvanceEconomy(actual, reference, sale);
            Assert.That(actual.Village.Count(InventoryId.GretaStock, ItemId.Firewood), Is.EqualTo(3));
            AssertEconomy(reference, actual);

            yield return SceneManager.LoadSceneAsync(World, LoadSceneMode.Additive);
            Assert.That(SceneManager.SetActiveScene(SceneManager.GetSceneByPath(World)), Is.True);
            yield return null;
            var restoredView = UnityEngine.Object.FindAnyObjectByType<VillageSceneView>();
            Assert.That(restoredView, Is.Not.Null);
            Assert.That(restoredView, Is.Not.SameAs(originalView));
            Assert.That(bootstrap.Session, Is.SameAs(actual));
            AssertEconomy(reference, actual);
        }

        private IEnumerator CompareResidentEconomy(bool leaveVillage)
        {
            yield return null;
            var actual = bootstrap.Session;
            var reference = RunningCopy(actual);
            var (workStarts, workFinishes, sale) = FirstThomaWork(actual);
            var expectedEvents = new List<(WorldEventKind kind, VillageActor resident, long at)>();
            var actualEvents = new List<(WorldEventKind kind, VillageActor resident, long at)>();
            reference.Simulation.EventProcessed += (worldEvent, at) => expectedEvents.Add((worldEvent.Kind, worldEvent.Resident, at));
            actual.Simulation.EventProcessed += (worldEvent, at) => actualEvents.Add((worldEvent.Kind, worldEvent.Resident, at));
            AdvanceEconomy(actual, reference, workStarts);
            yield return null;

            var view = UnityEngine.Object.FindAnyObjectByType<VillageSceneView>();
            var thoma = ResidentDisplay(view, "thoma");
            var greta = ResidentDisplay(view, "greta");
            var body = FindSceneLink().Player.GetComponent<Rigidbody>();
            PlacePlayer(body, (thoma.animation.transform.position + greta.animation.transform.position) * .5f);
            yield return Until(() => thoma.lod.Mode == ResidentSimulationMode.Near && greta.lod.Mode == ResidentSimulationMode.Near);
            var nearUpdates = thoma.lod.NearUpdates;
            for (var frame = 0; frame < 12; frame++)
                yield return null;
            Assert.That(thoma.lod.NearUpdates, Is.GreaterThan(nearUpdates + 5));
            Assert.That(actual.Village.Workbench.finishesAt, Is.EqualTo(workFinishes));

            AdvanceEconomy(actual, reference, workStarts + (workFinishes - workStarts) / 2);
            AssertEconomy(reference, actual);
            if (leaveVillage)
            {
                PlacePlayer(body, new Vector3(7f, .05f, -370f));
                yield return Until(() => thoma.lod.Mode == ResidentSimulationMode.Far && greta.lod.Mode == ResidentSimulationMode.Far);
                yield return Until(() => SceneManager.GetSceneByName("Chunk 0, -3").isLoaded);
                Assert.That(thoma.animation.gameObject.activeSelf || greta.animation.gameObject.activeSelf, Is.False);
                nearUpdates = thoma.lod.NearUpdates;
                for (var frame = 0; frame < 12; frame++)
                    yield return null;
                Assert.That(thoma.lod.NearUpdates, Is.EqualTo(nearUpdates));

                yield return SaveAndRestartResidentWorld();
                actual = bootstrap.Session;
                actual.Simulation.EventProcessed += (worldEvent, at) => actualEvents.Add((worldEvent.Kind, worldEvent.Resident, at));
                Assert.That(actual.Village.Workbench.finishesAt, Is.EqualTo(workFinishes));
                AssertEconomy(reference, actual);
                view = UnityEngine.Object.FindAnyObjectByType<VillageSceneView>();
                thoma = ResidentDisplay(view, "thoma");
                greta = ResidentDisplay(view, "greta");
                body = FindSceneLink().Player.GetComponent<Rigidbody>();
                yield return Until(() => thoma.lod.Mode == ResidentSimulationMode.Far && greta.lod.Mode == ResidentSimulationMode.Far);
            }

            AdvanceEconomy(actual, reference, workFinishes);
            yield return null;
            Assert.That(actual.Village.Count(InventoryId.ThomaBag, ItemId.Firewood), Is.EqualTo(3));
            Assert.That(actual.Village.Count(InventoryId.ThomaBag, ItemId.Log), Is.EqualTo(10));
            Assert.That(actualEvents.Count(entry => entry.kind == WorldEventKind.WorkCompleted && entry.at == workFinishes), Is.EqualTo(1));
            AssertEconomy(reference, actual);

            AdvanceEconomy(actual, reference, sale);
            yield return null;
            Assert.That(actual.Village.Count(InventoryId.GretaStock, ItemId.Firewood), Is.EqualTo(3));
            Assert.That(actual.Village.Coins(InventoryId.ThomaBag), Is.EqualTo(14));
            Assert.That(actual.Village.Coins(InventoryId.GretaStock), Is.EqualTo(34));
            AssertEconomy(reference, actual);

            if (leaveVillage)
            {
                PlacePlayer(body, (thoma.animation.transform.position + greta.animation.transform.position) * .5f);
                yield return Until(() => thoma.lod.Mode == ResidentSimulationMode.Near && greta.lod.Mode == ResidentSimulationMode.Near);
                Assert.That(thoma.animation.gameObject.activeInHierarchy && greta.animation.gameObject.activeInHierarchy, Is.True);
            }
            Assert.That(actual.Village.TryTradeWithGreta(true, 1), Is.EqualTo(VillageResult.Success));
            Assert.That(reference.Village.TryTradeWithGreta(true, 1), Is.EqualTo(VillageResult.Success));
            AdvanceEconomy(actual, reference, sale + EconomyTime(15));
            Assert.That(actual.Village.Coins(InventoryId.PlayerBag), Is.EqualTo(18));
            Assert.That(actual.Village.Count(InventoryId.PlayerBag, ItemId.Firewood), Is.EqualTo(1));
            AssertEconomy(reference, actual);
            Assert.That(actualEvents, Is.EqualTo(expectedEvents));
        }

        private IEnumerator SaveAndRestartResidentWorld()
        {
            var directory = Path.GetFullPath(Path.Combine("Temp", "SimulationLodSave-" + Guid.NewGuid().ToString("N")));
            try
            {
                var serializer = new UnityJsonSaveGameSerializer();
                var service = new SaveGameService(new AtomicFileSaveStore(directory), serializer);
                var saved = bootstrap.Session.CaptureSave();
                var position = FindSceneLink().Player.transform.position;
                saved.player.scenePath = World;
                saved.player.x = position.x;
                saved.player.y = position.y;
                saved.player.z = position.z;
                service.Save("lod", saved);
                Assert.That(service.TryLoad("lod", out var loaded), Is.True);

                SceneManager.SetActiveScene(runnerScene);
                UnityEngine.Object.Destroy(bootstrap.gameObject);
                yield return null;
                foreach (var path in new[] { World, Bootstrap })
                {
                    var scene = SceneManager.GetSceneByPath(path);
                    if (scene.isLoaded)
                        yield return SceneManager.UnloadSceneAsync(scene);
                }
                var saveType = typeof(UnityJsonSaveGameSerializer).Assembly.GetType("Eremorrow.Presentation.Persistence.GameSaveSlot");
                saveType.GetMethod("QueueLoad", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { loaded });
                yield return SceneManager.LoadSceneAsync(Bootstrap, LoadSceneMode.Additive);
                yield return Until(() => (bootstrap = UnityEngine.Object.FindAnyObjectByType<GameBootstrap>()) != null &&
                    bootstrap.Session.State == GameSessionState.Running);
                Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(World));
            }
            finally
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
            }
        }

        private static (CharacterAnimationDriver animation, ResidentSimulationLod lod) ResidentDisplay(VillageSceneView view, string name)
        {
            var display = typeof(VillageSceneView).GetField(name, LodMembers).GetValue(view);
            return ((CharacterAnimationDriver)display.GetType().GetField("animation", LodMembers).GetValue(display),
                (ResidentSimulationLod)display.GetType().GetField("simulation", LodMembers).GetValue(display));
        }

        private static GameSession RunningCopy(GameSession source)
        {
            var game = new GameSession(source.Definitions, source.CaptureSave());
            game.BeginWorldLoad();
            game.CompleteWorldLoad();
            return game;
        }

        // 일과 시각에 출발해 실제 작업대와 상점에 도착해야 생산과 판매가 진행된다.
        // 별도 복제본으로 이벤트 시점을 찾고 본 실행의 결과와 잔액은 기존 고정 기댓값으로 검증한다.
        private static (long start, long finish, long sale) FirstThomaWork(GameSession source)
        {
            var forecast = RunningCopy(source);
            var rules = source.Definitions.World.Thoma;
            var minute = WorldClock.MillisecondsPerMinute;
            while (!forecast.Village.Workbench.hasJob && forecast.Clock.TotalMilliseconds < EconomyTime(rules.lunchMinute))
                forecast.AdvanceWorldTime(minute);
            var bench = forecast.Village.Workbench;
            Assert.That(bench.hasJob && bench.worker == VillageActor.Thoma, Is.True, "토마의 오전 작업 누락");
            var start = forecast.Clock.TotalMilliseconds;
            var finish = bench.finishesAt;
            Assert.That(finish, Is.GreaterThan(start));
            Assert.That(finish, Is.LessThanOrEqualTo(EconomyTime(rules.lunchMinute)));
            forecast.AdvanceWorldTime(finish - start);
            Assert.That(forecast.Village.Count(InventoryId.ThomaBag, ItemId.Firewood), Is.EqualTo(3));
            var market = EconomyTime(rules.marketMinute);
            forecast.AdvanceWorldTime(market - finish - 1);
            Assert.That(forecast.Village.Count(InventoryId.GretaStock, ItemId.Firewood), Is.Zero);
            Assert.That(forecast.Village.Count(InventoryId.ThomaBag, ItemId.Firewood), Is.EqualTo(3));
            forecast.AdvanceWorldTime(1);
            while (forecast.Village.Count(InventoryId.GretaStock, ItemId.Firewood) == 0 &&
                   forecast.Clock.TotalMilliseconds < market + EconomyTime(15))
                forecast.AdvanceWorldTime(minute);
            Assert.That(forecast.Village.Count(InventoryId.GretaStock, ItemId.Firewood), Is.EqualTo(3),
                "시장이 열린 뒤 15분 안에 장작을 팔지 못했습니다");
            return (start, finish, forecast.Clock.TotalMilliseconds);
        }

        private static long EconomyTime(int minute) => minute * WorldClock.MillisecondsPerMinute;
        private static long EconomyTime(int hour, int minute) => EconomyTime(hour * 60 + minute);

        private static void AdvanceEconomy(GameSession actual, GameSession reference, long at)
        {
            actual.AdvanceWorldTime(at - actual.Clock.TotalMilliseconds);
            while (reference.Clock.TotalMilliseconds < at)
                reference.AdvanceWorldTime(Math.Min(WorldClock.MillisecondsPerMinute, at - reference.Clock.TotalMilliseconds));
        }

        private static void AssertEconomy(GameSession expected, GameSession actual)
        {
            var reference = expected.CaptureSave();
            var snapshot = actual.CaptureSave();
            Assert.That(JsonUtility.ToJson(snapshot.world), Is.EqualTo(JsonUtility.ToJson(reference.world)));
            Assert.That(JsonUtility.ToJson(snapshot.player.bag), Is.EqualTo(JsonUtility.ToJson(reference.player.bag)));
            Assert.That(JsonUtility.ToJson(snapshot.player.life), Is.EqualTo(JsonUtility.ToJson(reference.player.life)));
            Assert.That(snapshot.player.quests, Is.EqualTo(reference.player.quests));
            Assert.That(snapshot.world.quests, Is.EqualTo(reference.world.quests));
        }
    }
}
