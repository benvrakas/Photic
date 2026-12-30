using UnityEngine;

namespace Photic
{
    /// Everything in the world that is drawn as particles, looked up once for all who want it. Going through all objects takes the game about a millisecond each time.
    internal static class Particles
    {
        private static ParticleSystemRenderer[] _all = new ParticleSystemRenderer[0]; private static float _at = -10;
        /// Not older than a quarter of a second. Some may be gone by now.
        internal static ParticleSystemRenderer[] All { get { float now = Time.unscaledTime; if (now - _at >= 0.25f || now < _at) { _at = now; _all = Object.FindObjectsOfType<ParticleSystemRenderer>(); } return _all; } }
    }
}
