using System;
using UnityEngine;

namespace PolyBridgeCoop.UI
{
    /// <summary>Small anti-aliased textures drawn from code, so the mod ships no image files.</summary>
    internal static class Shapes
    {
        /// <summary>
        /// White shape with a black outline: tinting it colors the fill and keeps the outline black.
        /// </summary>
        /// <param name="units">Side of the square the shape is described in, y down.</param>
        /// <param name="distance">Distance to the shape's edge in those units, negative inside.</param>
        public static Texture2D Build(int pixels, float units, Func<Vector2, float> distance)
        {
            var texture = new Texture2D(pixels, pixels, TextureFormat.ARGB32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
            };
            for (var y = 0; y < pixels; y++)
            {
                for (var x = 0; x < pixels; x++)
                {
                    var d = distance(new Vector2(x + 0.5f, pixels - y - 0.5f) * (units / pixels));
                    var fill = Mathf.Clamp01(0.5f - d * 2f);
                    texture.SetPixel(x, y, new Color(fill, fill, fill, Mathf.Clamp01((1.4f - d) * 2f)));
                }
            }
            texture.Apply();
            return texture;
        }
    }
}
