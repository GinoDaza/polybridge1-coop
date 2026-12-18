using PolyBridgeCoop.Coop;
using PolyBridgeCoop.Game;
using UnityEngine;

namespace PolyBridgeCoop.UI
{
    /// <summary>
    /// The partner's mouse: a large outlined arrow with a name tag. It glides between network updates,
    /// dims while the partner's mouse is still, and sticks to the screen edge when they are out of view.
    /// </summary>
    public sealed class PartnerCursor
    {
        private const float IdleAfter = 3f;

        // Arrow outline in a 0..28 box, y down, tip at the top left.
        private static readonly Vector2[] Arrow =
        {
            new Vector2(1.5f, 1.5f), new Vector2(1.5f, 22f), new Vector2(6.5f, 17.5f), new Vector2(10f, 26f),
            new Vector2(14f, 24.3f), new Vector2(10.5f, 16f), new Vector2(17f, 16f),
        };

        private Texture2D _texture;
        private GUIStyle _tagStyle;
        private Vector2 _shown;
        private bool _visible;

        public void Hide() => _visible = false;

        public void Draw(GameAdapter game, PartnerInfo partner, string name, Color color)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }
            _shown = _visible ? Vector2.Lerp(_shown, partner.Cursor, 1f - Mathf.Exp(-18f * Time.unscaledDeltaTime)) : partner.Cursor;
            _visible = true;
            if (!game.TryWorldToScreen(_shown, out var tip))
            {
                return;
            }
            if (_texture == null)
            {
                _texture = Shapes.Build(64, 28f, SignedDistance);
            }
            if (_tagStyle == null)
            {
                _tagStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = false };
                _tagStyle.normal.textColor = Color.white;
            }

            var scale = Mathf.Max(1f, Screen.height / 1080f);
            var size = 48f * scale;
            _tagStyle.fontSize = Mathf.RoundToInt(15f * scale);
            var text = _tagStyle.CalcSize(new GUIContent(name));
            var tag = new Vector2(text.x + 12f * scale, text.y + 4f * scale);

            // Keep the arrow and its tag on screen, so you can tell which way your partner is.
            tip.x = Mathf.Clamp(tip.x, 0f, Mathf.Max(0f, Screen.width - size * 0.6f - tag.x));
            tip.y = Mathf.Clamp(tip.y, 0f, Mathf.Max(0f, Screen.height - size * 0.7f - tag.y));

            var alpha = Time.realtimeSinceStartup - partner.CursorTime < IdleAfter ? 1f : 0.5f;
            var tagRect = new Rect(tip.x + size * 0.6f, tip.y + size * 0.7f, tag.x, tag.y);
            GUI.color = new Color(0f, 0f, 0f, 0.75f * alpha);
            GUI.DrawTexture(tagRect, Texture2D.whiteTexture);
            color.a = alpha;
            GUI.color = color;
            GUI.DrawTexture(new Rect(tagRect.x, tagRect.y, 4f * scale, tagRect.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(tip.x, tip.y, size, size), _texture);
            GUI.color = new Color(1f, 1f, 1f, alpha);
            _tagStyle.Draw(tagRect, name, false, false, false, false);
            GUI.color = Color.white;
        }

        private static float SignedDistance(Vector2 p)
        {
            var nearest = float.MaxValue;
            var inside = false;
            for (int i = 0, j = Arrow.Length - 1; i < Arrow.Length; j = i++)
            {
                var a = Arrow[i];
                var b = Arrow[j];
                var ab = b - a;
                var t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
                nearest = Mathf.Min(nearest, (p - (a + ab * t)).magnitude);
                if (a.y > p.y != b.y > p.y && p.x < ab.x * (p.y - a.y) / ab.y + a.x)
                {
                    inside = !inside;
                }
            }
            return inside ? -nearest : nearest;
        }
    }
}
