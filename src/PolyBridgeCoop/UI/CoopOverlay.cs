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
            InputBlockPatch.MouseOverOverlay = _showPanel && _panelRect.Contains(mouse);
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
