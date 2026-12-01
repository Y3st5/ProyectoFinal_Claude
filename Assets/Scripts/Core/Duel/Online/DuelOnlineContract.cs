using System.Collections.Generic;

namespace TTTXO.Core.Duel.Online
{
    /// <summary>
    /// Constants of the online duel protocol. The Unity client and the Cloud Code module compile this
    /// same file (and the rest of <c>TTTXO.Core</c>), so a message name or a result code cannot drift.
    /// </summary>
    public static class DuelOnlineProtocol
    {
        /// <summary>Name of the Cloud Code module (must match the deployed .ccm file name).</summary>
        public const string ModuleName = "DuelModule";

        /// <summary>
        /// <c>messageType</c> of the Cloud Code push message that tells a player "your duel changed,
        /// fetch it". The payload is a <see cref="DuelPushPayload"/> and never carries a move.
        /// </summary>
        public const string PushMessageType = "duel_updated";

        /// <summary>
        /// Version of the message contract (same idea as TTTXO's <c>GameProtocol.Version</c>). Bump it
        /// when a function's parameters or <see cref="DuelView"/> change in a way an old client cannot read.
        /// Version 2 adds the invite-room mode (one hidden pick per round, 10 second server clock).
        /// </summary>
        public const int Version = 2;

        public const int MatchCodeLength = 6;

        /// <summary>
        /// How the duel is played. The async 100 HP duel and the online Rock-Paper-Scissors invite room
        /// share the same module, the same storage and the same views; only the round rules differ.
        /// </summary>
        public static class Mode
        {
            /// <summary>Async "Duelo de Gremios": 3 clashes per round, 100 HP, 15 damage per clash won.</summary>
            public const string Duel = "duel";

            /// <summary>
            /// Private room joined with a 6 character invite code: one hidden pick per player, a round
            /// that closes after 10 seconds on the server clock, best of five (first to 3 rounds).
            /// </summary>
            public const string RpsInvite = "rps_invite";
        }

        /// <summary>How long a player has to lock in the single pick of an invite-room round.</summary>
        public const int RoundPickSeconds = 10;

        /// <summary>
        /// Technical margin added to <see cref="RoundPickSeconds"/> for a pick that was already on its
        /// way when the clock ran out. Without it, a submission that left the client at 9.9 s would be
        /// rejected by the time it reaches the server.
        /// </summary>
        public const int PickGraceMilliseconds = 1500;

        /// <summary>
        /// Safety cap for an invite-room series: draws repeat rounds forever, so the match ends as a
        /// draw if neither player reaches three wins before this many rounds.
        /// </summary>
        public const int RpsMaxRounds = 20;

        /// <summary>No 0/O/1/I: a code read aloud or typed from a screenshot must not be ambiguous.</summary>
        public const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

        /// <summary>How long a created duel waits for a rival before it expires.</summary>
        public const int WaitingForRivalSeconds = 600;

        public const int MaxRememberedRequestIds = 64;

        public static class Function
        {
            public const string CreateDuel = "CreateDuel";
            public const string JoinDuel = "JoinDuel";
            public const string SubmitSequence = "SubmitSequence";
            /// <summary>Single hidden pick of an invite-room round ("Guerrero", "Maga" or "Asesino").</summary>
            public const string SubmitPick = "SubmitPick";
            public const string GetDuel = "GetDuel";
            public const string ClaimVictory = "ClaimVictory";
        }

        public static class Phase
        {
            public const string WaitingForRival = "waiting_for_rival";
            public const string InProgress = "in_progress";
            public const string Finished = "finished";
        }

        /// <summary>
        /// Invite-room round state, as the client sees it. While it is <see cref="WaitingPicks"/> the
        /// view carries neither the rival's pick nor the round's winner.
        /// </summary>
        public static class RoundState
        {
            public const string WaitingPicks = "waiting_picks";
            public const string Closed = "closed";
        }

        /// <summary>Outcome of a call, reported in the view (a rejected move is not an exception).</summary>
        public static class Result
        {
            public const string Applied = "applied";
            /// <summary>The same requestId was already processed: nothing changed, here is the current state.</summary>
            public const string Replayed = "replayed";
            public const string StaleRound = "stale_round";
            public const string AlreadySubmitted = "already_submitted";
            public const string WrongState = "wrong_state";
            public const string InvalidArgument = "invalid_argument";
            public const string NotAParticipant = "not_a_participant";
            public const string NotFound = "not_found";
            /// <summary>"Reclamar victoria" before the rival was silent for the whole window, or without having played.</summary>
            public const string ClaimNotAvailable = "claim_not_available";
            /// <summary>Two writes raced and this one lost every retry: fetch the duel again.</summary>
            public const string Conflict = "conflict";
        }

        public static class FinishReason
        {
            public const string Cancelled = "cancelled";
            public const string Expired = "expired";
        }

        public static class ClashOutcome
        {
            public const string You = "you";
            public const string Rival = "rival";
            public const string Draw = "draw";
        }

        public static class PushEvent
        {
            public const string RivalJoined = "rival_joined";
            public const string RivalSubmitted = "rival_submitted";
            public const string RoundResolved = "round_resolved";
            public const string Finished = "finished";
        }
    }

    /// <summary>Lightweight notification pushed to a player. Fetch the duel to see what changed.</summary>
    public sealed class DuelPushPayload
    {
        public string MatchCode { get; set; }
        public string Event { get; set; }
        public int Round { get; set; }
        public string Phase { get; set; }
    }

    /// <summary>One of the three clashes of a closed round, from the viewer's side. Moves are "Guerrero"/"Maga"/"Asesino".</summary>
    public sealed class DuelClashView
    {
        public int Slot { get; set; }
        public string YourMove { get; set; }
        public string RivalMove { get; set; }
        public string Outcome { get; set; }
        public int Damage { get; set; }
    }

    /// <summary>The last round that closed. Both sequences are public once the round is over.</summary>
    public sealed class DuelRoundView
    {
        public int Round { get; set; }
        public List<DuelClashView> Clashes { get; set; } = new List<DuelClashView>();
        public int DamageToYou { get; set; }
        public int DamageToRival { get; set; }

        // ---- Invite-room mode (one pick per player) ---------------------------------------------
        // These stay null while the round is open; the whole point of the mode is that neither
        // player learns the other's pick, or who won, before the server closes the round.

        /// <summary>The viewer's pick, or null when they did not pick before the deadline.</summary>
        public string YourPick { get; set; }

        /// <summary>The rival's pick, or null when they did not pick before the deadline.</summary>
        public string RivalPick { get; set; }

        /// <summary>"you", "rival" or null for a draw / timeout with no winner.</summary>
        public string Winner { get; set; }

        /// <summary>True when the viewer ran out of time and lost the round without picking.</summary>
        public bool YouTimedOut { get; set; }

        /// <summary>True when the rival ran out of time and lost the round without picking.</summary>
        public bool RivalTimedOut { get; set; }
    }

    /// <summary>
    /// What a player is allowed to see of a duel. Built per viewer: the rival's pending sequence is
    /// never in it, and a round's moves only appear once the round is closed.
    /// </summary>
    public sealed class DuelView
    {
        /// <remarks>Defaults to 0 on purpose: an answer from an older module that does not send the field must read as a mismatch.</remarks>
        public int ProtocolVersion { get; set; }

        public string Result { get; set; }
        public string MatchCode { get; set; }
        public string Phase { get; set; }

        /// <summary><see cref="DuelOnlineProtocol.Mode.Duel"/> or <see cref="DuelOnlineProtocol.Mode.RpsInvite"/>.</summary>
        public string Mode { get; set; }

        /// <summary>
        /// The code the second player types to join (same value as <see cref="MatchCode"/> in invite
        /// rooms), or null outside an invite room. It is shown in the waiting lobby, so it is sent
        /// explicitly instead of relying on every screen knowing the match code is the invite code.
        /// </summary>
        public string InviteCode { get; set; }

        /// <summary>The document's per-player state: TU_TURNO, ESPERANDO_RIVAL or FINALIZADO (see <see cref="DuelRules"/>).</summary>
        public string EstadoPartida { get; set; }

        public int Round { get; set; }
        public int YourSeat { get; set; }
        public string YourName { get; set; }
        public string RivalName { get; set; }
        public int YourHp { get; set; }
        public int RivalHp { get; set; }
        public bool RivalJoined { get; set; }
        public bool YouHaveSubmitted { get; set; }
        public bool RivalHasSubmitted { get; set; }

        /// <summary>The viewer's own locked-in sequence for the open round (so a reconnecting client can show it).</summary>
        public List<string> YourPendingSequence { get; set; } = new List<string>();

        // ---- Invite-room mode (one pick per player) ---------------------------------------------

        /// <summary>Server time (unix seconds) when the open round stops accepting picks; 0 outside invite rooms.</summary>
        public long RoundDeadlineUnix { get; set; }

        /// <summary>
        /// <see cref="DuelOnlineProtocol.RoundState.WaitingPicks"/> or
        /// <see cref="DuelOnlineProtocol.RoundState.Closed"/> in an invite room, null otherwise.
        /// </summary>
        public string RoundState { get; set; }

        /// <summary>
        /// The rival's pick of the last closed round, or null while the current round is still open
        /// (and null when they lost that round by timeout). Never the pending pick.
        /// </summary>
        public string OpponentPick { get; set; }

        /// <summary>
        /// Winner of the last closed round from the viewer's side ("you"/"rival"), or null while the
        /// round is open and for a draw. Never set while the round is open.
        /// </summary>
        public string RoundWinner { get; set; }

        public int YourScore { get; set; }
        public int RivalScore { get; set; }

        /// <summary>Server time (unix seconds) when "reclamar victoria" unlocks, or 0 when it does not apply.</summary>
        public long ClaimAvailableAtUnix { get; set; }

        public long ServerTimeUnix { get; set; }

        public DuelRoundView LastRound { get; set; }

        /// <summary>"you", "rival" or null while open or ended without a winner.</summary>
        public string Winner { get; set; }

        /// <summary>KO, ABANDONO, EMPATE, LIMITE, SERIE (see <see cref="DuelRules"/>) or a <see cref="DuelOnlineProtocol.FinishReason"/>.</summary>
        public string EndReason { get; set; }

        public bool IsFinished => Phase == DuelOnlineProtocol.Phase.Finished;
    }
}
