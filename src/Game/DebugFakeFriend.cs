using BepInEx.Logging;
using MegastoreCoop.Net.Core;
using MegastoreCoop.Net.Players;
using UnityEngine;

namespace MegastoreCoop.Game
{
    /// <summary>
    /// F9: spawns a fake "friend" — a capsule orbiting a point ahead of you, fed by
    /// synthetic 15 Hz samples through the EXACT same RemoteAvatarBody path a real
    /// remote player uses. Lets you see spawn, motion smoothing and despawn solo,
    /// before a second machine exists. F9 again removes it. Debug-only; costs nothing
    /// when unused.
    /// </summary>
    public sealed class DebugFakeFriend : MonoBehaviour
    {
        private const float SendHz = 15f;          // mimic the real network rate
        private const float Radius = 2.5f;
        private const float DegreesPerSecond = 70f;

        private static GameObject _driver;

        private IAvatarBody _body;
        private Vector3 _center;
        private float _angle;
        private float _accum;

        public static void Toggle(ManualLogSource log)
        {
            if (_driver != null)
            {
                Object.Destroy(_driver);
                _driver = null;
                log.LogInfo("Fake friend OFF.");
                return;
            }

            if (!GameRefs.TryGetLocalPlayer(out Transform player))
            {
                log.LogWarning("Fake friend needs you to be IN THE STORE first.");
                return;
            }

            _driver = new GameObject("MC_FakeFriendDriver");
            var d = _driver.AddComponent<DebugFakeFriend>();
            d._center = player.position + player.forward * 3f;
            d._body = RemoteAvatarBody.Create(new NetPlayer { Id = new PeerId(999UL), Name = "FakeFriend" });
            log.LogInfo("Fake friend ON — a blue capsule should orbit just ahead of you. F9 removes it.");
        }

        private void Update()
        {
            _accum += Time.deltaTime;
            if (_accum < 1f / SendHz) return;
            _accum = 0f;

            _angle += DegreesPerSecond / SendHz;
            float rad = _angle * Mathf.Deg2Rad;
            Vector3 pos = _center + new Vector3(Mathf.Cos(rad), 0f, Mathf.Sin(rad)) * Radius;
            _body.PushSample(pos, _angle + 90f);   // face along the orbit
        }

        private void OnDestroy() => _body?.Destroy();
    }
}
