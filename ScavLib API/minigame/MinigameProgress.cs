using System;

namespace ScavLib.minigame
{
    /// <summary>A bounded progress counter for one minigame run.</summary>
    public sealed class MinigameProgress
    {
        private readonly MinigameSession _session;
        private readonly bool _completeSession;
        private double _value;

        public float Target { get; private set; }
        public float Value => (float)_value;
        public float Fraction => Target == 0f ? 1f : (float)(_value / Target);
        public bool IsComplete => _value >= Target;

        internal MinigameProgress(MinigameSession session, float target, bool completeSession)
        {
            _session = session;
            _completeSession = completeSession;
            Reset(target);
        }

        public void Reset() => Reset(Target);

        public void Reset(float target)
        {
            if (!_session.IsRunning) return;
            MinigameSession.ValidateAmount(target, nameof(target));
            Target = target;
            SetValue(0d);
        }

        /// <summary>Adds or subtracts progress, clamped between zero and the target.</summary>
        public void Add(float amount)
        {
            if (!_session.IsRunning) return;
            MinigameSession.ValidateAmount(amount, nameof(amount), allowNegative: true);
            SetValue(_value + amount);
        }

        public void Set(float value)
        {
            if (!_session.IsRunning) return;
            MinigameSession.ValidateAmount(value, nameof(value), allowNegative: true);
            SetValue(value);
        }

        private void SetValue(double value)
        {
            _value = Math.Max(0d, Math.Min(Target, value));
            if (_completeSession && IsComplete) _session.Complete();
        }
    }
}
