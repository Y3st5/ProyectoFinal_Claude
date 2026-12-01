using System;
using TTTXO.Core.Duel.Online;
using TTTXO.Game.Bootstrap;
using TTTXO.Game.Duel.Online;
using UnityEngine;
using UnityEngine.UIElements;

namespace TTTXO.Game.UI.Screens
{
    /// <summary>
    /// Online 1v1 lobby: the private room of "Modo Online 1v1 con Código de Invitación".
    ///
    /// One player creates the room and gets the 6 character code; the other types it and joins. Both
    /// flows end the same way, with a <see cref="DuelView"/> that says the rival is in, and then the
    /// series starts on Character Select. The screen never decides anything about the match: it asks
    /// <see cref="IDuelOnlineService"/> and draws the answer.
    ///
    /// The waiting room listens to the Cloud Code push and also polls <see cref="IDuelOnlineService.RefreshAsync"/>
    /// once a second, because a push is a best-effort channel that can be lost.
    /// </summary>
    public sealed class OnlineLobbyScreenController : IScreenController
    {
        private const int PollIntervalMilliseconds = 1000;

        private readonly VisualElement _root;
        private readonly ScreenRouter _router;
        private readonly IDuelOnlineService _online;

        private readonly VisualElement _actions;
        private readonly VisualElement _room;
        private readonly Button _createButton;
        private readonly Button _joinButton;
        private readonly Button _copyButton;
        private readonly TextField _codeField;
        private readonly Label _errorLabel;
        private readonly Label _roomCodeLabel;
        private readonly Label _waitingLabel;

        private IVisualElementScheduledItem _pollTask;
        private string _roomCode;
        private bool _busy;
        private bool _polling;
        private bool _disposed;
        private int _failedPolls;

        public OnlineLobbyScreenController(VisualElement root, ScreenRouter router, IDuelOnlineService online)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _router = router ?? throw new ArgumentNullException(nameof(router));
            _online = online ?? throw new ArgumentNullException(nameof(online));

            _actions = _root.Q<VisualElement>("rps-online-actions");
            _room = _root.Q<VisualElement>("rps-online-room");
            _createButton = _root.Q<Button>("rps-online-create-button");
            _joinButton = _root.Q<Button>("rps-online-join-button");
            _copyButton = _root.Q<Button>("rps-online-copy-button");
            _codeField = _root.Q<TextField>("rps-online-code-field");
            _errorLabel = _root.Q<Label>("rps-online-error-label");
            _roomCodeLabel = _root.Q<Label>("rps-online-code-label");
            _waitingLabel = _root.Q<Label>("rps-online-waiting-label");

            var back = _root.Q<Button>("rps-online-back-button");
            back.text = UiText.Common.BackIcon;
            back.clicked += OnBackClicked;

            _createButton.clicked += OnCreateClicked;
            _joinButton.clicked += OnJoinClicked;
            _copyButton.clicked += OnCopyClicked;

            _codeField.maxLength = DuelOnlineProtocol.MatchCodeLength;
            _codeField.RegisterValueChangedCallback(OnCodeChanged);
            _codeField.RegisterCallback<KeyDownEvent>(OnCodeKeyDown);

            HideError();
            ShowActions();
            RefreshLocalizedText();
        }

        public void OnShow()
        {
            _disposed = false;

            // Coming back to the lobby while the room is still waiting (e.g. after a mistake on the
            // way out) keeps the room; anything else starts from the two actions.
            var current = _online.Current;
            if (current != null && current.Mode == DuelOnlineProtocol.Mode.RpsInvite && !current.RivalJoined && !current.IsFinished)
            {
                ShowRoom(current.InviteCode ?? current.MatchCode);
                StartPolling();
                return;
            }

            ShowActions();
            HideError();
            RefreshLocalizedText();
        }

        public void OnHide()
        {
            // Leaving the lobby (back to the mode picker, or forward to Character Select) always ends
            // the waiting poll. The duel itself is kept: Character Select reads it from the service.
            _disposed = true;
            StopPolling();
        }

        public void RefreshLocalizedText()
        {
            _root.Q<Label>("rps-online-title-label").text = UiText.RpsOnline.LobbyTitle;
            _root.Q<Label>("rps-online-subtitle-label").text = UiText.RpsOnline.LobbySubtitle;
            _root.Q<Label>("rps-online-or-label").text = UiText.RpsOnline.OrLabel;
            _root.Q<Label>("rps-online-room-title-label").text = UiText.RpsOnline.RoomCodeLabel;
            _root.Q<Label>("rps-online-room-hint-label").text = UiText.RpsOnline.ShareCodeHint;

            _createButton.text = UiText.RpsOnline.CreateRoomButton;
            _joinButton.text = UiText.RpsOnline.JoinButton;
            _copyButton.text = UiText.RpsOnline.CopyCodeButton;
            _codeField.textEdition.placeholder = UiText.RpsOnline.CodeFieldPlaceholder;
            _waitingLabel.text = UiText.RpsOnline.WaitingForRival;
        }

        // ---- create -------------------------------------------------------------------------------

        private void OnCreateClicked()
        {
            if (_busy)
            {
                return;
            }

            _ = CreateRoomAsync();
        }

        private async System.Threading.Tasks.Task CreateRoomAsync()
        {
            HideError();
            SetBusy(true);
            try
            {
                await _online.EnsureReadyAsync();
                var view = await _online.CreateInviteDuelAsync(PlayerName());

                if (view.YourSeat < 0 || view.Phase == DuelOnlineProtocol.Phase.Finished)
                {
                    ShowError(UiText.RpsOnline.ErrorOffline);
                    ShowActions();
                    return;
                }

                ShowRoom(view.InviteCode ?? view.MatchCode);
                StartPolling();
            }
            catch (DuelOnlineException)
            {
                // No UGS project linked, no network or the module is not deployed: tell the player and
                // leave the lobby usable instead of blocking the app.
                ShowError(UiText.RpsOnline.ErrorOffline);
                ShowActions();
            }
            finally
            {
                SetBusy(false);
            }
        }

        // ---- join -----------------------------------------------------------------------------------

        private void OnJoinClicked()
        {
            if (_busy)
            {
                return;
            }

            var typed = DuelOnlineEngine.NormalizeCode(_codeField.value);
            if (typed == null)
            {
                ShowError(UiText.RpsOnline.ErrorInvalidCode);
                return;
            }

            _ = JoinRoomAsync(typed);
        }

        private async System.Threading.Tasks.Task JoinRoomAsync(string code)
        {
            HideError();
            SetBusy(true);
            try
            {
                await _online.EnsureReadyAsync();
                var view = await _online.JoinDuelAsync(code, PlayerName());

                switch (view.Result)
                {
                    case DuelOnlineProtocol.Result.Applied:
                    case DuelOnlineProtocol.Result.Replayed:
                        break;
                    case DuelOnlineProtocol.Result.NotFound:
                        ShowError(UiText.RpsOnline.ErrorCodeNotFound);
                        return;
                    case DuelOnlineProtocol.Result.WrongState:
                        ShowError(UiText.RpsOnline.ErrorRoomUnavailable);
                        return;
                    case DuelOnlineProtocol.Result.InvalidArgument:
                        ShowError(UiText.RpsOnline.ErrorInvalidCode);
                        return;
                    default:
                        ShowError(UiText.RpsOnline.ErrorOffline);
                        return;
                }

                if (view.YourSeat >= 0 && view.RivalJoined && view.Phase == DuelOnlineProtocol.Phase.InProgress)
                {
                    StartOnlineSeries();
                    return;
                }

                ShowError(UiText.RpsOnline.ErrorRoomUnavailable);
            }
            catch (DuelOnlineException)
            {
                ShowError(UiText.RpsOnline.ErrorOffline);
            }
            finally
            {
                SetBusy(false);
            }
        }

        // ---- waiting for the rival ------------------------------------------------------------------

        private void StartPolling()
        {
            StopPolling();
            _pollTask = _root.schedule.Execute(Poll).Every(PollIntervalMilliseconds);
        }

        private void StopPolling()
        {
            _pollTask?.Pause();
            _pollTask = null;
        }

        private void Poll()
        {
            if (_disposed || _polling)
            {
                return;
            }

            // The push only raises a flag; polling runs anyway so a lost push costs at most a second.
            _online.ConsumeRefreshRequest();
            _ = RefreshWaitingAsync();
        }

        private async System.Threading.Tasks.Task RefreshWaitingAsync()
        {
            _polling = true;
            try
            {
                if (_online.Current == null)
                {
                    return;
                }

                var view = await _online.RefreshAsync();
                if (_disposed)
                {
                    return;
                }

                _failedPolls = 0;
                if (_room.style.display == DisplayStyle.Flex && _errorLabel.text == UiText.RpsOnline.ErrorOffline)
                {
                    HideError();
                }

                if (view.YourSeat < 0)
                {
                    // Not ours (or it disappeared): stop waiting instead of polling a room that is gone.
                    StopPolling();
                    ShowActions();
                    ShowError(UiText.RpsOnline.ErrorRoomUnavailable);
                    return;
                }

                if (view.Phase == DuelOnlineProtocol.Phase.Finished)
                {
                    StopPolling();
                    ShowActions();
                    ShowError(UiText.RpsOnline.RoomExpired);
                    return;
                }

                if (view.RivalJoined && view.Phase == DuelOnlineProtocol.Phase.InProgress)
                {
                    StopPolling();
                    StartOnlineSeries();
                }
            }
            catch (DuelOnlineException)
            {
                // A dropped poll is not fatal: the next tick tries again. If it keeps failing, say so
                // without stopping the room (the network may come back).
                _failedPolls++;
                if (_failedPolls == 5)
                {
                    ShowError(UiText.RpsOnline.ErrorOffline);
                }
            }
            finally
            {
                _polling = false;
            }
        }

        private void StartOnlineSeries()
        {
            _router.RpsSeries.Start(RpsMatchMode.OnlineTwoPlayer);
            _router.Show(ScreenId.RpsCharacterSelect);
        }

        // ---- clipboard and navigation ----------------------------------------------------------------

        private void OnCopyClicked()
        {
            if (string.IsNullOrEmpty(_roomCode))
            {
                return;
            }

            GUIUtility.systemCopyBuffer = _roomCode;
            _router.Toast.Show(UiText.RpsOnline.CodeCopied);
        }

        private void OnBackClicked()
        {
            StopPolling();
            _online.Forget();
            _router.RpsSeries.End();
            _router.Show(ScreenId.RpsModeSelect);
        }

        // ---- input ------------------------------------------------------------------------------------

        /// <summary>
        /// Codes are read aloud and typed from a screenshot: keep only the code alphabet, in upper
        /// case, and never let the field grow past six characters.
        /// </summary>
        private void OnCodeChanged(ChangeEvent<string> change)
        {
            var cleaned = CleanCode(change.newValue);
            if (cleaned != change.newValue)
            {
                _codeField.SetValueWithoutNotify(cleaned);
            }

            HideError();
        }

        private static string CleanCode(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            var buffer = new System.Text.StringBuilder(DuelOnlineProtocol.MatchCodeLength);
            foreach (var c in value.ToUpperInvariant())
            {
                if (buffer.Length >= DuelOnlineProtocol.MatchCodeLength)
                {
                    break;
                }

                if (DuelOnlineProtocol.CodeAlphabet.IndexOf(c) >= 0)
                {
                    buffer.Append(c);
                }
            }

            return buffer.ToString();
        }

        private void OnCodeKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
            {
                evt.StopPropagation();
                OnJoinClicked();
            }
        }

        // ---- presentation ------------------------------------------------------------------------------

        private void ShowActions()
        {
            _actions.style.display = DisplayStyle.Flex;
            _room.style.display = DisplayStyle.None;
            _roomCode = null;
        }

        private void ShowRoom(string code)
        {
            _roomCode = code;
            _roomCodeLabel.text = code;
            _room.style.display = DisplayStyle.Flex;
            _actions.style.display = DisplayStyle.None;
            HideError();
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _createButton.SetEnabled(!busy);
            _joinButton.SetEnabled(!busy);
        }

        private void ShowError(string message)
        {
            _errorLabel.text = message;
            _errorLabel.style.display = DisplayStyle.Flex;
        }

        private void HideError()
        {
            _errorLabel.text = string.Empty;
            _errorLabel.style.display = DisplayStyle.None;
        }

        private static string PlayerName()
        {
            return GameManager.Instance != null ? GameManager.Instance.PlayerName : string.Empty;
        }
    }
}
