using System;
using TTTXO.Core;

namespace TTTXO.Game.UI.Screens
{
    /// <summary>How the current RPS series is played: against the local AI, two players on one device, or two accounts online.</summary>
    public enum RpsMatchMode
    {
        SinglePlayer,
        LocalTwoPlayer,

        /// <summary>
        /// Two accounts playing an invite-room series. Rounds are resolved by the Cloud Code module and
        /// only reach this series through <see cref="RpsSeries.ApplyOnlineRound"/>.
        /// </summary>
        OnlineTwoPlayer
    }

    /// <summary>
    /// Session state shared by Character Select and the VS screen. It owns the best-of-five
    /// <see cref="RpsMatchController"/>, picks the AI move in single player, and exposes the latest
    /// round result so the VS screen can animate it without re-resolving anything.
    ///
    /// Keeping this outside the screen controllers is what lets a series survive the round trip
    /// Character Select -> VS -> Character Select. The AI picks from all three moves (including the
    /// player's), so draws are possible and the round is never a guaranteed win.
    /// </summary>
    public sealed class RpsSeries
    {
        private readonly RpsAiController _ai;
        private readonly Func<RpsMove> _aiMoveOverride;
        private RpsMatchController _match;
        private RpsAiDifficulty _difficulty;

        /// <param name="aiMoveOverride">
        /// Test seam: when set, the AI uses this move instead of <see cref="RpsAiController"/>.
        /// Production code leaves it null.
        /// </param>
        public RpsSeries(Func<RpsMove> aiMoveOverride = null, RpsAiController ai = null)
        {
            _aiMoveOverride = aiMoveOverride;
            _ai = ai ?? new RpsAiController();
        }

        public RpsMatchMode Mode { get; private set; }
        public RpsAiDifficulty Difficulty => _difficulty;
        public bool IsActive { get; private set; }

        public RpsMatchController Match => _match;
        public RpsMatchStatus Status => _match?.Status ?? RpsMatchStatus.NotStarted;
        public RpsRoundResult LastRound => _match?.LastRound;
        public int RoundNumber => _match?.RoundNumber ?? 0;
        public int ScoreOne => _match?.ScoreOne ?? 0;
        public int ScoreTwo => _match?.ScoreTwo ?? 0;
        public int WinPointsToWinSeries => _match?.WinPointsToWinSeries ?? RpsConfig.Default.WinPointsToWinSeries;

        /// <summary>True after Player One has submitted in Local 2P and the device should go to Player Two.</summary>
        public bool AwaitingPlayerTwo =>
            IsActive &&
            Mode == RpsMatchMode.LocalTwoPlayer &&
            _match != null &&
            _match.Status == RpsMatchStatus.AwaitingMoves &&
            _match.HasPendingMove(RpsPlayer.One) &&
            !_match.HasPendingMove(RpsPlayer.Two);

        /// <summary>Starts a fresh series. Scores and the last round are reset.</summary>
        public void Start(RpsMatchMode mode, RpsAiDifficulty difficulty = RpsAiDifficulty.Medium)
        {
            Mode = mode;
            _difficulty = difficulty;
            _match = new RpsMatchController(RpsConfig.Default);
            _match.StartSeries();
            IsActive = true;
        }

        /// <summary>Leaves the series without touching the match state. The next Start() resets it.</summary>
        public void End()
        {
            IsActive = false;
        }

        /// <summary>
        /// Submits Player One's move. In single player this also picks and submits the AI move and
        /// resolves the round, returning its result. In Local 2P it returns true with a null result -
        /// the round resolves after <see cref="TrySubmitPlayerTwo"/>.
        /// </summary>
        public bool TrySubmitPlayerOne(RpsMove move, out RpsRoundResult result)
        {
            result = null;

            if (Mode == RpsMatchMode.OnlineTwoPlayer)
            {
                // Online rounds are decided by Cloud Code; a local submission would invent an AI rival.
                return false;
            }

            if (!IsActive || _match == null || _match.Status != RpsMatchStatus.AwaitingMoves)
            {
                return false;
            }

            if (_match.HasPendingMove(RpsPlayer.One))
            {
                return false;
            }

            var submission = _match.SubmitMove(RpsPlayer.One, move);
            if (!submission.IsValid)
            {
                return false;
            }

            if (Mode == RpsMatchMode.LocalTwoPlayer)
            {
                return true;
            }

            var aiMove = _aiMoveOverride != null
                ? _aiMoveOverride()
                : _ai.ChooseMove(RpsAiParams.ForDifficulty(_difficulty));

            var aiSubmission = _match.SubmitMove(RpsPlayer.Two, aiMove);
            if (!aiSubmission.IsValid)
            {
                return false;
            }

            result = _match.ResolveRound();
            return true;
        }

        /// <summary>Submits Player Two's move in Local 2P and resolves the round.</summary>
        public bool TrySubmitPlayerTwo(RpsMove move, out RpsRoundResult result)
        {
            result = null;

            if (!AwaitingPlayerTwo)
            {
                return false;
            }

            var submission = _match.SubmitMove(RpsPlayer.Two, move);
            if (!submission.IsValid)
            {
                return false;
            }

            result = _match.ResolveRound();
            return true;
        }

        /// <summary>
        /// Records a round the online duel server already resolved and scored. The client never
        /// derives the clash, the winner or the score from its own copy: it forwards exactly what the
        /// server reported, and the VS screen replays it.
        ///
        /// Either pick may be null when that side ran out of time and lost the round without playing;
        /// the flags on <see cref="RpsRoundResult"/> tell the VS screen not to show a fighter for them.
        /// </summary>
        public bool ApplyOnlineRound(
            int roundNumber,
            RpsMove? yourPick,
            RpsMove? rivalPick,
            RpsPlayer? roundWinner,
            int yourScore,
            int rivalScore,
            bool isSeriesOver)
        {
            if (!IsActive || _match == null || Mode != RpsMatchMode.OnlineTwoPlayer)
            {
                return false;
            }

            if (roundNumber != _match.RoundNumber + 1)
            {
                // A push and a poll can deliver the same closed round twice: applying it again would
                // score it twice, so the second one is ignored.
                return false;
            }

            // A side that ran out of time has no move to reveal. Reusing the other side's move keeps
            // both moves of RpsRoundResult valid; the timed-out flag tells the VS screen to hide it.
            var moveOne = yourPick ?? rivalPick ?? RpsMove.Rock;
            var moveTwo = rivalPick ?? yourPick ?? RpsMove.Rock;

            _match.ApplyAuthoritativeRound(
                roundNumber,
                moveOne,
                moveTwo,
                roundWinner,
                yourScore,
                rivalScore,
                isSeriesOver,
                playerOneTimedOut: !yourPick.HasValue,
                playerTwoTimedOut: !rivalPick.HasValue);

            return true;
        }
    }
}
