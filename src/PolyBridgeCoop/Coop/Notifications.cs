using System.Collections.Generic;
using PolyBridgeCoop.Diagnostics;
using UnityEngine;

namespace PolyBridgeCoop.Coop
{
    public enum NoticeKind
    {
        Info,
        Warn,
        Error
    }

    public sealed class Notice
    {
        public string Text;
        public NoticeKind Kind;
        public float Time;
    }

    /// <summary>Short on-screen messages ("toasts"). Also written to the coop log.</summary>
    public sealed class Notifications
    {
        public const float Lifetime = 4f;
        private const int MaxVisible = 4;

        private readonly List<Notice> _items = new List<Notice>();

        public void Info(string text) => Add(text, NoticeKind.Info);

        public void Warn(string text) => Add(text, NoticeKind.Warn);

        public void Error(string text) => Add(text, NoticeKind.Error);

        public List<Notice> Visible()
        {
            _items.RemoveAll(n => UnityEngine.Time.realtimeSinceStartup - n.Time > Lifetime);
            return _items;
        }

        private void Add(string text, NoticeKind kind)
        {
            CoopLog.Info("Notice (" + kind + "): " + text);
            // Repeating the same message only refreshes it.
            _items.RemoveAll(n => n.Text == text);
            _items.Add(new Notice { Text = text, Kind = kind, Time = UnityEngine.Time.realtimeSinceStartup });
            while (_items.Count > MaxVisible)
            {
                _items.RemoveAt(0);
            }
        }
    }
}
