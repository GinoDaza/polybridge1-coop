using System.Collections.Generic;
using PolyBridgeCoop.Coop;
using PolyBridgeCoop.Diagnostics;
using PolyBridgeCoop.Game;
using PolyBridgeCoop.Net;
using UnityEngine;

namespace PolyBridgeCoop.UI
{
    /// <summary>IMGUI overlay: small status box, coop panel (F1), debug panel (F4), partner cursor and pings.</summary>
    public sealed class CoopOverlay : MonoBehaviour
    {
        private static readonly Color[] Palette =
        {
            new Color(0.2f, 0.75f, 1f), new Color(1f, 0.55f, 0.1f), new Color(1f, 0.3f, 0.3f),
            new Color(0.4f, 0.9f, 0.3f), new Color(1f, 0.4f, 0.85f), new Color(1f, 0.9f, 0.2f),
        };

        private CoopController _coop;
        private bool _showPanel = true;
        private bool _showDebug;
        private Rect _panelRect = new Rect(0, 0, 360, 10);
        private bool _panelPlaced;
        private bool _wasTogether;
        private float _topBarBottom;
        private float _nextTopBarCheck;
        private Rect _debugRect = new Rect(400, 60, 400, 10);
        private string _lastDump;
        private string _address;
        private float _confirmCopyUntil;
        private readonly PartnerCursor _partnerCursor = new PartnerCursor();

        public void Init(CoopController coop)
        {
            _coop = coop;
            _address = coop.Settings.LastAddress;
        }

        private void Update()
        {
            var mouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            InputBlock.MouseOverOverlay = (_showPanel && _panelRect.Contains(mouse)) || (_showDebug && _debugRect.Contains(mouse));
            if (InputBlock.Typing)
            {
                return; // typing in one of our text fields
            }
            var keys = _coop.Settings;
            if (Input.GetKeyDown(keys.TogglePanel.Value)) _showPanel = !_showPanel;
            if (Input.GetKeyDown(keys.SwapBridge.Value)) _coop.SwapView();
            if (Input.GetKeyDown(keys.Ping.Value)) _coop.SendPing();
            if (Input.GetKeyDown(keys.DebugPanel.Value)) _showDebug = !_showDebug;
            if (Input.GetKeyDown(keys.Dump.Value)) Dump();
        }

        private void OnDisable() => InputBlock.MouseOverOverlay = InputBlock.Typing = false;

        private void OnGUI()
        {
            GUI.depth = -1000;
            DrawWorldMarks();
            if (Event.current.type == EventType.Layout)
            {
                UpdateLayout();
            }
            if (!_showPanel)
            {
                DrawHud();
            }
            else
            {
                _panelRect = GUILayout.Window(0x0C0091, _panelRect, DrawPanel, "Poly Bridge Coop  (" + _coop.Settings.TogglePanel.Value + " to hide)");
            }
            if (_showDebug)
            {
                _debugRect = GUILayout.Window(0x0C0092, _debugRect, DrawDebug, "Coop debug  (" + _coop.Settings.DebugPanel.Value + " to hide)");
            }
            // Keys typed into our fields must not reach the game.
            InputBlock.Typing = GUIUtility.keyboardControl != 0 && (_showPanel || _showDebug);
        }

        /// <summary>Keeps our boxes at the top right, just below the game's own top bar.</summary>
        private void UpdateLayout()
        {
            var together = _coop.IsConnected && _coop.Partner.Name != null;
            if (together && !_wasTogether && !_coop.ProtocolMismatch)
            {
                // Connected: the panel has done its job, leave only the small box.
                _showPanel = false;
                GUIUtility.keyboardControl = 0;
            }
            _wasTogether = together;
            if (Time.realtimeSinceStartup >= _nextTopBarCheck)
            {
                _nextTopBarCheck = Time.realtimeSinceStartup + 0.5f;
                _topBarBottom = _coop.Game.TopBarBottom(Screen.width - 380f);
            }
            if (!_panelPlaced)
            {
                _panelPlaced = true;
                _panelRect.x = Screen.width - _panelRect.width - 10f;
                _panelRect.y = Mathf.Max(60f, _topBarBottom + 8f);
            }
            // A smaller window must not leave the panel out of reach.
            _panelRect.x = Mathf.Clamp(_panelRect.x, 0f, Mathf.Max(0f, Screen.width - _panelRect.width));
            _panelRect.y = Mathf.Clamp(_panelRect.y, 0f, Mathf.Max(0f, Screen.height - 40f));
        }

        /// <summary>The only thing on screen while the panel is hidden: which bridge this is and where the partner is.</summary>
        private void DrawHud()
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }
            var keys = _coop.Settings;
            var connected = _coop.IsConnected && _coop.Partner.Name != null;
            string title;
            var color = Color.white;
            if (connected && _coop.InLevel)
            {
                title = _coop.IsViewingPartner ? _coop.PartnerName + "'s bridge" : "Your bridge";
                color = _coop.IsViewingPartner ? _coop.PartnerColor : _coop.MyColor;
            }
            else
            {
                title = connected ? "Connected" : _coop.IsActive ? _coop.Status : "Co-op";
            }
            var detail = connected ? PartnerPlace() : null;
            // A message (e.g. why F2 did nothing) takes the place of the key hints for a few seconds.
            var footer = LatestNotice() ?? (connected && _coop.InLevel ? keys.SwapBridge.Value + " switch   " : string.Empty) + keys.TogglePanel.Value + " menu";

            var scale = Mathf.Max(1f, Screen.height / 1080f);
            var titleStyle = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(17f * scale), fontStyle = FontStyle.Bold, wordWrap = true };
            titleStyle.normal.textColor = color;
            var textStyle = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(13f * scale), wordWrap = true };
            textStyle.normal.textColor = new Color(1f, 1f, 1f, 0.85f);

            var pad = 8f * scale;
            var width = 60f * scale;
            foreach (var line in new[] { detail, footer })
            {
                width = Mathf.Max(width, LineWidth(textStyle, line));
            }
            width = Mathf.Min(Mathf.Max(width, LineWidth(titleStyle, title)), 240f * scale);
            var titleHeight = titleStyle.CalcHeight(new GUIContent(title), width);
            var detailHeight = detail == null ? 0f : textStyle.CalcHeight(new GUIContent(detail), width);
            var footerHeight = textStyle.CalcHeight(new GUIContent(footer), width);
            var box = new Rect(Screen.width - width - 2f * pad - 10f, _topBarBottom + 8f, width + 2f * pad, titleHeight + detailHeight + footerHeight + pad);

            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = Color.white;
            var y = box.y + pad / 2f;
            GUI.Label(new Rect(box.x + pad, y, width, titleHeight), title, titleStyle);
            y += titleHeight;
            if (detail != null)
            {
                GUI.Label(new Rect(box.x + pad, y, width, detailHeight), detail, textStyle);
                y += detailHeight;
            }
            GUI.Label(new Rect(box.x + pad, y, width, footerHeight), footer, textStyle);
        }

        private string PartnerPlace()
        {
            var p = _coop.Partner;
            var name = _coop.PartnerName;
            if (p.LevelKey == null)
            {
                return name + " is in the menus";
            }
            if (p.LevelKey != _coop.LevelKey)
            {
                return name + " is on " + p.LevelName;
            }
            return p.Viewing == _coop.Viewing ? name + " is here too"
                : name + (p.Viewing == _coop.MySlot ? " is on your bridge" : " is on their bridge");
        }

        private string LatestNotice()
        {
            var notices = _coop.Notifications.Visible();
            return notices.Count > 0 ? notices[notices.Count - 1].Text : null;
        }

        // One extra pixel: rounding must not wrap a line that fits.
        private static float LineWidth(GUIStyle style, string line) =>
            line == null ? 0f : new GUIStyle(style) { wordWrap = false }.CalcSize(new GUIContent(line)).x + 1f;

        private void DrawPanel(int id)
        {
            var s = _coop.Settings;
            var partner = _coop.PartnerName;
            GUILayout.Label(_coop.Status);
            var notice = LatestNotice();
            if (notice != null)
            {
                GUILayout.Label(notice);
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label("Your name", GUILayout.Width(80));
            s.PlayerName = GUILayout.TextField(s.PlayerName ?? string.Empty, 24);
            GUILayout.EndHorizontal();
            DrawColorPicker();

            if (!_coop.IsActive)
            {
                if (GUILayout.Button("Host a game (your partner joins you)"))
                {
                    GUIUtility.keyboardControl = 0;
                    _coop.Host();
                }
                GUILayout.Space(4);
                GUILayout.BeginHorizontal();
                GUILayout.Label("Host's IP", GUILayout.Width(80));
                _address = GUILayout.TextField(_address ?? string.Empty, 64);
                GUILayout.EndHorizontal();
                if (GUILayout.Button("Join that host"))
                {
                    GUIUtility.keyboardControl = 0;
                    _coop.Join(_address.Trim());
                }
                GUILayout.Label("The host's IP is their Radmin VPN address (26.x.x.x). Port " + s.Port + ".");
            }
            else if (GUILayout.Button(_coop.IsReconnecting ? "Stop trying to reconnect" : "Disconnect"))
            {
                _coop.Disconnect();
            }

            if (_coop.IsConnected)
            {
                var p = _coop.Partner;
                GUILayout.Space(6);
                GUILayout.Label("Partner: " + partner);
                GUILayout.Label(p.LevelName != null ? partner + "'s level: " + p.LevelName : partner + " is in the menus");
                if (p.Viewing >= 0 && p.LevelKey == _coop.LevelKey)
                {
                    GUILayout.Label(partner + " is editing: " + (p.Viewing == _coop.MySlot ? "your bridge" : "their own bridge"));
                }
                if (_coop.CanGoToPartnerLevel && GUILayout.Button("Load " + partner + "'s level"))
                {
                    _coop.GoToPartnerLevel();
                }
                else if (p.LevelKey != null && p.LevelKey != _coop.LevelKey && !_coop.CanGoToPartnerLevel)
                {
                    GUILayout.Label("Open the same level as " + partner + " to play together.");
                }
            }

            if (_coop.InLevel)
            {
                GUILayout.Space(6);
                GUILayout.Label("You are editing: " + SlotLabel(_coop.Viewing));
                if (GUILayout.Button((_coop.IsViewingPartner ? "Switch back to " : "Switch to ") + SlotLabel(1 - _coop.Viewing) + "  (" + s.SwapBridge.Value + ")"))
                {
                    _coop.SwapView();
                }
                var other = _coop.GetBridge(1 - _coop.Viewing);
                GUI.enabled = other != null;
                var confirming = Time.realtimeSinceStartup < _confirmCopyUntil;
                var label = confirming
                    ? "Click again to overwrite (can't be undone)"
                    : "Overwrite " + SlotLabel(_coop.Viewing) + " with a copy of " + SlotLabel(1 - _coop.Viewing);
                if (GUILayout.Button(label))
                {
                    if (confirming)
                    {
                        _confirmCopyUntil = 0f;
                        _coop.CopyOtherBridgeHere();
                    }
                    else
                    {
                        _confirmCopyUntil = Time.realtimeSinceStartup + 3f;
                    }
                }
                GUI.enabled = true;
                GUILayout.Label(s.Ping.Value + ": show " + partner + " the spot under your mouse");
            }

            GUI.DragWindow();
        }

        private void DrawColorPicker()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Your color", GUILayout.Width(80));
            Color32 mine = _coop.MyColor;
            foreach (var color in Palette)
            {
                var rect = GUILayoutUtility.GetRect(28, 22, GUILayout.Width(28));
                Color32 option = color;
                if (option.r == mine.r && option.g == mine.g && option.b == mine.b)
                {
                    GUI.DrawTexture(rect, Texture2D.whiteTexture); // white frame around the current color
                }
                GUI.color = color;
                GUI.DrawTexture(new Rect(rect.x + 3, rect.y + 3, rect.width - 6, rect.height - 6), Texture2D.whiteTexture);
                GUI.color = Color.white;
                if (GUI.Button(rect, GUIContent.none, GUIStyle.none))
                {
                    _coop.SetColor(color);
                }
            }
            if (GUILayout.Button("Auto"))
            {
                _coop.SetColor(null);
            }
            GUILayout.EndHorizontal();
        }

        private void DrawDebug(int id)
        {
            var st = _coop.Stats;
            var p = _coop.Partner;
            GUILayout.Label("Me: " + (_coop.IsHost ? "host" : "guest") + ", my bridge is slot " + _coop.MySlot + ", editing slot " + _coop.Viewing);
            GUILayout.Label("My level: " + (_coop.LevelKey ?? "(none)") + (_coop.InLevel && !_coop.IsSettled ? "  (still loading)" : ""));
            GUILayout.Label("Partner: " + (p.Name ?? "-") + ", editing slot " + p.Viewing);
            GUILayout.Label("Partner's level: " + (p.LevelKey ?? "(none)") + (p.LevelKey != null && p.LevelKey != _coop.LevelKey ? "  (NOT the same as mine)" : ""));
            var silence = _coop.SecondsSinceLastMessage;
            GUILayout.Label("Round trip: " + (st.LastRttMs < 0 ? "-" : st.LastRttMs.ToString("0") + " ms")
                            + ", last message from partner " + (silence < 0 ? "-" : silence.ToString("0.0") + " s ago"));
            GUILayout.Label("Data sent: " + Kb(st.BytesSent) + " in " + Total(st.SentCount) + " messages, received: "
                            + Kb(st.BytesReceived) + " in " + Total(st.ReceivedCount) + " messages");
            GUILayout.Label("Bridge updates sent: " + st.LocalCommits + ", received: " + st.RemoteAccepted
                            + ", loaded on screen: " + st.RemoteApplied + ", ignored as outdated: " + st.RemoteRejected);
            GUILayout.Label("Last save: " + st.LastSerializeMs.ToString("0.0") + " ms, last load: " + st.LastApplyMs.ToString("0.0")
                            + " ms");
            for (var slot = 0; slot < 2; slot++)
            {
                var copy = _coop.GetBridge(slot);
                var owner = slot == _coop.MySlot ? "my bridge" : "partner's bridge";
                GUILayout.Label("Slot " + slot + " (" + owner + "): " + (copy == null ? "not received"
                    : "version " + copy.Version + ", last edited by " + (copy.LastAuthor == _coop.MySlot ? "me" : "partner")));
            }
            GUILayout.Label("Partner update waiting: " + (_coop.HasPendingRemote ? "yes, loads when you release the mouse" : "no"));
            _coop.Settings.Verbose = GUILayout.Toggle(_coop.Settings.Verbose, "Detailed log");
            if (GUILayout.Button("Save bridges and sync state to files  (" + _coop.Settings.Dump.Value + ")"))
            {
                Dump();
            }
            if (_lastDump != null)
            {
                GUILayout.Label(_lastDump);
            }
            GUILayout.Label("Log file: " + CoopLog.FilePath);
            GUI.DragWindow();
        }

        private void Dump()
        {
            try
            {
                _lastDump = "Saved to: " + _coop.DumpState(System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "coop-dumps")) + "-*";
            }
            catch (System.Exception e)
            {
                _lastDump = "Could not save: " + e.Message;
                CoopLog.Error(e);
            }
        }

        private static string Kb(long bytes) => (bytes / 1024f).ToString("0.0") + " KB";

        private static int Total(Dictionary<MsgType, int> counts)
        {
            var total = 0;
            foreach (var n in counts.Values)
            {
                total += n;
            }
            return total;
        }

        private void DrawWorldMarks()
        {
            if (!_coop.InLevel)
            {
                return;
            }
            var p = _coop.Partner;
            if (_coop.IsConnected && p.LevelKey == _coop.LevelKey && p.Viewing == _coop.Viewing && p.CursorSlot == _coop.Viewing)
            {
                _partnerCursor.Draw(_coop.Game, p, _coop.PartnerName, _coop.PartnerColor);
            }
            else
            {
                _partnerCursor.Hide();
            }
            foreach (var ping in _coop.Pings)
            {
                PingPainter.Draw(_coop.Game, ping, ping.Mine ? null : _coop.PartnerName, ping.Mine ? _coop.MyColor : _coop.PartnerColor);
            }
        }

        private string SlotLabel(int slot) => slot == _coop.MySlot ? "your bridge" : _coop.PartnerName + "'s bridge";
    }
}
