using Eremorrow.Application.World;
using NUnit.Framework;

namespace Eremorrow.Tests.EditMode
{
    public sealed class ResidentSimulationLodTests
    {
        [Test]
        public void FarMovementWaitsForItsDeadlineOrAWorldChange()
        {
            var lod = new ResidentSimulationLod(45, 55, .5);
            lod.Refresh(0, 1, 300 * 300);
            for (var frame = 1; frame < 30; frame++)
                Assert.That(lod.ShouldRefresh(frame / 60d, 1, 300 * 300), Is.False);
            Assert.That(lod.ShouldRefresh(.5, 1, 300 * 300), Is.True);
            lod.Refresh(.5, 1, 300 * 300);
            Assert.That(lod.ShouldRefresh(.51, 2, 300 * 300), Is.True);
            Assert.That(lod.NearUpdates, Is.Zero);
            Assert.That(lod.FarUpdates, Is.EqualTo(2));
        }

        [Test]
        public void NearMovementUpdatesEveryFrameAndUsesDifferentEntryAndExitDistances()
        {
            var lod = new ResidentSimulationLod(45, 55, .5);
            lod.Refresh(0, 1, 44 * 44);
            Assert.That(lod.Mode, Is.EqualTo(ResidentSimulationMode.Near));
            Assert.That(lod.ShouldRefresh(.01, 1, 50 * 50), Is.True);
            lod.Refresh(.01, 1, 54 * 54);
            Assert.That(lod.Mode, Is.EqualTo(ResidentSimulationMode.Near));
            lod.Refresh(.02, 1, 56 * 56);
            Assert.That(lod.Mode, Is.EqualTo(ResidentSimulationMode.Far));
            lod.Refresh(.03, 1, 50 * 50);
            Assert.That(lod.Mode, Is.EqualTo(ResidentSimulationMode.Far));
            Assert.That(lod.ShouldRefresh(.04, 1, 44 * 44), Is.True);
            lod.Refresh(.04, 1, 44 * 44);
            Assert.That(lod.Mode, Is.EqualTo(ResidentSimulationMode.Near));
        }

        [Test]
        public void InteractionPromotesAFarResidentImmediately()
        {
            var lod = new ResidentSimulationLod(45, 55, .5);
            lod.Refresh(0, 1, 300 * 300);
            Assert.That(lod.ShouldRefresh(.01, 1, 300 * 300, interacting: true), Is.True);
            lod.Refresh(.01, 1, 300 * 300, interacting: true);
            Assert.That(lod.Mode, Is.EqualTo(ResidentSimulationMode.Near));
            lod.Refresh(.02, 1, 300 * 300);
            Assert.That(lod.Mode, Is.EqualTo(ResidentSimulationMode.Far));
        }
    }
}
