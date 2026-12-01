using System;
using System.Globalization;
using TTTXO.Core;
using TTTXO.Core.Duel;
using TTTXO.Core.Duel.Online;
using TTTXO.Game.Duel.Online;
using UnityEngine;
using UnityEngine.UIElements;

namespace TTTXO.Game.UI.Screens
{
    /// <summary>
    /// Character selection for the three RPS modes. Shows the three combatants in Idle and turns the
    /// chosen fighter into the player's move (Guerrero = Rock, Maga = Paper, Asesino = Scissors).
    ///
    /// Single player: one pick resolves the round against the AI and opens the VS screen.
    /// Local 2P: Player One picks, the turn label switches, Player Two picks, then the VS screen
    /// reveals both choices. A tie is a valid result and the series continues.
    /// Online: the pick is sent to <see cref="IDuelOnlineService"/> and nothing is revealed locally.
    /// A countdown shows the server's 10 second window; once it closes, the round the server already
    /// scored is applied to <see cref="RpsSeries"/> and the VS screen replays it.
    /// </summary>
    public sealed class RpsCharacterSelectScreenController : IScreenController
    {
        /// <summary>Fast enough for a smooth 10 s countdown without spending a frame every frame.</summary>
        private const int CountdownTickMilliseconds = 200;

        /// <summary>Polling fallback for a lost push while waiting for the rival's pick.</summary>
        private const int PollIntervalMilliseconds = 1000;

        private readonly VisualElement _root;
        private readonly ScreenRouter _router;
        private readonly IDuelOnlineService _online;

        private readonly VisualElement _caballeroBtn;
        private readonly VisualElement _magaBtn;
        private readonly VisualElement _asesinoBtn;
        private readonly Label _caballeroName;
        private readonly Label _magaName;
        private readonly Label _asesinoName;
        private readonly Label _subtitleLabel;
        private readonly Label _turnLabel;
        private readonly Label _scoreLabel;
        private readonly Label _countdownLabel;

        private VSAnimationController _caballeroAnim;
        private VSAnimationController _magaAnim;
        private VSAnimationController _asesinoAnim;
        private RpsCharacterDatabase _database;

        private IVisualElementScheduledItem _countdownTask;
        private IVisualElementScheduledItem _pollTask;
        private bool _onlineMode;
        private bool _onlineDisposed;
        private bool _submitting;
        private bool _checking;
        private int _countdownSeconds = -1;
        private int _failedPolls;
        private bool _offlineWarned;

        public RpsCharacterSelectScreenController(VisualElement root, ScreenRouter router, IDuelOnlineService online)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _router = router ?? throw new ArgumentNullException(nameof(router));
            _online = online; // Null in tests that only build the local flow.

            _database = Resources.Load<RpsCharacterDatabase>("RpsCharacterDatabase");

            _caballeroBtn = _root.Q<VisualElement>("charselect-caballero");
            _magaBtn = _root.Q<VisualElement>("charselect-maga");
            _asesinoBtn = _root.Q<VisualElement>("charselect-asesino");
            _caballeroName = _root.Q<Label>("charselect-caballero-name");
            _magaName = _root.Q<Label>("charselect-maga-name");
            _asesinoName = _root.Q<Label>("charselect-asesino-name");
            _subtitleLabel = _root.Q<Label>("charselect-subtitle-label");
            _turnLabel = _root.Q<Label>("charselect-turn-label");
            _scoreLabel = _root.Q<Label>("charselect-score-label");
            _countdownLabel = _root.Q<Label>("charselect-countdown-label");

            var backButton = _root.Q<Button>("charselect-back-button");
            backButton.text = UiText.Common.BackIcon;
            backButton.clicked += OnBackClicked;

            _caballeroBtn.RegisterCallback<ClickEvent>(_ => OnCharacterPicked(RpsMove.Rock));
            _magaBtn.RegisterCallback<ClickEvent>(_ => OnCharacterPicked(RpsMove.Paper));
            _asesinoBtn.RegisterCallback<ClickEvent>(_ => OnCharacterPicked(RpsMove.Scissors));

            _countdownLabel.style.display = DisplayStyle.None;
            ApplyLocalizedText();
        }

        private void ApplyLocalizedText()
        {
            _root.Q<Label>("charselect-title-label").text = UiText.RpsCharacterSelect.Title;
            _caballeroName.text = DisplayName(RpsMove.Rock);
            _magaName.text = DisplayName(RpsMove.Paper);
            _asesinoName.text = DisplayName(RpsMove.Scissors);
        }

        private string DisplayName(RpsMove move)
        {
            if (_database != null)
            {
                return _database.GetDisplayName(move);
            }

            return move switch
            {
                RpsMove.Rock => UiText.RpsCharacterSelect.Guerrero,
                RpsMove.Paper => UiText.RpsCharacterSelect.Maga,
                _ => UiText.RpsCharacterSelect.Asesino
            };
        }

        public void OnShow()
        {
            if (_database == null)
            {
                _database = Resources.Load<RpsCharacterDatabase>("RpsCharacterDatabase");
            }

            DisposeAnimations();

            if (_database != null)
            {
                var rock = _database.GetFrames(RpsMove.Rock);
                var paper = _database.GetFrames(RpsMove.Paper);
                var scissors = _database.GetFrames(RpsMove.Scissors);

                var cabSpriteEl = _caballeroBtn.Q<VisualElement>("charselect-caballero-sprite");
                var magaSpriteEl = _magaBtn.Q<VisualElement>("charselect-maga-sprite");
                var asesinoSpriteEl = _asesinoBtn.Q<VisualElement>("charselect-asesino-sprite");

                if (cabSpriteEl != null && magaSpriteEl != null && asesinoSpriteEl != null)
                {
                    _caballeroAnim = new VSAnimationController(cabSpriteEl, _caballeroName, DisplayName(RpsMove.Rock), rock.Idle, rock.Attack, rock.Hurt);
                    _magaAnim = new VSAnimationController(magaSpriteEl, _magaName, DisplayName(RpsMove.Paper), paper.Idle, paper.Attack, paper.Hurt);
                    _asesinoAnim = new VSAnimationController(asesinoSpriteEl, _asesinoName, DisplayName(RpsMove.Scissors), scissors.Idle, scissors.Attack, scissors.Hurt);
                }
                else
                {
                    Debug.LogError("Character select: sprite elements not found in UXML!");
                }
            }
            else
            {
                Debug.LogError("RpsCharacterDatabase not found in Resources!");
            }

            _caballeroAnim?.PlayIdle();
            _magaAnim?.PlayIdle();
            _asesinoAnim?.PlayIdle();

            ApplyLocalizedText();

            if (_router.RpsSeries.Mode == RpsMatchMode.OnlineTwoPlayer)
            {
                ShowOnlineRound();
                return;
            }

            SetOnlineTicksEnabled(false);
            SetCardsEnabled(true);
            UpdateStatusUi();
        }

        public void OnHide()
        {
            DisposeAnimations();
            StopOnlineTimers();
        }

        private void DisposeAnimations()
        {
            _caballeroAnim?.Dispose();
            _magaAnim?.Dispose();
            _asesinoAnim?.Dispose();
            _caballeroAnim = null;
            _magaAnim = null;
            _asesinoAnim = null;
        }

        private void OnBackClicked()
        {
            var wasOnline = _router.RpsSeries.Mode == RpsMatchMode.OnlineTwoPlayer;
            _router.RpsSeries.End();

            if (wasOnline)
            {
                // Leaving an online series abandons the duel locally; the server closes it on its clock.
                _online?.Forget();
            }

            _router.Show(ScreenId.RpsModeSelect);
        }

        // ---- local modes -------------------------------------------------------------------------

        private void OnCharacterPicked(RpsMove move)
        {
            var series = _router.RpsSeries;

            if (series.Mode == RpsMatchMode.OnlineTwoPlayer)
            {
                if (!_submitting)
                {
                    _ = SubmitOnlinePickAsync(move);
                }

                return;
            }

            if (!series.IsActive)
            {
                series.Start(RpsMatchMode.SinglePlayer);
            }

            if (series.Mode == RpsMatchMode.LocalTwoPlayer)
            {
                if (series.AwaitingPlayerTwo)
                {
                    if (series.TrySubmitPlayerTwo(move, out var result) && result != null)
                    {
                        _router.Show(ScreenId.RpsVs);
                    }

                    return;
                }

                if (series.TrySubmitPlayerOne(move, out _))
                {
                    UpdateStatusUi();
                }

                return;
            }

            if (series.TrySubmitPlayerOne(move, out var singleResult) && singleResult != null)
            {
                _router.Show(ScreenId.RpsVs);
            }
        }

        // ---- online invite room -------------------------------------------------------------------

        private void ShowOnlineRound()
        {
            _onlineMode = true;
            _onlineDisposed = false;
            _countdownSeconds = -1;
            _failedPolls = 0;
            _offlineWarned = false;

            var view = _online?.Current;
            if (view == null || view.Mode != DuelOnlineProtocol.Mode.RpsInvite || view.YourSeat < 0)
            {
                // No duel behind this screen (the room was lost): back to the lobby instead of
                // inventing a match.
                _router.Show(ScreenId.OnlineLobby);
                return;
            }

            if (TryApplyClosedRound(view))
            {
                return;
            }

            if (view.IsFinished)
            {
                // Nothing left to play and nothing to show: leave the series instead of a dead screen.
                _router.RpsSeries.End();
                _router.Show(ScreenId.RpsMenu);
                return;
            }

            ApplyOnlinePickState(view);
            StartOnlineTimers();

            // The view we hold may be a second old (the VS screen takes a while): fetch the open
            // round's real deadline before the countdown starts drifting.
            _ = CheckRoundAsync();
        }

        /// <summary>Blocks or unlocks the three cards and shows whose move the round is waiting on.</summary>
        private void ApplyOnlinePickState(DuelView view)
        {
            var locked = view.YouHaveSubmitted;
            SetCardsEnabled(!locked);
            _turnLabel.style.display = DisplayStyle.Flex;
            _turnLabel.text = locked ? UiText.RpsOnline.PickLocked : UiText.RpsCharacterSelect.OnlineTurn;

            UpdateOnlineHeader(view);
            _countdownLabel.style.display = DisplayStyle.Flex;
            UpdateCountdown();
        }

        private async System.Threading.Tasks.Task SubmitOnlinePickAsync(RpsMove move)
        {
            if (_online == null)
            {
                return;
            }

            _submitting = true;
            SetCardsEnabled(false);
            try
            {
                var view = await _online.SubmitPickAsync(move);

                if (_onlineDisposed)
                {
                    return;
                }

                if (view.Result == DuelOnlineProtocol.Result.InvalidArgument ||
                    view.Result == DuelOnlineProtocol.Result.NotAParticipant ||
                    view.Result == DuelOnlineProtocol.Result.NotFound)
                {
                    _router.Toast.Show(UiText.RpsOnline.ErrorPickNotSent);
                    _submitting = false;
                    SetCardsEnabled(true);
                    return;
                }

                // "applied", "replayed", "already_submitted" or "stale_round/wrong_state" (the clock
                // closed the round while our pick was in flight) all mean the same for the UI: draw
                // whatever the server says now.
                if (TryApplyClosedRound(view))
                {
                    return;
                }

                ApplyOnlinePickState(view);
            }
            catch (DuelOnlineException)
            {
                if (!_onlineDisposed)
                {
                    _router.Toast.Show(UiText.RpsOnline.ErrorPickNotSent);
                    SetCardsEnabled(true);
                }
            }
            finally
            {
                _submitting = false;
            }
        }

        private void StartOnlineTimers()
        {
            StopOnlineTimers();
            _onlineMode = true;
            _onlineDisposed = false;
            _countdownTask = _root.schedule.Execute(OnCountdownTick).Every(CountdownTickMilliseconds);
            _pollTask = _root.schedule.Execute(OnPollTick).Every(PollIntervalMilliseconds);
        }

        private void StopOnlineTimers()
        {
            _onlineDisposed = true;
            _onlineMode = false;
            _countdownTask?.Pause();
            _pollTask?.Pause();
            _countdownTask = null;
            _pollTask = null;
        }

        private void SetOnlineTicksEnabled(bool enabled)
        {
            if (!enabled)
            {
                StopOnlineTimers();
                _countdownLabel.style.display = DisplayStyle.None;
            }
        }

        private void OnCountdownTick()
        {
            if (_onlineMode)
            {
                UpdateCountdown();
            }
        }

        private void OnPollTick()
        {
            if (_onlineMode)
            {
                _online?.ConsumeRefreshRequest();
                _ = CheckRoundAsync();
            }
        }

        private async System.Threading.Tasks.Task CheckRoundAsync()
        {
            if (_online == null || _checking || _onlineDisposed || _online.Current == null)
            {
                return;
            }

            _checking = true;
            try
            {
                var view = await _online.RefreshAsync();
                if (_onlineDisposed)
                {
                    return;
                }

                _failedPolls = 0;

                if (TryApplyClosedRound(view))
                {
                    return;
                }

                if (view.YourSeat >= 0 && !view.IsFinished)
                {
                    ApplyOnlinePickState(view);
                }
            }
            catch (DuelOnlineException)
            {
                // A dropped poll is not fatal: the next one (or the push) will catch up. If the network
                // stays down the round is decided by the server clock anyway, so the player is told
                // once instead of being blocked on a countdown that cannot update.
                _failedPolls++;
                if (!_offlineWarned && _failedPolls >= 3)
                {
                    _offlineWarned = true;
                    _router.Toast.Show(UiText.RpsOnline.ErrorOffline);
                }
            }
            finally
            {
                _checking = false;
            }
        }

        /// <summary>
        /// Turns what the server reported into the series result the VS screen animates. Returns true
        /// when a round was applied and the screen navigated away.
        /// </summary>
        private bool TryApplyClosedRound(DuelView view)
        {
            var round = view.LastRound;
            if (round == null)
            {
                return false;
            }

            var series = _router.RpsSeries;
            if (round.Round != series.RoundNumber + 1)
            {
                // Already applied (a push and a poll can deliver the same round).
                return false;
            }

            var winner = round.Winner == DuelOnlineProtocol.ClashOutcome.You
                ? RpsPlayer.One
                : round.Winner == DuelOnlineProtocol.ClashOutcome.Rival
                    ? RpsPlayer.Two
                    : (RpsPlayer?)null;

            var applied = series.ApplyOnlineRound(
                round.Round,
                ParsePick(round.YourPick),
                ParsePick(round.RivalPick),
                winner,
                view.YourScore,
                view.RivalScore,
                view.IsFinished);

            if (!applied)
            {
                return false;
            }

            StopOnlineTimers();
            _router.Show(ScreenId.RpsVs);
            return true;
        }

        private static RpsMove? ParsePick(string code)
        {
            return DuelMoveCodec.TryParse(code, out var move) ? move : (RpsMove?)null;
        }

        private void UpdateCountdown()
        {
            if (_online == null || _online.Current == null || _online.Current.RoundDeadlineUnix <= 0)
            {
                _countdownLabel.style.display = DisplayStyle.None;
                return;
            }

            var seconds = (int)Math.Ceiling(_online.SecondsUntilRoundDeadline);
            if (seconds == _countdownSeconds)
            {
                return;
            }

            _countdownSeconds = seconds;
            _countdownLabel.text = string.Format(CultureInfo.InvariantCulture, UiText.RpsOnline.CountdownFormat, seconds);
            _countdownLabel.style.display = DisplayStyle.Flex;
        }

        private void SetCardsEnabled(bool enabled)
        {
            _caballeroBtn.SetEnabled(enabled);
            _magaBtn.SetEnabled(enabled);
            _asesinoBtn.SetEnabled(enabled);
        }

        private void UpdateOnlineHeader(DuelView view)
        {
            var series = _router.RpsSeries;
            _subtitleLabel.text = string.Format(
                CultureInfo.InvariantCulture, UiText.RpsOnline.RoundFormat, series.RoundNumber + 1);

            _scoreLabel.text = string.Format(
                CultureInfo.InvariantCulture,
                UiText.RpsCharacterSelect.ScoreFormat,
                UiText.RpsGame.YouLabel,
                series.ScoreOne,
                UiText.RpsOnline.RivalLabel,
                series.ScoreTwo);
        }

        private void UpdateStatusUi()
        {
            var series = _router.RpsSeries;

            if (series.Mode == RpsMatchMode.OnlineTwoPlayer)
            {
                var view = _online?.Current;
                if (view != null)
                {
                    UpdateOnlineHeader(view);
                }

                return;
            }

            var isTwoPlayer = series.Mode == RpsMatchMode.LocalTwoPlayer;

            _subtitleLabel.text = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                UiText.RpsCharacterSelect.RoundFormat,
                series.RoundNumber + 1);

            _turnLabel.text = series.AwaitingPlayerTwo
                ? UiText.RpsCharacterSelect.PlayerTwoTurn
                : isTwoPlayer
                    ? UiText.RpsCharacterSelect.PlayerOneTurn
                    : UiText.RpsCharacterSelect.SingleTurn;

            // In single player this label repeats the header title ("Choose your fighter"). Keep it
            // only for local 2P, where it is the thing that tells the players whose turn it is.
            _turnLabel.style.display = isTwoPlayer ? DisplayStyle.Flex : DisplayStyle.None;

            var oneLabel = isTwoPlayer ? UiText.RpsGame.Player1Label : UiText.RpsGame.YouLabel;
            var twoLabel = isTwoPlayer ? UiText.RpsGame.Player2Label : UiText.RpsGame.AiLabel;
            _scoreLabel.text = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                UiText.RpsCharacterSelect.ScoreFormat,
                oneLabel,
                series.ScoreOne,
                twoLabel,
                series.ScoreTwo);
        }

        public void RefreshLocalizedText()
        {
            ApplyLocalizedText();
            UpdateStatusUi();
        }
    }
}
