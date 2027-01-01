using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Menus;

namespace Pulsar4X.Tests
{
    [TestFixture]
    public class MultiplayerClientUiTests
    {
        private static readonly PauseParticipant Me = new(1, "Me");
        private static readonly PauseParticipant Them = new(2, "Them");

        [Test]
        public void SinglePlayer_ShowsNothingExtra()
        {
            var solo = new PauseStatus(true, new[] { Me }, true, new PauseParticipant[0], new[] { Me });
            Assert.That(TimeControl.MultiplayerPauseText(solo, 1), Is.Null);
            Assert.That(TimeControl.MultiplayerPauseText(null, 1), Is.Null);
            Assert.That(TimeControl.MultiplayerPauseText(PauseStatus.Running, 1), Is.Null);
        }

        [Test]
        public void WithAnotherPlayer_NamesWhoStoppedAndWhoWeWaitOn_AndOffersReady()
        {
            var status = new PauseStatus(true, new[] { Them }, true, new[] { Me }, new[] { Them });
            Assert.That(TimeControl.MultiplayerPauseText(status, 1), Is.EqualTo("stopped by Them — waiting on Them"));
            Assert.That(TimeControl.CanMarkReady(status, 1), Is.False, "already ready");
            Assert.That(TimeControl.CanMarkReady(status, 2), Is.True);
        }

        [Test]
        public void ReadyButton_OnlyForAnEventStop()
        {
            var manual = new PauseStatus(true, new[] { Me }, false, new PauseParticipant[0], new[] { Me, Them });
            Assert.That(TimeControl.CanMarkReady(manual, 1), Is.False);
        }

        [Test]
        public void AutoResumeCountdown_UsesTheServersClock_NotOurs()
        {
            var serverNow = new System.DateTime(2050, 1, 1, 12, 0, 0, System.DateTimeKind.Utc);
            var status = new PauseStatus(true, new[] { Them }, true, new PauseParticipant[0], new[] { Them },
                serverNow.AddMinutes(10), serverNow);
            // Our clock is an hour off; only the elapsed time since arrival matters.
            var arrived = new System.DateTime(2050, 1, 1, 13, 0, 0, System.DateTimeKind.Utc);
            Assert.That(TimeControl.AutoResumeIn(status, arrived.AddSeconds(90), arrived), Is.EqualTo(System.TimeSpan.FromSeconds(510)));
            Assert.That(TimeControl.AutoResumeIn(PauseStatus.Running, arrived, arrived), Is.Null);
            Assert.That(TimeControl.MultiplayerPauseText(status, 1, System.TimeSpan.FromSeconds(510)), Does.EndWith("resumes in 8:30"));
        }

        [Test]
        public void LonePlayer_WithALimit_SeesTheCountdown_WithoutLimit_NothingChanges()
        {
            var solo = new PauseStatus(true, new[] { Me }, true, new PauseParticipant[0], new[] { Me });
            Assert.That(TimeControl.MultiplayerPauseText(solo, 1), Is.Null);
            Assert.That(TimeControl.MultiplayerPauseText(solo, 1, System.TimeSpan.FromMinutes(2)), Does.Contain("resumes in 2:00"));
        }

        [TestCase("example.org:4300", "example.org", 4300)]
        [TestCase("10.0.0.2", "10.0.0.2", 4200)]
        [TestCase(" host:1 ", "host", 1)]
        public void Address_Parses(string text, string host, int port)
            => Assert.That(JoinServer.ParseAddress(text), Is.EqualTo((host, port)));

        [TestCase("")]
        [TestCase(":4200")]
        [TestCase("host:0")]
        [TestCase("host:99999")]
        [TestCase("host:abc")]
        public void BadAddress_IsRefused(string text) => Assert.That(JoinServer.ParseAddress(text), Is.Null);
    }
}
