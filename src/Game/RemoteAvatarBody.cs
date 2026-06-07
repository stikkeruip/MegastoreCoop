using System.Collections.Generic;
using MegastoreCoop.Net.Players;
using UnityEngine;

namespace MegastoreCoop.Game
{
    /// <summary>
    /// The in-game body of a remote player: a simple capsule (the player has no mesh of
    /// its own to clone — verified) that renders the network samples SMOOTHLY.
    ///
    /// How the smoothing works: we deliberately render ~150 ms in the past, interpolating
    /// between the two samples that bracket that moment. 15 Hz of discrete positions
    /// becomes continuous motion, and network jitter disappears into the delay budget.
    /// No Rigidbody, no collider, no PlayerMove — the transform is set directly, so the
    /// game's physics can never fight it (risk N6 in ARCHITECTURE.md).
    /// </summary>
    public sealed class RemoteAvatarBody : MonoBehaviour, IAvatarBody
    {
        private const float InterpDelay = 0.15f;   // seconds behind real time we render
        private const int MaxSamples = 12;

        private struct Sample
        {
            public Vector3 Pos;
            public float Yaw;
            public float Time;
        }

        private readonly List<Sample> _buf = new List<Sample>(MaxSamples);

        /// <summary>Factory the AvatarModule gets injected with (see Plugin.Awake).</summary>
        public static IAvatarBody Create(NetPlayer player)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.name = $"MC_RemoteAvatar_{player.Name}";
            Object.Destroy(go.GetComponent<Collider>());        // visual only — never physics

            // The game renders with URP, so the built-in Standard shader on primitive
            // materials isn't in the build → Unity's pink "missing shader" fallback.
            // Build a material from a URP shader that IS shipped instead.
            var renderer = go.GetComponent<Renderer>();
            if (renderer != null)
            {
                var urpLit = Shader.Find("Universal Render Pipeline/Lit")
                          ?? Shader.Find("Universal Render Pipeline/Simple Lit");
                if (urpLit != null) renderer.material = new Material(urpLit);
                renderer.material.color = new Color(0.25f, 0.55f, 1f);   // friendly blue
            }

            var body = go.AddComponent<RemoteAvatarBody>();
            player.Avatar = go;                                  // registry/debug visibility
            go.SetActive(false);                                 // hidden until the first sample places it
            return body;
        }

        public void PushSample(Vector3 position, float yaw)
        {
            if (!gameObject.activeSelf)
            {
                // First sample: appear exactly there, no lerp from the world origin.
                transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
                gameObject.SetActive(true);
            }

            _buf.Add(new Sample { Pos = position, Yaw = yaw, Time = Time.time });
            if (_buf.Count > MaxSamples) _buf.RemoveAt(0);
        }

        private void Update()
        {
            int n = _buf.Count;
            if (n == 0) return;

            float renderTime = Time.time - InterpDelay;

            // Older than our whole buffer → clamp to oldest. Newer than the newest sample
            // (sender paused / packet gap) → hold the newest. No extrapolation in v1:
            // guessing forward looks worse than a brief freeze when packets stall.
            if (renderTime <= _buf[0].Time) { Apply(_buf[0]); return; }
            if (renderTime >= _buf[n - 1].Time) { Apply(_buf[n - 1]); return; }

            for (int i = n - 1; i >= 1; i--)
            {
                if (_buf[i - 1].Time <= renderTime && renderTime <= _buf[i].Time)
                {
                    Sample a = _buf[i - 1], b = _buf[i];
                    float span = b.Time - a.Time;
                    float t = span > 0.0001f ? (renderTime - a.Time) / span : 1f;
                    transform.SetPositionAndRotation(
                        Vector3.Lerp(a.Pos, b.Pos, t),
                        Quaternion.Euler(0f, Mathf.LerpAngle(a.Yaw, b.Yaw, t), 0f));
                    return;
                }
            }
        }

        private void Apply(Sample s) =>
            transform.SetPositionAndRotation(s.Pos, Quaternion.Euler(0f, s.Yaw, 0f));

        public void Destroy()
        {
            if (this != null && gameObject != null) Object.Destroy(gameObject);
        }
    }
}
