using System;

namespace ScavLib.minigame
{
    /// <summary>A countdown advanced once per native frame while its session is active.</summary>
    public sealed class MinigameTimer
    {
        private readonly MinigameSession _session;
        private double _elapsed;
        internal MinigameResult? ExpiryResult { get; }

        public float Duration { get; private set; }
        public float Elapsed => (float)_elapsed;
        public float Remaining => (float)(Duration - _elapsed);
        public float Fraction => Duration == 0f ? 1f : (float)(_elapsed / Duration);
        public bool IsExpired => _elapsed >= Duration;
        public bool IsPaused { get; private set; }

        internal MinigameTimer(MinigameSession session, float duration, MinigameResult? onExpiry)
        {
            _session = session;
            ExpiryResult = onExpiry;
            Restart(duration);
        }

        /// <summary>Resets the elapsed time and resumes the countdown.</summary>
        public void Restart() => Restart(Duration);

        public void Restart(float duration)
        {
            if (!_session.IsRunning) return;
            MinigameSession.ValidateAmount(duration, nameof(duration));
            Duration = duration;
            _elapsed = 0d;
            IsPaused = false;
        }

        public void Pause()
        {
            if (_session.IsRunning) IsPaused = true;
        }

        public void Resume()
        {
            if (_session.IsRunning) IsPaused = false;
        }

        internal bool Advance(float seconds)
        {
            if (IsPaused) return false;
            _elapsed = Math.Min(Duration, _elapsed + seconds);
            return IsExpired;
        }
    }
}
