using System;

namespace Pulsar4X.Client
{
    /// <summary>
    /// When the settings window saves by itself: once a control has been used and let go, and only when a setting really changed.
    /// So a checkbox or a dropdown saves at once, and a dragged slider or a typed value once, when it is released. No ImGui.
    /// </summary>
    public sealed class SettingsAutoSave
    {
        private string _saved;
        private bool _touched;

        /// <param name="saved">The settings as they are now, as text.</param>
        public SettingsAutoSave(string saved) => _saved = saved;

        /// <summary>
        /// Call once a frame after the controls are drawn. True when the settings changed and should be written now.
        /// </summary>
        /// <param name="held">True while the player holds or edits a control.</param>
        /// <param name="snapshot">The settings as text; only read when a control was let go.</param>
        public bool ShouldSave(bool held, Func<string> snapshot)
        {
            if (held)
            {
                _touched = true;
                return false;
            }
            if (!_touched)
                return false;
            _touched = false;
            string now = snapshot();
            if (now == _saved)
                return false;
            _saved = now;
            return true;
        }
    }
}
