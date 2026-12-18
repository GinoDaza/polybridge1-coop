using PolyBridgeCoop.Coop;
using PolyBridgeCoop.Game;
using UnityEngine;

namespace PolyBridgeCoop.UI
{
    /// <summary>IMGUI overlay: status line, connection panel, partner cursor and pings.</summary>
    public sealed class CoopOverlay : MonoBehaviour
    {
        private static readonly Color PartnerColor = new Color(1f, 0.55f, 0.1f);
        private static readonly Color MineColor = new Color(0.2f, 0.75f, 1f);

        private CoopController _coop;
        private bool _showPanel = true;
        private bool _showDebug;
        private Rect _debugRect = new Rect(380, 60, 380, 10);
        private string _lastDump;
        private string _address;
        private float _confirmCopyUntil;
        private Rect _panelRect = new Rect(20, 60, 340, 10);
        private Texture2D _white;

        public void Init(CoopController coop)
        {
            _coop = coop;
            _address = coop.Settings.LastAddress;
        }

        private void Update()
        {
            var mouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            InputBlockPatch.MouseOverOverlay = (_showPanel && _panelRect.Contains(mouse)) || (_showDebug && _debugRect.Contains(mouse));
            if (GUIUtility.keyboardControl != 0)
            {
                return; // typing in one of our text fields
            }
            var s = _coop.Settings;
            if (Input.GetKeyDown(s.TogglePanel.Value))
            {
                _showPanel = !_showPanel;
            }
            if (Input.GetKeyDown(s.SwapBridge.Value))
            {
                _coop.SwapView();
            }
            if (Input.GetKeyDown(s.Ping.Value))
            {
                _coop.SendPing();
            }
            if (Input.GetKeyDown(s.DebugPanel.Value))
            {
                _showDebug = !_showDebug;
            }
            if (Input.GetKeyDown(s.Dump.Value))
            {
                Dump();
            }
        }

        private void OnGUI()
        {
            if (_white == null)
            {
                _white = Texture2D.whiteTexture;
            }
            GUI.depth = -1000;
            DrawWorldMarks();
            DrawStatusLine();
            if (_showPanel)
            {
                _panelRect = GUILayout.Window(0x0C0091, _panelRect, DrawPanel, "Poly Bridge Coop  (" + _coop.Settings.TogglePanel.Value + ")");
            }
            if (_showDebug)
            {
                _debugRect = GUILayout.Window(0x0C0092, _debugRect, DrawDebug, "Coop debug  (" + _coop.Settings.DebugPanel.Value + ")");
            }
        }

        private void DrawStatusLine()
        {
            var text = "Coop: " + _coop.Status;
            if (_coop.InLevel)
            {
                text += "   |   Viendo: " + SlotLabel(_coop.Viewing) + "  [" + _coop.Settings.SwapBridge.Value + " cambiar]";
            }
            var p = _coop.Partner;
            if (p.LevelKey != null && p.LevelKey != _coop.LevelKey)
            {
                text += "   |   " + PartnerName() + " está en: " + p.LevelName;
            }
            var style = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleLeft, fontSize = 13 };
            var size = style.CalcSize(new GUIContent(text));
            GUI.Box(new Rect(10, 10, size.x + 10, 26), text, style);
        }

        private void DrawPanel(int id)
        {
            var s = _coop.Settings;
            GUILayout.Label(_coop.Status);

            GUILayout.BeginHorizontal();
            GUILayout.Label("Tu nombre", GUILayout.Width(80));
            s.PlayerName = GUILayout.TextField(s.PlayerName ?? string.Empty, 24);
            GUILayout.EndHorizontal();

            if (!_coop.IsActive && !_coop.IsConnected)
            {
                if (GUILayout.Button("Crear partida (host) en el puerto " + s.Port))
                {
                    _coop.Host();
                }
                GUILayout.BeginHorizontal();
                GUILayout.Label("IP del host", GUILayout.Width(80));
                _address = GUILayout.TextField(_address ?? string.Empty, 64);
                GUILayout.EndHorizontal();
                if (GUILayout.Button("Unirse"))
                {
                    GUIUtility.keyboardControl = 0;
                    _coop.Join(_address.Trim());
                }
            }
            else if (GUILayout.Button("Desconectar"))
            {
                _coop.Disconnect();
            }

            if (_coop.IsConnected)
            {
                var p = _coop.Partner;
                GUILayout.Space(6);
                GUILayout.Label("Compañero: " + PartnerName() + (p.LevelName != null ? "  ·  nivel: " + p.LevelName : "  ·  en menús"));
                if (p.Viewing >= 0 && p.LevelKey == _coop.LevelKey)
                {
                    GUILayout.Label("Está viendo: " + (p.Viewing == _coop.MySlot ? "tu puente" : "su puente"));
                }
                if (p.LevelKey != null && p.LevelKey != _coop.LevelKey && _coop.Game.IsCampaignLevel(p.LevelKey))
                {
                    if (GUILayout.Button("Ir a su nivel"))
                    {
                        _coop.GoToPartnerLevel();
                    }
                }
            }

            if (_coop.InLevel)
            {
                GUILayout.Space(6);
                if (GUILayout.Button("Ver " + SlotLabel(1 - _coop.Viewing) + "  (" + s.SwapBridge.Value + ")"))
                {
                    _coop.SwapView();
                }
                var other = _coop.GetBridge(1 - _coop.Viewing);
                GUI.enabled = other?.Save != null;
                var confirming = Time.realtimeSinceStartup < _confirmCopyUntil;
                var label = confirming
                    ? "¿Seguro? Reemplaza lo que ves (sin deshacer)"
                    : "Copiar " + SlotLabel(1 - _coop.Viewing) + " aquí";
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
                GUILayout.Label(s.Ping.Value + ": marcar un punto para tu compañero");
            }

            GUI.DragWindow();
        }

        private void DrawDebug(int id)
        {
            var st = _coop.Stats;
            var p = _coop.Partner;
            GUILayout.Label("Yo: slot " + _coop.MySlot + (_coop.IsHost ? " (host)" : " (invitado)") + "  ·  viendo slot " + _coop.Viewing);
            GUILayout.Label("Nivel: " + (_coop.LevelKey ?? "(ninguno)"));
            GUILayout.Label("Compañero: " + (p.Name ?? "-") + "  ·  viendo slot " + p.Viewing);
            GUILayout.Label("Su nivel: " + (p.LevelKey ?? "(ninguno)") + (p.LevelKey != null && p.LevelKey != _coop.LevelKey ? "  ≠ EL MÍO" : ""));
            var silence = _coop.SecondsSinceLastMessage;
            GUILayout.Label("Latencia: " + (st.LastRttMs < 0 ? "-" : st.LastRttMs.ToString("0") + " ms")
                            + "  ·  último mensaje hace " + (silence < 0 ? "-" : silence.ToString("0.0") + " s"));
            GUILayout.Label("Enviado: " + Kb(st.BytesSent) + "  ·  recibido: " + Kb(st.BytesReceived));
            GUILayout.Label("Mensajes env/rec: " + Counts(st.SentCount) + "  /  " + Counts(st.ReceivedCount));
            GUILayout.Label("Ediciones mías: " + st.LocalCommits + "  ·  remotas aceptadas: " + st.RemoteAccepted
                            + "  ·  rechazadas: " + st.RemoteRejected + "  ·  aplicadas: " + st.RemoteApplied);
            GUILayout.Label("Serializar: " + st.LastSerializeMs.ToString("0.0") + " ms  ·  cargar: " + st.LastApplyMs.ToString("0.0")
                            + " ms  ·  tamaño: " + st.LastSaveBytes + " chars");
            for (var slot = 0; slot < 2; slot++)
            {
                var copy = _coop.GetBridge(slot);
                GUILayout.Label("Slot " + slot + ": " + (copy == null ? "vacío" : "v" + copy.Version + " (autor " + copy.Author + ")"));
            }
            GUILayout.Label("Remoto pendiente: " + (_coop.HasPendingRemote ? "sí (esperando que sueltes el ratón)" : "no")
                            + (_coop.IsRebaselining ? "  ·  rebase" : ""));
            _coop.Settings.Verbose = GUILayout.Toggle(_coop.Settings.Verbose, "Log detallado");
            if (GUILayout.Button("Volcar estado a archivo (" + _coop.Settings.Dump.Value + ")"))
            {
                Dump();
            }
            if (_lastDump != null)
            {
                GUILayout.Label(_lastDump);
            }
            GUILayout.Label("Log: " + Diagnostics.CoopLog.FilePath);
            GUI.DragWindow();
        }

        private void Dump()
        {
            try
            {
                _lastDump = "Volcado: " + _coop.DumpState(System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "coop-dumps")) + "-*";
            }
            catch (System.Exception e)
            {
                _lastDump = "Error al volcar: " + e.Message;
                Diagnostics.CoopLog.Error(e);
            }
        }

        private static string Kb(long bytes) => (bytes / 1024f).ToString("0.0") + " KB";

        private static string Counts(System.Collections.Generic.Dictionary<Net.MsgType, int> counts)
        {
            var total = 0;
            foreach (var n in counts.Values)
            {
                total += n;
            }
            return total.ToString();
        }

        private void DrawWorldMarks()
        {
            if (!_coop.InLevel)
            {
                return;
            }
            var p = _coop.Partner;
            if (p.LevelKey == _coop.LevelKey && p.CursorSlot == _coop.Viewing && Time.realtimeSinceStartup - p.CursorTime < 3f
                && _coop.Game.TryWorldToScreen(p.Cursor, out var screen))
            {
                DrawSquare(screen, 10f, PartnerColor);
                GUI.color = PartnerColor;
                GUI.Label(new Rect(screen.x + 9, screen.y - 9, 160, 22), PartnerName());
                GUI.color = Color.white;
            }
            foreach (var ping in _coop.Pings)
            {
                if (!_coop.Game.TryWorldToScreen(ping.World, out var at))
                {
                    continue;
                }
                var age = Time.realtimeSinceStartup - ping.Time;
                var size = 14f + 30f * Mathf.PingPong(age * 2f, 1f);
                var color = ping.Mine ? MineColor : PartnerColor;
                color.a = Mathf.Clamp01(1f - age / 3f);
                DrawRing(at, size, color);
            }
        }

        private void DrawSquare(Vector2 center, float size, Color color)
        {
            GUI.color = color;
            GUI.DrawTexture(new Rect(center.x - size / 2, center.y - size / 2, size, size), _white);
            GUI.color = Color.white;
        }

        private void DrawRing(Vector2 center, float size, Color color)
        {
            const float t = 3f;
            GUI.color = color;
            var r = new Rect(center.x - size / 2, center.y - size / 2, size, size);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, t), _white);
            GUI.DrawTexture(new Rect(r.x, r.yMax - t, r.width, t), _white);
            GUI.DrawTexture(new Rect(r.x, r.y, t, r.height), _white);
            GUI.DrawTexture(new Rect(r.xMax - t, r.y, t, r.height), _white);
            GUI.color = Color.white;
        }

        private string SlotLabel(int slot) => slot == _coop.MySlot ? "tu puente" : "el puente de " + PartnerName();

        private string PartnerName() => string.IsNullOrEmpty(_coop.Partner.Name) ? "tu compañero" : _coop.Partner.Name;
    }
}
