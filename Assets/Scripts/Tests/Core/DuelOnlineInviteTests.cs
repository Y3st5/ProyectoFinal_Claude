using System;
using System.Linq;
using NUnit.Framework;
using TTTXO.Core.Duel;
using TTTXO.Core.Duel.Online;
using Proto = TTTXO.Core.Duel.Online.DuelOnlineProtocol;

namespace TTTXO.Core.Tests
{
    /// <summary>
    /// The invite-room rules of the online duel ("Modo Online 1v1 con Código de Invitación"): a
    /// private room joined with a 6 character code, one hidden pick per player, a round that closes
    /// after 10 seconds of server clock, and a best-of-five series scored with the project's
    /// <see cref="RpsRulesEngine"/>.
    ///
    /// Every test drives the same pure state machine the Cloud Code module runs, with "now" passed
    /// in, so the clock cases (timeout, latency margin, late pick) are deterministic. The same file
    /// runs inside <c>CloudCode~/DuelModule.Tests</c>.
    /// </summary>
    public class DuelOnlineInviteTests
    {
        private const string Alice = "alice";
        private const string Bob = "bob";
        private const string Code = "K7P9QX";

        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 10, 27, 12, 0, 0, TimeSpan.Zero);
        private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

        private static int _counter;

        private static DuelRecord NewWaitingRoom() =>
            DuelOnlineEngine.Create(Code, Alice, "Alice", "create-1", T0, Proto.Mode.RpsInvite);

        /// <summary>A room with both players in and the round 1 deadline at <c>T0 + 11s</c>.</summary>
        private static DuelRecord NewStartedRoom()
        {
            var record = NewWaitingRoom();
            var join = DuelOnlineEngine.Join(record, Bob, "Bob", "join-1", T0.AddSeconds(1));
            Assert.AreEqual(Proto.Result.Applied, join.Result);
            return record;
        }

        private static DuelEngineResult Pick(DuelRecord record, string player, string move, DateTimeOffset? now = null)
        {
            return DuelOnlineEngine.SubmitPick(
                record, player, move, record.Round, "pick-" + (++_counter), now ?? T0.AddSeconds(2));
        }

        private static DuelView ViewFor(DuelRecord record, string player, DateTimeOffset? now = null)
        {
            return DuelOnlineEngine.BuildView(record, player, now ?? T0.AddSeconds(3), Proto.Result.Applied, Window);
        }

        // ---- lobby: create and join with the invite code ------------------------------------------

        [Test]
        public void Create_OpensAnInviteRoomWaitingForRival()
        {
            var record = NewWaitingRoom();

            Assert.AreEqual(Proto.Mode.RpsInvite, record.Mode);
            Assert.AreEqual(Proto.Phase.WaitingForRival, record.Phase);
            Assert.AreEqual(0, record.RoundDeadlineUnix, "No round is open before the rival joins.");
            CollectionAssert.AreEqual(new[] { Alice }, record.PlayerIds);

            var view = ViewFor(record, Alice);
            Assert.AreEqual(Proto.Mode.RpsInvite, view.Mode);
            Assert.AreEqual(Code, view.InviteCode, "The lobby needs the code to show and copy it.");
            Assert.IsFalse(view.RivalJoined);
        }

        [Test]
        public void Create_KeepsTheInviteCodeAndFallsBackToTheDuelModeForUnknownValues()
        {
            var duel = DuelOnlineEngine.Create("ABC234", Alice, "Alice", "r1", T0, null);

            Assert.AreEqual(Proto.Mode.Duel, duel.Mode, "A missing mode must read as the async duel.");
            Assert.AreEqual(Proto.Mode.Duel, DuelOnlineEngine.NormalizeMode("nonsense"));
            Assert.AreEqual(Proto.Mode.RpsInvite, DuelOnlineEngine.NormalizeMode(Proto.Mode.RpsInvite));
            Assert.AreEqual(Proto.MatchCodeLength, DuelOnlineEngine.NormalizeCode(Code).Length);
        }

        [Test]
        public void Join_ByInviteCode_StartsRoundOneWithATenSecondDeadline()
        {
            var record = NewWaitingRoom();

            var result = DuelOnlineEngine.Join(record, Bob, "Bob", "join-1", T0.AddSeconds(1));

            Assert.AreEqual(Proto.Result.Applied, result.Result);
            Assert.AreEqual(Proto.Phase.InProgress, record.Phase);
            Assert.AreEqual(1, record.Round);
            Assert.AreEqual((T0.AddSeconds(1 + Proto.RoundPickSeconds)).ToUnixTimeSeconds(), record.RoundDeadlineUnix);
            Assert.AreEqual(0, result.Notices.Single().Seat);
            Assert.AreEqual(Proto.PushEvent.RivalJoined, result.Notices.Single().Event);

            var bobView = ViewFor(record, Bob);
            Assert.IsTrue(bobView.RivalJoined);
            Assert.AreEqual("Alice", bobView.RivalName);
            Assert.AreEqual(record.RoundDeadlineUnix, bobView.RoundDeadlineUnix);
        }

        [Test]
        public void Join_ACodeThatDoesNotExist_IsReportedByTheModuleAsNotFound()
        {
            // The engine only ever sees a code that resolved to a stored document; this test pins the
            // contract the lobby maps to "this code does not exist".
            Assert.AreEqual("not_found", Proto.Result.NotFound);
            Assert.AreEqual("wrong_state", Proto.Result.WrongState);
        }

        [Test]
        public void Join_AFullRoom_IsRejected()
        {
            var record = NewStartedRoom();

            Assert.AreEqual(Proto.Result.WrongState,
                DuelOnlineEngine.Join(record, "carol", "Carol", "join-c", T0.AddSeconds(2)).Result);
        }

        // ---- blindness during the round ------------------------------------------------------------

        [Test]
        public void WhileTheRoundIsOpen_TheRivalPickAndTheRoundWinnerAreNotInTheView()
        {
            var record = NewStartedRoom();

            Assert.AreEqual(Proto.Result.Applied, Pick(record, Alice, DuelMoveCodec.Guerrero).Result);

            var bobView = ViewFor(record, Bob);
            Assert.AreEqual(Proto.RoundState.WaitingPicks, bobView.RoundState);
            Assert.IsTrue(bobView.RivalHasSubmitted, "Bob may know that Alice locked in...");
            Assert.IsFalse(bobView.YouHaveSubmitted);
            Assert.IsNull(bobView.OpponentPick, "...but not what she picked.");
            Assert.IsNull(bobView.RoundWinner, "...and not who is winning the round.");
            Assert.IsNull(bobView.LastRound, "Round 1 has not closed yet.");
            Assert.IsEmpty(bobView.YourPendingSequence);

            var aliceView = ViewFor(record, Alice);
            Assert.AreEqual(Proto.RoundState.WaitingPicks, aliceView.RoundState);
            Assert.IsTrue(aliceView.YouHaveSubmitted);
            CollectionAssert.AreEqual(new[] { DuelMoveCodec.Guerrero }, aliceView.YourPendingSequence);
            Assert.IsFalse(aliceView.RivalHasSubmitted);
        }

        [Test]
        public void WhileTheRoundIsOpen_TheOpponentPickIsNullEvenAfterEarlierRoundsClosed()
        {
            var record = NewStartedRoom();
            Pick(record, Alice, DuelMoveCodec.Guerrero);
            Pick(record, Bob, DuelMoveCodec.Asesino);
            Assert.AreEqual(2, record.Round);

            Pick(record, Alice, DuelMoveCodec.Maga);
            var bobView = ViewFor(record, Bob);

            Assert.AreEqual(Proto.RoundState.WaitingPicks, bobView.RoundState);
            Assert.IsNull(bobView.OpponentPick, "Alice's pending Maga must stay hidden.");
            Assert.IsNull(bobView.RoundWinner);
            Assert.AreEqual(1, bobView.LastRound.Round, "The closed round is public; the open one is not.");
            Assert.AreEqual(DuelMoveCodec.Guerrero, bobView.LastRound.RivalPick);
        }

        // ---- resolving a round ---------------------------------------------------------------------

        [Test]
        public void BothPicksIn_ClosesTheRoundWithRpsRulesEngine()
        {
            var record = NewStartedRoom();

            Pick(record, Alice, DuelMoveCodec.Guerrero);
            var result = Pick(record, Bob, DuelMoveCodec.Asesino); // Guerrero beats Asesino

            Assert.AreEqual(Proto.Result.Applied, result.Result);
            Assert.AreEqual(2, record.Round);
            CollectionAssert.AreEqual(new[] { 1, 0 }, record.Score);
            Assert.IsTrue(record.Sequence0.All(string.IsNullOrEmpty), "The round's picks are cleared once scored.");
            Assert.IsTrue(record.Sequence1.All(string.IsNullOrEmpty));

            var closed = ViewFor(record, Bob).LastRound;
            Assert.AreEqual(1, closed.Round);
            Assert.AreEqual(DuelMoveCodec.Asesino, closed.YourPick);
            Assert.AreEqual(DuelMoveCodec.Guerrero, closed.RivalPick);
            Assert.AreEqual(Proto.ClashOutcome.Rival, closed.Winner);
            Assert.IsFalse(closed.RivalTimedOut);
            Assert.IsFalse(closed.YouTimedOut);

            Assert.AreEqual(Proto.PushEvent.RoundResolved, result.Notices.First(n => n.Seat == 1).Event);
        }

        [Test]
        public void BothPicksIn_NotifiesBothSeats()
        {
            var record = NewStartedRoom();

            Pick(record, Alice, DuelMoveCodec.Guerrero);
            var result = Pick(record, Bob, DuelMoveCodec.Asesino);

            CollectionAssert.AreEquivalent(new[] { 0, 1 }, result.Notices.Select(n => n.Seat).ToArray());
        }

        [Test]
        public void SamePick_IsADrawAndOpensTheNextRound()
        {
            var record = NewStartedRoom();

            Pick(record, Alice, DuelMoveCodec.Maga);
            Pick(record, Bob, DuelMoveCodec.Maga);

            CollectionAssert.AreEqual(new[] { 0, 0 }, record.Score);
            Assert.AreEqual(2, record.Round);
            Assert.AreEqual(-1, record.LastRpsRound.WinnerSeat);
            Assert.IsNull(ViewFor(record, Alice).RoundWinner, "A draw has no round winner.");
        }

        // ---- the 10 second clock -------------------------------------------------------------------

        [Test]
        public void Tick_WithinTheLatencyMargin_DoesNotCloseTheRound()
        {
            var record = NewStartedRoom();
            Pick(record, Alice, DuelMoveCodec.Guerrero);

            var deadline = DateTimeOffset.FromUnixTimeSeconds(record.RoundDeadlineUnix);
            var tick = DuelOnlineEngine.Tick(record, deadline.AddMilliseconds(Proto.PickGraceMilliseconds - 1));

            Assert.IsFalse(tick.Changed);
            Assert.AreEqual(1, record.Round);
            Assert.AreEqual(Proto.Phase.InProgress, record.Phase);
        }

        [Test]
        public void Tick_AfterTheDeadline_MakesThePlayerWhoDidNotPickLoseTheRound()
        {
            var record = NewStartedRoom();
            Pick(record, Alice, DuelMoveCodec.Guerrero);

            var deadline = DateTimeOffset.FromUnixTimeSeconds(record.RoundDeadlineUnix);
            var tick = DuelOnlineEngine.Tick(record, deadline.AddMilliseconds(Proto.PickGraceMilliseconds + 1));

            Assert.IsTrue(tick.Changed);
            CollectionAssert.AreEqual(new[] { 1, 0 }, record.Score);
            Assert.AreEqual(2, record.Round, "The series continues with a new round.");
            Assert.IsTrue(record.LastRpsRound.Seat1TimedOut);
            Assert.AreEqual(0, record.LastRpsRound.WinnerSeat);

            var bobView = ViewFor(record, Bob, deadline.AddSeconds(2));
            Assert.AreEqual(Proto.RoundState.WaitingPicks, bobView.RoundState);
            Assert.IsTrue(bobView.LastRound.YouTimedOut);
            Assert.AreEqual(Proto.ClashOutcome.Rival, bobView.LastRound.Winner);
            Assert.IsNull(bobView.LastRound.YourPick, "Bob never picked: there is no move to reveal.");
        }

        [Test]
        public void Tick_WhenNobodyPicked_IsADrawAndDoesNotScore()
        {
            var record = NewStartedRoom();

            var deadline = DateTimeOffset.FromUnixTimeSeconds(record.RoundDeadlineUnix);
            var tick = DuelOnlineEngine.Tick(record, deadline.AddMilliseconds(Proto.PickGraceMilliseconds + 1));

            Assert.IsTrue(tick.Changed);
            CollectionAssert.AreEqual(new[] { 0, 0 }, record.Score);
            Assert.AreEqual(-1, record.LastRpsRound.WinnerSeat);
            Assert.IsTrue(record.LastRpsRound.Seat0TimedOut);
            Assert.IsTrue(record.LastRpsRound.Seat1TimedOut);
            Assert.AreEqual(2, record.Round);
        }

        [Test]
        public void Tick_OpensTheNextRoundWithAFreshTenSecondWindow()
        {
            var record = NewStartedRoom();
            var deadline = DateTimeOffset.FromUnixTimeSeconds(record.RoundDeadlineUnix);

            DuelOnlineEngine.Tick(record, deadline.AddSeconds(2)); // closes round 1 by timeout

            Assert.AreEqual((deadline.AddSeconds(2 + Proto.RoundPickSeconds)).ToUnixTimeSeconds(), record.RoundDeadlineUnix);
        }

        [Test]
        public void SubmitPick_AfterTheWindowClosed_IsRejectedWithoutChangingTheRound()
        {
            var record = NewStartedRoom();
            var deadline = DateTimeOffset.FromUnixTimeSeconds(record.RoundDeadlineUnix);

            var late = DuelOnlineEngine.SubmitPick(
                record, Alice, DuelMoveCodec.Guerrero, 1, "late-1", deadline.AddSeconds(5));

            Assert.AreEqual(Proto.Result.WrongState, late.Result);
            Assert.IsFalse(late.Changed);
            Assert.AreEqual(0, record.Score[0]);
        }

        [Test]
        public void SubmitPick_ForARoundThatAlreadyClosed_IsStale()
        {
            var record = NewStartedRoom();
            Pick(record, Alice, DuelMoveCodec.Guerrero);
            Pick(record, Bob, DuelMoveCodec.Asesino);
            Assert.AreEqual(2, record.Round);

            var stale = DuelOnlineEngine.SubmitPick(record, Alice, DuelMoveCodec.Maga, 1, "stale-1", T0.AddSeconds(5));

            Assert.AreEqual(Proto.Result.StaleRound, stale.Result);
            Assert.IsTrue(record.Sequence0.All(string.IsNullOrEmpty));
        }

        // ---- the series ----------------------------------------------------------------------------

        [Test]
        public void FirstPlayerToThreeRoundWins_TakesTheSeries()
        {
            var record = NewStartedRoom();

            for (var round = 0; round < 3; round++)
            {
                Pick(record, Alice, DuelMoveCodec.Guerrero);
                Pick(record, Bob, DuelMoveCodec.Asesino);
            }

            Assert.AreEqual(Proto.Phase.Finished, record.Phase);
            Assert.AreEqual(Alice, record.WinnerId);
            Assert.AreEqual(DuelRules.EndSeries, record.EndReason);
            CollectionAssert.AreEqual(new[] { 3, 0 }, record.Score);

            var bobView = ViewFor(record, Bob);
            Assert.AreEqual(Proto.ClashOutcome.Rival, bobView.Winner);
            Assert.AreEqual(DuelRules.StateFinished, bobView.EstadoPartida);
            Assert.AreEqual(Proto.Result.WrongState, Pick(record, Bob, DuelMoveCodec.Maga).Result);
        }

        [Test]
        public void Series_WithDraws_KeepsPlayingUntilSomeoneReachesThree()
        {
            var record = NewStartedRoom();

            Pick(record, Alice, DuelMoveCodec.Maga);
            Pick(record, Bob, DuelMoveCodec.Maga);
            Assert.AreEqual(2, record.Round);
            CollectionAssert.AreEqual(new[] { 0, 0 }, record.Score);

            Pick(record, Alice, DuelMoveCodec.Guerrero);
            Pick(record, Bob, DuelMoveCodec.Asesino);
            Assert.AreEqual(3, record.Round);
            CollectionAssert.AreEqual(new[] { 1, 0 }, record.Score);
        }

        [Test]
        public void Series_EndsAsADrawAtTheSafetyCap()
        {
            var record = NewStartedRoom();
            var deadline = DateTimeOffset.FromUnixTimeSeconds(record.RoundDeadlineUnix);

            // Nobody ever picks: every round closes by timeout and is a draw.
            for (var round = 1; round <= Proto.RpsMaxRounds; round++)
            {
                DuelOnlineEngine.Tick(record, deadline.AddSeconds(round * 15));
            }

            Assert.AreEqual(Proto.Phase.Finished, record.Phase);
            Assert.AreEqual(DuelRules.EndDraw, record.EndReason);
            Assert.IsEmpty(record.WinnerId);
        }

        // ---- cheats and mistakes --------------------------------------------------------------------

        [Test]
        public void Pick_TwiceInTheSameRound_IsRejectedAndTheFirstPickStands()
        {
            var record = NewStartedRoom();
            Pick(record, Alice, DuelMoveCodec.Guerrero);

            var second = Pick(record, Alice, DuelMoveCodec.Maga);

            Assert.AreEqual(Proto.Result.AlreadySubmitted, second.Result);
            Assert.AreEqual(DuelMoveCodec.Guerrero, record.Sequence0[0]);
        }

        [Test]
        public void Pick_ReplayOfAnAcceptedRequest_IsReplayedAndDealsNoDamageTwice()
        {
            var record = NewStartedRoom();
            DuelOnlineEngine.SubmitPick(record, Alice, DuelMoveCodec.Guerrero, 1, "alice-r1", T0.AddSeconds(2));
            DuelOnlineEngine.SubmitPick(record, Bob, DuelMoveCodec.Asesino, 1, "bob-r1", T0.AddSeconds(2));

            var retry = DuelOnlineEngine.SubmitPick(record, Alice, DuelMoveCodec.Guerrero, 1, "alice-r1", T0.AddSeconds(3));

            Assert.AreEqual(Proto.Result.Replayed, retry.Result);
            Assert.IsFalse(retry.Changed);
            CollectionAssert.AreEqual(new[] { 1, 0 }, record.Score, "The retry did not score a second round.");
        }

        [Test]
        public void Pick_FromSomeoneOutsideTheRoom_IsRejectedAndLeaksNothing()
        {
            var record = NewStartedRoom();
            Pick(record, Alice, DuelMoveCodec.Guerrero);

            var intruder = DuelOnlineEngine.SubmitPick(record, "mallory", DuelMoveCodec.Maga, 1, "m-1", T0.AddSeconds(3));
            var view = ViewFor(record, "mallory");

            Assert.AreEqual(Proto.Result.NotAParticipant, intruder.Result);
            Assert.AreEqual(-1, view.YourSeat);
            Assert.IsNull(view.OpponentPick);
            Assert.IsNull(view.LastRound);
            Assert.IsNull(view.InviteCode);
        }

        [Test]
        public void Pick_WithAnUnknownMoveOrNoRequestId_IsRejected()
        {
            var record = NewStartedRoom();

            Assert.AreEqual(Proto.Result.InvalidArgument,
                DuelOnlineEngine.SubmitPick(record, Alice, "Lizard", 1, "x-1", T0.AddSeconds(2)).Result);
            Assert.AreEqual(Proto.Result.InvalidArgument,
                DuelOnlineEngine.SubmitPick(record, Alice, DuelMoveCodec.Guerrero, 1, null, T0.AddSeconds(2)).Result);
            Assert.IsTrue(record.Sequence0.All(string.IsNullOrEmpty));
        }

        [Test]
        public void Pick_BeforeTheRivalJoined_IsRejected()
        {
            var record = NewWaitingRoom();

            Assert.AreEqual(Proto.Result.WrongState,
                DuelOnlineEngine.SubmitPick(record, Alice, DuelMoveCodec.Guerrero, 1, "x-1", T0.AddSeconds(2)).Result);
        }

        [Test]
        public void TheModesDoNotShareTheirSubmissionShape()
        {
            var invite = NewStartedRoom();
            Assert.AreEqual(Proto.Result.WrongState,
                DuelOnlineEngine.SubmitSequence(invite, Alice, new[] { "Guerrero", "Guerrero", "Guerrero" }, 1, "seq-1", T0.AddSeconds(2)).Result);
            Assert.AreEqual(Proto.Result.ClaimNotAvailable,
                DuelOnlineEngine.ClaimVictory(invite, Alice, "claim-1", T0.AddHours(1), Window).Result);

            var duel = DuelOnlineEngine.Create("ABC234", Alice, "Alice", "create-d", T0);
            DuelOnlineEngine.Join(duel, Bob, "Bob", "join-d", T0.AddSeconds(1));
            Assert.AreEqual(Proto.Result.WrongState,
                DuelOnlineEngine.SubmitPick(duel, Alice, DuelMoveCodec.Guerrero, 1, "pick-d", T0.AddSeconds(2)).Result);
        }

        [Test]
        public void WaitingRoom_StillExpiresWhenNobodyJoins()
        {
            var record = NewWaitingRoom();

            var tick = DuelOnlineEngine.Tick(record, T0.AddSeconds(Proto.WaitingForRivalSeconds + 1));

            Assert.IsTrue(tick.Changed);
            Assert.AreEqual(Proto.Phase.Finished, record.Phase);
            Assert.AreEqual(Proto.FinishReason.Expired, record.EndReason);
        }

        // ---- keep the deadline helper honest ---------------------------------------------------------

        [Test]
        public void RoundDeadline_IsStoredInUnixSeconds()
        {
            var record = NewStartedRoom();

            Assert.AreEqual(
                T0.AddSeconds(1).AddSeconds(Proto.RoundPickSeconds).ToUnixTimeSeconds(),
                record.RoundDeadlineUnix);
            Assert.AreEqual(
                Proto.RoundPickSeconds,
                record.RoundDeadlineUnix - T0.AddSeconds(1).ToUnixTimeSeconds(),
                "The round is 10 seconds of server clock; the latency margin is added when validating, not stored.");
        }
    }
}
