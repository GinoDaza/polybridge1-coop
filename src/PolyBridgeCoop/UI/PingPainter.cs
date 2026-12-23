using PolyBridgeCoop.Coop;
using PolyBridgeCoop.Game;
using UnityEngine;

namespace PolyBridgeCoop.UI
{
    /// <summary>A ping: circles expanding from the spot, or an arrow at the screen edge when it is out of view.</summary>
    internal static class PingPainter
    {
        private static Texture2D _ring;
        private static Texture2D _dot;
        private static Texture2D _arrow;
        private static GUIStyle _nameStyle;

        /// <param name="name">Shown next to the ping; null for our own.</param>
        public static void Draw(GameAdapter game, PingMark ping, string name, Color color)
        {
            if (Event.current.type != EventType.Repaint || !game.TryWorldToScreen(ping.World, out var at))
            {
                return;
            }
            CreateAssets();
            var scale = Mathf.Max(1f, Screen.height / 1080f);
            var age = Time.realtimeSinceStartup - ping.Time;
            var alpha = Mathf.Clamp01((PingMark.Lifetime - age) / 0.5f); // fades out during the last half second

            if (at.x >= 0f && at.x <= Screen.width && at.y >= 0f && at.y <= Screen.height)
            {
                for (var i = 0; i < 2; i++)
                {
                    var phase = age - i * 0.5f;
                    if (phase >= 0f)
                    {
                        phase -= Mathf.Floor(phase);
                        DrawCentered(_ring, at, Mathf.Lerp(24f, 170f, phase) * scale, color, alpha * (1f - phase));
                    }
                }
                DrawCentered(_dot, at, 20f * scale, color, alpha);
                DrawName(name, at + new Vector2(0f, 26f * scale), scale, alpha);
                return;
            }

            var margin = 45f * scale;
            var edge = new Vector2(Mathf.Clamp(at.x, margin, Screen.width - margin), Mathf.Clamp(at.y, margin, Screen.height - margin));
            var direction = at - edge;
            var matrix = GUI.matrix;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg, edge);
            DrawCentered(_arrow, edge, (56f + 12f * Mathf.Sin(age * 8f)) * scale, color, alpha);
            GUI.matrix = matrix;
            // Below the arrow, or above it at the bottom edge.
            DrawName(name, edge + new Vector2(0f, (edge.y > Screen.height / 2f ? -62f : 36f) * scale), scale, alpha);
        }

        private static void DrawCentered(Texture2D texture, Vector2 center, float size, Color color, float alpha)
        {
            color.a = alpha;
            GUI.color = color;
            GUI.DrawTexture(new Rect(center.x - size / 2f, center.y - size / 2f, size, size), texture);
            GUI.color = Color.white;
        }

        private static void DrawName(string name, Vector2 topCenter, float scale, float alpha)
        {
            if (name == null)
            {
                return;
            }
            _nameStyle.fontSize = Mathf.RoundToInt(15f * scale);
            var size = _nameStyle.CalcSize(new GUIContent(name)) + new Vector2(12f, 4f) * scale;
            var x = Mathf.Clamp(topCenter.x - size.x / 2f, 0f, Mathf.Max(0f, Screen.width - size.x));
            var rect = new Rect(x, topCenter.y, size.x, size.y);
            GUI.color = new Color(0f, 0f, 0f, 0.75f * alpha);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = new Color(1f, 1f, 1f, alpha);
            _nameStyle.Draw(rect, name, false, false, false, false);
            GUI.color = Color.white;
        }

        private static void CreateAssets()
        {
            if (_ring == null)
            {
                _ring = Shapes.Build(256, 64f, p => Mathf.Abs((p - new Vector2(32f, 32f)).magnitude - 28.5f) - 1.5f);
                _dot = Shapes.Build(64, 20f, p => (p - new Vector2(10f, 10f)).magnitude - 7.5f);
                // Triangle pointing right: inside where every edge distance is negative.
                _arrow = Shapes.Build(64, 28f, p => Mathf.Max(4f - p.x, (p.x - 25f) * 0.5f + Mathf.Abs(p.y - 14f) * 0.866f));
            }
            if (_nameStyle == null)
            {
                _nameStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = false };
                _nameStyle.normal.textColor = Color.white;
            }
        }
    }
}
