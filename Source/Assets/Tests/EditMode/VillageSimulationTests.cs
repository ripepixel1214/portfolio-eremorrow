using System;
using System.Collections.Generic;
using Eremorrow.Application.Session;
using Eremorrow.Application.World;
using NUnit.Framework;

namespace Eremorrow.Tests.EditMode
{
    public sealed class VillageSimulationTests
    {
        [Test]
        public void ResidentsProduceTradeAndReturnHomeWithoutAPlayerCommand()
        {
            var session = Start();
            var village = session.Village;
            Assert.That(session.Simulation.GetResident(VillageActor.Thoma).destination, Is.EqualTo(VillagePlace.Walk));

            AdvanceTo(session, 9, 15);
            Assert.That(session.Simulation.GetResident(VillageActor.Thoma).activity, Is.EqualTo(VillageActivity.Working));
            Assert.That(village.Workbench.finishesAt, Is.EqualTo(TimeOf(9, 46)));
            Assert.That(village.Count(InventoryId.ThomaBag, ItemId.Firewood), Is.Zero);

            AdvanceTo(session, 9, 46);
            Assert.That(village.Count(InventoryId.ThomaBag, ItemId.Log), Is.EqualTo(10));
            Assert.That(village.Count(InventoryId.ThomaBag, ItemId.Firewood), Is.EqualTo(3));

            AdvanceTo(session, 12, 45);
            Assert.That(session.Simulation.GetResident(VillageActor.Thoma).activity, Is.EqualTo(VillageActivity.Lunch));
            AdvanceTo(session, 13, 15);
            Assert.That(village.Count(InventoryId.ThomaBag, ItemId.Firewood), Is.Zero);
            Assert.That(village.Count(InventoryId.GretaStock, ItemId.Firewood), Is.EqualTo(3));
            Assert.That(village.Coins(InventoryId.ThomaBag), Is.EqualTo(14));
            Assert.That(village.Coins(InventoryId.GretaStock), Is.EqualTo(34));

            AdvanceTo(session, 21, 30);
            Assert.That(session.Simulation.GetResident(VillageActor.Thoma).place, Is.EqualTo(VillagePlace.ThomaHome));
            Assert.That(session.Simulation.GetResident(VillageActor.Thoma).activity, Is.EqualTo(VillageActivity.Sleeping));
            Assert.That(session.Simulation.GetResident(VillageActor.Greta).activity, Is.EqualTo(VillageActivity.Resting));
        }

        [Test]
        public void ResidentsWalkToTheSameLunchPlaceBeforeTalking()
        {
            var session = Start();
            AdvanceTo(session, 12, 20);
            var greta = session.Simulation.GetResident(VillageActor.Greta);
            Assert.That(greta.activity, Is.EqualTo(VillageActivity.Walking));
            Assert.That(greta.destination, Is.EqualTo(VillagePlace.InnTable));
            Assert.That(session.Simulation.TryGetResidentSpeech(out _, out _), Is.False);

            AdvanceTo(session, 12, 46);
            Assert.That(session.Simulation.GetResident(VillageActor.Thoma).place, Is.EqualTo(VillagePlace.InnTable));
            Assert.That(session.Simulation.GetResident(VillageActor.Greta).place, Is.EqualTo(VillagePlace.InnTable));
            Assert.That(session.Simulation.TryGetResidentSpeech(out var speaker, out _), Is.True);
            Assert.That(speaker, Is.EqualTo(VillageActor.Greta));

            AdvanceTo(session, 13, 0);
            Assert.That(session.Simulation.GetResident(VillageActor.Greta).activity, Is.EqualTo(VillageActivity.Walking));
            Assert.That(session.Simulation.TryGetResidentSpeech(out _, out _), Is.False);
        }

        [TestCase(VillageActor.Nia)]
        [TestCase(VillageActor.Horman)]
        public void CommutingResidentsEnterTheirResidenceAfterReturning(VillageActor actor)
        {
            var session = Start();
            var life = session.Simulation.Life;
            Assert.That(life.TryWillowferryRoutine(actor, out _, out _, out var atResidence), Is.True);
            Assert.That(atResidence, Is.False);

            AdvanceTo(session, 17, 15);
            Assert.That(life.TryWillowferryRoutine(actor, out _, out var walking, out atResidence), Is.True);
            Assert.That(walking, Is.True);
            Assert.That(atResidence, Is.False);

            AdvanceTo(session, 17, 30);
            Assert.That(life.TryWillowferryRoutine(actor, out var point, out walking, out atResidence), Is.True);
            Assert.That(walking, Is.False);
            Assert.That(atResidence, Is.True);
            var home = actor == VillageActor.Nia ? life.World.Willowferry.niaDoor : life.World.Willowferry.hormanRest;
            Assert.That(point.x, Is.EqualTo(home.x));
            Assert.That(point.z, Is.EqualTo(home.z));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MissingLogsOrBrokenWorkbenchChangesTheMorningRoutine(bool broken)
        {
            var saved = Start().CaptureSave();
            if (broken)
                saved.world.village.workbench.operational = false;
            else
                saved.world.village.thomaBag.stacks = Array.Empty<ItemStack>();
            var session = Start(new GameSession(PlayerLifeTestRules.Definitions, saved));
            AdvanceTo(session, 9, 15);
            Assert.That(session.Simulation.GetResident(VillageActor.Thoma).activity, Is.EqualTo(VillageActivity.Resting));
            Assert.That(session.Village.Workbench.hasJob, Is.False);

            AdvanceTo(session, 13, 30);
            Assert.That(session.Village.Count(InventoryId.GretaStock, ItemId.Firewood), Is.Zero);
            Assert.That(session.Village.Coins(InventoryId.ThomaBag), Is.EqualTo(8));
            Assert.That(session.Village.Coins(InventoryId.GretaStock), Is.EqualTo(40));
        }

        [Test]
        public void AJobResumesOnceAndMatchesFineGrainedTimeAdvancement()
        {
            var continuous = Start();
            var original = Start();
            AdvanceTo(original, 9, 30);
            var frozen = original.CaptureSave();
            var resumed = Start(new GameSession(PlayerLifeTestRules.Definitions, frozen));
            Assert.That(resumed.Village.Workbench.finishesAt, Is.EqualTo(TimeOf(9, 46)));
            for (var time = TimeOf(8, 1); time <= TimeOf(15, 0); time += WorldClock.MillisecondsPerMinute)
                continuous.AdvanceWorldTime(time - continuous.Clock.TotalMilliseconds);

            AdvanceTo(resumed, 15, 0);
            Assert.That(resumed.Village.Count(InventoryId.ThomaBag, ItemId.Log), Is.EqualTo(10));
            Assert.That(resumed.Village.Count(InventoryId.GretaStock, ItemId.Firewood), Is.EqualTo(3));
            Assert.That(resumed.Village.Coins(InventoryId.ThomaBag), Is.EqualTo(continuous.Village.Coins(InventoryId.ThomaBag)));
            Assert.That(resumed.Simulation.GetResident(VillageActor.Thoma), Is.EqualTo(continuous.Simulation.GetResident(VillageActor.Thoma)));
            Assert.That(frozen.world.village.thomaBag.stacks[0].quantity, Is.EqualTo(12));
        }

        [Test]
        public void PlayerUsesTheSameWorkbenchAndStockAndChangesTheNextResidentSale()
        {
            var session = Start();
            var village = session.Village;
            AdvanceTo(session, 8, 10);
            Assert.That(village.TryStartPlayerWork(), Is.EqualTo(VillageResult.Success));
            Assert.That(village.TryStartPlayerWork(), Is.EqualTo(VillageResult.WorkbenchBusy));
            QuestTests.CompleteInnRoom(session.Simulation.Life);
            Assert.That(village.TryTransfer(VillageActor.Player, InventoryId.PlayerBag, InventoryId.PlayerChest, ItemId.Log, 1),
                Is.EqualTo(VillageResult.OutOfStock));

            AdvanceTo(session, 8, 55);
            Assert.That(village.CollectWorkbenchFirewood(), Is.EqualTo(VillageResult.Success));
            Assert.That(village.Count(InventoryId.PlayerBag, ItemId.Firewood), Is.EqualTo(3));
            Assert.That(village.TryTradeWithGreta(false, 1), Is.EqualTo(VillageResult.Success));
            Assert.That(village.TryTransfer(VillageActor.Player, InventoryId.GretaStock, InventoryId.PlayerBag, ItemId.Firewood, 1),
                Is.EqualTo(VillageResult.NoAccess));
            AdvanceTo(session, 13, 15);
            Assert.That(village.Coins(InventoryId.ThomaBag), Is.EqualTo(12));
            Assert.That(village.Count(InventoryId.ThomaBag, ItemId.Firewood), Is.EqualTo(1));

            Assert.That(village.TryTradeWithGreta(true, 1), Is.EqualTo(VillageResult.Success));
            Assert.That(village.Count(InventoryId.GretaStock, ItemId.Firewood), Is.EqualTo(2));
            Assert.That(village.TryTradeWithGreta(true, 3), Is.EqualTo(VillageResult.OutOfStock));
            Assert.That(village.Coins(InventoryId.PlayerBag), Is.EqualTo(20));
            AdvanceTo(session, 13, 30);
            Assert.That(village.Count(InventoryId.GretaStock, ItemId.Firewood), Is.EqualTo(3));
            Assert.That(village.Coins(InventoryId.ThomaBag), Is.EqualTo(14));
        }

        [Test]
        public void BreakingAWorkbenchReleasesTheReservedMaterials()
        {
            var session = Start();
            AdvanceTo(session, 9, 15);
            session.Village.SetWorkbenchOperational(false);
            AdvanceTo(session, 15, 0);
            Assert.That(session.Village.Workbench.hasJob, Is.False);
            Assert.That(session.Village.Count(InventoryId.ThomaBag, ItemId.Log), Is.EqualTo(12));
            Assert.That(session.Village.Count(InventoryId.GretaStock, ItemId.Firewood), Is.Zero);
            Assert.That(session.Village.Coins(InventoryId.ThomaBag), Is.EqualTo(8));
        }

        [Test]
        public void GretaDeliveryPersistsAndTransfersTheExistingItemsAndCoinsOnce()
        {
            var session = Start();
            var village = session.Village;
            Assert.That(session.Simulation.Life.DeliverQuest(QuestId.FirewoodDelivery, VillageActor.Greta), Is.EqualTo(VillageResult.DeliveryUnavailable));
            Assert.That(session.Simulation.Life.AcceptQuest(QuestId.FirewoodDelivery, VillageActor.Greta), Is.EqualTo(VillageResult.Success));
            Assert.That(session.Simulation.Life.AcceptQuest(QuestId.FirewoodDelivery, VillageActor.Greta), Is.EqualTo(VillageResult.AlreadyDone));
            Assert.That(session.Simulation.Life.DeliverQuest(QuestId.FirewoodDelivery, VillageActor.Greta), Is.EqualTo(VillageResult.OutOfStock));
            Assert.That(session.Simulation.Life.Quest(QuestId.FirewoodDelivery).stage, Is.EqualTo(QuestStage.Accepted));
            Assert.That(village.Coins(InventoryId.PlayerBag), Is.EqualTo(20));
            Assert.That(village.Coins(InventoryId.GretaStock), Is.EqualTo(40));

            Assert.That(village.TryStartPlayerWork(), Is.EqualTo(VillageResult.Success));
            AdvanceTo(session, 8, 45);
            var accepted = Start(new GameSession(PlayerLifeTestRules.Definitions, session.CaptureSave()));
            Assert.That(accepted.Simulation.Life.Quest(QuestId.FirewoodDelivery).stage, Is.EqualTo(QuestStage.Accepted));
            Assert.That(accepted.Village.CollectWorkbenchFirewood(), Is.EqualTo(VillageResult.Success));
            Assert.That(accepted.Simulation.Life.DeliverQuest(QuestId.FirewoodDelivery, VillageActor.Greta), Is.EqualTo(VillageResult.Success));

            var completedSession = Start(new GameSession(PlayerLifeTestRules.Definitions, accepted.CaptureSave()));
            var completed = completedSession.Village;
            Assert.That(completedSession.Simulation.Life.Quest(QuestId.FirewoodDelivery).stage, Is.EqualTo(QuestStage.Completed));
            Assert.That(completedSession.Simulation.Life.AcceptQuest(QuestId.FirewoodDelivery, VillageActor.Greta), Is.EqualTo(VillageResult.AlreadyDone));
            Assert.That(completedSession.Simulation.Life.DeliverQuest(QuestId.FirewoodDelivery, VillageActor.Greta), Is.EqualTo(VillageResult.DeliveryUnavailable));
            Assert.That(completed.Count(InventoryId.PlayerBag, ItemId.Firewood), Is.Zero);
            Assert.That(completed.Count(InventoryId.GretaStock, ItemId.Firewood), Is.EqualTo(3));
            Assert.That(completed.Coins(InventoryId.PlayerBag), Is.EqualTo(26));
            Assert.That(completed.Coins(InventoryId.GretaStock), Is.EqualTo(34));
        }

        [Test]
        public void UnfundedDeliveryKeepsTheItemsWalletsAndRequestIntact()
        {
            var session = Start();
            Assert.That(session.Simulation.Life.AcceptQuest(QuestId.FirewoodDelivery, VillageActor.Greta), Is.EqualTo(VillageResult.Success));
            Assert.That(session.Village.TryStartPlayerWork(), Is.EqualTo(VillageResult.Success));
            AdvanceTo(session, 8, 45);
            Assert.That(session.Village.CollectWorkbenchFirewood(), Is.EqualTo(VillageResult.Success));
            var saved = session.CaptureSave();
            saved.world.village.gretaStock.coins = (int)session.Simulation.Life.Quest(QuestId.FirewoodDelivery).rewardCoins - 1;

            var resumed = Start(new GameSession(PlayerLifeTestRules.Definitions, saved));
            var village = resumed.Village;
            Assert.That(resumed.Simulation.Life.DeliverQuest(QuestId.FirewoodDelivery, VillageActor.Greta), Is.EqualTo(VillageResult.InsufficientFunds));
            Assert.That(resumed.Simulation.Life.Quest(QuestId.FirewoodDelivery).stage, Is.EqualTo(QuestStage.Accepted));
            Assert.That(village.Count(InventoryId.PlayerBag, ItemId.Firewood), Is.EqualTo(3));
            Assert.That(village.Count(InventoryId.GretaStock, ItemId.Firewood), Is.Zero);
            Assert.That(village.Coins(InventoryId.PlayerBag), Is.EqualTo(20));
            Assert.That(village.Coins(InventoryId.GretaStock), Is.EqualTo(5));
        }

        [Test]
        public void EventQueueMatchesMinuteStepsAndRestoredWorkAcrossThreeDays()
        {
            var reference = Start();
            var resumed = Start(new GameSession(PlayerLifeTestRules.Definitions, reference.CaptureSave()));
            var referenceEvents = new List<(WorldEventKind kind, VillageActor resident, long at)>();
            var resumedEvents = new List<(WorldEventKind kind, VillageActor resident, long at)>();
            reference.Simulation.EventProcessed += (worldEvent, at) => referenceEvents.Add((worldEvent.Kind, worldEvent.Resident, at));
            resumed.Simulation.EventProcessed += (worldEvent, at) => resumedEvents.Add((worldEvent.Kind, worldEvent.Resident, at));
            AdvanceTo(resumed, 9, 30);
            var saved = resumed.CaptureSave();
            resumed = Start(new GameSession(PlayerLifeTestRules.Definitions, saved));
            resumed.Simulation.EventProcessed += (worldEvent, at) => resumedEvents.Add((worldEvent.Kind, worldEvent.Resident, at));
            Assert.That(resumed.Simulation.ScheduledEventCount, Is.EqualTo(4));

            var target = 2 * WorldClock.MillisecondsPerDay + TimeOf(15, 0);
            while (reference.Clock.TotalMilliseconds < target)
                reference.AdvanceWorldTime(WorldClock.MillisecondsPerMinute);
            resumed.AdvanceWorldTime(target - resumed.Clock.TotalMilliseconds);

            Assert.That(resumedEvents, Is.EqualTo(referenceEvents));
            Assert.That(resumedEvents, Does.Contain((WorldEventKind.WorkCompleted, default(VillageActor), TimeOf(9, 46))));
            Assert.That(UnityEngine.JsonUtility.ToJson(resumed.CaptureSave()),
                Is.EqualTo(UnityEngine.JsonUtility.ToJson(reference.CaptureSave())));
            Assert.That(resumed.Simulation.ScheduledEventCount, Is.EqualTo(3));
        }

        [Test]
        public void CancelledWorkCannotCompleteAfterReplacingItAndRestoring()
        {
            var session = Start();
            AdvanceTo(session, 9, 15);
            session.Village.SetWorkbenchOperational(false);
            session.Village.SetWorkbenchOperational(true);
            Assert.That(session.Village.TryStartPlayerWork(), Is.EqualTo(VillageResult.Success));
            AdvanceTo(session, 9, 30);
            session = Start(new GameSession(PlayerLifeTestRules.Definitions, session.CaptureSave()));
            var completions = new List<long>();
            session.Simulation.EventProcessed += (worldEvent, at) =>
            {
                if (worldEvent.Kind == WorldEventKind.WorkCompleted)
                    completions.Add(at);
            };

            AdvanceTo(session, 9, 46);
            Assert.That(completions, Is.Empty);
            Assert.That(session.Village.Count(InventoryId.ThomaBag, ItemId.Log), Is.EqualTo(12));
            Assert.That(session.Village.Count(InventoryId.ThomaBag, ItemId.Firewood), Is.Zero);
            AdvanceTo(session, 10, 0);
            Assert.That(completions, Is.EqualTo(new[] { TimeOf(10, 0) }));
            Assert.That(session.Village.CollectWorkbenchFirewood(), Is.EqualTo(VillageResult.Success));
            Assert.That(session.Village.Count(InventoryId.PlayerBag, ItemId.Firewood), Is.EqualTo(3));
            session.AdvanceWorldTime(0);
            Assert.That(completions.Count, Is.EqualTo(1));
        }

        [Test]
        public void CoincidentCompletionAndTradingRoutineHaveStableOrderAfterLoading()
        {
            var session = Start();
            AdvanceTo(session, 12, 30);
            Assert.That(session.Village.TryStartPlayerWork(), Is.EqualTo(VillageResult.Success));
            AdvanceTo(session, 12, 45);
            session = Start(new GameSession(PlayerLifeTestRules.Definitions, session.CaptureSave()));
            var simultaneous = new List<(WorldEventKind kind, VillageActor resident)>();
            session.Simulation.EventProcessed += (worldEvent, at) =>
            {
                if (at == TimeOf(13, 15))
                    simultaneous.Add((worldEvent.Kind, worldEvent.Resident));
            };

            AdvanceTo(session, 13, 15);
            Assert.That(simultaneous, Is.EqualTo(new[]
            {
                (WorldEventKind.WorkCompleted, default(VillageActor)),
                (WorldEventKind.ResidentRoutine, VillageActor.Thoma)
            }));
            Assert.That(session.Village.CollectWorkbenchFirewood(), Is.EqualTo(VillageResult.Success));
            Assert.That(session.Village.Count(InventoryId.PlayerBag, ItemId.Firewood), Is.EqualTo(3));
            Assert.That(session.Village.Count(InventoryId.GretaStock, ItemId.Firewood), Is.EqualTo(3));
            Assert.That(session.Village.Coins(InventoryId.ThomaBag), Is.EqualTo(14));
            Assert.That(session.Village.Coins(InventoryId.GretaStock), Is.EqualTo(34));
        }

        private static GameSession Start(GameSession session = null)
        {
            session ??= new GameSession(PlayerLifeTestRules.Definitions);
            session.BeginWorldLoad();
            session.CompleteWorldLoad();
            return session;
        }

        private static void AdvanceTo(GameSession session, int hour, int minute) =>
            session.AdvanceWorldTime(TimeOf(hour, minute) - session.Clock.TotalMilliseconds);

        private static long TimeOf(int hour, int minute) => (hour * 60L + minute) * WorldClock.MillisecondsPerMinute;
    }
}
