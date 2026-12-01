using System;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using TTTXO.Core.Duel;
using TTTXO.Core.Duel.Online;
using Proto = TTTXO.Core.Duel.Online.DuelOnlineProtocol;

namespace TTTXO.Core.Tests
{
    /// <summary>
    /// The wire contract of the invite room, checked on the JSON that actually crosses the network.
    /// This file lives only in <c>CloudCode~/DuelModule.Tests</c> because it uses
    /// <see cref="System.Text.Json"/>, the serializer the Cloud Code module runs; Unity's Test Runner
    /// keeps the platform-free assertions in <c>DuelOnlineInviteTests</c>.
    /// </summary>
    public class DuelViewPrivacyTests
    {
        private const string Alice = "alice";
        private const string Bob = "bob";
        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 10, 27, 12, 0, 0, TimeSpan.Zero);
        private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

        private static DuelRecord StartedRoom()
        {
            var record = DuelOnlineEngine.Create("K7P9QX", Alice, "Alice", "create-1", T0, Proto.Mode.RpsInvite);
            DuelOnlineEngine.Join(record, Bob, "Bob", "join-1", T0.AddSeconds(1));
            return record;
        }

        private static string Json(DuelView view) => JsonSerializer.Serialize(view);

        [Test]
        public void WhileTheRoundIsOpen_TheJsonHasNoRivalPickAndNoRoundWinner()
        {
            var record = StartedRoom();
            DuelOnlineEngine.SubmitPick(record, Alice, DuelMoveCodec.Guerrero, 1, "alice-r1", T0.AddSeconds(2));

            var json = Json(DuelOnlineEngine.BuildView(record, Bob, T0.AddSeconds(3), Proto.Result.Applied, Window));

            StringAssert.DoesNotContain(DuelMoveCodec.Guerrero, json, "The rival's pending pick must not travel.");
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            Assert.AreEqual(JsonValueKind.Null, root.GetProperty(nameof(DuelView.OpponentPick)).ValueKind);
            Assert.AreEqual(JsonValueKind.Null, root.GetProperty(nameof(DuelView.RoundWinner)).ValueKind);
            Assert.AreEqual(JsonValueKind.Null, root.GetProperty(nameof(DuelView.LastRound)).ValueKind);
            Assert.AreEqual(Proto.RoundState.WaitingPicks, root.GetProperty(nameof(DuelView.RoundState)).GetString());
            Assert.IsTrue(root.GetProperty(nameof(DuelView.RivalHasSubmitted)).GetBoolean(),
                "Knowing that the rival locked in is fine; knowing what they locked in is not.");
        }

        [Test]
        public void OnceTheRoundCloses_TheJsonRevealsBothPicks()
        {
            var record = StartedRoom();
            DuelOnlineEngine.SubmitPick(record, Alice, DuelMoveCodec.Guerrero, 1, "alice-r1", T0.AddSeconds(2));
            DuelOnlineEngine.SubmitPick(record, Bob, DuelMoveCodec.Asesino, 1, "bob-r1", T0.AddSeconds(2));

            var json = Json(DuelOnlineEngine.BuildView(record, Bob, T0.AddSeconds(3), Proto.Result.Applied, Window));

            StringAssert.Contains(DuelMoveCodec.Guerrero, json);
            StringAssert.Contains(DuelMoveCodec.Asesino, json);
            using var document = JsonDocument.Parse(json);
            var round = document.RootElement.GetProperty(nameof(DuelView.LastRound));

            Assert.AreEqual(1, round.GetProperty(nameof(DuelRoundView.Round)).GetInt32());
            Assert.AreEqual(Proto.ClashOutcome.Rival, round.GetProperty(nameof(DuelRoundView.Winner)).GetString());
            Assert.AreEqual(JsonValueKind.Null, document.RootElement.GetProperty(nameof(DuelView.RoundWinner)).ValueKind,
                "Round 2 is already open: its winner is not known yet, the closed round is in LastRound.");
        }

        [Test]
        public void ADocumentSavedBeforeTheInviteMode_StillReadsAsTheAsyncDuel()
        {
            const string oldDocument = "{\"Code\":\"ABC234\",\"Phase\":\"waiting_for_rival\",\"PlayerIds\":[\"alice\"],\"PlayerNames\":[\"Alice\"],\"Round\":1,\"Hp\":[100,100]}";

            var record = JsonSerializer.Deserialize<DuelRecord>(oldDocument);

            Assert.AreEqual(Proto.Mode.Duel, record.Mode);
            Assert.IsFalse(DuelOnlineEngine.IsInviteMode(record));
        }

        [Test]
        public void AnInviteRoomSurvivesTheRoundTripThroughCloudSave()
        {
            var record = StartedRoom();
            DuelOnlineEngine.SubmitPick(record, Alice, DuelMoveCodec.Maga, 1, "alice-r1", T0.AddSeconds(2));

            var restored = JsonSerializer.Deserialize<DuelRecord>(JsonSerializer.Serialize(record));

            Assert.AreEqual(Proto.Mode.RpsInvite, restored.Mode);
            Assert.AreEqual(record.RoundDeadlineUnix, restored.RoundDeadlineUnix);
            Assert.AreEqual(DuelMoveCodec.Maga, restored.Sequence0[0]);
            Assert.IsTrue(restored.Sequence1.All(string.IsNullOrEmpty), "Bob's pending pick is still empty.");
        }
    }
}
