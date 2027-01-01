using System;
using System.Threading;

namespace Pulsar4X.Client
{
    /// <summary>
    /// What the loading screen shows of a game being built or read (item 70): the current step and how far along it is.
    /// The worker thread reports steps; the UI thread reads them each frame. The host feeds it from the engine's setup
    /// reports through <see cref="Current"/>, which is set only while a loading-screen worker runs.
    /// </summary>
    public sealed class LoadingProgress
    {
        static readonly AsyncLocal<LoadingProgress?> t_current = new();

        /// <summary>The progress of the loading-screen job on this thread, or null (tests, headless runs, the server).</summary>
        public static LoadingProgress? Current => t_current.Value;

        readonly object _gate = new();
        string _step = "";
        int _stepIndex;
        int _stepCount;
        float _fraction;

        /// <summary>Makes <paramref name="progress"/> <see cref="Current"/> on this execution context until the scope is disposed.</summary>
        public static IDisposable MakeCurrent(LoadingProgress progress)
        {
            var previous = t_current.Value;
            t_current.Value = progress;
            return new Scope(previous);
        }

        /// <summary>
        /// Records a step. The bar never goes backwards: a step reported out of order keeps the furthest fraction.
        /// </summary>
        public void Report(string step, int stepIndex, int stepCount)
        {
            float fraction = stepCount > 0 ? Math.Clamp((stepIndex + 1f) / stepCount, 0f, 1f) : 0f;
            lock (_gate)
            {
                _step = step ?? "";
                _stepIndex = stepIndex;
                _stepCount = stepCount;
                _fraction = Math.Max(_fraction, fraction);
            }
        }

        /// <summary>The latest step, its index and count, and the fraction done (0 to 1).</summary>
        public (string Step, int StepIndex, int StepCount, float Fraction) Snapshot()
        {
            lock (_gate)
                return (_step, _stepIndex, _stepCount, _fraction);
        }

        sealed class Scope(LoadingProgress? previous) : IDisposable
        {
            public void Dispose() => t_current.Value = previous;
        }
    }
}
