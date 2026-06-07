using UnityEngine;

namespace MegastoreCoop.Net.Players
{
    /// <summary>
    /// The visible representation of one REMOTE player, as the netcode sees it.
    ///
    /// Why an interface: AvatarModule must not touch Unity scene APIs directly, or it
    /// becomes untestable outside the game. In-game the factory creates a capsule with
    /// interpolation (RemoteAvatarBody); in the loopback harness it creates a recorder
    /// that asserts what arrived. Same module code, both worlds.
    /// </summary>
    public interface IAvatarBody
    {
        /// <summary>A fresh network sample for this player (position + body yaw, degrees).</summary>
        void PushSample(Vector3 position, float yaw);

        /// <summary>Remove the body (peer left / session ended / we left the store).</summary>
        void Destroy();
    }
}
